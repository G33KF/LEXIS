using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>
/// Makes an offline map: go-pmtiles (github.com/protomaps/go-pmtiles, BSD-3) from its latest GitHub release, used only
/// once its published SHA-256 matches, cuts an area out of the newest Protomaps build of OpenStreetMap
/// (build.protomaps.com) at full detail. Also checks a map file the examiner adds. install.log in
/// <see cref="OfflineMaps.Folder"/> records each map, where it came from and its SHA-256.
/// </summary>
public static class OfflineMapSetup
{
    public const string ToolRelease = "https://api.github.com/repos/protomaps/go-pmtiles/releases/latest";
    const string ToolDownloads = "https://github.com/protomaps/go-pmtiles/releases/download/";
    public const string BuildList = "https://build-metadata.protomaps.dev/builds.json";
    public const string BuildFiles = "https://build.protomaps.com/";
    /// <summary>Written by <see cref="WhisperSetup.Unpack"/> inside the bin folder it installs: the one bin LEXIS runs or replaces.</summary>
    public const string Marker = ".lexis-pmtiles";
    /// <summary>Always the full detail: streets, buildings, house numbers.</summary>
    public const int MaxZoom = 15;
    /// <summary>Overture's overlays: tiles at zoom 14 only, where nothing is dropped or simplified.</summary>
    public const int OverlayZoom = 14;

    public sealed record Build(string Key, long Size, string Version, string B3sum)
    {
        public string Url => BuildFiles + Key;
    }

    /// <summary>The Windows x86_64 zip of a go-pmtiles release, with its SHA-256; null without one, or when its URL is not
    /// one of the project's own release files: <see cref="ToolDownloads"/>, the tag of the version in its name, its name. Nothing else
    /// is taken (no "..", %2F, query or line break), so the URL kept, downloaded and logged is that file.</summary>
    public static WhisperSetup.Download? ParseTool(string json) =>
        ((Json(json) as JsonObject)?["assets"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(a => (Name: Text(a["name"]), Digest: Text(a["digest"]), Url: Text(a["browser_download_url"]),
                          Size: (a["size"] as JsonValue)?.TryGetValue<long>(out var n) == true ? n : 0))
            .Where(a => Regex.Match(a.Name, @"^go-pmtiles_([0-9]+(\.[0-9]+){1,3})_Windows_x86_64\.zip\z") is { Success: true } v && a.Size > 0
                        && Regex.IsMatch(a.Digest, @"^sha256:[0-9a-fA-F]{64}\z")
                        && a.Url == $"{ToolDownloads}v{v.Groups[1].Value}/{a.Name}")
            .Select(a => new WhisperSetup.Download(a.Name, a.Size, a.Digest[7..].ToLowerInvariant(), a.Url))
            .FirstOrDefault();

    /// <summary>The newest build of basemap version 4 (the one protomaps-leaflet 5 draws), its key a date. Its version and
    /// BLAKE3 sum go into install.log as they are, so only the shapes they have are taken (\z, not $, which lets a final
    /// line break through; [0-9], not \d, which takes any script's digits). A repeated key: JsonException.</summary>
    public static Build? ParseBuilds(string json) =>
        (Json(json) as JsonArray ?? []).OfType<JsonObject>()
            .Select(b => new Build(Text(b["key"]), (b["size"] as JsonValue)?.TryGetValue<long>(out var n) == true ? n : 0, Text(b["version"]), Text(b["b3sum"])))
            .Where(b => Regex.IsMatch(b.Key, @"^[0-9]{8}\.pmtiles\z") && Regex.IsMatch(b.Version, @"^4(\.[0-9]{1,6}){1,3}\z") && Regex.IsMatch(b.B3sum, @"^([0-9a-f]{64})?\z"))
            .MaxBy(b => b.Key, StringComparer.Ordinal);

    /// <summary>A downloaded JSON document; a JsonException on a repeated key, or on a key that is an unpaired surrogate escape.</summary>
    internal static JsonNode? Json(string json)
    {
        try { return JsonNode.Parse(json, null, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        catch (InvalidOperationException e) { throw new JsonException(e.Message, e); } // the key "\udc00": the repeated-key check reads it as a .NET string
    }

    /// <summary>A JSON string; "" for anything else, an unpaired surrogate escape included.</summary>
    internal static string Text(JsonNode? n)
    {
        try { return (n as JsonValue)?.TryGetValue<string>(out var s) == true ? s : ""; }
        catch (InvalidOperationException) { return ""; } // an unpaired surrogate escape ("\udc00"): valid JSON, no .NET string
    }

    static readonly string[] Units = ["B", "kB", "MB", "GB", "TB", "PB", "EB"];

    /// <summary>The archive size a dry run prints ("… for an archive size of 1.3 MB", SI units). It counts the tiles only:
    /// the file is a little larger. Null when the output has none.</summary>
    public static long? ParseDryRunSize(string output)
    {
        var m = Regex.Match(output, @"for an archive size of ([\d.]+) ?([kMGTPE]?B)\b");
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? (long)Math.Round(v * Math.Pow(1000, Array.IndexOf(Units, m.Groups[2].Value))) : null;
    }

    /// <summary>The percentage of a progress bar line ("fetching chunks  45% |█████     | (…)", its words before the number
    /// optional); null for any other line.</summary>
    public static int? ParsePercent(string line)
    {
        var m = Regex.Match(line, @"^[^\d|]*?(\d{1,3})% \|");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    static string Numbers(double[] v) => string.Join(",", v.Select(x => x.ToString("0.######", CultureInfo.InvariantCulture)));

    /// <summary>A go-pmtiles extract of the area up to <paramref name="maxZoom"/>: <see cref="MaxZoom"/> for a basemap, <see cref="OverlayZoom"/> for an Overture overlay.</summary>
    public static List<string> ExtractArgs(string source, string output, double[] bbox, bool dryRun, int maxZoom = MaxZoom)
    {
        List<string> a = ["extract", source, output, "--bbox=" + Numbers(bbox), $"--maxzoom={maxZoom}"];
        if (dryRun) a.Add("--dry-run");
        return a;
    }

    public static List<string> VerifyArgs(string file) => ["verify", file];

    /// <summary>The box around the points (min lon, min lat, max lon, max lat) with a margin of 10 % on each side, at least
    /// 0.05°, within valid coordinates; null with no points. An area across the antimeridian is not handled.</summary>
    public static double[]? PointsArea(IEnumerable<(double Lat, double Lon)> points)
    {
        var p = points.ToList();
        if (p.Count == 0) return null;
        var (w, s, e, n) = (p.Min(x => x.Lon), p.Min(x => x.Lat), p.Max(x => x.Lon), p.Max(x => x.Lat));
        var (dx, dy) = (Math.Max((e - w) * 0.1, 0.05), Math.Max((n - s) * 0.1, 0.05));
        return [Math.Round(Math.Max(-180, w - dx), 6), Math.Round(Math.Max(-85.0511, s - dy), 6), Math.Round(Math.Min(180, e + dx), 6), Math.Round(Math.Min(85.0511, n + dy), 6)];
    }

    /// <summary>The install.log line of a map LEXIS extracted. An extract has no published hash, so this line is the record
    /// of what was made and from what.</summary>
    public static string ExtractedLine(DateTimeOffset at, string file, long size, string sha256, Build b, double[] bbox, string tool) =>
        FormattableString.Invariant($"{at:yyyy-MM-dd HH:mm:ss} UTC\textracted\t{file}\t{size}\tsha256 {sha256}\t{b.Url}\tversion {b.Version}\tb3sum {b.B3sum}\tbbox {Numbers(bbox)}\tz0-{MaxZoom}\t{tool}\n");

    /// <summary>The install.log line of a file the examiner added, used where it is.</summary>
    public static string AddedLine(DateTimeOffset at, string path, long size, string sha256) =>
        FormattableString.Invariant($"{at:yyyy-MM-dd HH:mm:ss} UTC\tadded\t{path}\t{size}\tsha256 {sha256}\n");

    /// <summary>The install.log line of an Overture overlay LEXIS extracted: the file, its URL and release, the server's ETag and Last-Modified (a control character in them becomes a space, so they cannot split the line) and what its check read.</summary>
    public static string OverlayLine(DateTimeOffset at, string theme, string file, long size, string sha256, string url,
        string release, string? etag, string? lastModified, double[] bbox, string tilesVersion, string tool) =>
        FormattableString.Invariant($"{at:yyyy-MM-dd HH:mm:ss} UTC\toverture-{theme}\t{file}\t{size}\tsha256 {sha256}\t{url}\trelease {release}\tetag {Served(etag)}\tlast-modified {Served(lastModified)}\tbbox {Numbers(bbox)}\ttiles.version {tilesVersion}\t{tool}\n");

    internal static string Served(string? header) => string.IsNullOrEmpty(header) ? "-" : Regex.Replace(header, @"\p{Cc}", " ");

    /// <summary>Runs go-pmtiles without a shell and passes each line of its output: its log and its progress bar, which
    /// redraws itself with \r. Returns the exit code and the last lines that are not progress, with what it wrote to
    /// stderr. Killed on cancel.</summary>
    public static async Task<(int Code, string Tail)> Run(string exe, IEnumerable<string> args, string dir, Action<string>? line, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException($"{Path.GetFileName(exe)} did not start");
        using var kill = ct.Register(() => WhisperCpp.Kill(p));
        var err = p.StandardError.ReadToEndAsync(CancellationToken.None);
        var tail = new Queue<string>();
        var cur = new StringBuilder();
        var buf = new char[4096];
        for (int n; (n = await p.StandardOutput.ReadAsync(buf, CancellationToken.None)) > 0;)
            for (var i = 0; i < n; i++)
                if (buf[i] is '\r' or '\n') Flush(); else cur.Append(buf[i]);
        Flush();
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        var e = (await err).Trim();
        return (p.ExitCode, string.Join("\n", tail) + (e.Length > 0 ? "\n" + e : ""));

        void Flush()
        {
            if (cur.Length == 0) return;
            var s = cur.ToString();
            cur.Clear();
            line?.Invoke(s);
            if (s.Trim().Length == 0 || ParsePercent(s) is not null) return;
            tail.Enqueue(s);
            if (tail.Count > 5) tail.Dequeue();
        }
    }

    /// <summary>The map in <paramref name="path"/> when LEXIS can draw it: a PMTiles v3 of the Protomaps basemap, or an
    /// MBTiles of pictures (png, jpg, webp). Otherwise an InvalidDataException that says why. Its Sha256 is left empty.</summary>
    public static OfflineMap Inspect(string path, bool downloaded)
    {
        var id = Guid.NewGuid().ToString("N");
        var name = Path.GetFileNameWithoutExtension(path);
        if (path.EndsWith(".pmtiles", StringComparison.OrdinalIgnoreCase))
        {
            var h = ReadHeader(path);
            if (h.TileType != PmtilesHeader.Mvt) throw new InvalidDataException("its tiles are pictures (raster PMTiles): LEXIS draws vector PMTiles of the Protomaps basemap");
            if (!h.IsProtomapsBasemap) throw new InvalidDataException("its vector tiles are not the Protomaps basemap (no earth, water and roads layers)");
            return new(id, name, path, "pmtiles", downloaded, h.Bounds, h.MaxZoom, "", OfflineMaps.Attribution);
        }
        if (path.EndsWith(".mbtiles", StringComparison.OrdinalIgnoreCase))
        {
            MbTiles.Info i;
            try { i = MbTiles.Read(path); }
            catch (Microsoft.Data.Sqlite.SqliteException e) { throw new InvalidDataException("not a readable MBTiles file: " + e.Message, e); }
            if (i.Format is not ("png" or "jpg" or "jpeg" or "webp"))
                throw new InvalidDataException(i.Format == "pbf" ? "its tiles are vector (pbf MBTiles): LEXIS draws MBTiles of pictures (png, jpg, webp)"
                                                                 : $"its tile format \"{i.Format}\" is not png, jpg or webp");
            return new(id, i.Name.Length > 0 ? i.Name : name, path, "mbtiles", downloaded, i.Bounds, i.MaxZoom, "", i.Attribution);
        }
        throw new InvalidDataException("not a .pmtiles or .mbtiles file");
    }

    /// <summary>The header of an Overture overlay file once <see cref="Overture.Check"/> accepts it for <paramref name="theme"/>
    /// and <see cref="Pmtiles"/> can read it; otherwise an InvalidDataException that says why.</summary>
    public static PmtilesHeader InspectOverlay(string path, string theme)
    {
        var h = ReadHeader(path);
        Pmtiles.CheckCompression(h);
        Overture.Check(h, theme);
        return h;
    }

    static PmtilesHeader ReadHeader(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { return PmtilesHeader.Read(f); }
        catch (Exception e) when (e is EndOfStreamException or System.Text.Json.JsonException or InvalidOperationException) // InvalidOperation: brotli that does not decompress
        { throw new InvalidDataException("not a readable PMTiles file: " + e.Message, e); }
    }

    /// <summary>The SHA-256 of a map file, read without blocking others that read it.</summary>
    public static async Task<string> Sha256(string path, IProgress<long>? progress, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true);
        var buf = new byte[1 << 20];
        long got = 0;
        for (int n; (n = await f.ReadAsync(buf, ct)) > 0;)
        {
            sha.AppendData(buf, 0, n);
            progress?.Report(got += n);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }
}
