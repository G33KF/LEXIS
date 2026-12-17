using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public class OfflineMapsTests
{
    [Fact]
    public void A_single_range_is_served_clamped_to_the_file_and_refused_when_not_satisfiable()
    {
        Assert.Equal(new ByteRange(0, 16383), ByteRange.Parse("bytes=0-16383", 1_000_000));
        Assert.Equal(new ByteRange(10, 99), ByteRange.Parse("bytes=10-5000", 100));   // end clamped to the last byte
        Assert.Equal(new ByteRange(90, 99), ByteRange.Parse("bytes=90-", 100));      // open-ended
        Assert.Null(ByteRange.Parse("bytes=100-200", 100));                          // starts beyond the end
        Assert.Null(ByteRange.Parse("bytes=50-40", 100));                            // backwards
        Assert.Null(ByteRange.Parse("bytes=0-" + ByteRange.Max, 1L << 40));          // one byte over 16 MiB
        Assert.Equal(ByteRange.Max, ByteRange.Parse("bytes=0-" + (ByteRange.Max - 1), 1L << 40)!.Value.Length);
        Assert.Null(ByteRange.Parse("bytes=0-1,5-6", 100));                          // several ranges
        Assert.Null(ByteRange.Parse("items=0-1", 100));
        Assert.Null(ByteRange.Parse("bytes=99999999999999999999-", 100));            // no overflow
    }

    [Fact]
    public void A_range_read_returns_those_bytes_and_the_file_length()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [.. Enumerable.Range(0, 100).Select(i => (byte)i)]);
            var p = OfflineMaps.ReadRange(path, "bytes=10-12")!;
            Assert.Equal(new byte[] { 10, 11, 12 }, p.Data);
            Assert.Equal((10L, 12L, 100L), (p.Start, p.End, p.Total));
            Assert.Null(OfflineMaps.ReadRange(path, "bytes=100-"));
        }
        finally { File.Delete(path); }
    }

    const string Basemap = """{"name":"Protomaps Basemap","version":"4.15.2","vector_layers":[{"id":"earth"},{"id":"water"},{"id":"roads"},{"id":"places"}]}""";

    /// <summary>A PMTiles v3 archive: header, then the metadata (compressed as <paramref name="compression"/> says); no tiles.</summary>
    internal static byte[] Pmtiles(int tileType, int compression, string? metadata, byte version = 3)
    {
        var json = metadata is null ? [] : Encoding.UTF8.GetBytes(metadata);
        var meta = compression switch
        {
            2 => Squeeze(json, s => new GZipStream(s, CompressionLevel.Fastest, true)),
            3 => Squeeze(json, s => new BrotliStream(s, CompressionLevel.Fastest, true)),
            _ => json,
        };
        var h = new byte[127];
        "PMTiles"u8.CopyTo(h);
        h[7] = version;
        BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(24), 127);
        BinaryPrimitives.WriteUInt64LittleEndian(h.AsSpan(32), (ulong)meta.Length);
        (h[97], h[98], h[99], h[100], h[101]) = ((byte)compression, 2, (byte)tileType, 0, 15);
        foreach (var (at, v) in new[] { (102, 12.40), (106, 43.89), (110, 12.52), (114, 43.99) }) // San Marino
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(at), (int)Math.Round(v * 1e7));
        return [.. h, .. meta];

        static byte[] Squeeze(byte[] b, Func<Stream, Stream> z)
        {
            var ms = new MemoryStream();
            using (var s = z(ms)) s.Write(b);
            return ms.ToArray();
        }
    }

    [Fact]
    public void A_pmtiles_header_gives_tiles_zooms_bounds_and_the_layers_of_its_metadata()
    {
        foreach (var compression in new[] { 1, 2, 3 }) // none, gzip, brotli
        {
            var h = PmtilesHeader.Read(new MemoryStream(Pmtiles(1, compression, Basemap)));
            Assert.Equal((PmtilesHeader.Mvt, 2, 0, 15), (h.TileType, h.TileCompression, h.MinZoom, h.MaxZoom));
            Assert.Equal([12.40, 43.89, 12.52, 43.99], h.Bounds);
            Assert.Equal(["earth", "water", "roads", "places"], h.Layers);
            Assert.True(h.IsProtomapsBasemap);
        }
        Assert.False(PmtilesHeader.Read(new MemoryStream(Pmtiles(2, 2, Basemap))).IsProtomapsBasemap);   // PNG tiles
        Assert.False(PmtilesHeader.Read(new MemoryStream(Pmtiles(1, 2, """{"vector_layers":[{"id":"earth"},{"id":"water"}]}"""))).IsProtomapsBasemap);
        Assert.False(PmtilesHeader.Read(new MemoryStream(Pmtiles(1, 1, null))).IsProtomapsBasemap);        // no metadata
        Assert.Equal(["earth"], PmtilesHeader.Read(new MemoryStream(Pmtiles(1, 2, """{"vector_layers":[{"id":"earth"},{"id":"\udc00"}]}"""))).Layers); // no .NET string
    }

    [Fact]
    public void Other_files_versions_and_zstd_metadata_are_refused()
    {
        var bad = Pmtiles(1, 1, Basemap);
        bad[0] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => PmtilesHeader.Read(new MemoryStream(bad)));
        Assert.Throws<InvalidDataException>(() => PmtilesHeader.Read(new MemoryStream(Pmtiles(1, 1, Basemap, version: 2))));
        Assert.Throws<InvalidDataException>(() => PmtilesHeader.Read(new MemoryStream(Pmtiles(1, 4, Basemap))));  // zstd
        Assert.Throws<EndOfStreamException>(() => PmtilesHeader.Read(new MemoryStream(new byte[50])));
    }

    /// <summary>An MBTiles file: metadata, and two tiles (a PNG at z12, a JPEG at z13), rows in TMS order.</summary>
    internal static string MbTilesFile(string dir, string format, bool maxzoom = true)
    {
        var path = Path.Combine(dir, $"t-{format}.mbtiles");
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        c.Exec("CREATE TABLE metadata (name TEXT, value TEXT); CREATE TABLE tiles (zoom_level INTEGER, tile_column INTEGER, tile_row INTEGER, tile_data BLOB);" +
            $"INSERT INTO metadata VALUES ('name','Test map'),('format','{format}'),('bounds','12.4,43.89,12.52,43.99'),('attribution','<a href=\"x\">© Test</a>')" +
            (maxzoom ? ",('maxzoom','12')" : "") + ";" +
            "INSERT INTO tiles VALUES (12, 2189, 2565, X'89504E470D0A1A0A'), (13, 1, 1, X'FFD8FF');");
        return path;
    }

    [Fact]
    public void An_mbtiles_file_gives_its_metadata_and_tiles_by_tms_row()
    {
        var dir = Directory.CreateTempSubdirectory("mbtiles").FullName;
        try
        {
            var path = MbTilesFile(dir, "png");
            var i = MbTiles.Read(path);
            Assert.Equal(("png", "Test map", "<a href=\"x\">© Test</a>", 12), (i.Format, i.Name, i.Attribution, i.MaxZoom));
            Assert.Equal([12.4, 43.89, 12.52, 43.99], i.Bounds);
            Assert.Equal("image/png", MbTiles.ContentType(MbTiles.Tile(path, 12, 2189, 2565)!));
            Assert.Equal("image/jpeg", MbTiles.ContentType(MbTiles.Tile(path, 13, 1, 1)!));
            Assert.Null(MbTiles.Tile(path, 12, 2189, 2566));                       // missing tile
            Assert.Equal(13, MbTiles.Read(MbTilesFile(dir, "jpg", maxzoom: false)).MaxZoom); // from the tiles
            Assert.Equal("pbf", MbTiles.Read(MbTilesFile(dir, "pbf")).Format);
            Assert.Equal("image/webp", MbTiles.ContentType([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8]));
            Assert.Equal("application/octet-stream", MbTiles.ContentType([1, 2, 3]));
        }
        finally { Directory.Delete(dir, true); }
    }

    static OfflineMap Map(string id, string path, string kind = "pmtiles", bool downloaded = true, string attribution = "") =>
        new(id, "Map " + id, path, kind, downloaded, [12.4, 43.89, 12.52, 43.99], 15, "", attribution);

    [Fact]
    public void Until_chosen_the_background_is_offline_the_first_map_or_none_never_online()
    {
        var maps = new[] { Map("p1", "a.pmtiles"), Map("p2", "b.pmtiles") };
        Assert.Equal("p1", OfflineMaps.Chosen(null, maps));
        Assert.Null(OfflineMaps.Chosen(null, [])); // none drawn, and None is a choice still to save
        Assert.Equal("""{"kind":"none"}""", OfflineMaps.Background(null, [], "en").Json);
        Assert.Equal("p2", OfflineMaps.Chosen("p2", maps));
        Assert.Equal(OfflineMaps.Online, OfflineMaps.Chosen(OfflineMaps.Online, maps)); // chosen by the examiner
    }

    [Fact]
    public void The_page_gets_the_background_chosen_by_id_and_a_missing_file_draws_none()
    {
        var file = Path.GetTempFileName();
        try
        {
            var maps = new[] { Map("p1", file), Map("m1", file, "mbtiles", false, "<b>© X</b>"), Map("gone", file + ".gone") };
            Assert.Equal(("""{"kind":"online"}""", (string?)null), OfflineMaps.Background(OfflineMaps.Online, maps, "it"));
            Assert.Equal(("""{"kind":"none"}""", (string?)null), OfflineMaps.Background(OfflineMaps.None, maps, "it"));
            Assert.Equal(("""{"kind":"none"}""", (string?)null), OfflineMaps.Background("unknown", maps, "it"));
            Assert.Equal(("""{"kind":"none"}""", file + ".gone"), OfflineMaps.Background("gone", maps, "it"));

            using (var p = System.Text.Json.JsonDocument.Parse(OfflineMaps.Background("p1", maps, "it").Json))
            {
                var r = p.RootElement;
                Assert.Equal("pmtiles", r.GetProperty("kind").GetString());
                Assert.Equal("https://aleappreader.tiles/p1/map.pmtiles", r.GetProperty("url").GetString());
                Assert.Equal((15, "it"), (r.GetProperty("maxZoom").GetInt32(), r.GetProperty("lang").GetString()));
                Assert.Equal("&#169; OpenStreetMap contributors &#183; Protomaps &#183; ESA WorldCover", r.GetProperty("attribution").GetString()); // HTML-encoded
            }
            using (var m = System.Text.Json.JsonDocument.Parse(OfflineMaps.Background("m1", maps, "it").Json))
            {
                Assert.Equal("https://aleappreader.tiles/m1/{z}/{x}/{-y}", m.RootElement.GetProperty("url").GetString());
                Assert.Equal("&lt;b&gt;&#169; X&lt;/b&gt;", m.RootElement.GetProperty("attribution").GetString()); // the file's text, never its HTML
            }
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Only_a_map_downloaded_into_the_maps_folder_has_its_file_deleted()
    {
        Assert.True(OfflineMaps.OwnsFile(Map("a", Path.Combine(OfflineMaps.Folder, "IT-20261101.pmtiles"))));
        Assert.False(OfflineMaps.OwnsFile(Map("b", Path.Combine(OfflineMaps.Folder, "IT-20261101.pmtiles"), downloaded: false)));
        Assert.False(OfflineMaps.OwnsFile(Map("c", @"D:\maps\IT.pmtiles")));                           // edited settings: not ours
        Assert.False(OfflineMaps.OwnsFile(Map("d", Path.Combine(OfflineMaps.Folder, "..", "x.pmtiles"))));
        Assert.False(OfflineMaps.OwnsFile(Map("e", "")));                                                 // path left empty by an edit
        Assert.False(OfflineMaps.OwnsFile(Map("f", "  ")));
    }

    [Fact]
    public void A_map_s_country_is_the_one_recorded_or_the_one_LEXIS_put_in_its_file_name()
    {
        var it = Map("a", Path.Combine(OfflineMaps.Folder, "IT-20261101.pmtiles"));
        Assert.Equal("IT", OfflineMaps.CountryOf(it));
        Assert.Equal("IT", OfflineMaps.CountryOf(it with { Path = Path.Combine(OfflineMaps.Folder, "IT-20261101-2.pmtiles") }));
        Assert.Equal("FR", OfflineMaps.CountryOf(it with { Country = "fr" }));
        Assert.Null(OfflineMaps.CountryOf(it with { Path = Path.Combine(OfflineMaps.Folder, "area-20261101.pmtiles") }));
        Assert.Null(OfflineMaps.CountryOf(it with { Downloaded = false }));   // a file the examiner added
        Assert.Null(OfflineMaps.CountryOf(it with { Path = null! }));
    }

    [Fact]
    public void A_journey_uses_the_road_data_of_the_smallest_map_holding_all_its_positions()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string F(string n) { var p = Path.Combine(dir, n); File.WriteAllText(p, ""); return p; }
            var big = Map("big", "x") with { Bounds = [6, 36, 19, 47], Roads = new(F("big.osm.pbf"), "", "", 0) };
            var small = Map("small", "y") with { Bounds = [12, 43, 13, 44], Roads = new(F("small.osm.pbf"), "", "", 0) };
            var gone = Map("gone", "z") with { Bounds = [12.4, 43.9, 12.5, 44], Roads = new(Path.Combine(dir, "missing.osm.pbf"), "", "", 0) };
            var none = Map("none", "w") with { Bounds = [12.4, 43.9, 12.5, 44] };
            OfflineMap[] maps = [big, small, gone, none, small with { Bounds = [1, 2] }];
            Assert.Equal(small.Roads!.Path, OfflineMaps.RoadsFor(maps, [(43.95, 12.45), (43.5, 12.9)]));
            Assert.Equal(big.Roads!.Path, OfflineMaps.RoadsFor(maps, [(43.95, 12.45), (45, 9)]));
            Assert.Null(OfflineMaps.RoadsFor(maps, [(43.95, 12.45), (48, 2)]));
            Assert.Null(OfflineMaps.RoadsFor([], [(43.95, 12.45)]));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Positions_no_installed_map_holds_are_the_ones_offered_for_a_download()
    {
        var file = Path.GetTempFileName();
        try
        {
            OfflineMap[] maps = [Map("it", file) with { Bounds = [6, 36, 19, 47] }, Map("gone", file + ".gone") with { Bounds = [-6, 41, 10, 52] },
                                 Map("bad", file) with { Bounds = [1, 2] }];
            (double, double)[] pts = [(41.9, 12.5), (48.85, 2.35), (47, 19)];
            Assert.Equal([(48.85, 2.35)], OfflineMaps.Uncovered(maps, pts)); // Paris: only the map whose file is gone holds it
            Assert.Equal(pts, OfflineMaps.Uncovered([], pts));
            Assert.Empty(OfflineMaps.Uncovered(maps, []));
        }
        finally { File.Delete(file); }
    }

    const string ToolUrl = "https://github.com/protomaps/go-pmtiles/releases/download/";

    [Fact]
    public void Go_pmtiles_comes_only_from_its_own_release_files_with_a_sha256()
    {
        var sha = new string('a', 64);
        var json = $$"""
        {"tag_name":"v1.31.2","assets":[
          {"name":"go-pmtiles_1.31.2_Darwin_arm64.zip","size":5,"digest":"sha256:{{sha}}","browser_download_url":"{{ToolUrl}}v1.31.2/go-pmtiles_1.31.2_Darwin_arm64.zip"},
          {"name":"go-pmtiles_1.31.2_Windows_x86_64.zip","size":17842310,"digest":"sha256:{{sha.ToUpperInvariant()}}","browser_download_url":"{{ToolUrl}}v1.31.2/go-pmtiles_1.31.2_Windows_x86_64.zip"}]}
        """;
        var d = OfflineMapSetup.ParseTool(json)!;
        Assert.Equal(("go-pmtiles_1.31.2_Windows_x86_64.zip", 17842310L, sha), (d.Name, d.Size, d.Sha256));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl, "https://elsewhere.example/")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl + "v1.31.2/", ToolUrl + "../../x/")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace($"\"digest\":\"sha256:{sha.ToUpperInvariant()}\",", "")));
        // the URL kept and logged is the text checked: a line break or a space Uri would drop or escape is refused
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace("Windows_x86_64.zip\"}", "Windows_x86_64.zip\\n\"}")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace("v1.31.2/go-pmtiles_1.31.2_Windows", "v1.31.2/go-pmtiles_1.31.2 _Windows")));
        // other shapes give no tool instead of an exception
        Assert.Null(OfflineMapSetup.ParseTool("""{"assets":[7,"x",null,[]]}"""));
        Assert.Null(OfflineMapSetup.ParseTool("""{"assets":[{"name":5,"digest":true,"browser_download_url":{}}]}"""));
        Assert.Null(OfflineMapSetup.ParseTool("""{"assets":{"name":"x"}}"""));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace("\"size\":17842310", "\"size\":\"x\"")));   // no size: nothing to check the download against
        // only <releases/download/>v<tag>/<the asset's name>: encoded separators, another file name or no tag are refused
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl + "v1.31.2/", ToolUrl + "..%2F..%2Fevil%2Frepo/")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl + "v1.31.2/", ToolUrl + "v1/%5C..%5C")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl + "v1.31.2/", ToolUrl)));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace("Windows_x86_64.zip\"}", "Windows_x86_64.zip?x=1\"}")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace("v1.31.2/go-pmtiles_1.31.2_Windows", "v1.31.2/go-pmtiles_1.31.3_Windows")));
        Assert.Null(OfflineMapSetup.ParseTool(json.Replace(ToolUrl + "v1.31.2/", ToolUrl + "v1.0.0/")));          // another release's folder
    }

    [Fact]
    public void Map_entries_an_edit_left_incomplete_are_dropped_and_own_no_file()
    {
        var ok = Map("a", Path.Combine(OfflineMaps.Folder, "IT-20261101.pmtiles"));
        Assert.Equal(new[] { ok }, OfflineMaps.Usable([null, ok, ok with { Path = null! }, ok with { Bounds = null! }, ok with { Id = null! }, ok with { Kind = null! }, ok with { Name = null! }]));
        Assert.Empty(OfflineMaps.Usable(null));
        Assert.False(OfflineMaps.OwnsFile(ok with { Path = Path.Combine(OfflineMaps.Folder, "x\0.pmtiles") }));
        // rooted without a drive: not resolved against the working drive into the maps folder
        Assert.False(OfflineMaps.OwnsFile(ok with { Path = Path.Combine(OfflineMaps.Folder[2..], "IT-20261101.pmtiles") }));
        Assert.False(OfflineMaps.OwnsFile(ok with { Path = @"C:\" + new string('a', 40000) }));   // PathTooLong: no exception
    }

    [Fact]
    public void A_saved_map_without_overlays_reads_with_none_and_one_with_them_round_trips()
    {
        const string older = """{"Id":"a","Name":"Map a","Path":"C:\\m\\IT.pmtiles","Kind":"pmtiles","Downloaded":true,"Bounds":[12.4,43.89,12.52,43.99],"MaxZoom":15,"Sha256":"","Attribution":""}""";
        var read = System.Text.Json.JsonSerializer.Deserialize<OfflineMap>(older)!;   // as Settings reads each entry (Readable)
        Assert.Equal((@"C:\m\IT.pmtiles", 15), (read.Path, read.MaxZoom));
        Assert.Null(read.Addresses);
        Assert.Null(read.Places);

        var full = read with
        {
            Addresses = new(@"C:\m\IT.addresses.pmtiles", new string('a', 64), "2026-10-21.0", 2_100_000_000),
            Places = new(@"C:\m\IT.places.pmtiles", new string('b', 64), "2026-10-21.0", 1_000_000_000),
        };
        var back = System.Text.Json.JsonSerializer.Deserialize<OfflineMap>(System.Text.Json.JsonSerializer.Serialize(full))!;
        Assert.Equal(full, back with { Bounds = full.Bounds });   // Bounds is an array: compared apart
        Assert.Equal(full.Bounds, back.Bounds);
    }

    [Fact]
    public void An_overlay_file_is_owned_only_directly_inside_the_maps_folder()
    {
        Assert.True(OfflineMaps.OwnsFile(Path.Combine(OfflineMaps.Folder, "IT-20261101.addresses.pmtiles")));
        Assert.False(OfflineMaps.OwnsFile(@"D:\maps\IT-20261101.places.pmtiles"));                         // edited settings: not ours
        Assert.False(OfflineMaps.OwnsFile(Path.Combine(OfflineMaps.Folder, "..", "x.places.pmtiles")));
        Assert.False(OfflineMaps.OwnsFile(Path.Combine(OfflineMaps.Folder, "x\0.places.pmtiles")));       // a NUL: no exception
        Assert.False(OfflineMaps.OwnsFile("IT-20261101.places.pmtiles"));                                    // relative
        Assert.False(OfflineMaps.OwnsFile((string)null!));                                                   // an edit left it null
    }

    [Fact]
    public void The_page_gets_the_places_overlay_by_map_id_only_when_its_file_is_there()
    {
        var file = Path.GetTempFileName();
        var places = PmtilesFixture.Write(PmtilesFixture.Archive([(14, 0, 0, new byte[] { 1 })], OvertureTests.PlacesMeta));
        var basemap = PmtilesFixture.Write(PmtilesFixture.Archive([(14, 0, 0, new byte[] { 1 })], Basemap));
        try
        {
            var data = new OfflineData(places, "", "2026-10-21.0", 0);
            var maps = new[] { Map("p1", file), Map("p2", file) with { Places = data }, Map("p3", file) with { Places = data with { Path = places + ".gone" } },
                               Map("p4", file) with { Places = data with { Path = basemap } } }; // fails the check: the basemap's pois, as without places
            var json = OfflineMaps.Background("p2", maps, "it").Json;
            var page = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            Assert.Equal("https://aleappreader.tiles/p2/map.pmtiles", (string?)page["url"]);
            Assert.Equal("https://aleappreader.tiles/p2/places.pmtiles", (string?)page["placesUrl"]);
            Assert.Equal("&#169; Overture Maps Foundation &#183; ANNCSU (Istat e Agenzia delle Entrate, CC BY 4.0)", (string?)page["overlayAttribution"]);
            Assert.DoesNotContain(Path.GetFileName(places), json);   // the page gets the map id, never a path
            foreach (var id in new[] { "p1", "p3", "p4" })
            {
                var plain = OfflineMaps.Background(id, maps, "it").Json;
                Assert.DoesNotContain("placesUrl", plain);
                Assert.DoesNotContain("overlayAttribution", plain);
            }
        }
        finally { File.Delete(file); File.Delete(places); File.Delete(basemap); }
    }

    [Fact]
    public void A_map_without_house_numbers_on_disk_has_no_geocoder()
    {
        var file = Path.GetTempFileName();
        try
        {
            var data = new OfflineData(file, "", "2026-10-21.0", 0);
            Assert.Null(OfflineMaps.Geocoder(Map("a", file)));
            Assert.Null(OfflineMaps.Geocoder(Map("a", file) with { Places = data }));                                // places alone give no address
            Assert.Null(OfflineMaps.Geocoder(Map("a", file) with { Addresses = data with { Path = file + ".gone" } }));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Overlays_that_fail_the_check_or_have_no_readable_header_are_refused_and_their_files_let_go()
    {
        var path = PmtilesFixture.Write(PmtilesFixture.Archive([(0, 0, 0, new byte[] { 1 })], Basemap));
        var empty = Path.GetTempFileName();
        try
        {
            var map = Map("a", path) with { Addresses = new(path, "", "2026-10-21.0", new FileInfo(path).Length) };
            Assert.Throws<InvalidDataException>(() => OfflineMaps.Geocoder(map));                                          // a basemap is not an address overlay
            Assert.Throws<InvalidDataException>(() => OfflineMaps.Geocoder(map with { Addresses = map.Addresses! with { Path = empty } })); // no header
            Assert.Throws<InvalidDataException>(() => OfflineMaps.Geocoder(map with { Places = new(empty, "", "2026-10-21.0", 0) }));      // places unreadable after the house numbers opened
            foreach (var f in new[] { path, empty }) File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None).Dispose(); // an archive left open would fail this
        }
        finally { File.Delete(path); File.Delete(empty); }
    }

    [Fact]
    public void The_newest_build_of_basemap_version_4_is_taken_and_odd_keys_are_skipped()
    {
        var b3 = "9f86" + new string('0', 60);
        var b = OfflineMapSetup.ParseBuilds($$"""
        [{"key":"20251020.pmtiles","size":1,"version":"4.13.0"},
         {"key":"20261101.pmtiles","size":139235644790,"version":"4.15.2","b3sum":"{{b3}}"},
         {"key":"20261102.pmtiles","size":3,"version":"5.0.0"},
         {"key":"20261103.pmtiles","size":3,"version":"4.15.2\tforged","b3sum":"{{b3}}"},
         {"key":"20261104.pmtiles","size":3,"version":"4.15.2","b3sum":"9f86\n2026-11-04 added"},
         {"key":"20261105.pmtiles","size":"x","version":4.16,"b3sum":["a"]},
         {"key":"20261106.pmtiles","size":3,"version":"4.15.2\n","b3sum":"{{b3}}"},
         {"key":"20261107.pmtiles","size":3,"version":"4.15.2","b3sum":"{{b3}}\n"},
         {"key":"20261108.pmtiles","size":3,"version":"4.15.2","b3sum":"\n"},
         {"key":"20261109.pmtiles\n","size":3,"version":"4.15.2"},
         {"key":"20261110.pmtiles","size":3,"version":"4.١٥"},
         7,
         {"key":"../x.pmtiles","size":4,"version":"4.15.3"},
         {"key":"20261031.pmtiles","size":2,"version":"4.15.2"}]
        """)!;
        Assert.Equal(("20261101.pmtiles", 139235644790L, "4.15.2", b3), (b.Key, b.Size, b.Version, b.B3sum));
        Assert.Equal("https://build.protomaps.com/20261101.pmtiles", b.Url);
        Assert.Equal("", OfflineMapSetup.ParseBuilds("""[{"key":"20261031.pmtiles","size":2,"version":"4.15.2"}]""")!.B3sum); // a build without a sum
        Assert.Null(OfflineMapSetup.ParseBuilds("[]"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => OfflineMapSetup.ParseBuilds("""[{"key":"20261031.pmtiles","key":"x","version":"4.15.2"}]"""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => OfflineMapSetup.ParseBuilds("""[{"\udc00":1,"key":"20261031.pmtiles","version":"4.15.2"}]""")); // a key no .NET string holds
    }

    [Fact]
    public void The_dry_run_size_and_the_progress_are_read_from_go_pmtiles_output()
    {
        var output = """
            2026/11/01 10:00:00 extract.go:300: fetching 3 dirs, 3 chunks, 2 requests
            2026/11/01 10:00:01 extract.go:452: Region tiles 812, result tile entries 812
            2026/11/01 10:00:01 extract.go:460: Extract transferred 1.4 MB (overfetch 0.05) for an archive size of 1.3 MB
            """;
        Assert.Equal(1_300_000L, OfflineMapSetup.ParseDryRunSize(output));
        Assert.Equal(4_200_000_000L, OfflineMapSetup.ParseDryRunSize("… for an archive size of 4.2 GB"));
        Assert.Equal(812L, OfflineMapSetup.ParseDryRunSize("… for an archive size of 812 B"));
        Assert.Null(OfflineMapSetup.ParseDryRunSize("Failed to extract, …"));
        Assert.Equal(45, OfflineMapSetup.ParsePercent("  45% |█████     | (12/27 MB, 3.4 MB/s) [3s:4s]"));
        Assert.Equal(100, OfflineMapSetup.ParsePercent(" 100% |██████████| (27/27 MB, 3.4 MB/s)"));
        Assert.Equal(37, OfflineMapSetup.ParsePercent("fetching chunks  37% |█████████           | (4.6/13 MB, 1.1 MB/s) [4s:8s]")); // go-pmtiles 1.31.2, as printed
        Assert.Null(OfflineMapSetup.ParsePercent("2026/11/01 10:00:00 extract.go:300: fetching 3 dirs"));
    }

    [Fact]
    public void Go_pmtiles_gets_an_argument_list_with_the_area_in_invariant_numbers()
    {
        var bbox = new[] { -10.5, 43.89, 12.52, 43.99 };
        Assert.Equal(["extract", "https://build.protomaps.com/20261101.pmtiles", @"C:\m\SM.part.pmtiles", "--bbox=-10.5,43.89,12.52,43.99", "--maxzoom=15", "--dry-run"],
            OfflineMapSetup.ExtractArgs("https://build.protomaps.com/20261101.pmtiles", @"C:\m\SM.part.pmtiles", bbox, dryRun: true));
        Assert.DoesNotContain("--dry-run", OfflineMapSetup.ExtractArgs("u", "o", bbox, dryRun: false));
        Assert.Equal(["verify", @"C:\m\SM.part.pmtiles"], OfflineMapSetup.VerifyArgs(@"C:\m\SM.part.pmtiles"));
    }

    [Fact]
    public void The_area_of_the_points_has_a_margin_and_stays_within_valid_coordinates()
    {
        Assert.Null(OfflineMapSetup.PointsArea([]));
        Assert.Equal([9.8, 40.7, 12.2, 44.3], OfflineMapSetup.PointsArea([(41, 10), (44, 12)])!); // 10 % of 2° and 3°
        Assert.Equal([11.95, 40.95, 12.05, 41.05], OfflineMapSetup.PointsArea([(41, 12)])!);       // at least 0.05°
        Assert.Equal([-180, -85.0511, 180, 85.0511], OfflineMapSetup.PointsArea([(-85, -179.9), (85, 179.9)])!);
    }

    [Fact]
    public void Install_log_lines_record_what_was_made_and_from_what()
    {
        var at = DateTimeOffset.Parse("2026-11-01T10:00:00Z");
        var b = new OfflineMapSetup.Build("20261101.pmtiles", 1, "4.15.2", "9f86");
        Assert.Equal("2026-11-01 10:00:00 UTC\textracted\tSM-20261101.pmtiles\t1234\tsha256 ab\thttps://build.protomaps.com/20261101.pmtiles\tversion 4.15.2\tb3sum 9f86\tbbox 12.4,43.89,12.52,43.99\tz0-15\tgo-pmtiles_1.31.2_Windows_x86_64.zip\n",
            OfflineMapSetup.ExtractedLine(at, "SM-20261101.pmtiles", 1234, "ab", b, [12.4, 43.89, 12.52, 43.99], "go-pmtiles_1.31.2_Windows_x86_64.zip"));
        Assert.Equal("2026-11-01 10:00:00 UTC\tadded\tD:\\maps\\x.mbtiles\t5\tsha256 cd\n", OfflineMapSetup.AddedLine(at, @"D:\maps\x.mbtiles", 5, "cd"));
    }

    [Fact]
    public void Go_pmtiles_is_unpacked_into_a_bin_folder_with_its_own_marker()
    {
        var dir = Directory.CreateTempSubdirectory("maps").FullName;
        try
        {
            var zip = Path.Combine(dir, "go-pmtiles_1.31.2_Windows_x86_64.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var f in new[] { "pmtiles.exe", "LICENSE", "README.md" })
                    using (var w = new StreamWriter(z.CreateEntry(f).Open())) w.Write(f);
            var exe = WhisperSetup.Unpack(zip, dir, "pmtiles.exe", OfflineMapSetup.Marker);
            Assert.Equal(Path.Combine(dir, "bin", "pmtiles.exe"), exe);
            Assert.Contains("go-pmtiles_1.31.2_Windows_x86_64.zip", File.ReadAllText(Path.Combine(dir, "bin", OfflineMapSetup.Marker)));
            File.Delete(Path.Combine(dir, "bin", OfflineMapSetup.Marker));
            Assert.Throws<AiException>(() => WhisperSetup.Unpack(zip, dir, "pmtiles.exe", OfflineMapSetup.Marker)); // not LEXIS's bin any more
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_runner_passes_each_output_line_and_returns_the_code_and_the_last_lines()
    {
        var lines = new List<string>();
        var (code, tail) = await OfflineMapSetup.Run("cmd.exe", ["/c", "echo one& echo  45% ^|x^|& echo two& exit /b 3"], Path.GetTempPath(), lines.Add, CancellationToken.None);
        Assert.Equal(3, code);
        Assert.Equal(["one", " 45% |x|", "two"], lines.Select(l => l.TrimEnd()));
        Assert.Equal("one\ntwo", tail.Replace("\r", "").TrimEnd()); // progress lines are left out of the tail
    }

    [Fact]
    public void A_file_is_kept_only_when_LEXIS_can_draw_it_and_says_why_not()
    {
        var dir = Directory.CreateTempSubdirectory("maps").FullName;
        try
        {
            string Write(string name, byte[] b) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, b); return p; }
            var pm = OfflineMapSetup.Inspect(Write("SM.pmtiles", Pmtiles(1, 2, Basemap)), downloaded: true);
            Assert.Equal(("SM", "pmtiles", true, 15, OfflineMaps.Attribution), (pm.Name, pm.Kind, pm.Downloaded, pm.MaxZoom, pm.Attribution));
            Assert.Matches("^[0-9a-f]{32}$", pm.Id);
            Assert.Contains("raster", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("r.pmtiles", Pmtiles(2, 2, Basemap)), false)).Message);
            Assert.Contains("Protomaps basemap", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("v.pmtiles", Pmtiles(1, 2, "{}")), false)).Message);
            var mb = OfflineMapSetup.Inspect(MbTilesFile(dir, "png"), downloaded: false);
            Assert.Equal(("Test map", "mbtiles", false, 12, "<a href=\"x\">© Test</a>"), (mb.Name, mb.Kind, mb.Downloaded, mb.MaxZoom, mb.Attribution));
            Assert.Contains("pbf", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(MbTilesFile(dir, "pbf"), false)).Message);
            Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("x.mbtiles", "not sqlite"u8.ToArray()), false));
            Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("x.zip", [1]), false));
            foreach (var odd in new[] { "[1]", """{"vector_layers":{"id":"earth"}}""", """{"vector_layers":[1,{"id":2},{"id":"earth"}]}""" }) // other shapes of metadata
                Assert.Contains("Protomaps basemap", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("o.pmtiles", Pmtiles(1, 1, odd)), false)).Message);
            Assert.Contains("not a readable", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("d.pmtiles", Pmtiles(1, 1, """{"name":"a","name":"b"}""")), false)).Message);
            var garbled = Pmtiles(1, 1, "not brotli at all");
            garbled[97] = 3; // said to be brotli
            Assert.Contains("not a readable", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.Inspect(Write("b.pmtiles", garbled), false)).Message);
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void Overlays_are_cut_from_the_mirror_with_the_same_arguments_at_zoom_14()
    {
        var bbox = new[] { 12.4, 43.89, 12.52, 43.99 };
        var mirror = Overture.Mirror("2026-10-21.0", Overture.Places);
        Assert.Equal(["extract", mirror, @"C:\m\SM.places.part.pmtiles", "--bbox=12.4,43.89,12.52,43.99", "--maxzoom=14", "--dry-run"],
            OfflineMapSetup.ExtractArgs(mirror, @"C:\m\SM.places.part.pmtiles", bbox, dryRun: true, maxZoom: OfflineMapSetup.OverlayZoom));
        Assert.Contains("--maxzoom=15", OfflineMapSetup.ExtractArgs("u", "o", bbox, dryRun: false)); // the basemap keeps its full detail
    }

    [Fact]
    public void The_install_log_line_of_an_overlay_records_its_file_release_server_headers_and_check()
    {
        var at = DateTimeOffset.Parse("2026-11-02T10:00:00Z");
        Assert.Equal("2026-11-02 10:00:00 UTC\toverture-addresses\tSM-20261101.addresses.pmtiles\t1234\tsha256 ab\thttps://tiles.overturemaps.org/2026-10-21.0/addresses.pmtiles\trelease 2026-10-21.0\tetag \"5c1f0d-245\"\tlast-modified Wed, 22 Oct 2026 08:00:00 GMT\tbbox 12.4,43.89,12.52,43.99\ttiles.version 1.1.4\tgo-pmtiles_1.31.2_Windows_x86_64.zip\n",
            OfflineMapSetup.OverlayLine(at, Overture.Addresses, "SM-20261101.addresses.pmtiles", 1234, "ab", "https://tiles.overturemaps.org/2026-10-21.0/addresses.pmtiles",
                "2026-10-21.0", "\"5c1f0d-245\"", "Wed, 22 Oct 2026 08:00:00 GMT", [12.4, 43.89, 12.52, 43.99], "1.1.4", "go-pmtiles_1.31.2_Windows_x86_64.zip"));
        var odd = OfflineMapSetup.OverlayLine(at, Overture.Places, "p", 1, "cd", "u", "2026-10-21.0", null, "a\tb\nc", [0, 0, 1, 1], "1.1.4", "t");
        Assert.Contains("\tetag -\tlast-modified a b c\t", odd); // none: "-"; a tab or line break from the server cannot split the line
        Assert.Equal(12, odd.Split('\t').Length);
        Assert.DoesNotContain("\n", odd[..^1]);
    }

    [Fact]
    public void An_overlay_file_is_kept_only_when_it_passes_the_overture_check()
    {
        var dir = Directory.CreateTempSubdirectory("maps").FullName;
        try
        {
            string Write(string name, byte[] b) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, b); return p; }
            byte[] Overlay(string meta, byte tiles = 2) { var b = Pmtiles(PmtilesHeader.Mvt, 2, meta); (b[98], b[101]) = (tiles, OfflineMapSetup.OverlayZoom); return b; }
            var h = OfflineMapSetup.InspectOverlay(Write("SM.addresses.pmtiles", Overlay(OvertureTests.AddressesMeta)), Overture.Addresses);
            Assert.Equal((14, "1.1.4"), (h.MaxZoom, Overture.TilesVersion(h)));
            Assert.Equal(["address"], h.Layers);
            Assert.Equal(["place"], OfflineMapSetup.InspectOverlay(Write("SM.places.pmtiles", Overlay(OvertureTests.PlacesMeta)), Overture.Places).Layers);
            Assert.Contains("zoom 15", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.InspectOverlay(Write("z.pmtiles", Pmtiles(PmtilesHeader.Mvt, 2, OvertureTests.AddressesMeta)), Overture.Addresses)).Message);
            Assert.Contains("layer place", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.InspectOverlay(Write("w.pmtiles", Overlay(OvertureTests.AddressesMeta)), Overture.Places)).Message);
            Assert.Contains("codes 2 and 3", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.InspectOverlay(Write("b.pmtiles", Overlay(OvertureTests.AddressesMeta, tiles: 3)), Overture.Addresses)).Message); // brotli tiles: Pmtiles.Open refuses them
            Assert.Contains("not a readable", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.InspectOverlay(Write("d.pmtiles", Overlay("""{"description":"a","description":"b"}""")), Overture.Addresses)).Message);
            Assert.Contains("not a readable", Assert.Throws<InvalidDataException>(() => OfflineMapSetup.InspectOverlay(Write("x.pmtiles", "not pmtiles"u8.ToArray()), Overture.Addresses)).Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_added_mbtiles_file_is_read_where_it_is_with_nothing_written_beside_it()
    {
        var dir = Directory.CreateTempSubdirectory("mb tiles #1 ").FullName; // a space and a # in the path: the URI escapes them
        try
        {
            var path = MbTilesFile(dir, "png");
            using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                c.Open();
                c.Exec("PRAGMA journal_mode=WAL");
            }
            Assert.Equal(["t-png.mbtiles"], Directory.EnumerateFiles(dir).Select(Path.GetFileName));
            Assert.Equal("Test map", MbTiles.Read(path).Name);
            Assert.NotNull(MbTiles.Tile(path, 12, 2189, 2565));
            Assert.Equal(["t-png.mbtiles"], Directory.EnumerateFiles(dir).Select(Path.GetFileName)); // no -wal, no -shm

            // a name with an escape in it is that very file, not the one the escape spells (a%41 is not aA)
            var named = Path.Combine(dir, "a%41b é%C3%A9.mbtiles");
            File.Move(path, named);
            File.Move(MbTilesFile(dir, "jpg"), Path.Combine(dir, "aAb éé.mbtiles"));
            Assert.Equal("png", MbTiles.Read(named).Format);
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_sha256_of_a_map_is_computed_with_progress()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, "abc"u8.ToArray());
            long seen = 0;
            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                await OfflineMapSetup.Sha256(path, new SyncProgress(n => seen = n), CancellationToken.None));
            Assert.Equal(3, seen);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Countries_have_four_names_and_a_valid_box_of_their_main_land()
    {
        var all = Countries.All;
        Assert.InRange(all.Count, 200, 300);
        Assert.All(all, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Iso));
            Assert.All(new[] { c.En, c.It, c.De, c.Fr }, n => Assert.False(string.IsNullOrWhiteSpace(n)));
            Assert.True(c.Bbox is [var w, var s, var e, var n] && w < e && s < n && w >= -180 && e <= 180 && s >= -85.06 && n <= 85.06, c.En);
        });
        bool In(Countries.Country c, double lat, double lon) => c.Bbox[0] <= lon && lon <= c.Bbox[2] && c.Bbox[1] <= lat && lat <= c.Bbox[3];
        var it = all.Single(c => c.Iso == "IT");
        Assert.Equal(("Italia", "Italien", "Italie"), (it.Name("it"), it.Name("de"), it.Name("fr")));
        Assert.True(In(it, 41.90, 12.50));   // Rome
        Assert.True(In(it, 38.12, 13.36));   // Palermo
        Assert.True(In(it, 39.22, 9.12));    // Cagliari
        var fr = all.Single(c => c.Iso == "FR");
        Assert.True(In(fr, 48.86, 2.35));    // Paris
        Assert.True(In(fr, 42.70, 9.45));    // Bastia, Corsica
        Assert.False(In(fr, 4.93, -52.33));  // Cayenne, French Guiana
        Assert.Contains(all, c => c.Iso == "SM");
    }

    sealed class SyncProgress(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }
}
