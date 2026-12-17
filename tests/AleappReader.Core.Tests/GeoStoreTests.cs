namespace AleappReader.Core.Tests;

public sealed class GeoStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    GeoStore New() => new(Path.Combine(_dir, GeoStore.FileName));

    // synthetic positions and addresses: no case data
    const string Key = "44.4938,11.3387", Other = "45.4642,9.19";
    static readonly DateTimeOffset At = new(2026, 11, 2, 10, 30, 0, TimeSpan.Zero);
    static readonly ArtifactInfo Places = new() { Category = "Locations", Name = "Places", TableName = "get_places", Columns = [] };

    static OfflineAddress Off(double distance = 3.5) => new("Via Esempio", "12", "B", "Bologna", "Bologna", "Emilia-Romagna", "IT",
        new CapResult("40121", CapQuality.Deduced, CapBasis.Places, 7, 8), distance, "00000000-0000-0000-0000-000000000001",
        ["it/countrywide"], "2026-10-21.0");

    static OnlineAddress On() => new(Key, At, "Via Esempio", "12", "40121", "Bologna", "Bologna", "Emilia-Romagna", "Italia",
        "12, Via Esempio, Bologna, Emilia-Romagna, 40121, Italia", "way", 123456789,
        "Data © OpenStreetMap contributors, ODbL 1.0. http://osm.org/copyright");

    [Fact]
    public void An_offline_address_reads_back_with_its_cap_quality_data_version_and_distance()
    {
        var s = New();
        var r = AddressRecord.Of(Off(), Key, At);
        Assert.Equal((AddressRecord.Offline, (CapQuality?)CapQuality.Deduced, "2026-10-21.0; GeoNames " + CapIt.Date, (double?)3.5),
            (r.Source, r.Cap, r.DataVersion, r.DistanceM));
        s.Save(r);
        var back = Assert.Single(s.Lookup(Key));
        Assert.Equal(r, back);
        var a = back.AsOffline()!;
        Assert.Equal("it/countrywide", Assert.Single(a.Datasets));
        Assert.Equal(Off() with { Datasets = a.Datasets }, a);       // every other member, the CAP result included
        Assert.Null(back.AsOnline());
    }

    [Fact]
    public void An_online_address_reads_back_whole_without_cap_quality_or_distance()
    {
        var s = New();
        var r = AddressRecord.Of(On());
        Assert.Equal((Key, AddressRecord.Online, (CapQuality?)null, "nominatim", (double?)null, At),
            (r.Key, r.Source, r.Cap, r.DataVersion, r.DistanceM, r.At));
        s.Save(r);
        var back = Assert.Single(s.Lookup(Key));
        Assert.Equal(r, back);
        Assert.Equal(On(), back.AsOnline());
        Assert.Null(back.AsOffline());
    }

    [Fact]
    public void Each_source_keeps_one_row_per_key_and_a_new_save_replaces_it()
    {
        var s = New();
        s.Save(AddressRecord.Of(Off(3.5), Key, At));
        s.Save(AddressRecord.Of(On()));
        s.Save(AddressRecord.Of(Off(9.25), Key, At.AddHours(1)));
        var all = s.Lookup(Key);
        Assert.Equal(new[] { AddressRecord.Offline, AddressRecord.Online }, all.Select(x => x.Source));
        Assert.Equal(AddressRecord.Of(Off(9.25), Key, At.AddHours(1)), all[0]);
        Assert.Empty(s.Lookup(Other));
    }

    [Fact]
    public void Has_answers_for_one_key_and_one_source()
    {
        var s = New();
        s.Save(AddressRecord.Of(Off(), Key, At));
        Assert.True(s.Has(Key, AddressRecord.Offline));
        Assert.False(s.Has(Key, AddressRecord.Online));
        Assert.False(s.Has(Other, AddressRecord.Offline));
    }

    [Fact]
    public void A_row_reference_is_the_table_and_row_id_and_a_media_reference_is_the_path()
    {
        Assert.Equal(new GeoRef("row", "get_places#42"), GeoRef.Row(Places, 42));
        Assert.Equal(new GeoRef("media", "DCIM/Camera/IMG_0001.jpg"), GeoRef.Media("DCIM/Camera/IMG_0001.jpg"));
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("sv-SE"); // its minus sign is U+2212: a saved link must not depend on it
            Assert.Equal("get_places#-1", GeoRef.Row(Places, -1).Id);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void A_record_links_to_one_key_and_the_keys_are_listed_by_kind()
    {
        var s = New();
        s.Link(GeoRef.Row(Places, 42), Key);
        s.Link(GeoRef.Row(Places, 42), Other);                       // linked again: the newer key
        s.Link(GeoRef.Media("DCIM/Camera/IMG_0001.jpg"), Key);
        var row = Assert.Single(s.Keys("row"));
        Assert.Equal(("get_places#42", Other), (row.Key, row.Value));
        var media = Assert.Single(s.Keys("media"));
        Assert.Equal(("DCIM/Camera/IMG_0001.jpg", Key), (media.Key, media.Value));
        Assert.Empty(s.Keys("other"));
    }

    [Fact]
    public void One_record_s_key_is_read_alone_by_kind_and_id()
    {
        var s = New();
        s.Link(GeoRef.Row(Places, 42), Key);
        s.Link(GeoRef.Row(Places, 42), Other);                       // linked again: the newer key
        s.Link(GeoRef.Media("get_places#42"), Key);                  // the same id of another kind
        Assert.Equal(Other, s.KeyOf(GeoRef.Row(Places, 42)));
        Assert.Equal(Key, s.KeyOf(GeoRef.Media("get_places#42")));
        Assert.Null(s.KeyOf(GeoRef.Row(Places, 43)));
    }

    [Fact]
    public void Reading_a_base_never_written_finds_nothing_and_creates_no_file()
    {
        var s = New();
        Assert.Empty(s.Lookup(Key));
        Assert.Empty(s.Keys("row"));
        Assert.Null(s.KeyOf(GeoRef.Row(Places, 42)));
        Assert.False(s.Has(Key, AddressRecord.Offline));
        Assert.False(File.Exists(s.Path));
    }

    [Fact]
    public void The_geo_base_sits_beside_the_case_and_is_never_the_evidence_database()
    {
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var path = GeoStore.For(s).Path;
        Assert.Equal(Path.Combine(s.RootDir, GeoStore.FileName), path);
        Assert.NotEqual(s.DbPath, path);
    }
}
