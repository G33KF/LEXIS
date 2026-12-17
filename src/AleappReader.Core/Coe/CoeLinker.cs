using System.Globalization;

namespace AleappReader.Core.Coe;

/// <summary>Each rule can be turned off; its parameters are saved in the layout of the version (P3.1). The last five are the
/// thresholds of the Story (spec 2026-11-10 §4-§5): gap inside a step, radius of a stay, and the windows of T1, T2, T4.</summary>
public sealed record CoeRuleSet(
    bool SameParty = true, bool DeletedButLogged = true, bool SamePlace = true,
    bool Sequence = true, bool SameMedia = true, bool CausedBy = true,
    int DeletedButLoggedSeconds = 60, double SamePlaceMeters = 50, int SamePlaceSeconds = 300,
    int SequenceSeconds = 30, int CausedBySeconds = 30,
    bool OtherSide = true, int OtherSideSeconds = 120, bool CoPresent = true, double CoPresentMeters = 100, int CoPresentSeconds = 300,
    int EpisodeGapSeconds = 600, double StayMeters = 200, int SupportBeforeSeconds = 120, int NotificationSeconds = 60, int PositionSeconds = 600,
    bool CommonParty = true, bool SameAppOtherParties = false)
{
    public static CoeRuleSet Default { get; } = new();

    /// <summary>A number typed in the Rules panel, whatever the interface language: seconds are whole, meters take a
    /// decimal comma or point. No sign, no thousands separator; anything else throws (the status bar shows the message).</summary>
    public static int ParseSeconds(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw NotANumber();

    public static double ParseMeters(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var m) && double.IsFinite(m)
            ? m : throw NotANumber();

    static ArgumentException NotANumber() => new(Loc.T("Write whole seconds and meters as numbers (decimal point or comma)."));

    /// <summary>A rule value as the configuration window and a version's change line name it: words and unit, never a code.</summary>
    public static string Label(string property) => property switch
    {
        nameof(SameParty) => Loc.T("Same contact one after the other"),
        nameof(DeletedButLogged) => Loc.T("In the logs with no message or call"),
        nameof(DeletedButLoggedSeconds) => Loc.T("In the logs with no message or call: window (s)"),
        nameof(SamePlace) => Loc.T("Same place"),
        nameof(SamePlaceMeters) => Loc.T("Same place: distance (m)"),
        nameof(SamePlaceSeconds) => Loc.T("Same place: window (s)"),
        nameof(Sequence) => Loc.T("Unlock, app, message"),
        nameof(SequenceSeconds) => Loc.T("Unlock, app, message: window (s)"),
        nameof(SameMedia) => Loc.T("Same file"),
        nameof(CausedBy) => Loc.T("Notification, app, reply"),
        nameof(CausedBySeconds) => Loc.T("Notification, app, reply: window (s)"),
        nameof(OtherSide) => Loc.T("Other side on another phone"),
        nameof(OtherSideSeconds) => Loc.T("Other side on another phone: window (s)"),
        nameof(CoPresent) => Loc.T("Phones in one place"),
        nameof(CoPresentMeters) => Loc.T("Phones in one place: distance (m)"),
        nameof(CoPresentSeconds) => Loc.T("Phones in one place: window (s)"),
        nameof(CommonParty) => Loc.T("Common contact on more phones"),
        nameof(SameAppOtherParties) => Loc.T("A subject: the same app also with other contacts"),
        nameof(EpisodeGapSeconds) => Loc.T("Story: a step ends after a gap of (s)"),
        nameof(StayMeters) => Loc.T("Story: a stay is within (m)"),
        nameof(SupportBeforeSeconds) => Loc.T("Story: phone woken before a sent message, within (s)"),
        nameof(NotificationSeconds) => Loc.T("Story: notification of a received message, within (s)"),
        nameof(PositionSeconds) => Loc.T("Story: position of the phone, within (s)"),
        _ => property,
    };
}

/// <summary>The deterministic links of a COE (spec §6). No rule states intent: each states a proximity or a shared value.</summary>
public static class CoeLinker
{
    public static string When(long epoch, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(epoch), zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    static readonly Dictionary<string, string[]> PackageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["org.thoughtcrime.securesms"] = ["signal"],
        ["com.tencent.mm"] = ["wechat", "weixin"],
        ["com.facebook.orca"] = ["messenger"],
        ["com.google.android.apps.messaging"] = ["messages", "sms"],
        ["com.android.mms"] = ["messages", "sms"],
        ["com.samsung.android.messaging"] = ["messages", "sms"],
        ["com.whatsapp.w4b"] = ["whatsapp business"],
        // iOS bundle ids whose parts do not name the app
        ["ph.telegra.Telegraph"] = ["telegram"],
        ["com.tencent.xin"] = ["wechat", "weixin"],
        ["com.toyopagroup.picaboo"] = ["snapchat"],
        ["com.facebook.Messenger"] = ["messenger"],
        ["com.apple.MobileSMS"] = ["messages", "sms", "imessage"],
        ["net.whatsapp.WhatsAppSMB"] = ["whatsapp business"],
    };

    /// <summary>A package and an app name (or two of either) of the same app; true when one is unknown.</summary>
    public static bool AppMatches(string a, string b)
    {
        if (a == "" || b == "") return true;
        static bool Named(string package, string app) =>
            PackageNames.TryGetValue(package, out var names) && names.Any(n => app.Contains(n, StringComparison.OrdinalIgnoreCase));
        return Named(a, b) || Named(b, a)
            || a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<CoeLink> Link(CoeGraph g, CoeRuleSet rules, TimeZoneInfo zone, CancellationToken ct = default) =>
        Links(g, rules, zone, _ => false, ct);

    /// <summary><paramref name="hidden"/>: the records the examiner excluded. The rules that choose one event among several
    /// (R6 the nearest pair, R9 the first of a device) choose among the others, so an exclusion moves the link to the next
    /// event and does not lose it.</summary>
    static List<CoeLink> Links(CoeGraph g, CoeRuleSet rules, TimeZoneInfo zone, Func<CoeRef, bool> hidden, CancellationToken ct)
    {
        var ev = g.Events.OrderBy(e => e.Epoch).ThenBy(e => e.Ref.Device).ThenBy(e => e.Ref.TableName, StringComparer.Ordinal)
            .ThenBy(e => e.Ref.RowId).ToList();
        var links = new List<CoeLink>();
        if (rules.SameParty) SameParty(ev, g.Segments, zone, links);
        if (rules.DeletedButLogged) DeletedButLogged(ev, g.Segments, g.Truncated, rules, zone, links);
        ct.ThrowIfCancellationRequested();
        if (rules.SamePlace) SamePlace(ev, rules, links);
        if (rules.Sequence) Sequence(ev, rules, zone, links);
        ct.ThrowIfCancellationRequested();
        if (rules.SameMedia) SameMedia(ev, links, ct);
        if (rules.CausedBy) CausedBy(ev, rules, zone, links);
        ct.ThrowIfCancellationRequested();
        if (rules.OtherSide) OtherSide(ev, g, rules, zone, hidden, links);
        if (rules.CommonParty) CommonParty(ev, g, zone, hidden, links);
        if (rules.CoPresent) CoPresent(ev, rules, zone, links, ct);
        var at = ev.ToDictionary(e => e.Ref, e => e.Epoch); // one event per record (P1.4)
        return links.OrderBy(l => at[l.From]).ThenBy(l => l.Rule, StringComparer.Ordinal).ThenBy(l => at[l.To]).ToList();
    }

    /// <summary>The links of the collected graph without those touching an excluded record. An exclusion hides, it does not
    /// remove: the rules (R2 above all, an absence rule) still see the excluded record; R6 and R9, which choose one event
    /// among several, choose among the records left.</summary>
    public static IReadOnlyList<CoeLink> Link(CoeGraph collected, CoeRuleSet rules, TimeZoneInfo zone, IReadOnlyCollection<CoeExclusion> excluded,
        CancellationToken ct = default)
    {
        var x = excluded.Select(e => (e.Device, e.TableName, e.RowId)).ToHashSet();
        bool Out(CoeRef r) => x.Contains((r.Device, r.TableName, r.RowId));
        return Links(collected, rules, zone, Out, ct).Where(l => !Out(l.From) && !Out(l.To)).ToList();
    }

    static int SegmentOf(IReadOnlyList<CoeSegment> segments, long t)
    {
        for (int i = 0; i < segments.Count; i++)
            if (t >= segments[i].From && t <= segments[i].To) return i;
        return -1;
    }

    // R1: consecutive communications of the same device with the same party, in the same segment.
    static void SameParty(List<CoeEvent> ev, IReadOnlyList<CoeSegment> segments, TimeZoneInfo zone, List<CoeLink> links)
    {
        var last = new Dictionary<(int, string, int), CoeEvent>();
        foreach (var e in ev.Where(e => e.Lane == CoeLane.Communications && e.Party != ""))
        {
            var seg = SegmentOf(segments, e.Epoch);
            if (seg < 0) continue;
            var key = (e.Ref.Device, e.Party, seg);
            if (last.TryGetValue(key, out var p))
                links.Add(new CoeLink(p.Ref, e.Ref, CoeLinkKind.SameParty, "R1",
                    Loc.T("Same party {0}: {1}, then {2} ({3} s later; time proximity only)",
                        e.PartyShown, When(p.Epoch, zone), When(e.Epoch, zone), e.Epoch - p.Epoch),
                    e.Epoch - p.Epoch, null));
            last[key] = e;
        }
    }

    // R2: a call, SMS or notification in the device's logs with no communication of the same kind (app) within ±N seconds.
    // Only where the graph holds every communication of those ±N s: inside one segment, and on a truncated graph before the
    // last kept communication that is no anchor (the collector keeps the earliest; that second's ties may be cut, hence >=).
    // ponytail: a graph cut in another lane is held to the same bound; a Truncated per lane if that hides too much.
    // ponytail: a device whose report has no Calls (Messages) artifact gets one R2 per logged call (SMS): true to the letter, but the
    // source is missing, not a record; skip those devices once the graph carries which macro categories each manifest holds.
    static void DeletedButLogged(List<CoeEvent> ev, IReadOnlyList<CoeSegment> segments, bool truncated, CoeRuleSet r, TimeZoneInfo zone,
        List<CoeLink> links)
    {
        var n = r.DeletedButLoggedSeconds;
        var comms = ev.Where(e => e.Lane == CoeLane.Communications).ToList();
        var cut = truncated ? comms.Where(c => !c.IsAnchor).Select(c => c.Epoch).DefaultIfEmpty(long.MinValue).Max() : long.MaxValue;
        // any time of the record: a received SMS sits on its Date Sent (the SMSC's clock), its Date may be minutes later
        var times = comms.SelectMany(c => c.OtherTimes.Prepend(c.Epoch).Select(t => (T: t, C: c))).OrderBy(x => x.T).ToList();
        foreach (var d in ev.Where(e => e.Lane == CoeLane.Device && e.Kind is "call-log" or "sms-log" or "notification"))
        {
            if (d.Epoch + n >= cut || !segments.Any(s => d.Epoch - n >= s.From && d.Epoch + n <= s.To)) continue;
            bool Matches(CoeEvent c) => c.Ref.Device == d.Ref.Device && d.Kind switch
            {
                "call-log" => c.Kind == "calls",
                "sms-log" => c.Kind == "messages",
                _ => AppMatches(d.App, c.App),
            };
            int lo = 0, hi = times.Count; // the first time >= d - n, then only the times within ±n
            while (lo < hi) { var m = (lo + hi) / 2; if (times[m].T < d.Epoch - n) lo = m + 1; else hi = m; }
            var found = false;
            for (var i = lo; i < times.Count && times[i].T <= d.Epoch + n && !found; i++) found = Matches(times[i].C);
            if (found) continue;
            var when = When(d.Epoch, zone);
            links.Add(new CoeLink(d.Ref, d.Ref, CoeLinkKind.DeletedButLogged, "R2", d.Kind switch
            {
                "call-log" => Loc.T("Call in the system logs at {0}; no call record within {1} s", when, n),
                "sms-log" => Loc.T("SMS in the system logs at {0}; no message within {1} s", when, n),
                _ => Loc.T("Notification at {0}; no communication of the same app within {1} s", when, n),
            }, null, null));
        }
    }
    // R3: a position and an event of another lane with a place, same device, within the radius and the window.
    static void SamePlace(List<CoeEvent> ev, CoeRuleSet r, List<CoeLink> links)
    {
        var geo = ev.Where(e => e.Where is not null).ToList(); // in time order, as ev
        // ponytail: O(n²) within the window over the events with a place; a sweep on epoch if it is ever slow
        for (int i = 0; i < geo.Count; i++)
            for (int j = i + 1; j < geo.Count; j++)
            {
                var (a, b) = (geo[i], geo[j]);
                if (b.Epoch - a.Epoch > r.SamePlaceSeconds) break;
                if ((a.Lane == CoeLane.Positions) == (b.Lane == CoeLane.Positions) || a.Ref.Device != b.Ref.Device) continue;
                var m = CrossDevice.Meters(a.Where!.Lat, a.Where.Lon, b.Where!.Lat, b.Where.Lon);
                if (m <= r.SamePlaceMeters)
                    links.Add(new CoeLink(a.Ref, b.Ref, CoeLinkKind.SamePlace, "R3",
                        Loc.T("Same place: {0} m apart, {1} s apart", Math.Round(m), b.Epoch - a.Epoch), b.Epoch - a.Epoch, m));
            }
    }
    static string Shown(CoeEvent e) { var k = CoeKinds.KindText(e.Lane, e.Kind); return e.App != "" ? $"{k} ({e.App})" : k; }

    /// <summary>Parts of a package that name no app ("org.telegram.messenger" is Telegram, not any "Messenger").</summary>
    static readonly HashSet<string> GenericParts = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "android", "app", "apps", "mobile", "lite", "beta", "pro", "free", "client", "im",
        "messenger", "messaging", "message", "messages", "chat", "mail", "sms",
    };

    /// <summary>start → the first foreground within N s that is followed by a matching communication within N s of it (else the
    /// first foreground: the launcher often comes between an unlock and the app opened from it); each link once.
    /// <paramref name="text"/> is already translated (a literal Loc.T at the caller, for LocTests): {0} at {1}, then {2}, {3} = Δ seconds.</summary>
    static void Chain(List<CoeEvent> ev, Func<CoeEvent, bool> start, Func<CoeEvent, bool> communication, int seconds,
        bool sameAppFromStart, CoeLinkKind kind, string rule, string text, TimeZoneInfo zone, List<CoeLink> links)
    {
        var done = new HashSet<(CoeRef, CoeRef)>();
        void Add(CoeEvent a, CoeEvent b)
        {
            if (done.Add((a.Ref, b.Ref)))
                links.Add(new CoeLink(a.Ref, b.Ref, kind, rule,
                    string.Format(CultureInfo.InvariantCulture, text, Shown(a), When(a.Epoch, zone), Shown(b), b.Epoch - a.Epoch), b.Epoch - a.Epoch, null));
        }
        // "the same app" is a claim, so AppMatches' tolerance is not used: an unknown app proves nothing, two packages are equal
        // (com.whatsapp is not com.whatsapp.w4b), a name is a whole part of the package or its known name ("Line" is not org.lineageos.jelly)
        static bool Same(string x, string y)
        {
            if (x == "" || y == "") return false;
            if (CoeKinds.PackageIn(x) != x) (x, y) = (y, x);
            if (CoeKinds.PackageIn(x) != x || CoeKinds.PackageIn(y) == y) return x.Equals(y, StringComparison.OrdinalIgnoreCase);
            return x.Split('.').Any(p => !GenericParts.Contains(p) && p.Equals(y, StringComparison.OrdinalIgnoreCase))
                || PackageNames.TryGetValue(x, out var names) && names.Any(n => y.Contains(n, StringComparison.OrdinalIgnoreCase));
        }
        // ev is in epoch order: the events of [t, t + seconds] that fit, from the first at t
        IEnumerable<CoeEvent> Within(long t, Func<CoeEvent, bool> fits)
        {
            int lo = 0, hi = ev.Count;
            while (lo < hi) { var m = (lo + hi) / 2; if (ev[m].Epoch < t) lo = m + 1; else hi = m; }
            for (var i = lo; i < ev.Count && ev[i].Epoch - t <= seconds; i++) if (fits(ev[i])) yield return ev[i];
        }
        foreach (var a in ev.Where(e => e.Lane == CoeLane.Device && start(e)))
        {
            var fgs = Within(a.Epoch, e => e.Ref.Device == a.Ref.Device && e.Lane == CoeLane.Device && e.Kind == "app-foreground"
                && (!sameAppFromStart || Same(a.App, e.App))).ToList();
            if (fgs.Count == 0) continue;
            var chain = fgs.Select(fg => (fg, c: Within(fg.Epoch, e => e.Ref.Device == a.Ref.Device && e.Lane == CoeLane.Communications
                && communication(e) && Same(fg.App, e.App)).FirstOrDefault())).FirstOrDefault(x => x.c is not null);
            Add(a, chain.fg ?? fgs[0]);
            if (chain.c is not null) Add(chain.fg!, chain.c);
        }
    }

    // R4: unlock or screen on → app in the foreground → communication of that app.
    static void Sequence(List<CoeEvent> ev, CoeRuleSet r, TimeZoneInfo zone, List<CoeLink> links) =>
        Chain(ev, e => e.Kind is "unlock" or "screen-on", _ => true, r.SequenceSeconds, false, CoeLinkKind.Sequence, "R4",
            Loc.T("Within {3} s: {0} at {1}, then {2} (time proximity only)"), zone, links);

    /// <summary>The id of a file a record names only by its path (no copy in the report): the path in the phone's shared storage.</summary>
    public const string PathRef = "path:";

    static readonly System.Text.RegularExpressions.Regex SharedRoot = new(@"^(?:.*?/)?(?:storage/emulated/(?<u>\d+)|data/media/(?<u>\d+)|sdcard|storage/self/primary)/",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>A file's path in the phone's shared storage, the same whichever alias names it (storage/emulated/0, data/media/0,
    /// sdcard, storage/self/primary, also under an extraction's folder) → "0/DCIM/x.jpg"; null for any other path (an app's
    /// private folder, a database) and for a URL.</summary>
    public static string? SharedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains("://", StringComparison.Ordinal)) return null;
        var p = path.Trim().Replace('\\', '/');
        var m = SharedRoot.Match(p);
        return m.Success ? $"{(m.Groups["u"].Success ? m.Groups["u"].Value : "0")}/{p[m.Length..]}" : null;
    }

    // R5: the same file in a communication and in another record, in two messages (forwarded) or on two phones: same reference or
    // same file on one device (LAVA's reference is a hash of the path in the extraction: two phones can share it; a record naming
    // the file only by its path, by that path in the shared storage, Task 19), else the same bytes on any device, else the same
    // hash the app stored with each record (Task 62: also when no copy is in the report). Two records of one phone that are not
    // communications stay apart: they are the gallery's, the caches' and the file managers' records of one file.
    static void SameMedia(List<CoeEvent> ev, List<CoeLink> links, CancellationToken ct)
    {
        var items = ev.SelectMany(e => e.Media.Select(m => (E: e, M: m))).ToList();
        var done = new HashSet<(CoeRef, CoeRef)>();
        void Pair(CoeEvent x, CoeEvent y, string text)
        {
            if (x.Ref == y.Ref || x.Lane != CoeLane.Communications && y.Lane != CoeLane.Communications && x.Ref.Device == y.Ref.Device) return;
            var (a, b) = y.Epoch < x.Epoch ? (y, x) : (x, y);
            if (done.Add((a.Ref, b.Ref))) links.Add(new CoeLink(a.Ref, b.Ref, CoeLinkKind.SameMedia, "R5", text, b.Epoch - a.Epoch, null));
        }
        static IEnumerable<string> Keys(int device, MediaRef m)
        {
            if (m.RefId != "") yield return $"{device}|id:{m.RefId}";
            if (m.FullPath is { } p) yield return $"{device}|path:{p}";
            if (SharedPath(m.SourcePath) is { } s) yield return $"{device}|shared:{s}";
        }
        foreach (var g in items.SelectMany(x => Keys(x.E.Ref.Device, x.M).Select(k => (k, x))).GroupBy(p => p.k, p => p.x, StringComparer.OrdinalIgnoreCase))
        {
            var list = g.ToList();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                    Pair(list[i].E, list[j].E, Loc.T("Same file {0}", list[i].M.Name));
        }
        // the app's own hash, not one LEXIS computed: kept by the app also when the file is gone (view once, deleted)
        foreach (var g in ev.Where(e => e.AppHash != "").GroupBy(e => e.AppHash, StringComparer.Ordinal))
        {
            var list = g.ToList();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                    Pair(list[i], list[j], Loc.T("Same media hash stored by the app with both records: {0} (the app's own hash, not computed by LEXIS)", g.Key));
        }
        // each file hashed once, however many events carry it (those are already paired by path above)
        var files = items.Where(x => x.M.Exists).GroupBy(x => x.M.FullPath ?? $"{x.E.Ref.Device}|{x.M.RefId}", StringComparer.OrdinalIgnoreCase)
            .Select(f => f.ToList()).ToList();
        foreach (var same in MediaUses.SameContent(files, f => f[0].M.Size, f => f[0].M.OpenRead(), ct))
            for (int i = 0; i < same.Count; i++)
                for (int j = i + 1; j < same.Count; j++)
                    foreach (var x in same[i])
                        foreach (var y in same[j])
                            Pair(x.E, y.E, Loc.T("Same file content: {0} and {1} ({2} bytes, SHA-256)", x.M.Name, y.M.Name, x.M.Size));
    }

    // R8: notification → its app in the foreground → a message sent by that app (a read is not recorded: not covered).
    static void CausedBy(List<CoeEvent> ev, CoeRuleSet r, TimeZoneInfo zone, List<CoeLink> links) =>
        Chain(ev, e => e.Kind == "notification", e => e.IsSent, r.CausedBySeconds, true, CoeLinkKind.CausedBy, "R8",
            Loc.T("After a notification: {0} at {1}, then {2} {3} s later (time proximity only)"), zone, links);

    static string NameOf(CoeGraph g, int device) =>
        device < g.Names.Count && g.Names[device] != "" ? g.Names[device] : Loc.T("Device {0}", device + 1);

    // R6: a communication sent on device A to an owner of device B, and on B one of the same kind received from an owner of A
    // within ±N s (a message: the same whole text, or a media on both sides when neither has text; a call has none); the nearest
    // pairs first, each event once. Link: sent → received.
    // No owner found on a device: no R6 to or from it. The clocks of two devices can differ: the tolerance covers it.
    // A number both devices own (one SIM moved between them) names neither side: a call to it is no call to the other device.
    // A group: sent on A in a group (an identified group id, the same on every member's phone), and on B received in the same
    // group from an owner of A; a group message has one other side on each other device.
    static void OtherSide(List<CoeEvent> ev, CoeGraph g, CoeRuleSet r, TimeZoneInfo zone, Func<CoeRef, bool> hidden, List<CoeLink> links)
    {
        if (g.Owners.Count < 2) return;
        bool Owns(int device, string party) => device < g.Owners.Count && g.Owners[device].Contains(party) && g.Owners.Count(o => o.Contains(party)) == 1;
        bool InGroup(CoeEvent s, CoeEvent x) => x.From != "" && s.Party == x.Party && !s.Party.Contains('|') && Owns(s.Ref.Device, x.From);
        var com = ev.Where(e => e.Lane == CoeLane.Communications && e.Party != "" && !hidden(e.Ref)).ToList();   // an excluded record takes no pair
        var got = com.Where(e => !e.IsSent).ToList(); // in time order, as ev
        var pairs = new List<(CoeEvent S, CoeEvent X, long D)>();
        foreach (var s in com.Where(e => e.IsSent))
        {
            int lo = 0, hi = got.Count;
            while (lo < hi) { var m = (lo + hi) / 2; if (got[m].Epoch < s.Epoch - r.OtherSideSeconds) lo = m + 1; else hi = m; }
            for (var i = lo; i < got.Count && got[i].Epoch <= s.Epoch + r.OtherSideSeconds; i++)
            {
                var x = got[i];
                if (x.Ref.Device != s.Ref.Device && x.Kind == s.Kind && (s.Kind == "calls" || SameMessage(s, x))
                    && (Owns(x.Ref.Device, s.Party) && Owns(s.Ref.Device, x.Party) || InGroup(s, x)))
                    pairs.Add((s, x, Math.Abs(x.Epoch - s.Epoch)));
            }
        }
        string State(CoeEvent e) => ConversationBuilder.LabelOf(e.Recovery, e.RecoveredVia) is { Length: > 0 } l ? l : Loc.T("in the live database");
        var used = new HashSet<(CoeRef, int)>(); // each event once toward each other device: a group message is received on every member's phone
        foreach (var (s, x, d) in pairs.OrderBy(p => p.D)) // stable: equal gaps keep the time order
        {
            if (!used.Add((s.Ref, x.Ref.Device))) continue;
            if (!used.Add((x.Ref, s.Ref.Device))) { used.Remove((s.Ref, x.Ref.Device)); continue; }
            var (a, b) = (NameOf(g, s.Ref.Device), NameOf(g, x.Ref.Device));
            var text = Loc.T("The other side: sent on {0} at {1}, received on {2} at {3} ({4} s apart, tolerance ±{5} s; device clocks can differ)",
                a, When(s.Epoch, zone), b, When(x.Epoch, zone), d, r.OtherSideSeconds);
            if (x.From != "" && InGroup(s, x)) text += " · " + Loc.T("in the group {0}, from the owner of {1}", x.PartyShown, a);
            if (s.Recovery != x.Recovery) text += " · " + Loc.T("on {0}: {1}; on {2}: {3}", a, State(s), b, State(x));
            if (s.Kind != "calls" && Cut(s, x) is var (part, whole) && part > 0)
                text += " · " + Loc.T("the recovered text is cut short: its {0} characters are the start of the other side's {1}", part, whole);
            links.Add(new CoeLink(s.Ref, x.Ref, CoeLinkKind.OtherSide, "R6", text, d, null));
        }
    }

    /// <summary>The same message on two devices: the whole text when either has one (the label is cut at 120 characters, and
    /// two long messages can start alike); with no text, the label, or a media on both sides (its file name differs per device).
    /// Two apps store one text with their own line ends, spaces at the ends and accents (composed or not): those do not count.</summary>
    static bool SameMessage(CoeEvent s, CoeEvent x) =>
        s.Text != "" || x.Text != "" ? Plain(s.Text) == Plain(x.Text) || Cut(s, x).Part > 0
        : s.Label == x.Label || s.Media.Count > 0 && x.Media.Count > 0;

    /// <summary>The fewest characters a cut text must keep to stand for a message: a shorter start is common to many.</summary>
    const int CutMin = 20;

    /// <summary>A compatible length (spec §6, R6): a recovered copy (deleted, carved, from a log) often keeps only the start of
    /// the text. When one side is recovered and the other not, and the recovered text (at least <see cref="CutMin"/> characters)
    /// is the start of the other's, the two are one message: its length and the other's; (0, 0) otherwise. The message ID
    /// of the apps is not among the columns of the reports, so it cannot be compared.</summary>
    static (int Part, int Whole) Cut(CoeEvent s, CoeEvent x)
    {
        if (s.Recovery == x.Recovery || s.Text == "" || x.Text == "") return (0, 0);
        var (r, live) = s.Recovery != RecoveryKind.None ? (Plain(s.Text), Plain(x.Text)) : (Plain(x.Text), Plain(s.Text));
        if (x.Recovery != RecoveryKind.None && s.Recovery != RecoveryKind.None) return (0, 0);   // both recovered: whole texts only
        r = r.TrimEnd('…', '.', ' ');
        return r.Length >= CutMin && r.Length < live.Length && live.StartsWith(r, StringComparison.Ordinal) ? (r.Length, live.Length) : (0, 0);
    }

    static string Plain(string s) => s.ReplaceLineEndings("\n").Trim().Normalize();

    // R9: a party no device of the COE owns, identified (a number, an account, a group: not a name only), with communications
    // on two or more devices: its first event on each device is linked to its first on the next device, in time order.
    // The same identifier on the devices and nothing more: it does not say the events are related.
    // A device whose own accounts were not found cannot leave its own number out: the rule still runs (two devices are
    // read together to find who they share) and each link says it.
    static void CommonParty(List<CoeEvent> ev, CoeGraph g, TimeZoneInfo zone, Func<CoeRef, bool> hidden, List<CoeLink> links)
    {
        if (g.Owners.Count < 2) return;
        var first = new Dictionary<string, List<CoeEvent>>(StringComparer.Ordinal); // per party: its first event of each device, in time order as ev
        foreach (var e in ev.Where(e => e.Lane == CoeLane.Communications && e.Party != "" && !e.Party.Contains('|') && !hidden(e.Ref))) // "table|name": no identifier
        {
            if (g.Owners.Any(o => o.Contains(e.Party))) continue;
            if (!first.TryGetValue(e.Party, out var l)) first[e.Party] = l = [];
            if (l.All(p => p.Ref.Device != e.Ref.Device)) l.Add(e);
        }
        var unknown = Enumerable.Range(0, g.Owners.Count).Where(d => g.Owners[d].Count == 0).Select(d => NameOf(g, d)).ToList();
        var caveat = unknown.Count == 0 ? "" : " · " + Loc.T("own accounts not found for {0}: the contact can be the own account of one of these devices", string.Join(", ", unknown));
        foreach (var l in first.Values)
            for (var i = 1; i < l.Count; i++)
            {
                var (a, b) = (l[i - 1], l[i]);
                links.Add(new CoeLink(a.Ref, b.Ref, CoeLinkKind.CommonParty, "R9",
                    Loc.T("Common contact {0}: {1} communicates with it at {2}, {3} at {4} ({5} s apart; the same identifier on both devices, not proof the two events are related)",
                        a.PartyShown, NameOf(g, a.Ref.Device), When(a.Epoch, zone), NameOf(g, b.Ref.Device), When(b.Epoch, zone), b.Epoch - a.Epoch) + caveat,
                    b.Epoch - a.Epoch, null));
            }
    }

    // R7: positions of two or more devices near each other in space and time (CrossDevice.CoPresences, Groups); in each group a
    // position is linked to the next position of another device it is itself near. Records near each other, not a meeting.
    // ponytail: every pair is kept (no cap): the graph holds at most 5,000 events per lane; a cap if a case ever makes too many.
    static void CoPresent(List<CoeEvent> ev, CoeRuleSet r, TimeZoneInfo zone, List<CoeLink> links, CancellationToken ct)
    {
        var pos = ev.Where(e => e.Lane == CoeLane.Positions && e.Where is not null).ToList();
        if (pos.Select(e => e.Ref.Device).Distinct().Count() < 2) return;
        var of = new Dictionary<(int, GeoPoint), CoeEvent>();
        var per = Enumerable.Range(0, pos.Max(e => e.Ref.Device) + 1).Select(_ => new List<GeoPoint>()).ToList();
        foreach (var e in pos)
        {
            var p = e.Where! with { Epoch = e.Epoch };
            if (of.TryAdd((e.Ref.Device, p), e)) per[e.Ref.Device].Add(p);
        }
        var (hits, _) = CrossDevice.CoPresences(per, r.CoPresentMeters, TimeSpan.FromSeconds(r.CoPresentSeconds), int.MaxValue, ct);
        var hit = new Dictionary<(DevicePoint, DevicePoint), CoPresence>();
        foreach (var h in hits) { hit[(h.A, h.B)] = h; hit[(h.B, h.A)] = h; }
        foreach (var grp in CrossDevice.Groups(hits))
        {
            var pts = grp.Points; // by time, then device
            for (int i = 0; i < pts.Count; i++)
                for (int j = i + 1; j < pts.Count && pts[j].Epoch - pts[i].Epoch <= r.CoPresentSeconds; j++)
                    if (pts[j].Device != pts[i].Device && hit.TryGetValue((pts[i], pts[j]), out var h))
                    {
                        links.Add(new CoeLink(of[(pts[i].Device, pts[i].Point)].Ref, of[(pts[j].Device, pts[j].Point)].Ref, CoeLinkKind.SamePlace, "R7",
                            Loc.T("{0} devices near each other from {1} to {2} (up to {3} m apart); these two positions {4} m and {5} s apart. Records near each other, not proof of a meeting",
                                grp.Devices.Count, When(grp.From, zone), When(grp.To, zone), Math.Round(grp.MaxMeters), Math.Round(h.Meters), h.Seconds)
                            // seen on real cases: every 0 s pair was a place synced by a shared account or a location sent in a chat
                            + (h.Seconds == 0 ? " · " + Loc.T("the same second on both devices: probably one record copied between them (a synced account, a location sent in a chat), not two positions") : ""),
                            h.Seconds, h.Meters));
                        break;
                    }
        }
    }
}
