using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <param name="Step">The point's place in the route its record holds (1 = where it starts), as <see cref="GeoExtractor.RouteOrder"/>
/// orders the record's pairs; null when the record holds no route.</param>
/// <param name="Cited">A position the record names (sent or received in a chat, a route's start or end), not one the device
/// recorded for itself: its Label says so, and zones leave it out.</param>
/// <param name="Accuracy">The horizontal accuracy in metres the record states; null when it states none or it cannot be read.</param>
public sealed record GeoPoint(double Lat, double Lon, string Artifact, string TableName, long RowId, string Time, string Label, long? Epoch = null, string? Media = null, int? Step = null, bool Cited = false, double? Accuracy = null);

/// <summary>Finds positions in any artifact that has latitude/longitude columns, paired by header name.</summary>
public static partial class GeoExtractor
{
    [GeneratedRegex(@"(^|[^a-z])(lat|latitude)([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex LatRx();
    [GeneratedRegex(@"(^|[^a-z])(lon|lng|longitude)([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex LonRx();

    [GeneratedRegex(@"delta|accuracy|uncertainty|precision", RegexOptions.IgnoreCase)] private static partial Regex NotCoordRx();
    [GeneratedRegex(@"accuracy|uncertainty", RegexOptions.IgnoreCase)] private static partial Regex AccuracyRx();
    [GeneratedRegex(@"[-_ ]?\d+$")] private static partial Regex OrdinalRx();

    /// <summary>Lat/lon column pairs: "To Latitude" pairs with "To Longitude" (same text around the word). A trailing
    /// column number is ignored (iLEAPP's "zAsset-Latitude-47" pairs with "zAsset-Longitude-49"); deltas and
    /// accuracies are not coordinates.</summary>
    public static IReadOnlyList<(ColumnInfo Lat, ColumnInfo Lon)> GeoPairs(ArtifactInfo a) => GeoPairs(a.Columns);

    /// <summary>The same pairs from a column list, also read by <see cref="GeoAddressColumns"/>.</summary>
    internal static IReadOnlyList<(ColumnInfo Lat, ColumnInfo Lon)> GeoPairs(IReadOnlyList<ColumnInfo> columns)
    {
        var lons = columns.Where(c => LonRx().IsMatch(c.Display) && !NotCoordRx().IsMatch(c.Display)).ToList();
        var pairs = new List<(ColumnInfo, ColumnInfo)>();
        foreach (var lat in columns.Where(c => LatRx().IsMatch(c.Display) && !NotCoordRx().IsMatch(c.Display)))
        {
            var key = Key(LatRx().Replace(lat.Display, "$1#$3"));
            var lon = lons.FirstOrDefault(l => Key(LonRx().Replace(l.Display, "$1#$3")) == key);
            if (lon is not null) { pairs.Add((lat, lon)); lons.Remove(lon); }
        }
        return pairs;
    }

    internal static string Key(string s) => OrdinalRx().Replace(s.Trim(), "").ToLowerInvariant();

    [GeneratedRegex(@"\b(from|start|starting|origin|departure)\b", RegexOptions.IgnoreCase)] private static partial Regex StartRx();
    [GeneratedRegex(@"\b(to|end|final|destination|arrival)\b", RegexOptions.IgnoreCase)] private static partial Regex EndRx();

    /// <summary>The pairs in route order, when the latitude headers name where a route starts or ends ("From", "Starting",
    /// "Origin"; "To", "Final", "Destination"): the start's first, then the unnamed ones, then the end's, each in column
    /// order (Google Maps Directions: Latitude, then To Latitude). Null with fewer than two pairs or none named so: the
    /// asset and moment positions of a photo are not a route.</summary>
    public static List<(ColumnInfo Lat, ColumnInfo Lon)>? RouteOrder(IReadOnlyList<(ColumnInfo Lat, ColumnInfo Lon)> pairs) =>
        pairs.Count < 2 || pairs.All(p => Role(p.Lat) == 1) ? null : [.. pairs.OrderBy(p => Role(p.Lat))]; // OrderBy is stable

    /// <summary>0 where the header names a start, 2 an end, 1 neither.</summary>
    static int Role(ColumnInfo lat) => LatRx().Replace(lat.Display, "$1#$3") is var k && StartRx().IsMatch(k) ? 0 : EndRx().IsMatch(k) ? 2 : 1;

    /// <summary>The record's valid pairs make a route, as Extract reads one: two or more, one of them a named start or end.</summary>
    public static bool IsRoute(IReadOnlyList<(ColumnInfo Lat, ColumnInfo Lon)> pairs, IReadOnlyList<(ColumnInfo Lat, ColumnInfo Lon)> valid) =>
        valid.Count > 1 && RouteOrder(pairs) is not null && valid.Any(p => Role(p.Lat) != 1);

    public static IEnumerable<ArtifactInfo> GeoArtifacts(LavaManifest m) => m.Artifacts.Where(a => GeoPairs(a).Count > 0);

    // ponytail: hard cap per artifact (the page clusters markers); page the query if a source ever exceeds it.
    public static IReadOnlyList<GeoPoint> Extract(SqliteConnection con, ArtifactInfo a, int maxRows = 500_000)
    {
        var pairs = GeoPairs(a);
        if (pairs.Count == 0) return [];
        PageResult page;
        try { page = ArtifactQuery.Query(con, a, new PageRequest(0, maxRows)); }
        catch (SqliteException) { return []; }

        var cols = page.Columns.ToList();
        var timeCol = cols.FirstOrDefault(c => c.IsDateTime);
        var geoCols = pairs.SelectMany(p => new[] { p.Lat, p.Lon }).ToHashSet();
        var labelIdx = cols.Select((c, i) => (c, i)).Where(x => !geoCols.Contains(x.c) && x.c != timeCol && !x.c.IsMedia)
            .Take(3).Select(x => x.i).ToList();
        // the accuracy the record states, with its header (unit and kind), so a cell fix is not read as a GPS point
        var accIdx = cols.Select((c, i) => (c, i)).Where(x => AccuracyRx().IsMatch(x.c.Display) && !labelIdx.Contains(x.i)).Select(x => x.i).ToList();
        // the horizontal accuracy for the map's filter: a vertical one only when the record states no other; a speed or course
        // accuracy (m/s, degrees) never, or a row whose horizontal one is -1 (invalid) would pass as precise
        var allAcc = cols.Select((c, i) => (c, i)).Where(x => AccuracyRx().IsMatch(x.c.Display) && !NotDistanceRx().IsMatch(x.c.Display)).ToList();
        var horiz = allAcc.Where(x => !VerticalRx().IsMatch(x.c.Display)).ToList() is { Count: > 0 } h ? h : allAcc;
        var iTime = timeCol is null ? -1 : cols.IndexOf(timeCol);
        var iMedia = cols.FindIndex(c => c.IsMedia);
        var route = RouteOrder(pairs);
        var chat = a.Conversation is not null;
        var cited = Loc.T("Position named in the record: not necessarily where the device was");

        var points = new List<GeoPoint>();
        foreach (var row in page.Rows)
        {
            var time = iTime >= 0 ? ValueFormatter.Format(row.Values[iTime], timeCol!) : "";
            long? epoch = iTime >= 0 && ValueFormatter.TryEpoch(row.Values[iTime], out var t) ? t.ToUnixTimeSeconds() : null;
            var label = string.Join(" | ", labelIdx.Select(i => ValueFormatter.Format(row.Values[i], cols[i]))
                .Concat(accIdx.Select(i => ValueFormatter.Format(row.Values[i], cols[i]) is { Length: > 0 } v ? $"{cols[i].Display}: {v}" : ""))
                .Where(s => s != ""));
            var media = iMedia >= 0 ? MediaResolver.RefIds(row.Values[iMedia]).FirstOrDefault() : null;
            var acc = horiz.Select(x => Metres(row.Values[x.i], x.c.Display)).FirstOrDefault(m => m is not null);
            var mine = new List<(int Rank, GeoPoint P)>();
            foreach (var (latCol, lonCol) in pairs)
            {
                int iLat = cols.IndexOf(latCol), iLon = cols.IndexOf(lonCol);
                if (iLat < 0 || iLon < 0 || Coord(row.Values[iLat], row.Values[iLon]) is not var (lat, lon)) continue;
                var name = pairs.Count > 1 ? $"{a.Name} ({latCol.Display})" : a.Name;
                mine.Add((route?.IndexOf((latCol, lonCol)) ?? 0, new GeoPoint(lat, lon, name, a.TableName, row.RowId, time, label, epoch, media, Accuracy: acc)));
            }
            // a route only where the record holds two positions or more, one of them a named start or end (Maps Sync's
            // Latitude and Latitude1 alone are two entities' columns, not a route); points stay in column order, Step gives the route's
            var ranks = route is not null && mine.Count > 1 && mine.Any(m => Role(route[m.Rank].Lat) != 1) ? mine.Select(m => m.Rank).Order().ToList() : null;
            // a position in a chat or a route's point is one the record names, not where the device was: said, and kept out of zones
            points.AddRange(mine.Select(m => ranks is null ? m.P : m.P with { Step = ranks.IndexOf(m.Rank) + 1 })
                .Select(p => chat || p.Step is not null ? p with { Cited = true, Label = p.Label == "" ? cited : cited + " | " + p.Label } : p));
        }
        return points;
    }

    /// <summary>A valid position from two cells: both numbers in range, and not 0,0 (an unset position).</summary>
    public static (double Lat, double Lon)? Coord(object? lat, object? lon) =>
        TryCoord(lat, out var la) && TryCoord(lon, out var lo) && la is >= -90 and <= 90 && lo is >= -180 and <= 180 && !(la == 0 && lo == 0)
            ? (la, lo) : null;

    [GeneratedRegex(@"vertical|altitude", RegexOptions.IgnoreCase)] private static partial Regex VerticalRx();
    [GeneratedRegex(@"speed|course|bearing|heading", RegexOptions.IgnoreCase)] private static partial Regex NotDistanceRx();
    // not \b: "Accuracy_km" names its unit after an underscore
    [GeneratedRegex(@"(^|[^a-z])(km|kilomet(er|re)s?)([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex KmRx();
    [GeneratedRegex(@"(^|[^a-z])(ft|feet|foot)([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex FeetRx();
    [GeneratedRegex(@"(^|[^a-z])(mi|miles?)([^a-z]|$)", RegexOptions.IgnoreCase)] private static partial Regex MilesRx();

    /// <summary>An accuracy cell in metres: metres unless its header names km, feet or miles; null for a value that is not a
    /// finite number of 0 or more.</summary>
    public static double? Metres(object? value, string header) =>
        TryCoord(value, out var d) && d >= 0
            ? d * (KmRx().IsMatch(header) ? 1000 : FeetRx().IsMatch(header) ? 0.3048 : MilesRx().IsMatch(header) ? 1609.344 : 1)
            : null;

    [GeneratedRegex(@"^(msg|message)[ _]?id$", RegexOptions.IgnoreCase)] public static partial Regex MessageIdRx();

    /// <summary>Positions kept in a sibling artifact of the chat's module and keyed by the same message ID, e.g. WeChat's
    /// "Shared Locations" beside "Messages": message ID (as formatted) → position, with that artifact's record.</summary>
    public static Dictionary<string, GeoPoint> ByMessageId(SqliteConnection con, LavaManifest m, ArtifactInfo chat)
    {
        var map = new Dictionary<string, GeoPoint>();
        if (!chat.Columns.Any(c => MessageIdRx().IsMatch(c.Display))) return map;
        foreach (var b in m.Artifacts.Where(b => b != chat && b.Module == chat.Module && b.Module != "" && GeoPairs(b).Count > 0))
        {
            if (b.Columns.FirstOrDefault(c => MessageIdRx().IsMatch(c.Display)) is not { } idCol) continue;
            try
            {
                var points = Extract(con, b).ToLookup(p => p.RowId);
                using var cmd = con.CreateCommand();
                cmd.CommandText = $"SELECT rowid, {ArtifactQuery.Q(idCol.Sql)} FROM {ArtifactQuery.Q(b.TableName)}";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    if (ValueFormatter.Format(r.IsDBNull(1) ? null : r.GetValue(1), idCol) is { Length: > 0 } id && points[r.GetInt64(0)].FirstOrDefault() is { } p)
                        map.TryAdd(id, p);
            }
            catch (SqliteException) { } // a sibling without the column: the chat just shows no positions from it
        }
        return map;
    }

    static bool TryCoord(object? v, out double d)
    {
        d = 0;
        switch (v)
        {
            case double x: d = x; return double.IsFinite(x);
            case long l: d = l; return true;
            case string s: return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d);
            default: return false;
        }
    }
}

/// <summary>The columns in which a record carries the address its device or app recorded for its position, recognized by name only beside a latitude/longitude pair.</summary>
public static class GeoAddressColumns
{
    // ponytail: exact header names of the iLEAPP/ALEAPP artifacts with a lat/lon pair (2026-11-02); add a name when a
    // parser gains one. Address parts (Street, City, Postal Code) and addresses of another pair in the row are left out,
    // as is Ph005's bplist_postal_address (the whole archive as JSON; photosMetadata's Postal Address gives its address).
    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Address", "Address Text", "Full Address", "Item Full Address", "Location Address",
        "Map Item Full Address", "Place Address", "Postal Address", "Short Address", "Short Address (as stored)",
    };

    /// <summary>The device address columns, in column order; none when the columns hold no latitude/longitude pair. The
    /// address belongs to the first pair <see cref="GeoExtractor.GeoPairs(ArtifactInfo)"/> returns, never to a later one
    /// (foursquareSwarm's venue Address is not the address of its Passive position).</summary>
    public static IReadOnlyList<ColumnInfo> Find(IReadOnlyList<ColumnInfo> columns) =>
        GeoExtractor.GeoPairs(columns).Count == 0 ? [] : columns.Where(c => Names.Contains(GeoExtractor.Key(c.Display))).ToList();

    /// <summary>The address the record itself carries (its <see cref="Find"/> columns, joined in order), only when the
    /// artifact's first pair holds a valid position in the record; null otherwise, as the record's position then comes
    /// from a later pair the address does not belong to.</summary>
    public static string? Device(ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        object? Value(ColumnInfo col)
        {
            for (var i = 0; i < cols.Count && i < values.Length; i++) if (cols[i] == col) return values[i];
            return null;
        }
        var pairs = GeoExtractor.GeoPairs(a);
        if (pairs.Count == 0 || GeoExtractor.Coord(Value(pairs[0].Lat), Value(pairs[0].Lon)) is null) return null;
        var known = Find(cols);
        return string.Join(", ", cols.Select((c, i) => i < values.Length && known.Contains(c) ? ValueFormatter.Format(values[i], c) : "").Where(v => v != "")) is { Length: > 0 } d ? d : null;
    }
}
