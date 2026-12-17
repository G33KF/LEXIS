using System.Globalization;
using System.Text.RegularExpressions;

namespace AleappReader.Core.Coe;

public enum CoeStepKind { Conversation, File, DeviceUse, Place }
public enum CoeOutcome { Supported, NotSupported, Contradicted }
public enum CoeStrength { Recorded, Measured, Inferred }

/// <summary>A column of the Story (spec §3): a device of the COE (Device ≥ 0, key "d&lt;n&gt;") or another party (Device -1, key = the party).</summary>
public sealed record CoePerson(string Key, string Shown, int Device);

/// <summary>A technical check of a user step (spec §5): its rule (T1-T6), its outcome, why, and the technical records it found.</summary>
public sealed record CoeSupport(string Rule, CoeOutcome Outcome, string Explanation, IReadOnlyList<CoeRef> Records);

/// <summary>A row of the Story (spec §4), built by one of the rules E1-E4. People are keys of CoeStory.People, the devices first.
/// Meters: for a place, the farthest position from its first one; Moved: farther than StayMeters.</summary>
public sealed record CoeStep(int Number, CoeStepKind Kind, string Rule, long From, long To, IReadOnlyList<string> People,
    IReadOnlyList<CoeEvent> Events, CoeStrength Strength, IReadOnlyList<CoeSupport> Supports, double? Meters = null, bool Moved = false)
{
    public int Device => Events[0].Ref.Device;
    /// <summary>A conversation or a file: what a person did; device use and places are the technical context.</summary>
    public bool IsUser => Kind is CoeStepKind.Conversation or CoeStepKind.File;
    /// <summary>Holds a record that names the anchor, or an event the collector tied to it: on a file, an element, a place or an app,
    /// the Story shows these steps; the others are activity of the same windows, shown on request.</summary>
    public bool Tied => Events.Any(e => e.IsAnchor || e.Highlighted);
    public CoeOutcome Outcome => Supports.Any(s => s.Outcome == CoeOutcome.Contradicted) ? CoeOutcome.Contradicted
        : Supports.Any(s => s.Outcome == CoeOutcome.Supported) ? CoeOutcome.Supported : CoeOutcome.NotSupported;
}

/// <summary>A stretch with no step that holds technical events: one band of the axis, "context: n technical events".</summary>
public sealed record CoeContext(long From, long To, int Events);

public sealed record CoeStory(IReadOnlyList<CoePerson> People, IReadOnlyList<CoeStep> Steps, IReadOnlyList<CoeContext> Context);

/// <summary>The Story of a COE (spec 2026-11-10 §3-§5): fixed rules group the events into steps and check each user step against
/// the technical events of its device. No rule states intent: a step is a grouping by party, file, device use or place.</summary>
public static partial class CoeStoryBuilder
{
    static readonly HashSet<string> Wake = ["unlock", "screen-on"];
    /// <summary>The end of a use: the screen off, or locked (iOS records the lock, not always the backlight).</summary>
    static readonly HashSet<string> Sleep = ["screen-off", "lock"];

    public static CoeStory Build(CoeGraph g, IReadOnlyList<CoeLink> links, CoeRuleSet rules, IReadOnlyList<string> names, TimeZoneInfo zone)
    {
        var byRef = new Dictionary<CoeRef, CoeEvent>();
        foreach (var e in g.Events) byRef.TryAdd(e.Ref, e);
        var raw = new List<(CoeStepKind Kind, List<CoeEvent> Events)>();

        // E2 file: the events SameMedia joins, and each media event no link joins
        var files = Components(links.Where(l => l.Kind == CoeLinkKind.SameMedia && byRef.ContainsKey(l.From) && byRef.ContainsKey(l.To))
            .Select(l => (l.From, l.To)));
        raw.AddRange(files.Select(c => (CoeStepKind.File, c.Select(r => byRef[r]).OrderBy(e => e.Epoch).ToList())));
        var inFile = files.SelectMany(c => c).ToHashSet();
        raw.AddRange(g.Events.Where(e => e.Lane == CoeLane.Media && !inFile.Contains(e.Ref)).Select(e => (CoeStepKind.File, new List<CoeEvent> { e })));

        Conversations(g, links, rules, inFile, raw);

        // E3 device use, when no conversation or file of the device falls inside it
        var user = raw.SelectMany(s => s.Events).ToList();
        foreach (var use in Uses(g.Events, rules.EpisodeGapSeconds))
            if (!user.Any(e => e.Ref.Device == use[0].Ref.Device && e.Epoch >= use[0].Epoch && e.Epoch <= use[^1].Epoch))
                raw.Add((CoeStepKind.DeviceUse, use));

        // E4 place: one device's positions, gaps up to EpisodeGapSeconds
        raw.AddRange(g.Events.Where(e => e.Lane == CoeLane.Positions && e.Where is not null).GroupBy(e => e.Ref.Device)
            .SelectMany(x => Runs(x.OrderBy(e => e.Epoch), rules.EpisodeGapSeconds)).Select(r => (CoeStepKind.Place, r)));

        var device = g.Events.Where(e => e.Lane == CoeLane.Device).GroupBy(e => e.Ref.Device).ToDictionary(x => x.Key, x => x.OrderBy(e => e.Epoch).ToList());
        var positions = g.Events.Where(e => e.Lane == CoeLane.Positions).GroupBy(e => e.Ref.Device).ToDictionary(x => x.Key, x => x.ToList());
        var steps = raw.OrderBy(s => s.Events[0].Epoch).ThenBy(s => s.Events[0].Ref.Device).ThenBy(s => s.Kind)
            .Select((s, i) =>
            {
                var step = Step(i + 1, s.Kind, s.Events, g, rules);
                return step.IsUser ? step with { Supports = Supports(s.Events, rules, zone, device, positions) } : step;
            }).ToList();
        return new CoeStory(People(g, names, steps), steps, Context(g, steps));
    }

    /// <summary>E1: one device's communications with one party, gaps up to EpisodeGapSeconds; an OtherSide link joins the two
    /// devices' conversations into one step. Events of a file step stay out.</summary>
    static void Conversations(CoeGraph g, IReadOnlyList<CoeLink> links, CoeRuleSet rules, HashSet<CoeRef> inFile,
        List<(CoeStepKind, List<CoeEvent>)> raw)
    {
        var conversations = g.Events.Where(e => e.Lane == CoeLane.Communications && !inFile.Contains(e.Ref))
            .GroupBy(e => (e.Ref.Device, e.Party)).SelectMany(x => Runs(x.OrderBy(e => e.Epoch), rules.EpisodeGapSeconds)).ToList();
        var convOf = new Dictionary<CoeRef, int>();
        for (var i = 0; i < conversations.Count; i++) foreach (var e in conversations[i]) convOf[e.Ref] = i;
        var head = conversations.Select(c => c[0].Ref).ToList();
        // the same chat on two devices (one account on two phones, or one group): the same message at the same second, direction
        // and text (a media with no caption has none); a party no record names is never the same chat
        var shared = conversations.SelectMany((c, i) => c.Where(e => e.Party != "").Select(e => (Key: (e.Party, e.Epoch, e.IsSent, e.Text), i)))
            .GroupBy(x => x.Key).SelectMany(x => x.Skip(1).Select(y => (head[x.First().i], head[y.i])));
        var joined = Components(head.Select(r => (r, r)).Concat(shared).Concat(links
            .Where(l => l.Kind == CoeLinkKind.OtherSide && convOf.ContainsKey(l.From) && convOf.ContainsKey(l.To))
            .Select(l => (head[convOf[l.From]], head[convOf[l.To]]))));
        raw.AddRange(joined.Select(c => (CoeStepKind.Conversation, c.SelectMany(r => conversations[convOf[r]]).OrderBy(e => e.Epoch).ToList())));
    }

    static CoeStep Step(int n, CoeStepKind kind, List<CoeEvent> ev, CoeGraph g, CoeRuleSet rules)
    {
        var people = ev.Select(e => Key(e.Ref.Device))
            .Concat(ev.Where(e => e.Lane == CoeLane.Communications && e.Party != "").Select(e => PersonOf(g, e.Party))).Distinct().ToList();
        var (from, to) = (ev[0].Epoch, ev[^1].Epoch);
        switch (kind)
        {
            case CoeStepKind.Conversation: return new(n, kind, "E1", from, to, people, ev, CoeStrength.Recorded, []);
            case CoeStepKind.File: return new(n, kind, "E2", from, to, people, ev, CoeStrength.Recorded, []);
            case CoeStepKind.DeviceUse: return new(n, kind, "E3", from, to, people, ev, CoeStrength.Inferred, []);
            default:
                var first = ev[0].Where!;
                var meters = ev.Max(e => CrossDevice.Meters(first.Lat, first.Lon, e.Where!.Lat, e.Where.Lon));
                return new(n, kind, "E4", from, to, people, ev, CoeStrength.Measured, [], meters, meters > rules.StayMeters);
        }
    }

    static string Key(int device) => "d" + device.ToString(CultureInfo.InvariantCulture);

    /// <summary>A party owned by exactly one device of the case is that device's column (spec §3); otherwise its own.</summary>
    /// <summary>The Story's key of a party: the device whose owner it is, else the party itself.</summary>
    public static string PersonOf(CoeGraph g, string party)
    {
        var owners = Enumerable.Range(0, g.Owners.Count).Where(d => g.Owners[d].Contains(party)).ToList();
        return owners.Count == 1 ? Key(owners[0]) : party;
    }

    /// <summary>The devices in case order, then the other parties by number of steps, most first.</summary>
    static List<CoePerson> People(CoeGraph g, IReadOnlyList<string> names, List<CoeStep> steps)
    {
        var devices = g.Devices.Select(d => new CoePerson(Key(d), d < names.Count ? names[d] : "#" + (d + 1).ToString(CultureInfo.InvariantCulture), d)).ToList();
        var deviceKeys = devices.Select(p => p.Key).ToHashSet();
        var shown = new Dictionary<string, string>();
        foreach (var e in steps.SelectMany(s => s.Events).Where(e => e.Party != "")) shown.TryAdd(e.Party, CoeStoryText.Readable(e.PartyShown));
        var parties = steps.SelectMany(s => s.People).Where(p => !deviceKeys.Contains(p)).GroupBy(p => p)
            .OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new CoePerson(x.Key, shown.GetValueOrDefault(x.Key, x.Key), -1));
        return [.. devices, .. parties];
    }

    // ponytail: power and airplane state are read from the row's text; a text that says neither leaves the state unknown (no T6)
    [GeneratedRegex(@"shutdown|power ?off", RegexOptions.IgnoreCase)] private static partial Regex PowerOff();
    [GeneratedRegex(@"\b(on|true|enabled?|1)\b", RegexOptions.IgnoreCase)] private static partial Regex AirplaneOn();
    [GeneratedRegex(@"\b(off|false|disabled?|0)\b", RegexOptions.IgnoreCase)] private static partial Regex AirplaneOff();
    // ponytail: an SMS is a message whose app or category names SMS or MMS; a chat app's message never is, so airplane mode never contradicts it
    [GeneratedRegex(@"\b(sms|mms)\b", RegexOptions.IgnoreCase)] private static partial Regex Sms();

    /// <summary>The checks of a user step's communications and media against its device's technical events (spec §5);
    /// T5 when none supports or contradicts it.</summary>
    static List<CoeSupport> Supports(List<CoeEvent> ev, CoeRuleSet rules, TimeZoneInfo zone,
        Dictionary<int, List<CoeEvent>> device, Dictionary<int, List<CoeEvent>> positions)
    {
        // ponytail: a media is "taken" when no received message of its step carries it in; its origin is not read from the file
        var created = !ev.Any(e => e.Lane == CoeLane.Communications && !e.IsSent);
        var found = ev.Where(e => e.Lane is CoeLane.Communications or CoeLane.Media)
            .SelectMany(e => Check(e, created, device.GetValueOrDefault(e.Ref.Device, []), positions.GetValueOrDefault(e.Ref.Device, []), rules, zone))
            .DistinctBy(s => s.Rule + "|" + string.Join(",", s.Records)).ToList();
        return found.Count > 0 ? found : [new("T5", CoeOutcome.NotSupported, Loc.T("No technical record of the device supports it"), [])];
    }

    static IEnumerable<CoeSupport> Check(CoeEvent e, bool created, List<CoeEvent> dev, List<CoeEvent> pos, CoeRuleSet rules, TimeZoneInfo zone)
    {
        var comm = e.Lane == CoeLane.Communications;
        var phone = comm && (e.Kind == "calls" || e.Kind == "messages" && Sms().IsMatch(e.App));
        long Gap(CoeEvent x) => Math.Abs(x.Epoch - e.Epoch);
        CoeEvent? Before(string kind) => dev.LastOrDefault(x => x.Kind == kind && x.Epoch <= e.Epoch);
        CoeEvent? Near(IEnumerable<CoeEvent> xs, int seconds) => xs.Where(x => Gap(x) <= seconds).MinBy(Gap);

        // T6: sent while the device was off, or by the phone network in airplane mode
        if (comm && e.IsSent)
        {
            // a device in use after the shutdown was switched on again, even where no source records the start
            if (Before("power") is { } p && PowerOff().IsMatch(p.Label)
                && !dev.Any(x => x.Epoch > p.Epoch && x.Epoch <= e.Epoch && (Wake.Contains(x.Kind) || x.Kind is "app-foreground" or "typing")))
                yield return new("T6", CoeOutcome.Contradicted, Loc.T("Sent while the device was off (since {0})", CoeLinker.When(p.Epoch, zone)), [p.Ref]);
            else if (phone && Before("airplane") is { } a && AirplaneOn().IsMatch(a.Label) && !AirplaneOff().IsMatch(a.Label))
                yield return new("T6", CoeOutcome.Contradicted, Loc.T("Sent by the phone network in airplane mode (since {0})", CoeLinker.When(a.Epoch, zone)), [a.Ref]);
        }
        // T1: the device woken, or the step's app in the foreground, shortly before a sent message, a call made or a media taken
        if (comm ? e.IsSent : created)
        {
            var wake = dev.LastOrDefault(x => x.Epoch <= e.Epoch && e.Epoch - x.Epoch <= rules.SupportBeforeSeconds
                && (Wake.Contains(x.Kind) || x.Kind == "app-foreground" && x.App != "" && CoeLinker.AppMatches(x.App, e.App)));
            if (wake is not null && !dev.Any(x => Sleep.Contains(x.Kind) && x.Epoch > wake.Epoch && x.Epoch < e.Epoch))
                yield return new("T1", CoeOutcome.Supported, Loc.T("{0} on the device {1} s before, no screen off in between",
                    CoeKinds.KindText(CoeLane.Device, wake.Kind), e.Epoch - wake.Epoch), [wake.Ref]);
        }
        // T2: a received message and a notification of its app
        if (comm && !e.IsSent && e.Kind == "messages"
            && Near(dev.Where(x => x.Kind == "notification" && x.App != "" && CoeLinker.AppMatches(x.App, e.App)), rules.NotificationSeconds) is { } n)
            yield return new("T2", CoeOutcome.Supported, Loc.T("Notification of the app {0} s from the message", Gap(n)), [n.Ref]);
        // T3: a call or an SMS also in the system logs (the window of R2)
        if (phone && Near(dev.Where(x => x.Kind == (e.Kind == "calls" ? "call-log" : "sms-log")), rules.DeletedButLoggedSeconds) is { } l)
            yield return new("T3", CoeOutcome.Supported, Loc.T("Also in the system logs, {0} s apart", Gap(l)), [l.Ref]);
        // T4: a position of the device
        if (Near(pos, rules.PositionSeconds) is { } w)
            yield return new("T4", CoeOutcome.Supported, Loc.T("A position of the device {0} s apart", Gap(w)), [w.Ref]);
    }

    /// <summary>Each device's uses: from unlock or screen on (another one joins), with the apps brought to the foreground, to screen
    /// off; with no screen off, the use ends at its last event once EpisodeGapSeconds pass.</summary>
    internal static IEnumerable<List<CoeEvent>> Uses(IEnumerable<CoeEvent> events, int gap)
    {
        foreach (var dev in events.Where(e => e.Lane == CoeLane.Device).GroupBy(e => e.Ref.Device))
        {
            List<CoeEvent>? use = null;
            foreach (var e in dev.OrderBy(e => e.Epoch))
            {
                if (use is not null && e.Epoch - use[^1].Epoch > gap) { yield return use; use = null; }
                if (use is null) { if (Wake.Contains(e.Kind)) use = [e]; }
                else if (Wake.Contains(e.Kind) || e.Kind == "app-foreground") use.Add(e);
                else if (Sleep.Contains(e.Kind)) { use.Add(e); yield return use; use = null; }
            }
            if (use is not null) yield return use;
        }
    }

    /// <summary>The events in no step and in no step's span, grouped until the next step starts (spec §4: "context: n technical events").</summary>
    static List<CoeContext> Context(CoeGraph g, List<CoeStep> steps)
    {
        var inStep = steps.SelectMany(s => s.Events).Select(e => e.Ref).ToHashSet();
        var starts = steps.Select(s => s.From).ToList();
        var bands = new List<CoeContext>();
        CoeContext? band = null;
        foreach (var e in g.Events.Where(e => !inStep.Contains(e.Ref) && !steps.Any(s => e.Epoch >= s.From && e.Epoch <= s.To)).OrderBy(e => e.Epoch))
        {
            if (band is { } b && starts.Any(t => t > b.To && t <= e.Epoch)) { bands.Add(b); band = null; }
            band = band is null ? new CoeContext(e.Epoch, e.Epoch, 1) : band with { To = e.Epoch, Events = band.Events + 1 };
        }
        if (band is not null) bands.Add(band);
        return bands;
    }

    /// <summary>The ordered events cut where two follow each other by more than <paramref name="gap"/> seconds.</summary>
    internal static IEnumerable<List<CoeEvent>> Runs(IEnumerable<CoeEvent> ordered, int gap)
    {
        List<CoeEvent>? run = null;
        foreach (var e in ordered)
        {
            if (run is not null && e.Epoch - run[^1].Epoch > gap) { yield return run; run = null; }
            (run ??= []).Add(e);
        }
        if (run is not null) yield return run;
    }

    /// <summary>The groups of refs the pairs join (a pair (r, r) makes a group of one).</summary>
    static List<List<CoeRef>> Components(IEnumerable<(CoeRef A, CoeRef B)> pairs)
    {
        var parent = new Dictionary<CoeRef, CoeRef>();
        CoeRef Root(CoeRef r) { while (parent[r] != r) r = parent[r]; return r; }
        foreach (var (a, b) in pairs)
        {
            parent.TryAdd(a, a);
            parent.TryAdd(b, b);
            parent[Root(a)] = Root(b);
        }
        return parent.Keys.GroupBy(Root).Select(x => x.ToList()).ToList();
    }
}

/// <summary>The plain words of a Story step for a reader with no forensic training (spec §11): who did what with whom, the detail,
/// the outcome of its checks. Only what the step's events record: no intent.</summary>
public static partial class CoeStoryText
{
    public static string MediaWord(string kind) => kind switch
    {
        "image" => Loc.T("a photo"), "video" => Loc.T("a video"), "audio" => Loc.T("an audio"), _ => Loc.T("a file"),
    };

    /// <summary>Why a record cannot be seen in full: deleted, view once, no copy of its file; "" when nothing stops it.</summary>
    public static string Why(CoeEvent e) => string.Join(", ", new[]
    {
        ConversationBuilder.IsRecoveredKind(e.Recovery) ? Loc.T("deleted, recovered") : "",
        e.Ephemeral ? Loc.T("view once or disappearing: the app keeps no copy") : e.NoCopy ? Loc.T("no copy of the file in the report") : "",
    }.Where(x => x != ""));

    public static string WithWhy(string text, CoeEvent e) => Why(e) is { Length: > 0 } w ? $"{text} ({w})" : text;

    public static string Sentence(CoeStep s, CoeStory story)
    {
        var first = First(s);
        var me = Me(s, story);
        var others = Others(s, story);
        var other = Other(s, story);
        string d = me?.Shown ?? "", p = other?.Shown ?? Loc.T("an unknown party");
        var comm = s.Events.FirstOrDefault(e => e.Lane == CoeLane.Communications);
        switch (s.Kind)
        {
            case CoeStepKind.Conversation:
                var (from, to) = first.IsSent ? (d, p) : (p, d);
                var text = first.DirectionUnknown
                        ? first.Kind == "calls" ? Loc.T("{0} and {1}: a call, its direction not recorded", d, p) : Loc.T("{0} and {1}: a message, its direction not recorded", d, p)
                    : first.Kind == "calls" ? Loc.T("{0} calls {1}", from, to)
                    : first.MediaKind != "" ? Loc.T("{0} sends {1} to {2}", from, MediaWord(first.MediaKind), to) : Loc.T("{0} writes to {1}", from, to);
                if (first.App != "") text = Loc.T("{0} on {1}", text, first.App);
                foreach (var also in others.Where(x => x.Device >= 0 && x != other)) text = Loc.T("{0}, also on {1}", text, also.Shown);
                return WithWhy(text, first);
            case CoeStepKind.File:
                var media = s.Events.FirstOrDefault(e => e.MediaKind != "") ?? first;
                var what = MediaWord(media.MediaKind);
                var file = comm is not null ? comm.IsSent ? Loc.T("{0} sends {1} to {2}", d, what, p) : Loc.T("{0} receives {1} from {2}", d, what, p)
                    : media.IsSent ? Loc.T("{0} sends {1}", d, what) : Loc.T("{0} holds {1}", d, what);
                foreach (var also in others.Where(x => x.Device >= 0 && (comm is null || x != other))) file = Loc.T("{0}, also on {1}", file, also.Shown);
                return WithWhy(file, media);
            case CoeStepKind.DeviceUse:
                return Loc.T("{0} in use for {1} min", d, Minutes(s));
            default:
                return s.Moved ? Loc.T("{0} moves {1}", d, s.Meters < 1000 ? $"{s.Meters:0} m" : (s.Meters / 1000)?.ToString("0.0 km", CultureInfo.InvariantCulture))
                    : Loc.T("{0} stays in one place", d);
        }
    }

    public static string Detail(CoeStep s, TimeZoneInfo zone)
    {
        var parts = new List<string>();
        switch (s.Kind)
        {
            case CoeStepKind.Conversation:
                var text = s.Events.FirstOrDefault(e => e.Text != "")?.Text;
                if (text is not null) parts.Add("“" + (text.Length > 80 ? text[..80] + "…" : text) + "”");
                // the device holding most of the step counts it: the other side of a shared message is the same message
                var mine = s.Events.GroupBy(e => e.Ref.Device).MaxBy(x => x.Count())!;
                int calls = mine.Count(e => e.Kind == "calls"), messages = mine.Count() - calls;
                if (messages > 0) parts.Add(messages == 1 ? Loc.T("1 message") : Loc.T("{0} messages", messages));
                if (calls > 0) parts.Add(calls == 1 ? Loc.T("1 call") : Loc.T("{0} calls", calls));
                if (s.To > s.From) parts.Add(Loc.T("until {0}", TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(s.To), zone)
                    .ToString("HH:mm", CultureInfo.InvariantCulture)));
                break;
            case CoeStepKind.File:
                var media = s.Events.SelectMany(e => e.Media).FirstOrDefault();
                parts.Add(media?.Name ?? First(s).Label);
                if (s.Events.Count > 1) parts.Add(Loc.T("{0} records", s.Events.Count));
                break;
            case CoeStepKind.DeviceUse:
                var apps = s.Events.Where(e => e.Kind == "app-foreground" && e.App != "").Select(e => e.App).Distinct().ToList();
                if (apps.Count > 0) parts.Add(Loc.T("apps: {0}", string.Join(", ", apps)));
                break;
            default:
                parts.Add(s.Events.Count == 1 ? Loc.T("1 position") : Loc.T("{0} positions", s.Events.Count));
                if (s.To > s.From) parts.Add(Loc.T("for {0} min", Minutes(s)));
                break;
        }
        return string.Join(" · ", parts.Where(x => x != ""));
    }

    /// <summary>The outcome of a user step's checks in words; "" for the technical context (device use, places).</summary>
    public static string Badge(CoeStep s)
    {
        if (!s.IsUser) return "";
        var why = s.Supports.FirstOrDefault(x => x.Outcome == s.Outcome)?.Explanation ?? "";
        return s.Outcome switch
        {
            CoeOutcome.Supported => Loc.T("confirmed: {0}", why),
            CoeOutcome.Contradicted => Loc.T("contradicted: {0}", why),
            _ => Loc.T("no technical confirmation"),
        };
    }

    /// <summary>The step codes the AI writes, as CoeReview sends the steps ("S31 · E1", "S4"), in words: "Step 31".</summary>
    public static string PlainSteps(string text) => StepCode().Replace(text, m => Loc.T("Step {0}", m.Groups[1].Value));
    [GeneratedRegex(@"(?<![\w.])S(\d{1,4})(?:\s*·\s*E\d)?(?![\w.])")] private static partial Regex StepCode();

    /// <summary>A WhatsApp phone JID as the number it is ("+" and its digits); any other name as it is.</summary>
    public static string Readable(string shown) => PhoneJid().Replace(shown, "+$1");
    [GeneratedRegex(@"^(\d{6,15})@(s\.whatsapp\.net|c\.us)$")] private static partial Regex PhoneJid();

    /// <summary>The device of the step's first event.</summary>
    public static CoePerson? Me(CoeStep s, CoeStory story) => story.People.FirstOrDefault(p => p.Device == First(s).Ref.Device);
    /// <summary>Whom the step's device dealt with: the other party, else the other device of the case (null for none).</summary>
    public static CoePerson? Other(CoeStep s, CoeStory story) { var o = Others(s, story); return o.FirstOrDefault(p => p.Device < 0) ?? o.FirstOrDefault(); }
    static List<CoePerson> Others(CoeStep s, CoeStory story)
    {
        var me = Me(s, story)?.Key;
        return s.People.Where(k => k != me).Select(k => story.People.FirstOrDefault(p => p.Key == k)).OfType<CoePerson>().ToList();
    }

    /// <summary>The step's first event (the earliest, the lower device first).</summary>
    public static CoeEvent First(CoeStep s) => s.Events.OrderBy(e => e.Epoch).ThenBy(e => e.Ref.Device).First();
    static long Minutes(CoeStep s) => Math.Max(1, (s.To - s.From + 30) / 60);
}
