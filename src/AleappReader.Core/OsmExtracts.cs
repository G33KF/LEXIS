using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>A Geofabrik extract: its id and name in the index and the URL of its .osm.pbf.</summary>
public sealed record OsmExtract(string Id, string Name, string Url)
{
    /// <summary>The file name Geofabrik publishes it under, which its .md5 names.</summary>
    public string FileName => Url[(Url.LastIndexOf('/') + 1)..];
}

/// <summary>The road data of an offline map: the Geofabrik extract that holds the map's country or area (spec
/// 2026-11-09-estimated-route-design.md, revision 2), downloaded as published so its MD5 can be checked.</summary>
public static class OsmExtracts
{
    public const string Host = "download.geofabrik.de";
    public const string IndexUrl = "https://" + Host + "/index-v1.json";

    // Only Geofabrik's own extract files: no "..", "%", query or other host.
    static readonly Regex Pbf = new(@"^https://download\.geofabrik\.de/([a-z0-9-]+/)*[a-z0-9-]+-latest\.osm\.pbf\z");

    sealed record Region(OsmExtract X, string[] Iso, List<(double X, double Y)[][]> Polygons, double Area);

    /// <summary>The extract of a country (ISO 3166-1 alpha-2): the smallest region of the index that lists it; null when
    /// none does. A JsonException on an index with a repeated key.</summary>
    public static OsmExtract? ForCountry(string indexJson, string iso) =>
        Regions(indexJson).Where(r => r.Iso.Contains(iso.ToUpperInvariant())).MinBy(r => r.Area)?.X;

    /// <summary>The extract of an area (min lon, min lat, max lon, max lat): the smallest region whose outline holds
    /// 16 points on each side of the area; null when none does.</summary>
    public static OsmExtract? ForArea(string indexJson, double[] bbox)
    {
        var (w, s, e, n) = (bbox[0], bbox[1], bbox[2], bbox[3]);
        var pts = Enumerable.Range(0, 17).Select(k => k / 16.0)
            .SelectMany(t => new[] { (w + (e - w) * t, s), (w + (e - w) * t, n), (w, s + (n - s) * t), (e, s + (n - s) * t) }).ToList();
        return Regions(indexJson).Where(r => pts.All(p => Holds(r, p.Item1, p.Item2))).MinBy(r => r.Area)?.X;
    }

    static List<Region> Regions(string indexJson)
    {
        var list = new List<Region>();
        foreach (var f in OfflineMapSetup.Json(indexJson)?["features"] as JsonArray ?? [])
        {
            var p = (f as JsonObject)?["properties"] as JsonObject;
            var url = OfflineMapSetup.Text((p?["urls"] as JsonObject)?["pbf"]);
            var g = (f as JsonObject)?["geometry"] as JsonObject;
            if (p is null || !Pbf.IsMatch(url) || OfflineMapSetup.Text(g?["type"]) != "MultiPolygon") continue;
            var polygons = new List<(double X, double Y)[][]>();
            foreach (var poly in g!["coordinates"] as JsonArray ?? [])
            {
                var rings = (poly as JsonArray ?? []).Select(Ring).ToArray();
                if (rings.Length == 0 || rings.Any(r => r is null)) { polygons.Clear(); break; }
                polygons.Add(rings!);
            }
            if (polygons.Count == 0) continue;
            var iso = (p["iso3166-1:alpha2"] as JsonArray ?? []).Select(OfflineMapSetup.Text).Where(x => x != "").Select(x => x.ToUpperInvariant()).ToArray();
            var area = polygons.Sum(q => Math.Abs(Shoelace(q[0])) - q.Skip(1).Sum(h => Math.Abs(Shoelace(h))));
            list.Add(new(new(OfflineMapSetup.Text(p["id"]), OfflineMapSetup.Text(p["name"]), url), iso, polygons, area));
        }
        return list;
    }

    // A ring of [lon, lat] numbers; null when any point is not two numbers or there are fewer than four points.
    static (double X, double Y)[]? Ring(JsonNode? ring)
    {
        var r = new List<(double, double)>();
        foreach (var pt in ring as JsonArray ?? [])
        {
            if (pt is not JsonArray { Count: >= 2 } a || !Num(a[0], out var x) || !Num(a[1], out var y)) return null;
            r.Add((x, y));
        }
        return r.Count >= 4 ? [.. r] : null;
    }

    internal static bool Num(JsonNode? n, out double v)
    {
        v = 0;
        return n is JsonValue j && j.TryGetValue(out v) && double.IsFinite(v);
    }

    static double Shoelace((double X, double Y)[] r)
    {
        double a = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) a += (r[j].X + r[i].X) * (r[j].Y - r[i].Y);
        return a / 2;
    }

    static bool Holds(Region r, double x, double y) => r.Polygons.Any(q => In(q[0], x, y) && !q.Skip(1).Any(h => In(h, x, y)));

    // Ray casting: a point on an edge may fall either way.
    static bool In((double X, double Y)[] r, double x, double y)
    {
        var c = false;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
            if ((r[i].Y > y) != (r[j].Y > y) && x < (r[j].X - r[i].X) * (y - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X) c = !c;
        return c;
    }

    /// <summary>The MD5 a Geofabrik .md5 file gives for <paramref name="fileName"/>, lowercased; null for any other text.</summary>
    public static string? ParseMd5(string text, string fileName)
    {
        var m = Regex.Match(text, @"^([0-9a-fA-F]{32}) [ *]?" + Regex.Escape(fileName) + @"\r?\n?\z");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>The install.log line of a map's road data: the file, both hashes, the URL, the server's ETag and
    /// Last-Modified (a control character becomes a space) and the data date its header records.</summary>
    public static string RoadsLine(DateTimeOffset at, string file, long size, string sha256, string md5, string url,
        string? etag, string? lastModified, string dataDate) =>
        FormattableString.Invariant($"{at:yyyy-MM-dd HH:mm:ss} UTC\tosm-roads\t{file}\t{size}\tsha256 {sha256}\tmd5 {md5}\t{url}\tetag {OfflineMapSetup.Served(etag)}\tlast-modified {OfflineMapSetup.Served(lastModified)}\tdata {OfflineMapSetup.Served(dataDate)}\n");

    // ---- network ----

    internal static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders = { { "User-Agent", Nominatim.UserAgent(typeof(OsmExtracts).Assembly.GetName().Version?.ToString(3) ?? "") } },
    };

    /// <summary>A GET read within <paramref name="timeout"/> and up to <paramref name="cap"/> bytes; larger is an IOException.</summary>
    internal static async Task<(HttpStatusCode Code, string Body)> Get(HttpClient http, string url, int cap, TimeSpan timeout, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(timeout);
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, t.Token);
        await using var src = await resp.Content.ReadAsStreamAsync(t.Token);
        using var buf = new MemoryStream();
        var b = new byte[1 << 16];
        for (int n; (n = await src.ReadAsync(b, t.Token)) > 0;)
        {
            if (buf.Length + n > cap) throw new IOException($"{new Uri(url).Host}: the answer is larger than {cap:N0} bytes; not read.");
            buf.Write(b, 0, n);
        }
        return (resp.StatusCode, Encoding.UTF8.GetString(buf.GetBuffer(), 0, (int)buf.Length));
    }

    static async Task<string> Ok(string url, int cap, CancellationToken ct)
    {
        var (code, body) = await Get(Http, url, cap, TimeSpan.FromSeconds(60), ct);
        return code == HttpStatusCode.OK ? body : throw new IOException($"{Host}: HTTP {(int)code} for {url}");
    }

    /// <summary>Geofabrik's index (about 4 MB; at most 32 MB is read).</summary>
    public static Task<string> Index(CancellationToken ct) => Ok(IndexUrl, 32 << 20, ct);

    /// <summary>The size, ETag and Last-Modified the server gives for <paramref name="url"/>.</summary>
    public static async Task<(long? Size, string? ETag, string? Modified)> Head(string url, CancellationToken ct)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), t.Token);
        resp.EnsureSuccessStatusCode();
        return (resp.Content.Headers.ContentLength, resp.Headers.ETag?.ToString(), resp.Content.Headers.LastModified?.ToString("r", CultureInfo.InvariantCulture));
    }

    /// <summary>The MD5 Geofabrik publishes beside <paramref name="x"/>; an IOException when its .md5 does not give one.</summary>
    public static async Task<string> Md5Of(OsmExtract x, CancellationToken ct) =>
        ParseMd5(await Ok(x.Url + ".md5", 4096, ct), x.FileName) ?? throw new IOException($"{Host}: {x.FileName}.md5 gives no MD5 for {x.FileName}");

    /// <summary>Downloads <paramref name="url"/> into <paramref name="part"/> and returns its size, MD5 and SHA-256. More
    /// bytes than <paramref name="expected"/> stop it; on any failure the part file is deleted.</summary>
    public static async Task<(long Size, string Md5, string Sha256)> Fetch(string url, string part, long? expected, IProgress<long>? progress, CancellationToken ct)
    {
        try
        {
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long got = 0;
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
                var buf = new byte[1 << 20];
                for (int n; (n = await src.ReadAsync(buf, ct)) > 0;)
                {
                    md5.AppendData(buf, 0, n);
                    sha.AppendData(buf, 0, n);
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (got > expected) throw new IOException($"{Path.GetFileName(url)}: more than the {expected:N0} bytes announced; stopped.");
                    progress?.Report(got);
                }
            }
            if (expected is { } x && got != x) throw new IOException($"{Path.GetFileName(url)}: {got:N0} bytes received, {x:N0} announced.");
            return (got, Convert.ToHexStringLower(md5.GetHashAndReset()), Convert.ToHexStringLower(sha.GetHashAndReset()));
        }
        catch { File.Delete(part); throw; }
    }
}
