namespace AleappReader.Core.Tests;

public class ReverseGeocoderTests
{
    const int TX = 8707, TY = 5925;                   // a z14 tile; every feature in these tests is made up
    const string Release = "2026-10-21.0";

    [Fact]
    public void The_nearest_address_wins_and_takes_its_cap_from_the_places_on_its_street()
    {
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address",
            (2058, 2048, Address("a1", "VIA ROMA", "5", "/B", comune: "Bologna", province: "Bologna", region: "Emilia-Romagna")),
            (2100, 2048, Address("a2", "VIA VERDI", "1", comune: "Bologna", province: "Bologna", region: "Emilia-Romagna")))));
        var places = Write(14, OvertureTests.PlacesMeta, (TX, TY, Tile("place",
            (2070, 2048, Place("p1", "Bar Uno", 0.9, "Via Roma 7", "40121")),       // 5 m from a1
            (2090, 2060, Place("p2", "Forno Due", 0.9, "VIA ROMA 9/A", "40121")))));  // 15 m from a1
        try
        {
            using var g = Geocoder(addresses, places);
            var (lat, lon) = At(2048, 2048);
            var r = g.Find(lat, lon);
            Assert.Equal((1, false), (r.SharedBy, r.NoData));
            var a = r.Address!;
            Assert.Equal(("VIA ROMA", "5", "B", "Bologna", "Bologna", "Emilia-Romagna", "IT", "a1", Release),
                (a.Street, a.Number, a.Unit, a.Comune, a.Province, a.Region, a.Country, a.GersId, a.Release));
            Assert.Equal(new[] { "it/countrywide 2025-09-30" }, a.Datasets);           // the ANNCSU snapshot date
            Assert.InRange(a.DistanceM, 4.0, 4.6);                                     // 10 pixels of 0.43 m
            Assert.Equal(("40121", CapQuality.Deduced, CapBasis.Places), (a.Cap.Cap, a.Cap.Quality, a.Cap.Basis));
            Assert.Equal("VIA ROMA 5/B, 40121 Bologna (Bologna), Emilia-Romagna", a.Text);
            var (farLat, farLon) = At(2048, 2048, x: TX + 5);
            Assert.Equal(new OfflineResult(null, 0, true), g.Find(farLat, farLon));    // no tile around it: no offline data
        }
        finally { File.Delete(addresses); File.Delete(places); }
    }

    [Fact]
    public void A_map_whose_places_are_of_another_release_records_both_releases()
    {
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address", (2058, 2048, Address("a1", "VIA ROMA", "5")))));
        var places = Write(14, OvertureTests.PlacesMeta, (TX, TY, Tile("place", (2070, 2048, Place("p1", "Bar Uno", 0.9, "Via Roma 7", "40121")))));
        try
        {
            var map = new OfflineMap("m", "Map m", addresses, "pmtiles", true, [12.4, 43.89, 12.52, 43.99], 15, "", "")
                { Addresses = new(addresses, "", "2026-11-18.0", 0), Places = new(places, "", Release, 0) };
            var (lat, lon) = At(2048, 2048);
            foreach (var (m, release) in new[] { (map, "2026-11-18.0; places 2026-10-21.0"),
                                                 (map with { Places = map.Places! with { Release = "2026-11-18.0" } }, "2026-11-18.0"),
                                                 (map with { Places = null }, "2026-11-18.0") })
                using (var g = OfflineMaps.Geocoder(m)!) Assert.Equal(release, g.Find(lat, lon).Address!.Release);
        }
        finally { File.Delete(addresses); File.Delete(places); }
    }

    [Fact]
    public void An_address_carried_by_two_tiles_counts_once_and_is_not_a_stack()
    {
        var dup = Address("dup", "VIA ROMA", "5");
        var addresses = Write(14, OvertureTests.AddressesMeta,
            (TX, TY, Tile("address", (4100, 2048, dup), (3000, 2048, Address("other", "VIA VERDI", "1")))), // 4 pixels into the next tile: this tile's buffer
            (TX + 1, TY, Tile("address", (4, 2048, dup))));
        try
        {
            var (lat, lon) = At(4090, 2048);
            using (var archive = Pmtiles.Open(addresses))
                Assert.Single(new TileReader(archive, 14).Around(lat, lon, "address"), p => p.Point.Tags["id"] is "dup");
            using var g = Geocoder(addresses);
            var r = g.Find(lat, lon);
            Assert.Equal((1, "dup"), (r.SharedBy, r.Address?.GersId));
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void Decoded_tiles_stay_within_the_byte_budget_the_least_recently_used_going_first()
    {
        var tile = Tile("address", (2048, 2048, Address("a", "VIA ROMA", "5")));
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, tile), (TX + 3, TY, tile), (TX + 6, TY, tile)); // 3 apart: no tile in two blocks of 9
        try
        {
            using var archive = Pmtiles.Open(addresses);
            var source = new TileReader(archive, 14, budget: tile.Length * 5 / 2); // two of the three tiles
            MvtPoint Read(int x)
            {
                var (lat, lon) = At(2048, 2048, x: x);
                return source.Around(lat, lon, "address").Single().Point;
            }
            var (a, b, c) = (Read(TX), Read(TX + 3), Read(TX + 6));
            Assert.Same(b, Read(TX + 3)); // kept: decoded once
            Assert.Same(c, Read(TX + 6));
            Assert.NotSame(a, Read(TX));  // the first one went for the third: decoded again
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void An_address_farther_than_the_tiles_around_the_position_guarantee_is_no_answer()
    {
        // 1.9 km west, in the window; a nearer one 1.8 km east, in a tile the window does not read (one tile is 1.74 km here)
        var addresses = Write(14, OvertureTests.AddressesMeta,
            (TX - 1, TY, Tile("address", (3634, 2048, Address("west", "VIA ROMA", "5")))),
            (TX + 2, TY, Tile("address", (35, 2048, Address("east", "VIA VERDI", "1")))));
        try
        {
            using var g = Geocoder(addresses);
            var (lat, lon) = At(4000, 2048);
            Assert.Equal(new OfflineResult(null, 0, true), g.Find(lat, lon));
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void Addresses_on_one_position_are_a_stack_and_never_a_match()
    {
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address",
            (2050, 2048, Address("s1", "VIA ROMA", "5")),
            (2050, 2048, Address("s2", "VIA ROMA", "5", "A")),
            (2051, 2048, Address("s3", "VIA ROMA", "7")),          // 0.43 m away: the same position within 0.5 m
            (2300, 2048, Address("far", "VIA VERDI", "1")))));
        try
        {
            using var g = Geocoder(addresses);
            var (lat, lon) = At(2048, 2048);
            Assert.Equal(new OfflineResult(null, 3, false), g.Find(lat, lon));
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void An_address_without_a_number_reads_as_its_street()
    {
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address", (2050, 2048, Address("m1", "VIA ROMA", null)))));
        try
        {
            using var g = Geocoder(addresses);
            var (lat, lon) = At(2048, 2048);
            var a = g.Find(lat, lon).Address!;
            Assert.Null(a.Number);
            Assert.Equal(CapQuality.Missing, a.Cap.Quality);   // a comune GeoNames does not know, and no places
            Assert.Equal("VIA ROMA, Comune Inventato (Provincia Inventata), Regione Inventata", a.Text);
        }
        finally { File.Delete(addresses); }
    }

    [Theory]
    [InlineData("/B", "B")]
    [InlineData("^2", "2")]
    [InlineData(" 2A", "2A")]
    [InlineData("_", null)]
    public void A_unit_loses_its_leading_marks(string raw, string? unit)
    {
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address", (2050, 2048, Address("u1", "VIA ROMA", "5", raw)))));
        try
        {
            using var g = Geocoder(addresses);
            var (lat, lon) = At(2048, 2048);
            var a = g.Find(lat, lon).Address!;
            Assert.Equal(unit, a.Unit);
            Assert.StartsWith(unit is null ? "VIA ROMA 5," : $"VIA ROMA 5/{unit},", a.Text);
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void An_overlay_without_the_expected_fields_is_refused()
    {
        var tile = Tile("address", (2050, 2048, Address("a1", "VIA ROMA", "5")));
        var noNumber = Write(14, OvertureTests.AddressesMeta.Replace("\"number\":\"String\",", ""), (TX, TY, tile));
        var good = Write(14, OvertureTests.AddressesMeta, (TX, TY, tile));
        try
        {
            using (var a = Pmtiles.Open(noNumber))
                Assert.Throws<InvalidDataException>(() => new ReverseGeocoder(a, null, CapIt.Default, Release));
            using (var a = Pmtiles.Open(good))
            using (var p = Pmtiles.Open(good))                  // house numbers given as the places overlay
                Assert.Throws<InvalidDataException>(() => new ReverseGeocoder(a, p, CapIt.Default, Release));
        }
        finally { File.Delete(noNumber); File.Delete(good); }
    }

    [Fact]
    public void A_json_tag_with_an_unpaired_surrogate_escape_reads_as_absent()
    {
        // "\udc00" is valid JSON that no .NET string holds: the comune's value reads as absent, and the sources whose
        // property name carries one read as no sources
        var t = Address("a1", "VIA ROMA", "5", comune: @"\udc00").ToDictionary();
        t["sources"] = """[{"\ud800":"x","dataset":"it/countrywide"}]""";
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address", (2050, 2048, t))));
        try
        {
            using var g = Geocoder(addresses);
            var (lat, lon) = At(2048, 2048);
            var a = g.Find(lat, lon).Address!;
            Assert.Equal(("", "Provincia Inventata", "Regione Inventata"), (a.Comune, a.Province, a.Region));
            Assert.Empty(a.Datasets);
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void A_place_whose_freeform_is_too_long_for_an_address_gives_no_street()
    {
        // the first test's street and CAP; past 300 characters the street rule is not run (its scan grows with the square of a run of digits)
        var addresses = Write(14, OvertureTests.AddressesMeta, (TX, TY, Tile("address",
            (2058, 2048, Address("a1", "VIA ROMA", "5", comune: "Bologna", province: "Bologna", region: "Emilia-Romagna")))));
        try
        {
            foreach (var (freeform, fromPlaces) in new[] { ("Via Roma 7", true), ("Via Roma" + new string(' ', 300) + "7", false) })
            {
                var places = Write(14, OvertureTests.PlacesMeta, (TX, TY, Tile("place", (2070, 2048, Place("p1", "Bar Uno", 0.9, freeform, "40121")))));
                try
                {
                    using var g = Geocoder(addresses, places);
                    var (lat, lon) = At(2048, 2048);
                    Assert.Equal(fromPlaces, g.Find(lat, lon).Address!.Cap.Basis == CapBasis.Places);
                }
                finally { File.Delete(places); }
            }
        }
        finally { File.Delete(addresses); }
    }

    [Fact]
    public void The_poi_is_the_nearest_confident_place_within_the_click_radius()
    {
        var places = Write(14, OvertureTests.PlacesMeta, (TX, TY, Tile("place",
            (2052, 2048, Place("p1", "Bar Uno", 0.9)),
            (2049, 2048, Place("p2", "Bar Basso", 0.3)),       // nearer, below the confidence the map draws
            (2600, 2048, Place("p3", "Lontano", 0.9)))));
        try
        {
            using var archive = Pmtiles.Open(places);
            var (lat, lon) = At(2048, 2048);
            var p = PoiFinder.Nearest(new TileReader(archive, 14), true, lat, lon, 18, "it", Release)!;
            Assert.Equal(("Bar Uno", "cafe", "meta, Overture", "CDLA-Permissive-2.0", Release), (p.Name, p.Category, p.Dataset, p.License, p.Release));
            Assert.Equal(new[] { "+39 000 0000000" }, p.Phones);    // the empty phone is dropped
            Assert.Equal(new[] { "https://example.org/" }, p.Websites);
            Assert.Equal(new[] { "info@example.org" }, p.Emails);
            Assert.InRange(p.DistanceM, 1.5, 1.9);                  // 4 pixels
        }
        finally { File.Delete(places); }
    }

    [Fact]
    public void A_click_beyond_the_radius_or_below_zoom_16_finds_no_poi()
    {
        var places = Write(14, OvertureTests.PlacesMeta, (TX, TY, Tile("place", (2052, 2048, Place("p1", "Bar Uno", 0.9)))));
        try
        {
            using var archive = Pmtiles.Open(places);
            var source = new TileReader(archive, 14);
            var (lat, lon) = At(2048, 2048);
            Assert.Equal(12 * 156543.03392 / 65536, PoiFinder.RadiusM(0, 16), 9);
            Assert.InRange(PoiFinder.RadiusM(lat, 18), 5.0, 5.2);                      // 12 pixels at zoom 18 here
            Assert.NotNull(PoiFinder.Nearest(source, true, lat, lon, 18, "it", Release));
            Assert.Null(PoiFinder.Nearest(source, true, lat, lon, 15, "it", Release));  // the map draws none below 16
            var (farLat, farLon) = At(2100, 2048);                                       // 48 pixels: 20 m
            Assert.Null(PoiFinder.Nearest(source, true, farLat, farLon, 18, "it", Release));
        }
        finally { File.Delete(places); }
    }

    [Fact]
    public void Basemap_pois_take_the_name_in_the_language_and_count_from_the_zoom_they_are_drawn()
    {
        const int bx = TX * 2, by = TY * 2;                   // a z15 tile inside the z14 one
        var basemap = Write(15, """{"vector_layers":[{"id":"pois"}]}""", (bx, by, Tile("pois",
            (2058, 2048, new Dictionary<string, object> { ["name"] = "Museo", ["name:it"] = "Museo civico", ["kind"] = "museum", ["min_zoom"] = 14L }),
            (2050, 2048, new Dictionary<string, object> { ["name"] = "Edicola", ["kind"] = "newsagent", ["min_zoom"] = 18L }))));
        try
        {
            using var archive = Pmtiles.Open(basemap);
            var source = new TileReader(archive, 15);
            var (lat, lon) = At(2048, 2048, 15, bx, by);
            var p = PoiFinder.Nearest(source, false, lat, lon, 18, "it", null)!;        // the newsagent is drawn from zoom 19
            Assert.Equal(("Museo civico", "museum"), (p.Name, p.Category));
            Assert.Null(p.Dataset ?? p.License ?? p.Release);
            Assert.Empty(p.Phones);
            Assert.Equal("Museo", PoiFinder.Nearest(source, false, lat, lon, 18, "de", null)!.Name);
            Assert.Equal("Edicola", PoiFinder.Nearest(source, false, lat, lon, 19, "it", null)!.Name);
        }
        finally { File.Delete(basemap); }
    }

    /// <summary>The latitude and longitude of a pixel of a tile of extent 4096: the web-mercator inverse, written here as the oracle.</summary>
    static (double Lat, double Lon) At(double px, double py, int z = 14, int x = TX, int y = TY)
    {
        var n = 1 << z;
        return (Math.Atan(Math.Sinh(Math.PI * (1 - 2 * (y + py / 4096) / n))) * 180 / Math.PI, (x + px / 4096) / n * 360 - 180);
    }

    static string Write(int z, string metadata, params (int X, int Y, byte[] Tile)[] tiles) =>
        PmtilesFixture.Write(PmtilesFixture.Archive([.. tiles.Select(t => (z, t.X, t.Y, t.Tile))], metadata));

    static byte[] Tile(string layer, params (int X, int Y, IReadOnlyDictionary<string, object> Tags)[] points) =>
        MvtFixture.Tile(MvtFixture.Layer(layer, points));

    static ReverseGeocoder Geocoder(string addresses, string? places = null) =>
        new(Pmtiles.Open(addresses), places is null ? null : Pmtiles.Open(places), CapIt.Default, Release);

    static IReadOnlyDictionary<string, object> Address(string id, string street, string? number, string? unit = null,
        string comune = "Comune Inventato", string province = "Provincia Inventata", string region = "Regione Inventata")
    {
        var t = new Dictionary<string, object>
        {
            ["id"] = id, ["street"] = street, ["country"] = "IT",
            ["address_levels"] = $$"""[{"value":"{{region}}"},{"value":"{{province}}"},{"value":"{{comune}}"}]""",
            ["sources"] = """[{"license":"CC-BY-4.0","update_time":"2025-09-30T00:00:00Z","provider":"open_addresses","dataset":"it/countrywide"}]""",
        };
        if (number is not null) t["number"] = number;
        if (unit is not null) t["unit"] = unit;
        return t;
    }

    static IReadOnlyDictionary<string, object> Place(string id, string name, double confidence, string freeform = "Via Inventata 1", string postcode = "00000") =>
        new Dictionary<string, object>
        {
            ["id"] = id, ["@name"] = name, ["basic_category"] = "cafe", ["confidence"] = confidence,
            ["addresses"] = $$"""[{"country":"IT","freeform":"{{freeform}}","locality":"Bologna","postcode":"{{postcode}}"}]""",
            ["phones"] = """["+39 000 0000000",""]""",
            ["websites"] = """["https://example.org/"]""",
            ["emails"] = """["info@example.org"]""",
            ["sources"] = """[{"dataset":"meta","license":"CDLA-Permissive-2.0","property":""},{"dataset":"Overture","license":"CDLA-Permissive-2.0","property":"/properties/confidence"}]""",
        };
}
