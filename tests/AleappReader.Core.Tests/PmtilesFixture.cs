using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AleappReader.Core.Tests;

/// <summary>Synthetic PMTiles v3 archives built in memory, with gzip directories, metadata and tiles.</summary>
public static class PmtilesFixture
{
    /// <summary>An archive of these tiles, laid out header, root, metadata, leaves, tile data. Identical consecutive tiles become one
    /// run, identical tiles share their bytes, and with <paramref name="leaf"/> the entries go into two leaf directories.</summary>
    public static byte[] Archive(IReadOnlyList<(int Z, int X, int Y, byte[] Tile)> tiles, string metadataJson, bool leaf = false)
    {
        var data = new MemoryStream();
        var stored = new Dictionary<string, (long Offset, long Length)>();
        var entries = new List<(ulong Id, long Offset, long Length, long Run)>();
        foreach (var (id, tile) in tiles.Select(t => (Id: Pmtiles.TileId(t.Z, t.X, t.Y), t.Tile)).OrderBy(t => t.Id))
        {
            var key = Convert.ToBase64String(tile);
            if (!stored.TryGetValue(key, out var slot))
            {
                var gz = Gzip(tile);
                stored[key] = slot = (data.Length, gz.Length);
                data.Write(gz);
            }
            if (entries.Count > 0 && entries[^1] is var last && last.Id + (ulong)last.Run == id && (last.Offset, last.Length) == slot)
                entries[^1] = (last.Id, last.Offset, last.Length, last.Run + 1);
            else entries.Add((id, slot.Offset, slot.Length, 1));
        }

        var leaves = new MemoryStream();
        byte[] root;
        if (!leaf) root = Encode(entries);
        else
        {
            var pointers = new List<(ulong Id, long Offset, long Length, long Run)>();
            foreach (var part in entries.Chunk(Math.Max(1, (entries.Count + 1) / 2)))
            {
                var dir = Encode(part);
                pointers.Add((part[0].Id, leaves.Length, dir.Length, 0)); // run length 0: a leaf directory
                leaves.Write(dir);
            }
            root = Encode(pointers);
        }

        var meta = Gzip(Encoding.UTF8.GetBytes(metadataJson));
        var h = new byte[127];
        "PMTiles"u8.CopyTo(h);
        h[7] = 3;
        var at = 127L;
        foreach (var (field, length) in new[] { (8, root.LongLength), (24, meta.LongLength), (40, leaves.Length), (56, data.Length) })
        {
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(field), at);
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(field + 8), length);
            at += length;
        }
        var zooms = tiles.Select(t => t.Z).DefaultIfEmpty().ToList();
        (h[96], h[97], h[98], h[99], h[100], h[101]) = (1, 2, 2, PmtilesHeader.Mvt, (byte)zooms.Min(), (byte)zooms.Max()); // clustered, gzip, gzip
        foreach (var (field, e7) in new[] { (102, -1_800_000_000), (106, -850_000_000), (110, 1_800_000_000), (114, 850_000_000) })
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(field), e7);
        return [.. h, .. root, .. meta, .. leaves.ToArray(), .. data.ToArray()];
    }

    /// <summary>The archive written to a new temp .pmtiles file; the test deletes it.</summary>
    public static string Write(byte[] archive)
    {
        var path = Path.Combine(Path.GetTempPath(), $"lexis-{Guid.NewGuid():N}.pmtiles");
        File.WriteAllBytes(path, archive);
        return path;
    }

    /// <summary>A gzip directory: count, id deltas, run lengths, lengths, then offsets (0: right after the previous entry, else offset + 1).</summary>
    static byte[] Encode(IReadOnlyList<(ulong Id, long Offset, long Length, long Run)> entries)
    {
        var d = new MemoryStream();
        Varint(d, (ulong)entries.Count);
        for (var i = 0; i < entries.Count; i++) Varint(d, entries[i].Id - (i > 0 ? entries[i - 1].Id : 0));
        foreach (var e in entries) Varint(d, (ulong)e.Run);
        foreach (var e in entries) Varint(d, (ulong)e.Length);
        for (var i = 0; i < entries.Count; i++)
            Varint(d, i > 0 && entries[i].Offset == entries[i - 1].Offset + entries[i - 1].Length ? 0 : (ulong)entries[i].Offset + 1);
        return Gzip(d.ToArray());
    }

    public static byte[] Gzip(byte[] b)
    {
        var ms = new MemoryStream();
        using (var z = new GZipStream(ms, CompressionLevel.Fastest, true)) z.Write(b);
        return ms.ToArray();
    }

    static void Varint(Stream s, ulong v)
    {
        for (; v >= 0x80; v >>= 7) s.WriteByte((byte)(v | 0x80));
        s.WriteByte((byte)v);
    }
}
