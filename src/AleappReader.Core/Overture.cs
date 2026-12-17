using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>House numbers and places of the Overture Maps Foundation, one PMTiles archive per theme and release, resolved from the STAC catalog each time (a release is deleted 60 days after it is published) and read only when its header and metadata are the ones LEXIS knows.</summary>
public static class Overture
{
    public const string CatalogUrl = "https://stac.overturemaps.org/catalog.json";
    public const string Addresses = "addresses", Places = "places";
    public const string Attribution = "© Overture Maps Foundation · ANNCSU (Istat e Agenzia delle Entrate, CC BY 4.0)";

    /// <summary>Each theme's layer and the fields LEXIS reads from it.</summary>
    static readonly Dictionary<string, (string Layer, string[] Fields)> Themes = new()
    {
        [Addresses] = ("address", ["street", "number", "address_levels"]),
        [Places] = ("place", ["@name", "basic_category"]),
    };

    /// <summary>A release in Overture's shape (2026-10-21.0): [0-9], not \d, which takes any script's digits; \z, not $, which lets a final line break through.</summary>
    static bool IsRelease(string s) => Regex.IsMatch(s, @"^[0-9]{4}-[0-9]{2}-[0-9]{2}\.[0-9]+\z");

    /// <summary>"release/theme", so that no URL is ever built from anything else; an ArgumentException otherwise.</summary>
    static string Key(string release, string theme) =>
        IsRelease(release) && Themes.ContainsKey(theme) ? $"{release}/{theme}" : throw new ArgumentException($"not an Overture release and theme LEXIS reads: {release} {theme}");

    static JsonObject? Json(string s) => OfflineMapSetup.Json(s) as JsonObject;

    public static string ThemeCatalogUrl(string release, string theme) => $"https://stac.overturemaps.org/{Key(release, theme)}/catalog.json";

    /// <summary>The S3 mirror of the theme's file, with the same ETag, which go-pmtiles reads because tiles.overturemaps.org refuses a request without LEXIS's User-Agent.</summary>
    public static string Mirror(string release, string theme) => $"https://overturemaps-extras-us-west-2.s3.us-west-2.amazonaws.com/tiles/{Key(release, theme)}.pmtiles";

    /// <summary>The root catalog's top-level "latest" release; an InvalidDataException when it has none in Overture's shape, a JsonException on a repeated key.</summary>
    public static string ParseLatest(string catalogJson) =>
        OfflineMapSetup.Text(Json(catalogJson)?["latest"]) is var r && IsRelease(r) ? r : throw new InvalidDataException(Loc.T("the Overture catalog names no release LEXIS can read"));

    /// <summary>The theme's file when the theme catalog links it with rel "pmtiles" at exactly https://tiles.overturemaps.org/&lt;release&gt;/&lt;theme&gt;.pmtiles (no other host, "..", query or line break); an InvalidDataException otherwise, a JsonException on a repeated key.</summary>
    public static string ParsePmtilesLink(string themeCatalogJson, string release, string theme)
    {
        var url = $"https://tiles.overturemaps.org/{Key(release, theme)}.pmtiles";
        return (Json(themeCatalogJson)?["links"] as JsonArray ?? []).OfType<JsonObject>()
            .Any(l => OfflineMapSetup.Text(l["rel"]) == "pmtiles" && OfflineMapSetup.Text(l["href"]) == url)
            ? url : throw new InvalidDataException(Loc.T("the Overture catalog of release {0} has no {1} file at tiles.overturemaps.org", release, theme));
    }

    /// <summary>The tiles.version of the metadata's description ("tiles.version=1.1.4"); an InvalidDataException unless it is 1.x, the format this reader was written for.</summary>
    public static string TilesVersion(PmtilesHeader h) =>
        Regex.Match(OfflineMapSetup.Text((h.Metadata as JsonObject)?["description"]), @"^tiles\.version=(1(\.[0-9]{1,6}){1,2})\z") is { Success: true } m
            ? m.Groups[1].Value : throw new InvalidDataException(Loc.T("the Overture file is not of tiles.version 1.x"));

    /// <summary>Fails closed: an InvalidDataException unless the overlay has vector tiles up to zoom 14, tiles.version 1.x and the theme's layer with the fields LEXIS reads.</summary>
    public static void Check(PmtilesHeader h, string theme)
    {
        if (!Themes.TryGetValue(theme, out var t)) throw new ArgumentException($"not an Overture theme LEXIS reads: {theme}");
        if (h.TileType != PmtilesHeader.Mvt) throw new InvalidDataException(Loc.T("the Overture {0} file does not have vector tiles (MVT)", theme));
        if (h.MaxZoom != OfflineMapSetup.OverlayZoom) throw new InvalidDataException(Loc.T("the Overture {0} file goes up to zoom {1}, not {2}", theme, h.MaxZoom, OfflineMapSetup.OverlayZoom));
        TilesVersion(h);
        var fields = ((h.Metadata as JsonObject)?["vector_layers"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(l => OfflineMapSetup.Text(l["id"]) == t.Layer)?["fields"] as JsonObject;
        if (fields is null || !t.Fields.All(fields.ContainsKey))
            throw new InvalidDataException(Loc.T("the Overture {0} file has no layer {1} with the fields {2}", theme, t.Layer, string.Join(", ", t.Fields)));
    }
}
