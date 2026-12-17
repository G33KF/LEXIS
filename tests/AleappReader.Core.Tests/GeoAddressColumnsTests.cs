namespace AleappReader.Core.Tests;

public class GeoAddressColumnsTests
{
    static IEnumerable<string> Found(params string[] headers) =>
        GeoAddressColumns.Find([.. headers.Select((h, i) => new ColumnInfo($"c{i}", h, null))]).Select(c => c.Display);

    [Fact]
    public void Device_address_columns_are_found_beside_a_latitude_longitude_pair()
    {
        // header lists as iLEAPP appleMapsSearchHistory, photosMetadata and Ph005HasLocations and ALEAPP hereWeGo write them
        Assert.Equal(["Short Address"], Found("Timestamp", "App", "Location", "Short Address", "Place Name", "Latitude", "Longitude", "Lat1", "Lon1"));
        Assert.Equal(["Postal Address"], Found("Timestamp", "Postal Address", "Postal Subadmin Area", "Postal Sublocality", "Latitude", "Longitude",
            "Moment Approx Latitude", "Moment Approx Longitude"));
        // Ph005's bplist_postal_address is the whole archive as JSON, not an address: photosMetadata's Postal Address gives it
        Assert.Empty(Found("zAsset-Latitude-1", "zAsset-Longitude-2",
            "zAddAssetAttr-Shifted Location Data-bplist_postal_address-10", "zAddAssetAttr-Reverse Location Data-HasDataIndicator-12",
            "zAddAssetAttr-Reverse Location Data-bplist_postal_address-13"));
        Assert.Equal(["ADDRESS"], Found("Saved", "Title", "ADDRESS", "Latitude", "Longitude", "Area"));   // any case
    }

    [Fact]
    public void Network_mail_and_word_addresses_are_not_device_addresses() =>
        Assert.Empty(Found("Latitude", "Longitude", "IP Address", "MAC Address", "E-mail Address", "Email Address", "Bluetooth Address",
            "Wi-Fi Address", "Three Word Address"));

    [Fact]
    public void The_name_of_another_pair_in_the_row_is_not_a_device_address() =>
        // iLEAPP photosGraphMoments: the name of the node the edge points to, at the second pair
        Assert.Empty(Found("Latitude", "Longitude", "Address (as stored)", "Address Latitude", "Address Longitude"));

    [Fact]
    public void In_a_row_with_two_pairs_the_address_columns_are_those_of_the_first_pair_GeoPairs_returns()
    {
        // iLEAPP foursquareSwarm: the venue's Address belongs to its Latitude/Longitude, not to the device's passive position
        var a = new ArtifactInfo
        {
            Category = "Locations", Name = "Checkins", TableName = "t",
            Columns = [.. new[] { "Venue", "Address", "Latitude", "Longitude", "Passive Latitude", "Passive Longitude" }.Select((h, i) => new ColumnInfo($"c{i}", h, null))],
        };
        Assert.Equal(["Latitude", "Passive Latitude"], GeoExtractor.GeoPairs(a).Select(p => p.Lat.Display));
        Assert.Equal(["Address"], GeoAddressColumns.Find(a.Columns).Select(c => c.Display));
        // the venue's Address goes with a valid venue position only, never with the Passive position alone
        Assert.Equal("Via Roma 1", GeoAddressColumns.Device(a, a.Columns, ["Cafe", "Via Roma 1", 45.46, 9.19, 45.47, 9.2]));
        Assert.Null(GeoAddressColumns.Device(a, a.Columns, ["Cafe", "Via Roma 1", null, null, 45.47, 9.2]));
        Assert.Null(GeoAddressColumns.Device(a, a.Columns, ["Cafe", "Via Roma 1", 0.0, 0.0, 45.47, 9.2]));
    }

    [Fact]
    public void Without_a_latitude_longitude_pair_no_column_is_a_device_address()
    {
        Assert.Empty(Found("Name", "Address", "Phone"));      // a contact
        Assert.Empty(Found("Latitude", "Short Address"));     // a latitude alone is no position
    }
}
