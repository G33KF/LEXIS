using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>Reads the point features of one layer around a position from one zoom of a PMTiles archive, keeping the last decoded
/// tiles: <paramref name="capacity"/> of them at most, of <paramref name="budget"/> decompressed bytes in all.</summary>
public sealed class TileReader(Pmtiles archive, int zoom, int capacity = 32, long budget = 32 << 20)
{
    // ponytail: the cache holds `capacity` tiles of `budget` bytes in all (a dense city tile of places is several MB), each decoded to up to
    // about 13 times its bytes (bare points); one Around also keeps the points of its 9 tiles while it runs, whatever the budget: 9 tiles of
    // up to 16 MB, about 2 GB decoded at worst. Pass a smaller capacity or budget if memory matters
    readonly Dictionary<(int X, int Y), (IReadOnlyList<MvtLayer> Layers, int Size, long Used)> _cache = [];
    long _clock, _bytes;

    public Pmtiles Archive { get; } = archive;
    public int Zoom { get; } = zoom;

    /// <summary>The points of <paramref name="layer"/> in the tile holding the position and its 8 neighbours, with their
    /// latitude and longitude; a point that two tiles both carry (the same "id" tag) is listed once.</summary>
    public IReadOnlyList<(double Lat, double Lon, MvtPoint Point)> Around(double lat, double lon, string layer)
    {
        var (cx, cy) = TileOf(lat, lon, Zoom);
        var n = 1 << Zoom;
        var seen = new HashSet<object>();
        var found = new List<(double Lat, double Lon, MvtPoint Point)>();
        for (var y = Math.Max(cy - 1, 0); y <= Math.Min(cy + 1, n - 1); y++)
            for (var x = Math.Max(cx - 1, 0); x <= Math.Min(cx + 1, n - 1); x++) // ponytail: no wrap across the antimeridian
                foreach (var l in Layers(x, y))
                    if (l.Name == layer)
                        foreach (var p in l.Points)
                            if (p.Tags.GetValueOrDefault("id") is not { } id || seen.Add(id))
                                found.Add((Lat(y + (double)p.Y / l.Extent, n), (x + (double)p.X / l.Extent) / n * 360 - 180, p));
        return found;
    }

    /// <summary>The tile of <paramref name="zoom"/> that holds a position (web mercator, latitude clamped to ±85.0511°).</summary>
    public static (int X, int Y) TileOf(double lat, double lon, int zoom)
    {
        var n = 1 << zoom;
        var r = Math.Clamp(lat, -85.0511, 85.0511) * Math.PI / 180;
        return (Math.Clamp((int)Math.Floor((lon + 180) / 360 * n), 0, n - 1),
                Math.Clamp((int)Math.Floor((1 - Math.Log(Math.Tan(r) + 1 / Math.Cos(r)) / Math.PI) / 2 * n), 0, n - 1));
    }

    static double Lat(double tileY, int n) => Math.Atan(Math.Sinh(Math.PI * (1 - 2 * tileY / n))) * 180 / Math.PI;

    /// <summary>The decoded layers of one tile (none when the archive has no such tile), from the cache when it holds them.</summary>
    IReadOnlyList<MvtLayer> Layers(int x, int y)
    {
        lock (_cache)
        {
            if (!_cache.TryGetValue((x, y), out var c))
            {
                var tile = Archive.Tile(Zoom, x, y);
                (c.Layers, c.Size) = (tile is null ? [] : Mvt.Decode(tile), tile?.Length ?? 0);
                for (_bytes += c.Size; _cache.Count > 0 && (_cache.Count >= capacity || _bytes > budget);)
                {
                    var old = _cache.MinBy(e => e.Value.Used); // ponytail: O(capacity) scan for the least recently used tile
                    _bytes -= old.Value.Size;
                    _cache.Remove(old.Key);
                }
            }
            _cache[(x, y)] = (c.Layers, c.Size, ++_clock);
            return c.Layers;
        }
    }
}

/// <summary>The nearest Overture address to a position, with its CAP, its distance and the data it comes from.</summary>
public sealed record OfflineAddress(string Street, string? Number, string? Unit, string Comune, string Province, string Region,
    string Country, CapResult Cap, double DistanceM, string GersId, IReadOnlyList<string> Datasets, string Release)
{
    /// <summary>"street number/unit, CAP Comune (Provincia), Regione", the parts that are missing left out.</summary>
    public string Text => Join(", ", Join(" ", Street, Number is null ? null : Unit is null ? Number : $"{Number}/{Unit}"),
        Join(" ", Cap.Cap, Comune, Province.Length > 0 ? $"({Province})" : null), Region);

    static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}

/// <summary>The offline answer for a position: an address, or a stack of <see cref="SharedBy"/> addresses on one point (never a match), or no data around it.</summary>
public sealed record OfflineResult(OfflineAddress? Address, int SharedBy, bool NoData);

/// <summary>Finds the address nearest to a position in the Overture house numbers, with a CAP from <see cref="CapIt"/> and the
/// Overture places; both overlays are checked when it is made (InvalidDataException) and closed with it.</summary>
public sealed class ReverseGeocoder(Pmtiles addresses, Pmtiles? places, CapIt cap, string release) : IDisposable
{
    /// <summary>Addresses this close to the nearest one share its position: a stack.</summary>
    const double StackM = 0.5;
    readonly TileReader _addresses = new(Checked(addresses, Overture.Addresses), OfflineMapSetup.OverlayZoom);
    readonly TileReader? _places = places is null ? null : new TileReader(Checked(places, Overture.Places), OfflineMapSetup.OverlayZoom);

    /// <summary>The nearest address in the 3×3 tiles around the position; a stack when another address lies within 0.5 m of
    /// it; no data when those tiles hold no address, or when the nearest is farther than one tile width, the distance up to
    /// which they leave no nearer address unread.</summary>
    public OfflineResult Find(double lat, double lon)
    {
        var all = _addresses.Around(lat, lon, "address");
        if (all.Count == 0) return new(null, 0, true);
        var (aLat, aLon, point) = all.MinBy(a => CrossDevice.Meters(lat, lon, a.Lat, a.Lon));
        var distance = CrossDevice.Meters(lat, lon, aLat, aLon);
        if (distance > 2 * Math.PI * 6_371_000 * Math.Cos(lat * Math.PI / 180) / (1 << _addresses.Zoom)) return new(null, 0, true); // the Earth radius of CrossDevice.Meters
        var shared = all.Count(a => CrossDevice.Meters(aLat, aLon, a.Lat, a.Lon) <= StackM);
        if (shared > 1) return new(null, shared, false);
        var t = point.Tags;
        List<string> levels = [.. Tag.Items(t, "address_levels").Select(v => Tag.Str((v as JsonObject)?["value"]) ?? "")];
        var (region, province, comune) = (levels.ElementAtOrDefault(0) ?? "", levels.Count == 3 ? levels[1] : "", levels.Count >= 2 ? levels[^1] : "");
        var street = Tag.Text(t, "street") ?? "";
        var country = Tag.Text(t, "country") ?? "";
        var code = country == "IT" ? cap.Find(comune, province, street, aLat, aLon, Places(aLat, aLon))
                                   : new CapResult(null, CapQuality.Missing, CapBasis.None); // the CAP rule and its table are Italian
        var unit = Tag.Text(t, "unit")?.TrimStart('/', '^', '_', ' ') is { Length: > 0 } u ? u : null;
        return new(new OfflineAddress(street, Tag.Text(t, "number"), unit, comune, province, region, country, code,
            distance, Tag.Text(t, "id") ?? "",
            [.. Tag.Items(t, "sources").OfType<JsonObject>().Select(Dataset).OfType<string>().Distinct()], release), 1, false);
    }

    public void Dispose()
    {
        _addresses.Archive.Dispose();
        _places?.Archive.Dispose();
    }

    /// <summary>A source's dataset with the date of its snapshot when the source carries one ("it/countrywide 2026-09-18").</summary>
    static string? Dataset(JsonObject s) =>
        Tag.Str(s["dataset"]) is not { } d ? null : Tag.Str(s["update_time"]) is { Length: >= 10 } u ? $"{d} {u[..10]}" : d;

    static Pmtiles Checked(Pmtiles archive, string theme)
    {
        Overture.Check(archive.Header, theme);
        return archive;
    }

    /// <summary>The places within the CAP rule's radius whose first address gives a street and a five-digit postcode.</summary>
    List<PlaceAddress> Places(double lat, double lon)
    {
        if (_places is null) return [];
        var found = new List<PlaceAddress>();
        foreach (var p in _places.Around(lat, lon, "place"))
        {
            if (CrossDevice.Meters(lat, lon, p.Lat, p.Lon) > CapIt.PlacesRadiusM) continue;
            var a = Tag.Items(p.Point.Tags, "addresses").FirstOrDefault() as JsonObject;
            var place = new PlaceAddress(p.Lat, p.Lon, Street(Tag.Str(a?["freeform"])), Tag.Str(a?["postcode"]) ?? "");
            if (place.Street.Length > 0 && Regex.IsMatch(place.Postcode, @"^[0-9]{5}\z")) found.Add(place);
        }
        return found;
    }

    /// <summary>A place's street: its freeform address without the trailing house number ("Via Saffi 24/A" → "Via Saffi");
    /// none for a freeform over 300 characters, no address, on which the rule's scan would grow with the square of a run of digits.</summary>
    // ponytail: the exact rule the CAP precision was measured with (capmeasure.py, 2026-11-02); "Via X 18, 40121" keeps its 18 and matches no street
    static string Street(string? freeform) =>
        freeform is { Length: > 300 } ? "" : Regex.Replace(freeform ?? "", @"[\s,]*\d+\s*[a-zA-Z]?(/\w+)?\s*$", "").Trim();
}

/// <summary>A point of interest under a map click; Overture places carry contacts and sources, basemap ones only a name and a kind.</summary>
public sealed record Poi(double Lat, double Lon, string Name, string Category, IReadOnlyList<string> Phones,
    IReadOnlyList<string> Websites, IReadOnlyList<string> Emails, string? Dataset, string? License, string? Release, double DistanceM);

/// <summary>Finds the point of interest the map draws nearest to a click, in the Overture places or in the basemap's pois layer.</summary>
public static class PoiFinder
{
    /// <summary>The confidence from which the map draws an Overture place, the value Protomaps' own Overture mode uses.</summary>
    public const double MinConfidence = 0.65;

    /// <summary>The map draws points of interest from this zoom.</summary>
    const int MinZoom = 16;

    /// <summary>The ground length of <paramref name="px"/> screen pixels at a latitude and map zoom (256-pixel tiles).</summary>
    public static double RadiusM(double lat, int zoom, int px = 12) => px * 156543.03392 * Math.Cos(lat * Math.PI / 180) / Math.Pow(2, zoom);

    /// <summary>The nearest point of interest drawn at <paramref name="zoom"/> within <see cref="RadiusM"/> of the click; null when there is none.</summary>
    public static Poi? Nearest(TileReader source, bool overture, double lat, double lon, int zoom, string lang, string? release)
    {
        if (zoom < MinZoom) return null;
        var radius = RadiusM(lat, zoom);
        return source.Around(lat, lon, overture ? "place" : "pois")
            .Select(p => (p.Lat, p.Lon, Tags: p.Point.Tags, D: CrossDevice.Meters(lat, lon, p.Lat, p.Lon)))
            .Where(p => p.D <= radius && (overture ? Tag.Number(p.Tags, "confidence") >= MinConfidence
                                                   : (Tag.Number(p.Tags, "min_zoom") ?? MinZoom) + 1 <= zoom)) // as the map's rules draw them
            .Select(p => overture ? Place(p.Lat, p.Lon, p.Tags, p.D, release)
                                  : new Poi(p.Lat, p.Lon, Tag.Text(p.Tags, "name:" + lang) ?? Tag.Text(p.Tags, "name") ?? "",
                                            Tag.Text(p.Tags, "kind") ?? "", [], [], [], null, null, null, p.D))
            .Where(p => p.Name.Length > 0)
            .MinBy(p => p.DistanceM);
    }

    static Poi Place(double lat, double lon, IReadOnlyDictionary<string, object?> t, double d, string? release)
    {
        var sources = Tag.Items(t, "sources").OfType<JsonObject>().ToList();
        string? Joined(string key) => string.Join(", ", sources.Select(s => Tag.Str(s[key])).OfType<string>().Distinct()) is { Length: > 0 } v ? v : null;
        return new(lat, lon, Tag.Text(t, "@name") ?? "", Tag.Text(t, "basic_category") ?? "", Tag.List(t, "phones"), Tag.List(t, "websites"),
            Tag.List(t, "emails"), Joined("dataset"), Joined("license"), release, d);
    }
}

/// <summary>The tags of a feature as text, numbers and JSON lists; a JSON tag that does not parse whole (a repeated key too) reads as absent.</summary>
file static class Tag
{
    static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    public static string? Text(IReadOnlyDictionary<string, object?> t, string key) => Trimmed(t.GetValueOrDefault(key) as string);

    public static double? Number(IReadOnlyDictionary<string, object?> t, string key) => t.GetValueOrDefault(key) switch { double d => d, long l => l, _ => null };

    public static string? Str(JsonNode? n) => Trimmed(OfflineMapSetup.Text(n));

    public static IReadOnlyList<string> List(IReadOnlyDictionary<string, object?> t, string key) => [.. Items(t, key).Select(Str).OfType<string>()];

    public static JsonArray Items(IReadOnlyDictionary<string, object?> t, string key)
    {
        if (t.GetValueOrDefault(key) is not string s) return [];
        try { return JsonNode.Parse(s, null, Strict) as JsonArray ?? []; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return []; }
    }

    static string? Trimmed(string? s) => s?.Trim() is { Length: > 0 } v ? v : null;
}
