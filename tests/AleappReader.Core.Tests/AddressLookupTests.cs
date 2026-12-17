using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>"Get address" over fakes: a one-address Overture archive built here, a GeoStore in a temp folder, no network.</summary>
[Collection("Display settings")] // labels are checked in English, and LocTests switches the language
public class AddressLookupTests
{
    const string Release = "2026-10-21.0";
    const string Osm = "© OpenStreetMap contributors, ODbL";
    static readonly DateTimeOffset T0 = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero), T1 = T0.AddHours(1);

    // the metadata of Overture's addresses.pmtiles as published (release 2026-10-21.0, tiles.version 1.1.4)
    const string AddressesMeta = """{"vector_layers":[{"id":"address","fields":{"address_levels":"String","country":"String","id":"String","number":"String","postal_city":"String","postcode":"String","sources":"String","street":"String","unit":"String","version":"Number"},"minzoom":14,"maxzoom":14}],"attribution":"<a href=\"https://www.openstreetmap.org/copyright\" target=\"_blank\">&copy; OpenStreetMap</a> <a href=\"https://docs.overturemaps.org/attribution\" target=\"_blank\">&copy; Overture Maps Foundation</a>","description":"tiles.version=1.1.4","name":"Overture addresses","planetiler:buildtime":"2026-03-28T14:35:36.815Z","planetiler:githash":"0e5588c4a6e8c29a270a33afe8df62027d889604","planetiler:version":"0.10.2","type":"overlay"}""";

    // one invented address, tagged as Overture tags an ANNCSU address
    static readonly IReadOnlyDictionary<string, object> Tags = new Dictionary<string, object>
    {
        ["id"] = "00000000-0000-4000-8000-000000000001",
        ["street"] = "VIA DI PROVA",
        ["number"] = "7",
        ["country"] = "IT",
        ["address_levels"] = """[{"value":"Regione di Prova"},{"value":"Provincia di Prova"},{"value":"Comune di Prova"}]""",
        ["sources"] = """[{"resource":"it_countrywide","version":"896384","license":"CC-BY-4.0","record_id":"0000000000000001","update_time":"2026-09-18T19:19:46.662Z","provider":"open_addresses","property":"","dataset":"it/countrywide"}]""",
    };

    /// <summary>A z14 addresses archive with the one address at (lat, lon); the test deletes the file.</summary>
    static string Addresses(double lat, double lon)
    {
        const int z = 14, extent = 4096;
        var n = 1 << z;
        var fx = (lon + 180) / 360 * n;
        var rad = lat * Math.PI / 180;
        var fy = (1 - Math.Log(Math.Tan(rad) + 1 / Math.Cos(rad)) / Math.PI) / 2 * n;
        var (x, y) = ((int)fx, (int)fy);
        var layer = MvtFixture.Layer("address", [((int)((fx - x) * extent), (int)((fy - y) * extent), Tags)]);
        return PmtilesFixture.Write(PmtilesFixture.Archive([(z, x, y, MvtFixture.Tile(layer))], AddressesMeta));
    }

    static OfflineAddress Off(string? cap, CapQuality q, string street = "VIA DI PROVA", string? number = "7", string comune = "Comune di Prova") =>
        new(street, number, null, comune, "Provincia di Prova", "Regione di Prova", "IT",
            new CapResult(cap, q, q switch { CapQuality.Certain => CapBasis.Comune, CapQuality.Deduced => CapBasis.Places, _ => CapBasis.None },
                q == CapQuality.Deduced ? 7 : 0, q == CapQuality.Deduced ? 8 : 0),
            6.2, "00000000-0000-4000-8000-000000000001", ["it/countrywide"], Release);

    static OnlineAddress On(string key, string? road = "Via di Prova", string? number = "7", string? postcode = "40100", string? place = "Comune di Prova") =>
        new(key, T0, road, number, postcode, place, "Provincia di Prova", "Regione di Prova", "Italia", $"{number}, {road}, {place}", "way", 123456789,
            "Data © OpenStreetMap contributors, ODbL 1.0. http://osm.org/copyright");

    [Fact]
    public void The_offline_pass_answers_each_point_in_order_saves_each_key_once_and_links_every_record()
    {
        var dir = Directory.CreateTempSubdirectory("geo").FullName;
        var pm = Addresses(44.4938, 11.3387);
        try
        {
            var store = new GeoStore(Path.Combine(dir, GeoStore.FileName));
            var media = GeoRef.Media("DCIM/a.jpg");
            AddressPoint[] points =
            [
                new(44.4938, 11.3387, new GeoRef("row", "t#1")),
                new(44.49381, 11.33872, media, "Via di Prova 7"), // the same ~11 m key
                new(44.6, 11.6, null),                             // no address data there
            ];
            using (var addresses = Pmtiles.Open(pm))
            using (var geo = new ReverseGeocoder(addresses, null, CapIt.Default, Release))
            {
                var answers = AddressLookup.Offline(points, geo, store, T0);
                Assert.Equal(points, answers.Select(a => a.Point));
                Assert.Equal(answers[0].Key, answers[1].Key);
                Assert.Same(answers[0].Offline, answers[1].Offline);                                     // the key's lookup, reused
                var found = answers[0].Offline!.Address!;
                Assert.Equal(("VIA DI PROVA", "7", "Comune di Prova"), (found.Street, found.Number, found.Comune));
                Assert.All(answers.Take(2), a => Assert.Equal((found.Text, "offline"), (a.Best, a.Tag))); // offline before the device's
                Assert.True(answers[0].Incomplete);                                                      // no CAP for an unknown comune
                Assert.Null(answers[2].Offline?.Address);
                Assert.Equal(("", ""), (answers[2].Best, answers[2].Tag));
            }
            var key = GeoKey.Of(44.4938, 11.3387);
            var saved = Assert.Single(store.Lookup(key));
            Assert.Equal((AddressRecord.Offline, T0), (saved.Source, saved.At));
            Assert.Empty(store.Lookup(GeoKey.Of(44.6, 11.6)));
            Assert.Equal(key, store.Keys("row")["t#1"]);
            Assert.Equal(key, store.Keys(media.Kind)[media.Id]);
        }
        finally
        {
            File.Delete(pm);
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_later_pass_answers_from_the_store_and_adds_a_saved_online_answer()
    {
        var dir = Directory.CreateTempSubdirectory("geo").FullName;
        var pm = Addresses(44.4938, 11.3387);
        try
        {
            var store = new GeoStore(Path.Combine(dir, GeoStore.FileName));
            var key = GeoKey.Of(44.4938, 11.3387);
            AddressPoint[] points = [new(44.4938, 11.3387, null)];
            using (var addresses = Pmtiles.Open(pm))
            using (var geo = new ReverseGeocoder(addresses, null, CapIt.Default, Release))
            {
                var first = AddressLookup.Offline(points, geo, store, T0)[0];
                var again = AddressLookup.Offline(points, geo, store, T1)[0]; // saved: not looked up again
                Assert.Equal(first.Offline!.Address!.Text, again.Offline!.Address!.Text);
            }
            Assert.Equal(T0, Assert.Single(store.Lookup(key)).At);            // one row, still the first one
            var noData = AddressLookup.Offline(points, null, store, T1)[0];  // no offline data installed now
            Assert.Equal("offline", noData.Tag);
            var on = On(key);
            store.Save(AddressRecord.Of(on));
            var both = AddressLookup.Offline(points, null, store, T1)[0];
            Assert.Equal((on.Text, "online"), (both.Best, both.Tag));
            Assert.NotNull(both.Offline?.Address);                           // kept beside it, never merged
            Assert.Equal(2, store.Lookup(key).Count);
        }
        finally
        {
            File.Delete(pm);
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void An_answer_lacking_street_number_or_cap_is_incomplete_but_a_deduced_cap_counts()
    {
        var p = new AddressPoint(44.4938, 11.3387, null, "Via di Prova 7");
        var key = GeoKey.Of(p.Lat, p.Lon);
        AddressAnswer A(OfflineAddress? off, OnlineAddress? on = null) => new(p, key, off is null ? null : new OfflineResult(off, 1, false), on);
        Assert.False(A(Off("40100", CapQuality.Certain)).Incomplete);
        Assert.False(A(Off("40100", CapQuality.Deduced)).Incomplete);
        Assert.True(A(Off(null, CapQuality.Missing)).Incomplete);
        Assert.True(A(Off("40100", CapQuality.Certain, number: null)).Incomplete); // a street-only result
        Assert.True(A(Off("40100", CapQuality.Certain, street: "")).Incomplete);
        var device = A(null);
        Assert.True(device.Incomplete);                                            // the device's address alone
        Assert.Equal(("Via di Prova 7", "device"), (device.Best, device.Tag));
        Assert.True(new AddressAnswer(p, key, new OfflineResult(null, 3, false), null).Incomplete); // a stack
        var on = On(key);
        var online = A(Off(null, CapQuality.Missing), on);
        Assert.False(online.Incomplete);                                           // the online answer is the best one
        Assert.Equal((on.Text, "online"), (online.Best, online.Tag));
        Assert.True(A(Off("40100", CapQuality.Certain), on with { Postcode = null }).Incomplete);
        var none = new AddressAnswer(p with { Device = null }, key, null, null);
        Assert.Equal(("", ""), (none.Best, none.Tag));
    }

    [Fact]
    public void Pending_keys_are_the_incomplete_ones_not_yet_online_each_once_in_order_at_most_a_hundred_a_run()
    {
        var dir = Directory.CreateTempSubdirectory("geo").FullName;
        try
        {
            var store = new GeoStore(Path.Combine(dir, GeoStore.FileName));
            List<AddressAnswer> answers = [new(new AddressPoint(45, 12, null), GeoKey.Of(45, 12), new OfflineResult(Off("40100", CapQuality.Deduced), 1, false), null)];
            for (var i = 0; i < 150; i++)
            {
                var p = new AddressPoint(44 + i / 1000.0, 11, null);
                var a = new AddressAnswer(p, GeoKey.Of(p.Lat, p.Lon), new OfflineResult(null, 0, true), null);
                answers.AddRange([a, a]); // two points with one key
            }
            store.Save(AddressRecord.Of(On(GeoKey.Of(44, 11)))); // the first incomplete key went online in an earlier run
            var (send, left) = AddressLookup.Pending(answers, store);
            Assert.Equal(Enumerable.Range(1, Nominatim.MaxPerRun).Select(i => GeoKey.Of(44 + i / 1000.0, 11)), send);
            Assert.Equal(149 - Nominatim.MaxPerRun, left);
            // a key Nominatim had no address for is not sent again: the next run moves on
            store.Save(new AddressRecord(GeoKey.Of(44.001, 11), AddressRecord.NoOnline, "null", null, "nominatim", null, T0));
            (send, left) = AddressLookup.Pending(answers, store);
            Assert.Equal(Enumerable.Range(2, Nominatim.MaxPerRun).Select(i => GeoKey.Of(44 + i / 1000.0, 11)), send);
            Assert.Equal(148 - Nominatim.MaxPerRun, left);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Differences_compare_street_number_cap_and_comune_ignoring_accents_and_case_and_skip_what_one_side_lacks()
    {
        var key = GeoKey.Of(44.4938, 11.3387);
        var off = Off("40100", CapQuality.Deduced, street: "VIA DI PRÒVA", comune: "FORLÌ");
        Assert.Equal(["CAP"], AddressLookup.Differences(off, On(key, road: "Via di Prova", postcode: "40121", place: "Forli")));
        Assert.Empty(AddressLookup.Differences(off, On(key, road: "via di prova", postcode: "40100", place: "Forlì")));
        Assert.Equal(["street", "number", "comune"], AddressLookup.Differences(off, On(key, road: "Via Altra", number: "9", postcode: "40100", place: "Cesena")));
        Assert.Empty(AddressLookup.Differences(off with { Number = null }, On(key, road: null, number: "9", postcode: null, place: null)));
        // "7/A": the slash separates number and unit
        Assert.Empty(AddressLookup.Differences(Off("40100", CapQuality.Deduced) with { Unit = "A" }, On(key, number: "7/A")));
        Assert.Equal(["number"], AddressLookup.Differences(Off("40100", CapQuality.Deduced), On(key, number: "7/B")));
        // outside Italy the Italian name Nominatim gives is not compared with the local comune
        Assert.Empty(AddressLookup.Differences(Off("40100", CapQuality.Deduced, comune: "München") with { Country = "DE" }, On(key, place: "Monaco di Baviera")));
    }

    [Fact]
    public void Lines_show_the_device_then_offline_then_online_each_labelled_with_its_dates_and_the_differences()
    {
        var key = GeoKey.Of(44.4938, 11.3387);
        var off = Off("40100", CapQuality.Deduced);
        var on = On(key, postcode: "40121");
        var offline = AddressRecord.Of(off, key, T0);
        var lines = AddressLookup.Lines("Via di Prova 7", [AddressRecord.Of(on), offline]); // the order shown does not follow the list
        Assert.Equal(["Device", "Offline (indicative)", "Online"], lines.Select(l => l.Source));
        Assert.Equal("Via di Prova 7", lines[0].Text);
        Assert.Equal($"{off.Text} · 6 m from the matched address, for {key} · CAP: {off.Cap.Describe()} · data: {offline.DataVersion} · sources: it/countrywide", lines[1].Text);
        Assert.Equal($"{on.Text} · looked up {ValueFormatter.ShowTime(T0)} for {key} · OSM way 123456789 · {Osm} · differs from the offline result in: CAP", lines[2].Text);
        Assert.Equal(["Online"], AddressLookup.Lines(" ", [AddressRecord.Of(on)]).Select(l => l.Source)); // no device address, no offline result
    }

    [Fact]
    public void Attributions_name_each_source_and_each_address_dataset_used_once()
    {
        var key = GeoKey.Of(44.4938, 11.3387);
        var offline = AddressRecord.Of(Off("40100", CapQuality.Deduced), key, T0);
        var border = AddressRecord.Of(Off("47890", CapQuality.Certain) with { Datasets = ["it/countrywide", "sm/countrywide"] }, GeoKey.Of(43.94, 12.45), T0);
        var online = AddressRecord.Of(On(key));
        const string It = "Overture addresses dataset: it/countrywide", Sm = "Overture addresses dataset: sm/countrywide";
        Assert.Equal([Overture.Attribution, CapIt.Source, It, Osm], AddressLookup.Attributions([online, offline, offline]));
        Assert.Equal([Overture.Attribution, CapIt.Source, It, Sm, Osm], AddressLookup.Attributions([online, border, offline]));
        Assert.Equal([Osm], AddressLookup.Attributions([online, online]));
        Assert.Empty(AddressLookup.Attributions([]));
    }
}
