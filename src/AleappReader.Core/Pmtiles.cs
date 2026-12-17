using System.IO.Compression;

namespace AleappReader.Core;

/// <summary>A PMTiles v3 archive read in place: its directories, cached, and one tile at a time, decompressed.</summary>
public sealed class Pmtiles : IDisposable
{
    const int None = 1, Gzip = 2, MaxDepth = 4, MaxLeaves = 64, MaxEntries = 1 << 20; // a directory, the root included, and the leaf cache: 1M entries (32 MB) at most; the cache, 64 leaves
    const ulong Max = 16 << 20; // a directory or a tile, before and after decompression

    /// <summary>A directory entry: a run of identical tiles in the tile data, or (Run 0) a leaf directory.</summary>
    readonly record struct Entry(ulong Id, ulong Offset, ulong Length, ulong Run);

    readonly FileStream _file;
    readonly Entry[] _root;
    readonly Dictionary<ulong, Entry[]> _leaves = [];
    int _entries; // in _leaves

    public string Path { get; }
    public PmtilesHeader Header { get; }

    Pmtiles(string path, FileStream file)
    {
        Path = path;
        _file = file;
        Header = PmtilesHeader.Read(file);
        CheckCompression(Header);
        _root = Parse(Inflate(Read(Header.RootOffset, 0, (ulong)Header.RootLength), Header.InternalCompression));
    }

    /// <summary>InvalidDataException unless the directories and tiles of <paramref name="h"/> are not compressed or gzip, the ones <see cref="Open"/> reads.</summary>
    public static void CheckCompression(PmtilesHeader h)
    {
        if (h.InternalCompression is not (None or Gzip) || h.TileCompression is not (None or Gzip))
            throw new InvalidDataException($"PMTiles compressed with codes {h.InternalCompression} and {h.TileCompression}: LEXIS reads directories and tiles not compressed or gzip");
    }

    /// <summary>Opens an archive whose directories and tiles are not compressed or gzip; InvalidDataException otherwise. The
    /// file can still be deleted or replaced while it is open: it goes once the archive is disposed.</summary>
    public static Pmtiles Open(string path)
    {
        var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { return new(path, f); }
        catch (Exception e) when (e is EndOfStreamException or System.Text.Json.JsonException or InvalidOperationException) // InvalidOperation: brotli that does not decompress
        {
            f.Dispose();
            throw new InvalidDataException("not a readable PMTiles file: " + e.Message, e);
        }
        catch { f.Dispose(); throw; }
    }

    /// <summary>The tile at z/x/y, decompressed; null when the archive has no such tile. Safe to call from several threads.</summary>
    public byte[]? Tile(int z, int x, int y)
    {
        if (z < Header.MinZoom || z > Math.Min(Header.MaxZoom, 26) || (uint)x >= 1u << z || (uint)y >= 1u << z) return null;
        var id = TileId(z, x, y);
        var dir = _root;
        for (var depth = 0; depth < MaxDepth; depth++)
        {
            if (Find(dir, id) is not { } e) return null;
            if (e.Run > 0) return Inflate(Read(Header.DataOffset, e.Offset, e.Length), Header.TileCompression);
            dir = Leaf(e);
        }
        throw new InvalidDataException("PMTiles directories nested more than 4 deep");
    }

    /// <summary>The PMTiles id of a tile: the tiles of all lower zooms, then the tile's place on the Hilbert curve of its zoom.</summary>
    public static ulong TileId(int z, int x, int y)
    {
        if (z is < 0 or > 26 || (uint)x >= 1u << z || (uint)y >= 1u << z) throw new ArgumentOutOfRangeException(nameof(z), $"no tile {z}/{x}/{y}");
        long n = 1L << z, tx = x, ty = y, d = 0;
        for (var s = n / 2; s > 0; s /= 2)
        {
            long rx = (tx & s) > 0 ? 1 : 0, ry = (ty & s) > 0 ? 1 : 0;
            d += s * s * ((3 * rx) ^ ry);
            if (ry != 0) continue;
            if (rx == 1) (tx, ty) = (n - 1 - tx, n - 1 - ty);
            (tx, ty) = (ty, tx);
        }
        return ((1ul << 2 * z) - 1) / 3 + (ulong)d;
    }

    /// <summary>The zoom, x and y of a PMTiles tile id: the inverse of <see cref="TileId"/>.</summary>
    public static (int Z, int X, int Y) FromTileId(ulong id)
    {
        var first = 0ul;
        for (var z = 0; z <= 26; z++)
        {
            var count = 1ul << 2 * z;
            if (id - first >= count) { first += count; continue; }
            long t = (long)(id - first), x = 0, y = 0;
            for (var s = 1L; s < 1L << z; s *= 2)
            {
                long rx = 1 & (t / 2), ry = 1 & (t ^ rx);
                if (ry == 0)
                {
                    if (rx == 1) (x, y) = (s - 1 - x, s - 1 - y);
                    (x, y) = (y, x);
                }
                x += s * rx;
                y += s * ry;
                t /= 4;
            }
            return (z, (int)x, (int)y);
        }
        throw new ArgumentOutOfRangeException(nameof(id), "a tile id past zoom 26");
    }

    public void Dispose() => _file.Dispose();

    Entry[] Leaf(Entry e)
    {
        lock (_leaves)
        {
            if (_leaves.TryGetValue(e.Offset, out var cached)) return cached;
        }
        var dir = Parse(Inflate(Read(Header.LeafOffset, e.Offset, e.Length), Header.InternalCompression));
        lock (_leaves)
        {
            if (_leaves.Count >= MaxLeaves || _entries + dir.Length > MaxEntries) // ponytail: cleared when full; an LRU if lookups keep jumping across more than 64 leaves
            {
                _leaves.Clear();
                _entries = 0;
            }
            if (_leaves.TryAdd(e.Offset, dir)) _entries += dir.Length; // another thread may have parsed it meanwhile
        }
        return dir;
    }

    /// <summary>The bytes at start + offset, read under the lock; InvalidDataException when they are not all inside the file.</summary>
    byte[] Read(long start, ulong offset, ulong length)
    {
        lock (_file)
        {
            var size = (ulong)_file.Length;
            if ((ulong)start > size || offset > size - (ulong)start || length > Math.Min(size - (ulong)start - offset, Max))
                throw new InvalidDataException("a PMTiles directory entry points outside the file");
            var b = new byte[length];
            _file.Seek(start + (long)offset, SeekOrigin.Begin);
            _file.ReadExactly(b);
            return b;
        }
    }

    static byte[] Inflate(byte[] raw, int compression)
    {
        if (compression == None) return raw;
        using var z = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
        return EvidenceOrigin.ReadCapped(z, (long)Max, "a PMTiles directory or tile over 16 MB once decompressed");
    }

    /// <summary>A decompressed directory: the count, then the id deltas, run lengths, lengths and offsets, all varints.</summary>
    static Entry[] Parse(byte[] b)
    {
        var i = 0;
        var count = Varint(b, ref i);
        if (count > (ulong)(b.Length - i) / 4) throw new InvalidDataException("a PMTiles directory shorter than its count"); // an entry is 4 varints of a byte or more
        if (count > MaxEntries) throw new InvalidDataException("a PMTiles directory of more than 1M entries"); // go-pmtiles and planetiler write leaves of tens of thousands
        var n = (int)count;
        var (ids, runs, lengths) = (new ulong[n], new ulong[n], new ulong[n]);
        ulong id = 0;
        for (var k = 0; k < n; k++) ids[k] = id += Varint(b, ref i);
        for (var k = 0; k < n; k++) runs[k] = Varint(b, ref i);
        for (var k = 0; k < n; k++) lengths[k] = Varint(b, ref i);
        var dir = new Entry[n];
        for (var k = 0; k < n; k++)
        {
            var v = Varint(b, ref i); // 0: right after the previous entry, else the offset + 1
            if (v == 0 && k == 0) throw new InvalidDataException("a PMTiles directory whose first entry has no offset");
            dir[k] = new(ids[k], v == 0 ? dir[k - 1].Offset + dir[k - 1].Length : v - 1, lengths[k], runs[k]);
        }
        return dir;
    }

    /// <summary>The entry that holds the id, as in the PMTiles spec: an exact match, else the entry before it when its run or leaf covers it.</summary>
    static Entry? Find(Entry[] dir, ulong id)
    {
        int lo = 0, hi = dir.Length - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (dir[mid].Id < id) lo = mid + 1;
            else if (dir[mid].Id > id) hi = mid - 1;
            else return dir[mid];
        }
        return hi >= 0 && (dir[hi].Run == 0 || id - dir[hi].Id < dir[hi].Run) ? dir[hi] : null;
    }

    static ulong Varint(byte[] b, ref int i)
    {
        ulong v = 0;
        for (var shift = 0; shift < 64 && i < b.Length; shift += 7)
        {
            var x = b[i++];
            v |= (ulong)(x & 0x7F) << shift;
            if (x < 0x80) return v;
        }
        throw new InvalidDataException("a PMTiles directory cut short");
    }
}
