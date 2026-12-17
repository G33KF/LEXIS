using System.Globalization;

namespace AleappReader.Core.Coe;

/// <summary>The events of a COE written short for the Quick AI mode (Task 181, spec §4): the anchor, the highlighted, the
/// marked and the primary events one line each as always; positions as stays and moves (the E4 rule of the Story);
/// secondary events one line per minute, kind and app; hidden events only counted. Each short line cites the keys it rests
/// on (the first and last point, one record of the minute): only those can be cited. A COE of several devices
/// (<paramref name="device"/> names each, "" for one device) never puts two devices in one short line.</summary>
public static class CoeCondense
{
    public static string Lines(IReadOnlyList<CoeEvent> events, Func<CoeEvent, bool> whole, Func<CoeEvent, CoeTier> tier,
                               Func<CoeEvent, string> line, TimeZoneInfo zone, CoeRuleSet rules, Func<int, string>? device = null)
    {
        string On(int d) => device?.Invoke(d) is { Length: > 0 } n ? n + " · " : "";
        var lines = new List<(long At, string Text)>();
        var hidden = new Dictionary<(int Device, string Kind), int>();
        var points = new List<CoeEvent>();
        var minutes = new Dictionary<(int Device, long Minute, string Kind, string App), List<CoeEvent>>();
        foreach (var e in events)
            if (whole(e)) lines.Add((e.Epoch, line(e)));
            else if (e.Lane == CoeLane.Positions && e.Where is not null) points.Add(e);
            else
                switch (tier(e))
                {
                    case CoeTier.Primary: lines.Add((e.Epoch, line(e))); break;
                    case CoeTier.Hidden: hidden[(e.Ref.Device, e.Kind)] = hidden.GetValueOrDefault((e.Ref.Device, e.Kind)) + 1; break;
                    default:
                        var at = (e.Ref.Device, e.Epoch - Mod(e.Epoch + Offset(e.Epoch, zone), 60), e.Kind, e.App);
                        if (!minutes.TryGetValue(at, out var list)) minutes[at] = list = [];
                        list.Add(e);
                        break;
                }
        foreach (var run in points.GroupBy(e => e.Ref.Device).SelectMany(d => CoeStoryBuilder.Runs(d.OrderBy(e => e.Epoch), rules.EpisodeGapSeconds)))
            lines.Add((run[0].Epoch, run.Count == 1 ? line(run[0]) : On(run[0].Ref.Device) + Place(run, zone, rules)));
        foreach (var ((d, minute, kind, app), list) in minutes)
            lines.Add((minute, string.Create(CultureInfo.InvariantCulture,
                $"{CoeLinker.When(minute, zone)} {On(d)}{kind}{(app != "" ? " app " + app : "")} ×{list.Count} {CoeReview.KeyOf(list[0].Ref)}")));
        var text = string.Concat(lines.OrderBy(l => l.At).Select(l => l.Text + "\n"));
        foreach (var d in hidden.Keys.Select(k => k.Device).Distinct().Order())
            text += On(d) + "Hidden technical events: " + string.Join(", ", hidden.Where(h => h.Key.Device == d)
                .OrderByDescending(h => h.Value).ThenBy(h => h.Key.Kind, StringComparer.Ordinal)
                .Select(h => string.Create(CultureInfo.InvariantCulture, $"{h.Key.Kind} ×{h.Value}"))) + "\n";
        return text;
    }

    /// <summary>A run of positions (gaps of at most the Story's pause): a stay when every point is within the stay distance of
    /// the first, else a move from the first point to the last.</summary>
    static string Place(List<CoeEvent> run, TimeZoneInfo zone, CoeRuleSet rules)
    {
        var (first, last) = (run[0], run[^1]);
        var (a, b) = (first.Where!, last.Where!);
        var meters = run.Max(e => CrossDevice.Meters(a.Lat, a.Lon, e.Where!.Lat, e.Where.Lon));
        var span = $"from {CoeLinker.When(first.Epoch, zone)} to {CoeLinker.When(last.Epoch, zone)}";
        var keys = $"{run.Count} points {CoeReview.KeyOf(first.Ref)} … {CoeReview.KeyOf(last.Ref)}";
        return meters <= rules.StayMeters
            ? string.Create(CultureInfo.InvariantCulture, $"STAY {span} near {a.Lat:F5},{a.Lon:F5}, {keys}")
            : string.Create(CultureInfo.InvariantCulture, $"MOVE {span}, from {a.Lat:F5},{a.Lon:F5} to {b.Lat:F5},{b.Lon:F5}, {keys}");
    }

    internal static long Offset(long epoch, TimeZoneInfo zone) => (long)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(epoch)).TotalSeconds;
    internal static long Mod(long a, long m) => ((a % m) + m) % m;
}
