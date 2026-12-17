using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Itinero;
using Itinero.IO.Osm;
using Itinero.Osm.Vehicles;
using OsmSharp.Streams;

namespace AleappReader.Core;

public enum RouteProfile { Car, Foot, Bicycle }

/// <param name="OsmDate">The replication time the OSM file's header records, "" when it records none.</param>
public sealed record EstimatedRoute(IReadOnlyList<(double Lat, double Lon)> Shape, double Meters, double Seconds, RouteProfile Profile,
    string OsmFile, string OsmDate, string Engine);

/// <summary>The way an offline routing engine (Itinero, on an OpenStreetMap .osm.pbf the examiner chose) takes between the
/// positions of a journey, from the nearest road to each: an estimate, never the way travelled. Nothing leaves this computer.</summary>
public sealed class EstimatedRoutes(string pbfPath)
{
    public const string Engine = "Itinero 1.5.1";
    public const int SnapMetres = 200;
    const double MinMarginKm = 5;

    // ponytail: one area kept per session (the last read); keep several if examiners route far-apart journeys in turn
    RouterDb? _db;
    (double S, double W, double N, double E) _box;
    readonly Lazy<string> _date = new(() => OsmDate(pbfPath));

    public string PbfPath => pbfPath;

    /// <summary>"by car", "on foot", "by bicycle" in the interface language.</summary>
    public static string Name(RouteProfile p) => p switch { RouteProfile.Car => Loc.T("by car"), RouteProfile.Foot => Loc.T("on foot"), _ => Loc.T("by bicycle") };

    /// <summary>The route through <paramref name="waypoints"/> in their order, or the reason there is none (a position with no
    /// road of the profile within <see cref="SnapMetres"/>, two positions the roads do not join). On <paramref name="built"/>
    /// (the road data JourneyRoads built in the background for the report) when given, else on the area read from the file.</summary>
    public (EstimatedRoute? Route, string? Why) Compute(IReadOnlyList<(double Lat, double Lon)> waypoints, RouteProfile profile, RouterDb? built = null)
    {
        if (waypoints.Count < 2) return (null, Loc.T("A journey needs two positions"));
        if (built is null) return Calculate(new Router(Roads(waypoints)), waypoints, profile);
        lock (built) return Calculate(new Router(built), waypoints, profile); // a NoCache RouterDb reads one stream
    }

    (EstimatedRoute? Route, string? Why) Calculate(Router router, IReadOnlyList<(double Lat, double Lon)> waypoints, RouteProfile profile)
    {
        var p = profile switch { RouteProfile.Car => Vehicle.Car.Fastest(), RouteProfile.Foot => Vehicle.Pedestrian.Shortest(), _ => Vehicle.Bicycle.Fastest() };
        var points = new List<RouterPoint>();
        for (var i = 0; i < waypoints.Count; i++)
        {
            var r = router.TryResolve(p, (float)waypoints[i].Lat, (float)waypoints[i].Lon, SnapMetres);
            if (r.IsError) return (null, Loc.T("Position {0} is not within {1} m of a road usable {2}", i + 1, SnapMetres, Name(profile)));
            points.Add(r.Value);
        }
        var shape = new List<(double Lat, double Lon)>();
        double metres = 0, seconds = 0;
        for (var i = 1; i < points.Count; i++)
        {
            var leg = router.TryCalculate(p, points[i - 1], points[i]);
            if (leg.IsError) return (null, Loc.T("No route {0} joins positions {1} and {2}", Name(profile), i, i + 1));
            shape.AddRange(leg.Value.Shape.Skip(shape.Count == 0 ? 0 : 1).Select(c => ((double)c.Latitude, (double)c.Longitude))); // a leg starts where the last ended
            metres += leg.Value.TotalDistance;
            seconds += leg.Value.TotalTime;
        }
        return (new EstimatedRoute(shape, metres, seconds, profile, Path.GetFileName(pbfPath), _date.Value, Engine), null);
    }

    /// <summary>The box of the positions with a margin of a quarter of its diagonal, at least 5 km (a way round stays
    /// inside), clamped to the globe: the area <see cref="Roads"/> reads, and the box JourneyRoads builds for a journey.</summary>
    public static (double S, double W, double N, double E) Area(IReadOnlyList<(double Lat, double Lon)> pts)
    {
        double s = pts.Min(p => p.Lat), n = pts.Max(p => p.Lat), w = pts.Min(p => p.Lon), e = pts.Max(p => p.Lon);
        var km = Math.Max(MinMarginKm, CrossDevice.Meters(s, w, n, e) / 4000);
        var dLat = km / 111.32;
        var dLon = km / (111.32 * Math.Max(0.1, Math.Cos((s + n) / 2 * Math.PI / 180)));
        return (Math.Max(-90, s - dLat), Math.Max(-180, w - dLon), Math.Min(90, n + dLat), Math.Min(180, e + dLon));
    }

    /// <summary>The roads of the area around the positions: the last area read when they lie inside it, otherwise the file
    /// read again for their <see cref="Area"/>.</summary>
    RouterDb Roads(IReadOnlyList<(double Lat, double Lon)> pts)
    {
        double s = pts.Min(p => p.Lat), n = pts.Max(p => p.Lat), w = pts.Min(p => p.Lon), e = pts.Max(p => p.Lon);
        if (_db is not null && s >= _box.S && n <= _box.N && w >= _box.W && e <= _box.E) return _db;
        var box = Area(pts);
        var db = new RouterDb();
        using (var f = File.OpenRead(pbfPath))
            db.LoadOsmData(new PBFOsmStreamSource(f).FilterBox((float)box.W, (float)box.N, (float)box.E, (float)box.S, true),
                Vehicle.Car, Vehicle.Pedestrian, Vehicle.Bicycle);
        (_db, _box) = (db, box);
        return db;
    }

    /// <summary>The osmosis_replication_timestamp the file's OSMHeader block records (HeaderBlock field 32), as
    /// "yyyy-MM-dd HH:mm UTC"; "" when it records none or the file cannot be read.</summary>
    public static string OsmDate(string pbfPath)
    {
        try
        {
            using var f = File.OpenRead(pbfPath);
            var len = new byte[4];
            f.ReadExactly(len);
            var header = Fields(Read(f, BinaryPrimitives.ReadInt32BigEndian(len)));
            if (header.GetValueOrDefault(1) is not byte[] type || Encoding.ASCII.GetString(type) != "OSMHeader" || header.GetValueOrDefault(3) is not long size) return "";
            var blob = Fields(Read(f, checked((int)size)));
            byte[] block;
            if (blob.GetValueOrDefault(1) is byte[] raw) block = raw;
            else if (blob.GetValueOrDefault(3) is byte[] z)
            {
                using var zs = new ZLibStream(new MemoryStream(z), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                zs.CopyTo(ms);
                block = ms.ToArray();
            }
            else return "";
            return Fields(block).GetValueOrDefault(32) is long t && t > 0
                ? DateTimeOffset.FromUnixTimeSeconds(t).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return "";
        }
    }

    static byte[] Read(Stream f, int n)
    {
        if (n is < 0 or > 64 << 20) throw new InvalidDataException(); // a header block is a few hundred bytes
        var b = new byte[n];
        f.ReadExactly(b);
        return b;
    }

    /// <summary>One protobuf message level: the first value of each field, a varint as long, length-delimited as bytes.</summary>
    static Dictionary<int, object> Fields(byte[] b)
    {
        var d = new Dictionary<int, object>();
        var i = 0;
        long Varint()
        {
            long v = 0;
            for (var shift = 0; ; shift += 7)
            {
                var x = b[i++];
                v |= (long)(x & 0x7F) << shift;
                if (x < 0x80) return v;
            }
        }
        while (i < b.Length)
        {
            var key = Varint();
            object v;
            switch (key & 7)
            {
                case 0: v = Varint(); break;
                case 1: v = i; i += 8; break;
                case 2: var n = checked((int)Varint()); v = b[i..(i + n)]; i += n; break;
                case 5: v = i; i += 4; break;
                default: throw new InvalidDataException();
            }
            d.TryAdd((int)(key >> 3), v);
        }
        return d;
    }
}

/// <summary>The online engine: OSRM of FOSSGIS at routing.openstreetmap.de (spec 2026-11-09-estimated-route-design.md,
/// revision 2). Used only when no file covers the journey and the examiner confirmed the send. The positions go rounded
/// to 4 decimals; <c>radiuses</c> keeps the offline rule of a road within 200 m.</summary>
public static class OnlineRoutes
{
    public const string Host = "routing.openstreetmap.de";
    public const string Engine = "OSRM (routing.openstreetmap.de, FOSSGIS)";

    static string N(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    static string Service(RouteProfile p) => p switch { RouteProfile.Car => "routed-car", RouteProfile.Foot => "routed-foot", _ => "routed-bike" };

    public static string Url(IReadOnlyList<(double Lat, double Lon)> pts, RouteProfile profile) =>
        $"https://{Host}/{Service(profile)}/route/v1/driving/{string.Join(";", pts.Select(p => N(p.Lon) + "," + N(p.Lat)))}" +
        $"?overview=full&geometries=geojson&radiuses={string.Join(";", pts.Select(_ => EstimatedRoutes.SnapMetres))}";

    /// <summary>What the request sends, as the send log records it: "lat,lon" rounded to 4 decimals.</summary>
    public static IReadOnlyList<string> Sent(IReadOnlyList<(double Lat, double Lon)> pts) => pts.Select(p => N(p.Lat) + "," + N(p.Lon)).ToList();

    static readonly Regex DataVersion = new(@"^[0-9A-Za-z:.\- ]{1,40}\z");

    static string Unreadable => Loc.T("The online service gave an answer LEXIS cannot read.");

    /// <summary>The route of an OSRM answer, or why there is none; never throws.</summary>
    public static (EstimatedRoute? Route, string? Why) Parse(string json, RouteProfile profile)
    {
        JsonObject? o;
        try { o = OfflineMapSetup.Json(json) as JsonObject; }
        catch (JsonException) { return (null, Unreadable); }
        var code = OfflineMapSetup.Text(o?["code"]);
        var msg = OfflineMapSetup.Text(o?["message"]);
        switch (code)
        {
            case "Ok":
                var r = (o!["routes"] as JsonArray)?.FirstOrDefault() as JsonObject;
                var shape = new List<(double Lat, double Lon)>();
                foreach (var p in (r?["geometry"] as JsonObject)?["coordinates"] as JsonArray ?? [])
                    if (p is JsonArray { Count: >= 2 } a && OsmExtracts.Num(a[0], out var lon) && OsmExtracts.Num(a[1], out var lat)) shape.Add((lat, lon));
                    else return (null, Unreadable);
                if (shape.Count < 2 || !OsmExtracts.Num(r!["distance"], out var m) || !OsmExtracts.Num(r["duration"], out var s)) return (null, Unreadable);
                var date = OfflineMapSetup.Text(o["data_version"]);
                return (new(shape, m, s, profile, Host, DataVersion.IsMatch(date) ? date : "", Engine), null);
            case "NoSegment" when Regex.Match(msg, @"coordinate (\d{1,5})\b") is { Success: true } k:
                return (null, Loc.T("Position {0} is not within {1} m of a road usable {2}", int.Parse(k.Groups[1].Value, CultureInfo.InvariantCulture) + 1, EstimatedRoutes.SnapMetres, EstimatedRoutes.Name(profile)));
            case "NoRoute":
                return (null, Loc.T("No route {0} joins the positions", EstimatedRoutes.Name(profile)));
            case "":
                return (null, Unreadable);
            default:
                var said = Regex.Replace(code + (msg == "" ? "" : ": " + msg), @"\p{Cc}", " ");
                return (null, Loc.T("The online service answered: {0}", said.Length > 300 ? said[..300] + "…" : said));
        }
    }

    static readonly SemaphoreSlim Gate = new(1, 1);
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static TimeSpan last = TimeSpan.FromSeconds(-1);

    /// <summary>One request, at most one a second (the service's limit), the answer capped at 16 MB. A network failure
    /// throws; an answer is parsed.</summary>
    public static async Task<(EstimatedRoute? Route, string? Why)> Compute(IReadOnlyList<(double Lat, double Lon)> pts, RouteProfile profile, CancellationToken ct)
    {
        if (pts.Count < 2) return (null, Loc.T("A journey needs two positions"));
        await Gate.WaitAsync(ct);
        try
        {
            var wait = TimeSpan.FromSeconds(1) - (Clock.Elapsed - last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            HttpStatusCode code; string body;
            try { (code, body) = await OsmExtracts.Get(OsmExtracts.Http, Url(pts, profile), 16 << 20, TimeSpan.FromSeconds(60), ct); }
            finally { last = Clock.Elapsed; }
            return code is HttpStatusCode.OK or HttpStatusCode.BadRequest ? Parse(body, profile) : (null, Loc.T("The online service answered HTTP {0}", (int)code));
        }
        finally { Gate.Release(); }
    }
}
