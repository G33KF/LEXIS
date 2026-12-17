using System.Text.Json;
using System.Text.Json.Nodes;

namespace AleappReader.Core.Tests;

public class OvertureTests
{
    /// <summary>The metadata of Overture's addresses.pmtiles of release 2026-10-21.0, without its attribution and build keys.</summary>
    public const string AddressesMeta = """{"vector_layers":[{"id":"address","fields":{"address_levels":"String","country":"String","id":"String","number":"String","postal_city":"String","postcode":"String","sources":"String","street":"String","unit":"String","version":"Number"},"minzoom":14,"maxzoom":14}],"description":"tiles.version=1.1.4","name":"Overture addresses","type":"overlay"}""";

    /// <summary>The metadata of Overture's places.pmtiles of release 2026-10-21.0, without its attribution and build keys.</summary>
    public const string PlacesMeta = """{"vector_layers":[{"id":"place","fields":{"@name":"String","addresses":"String","basic_category":"String","brand":"String","confidence":"Number","emails":"String","id":"String","names":"String","operating_status":"String","phones":"String","socials":"String","sources":"String","taxonomy":"String","version":"Number","websites":"String"},"minzoom":14,"maxzoom":14}],"description":"tiles.version=1.1.4","name":"Overture places","type":"overlay"}""";

    const string Release = "2026-10-21.0";

    static PmtilesHeader Header(string meta, int tileType = PmtilesHeader.Mvt, int maxZoom = 14) =>
        new(tileType, 2, 0, maxZoom, [-180, -85.0511287, 180, 85.0511287], JsonNode.Parse(meta));

    /// <summary>A theme catalog shaped like stac.overturemaps.org/2026-10-21.0/&lt;theme&gt;/catalog.json, its second link set to <paramref name="href"/>.</summary>
    static string ThemeCatalog(string theme, string href, string rel = "pmtiles") =>
        $$"""{"type":"Catalog","stac_version":"1.1.0","id":"{{theme}}","title":"{{theme}}","links":[{"href":"https://stac.overturemaps.org/catalog.json","rel":"root","type":"application/json","title":"Overture Releases"},{"href":"{{href}}","rel":"{{rel}}","type":"application/vnd.pmtiles","title":"PMTiles"},{"href":"https://stac.overturemaps.org/2026-10-21.0/{{theme}}/catalog.json","rel":"self","type":"application/json"}]}""";

    [Fact]
    public void The_latest_release_is_the_root_catalogs_own_field_in_overtures_shape_only()
    {
        const string root = """{"type":"Catalog","id":"Overture Releases","stac_version":"1.1.0","description":"All Overture Releases","links":[{"rel":"root","href":"https://stac.overturemaps.org/catalog.json","type":"application/json","title":"Overture Releases"},{"rel":"child","href":"https://stac.overturemaps.org/2026-09-23.1/catalog.json","type":"application/json","title":"2026-09-23.1 Overture Release"},{"rel":"child","href":"https://stac.overturemaps.org/2026-10-21.0/catalog.json","type":"application/json","title":"2026-10-21.0 Overture Release","latest":true}],"latest":"2026-10-21.0"}""";
        Assert.Equal(Release, Overture.ParseLatest(root));
        foreach (var bad in new[] { "{}", "[]", """{"latest":20261021}""", """{"latest":"2026-10-21"}""", """{"latest":"2026-10-21.0\n"}""",
                                    """{"latest":"../2026-10-21.0"}""", """{"latest":"2026-10-21.0/x"}""", """{"latest":"\u0662026-10-21.0"}""", """{"latest":"\udc00"}""" })
            Assert.Throws<InvalidDataException>(() => Overture.ParseLatest(bad));
        Assert.ThrowsAny<JsonException>(() => Overture.ParseLatest("""{"latest":"2026-10-21.0","latest":"2026-10-28.0"}"""));
        Assert.ThrowsAny<JsonException>(() => Overture.ParseLatest("""{"\udc00":1,"latest":"2026-10-21.0"}""")); // a key no .NET string holds
    }

    [Fact]
    public void The_theme_file_is_its_pmtiles_link_at_tiles_overturemaps_org_and_nothing_else()
    {
        foreach (var theme in new[] { Overture.Addresses, Overture.Places })
        {
            var url = $"https://tiles.overturemaps.org/{Release}/{theme}.pmtiles";
            Assert.Equal(url, Overture.ParsePmtilesLink(ThemeCatalog(theme, url), Release, theme));
        }
        foreach (var href in new[] {
                     "https://tiles.example.org/2026-10-21.0/addresses.pmtiles",          // another host
                     "http://tiles.overturemaps.org/2026-10-21.0/addresses.pmtiles",      // not https
                     "https://tiles.overturemaps.org/2026-10-21.0/../addresses.pmtiles",  // ..
                     "https://tiles.overturemaps.org/2026-10-21.0/addresses.pmtiles?x=1", // a query
                     "https://tiles.overturemaps.org/2026-10-21.0/addresses.pmtiles\\n",  // a line break, once the JSON is read
                     "https://tiles.overturemaps.org/2026-09-23.1/addresses.pmtiles",     // another release
                     "https://tiles.overturemaps.org/2026-10-21.0/places.pmtiles" })      // the other theme
            Assert.Throws<InvalidDataException>(() => Overture.ParsePmtilesLink(ThemeCatalog(Overture.Addresses, href), Release, Overture.Addresses));
        var right = $"https://tiles.overturemaps.org/{Release}/addresses.pmtiles";
        Assert.Throws<InvalidDataException>(() => Overture.ParsePmtilesLink(ThemeCatalog(Overture.Addresses, right, rel: "child"), Release, Overture.Addresses));
        Assert.ThrowsAny<JsonException>(() => Overture.ParsePmtilesLink($$"""{"links":[{"rel":"pmtiles","href":"{{right}}","href":"https://tiles.example.org/a.pmtiles"}]}""", Release, Overture.Addresses));
        Assert.Throws<ArgumentException>(() => Overture.ParsePmtilesLink(ThemeCatalog("buildings", right), Release, "buildings"));
        Assert.Throws<ArgumentException>(() => Overture.ParsePmtilesLink(ThemeCatalog(Overture.Addresses, right), "2026-10-21.0/..", Overture.Addresses));
    }

    [Fact]
    public void Urls_are_built_only_from_a_release_in_overtures_shape_and_a_theme_LEXIS_reads()
    {
        Assert.Equal("https://stac.overturemaps.org/2026-10-21.0/places/catalog.json", Overture.ThemeCatalogUrl(Release, Overture.Places));
        Assert.Equal("https://overturemaps-extras-us-west-2.s3.us-west-2.amazonaws.com/tiles/2026-10-21.0/addresses.pmtiles", Overture.Mirror(Release, Overture.Addresses));
        Assert.Throws<ArgumentException>(() => Overture.Mirror("2026-10-21.0/../x", Overture.Addresses));
        Assert.Throws<ArgumentException>(() => Overture.ThemeCatalogUrl(Release, "buildings"));
    }

    [Fact]
    public void The_tiles_version_is_read_from_the_description_and_only_1_x_is_accepted()
    {
        Assert.Equal("1.1.4", Overture.TilesVersion(Header(AddressesMeta)));
        Assert.Equal("1.2", Overture.TilesVersion(Header("""{"description":"tiles.version=1.2"}""")));
        foreach (var d in new[] { "tiles.version=2.0.0", "tiles.version=10.0", "tiles.version=1", "tiles.version=1.1.4\\n", "version=1.1.4", "" })
            Assert.Throws<InvalidDataException>(() => Overture.TilesVersion(Header($$"""{"description":"{{d}}"}""")));
        Assert.Throws<InvalidDataException>(() => Overture.TilesVersion(Header("""{"description":1}""")));
        Assert.Throws<InvalidDataException>(() => Overture.TilesVersion(new PmtilesHeader(PmtilesHeader.Mvt, 2, 0, 14, [0, 0, 0, 0], null)));
    }

    [Fact]
    public void An_overlay_needs_vector_tiles_to_zoom_14_tiles_version_1_and_its_layer_with_the_fields_LEXIS_reads()
    {
        Overture.Check(Header(AddressesMeta), Overture.Addresses);
        Overture.Check(Header(PlacesMeta), Overture.Places);
        Assert.Contains("vector tiles", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(AddressesMeta, tileType: 2), Overture.Addresses)).Message);
        Assert.Contains("zoom 15", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(AddressesMeta, maxZoom: 15), Overture.Addresses)).Message);
        Assert.Contains("1.x", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(AddressesMeta.Replace("=1.1.4", "=2.0.0")), Overture.Addresses)).Message);
        Assert.Contains("1.x", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(AddressesMeta.Replace("tiles.version=1.1.4", @"\udc00")), Overture.Addresses)).Message); // valid JSON, no .NET string
        Assert.Contains("layer address", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(PlacesMeta), Overture.Addresses)).Message); // the other theme's file
        Assert.Contains("layer place", Assert.Throws<InvalidDataException>(() => Overture.Check(Header(AddressesMeta), Overture.Places)).Message);
        foreach (var (meta, theme, field) in new[] { (AddressesMeta, Overture.Addresses, "street"), (AddressesMeta, Overture.Addresses, "number"), (AddressesMeta, Overture.Addresses, "address_levels"),
                                                     (PlacesMeta, Overture.Places, "@name"), (PlacesMeta, Overture.Places, "basic_category") })
            Assert.Throws<InvalidDataException>(() => Overture.Check(Header(meta.Replace($"\"{field}\"", $"\"x{field}\"")), theme));
        foreach (var meta in new[] { """{"description":"tiles.version=1.1.4"}""", """{"description":"tiles.version=1.1.4","vector_layers":[{"id":"address","fields":["street","number","address_levels"]}]}""" })
            Assert.Throws<InvalidDataException>(() => Overture.Check(Header(meta), Overture.Addresses));
        Assert.Throws<ArgumentException>(() => Overture.Check(Header(AddressesMeta), "buildings"));
    }

    /// <summary>The map colours an activity by whole underscore-separated words of its kind, the first group that matches
    /// winning: MapView's poiColors, read from its script and run with .NET's regex, which reads these patterns alike.</summary>
    [Theory]
    [InlineData("parking", "#1A8CBD"), InlineData("car_park", "#1A8CBD"), InlineData("bus_stop", "#1A8CBD"), InlineData("gas_station", "#1A8CBD")]
    [InlineData("fire_station", "#6A5B8F"), InlineData("police_station", "#6A5B8F"), InlineData("public_service", "#6A5B8F"), InlineData("barber", "#6A5B8F")]
    [InlineData("barber_shop", "#EF56BA"), InlineData("marketplace", "#EF56BA"), InlineData("beer_garden", "#CB6704"), InlineData("ice_cream_shop", "#CB6704")]
    [InlineData("doctors", "#F2567A"), InlineData("park", "#20834D"), InlineData("botanical_garden", "#20834D")]
    public void Map_colours_an_activity_by_whole_words_of_its_kind(string kind, string colour)
    {
        var script = File.ReadAllText(Path.Combine(LocTests.Src, "AleappReader.App", "Views", "MapView.xaml.cs"));
        var start = script.IndexOf("const poiColors", StringComparison.Ordinal);
        var end = script.IndexOf(".map(", start, StringComparison.Ordinal);
        Assert.StartsWith(".map(([w, c]) => [new RegExp('(^|_)(' + w + ')(_|$)'), c])", script[end..]); // the script's whole-word wrapper, the one built below
        var groups = System.Text.RegularExpressions.Regex.Matches(script[start..end], @"\['([a-z_|]+)', '(#[0-9A-F]{6})'\]")
            .Select(m => (re: new System.Text.RegularExpressions.Regex($"(^|_)({m.Groups[1].Value})(_|$)"), colour: m.Groups[2].Value)).ToList();
        Assert.NotEmpty(groups);
        Assert.Equal(colour, groups.FirstOrDefault(g => g.re.IsMatch(kind)).colour ?? "#6A5B8F");
    }
}
