using System.Numerics;

namespace AleappReader.Core;

/// <summary>Perceptual hash (Task 84): the DCT of the image reduced to 32x32 grey; of its 8x8 lowest frequencies, a bit per
/// coefficient above their median (the DC term, the mean brightness, left out of the median). Re-encoding, resizing and a
/// change of brightness or contrast keep it within a few bits; two different images differ in about half of them. It says
/// "visually similar", never "the same file": only the SHA-256 says that.</summary>
public static class PerceptualHash
{
    public const int Side = 32;
    /// <summary>At most this many different bits of 64: listed as visually similar.</summary>
    public const int SimilarMax = 10;

    static readonly double[,] Cos = Table();

    static double[,] Table()
    {
        var c = new double[8, Side];
        for (var u = 0; u < 8; u++)
            for (var x = 0; x < Side; x++)
                c[u, x] = Math.Cos((2 * x + 1) * u * Math.PI / (2 * Side));
        return c;
    }

    /// <param name="grey">32x32 grey levels, row by row.</param>
    public static ulong Of(ReadOnlySpan<byte> grey)
    {
        if (grey.Length != Side * Side) throw new ArgumentException($"{Side}x{Side} grey levels expected", nameof(grey));
        var rows = new double[Side, 8];   // the DCT of each row, its 8 lowest frequencies
        for (var y = 0; y < Side; y++)
            for (var u = 0; u < 8; u++)
            {
                double s = 0;
                for (var x = 0; x < Side; x++) s += grey[y * Side + x] * Cos[u, x];
                rows[y, u] = s;
            }
        var f = new double[64];
        for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++)
            {
                double s = 0;
                for (var y = 0; y < Side; y++) s += rows[y, u] * Cos[v, y];
                f[v * 8 + u] = s;
            }
        var sorted = f[1..].Order().ToArray();
        var median = (sorted[31] + sorted[32]) / 2;
        ulong h = 0;
        for (var i = 0; i < 64; i++) if (f[i] > median) h |= 1UL << i;
        return h;
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>Decodes an image to <see cref="Side"/>x<see cref="Side"/> grey levels (null when it does not decode): set by the
    /// App, which has the system's decoders. Without it no image is compared.</summary>
    public static Func<Stream, byte[]?>? Decode { get; set; }

    /// <summary>The hash of an image, null when it does not decode.</summary>
    public static ulong? Of(MediaRef m, Func<Stream, byte[]?> decode)
    {
        try
        {
            using var s = m.OpenRead();
            return decode(s) is { Length: Side * Side } g ? Of(g) : null;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; } // a damaged or unknown image: not compared
    }

    public static ulong? Cached(CaseSession session, MediaRef m, Func<Stream, byte[]?> decode)
    {
        var store = Store(session);
        var h = store.Of(m, decode);
        store.Save();
        return h;
    }

    /// <summary>The hashes of a report's images kept beside it under %LOCALAPPDATA% (the report is not written), by media
    /// reference and size: computed once.</summary>
    public static HashStore Store(CaseSession session) =>
        new(Path.Combine(TagStore.LocalFolder("phash"), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(session.RootDir).ToLowerInvariant())))[..16] + ".tsv"));

    public sealed class HashStore
    {
        readonly string _path;
        readonly Dictionary<string, ulong?> _known = new(StringComparer.Ordinal);
        readonly List<string> _added = [];

        public HashStore(string path)
        {
            _path = path;
            try
            {
                if (File.Exists(path))
                    foreach (var l in File.ReadLines(path))
                        if (l.Split('\t') is [var key, var size, var hex])
                            _known[key + "\t" + size] = ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
            }
            catch (IOException) { }
        }

        /// <summary>The hash of an image (null: it does not decode), from the store or computed and added to it.</summary>
        public ulong? Of(MediaRef m, Func<Stream, byte[]?> decode)
        {
            var key = m.RefId + "\t" + m.Size;
            if (_known.TryGetValue(key, out var h)) return h;
            _known[key] = h = PerceptualHash.Of(m, decode);
            _added.Add($"{key}\t{(h is { } v ? v.ToString("X16") : "")}");
            return h;
        }

        public void Save()
        {
            if (_added.Count == 0) return;
            try { File.AppendAllLines(_path, _added); _added.Clear(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // not kept: computed again next time
        }
    }
}
