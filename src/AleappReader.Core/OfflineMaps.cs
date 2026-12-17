using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>An offline map LEXIS knows: downloaded into <see cref="OfflineMaps.Folder"/>, or a file the examiner added,
/// used where it is. Kind: pmtiles or mbtiles. Bounds: min lon, min lat, max lon, max lat. Addresses and Places: the
/// Overture house numbers and places downloaded beside it, null when none (and in settings written before them). Roads:
/// the Geofabrik road data downloaded with it, for the estimated routes (Release = the data date its header records).
/// Country: the ISO 3166-1 alpha-2 code of a country map, null for an area map and in settings written before it.</summary>
public sealed record OfflineMap(string Id, string Name, string Path, string Kind, bool Downloaded, double[] Bounds, int MaxZoom, string Sha256, string Attribution,
    OfflineData? Addresses = null, OfflineData? Places = null, OfflineData? Roads = null, string? Country = null);

/// <summary>An Overture overlay downloaded beside a map: its file, SHA-256, Overture release and size in bytes.</summary>
public sealed record OfflineData(string Path, string Sha256, string Release, long Size);

/// <summary>A single byte range of a file, as the map page asks for it: bytes=a-b, or bytes=a- to the end.</summary>
public readonly record struct ByteRange(long Start, long End)
{
    /// <summary>The most served at once: protomaps-leaflet asks for the header and directories, and for one tile at a time.</summary>
    public const long Max = 16 << 20;
    public long Length => End - Start + 1;

    /// <summary>The range asked for, its end clamped to the file; null when it is not a single range, starts beyond the
    /// end, is backwards or is more than <see cref="Max"/> bytes.</summary>
    public static ByteRange? Parse(string header, long length)
    {
        var m = Regex.Match(header, @"^bytes=(\d{1,18})-(\d{0,18})$");
        if (!m.Success) return null;
        var start = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var end = m.Groups[2].Value == "" ? length - 1 : Math.Min(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), length - 1);
        return start >= length || end < start || end - start + 1 > Max ? null : new ByteRange(start, end);
    }
}

/// <summary>The header of a PMTiles v3 archive (127 bytes, little-endian), its JSON metadata and where its directories and tile data start.</summary>
public sealed record PmtilesHeader(int TileType, int TileCompression, int MinZoom, int MaxZoom, double[] Bounds, JsonNode? Metadata,
    long RootOffset = 0, long RootLength = 0, long LeafOffset = 0, long DataOffset = 0, int InternalCompression = 0)
{
    public const int Mvt = 1;
    const int MaxJson = 16 << 20;

    /// <summary>The ids of the metadata's vector_layers; none when the metadata has another shape.</summary>
    public IReadOnlyList<string> Layers => [.. ((Metadata as JsonObject)?["vector_layers"] as JsonArray ?? []).OfType<JsonObject>()
        .Select(l => OfflineMapSetup.Text(l["id"])).Where(id => id.Length > 0)];

    /// <summary>Vector tiles with the layers of the Protomaps basemap, the ones protomaps-leaflet draws.</summary>
    public bool IsProtomapsBasemap => TileType == Mvt && new[] { "earth", "water", "roads" }.All(Layers.Contains);

    /// <summary>Reads the header and the metadata, decompressed with the archive's internal compression (none, gzip or brotli).</summary>
    public static PmtilesHeader Read(Stream s)
    {
        var h = new byte[127];
        s.ReadExactly(h);
        if (!h.AsSpan(0, 7).SequenceEqual("PMTiles"u8)) throw new InvalidDataException("not a PMTiles file");
        if (h[7] != 3) throw new InvalidDataException($"PMTiles version {h[7]}: LEXIS reads version 3");
        var (offset, length) = (BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(24)), BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(32)));
        double E7(int at) => BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(at)) / 1e7;
        long U64(int at) => (long)BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(at)); // over long.MaxValue turns negative: Pmtiles refuses it
        JsonNode? meta = null;
        if (length > 0)
        {
            if (length > 1 << 20) throw new InvalidDataException("PMTiles metadata over 1 MB");
            if (offset > (ulong)s.Length || length > (ulong)s.Length - offset) throw new InvalidDataException("PMTiles metadata outside the file"); // over long.MaxValue, Seek throws IOException
            var raw = new byte[length];
            s.Seek((long)offset, SeekOrigin.Begin);
            s.ReadExactly(raw);
            using var z = h[97] switch
            {
                1 => (Stream)new MemoryStream(raw),
                2 => new GZipStream(new MemoryStream(raw), CompressionMode.Decompress),
                3 => new BrotliStream(new MemoryStream(raw), CompressionMode.Decompress),
                var c => throw new InvalidDataException($"PMTiles metadata compressed with code {c}: LEXIS reads none, gzip or brotli"),
            };
            var json = EvidenceOrigin.ReadCapped(z, MaxJson, "PMTiles metadata over 16 MB once decompressed");
            meta = JsonNode.Parse(json, null, new JsonDocumentOptions { AllowDuplicateProperties = false }); // a repeated key: JsonException
        }
        return new(h[99], h[98], h[100], h[101], [E7(102), E7(106), E7(110), E7(114)], meta, U64(8), U64(16), U64(40), U64(56), h[97]);
    }
}

/// <summary>An MBTiles file (SQLite), opened read-only and released at once: its metadata, and its tiles by zoom, column
/// and TMS row (Leaflet's {-y}).</summary>
public static class MbTiles
{
    public sealed record Info(string Format, string Name, string Attribution, double[] Bounds, int MaxZoom);

    // immutable=1: SQLite reads the file as it is and writes no -wal or -shm beside it (an added file is used where it is,
    // perhaps on a share or beside a case). A UNC path becomes file:////host/share/…, which SQLite opens as \\host\share\…
    // Built by hand, escaping only what SQLite reads in a file URI's path (% ? #): System.Uri would turn a%41 into aA,
    // opening another file than the one hashed, and refuses some paths Windows opens (\\host@SSL\DavWWWRoot\…).
    static SqliteConnection Open(string path)
    {
        var p = Path.GetFullPath(path).Replace("%", "%25").Replace("?", "%3F").Replace("#", "%23").Replace('\\', '/');
        var source = (p.StartsWith("//") ? "file://" : "file:///") + p + "?immutable=1";
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    public static Info Read(string path)
    {
        using var c = Open(path);
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name, value FROM metadata";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(0) && !r.IsDBNull(1)) meta[r.GetString(0)] = r.GetString(1);
        }
        var b = meta.GetValueOrDefault("bounds", "").Split(',')
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
        if (!int.TryParse(meta.GetValueOrDefault("maxzoom"), out var maxZoom))
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT MAX(zoom_level) FROM tiles";
            maxZoom = cmd.ExecuteScalar() is long z ? (int)z : 0;
        }
        return new(meta.GetValueOrDefault("format", "").ToLowerInvariant(), meta.GetValueOrDefault("name", ""), meta.GetValueOrDefault("attribution", ""),
            b.Length == 4 && b.All(double.IsFinite) ? b : [-180, -85.0511, 180, 85.0511], maxZoom);
    }

    public static byte[]? Tile(string path, int z, int x, int y)
    {
        using var c = Open(path);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT tile_data FROM tiles WHERE zoom_level = $z AND tile_column = $x AND tile_row = $y";
        cmd.Parameters.AddWithValue("$z", z);
        cmd.Parameters.AddWithValue("$x", x);
        cmd.Parameters.AddWithValue("$y", y);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>The picture type of a tile, from its first bytes.</summary>
    public static string ContentType(byte[] tile) =>
        tile.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
        : tile.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? "image/jpeg"
        : tile.Length >= 12 && tile.AsSpan(0, 4).SequenceEqual("RIFF"u8) && tile.AsSpan(8, 4).SequenceEqual("WEBP"u8) ? "image/webp"
        : "application/octet-stream";
}

/// <summary>The offline maps the map page draws: what it is given for the background chosen, and the parts of a file it reads.</summary>
public static class OfflineMaps
{
    public const string Online = "online", None = "none";
    /// <summary>The host the page reads offline maps from: answered by the app, it does not exist.</summary>
    public const string TilesHost = "aleappreader.tiles";
    /// <summary>The attribution of a Protomaps map: OpenStreetMap data (ODbL), Protomaps, and ESA WorldCover (CC-BY) for land cover.</summary>
    public const string Attribution = "© OpenStreetMap contributors · Protomaps · ESA WorldCover";
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AleappReader", "maps");

    /// <summary>The background chosen: the one saved, else offline by default, the first offline map; null while there is
    /// none (no background is drawn, and None is then a choice to save). Nothing is fetched online until the examiner
    /// chooses it.</summary>
    public static string? Chosen(string? saved, IReadOnlyList<OfflineMap> maps) => saved ?? (maps.Count > 0 ? maps[0].Id : null);

    /// <summary>What the map page draws for <paramref name="chosen"/>, as JSON, and the file of a chosen offline map that is
    /// missing (none is drawn then). With the map's Overture places on disk and passing their check, also their URL by map
    /// id and their attribution. Attributions are HTML-encoded: Leaflet writes that corner as HTML.</summary>
    public static (string Json, string? Missing) Background(string? chosen, IReadOnlyList<OfflineMap> maps, string lang)
    {
        const string none = """{"kind":"none"}""";
        if (chosen == Online) return ("""{"kind":"online"}""", null);
        if (maps.FirstOrDefault(m => m.Id == chosen) is not { } map) return (none, null);
        if (!File.Exists(map.Path)) return (none, map.Path);
        var url = $"https://{TilesHost}/{map.Id}/" + (map.Kind == "pmtiles" ? "map.pmtiles" : "{z}/{x}/{-y}");
        var attribution = WebUtility.HtmlEncode(map.Kind == "pmtiles" ? Attribution : map.Attribution);
        var page = new JsonObject { ["kind"] = map.Kind, ["url"] = url, ["maxZoom"] = map.MaxZoom, ["attribution"] = attribution, ["lang"] = lang };
        if (map.Places is { } places && File.Exists(places.Path) && PlacesUsable(places.Path))
        {
            page["placesUrl"] = $"https://{TilesHost}/{map.Id}/places.pmtiles"; // the id, never a path: MapView serves map.Places.Path
            page["overlayAttribution"] = WebUtility.HtmlEncode(Overture.Attribution);
        }
        return (page.ToJsonString(), null);
    }

    /// <summary>Whether the places file passes the check made at install: one that fails it is not drawn (the basemap's pois
    /// are), as a click on an activity refuses it.</summary>
    public static bool PlacesUsable(string path)
    {
        try { OfflineMapSetup.InspectOverlay(path, Overture.Places); return true; }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The maps of a settings file, without an entry an edit left null or without its id, name, path, kind or
    /// bounds: each is read by the map and the offline maps window.</summary>
    public static List<OfflineMap> Usable(IEnumerable<OfflineMap?>? maps) =>
        [.. (maps ?? []).OfType<OfflineMap>().Where(m => m is { Id: not null, Name: not null, Path: not null, Kind: not null, Bounds: not null })];

    static readonly Regex CountryName = new(@"^([A-Z]{2})-[0-9]{8}(-[0-9]+)?\z");

    /// <summary>The country (ISO 3166-1 alpha-2) of a map: the one recorded with it, else, for a map LEXIS downloaded, the
    /// code it put in the file name (IT-20261101.pmtiles); null for an area map or a file the examiner added.</summary>
    public static string? CountryOf(OfflineMap m) =>
        m.Country is { Length: 2 } c ? c.ToUpperInvariant()
        : m.Downloaded && CountryName.Match(Path.GetFileNameWithoutExtension(m.Path ?? "")) is { Success: true } x ? x.Groups[1].Value : null;

    /// <summary>The road data a journey uses: that of the smallest map whose box holds all its positions and whose road
    /// file is on disk; null when none does.</summary>
    public static string? RoadsFor(IReadOnlyList<OfflineMap> maps, IReadOnlyList<(double Lat, double Lon)> pts) =>
        maps.Where(m => m.Roads?.Path is { } p && File.Exists(p) && pts.All(q => Holds(m, q)))
            .MinBy(m => (m.Bounds[2] - m.Bounds[0]) * (m.Bounds[3] - m.Bounds[1]))?.Roads!.Path;

    static bool Holds(OfflineMap m, (double Lat, double Lon) q) =>
        m.Bounds is { Length: 4 } b && q.Lon >= b[0] && q.Lat >= b[1] && q.Lon <= b[2] && q.Lat <= b[3];

    /// <summary>The positions no offline map holds in its box (a map whose file is missing holds none): there an offline
    /// background draws nothing.</summary>
    public static List<(double Lat, double Lon)> Uncovered(IReadOnlyList<OfflineMap> maps, IEnumerable<(double Lat, double Lon)> pts)
    {
        var present = maps.Where(m => File.Exists(m.Path)).ToList();
        return [.. pts.Where(q => !present.Any(m => Holds(m, q)))];
    }

    /// <summary>Whether deleting <paramref name="m"/> deletes its file: only a map LEXIS downloaded into its own folder,
    /// never a file the examiner added (see <see cref="OwnsFile(string)"/> for the path).</summary>
    public static bool OwnsFile(OfflineMap m) => m.Downloaded && OwnsFile(m.Path);

    /// <summary>Whether <paramref name="path"/> is a file directly in <see cref="Folder"/>, for a downloaded map and its
    /// overlays: never a path an edited settings file points elsewhere, leaves relative or empty, or gives a character no
    /// path has or a length no path reaches.</summary>
    public static bool OwnsFile(string path)
    {
        if (!Path.IsPathFullyQualified(path ?? "")) return false;
        try { return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path!)), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or IOException) { return false; } // a NUL, PathTooLong
    }

    /// <summary>The offline geocoder of <paramref name="map"/>: its house numbers, and its places for the CAP when they are
    /// there; null without house numbers on disk; InvalidDataException when an overlay fails <see cref="Overture.Check"/>
    /// or is unreadable; IOException or UnauthorizedAccessException when a file cannot be read.</summary>
    public static ReverseGeocoder? Geocoder(OfflineMap map)
    {
        if (map.Addresses is not { } a || !File.Exists(a.Path)) return null;
        Pmtiles? addresses = null, places = null;
        try
        {
            addresses = Pmtiles.Open(a.Path);
            if (map.Places is { } p && File.Exists(p.Path)) places = Pmtiles.Open(p.Path);
            // the overlays update one by one: a CAP deduced from places of another release records that release too
            var release = places is null || map.Places!.Release == a.Release ? a.Release : $"{a.Release}; places {map.Places.Release}";
            return new ReverseGeocoder(addresses, places, CapIt.Default, release); // it checks both overlays
        }
        catch
        {
            addresses?.Dispose(); // the geocoder owns them only once built
            places?.Dispose();
            throw;
        }
    }

    public sealed record Part(byte[] Data, long Start, long End, long Total);

    /// <summary>The bytes of <paramref name="path"/> a Range header asks for; null when it cannot be served (see <see cref="ByteRange.Parse"/>).</summary>
    public static Part? ReadRange(string path, string header)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (ByteRange.Parse(header, f.Length) is not { } r) return null;
        var data = new byte[r.Length];
        f.Seek(r.Start, SeekOrigin.Begin);
        f.ReadExactly(data);
        return new(data, r.Start, r.End, f.Length);
    }
}

/// <summary>The countries offered for a download: ISO code, names in en/it/de/fr, and the box of the main land, embedded
/// from tools/maps/countries.py (Natural Earth admin-0 50m, public domain).</summary>
public static class Countries
{
    public sealed record Country(string Iso, string En, string It, string De, string Fr, double[] Bbox)
    {
        public string Name(string lang) => (lang switch { "it" => It, "de" => De, "fr" => Fr, _ => En }) is { Length: > 0 } n ? n : En;
    }

    static readonly Lazy<List<Country>> _all = new(() =>
    {
        using var s = typeof(Countries).Assembly.GetManifestResourceStream("countries.json")!;
        return JsonSerializer.Deserialize<List<Country>>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    });

    public static IReadOnlyList<Country> All => _all.Value;
}
