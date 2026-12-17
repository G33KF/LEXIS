using System.Globalization;
using System.Text.Json;

namespace AleappReader.Core;

/// <summary>The key of a position: latitude and longitude rounded to 4 decimals (about 11 m) as "lat,lon" in invariant culture, the only form cached and sent.</summary>
public static class GeoKey
{
    public static string Of(double lat, double lon) => string.Create(CultureInfo.InvariantCulture, $"{Round(lat):F4},{Round(lon):F4}");

    /// <summary>The position a key names; FormatException when it is not two invariant numbers separated by a comma.</summary>
    public static (double Lat, double Lon) Parse(string key) => key.Split(',') is [var lat, var lon]
        ? (double.Parse(lat, NumberStyles.Float, CultureInfo.InvariantCulture), double.Parse(lon, NumberStyles.Float, CultureInfo.InvariantCulture))
        : throw new FormatException("not a position key: " + key);

    static double Round(double x)
    {
        var r = Math.Round(x, 4, MidpointRounding.AwayFromZero);
        return r == 0 ? 0 : r; // -0 would print as "-0.0000", a second key for the same place
    }
}

/// <summary>What Nominatim answered for one rounded position, with the time it was asked and OSM's type, id and licence.</summary>
public sealed record OnlineAddress(string Key, DateTimeOffset At, string? Road, string? HouseNumber, string? Postcode, string? Place,
    string? County, string? State, string? Country, string DisplayName, string? OsmType, long? OsmId, string Licence)
{
    /// <summary>"road number, postcode place (county), state" without the missing parts; the display name when there is neither road nor place.</summary>
    public string Text => Road is null && Place is null ? DisplayName
        : Join(", ", Join(" ", Road, HouseNumber), Join(" ", Postcode, Place, County is null ? null : $"({County})"), State);

    static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(p => !string.IsNullOrEmpty(p)));
}

/// <summary>OpenStreetMap's public reverse geocoder: the request for one key, LEXIS's User-Agent, and its jsonv2 answer read strictly.</summary>
public static class Nominatim
{
    public const string Host = "nominatim.openstreetmap.org", Provider = "Nominatim (OpenStreetMap)";
    /// <summary>The most positions one run sends: the usage policy allows only small one-off jobs, one request a second.</summary>
    public const int MaxPerRun = 100;
    // municipality first: when Nominatim names it, it is the comune, not a frazione inside it
    static readonly string[] PlaceFields = ["municipality", "village", "town", "city", "hamlet", "suburb"];

    /// <summary>The reverse request for a key made by <see cref="GeoKey.Of"/>; its 4-decimal text is all that is sent about the position.</summary>
    public static Uri Url(string key, string lang)
    {
        var (lat, lon) = GeoKey.Parse(key);
        if (GeoKey.Of(lat, lon) != key) throw new ArgumentException("not a rounded position key: " + key, nameof(key));
        var at = key.Split(',');
        return new($"https://{Host}/reverse?format=jsonv2&lat={at[0]}&lon={at[1]}&zoom=18&addressdetails=1&accept-language={Uri.EscapeDataString(lang)}");
    }

    /// <summary>The User-Agent that names the application, as the usage policy asks.</summary>
    public static string UserAgent(string version) => $"LEXIS/{version} (forensic reader)";

    /// <summary>The address in a jsonv2 answer; null on {"error":…}, InvalidDataException when the answer is not a JSON object or repeats a key.</summary>
    public static OnlineAddress? Parse(string json, string key, DateTimeOffset at)
    {
        using var doc = Read(json);
        var o = doc.RootElement;
        if (o.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Nominatim's answer is a JSON {o.ValueKind}, not an object");
        if (o.TryGetProperty("error", out _)) return null;
        o.TryGetProperty("address", out var a); // missing: every address field is null
        long? osmId = o.TryGetProperty("osm_id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var n) ? n : null;
        return new(key, at, Field(a, "road"), Field(a, "house_number"), Field(a, "postcode"), PlaceFields.Select(p => Field(a, p)).FirstOrDefault(p => p != null),
            Field(a, "county"), Field(a, "state"), Field(a, "country"), Field(o, "display_name") ?? "", Field(o, "osm_type"), osmId, Field(o, "licence") ?? "");
    }

    static JsonDocument Read(string json)
    {
        try { return JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false }); } // a repeated key: JsonException
        catch (JsonException e) { throw new InvalidDataException("Nominatim's answer is not JSON: " + e.Message, e); }
    }

    static string? Field(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}

/// <summary>How a run ended: requests sent, addresses found, and what stopped it early (null, "429", "403", "network" or "cancelled").</summary>
public sealed record NominatimOutcome(int Sent, int Found, string? StoppedBy);

/// <summary>One Nominatim run: at most <see cref="Nominatim.MaxPerRun"/> keys, one request at a time, each at least a second after the previous one.</summary>
public static class NominatimRun
{
    static readonly TimeSpan Gap = TimeSpan.FromSeconds(1);

    /// <summary>Sends the keys in order, reports each answer (null: no address there) and the progress, and stops without retrying at a 429 or 403, a failure or Cancel.</summary>
    public static async Task<NominatimOutcome> Run(IReadOnlyList<string> keys, string lang,
        Func<Uri, CancellationToken, Task<(int Status, string Body)>> get, Func<TimeSpan, CancellationToken, Task> delay,
        Func<DateTimeOffset> now, Action<string, OnlineAddress?> result, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        if (keys.Count > Nominatim.MaxPerRun) throw new ArgumentException($"{keys.Count} positions: at most {Nominatim.MaxPerRun} in one run", nameof(keys));
        var urls = keys.Select(k => Nominatim.Url(k, lang)).ToList(); // every key checked before anything is sent
        int sent = 0, found = 0;
        DateTimeOffset? last = null;
        try
        {
            for (var i = 0; i < keys.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                // ponytail: pacing uses the wall clock that also stamps At; a step back waits until it catches up (Cancel works), a step forward
                // can send two requests <1 s apart; upgrade: a separate monotonic pacing clock (Stopwatch/TimeProvider) parameter, never a monotonic now, which would corrupt At
                if (last is { } l)
                    for (var gap = now() - l; gap < Gap; gap = now() - l) await delay(Gap - gap, ct); // a timer can end a little early: wait again
                last = now();
                sent++;
                var (status, body) = await get(urls[i], ct);
                if (status is 429 or 403) return new(sent, found, status.ToString(CultureInfo.InvariantCulture));
                if (status != 200) return new(sent, found, "network");
                var address = Nominatim.Parse(body, keys[i], now());
                if (address != null) found++;
                result(keys[i], address);
                progress?.Report((sent, keys.Count));
            }
            return new(sent, found, null);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(sent, found, "network"); // no connection, a timeout, a server error, or a page that is not the answer (a Wi-Fi sign-in)
        }
        catch (OperationCanceledException) { return new(sent, found, "cancelled"); }
    }
}
