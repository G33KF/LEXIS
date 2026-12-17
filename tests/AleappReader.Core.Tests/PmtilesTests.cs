using System.Buffers.Binary;

namespace AleappReader.Core.Tests;

public class PmtilesTests
{
    const string Meta = """{"vector_layers":[{"id":"address"}]}""";

    static void With(byte[] archive, Action<Pmtiles> check)
    {
        var path = PmtilesFixture.Write(archive);
        try
        {
            using var p = Pmtiles.Open(path);
            File.Delete(path); // opened with FileShare.Delete: a map deleted from the offline maps window while a map tab reads it
            check(p);          // goes, and the open archive still reads (with FileShare.Read only, the delete throws)
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Tile_ids_follow_the_hilbert_order_of_the_pmtiles_spec()
    {
        // reference values from the independent reader scripts_verify/pm.py
        Assert.Equal(0ul, Pmtiles.TileId(0, 0, 0));
        Assert.Equal(1ul, Pmtiles.TileId(1, 0, 0));
        Assert.Equal(2ul, Pmtiles.TileId(1, 0, 1));
        Assert.Equal(3ul, Pmtiles.TileId(1, 1, 1));
        Assert.Equal(4ul, Pmtiles.TileId(1, 1, 0));
        Assert.Equal(5ul, Pmtiles.TileId(2, 0, 0));
        Assert.Equal(19826267ul, Pmtiles.TileId(12, 2177, 1491));
        Assert.Equal(89478485ul, Pmtiles.TileId(14, 0, 0));       // the first z14 id
        Assert.Equal(317219803ul, Pmtiles.TileId(14, 8708, 5926)); // the z14 tile over Bologna
        Assert.Equal(357913940ul, Pmtiles.TileId(14, 16383, 0));   // the last z14 id
        Assert.Throws<ArgumentOutOfRangeException>(() => Pmtiles.TileId(1, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pmtiles.TileId(27, 0, 0));
    }

    [Fact]
    public void Tile_ids_round_trip_on_every_zoom_from_0_to_14()
    {
        var rnd = new Random(14);
        for (var z = 0; z <= 14; z++)
        {
            var n = 1 << z;
            foreach (var (x, y) in new[] { (0, 0), (n - 1, n - 1), (n - 1, 0), (n / 3, 2 * n / 3) }
                .Concat(Enumerable.Range(0, 50).Select(_ => (rnd.Next(n), rnd.Next(n)))))
                Assert.Equal((z, x, y), Pmtiles.FromTileId(Pmtiles.TileId(z, x, y)));
        }
        Assert.Equal((13, 8191, 0), Pmtiles.FromTileId(89478484));  // the last z13 id
        Assert.Equal((15, 0, 0), Pmtiles.FromTileId(357913941));    // the first z15 id
    }

    [Fact]
    public void A_root_only_archive_returns_each_tile_decompressed_and_null_for_a_missing_one()
    {
        byte[] a = "tile A"u8.ToArray(), b = "tile B"u8.ToArray();
        // ids 6, 7, 9; the tile at id 9 repeats id 6, so its entry points back to those bytes (an explicit offset, not "right after")
        With(PmtilesFixture.Archive([(2, 0, 2, a), (2, 1, 0, a), (2, 1, 1, b)], Meta), p =>
        {
            Assert.Equal(a, p.Tile(2, 1, 0));
            Assert.Equal(b, p.Tile(2, 1, 1));
            Assert.Equal(a, p.Tile(2, 0, 2));
            Assert.Null(p.Tile(2, 0, 0));  // id 5: before the first entry
            Assert.Null(p.Tile(2, 0, 1));  // id 8: a gap after a run of one
            Assert.Null(p.Tile(2, 0, 3));  // id 10: after the last entry
            Assert.Null(p.Tile(1, 0, 0));  // below the min zoom
            Assert.Null(p.Tile(3, 0, 0));  // above the max zoom
            Assert.Null(p.Tile(2, 4, 0));  // outside the grid
            Assert.Equal(["address"], p.Header.Layers);
        });
    }

    [Fact]
    public void A_leaf_archive_finds_its_tiles_through_the_leaf_directories()
    {
        var tiles = (from x in Enumerable.Range(0, 4) from y in Enumerable.Range(0, 4) where (x, y) != (1, 1)
                     select (Z: 2, X: x, Y: y, Tile: new byte[] { (byte)x, (byte)y })).ToList();
        With(PmtilesFixture.Archive(tiles, Meta, leaf: true), p =>
        {
            foreach (var (z, x, y, tile) in tiles) Assert.Equal(tile, p.Tile(z, x, y));
            Assert.Null(p.Tile(2, 1, 1)); // id 7: inside the first leaf's range, not in it
        });
    }

    [Fact]
    public void A_run_of_identical_tiles_serves_the_same_bytes_for_consecutive_ids()
    {
        byte[] sea = "sea"u8.ToArray(), land = "land"u8.ToArray();
        // ids 1, 2, 3 hold the same tile: one entry with run length 3; id 4 is another tile
        foreach (var leaf in new[] { false, true })
            With(PmtilesFixture.Archive([(1, 0, 0, sea), (1, 0, 1, sea), (1, 1, 1, sea), (1, 1, 0, land)], Meta, leaf), p =>
            {
                Assert.Equal(sea, p.Tile(1, 0, 0));
                Assert.Equal(sea, p.Tile(1, 0, 1));
                Assert.Equal(sea, p.Tile(1, 1, 1));
                Assert.Equal(land, p.Tile(1, 1, 0));
            });
    }

    [Fact]
    public void The_header_gives_where_the_directories_and_the_tile_data_start()
    {
        var h = new byte[127];
        "PMTiles"u8.CopyTo(h);
        h[7] = 3;
        foreach (var (at, v) in new[] { (8, 127L), (16, 300L), (40, 5_000L), (56, 0x1_2345_6789L) })
            BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(at), v);
        (h[97], h[98]) = (2, 1);
        var r = PmtilesHeader.Read(new MemoryStream(h));
        Assert.Equal((127L, 300L, 5_000L, 0x1_2345_6789L, 2, 1), (r.RootOffset, r.RootLength, r.LeafOffset, r.DataOffset, r.InternalCompression, r.TileCompression));
        var old = new PmtilesHeader(PmtilesHeader.Mvt, 2, 0, 15, [12.40, 43.89, 12.52, 43.99], null); // the six-value form still builds
        Assert.Equal((0L, 0L, 0L, 0L, 0), (old.RootOffset, old.RootLength, old.LeafOffset, old.DataOffset, old.InternalCompression));
    }

    [Fact]
    public void Brotli_or_zstd_compression_another_version_and_a_directory_outside_the_file_are_refused()
    {
        var good = PmtilesFixture.Archive([(1, 0, 0, "A"u8.ToArray())], Meta);
        Action<byte[]>[] spoil =
        [
            b => b[98] = 3,  // brotli tiles
            b => b[98] = 4,  // zstd tiles
            b => b[97] = 3,  // brotli metadata that does not decompress
            b => b[97] = 4,  // zstd directories and metadata
            b => { b[97] = 3; BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(32), 0); }, // brotli directories, no metadata: the header reads
            b => b[7] = 2,   // PMTiles version 2
            b => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16), 1L << 40), // a root directory past the end of the file
            b => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(24), 1UL << 63), // metadata at an offset no Seek takes
        ];
        foreach (var s in spoil)
        {
            var bad = (byte[])good.Clone();
            s(bad);
            var path = PmtilesFixture.Write(bad);
            try
            {
                Assert.Throws<InvalidDataException>(() => Pmtiles.Open(path));
                File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None).Dispose(); // fails if Open left the refused file open
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void A_directory_claiming_more_entries_than_its_bytes_hold_or_than_1M_is_refused_before_taking_memory_for_them()
    {
        // a count of 4M over 4 MB of zeros: an entry takes 4 varints of at least a byte, so these bytes hold 1M entries at most;
        // then 1M + 1 entries of a byte each, all valid: one more than a directory LEXIS keeps (1M entries, 32 MB)
        const int count = 4 << 20;
        byte[][] dirs = [[0x80, 0x80, 0x80, 0x02, .. new byte[count]], [0x81, 0x80, 0x40, .. Enumerable.Repeat((byte)1, 4 * ((1 << 20) + 1))]]; // the count as a varint, then the entries
        foreach (var dir in dirs)
        {
            var root = PmtilesFixture.Gzip(dir);
            var good = PmtilesFixture.Archive([(1, 0, 0, "A"u8.ToArray())], Meta);
            BinaryPrimitives.WriteInt64LittleEndian(good.AsSpan(8), good.Length); // the root moved to the end of the file
            BinaryPrimitives.WriteInt64LittleEndian(good.AsSpan(16), root.Length);
            var path = PmtilesFixture.Write([.. good, .. root]);
            try
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                Assert.Throws<InvalidDataException>(() => Pmtiles.Open(path));
                // inflating the 4 MB takes about 12 MB; three arrays of 4M numbers read before the bytes run out took 96 MB more, 1M + 1 entries 56 MB
                Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 48L << 20);
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void Tiles_read_from_several_threads_at_once_come_back_whole()
    {
        var tiles = (from x in Enumerable.Range(0, 8) from y in Enumerable.Range(0, 8)
                     select (Z: 3, X: x, Y: y, Tile: Enumerable.Repeat((byte)(x * 8 + y), 2000 + x * 8 + y).ToArray())).ToList();
        With(PmtilesFixture.Archive(tiles, Meta, leaf: true), p =>
            Parallel.For(0, 2000, i =>
            {
                var (z, x, y, tile) = tiles[i % tiles.Count];
                Assert.Equal(tile, p.Tile(z, x, y));
            }));
    }
}
