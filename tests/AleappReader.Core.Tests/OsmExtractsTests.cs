using System.Text.Json;

namespace AleappReader.Core.Tests;

public class OsmExtractsTests
{
    // A synthetic Geofabrik index (index-v1.json shape: MultiPolygon outlines, urls.pbf, iso3166-1:alpha2).
    static object Square(double w, double s, double e, double n) => new[] { new[] { new[] { w, s }, new[] { e, s }, new[] { e, n }, new[] { w, n }, new[] { w, s } } };

    static object Feature(string id, string url, object[] polygons, string[]? iso = null)
    {
        var p = new Dictionary<string, object> { ["id"] = id, ["name"] = id.ToUpperInvariant(), ["urls"] = new Dictionary<string, string> { ["pbf"] = url } };
        if (iso is not null) p["iso3166-1:alpha2"] = iso;
        return new { type = "Feature", properties = p, geometry = new { type = "MultiPolygon", coordinates = polygons } };
    }

    const string G = "https://download.geofabrik.de/";

    static readonly string Index = JsonSerializer.Serialize(new
    {
        type = "FeatureCollection",
        features = new[]
        {
            Feature("outer", G + "outer-latest.osm.pbf", [Square(0, 40, 10, 50)]),
            Feature("inner", G + "outer/inner-latest.osm.pbf", [Square(2, 42, 4, 44)]),
            Feature("country", G + "outer/country-latest.osm.pbf", [Square(5, 41, 9, 45)], ["XA", "XB"]),
            Feature("xa-small", G + "outer/xa-small-latest.osm.pbf", [Square(6, 42, 7, 43)], ["XA"]),
            Feature("evil", "https://evil.example/outer/evil-latest.osm.pbf", [Square(2.5, 42.5, 3.5, 43.5)], ["XC"]),
            Feature("dots", G + "outer/../dots-latest.osm.pbf", [Square(2.6, 42.6, 3.4, 43.4)]),
            // an L: lon 10..20, lat 0..10 without its upper right quarter (15..20, 5..10)
            Feature("ell", G + "ell-latest.osm.pbf", [new[] { new[] { new[] { 10.0, 0 }, new[] { 20.0, 0 }, new[] { 20.0, 5 }, new[] { 15.0, 5 }, new[] { 15.0, 10 }, new[] { 10.0, 10 }, new[] { 10.0, 0 } } }]),
            // a ring: 20..30 with a hole 24..26
            Feature("ring", G + "ring-latest.osm.pbf", [new[] {
                new[] { new[] { 20.0, 20 }, new[] { 30.0, 20 }, new[] { 30.0, 30 }, new[] { 20.0, 30 }, new[] { 20.0, 20 } },
                new[] { new[] { 24.0, 24 }, new[] { 26.0, 24 }, new[] { 26.0, 26 }, new[] { 24.0, 26 }, new[] { 24.0, 24 } } }]),
        },
    });

    [Fact]
    public void A_country_gets_the_smallest_extract_that_lists_it()
    {
        Assert.Equal("xa-small", OsmExtracts.ForCountry(Index, "XA")?.Id);
        Assert.Equal("country", OsmExtracts.ForCountry(Index, "xb")?.Id);
        Assert.Null(OsmExtracts.ForCountry(Index, "XC")); // its URL is not Geofabrik's
        Assert.Null(OsmExtracts.ForCountry(Index, "XD"));
    }

    [Fact]
    public void An_area_gets_the_smallest_extract_whose_outline_holds_it()
    {
        Assert.Equal("inner", OsmExtracts.ForArea(Index, [2.5, 42.5, 3.5, 43.5])?.Id); // evil and dots are refused
        Assert.Equal("outer", OsmExtracts.ForArea(Index, [1, 41, 5, 45])?.Id); // crosses inner's edge
        Assert.Equal("ell", OsmExtracts.ForArea(Index, [11, 1, 12, 2])?.Id);
        Assert.Null(OsmExtracts.ForArea(Index, [16, 6, 17, 7])); // in ell's box, outside its outline
        Assert.Equal("ring", OsmExtracts.ForArea(Index, [21, 21, 22, 22])?.Id);
        Assert.Null(OsmExtracts.ForArea(Index, [24.5, 24.5, 25.5, 25.5])); // in the hole
        Assert.Null(OsmExtracts.ForArea(Index, [9, 49, 11, 51])); // partly outside every outline
    }

    [Fact]
    public void An_index_LEXIS_cannot_read_gives_no_extract()
    {
        Assert.Null(OsmExtracts.ForArea("""{"type":"FeatureCollection","features":[{"properties":{"urls":"x"},"geometry":{"type":"MultiPolygon","coordinates":[[["a"]]]}}]}""", [1, 1, 2, 2]));
        Assert.Throws<JsonException>(() => OsmExtracts.ForArea("""{"features":[],"features":[]}""", [1, 1, 2, 2])); // a repeated key
    }

    [Fact]
    public void The_extract_keeps_its_published_file_name()
    {
        var x = OsmExtracts.ForCountry(Index, "XA")!;
        Assert.Equal("xa-small-latest.osm.pbf", x.FileName);
        Assert.Equal("XA-SMALL", x.Name);
    }

    [Fact]
    public void Md5_is_taken_only_for_the_file_named()
    {
        Assert.Equal("be3c9f9d6d7263518f2912c53939bf36", OsmExtracts.ParseMd5("be3c9f9d6d7263518f2912c53939bf36  italy-latest.osm.pbf\n", "italy-latest.osm.pbf"));
        Assert.Equal("be3c9f9d6d7263518f2912c53939bf36", OsmExtracts.ParseMd5("BE3C9F9D6D7263518F2912C53939BF36 *italy-latest.osm.pbf", "italy-latest.osm.pbf"));
        Assert.Null(OsmExtracts.ParseMd5("be3c9f9d6d7263518f2912c53939bf36  france-latest.osm.pbf\n", "italy-latest.osm.pbf"));
        Assert.Null(OsmExtracts.ParseMd5("be3c9f9d6d7263518f2912c53939bf3  italy-latest.osm.pbf\n", "italy-latest.osm.pbf"));
        Assert.Null(OsmExtracts.ParseMd5("<html>not found</html>", "italy-latest.osm.pbf"));
    }

    [Fact]
    public void The_install_log_line_names_the_source_and_both_hashes()
    {
        var line = OsmExtracts.RoadsLine(new DateTimeOffset(2026, 11, 9, 18, 0, 0, TimeSpan.Zero), @"C:\maps\IT-20261101.osm.pbf", 2100, "ab", "cd",
            G + "europe/italy-latest.osm.pbf", "\"e1\"\n", null, "2026-11-08 21:21 UTC");
        Assert.Equal("2026-11-09 18:00:00 UTC\tosm-roads\tC:\\maps\\IT-20261101.osm.pbf\t2100\tsha256 ab\tmd5 cd\t" + G + "europe/italy-latest.osm.pbf\tetag \"e1\" \tlast-modified -\tdata 2026-11-08 21:21 UTC\n", line);
    }
}
