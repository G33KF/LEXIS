namespace AleappReader.Core.Coe;

/// <summary>Groups of events of the same lane and kind, each no more than <c>seconds</c> after the previous one;
/// events of other kinds in between do not split a group. Groups in time order (then lane).</summary>
public static class CoeClusters
{
    /// <summary>The bulk statistics kinds: one row per app per bucket of hours (netstats: 2 h), thousands a day.</summary>
    public static bool IsBulk(string kind) => kind is "netstats" or "batterystats" or "usagestats";
    /// <summary>Bulk rows of consecutive buckets are one group (netstats buckets are 2 h apart).</summary>
    public const int BulkSeconds = 2 * 3600;

    public static IReadOnlyList<IReadOnlyList<CoeEvent>> Of(IReadOnlyList<CoeEvent> events, int seconds)
    {
        var result = new List<List<CoeEvent>>();
        foreach (var g in events.GroupBy(e => (e.Lane, e.Kind)))
        {
            var gap = IsBulk(g.Key.Kind) ? Math.Max(seconds, BulkSeconds) : seconds;
            List<CoeEvent>? cur = null;
            foreach (var e in g.OrderBy(e => e.Epoch))
                if (cur is not null && e.Epoch - cur[^1].Epoch <= gap) cur.Add(e);
                else result.Add(cur = [e]);
        }
        return result.OrderBy(c => c[0].Epoch).ThenBy(c => c[0].Lane).ToList<IReadOnlyList<CoeEvent>>();
    }

    /// <summary>The bulk statistics rows tied to a user event of the COE (user: «mostrare singoli solo gli eventi effettivamente
    /// collegabili ad altri elementi utente»): a user event of the same device, of the same app (its package or its name,
    /// "com.facebook.orca" is Messenger), inside the row's bucket (Epoch to End). The others stay grouped.</summary>
    public static HashSet<CoeRef> LinkedBulk(IReadOnlyList<CoeEvent> events, Func<CoeEvent, bool> isUser)
    {
        // an app by its package and by its name: a call of "Facebook" read from com.facebook.orca's folder is that package's
        static IEnumerable<string> Keys(string app, string package) =>
            new[] { package, app, MediaOrigin.AppName(package) ?? "", MediaOrigin.AppName(app) ?? "" }
                .Where(k => k != "").Select(k => k.ToLowerInvariant()).Distinct();
        var user = events.Where(e => (e.App != "" || e.Package != "") && !IsBulk(e.Kind) && isUser(e))
            .SelectMany(e => Keys(e.App, e.Package).Select(k => (Key: (e.Ref.Device, k), e.Epoch)))
            .GroupBy(x => x.Key).ToDictionary(x => x.Key, x => x.Select(y => y.Epoch).Order().ToArray());
        var linked = new HashSet<CoeRef>();
        foreach (var s in events.Where(e => IsBulk(e.Kind) && e.App != ""))
            foreach (var k in Keys(s.App, ""))
            {
                if (!user.TryGetValue((s.Ref.Device, k), out var times)) continue;
                var i = Array.BinarySearch(times, s.Epoch);
                if (i < 0) i = ~i;   // the first user event at or after the bucket's start
                if (i < times.Length && times[i] <= (s.End ?? s.Epoch)) { linked.Add(s.Ref); break; }
            }
        return linked;
    }
}
