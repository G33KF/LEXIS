using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AleappReader.Core.Coe;

public sealed record CoeProposedRecord(CoeRef Ref, string Reason);
public sealed record CoeProposedKind(CoeLane Lane, string Kind, string Reason);
public sealed record CoeProposedLink(CoeRef From, CoeRef To, string Reason);
/// <summary>A named episode: a title over records of the COE (a band on the lanes, a group in the Summary).</summary>
public sealed record CoeProposedEpisode(string Title, IReadOnlyList<CoeRef> Refs, string Reason);
/// <summary>The focus, cited by a key sent: a communication's party is the person to follow in the Story (<see cref="CoeSent.Parties"/>);
/// any other event (a position that matters) has Party "" and only opens its group in the Graph.</summary>
public sealed record CoeProposedFocus(string Party, CoeRef Ref, string Reason)
{
    /// <summary>The party kept; a phone key without its country code (a focus kept before Task 124 holds one of the
    /// last-nine-digit rule) is the party of the focus's event in <paramref name="g"/>, else the only phone party ending with it.</summary>
    public string PartyIn(CoeGraph g)
    {
        if (!Party.StartsWith("tel:", StringComparison.Ordinal) || Party.StartsWith("tel:+", StringComparison.Ordinal)) return Party;
        if (g.Events.FirstOrDefault(e => e.Ref == Ref)?.Party is { Length: > 0 } p) return p;
        var hits = g.Events.Select(e => e.Party).Where(q => q.StartsWith("tel:", StringComparison.Ordinal) && q.EndsWith(Party[4..], StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Take(2).ToList();
        return hits.Count == 1 ? hits[0] : Party;
    }
}
public enum CoeCheckKind { Duplicate, TimesDisagree, Unconfirmed }
/// <summary>A data check: records that look duplicated across sources, times that disagree for one fact, an event no technical
/// record confirms. It points the examiner at records; it changes none.</summary>
public sealed record CoeProposedCheck(CoeCheckKind Kind, IReadOnlyList<CoeRef> Refs, string Reason);
/// <summary>P6 (spec §8, the order of the groups): the four lanes from the top, each once.</summary>
public sealed record CoeProposedLanes(IReadOnlyList<CoeLane> Lanes, string Reason);

/// <summary>The reorganization an AI review proposes (spec §8): it only highlights, hides, links, names episodes, sets the focus
/// and points at data to check; never adds or changes data.</summary>
public sealed record CoeProposal(IReadOnlyList<CoeProposedRecord>? Highlight = null, IReadOnlyList<CoeProposedKind>? HideKinds = null,
    IReadOnlyList<CoeProposedRecord>? Hide = null, IReadOnlyList<CoeProposedLink>? Links = null,
    IReadOnlyList<CoeProposedEpisode>? Episodes = null, IReadOnlyList<CoeProposedFocus>? Focus = null, IReadOnlyList<CoeProposedCheck>? Checks = null,
    CoeProposedLanes? LaneOrder = null)
{
    /// <summary>Every proposal in one list, numbered for a partial approval: highlights, kinds, records, links, episodes, focus, checks,
    /// the lane order.</summary>
    [JsonIgnore] public IReadOnlyList<object> Items =>
        [.. Highlight ?? [], .. HideKinds ?? [], .. Hide ?? [], .. Links ?? [], .. Episodes ?? [], .. Focus ?? [], .. Checks ?? [],
         .. LaneOrder is null ? Array.Empty<object>() : new object[] { LaneOrder }];
    /// <summary>The entries left out, each with its reason (a key not sent, no reason, the anchor hidden…): the others are kept.</summary>
    [JsonIgnore] public IReadOnlyList<string> Dropped { get; init; } = [];
}

/// <summary>What a review sends: the text, the key of each event in it, the kinds it shows, the anchors (never hidden),
/// and how many Hidden events were left out.</summary>
public sealed record CoeSent(string Text, IReadOnlyDictionary<string, CoeRef> Keys, IReadOnlySet<(CoeLane Lane, string Kind)> Kinds,
    IReadOnlySet<CoeRef> Anchors, int Left)
{
    /// <summary>The time of each dated event sent, by its key, as written in its line: what an answer citing it may say.</summary>
    public IReadOnlyDictionary<string, DateTime> Times { get; init; } = new Dictionary<string, DateTime>();
    /// <summary>The party of each communication sent with one, by its key: the persons a focus may name.</summary>
    public IReadOnlyDictionary<string, string> Parties { get; init; } = new Dictionary<string, string>();
}

/// <summary>What <see cref="CoeReview.InParts"/> got: the answers in order (one, unless an answer no longer fitted with another
/// part and a new one was started), the lines with a source an update dropped, whether an answer was cut or a line left out,
/// and how many parts the chain went in.</summary>
public sealed record CoeAnswers(IReadOnlyList<string> Answers, IReadOnlyList<string> Kept, bool Cut, int Parts);

/// <summary>The AI review of a COE (spec §8): the serialization sent, the answer split into account and JSON, the JSON checked
/// against the fixed schema.</summary>
public static partial class CoeReview
{
    public const string Marker = "REORGANIZATION";

    /// <summary>[table#rowid] for device 0 (the key of that device's other AI results), [d&lt;n&gt;.table#rowid] for the others.</summary>
    public static string KeyOf(CoeRef r) => AiText.Key(r.Device == 0 ? r.TableName : $"d{r.Device}.{r.TableName}", r.RowId);

    /// <summary>The events <see cref="Serialize"/> sends, in time order: every one for a question (<paramref name="full"/>),
    /// else all but the Hidden kinds, the anchor, the highlighted, the marked and the records of a step's support kept.</summary>
    public static IReadOnlyList<CoeEvent> Selected(CoeGraph g, CoeLayout layout, CoeStory? story, bool full)
    {
        var supportRefs = story?.Steps.SelectMany(s => s.Supports).SelectMany(t => t.Records).ToHashSet() ?? [];
        return [.. g.Events.Where(e => full || e.IsAnchor || e.Highlighted || layout.Marks(e.Ref) || layout.TierOf(e.Lane, e.Kind) != CoeTier.Hidden
                                       || supportRefs.Contains(e.Ref)).OrderBy(e => e.Epoch)];
    }

    /// <summary>The COE as the canvas shows it by default (Hidden kinds left out, the anchor and the highlighted kept). Without a
    /// story: one line per event in time order. With a story: its steps with rule, span, people, strength, outcome, events (whole
    /// text) and supports, then the events in no step. Then the links, then the people. <paramref name="full"/>: for a question,
    /// every event (the Hidden kinds too), each with all its fields. <paramref name="artifact"/>: the artifact a record is read
    /// from as the examiner reads it, written in its line as its source. <paramref name="excluded"/>: how many records the
    /// examiner left out of the COE (they are not in <paramref name="g"/>), said in the header. <paramref name="condensed"/>
    /// (Task 181, Quick): the events in no step written by <see cref="CoeCondense.Lines"/>, and only the keys written can be
    /// cited. <paramref name="overview"/> false (a slice without the anchor): no use at the anchor time, no subjects at a
    /// glance, no undated records.</summary>
    public static CoeSent Serialize(CoeGraph g, IReadOnlyList<CoeLink> links, CoeLayout layout, IReadOnlyList<string> names, TimeZoneInfo zone,
        CoeStory? story = null, bool full = false, Func<CoeRef, string>? artifact = null, int excluded = 0, CoeSegment? window = null,
        bool condensed = false, bool overview = true)
    {
        var tier = (CoeEvent e) => layout.TierOf(e.Lane, e.Kind);
        var sent = Selected(g, layout, story, full).Where(e => window is null || e.Epoch >= window.From && e.Epoch <= window.To).ToList();   // Task 112: a window around an event
        var keys = sent.ToDictionary(e => KeyOf(e.Ref), e => e.Ref, StringComparer.Ordinal);
        var inSent = sent.Select(e => e.Ref).ToHashSet();
        var shown = links.Where(l => inSent.Contains(l.From) && inSent.Contains(l.To)).ToList();
        var joint = names.Count > 1;
        string Span(CoeSegment s) => s.From == s.To ? CoeLinker.When(s.From, zone) : CoeLinker.When(s.From, zone) + " - " + CoeLinker.When(s.To, zone);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"COE anchored on: {string.Join("; ", g.Focus.Anchors.Select(a => a.Shown))} · times in {zone.Id}\n");
        if (g.Period is { } period) sb.Append("Anchor time: ").Append(Span(period)).Append('\n');
        // the records name an element or a file; they match a place, an app, several anchors together
        var found = g.Focus.Anchors.Where(a => CoeAnchorMatch.IsElement(a.Kind)).ToList();
        var verb = CoeAnchorMatch.Named(found) ? "name" : "match";
        if (g.Element is { } el)
        {
            sb.Append(ElementLine).AppendJoin(" AND ", found.Select(Described));
            if (g.Focus.Period is { } within)
                sb.Append(", dated in the period ").Append(Span(new CoeSegment(long.Parse(within.Keys[0], CultureInfo.InvariantCulture),
                    long.Parse(within.Keys[1], CultureInfo.InvariantCulture))));
            sb.Append(CultureInfo.InvariantCulture, $" · {el.Dated} dated records {verb} it: the ★ ANCHOR events (a message a backup records again is one event)");
            sb.Append(el.Undated.Count + el.UndatedLeft is var undated and > 0
                ? string.Create(CultureInfo.InvariantCulture, $" · {undated} undated records {verb} it: under UNDATED RECORDS, they hold no time\n")
                : $" · no undated record {verb}{(verb == "match" ? "es" : "s")} it\n");
            if (el.Parts > 1)
                sb.Append(CultureInfo.InvariantCulture, $"PART {el.Part + 1} OF {el.Parts} ({el.PartLabel}): the other parts hold {el.DatedLeft} more dated records that {verb} it, read in their own versions.\n");
            else if (el.DatedLeft > 0)
                sb.Append(CultureInfo.InvariantCulture, $"INCOMPLETE: {el.DatedLeft} later dated records that {verb} it were left out (the earliest {el.Dated} are kept).\n");
            // a file: what the extraction records about the file itself (where it is, which app, how it was made, where it went)
            if (el.Origin.Count > 0)
            {
                sb.Append("FILE ORIGIN (from the file system, its metadata and the records that list it; ## = a file, the first is the anchor, the others its copies):\n");
                foreach (var f in el.Origin)
                {
                    sb.Append(f.IsHeading ? "## " : "- ").Append(f.Section).Append(": ").Append(f.Text);
                    if (f.Epoch is { } t) sb.Append(" · ").Append(CoeLinker.When(t, zone));
                    if (f.Ref is { } r && keys.ContainsKey(KeyOf(r))) sb.Append(" [").Append(KeyOf(r)).Append(']');
                    if (f.Image is { } im) sb.Append(" · on ").Append(im.Device < names.Count ? names[im.Device] : $"device {im.Device + 1}");
                    sb.Append('\n');
                }
            }
            if (el.SubjectDevices.Count > 0)
                sb.Append("The subject's own device (one of the identifiers is its account or SIM line): ")
                    .AppendJoin(", ", el.SubjectDevices.Select(d => d < names.Count ? names[d] : $"device {d + 1}"))
                    .Append(": every event of its windows is kept, what the subject did meanwhile.\n");
            if (el.Unrelated > 0)
                sb.Append(CultureInfo.InvariantCulture, $"{el.Unrelated} other events of the same windows are tied to nothing of it (no shared party, file, place or app) and are not shown.\n");
        }
        // an element seen on many days has a window around each: the first are named, the others counted
        sb.Append("Window read: ").AppendJoin("; ", g.Segments.Take(SegmentsMax).Select(Span));
        if (g.Segments.Count > SegmentsMax)
            sb.Append(CultureInfo.InvariantCulture, $"; … and {g.Segments.Count - SegmentsMax} more, the last ending {CoeLinker.When(g.Segments[^1].To, zone)}");
        sb.Append('\n');
        if (joint)
            sb.Append("Devices: ").AppendJoin("; ", names.Select((n, i) => (i == 0 ? "[table#row]" : $"[d{i}.table#row]") + " = " + n)).Append('\n');
        sb.Append(CultureInfo.InvariantCulture, $"{sent.Count} events, {shown.Count} links; ").Append(full
            ? "every record of the window, the technical ones included, each with all its fields.\n"
            : string.Create(CultureInfo.InvariantCulture, $"{g.Events.Count - sent.Count} technical events (Hidden types) left out.\n"));
        if (full)   // "all its fields" has two cuts (CoeCollector.DetailOf): said, so that a cut value is not read as the whole one
            sb.Append(CultureInfo.InvariantCulture, $"A field longer than {CoeCollector.FieldMax} characters, and the fields of a record beyond {CoeCollector.DetailMax:N0}, are cut and end with ….\n");
        if (g.Truncated) sb.Append("INCOMPLETE: the window holds more events than a lane takes; the latest of the fullest lanes were left out.\n");
        if (excluded > 0) sb.Append(CultureInfo.InvariantCulture, $"{excluded} records excluded by the examiner are not shown.\n");
        // Task 82: each device's use at the anchor time as the rules read it (CoeUse), in the header so that every part has it
        if (overview && CoeUse.Build(g, CoeRuleSet.Default.EpisodeGapSeconds) is { Count: > 0 } use)
        {
            sb.Append("USE AT THE ANCHOR TIME (read by fixed rules from the events; check it against them):\n");
            string Cite(CoeEvent e) => CoeLinker.When(e.Epoch, zone) + " " + KeyOf(e.Ref) + (keys.ContainsKey(KeyOf(e.Ref)) ? " " : " (technical, not listed) ") + e.Kind;
            foreach (var u in use)
            {
                sb.Append("- ").Append(joint && u.Device < names.Count ? names[u.Device] + ": " : "").Append(u.Outcome switch
                {
                    CoeUseOutcome.Active => "active interaction, a user action",
                    CoeUseOutcome.ScreenOrApp => "screen on or an app in the foreground, no user action recorded",
                    CoeUseOutcome.Passive => "passive only: received, nothing the user did",
                    CoeUseOutcome.NoneRecorded => "no use recorded; usage sources read: " + string.Join(", ", u.Sources),
                    _ => "cannot be determined: the extraction holds no record of screen, lock or app use",
                });
                if (u.Evidence.Count > 0) sb.Append(" · by ").AppendJoin("; ", u.Evidence.Select(Cite));
                if (u.Before is { } b) sb.Append(" · nearest activity before: ").Append(Cite(b));
                if (u.After is { } a) sb.Append(" · nearest activity after: ").Append(Cite(a));
                if (u.TimeChanges.Count > 0) sb.Append(" · time zone recorded: ").AppendJoin("; ", u.TimeChanges.Select(t => t.Label + " at " + CoeLinker.When(t.Epoch, zone)));
                sb.Append('\n');
            }
        }
        // Task 83: who communicated with whom and what each device did, before, during and after; the contacts they share
        if (overview && CoeSubjectsBuilder.Build(g, CoeRuleSet.Default.EpisodeGapSeconds) is { } subjects)
        {
            string Dev(int d) => d < names.Count ? names[d] : string.Create(CultureInfo.InvariantCulture, $"Device {d + 1}");
            string At(long t) => CoeLinker.When(t, zone);
            sb.Append("SUBJECTS AT A GLANCE (counts of records by fixed rules; Before, During and After the anchor time):\n");
            foreach (var p in subjects.Pairs)
                sb.Append(CultureInfo.InvariantCulture, $"- {p.Phase}: {p.AtoB} records on {Dev(p.A)} name {Dev(p.B)}, {p.BtoA} on {Dev(p.B)} name {Dev(p.A)}; first {At(p.First)}, last {At(p.Last)}\n");
            foreach (var a in subjects.Activity)
                sb.Append(CultureInfo.InvariantCulture, $"- {a.Phase}: {Dev(a.Device)}: {a.Communications} communications, {a.Media} media, {a.Uses} uses of the device, {a.Positions} positions\n");
            foreach (var c in subjects.CoPresent)
                sb.Append(CultureInfo.InvariantCulture, $"- {c.Phase}: positions near each other: {string.Join(", ", c.Devices.Select(Dev))}, within {Math.Round(c.Meters)} m, at {At(c.At)}\n");
            foreach (var c in subjects.Common.Take(CoeSubjectsBuilder.CommonMax))
                sb.Append("- common contact ").Append(c.Shown).Append(": ").AppendJoin("; ", c.Sides.Select(x =>
                    string.Create(CultureInfo.InvariantCulture, $"{Dev(x.Device)} {x.Count} records, {At(x.First)} - {At(x.Last)}"))).Append('\n');
            if (subjects.Common.Count > CoeSubjectsBuilder.CommonMax)
                sb.Append(CultureInfo.InvariantCulture, $"- … and {subjects.Common.Count - CoeSubjectsBuilder.CommonMax} more common contacts\n");
        }

        string Line(CoeEvent e)
        {
            var parts = new List<string>();
            if (joint && e.Ref.Device < names.Count) parts.Add(names[e.Ref.Device]);
            parts.Add(e.Lane.ToString());
            parts.Add(e.Kind);
            if (artifact?.Invoke(e.Ref) is { Length: > 0 } source) parts.Add("source: " + source);
            if (e.App != "") parts.Add("app " + e.App);
            if (e.Recovery != RecoveryKind.None) parts.Add(e.Recovery + (e.RecoveredVia != "" ? " via " + e.RecoveredVia : ""));
            if (e.PartyShown != "") parts.Add(e.Toward + e.PartyShown);
            else if (e.Lane == CoeLane.Communications && !e.DirectionUnknown) parts.Add(e.Toward.Replace(" to ", "").Replace(" from ", "").Trim());
            if (e.End is { } end) parts.Add(string.Create(CultureInfo.InvariantCulture, $"until {CoeLinker.When(end, zone)} ({end - e.Epoch} s)"));
            if (e.Where is { } w) parts.Add(string.Create(CultureInfo.InvariantCulture, $"at {w.Lat:F5},{w.Lon:F5}"));
            if (e.Backup != "") parts.Add("backup " + e.Backup);
            if (e.Copies.Count > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"also in {e.Copies.Count} other records"));
            if (e.MediaNote != "") parts.Add(e.MediaNote);
            if (e.Media.Count > 0)
                parts.Add("media: " + string.Join(", ", e.Media.Take(5).Select(m => m.Name + (m.Exists ? "" : m.RefId.StartsWith(CoeLinker.PathRef, StringComparison.Ordinal) ? " (named by its path, no copy)" : " (file not in the extraction)")))
                    + (e.Media.Count > 5 ? string.Create(CultureInfo.InvariantCulture, $" and {e.Media.Count - 5} more") : ""));
            var body = (!full ? e.Text != "" ? e.Text : e.Label
                : e.Text != "" ? e.Text + (e.Detail != "" ? " · " + e.Detail : "") : e.Detail != "" ? e.Detail : e.Label).ReplaceLineEndings(" ");
            if (body != "" && body != e.Kind) parts.Add(body);
            if (e.Tie != CoeTie.None) parts.Add("TIED to the anchor by " + string.Format(CultureInfo.InvariantCulture, e.TieFormat, e.TieBy));
            var star = e.IsAnchor ? "★ ANCHOR " : tier(e) == CoeTier.Primary ? "★ " : "";
            return star + CoeLinker.When(e.Epoch, zone) + " " + KeyOf(e.Ref) + " " + string.Join(" · ", parts);
        }

        // Quick (Task 181): the events in no step condensed; the anchor, the highlighted and the marked stay whole
        string Rest(IReadOnlyList<CoeEvent> evs) => condensed
            ? CoeCondense.Lines(evs, e => e.IsAnchor || e.Highlighted || layout.Marks(e.Ref), tier, Line, zone, CoeRuleSet.Default,
                                d => joint && d < names.Count ? names[d] : "")
            : string.Concat(evs.Select(e => Line(e) + "\n"));
        if (story is null)
        {
            sb.Append(condensed ? "EVENTS (★ = primary type; ★ ANCHOR = the anchor; positions as stays and moves, secondary events counted per minute)\n"
                                : "EVENTS (★ = primary type; ★ ANCHOR = the anchor)\n");
            sb.Append(Rest(sent));
        }
        else
        {
            var who = story.People.ToDictionary(p => p.Key, p => p.Shown);
            var inStep = new HashSet<CoeRef>();
            sb.Append("STEPS (built by fixed rules E1-E4; each conversation and file checked against its device's technical records, T1-T6)\n");
            foreach (var s in story.Steps)
            {
                var ev = s.Events.Where(e => inSent.Contains(e.Ref)).ToList();
                if (ev.Count == 0) continue;
                inStep.UnionWith(ev.Select(e => e.Ref));
                sb.Append(CultureInfo.InvariantCulture, $"S{s.Number} · {s.Rule} {s.Kind} · {CoeLinker.When(s.From, zone)} - {CoeLinker.When(s.To, zone)}");
                sb.Append(" · people: ").AppendJoin(", ", s.People.Select(p => who.GetValueOrDefault(p, p))).Append(" · ").Append(s.Strength);
                if (s.IsUser) sb.Append(" · ").Append(s.Outcome);
                if (s.Meters is { } m) sb.Append(CultureInfo.InvariantCulture, $" · {(s.Moved ? "move" : "stay")} of {m:F0} m");
                sb.Append('\n');
                foreach (var e in ev) sb.Append("  ").Append(Line(e)).Append('\n');
                foreach (var t in s.Supports)
                    sb.Append("  ").Append(t.Rule).Append(' ').Append(t.Outcome).Append(": ").Append(t.Explanation)
                      .Append(t.Records.Count > 0 ? " " : "").AppendJoin(" ", t.Records.Where(inSent.Contains).Select(KeyOf)).Append('\n');
            }
            var rest = sent.Where(e => !inStep.Contains(e.Ref)).ToList();
            if (rest.Count > 0)
            {
                sb.Append("OTHER EVENTS (in no step)\n");
                sb.Append(Rest(rest));
            }
        }
        if (shown.Count > 0)
        {
            sb.Append("LINKS (drawn by fixed rules)\n");
            foreach (var l in shown)
                sb.Append(KeyOf(l.From)).Append(" → ").Append(KeyOf(l.To)).Append(" · ").Append(l.Rule).Append(" · ").Append(l.Explanation.ReplaceLineEndings(" ")).Append('\n');
        }
        People(sb, g, sent, names, zone);
        if (overview && g.Element is { Undated.Count: > 0 } und)
        {
            sb.Append(CultureInfo.InvariantCulture, $"UNDATED RECORDS ({und.Undated.Count} records that {verb} the anchor element and hold no time: outside the chain, never to be placed in time)\n");
            foreach (var u in und.Undated)
            {
                keys[KeyOf(u.Ref)] = u.Ref;   // a source the answer may cite
                var bits = new List<string>();
                if (joint && u.Ref.Device < names.Count) bits.Add(names[u.Ref.Device]);
                bits.Add("source: " + (artifact?.Invoke(u.Ref) is { Length: > 0 } read ? read : u.Artifact));
                bits.Add((full && u.Detail != "" ? u.Detail : u.Label).ReplaceLineEndings(" "));
                sb.Append(KeyOf(u.Ref)).Append(' ').AppendJoin(" · ", bits).Append('\n');
            }
            if (und.UndatedLeft > 0) sb.Append(CultureInfo.InvariantCulture, $"… and {und.UndatedLeft} more undated records, left out\n");
        }
        var text = sb.ToString();
        if (condensed)   // only a key written can be cited: those of the events counted are not sources
            foreach (var k in keys.Keys.Where(k => !text.Contains(k, StringComparison.Ordinal)).ToList()) keys.Remove(k);
        return new CoeSent(text, keys, sent.Select(e => (e.Lane, e.Kind)).ToHashSet(), sent.Where(e => e.IsAnchor).Select(e => e.Ref).ToHashSet(),
            g.Events.Count - sent.Count)
        {
            Times = sent.Where(e => keys.ContainsKey(KeyOf(e.Ref))).ToDictionary(e => KeyOf(e.Ref), e => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(e.Epoch), zone).DateTime, StringComparer.Ordinal),
            Parties = sent.Where(e => e.Lane == CoeLane.Communications && e.Party != "" && keys.ContainsKey(KeyOf(e.Ref))).ToDictionary(e => KeyOf(e.Ref), e => e.Party, StringComparer.Ordinal),
        };
    }

    /// <summary>A time of day (23:15, 23:15:40) or a date (2026-11-16, 16/11/2026, 16.11.2026) written in an answer.
    /// A time after + or UTC- / GMT- is a zone offset (UTC+02:00), not a time.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\d:+])(?<!(?i:utc|gmt)[-−])(?<h>[01]?\d|2[0-3]):(?<m>[0-5]\d)(?::[0-5]\d)?(?![\d:])|(?<!\d)(?<y>\d{4})-(?<mo>\d{2})-(?<d>\d{2})(?!\d)|(?<![\d./])(?<d2>\d{1,2})[./](?<mo2>\d{1,2})[./](?<y2>\d{4})(?!\d)")]
    private static partial System.Text.RegularExpressions.Regex TimeRx();

    [System.Text.RegularExpressions.GeneratedRegex("\"[^\"]*\"|«[^»]*»|“[^”]*”")]
    private static partial System.Text.RegularExpressions.Regex QuotedRx();

    /// <summary>The AI's description of each Story step (Task 50): the first point of a review that starts with a step's code
    /// ("S3:", "S3 · E1:", "**S3**:"), by step number, the code taken off its text, with the keys it cites.</summary>
    public static Dictionary<int, AiPoint> StepTexts(IEnumerable<AiPoint> points)
    {
        var by = new Dictionary<int, AiPoint>();
        foreach (var p in points)
            if (!p.Heading && StepPointRx().Match(p.Text) is { Success: true } m)
                by.TryAdd(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), p with { Text = m.Groups[2].Value.Trim() });
        return by;
    }

    /// <summary>A step description is shown on its step only when it cites one of the step's records or checks: a review of an
    /// older version whose steps were numbered otherwise never lands on another step.</summary>
    public static bool Describes(AiPoint p, CoeStep st) =>
        p.Keys.Any(k => st.Events.Any(e => KeyOf(e.Ref) == k) || st.Supports.Any(s => s.Records.Any(r => KeyOf(r) == k)));

    /// <summary>The opening of a review (Task 50): the points under its first heading (Key findings), shown on top of the Summary.</summary>
    public static List<AiPoint> Opening(IEnumerable<AiPoint> points) => [.. points.SkipWhile(p => !p.Heading).Skip(1).TakeWhile(p => !p.Heading)];

    [System.Text.RegularExpressions.GeneratedRegex(@"^\**S(\d+)\b(?:\s*·\s*E\d)?\**\s*[:.\-–]\s*(.+)$")]
    private static partial System.Text.RegularExpressions.Regex StepPointRx();

    /// <summary>The AI's description of each lane (Task 50): the first point of a review that starts with a lane's name
    /// ("Communications:"), by lane, the name taken off its text.</summary>
    public static Dictionary<CoeLane, AiPoint> LaneTexts(IEnumerable<AiPoint> points)
    {
        var by = new Dictionary<CoeLane, AiPoint>();
        foreach (var p in points)
            if (!p.Heading && LanePointRx().Match(p.Text) is { Success: true } m && Enum.TryParse<CoeLane>(m.Groups[1].Value, true, out var lane))
                by.TryAdd(lane, p with { Text = m.Groups[2].Value.Trim() });
        return by;
    }

    /// <summary>A lane description is shown on its lane only when it cites one of that lane's events.</summary>
    public static bool Describes(AiPoint p, CoeLane lane, IEnumerable<CoeEvent> events) =>
        p.Keys.Any(k => events.Any(e => e.Lane == lane && KeyOf(e.Ref) == k));

    /// <summary>What a review says of some events (a group of the Graph): its first points citing one of them.</summary>
    public static List<string> About(IEnumerable<AiPoint> points, IEnumerable<CoeEvent> events, int max)
    {
        var keys = events.Select(e => KeyOf(e.Ref)).ToHashSet(StringComparer.Ordinal);
        return [.. points.Where(p => !p.Heading && p.Keys.Any(keys.Contains)).Select(p => p.Text).Take(max)];
    }

    /// <summary>The AI notes of each event (Task 112): for each key an answer cites, the texts of its points (not headings) that
    /// cite it, in the answer's order, once each. A point with no source is no note.</summary>
    public static Dictionary<string, List<string>> Notes(IEnumerable<AiPoint> points)
    {
        var by = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var p in points.Where(p => !p.Heading && p.Text != ""))
            foreach (var k in p.Keys)
                if (!by.TryGetValue(k, out var list)) by[k] = [p.Text];
                else if (!list.Contains(p.Text)) list.Add(p.Text);
        return by;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\**(Device|Positions|Communications|Media)\**\s*[:.\-–]\s*(.+)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex LanePointRx();

    /// <summary>The lines of an answer that write a time or a date none of the dated records they cite holds: a time matches a
    /// record's within a minute (a model rounds), or falls between the first and the last record a line cites (a span); a date
    /// is one of theirs or between them. Lines citing no dated record are not checked: the uncited check covers them. A time
    /// or date the text sent writes itself (<see cref="Said"/>) is copied, not claimed, and is not checked.</summary>
    public static List<string> WrongTimes(string text, CoeSent sent, string? asked = null)
    {
        var said = Said(sent, asked);
        return [.. text.Split('\n').Select(l => l.Trim()).Where(l => !TimesHold(l, sent, said))];
    }

    /// <summary>The answer with each line <see cref="WrongTimes"/> finds marked, so a time the model wrote is never read as its source's.</summary>
    public static string MarkTimes(string text, CoeSent sent, string? asked = null)
    {
        var said = Said(sent, asked);
        return string.Join("\n", text.Split('\n').Select(l => TimesHold(l.Trim(), sent, said) ? l : WrongTime + l));
    }

    /// <summary>The times and dates the text sent writes: those of each record's own line, by its key (a duration such as
    /// 00:00:21, an end time, a date a record holds as a value; a line citing several records gives none, its times are not
    /// one record's), the times of day of the window and of the anchor time (their dates
    /// stay checked: they bound every record; a step's span is not taken, it starts at an event's time) and those of the
    /// examiner's question. Seen on a real model's answers (Task 181): each was marked as a time no source holds.</summary>
    static (Dictionary<string, HashSet<string>> ByKey, HashSet<string> Free, HashSet<string> Keys) Said(CoeSent sent, string? asked)
    {
        var keys = sent.Keys.Keys.ToHashSet(StringComparer.Ordinal);
        var (byKey, free) = (new Dictionary<string, HashSet<string>>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var line in sent.Text.Split('\n'))
        {
            var times = TimeRx().Matches(line).ToList();
            if (times.Count == 0) continue;
            var cited = AiText.Check(line, keys).Known;
            if (line.StartsWith("Window read: ", StringComparison.Ordinal) || line.StartsWith("Anchor time: ", StringComparison.Ordinal))
                free.UnionWith(times.Where(m => m.Groups["h"].Success).Select(Minute));
            if (cited.Count == 1)
                (byKey.TryGetValue(cited[0], out var s) ? s : byKey[cited[0]] = new HashSet<string>(StringComparer.Ordinal)).UnionWith(times.Select(m => m.Value));
        }
        free.UnionWith(TimeRx().Matches(asked ?? "").Select(Minute));
        return (byKey, free, keys);
    }

    /// <summary>A time of day to the minute (12:00 for 12:00:00 and for 12:00), a date as written: the free times are read so,
    /// a question's "12:00" being the answer's "12:00:00".</summary>
    static string Minute(System.Text.RegularExpressions.Match m) =>
        m.Groups["h"].Success ? $"{int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture):D2}:{m.Groups["m"].Value}" : m.Value;

    public const string WrongTime = "⚠ TIME NOT IN ITS SOURCES · ";

    static bool TimesHold(string line, CoeSent sent, (Dictionary<string, HashSet<string>> ByKey, HashSet<string> Free, HashSet<string> Keys) said)
    {
        var cited = AiText.Check(line, said.Keys).Known;
        var at = cited.Where(sent.Times.ContainsKey).Select(k => sent.Times[k]).Order().ToList();
        if (at.Count == 0) return true;
        foreach (System.Text.RegularExpressions.Match m in TimeRx().Matches(QuotedRx().Replace(line, "")))   // a time a message's own words give is no claim
        {
            if (said.Free.Contains(Minute(m)) || cited.Any(k => said.ByKey.TryGetValue(k, out var s) && s.Contains(m.Value))) continue;
            if (m.Groups["h"].Success)
            {
                var t = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
                static int Of(DateTime d) => d.Hour * 60 + d.Minute;
                // ponytail: a span across midnight is checked by its times of day only, as two ends
                var span = at.Count > 1 && Of(at[0]) - 1 <= t && t <= Of(at[^1]) + 1;
                if (!span && !at.Any(d => Math.Abs(Of(d) - t) <= 1 || Math.Abs(Of(d) - t) >= 24 * 60 - 1)) return false;
                continue;
            }
            var (y, mo, dd) = m.Groups["y"].Success ? (m.Groups["y"], m.Groups["mo"], m.Groups["d"]) : (m.Groups["y2"], m.Groups["mo2"], m.Groups["d2"]);
            if (!DateOnly.TryParseExact($"{y.Value}-{mo.Value.PadLeft(2, '0')}-{dd.Value.PadLeft(2, '0')}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;   // not a date (a version, a count)
            if (date < DateOnly.FromDateTime(at[0]) || date > DateOnly.FromDateTime(at[^1])) return false;
        }
        return true;
    }

    /// <summary>The header line of a COE on an element, a file, a place or an app: with it the AI is asked for the element's story.</summary>
    public const string ElementLine = "Anchor element: ";

    /// <summary>What an element anchor is and how its records are found, after <see cref="ElementLine"/>.</summary>
    static string Described(CoeAnchor a)
    {
        switch (a.Kind)
        {
            case CoeAnchorKind.File:
                return "a file, followed by its names (" + string.Join(", ", CoeAnchorMatch.NamesOf(a)) + ") and by the media references of its copies";
            case CoeAnchorKind.Place:
                var (lat, lon, meters) = CoeAnchorMatch.PlaceOf(a);
                return string.Create(CultureInfo.InvariantCulture, $"a place: the records with a position within {meters:0} m of {lat:F5},{lon:F5}");
            case CoeAnchorKind.Subject:
                return "a subject (a person), by the identifiers the examiner gave (" + string.Join(", ", a.Keys) + "): the records that name any of them";
            case CoeAnchorKind.App:
                var ids = a.Keys.Skip(1).Select(k => k[2..]).ToList();
                return ids.Count > 0
                    ? $"an app ({a.Shown}): the records of its own artifacts and those that name it by package ({string.Join(", ", ids)})"
                    : $"an app ({a.Shown}): no package of it is recorded, the records of the artifacts that are the app's by name";
            default:
                return "searched as " + a.Keys[0];
        }
    }
    const int SegmentsMax = 20;
    const int PeopleMax = 60;

    /// <summary>The section PEOPLE: one line per party of the communications sent, those on more devices first, then those with
    /// more events: the names it is shown under, whose account it is (a device's owner), and per device how many events with
    /// the first and the last, each with its key. What two devices record of one person is read on one line.</summary>
    static void People(StringBuilder sb, CoeGraph g, List<CoeEvent> sent, IReadOnlyList<string> names, TimeZoneInfo zone)
    {
        var people = sent.Where(e => e.Lane == CoeLane.Communications && e.Party != "").GroupBy(e => e.Party)
            .Select(p => (p.Key, Devices: p.GroupBy(e => e.Ref.Device).OrderBy(d => d.Key).ToList(), Count: p.Count(), Events: p.ToList()))
            .OrderByDescending(p => p.Devices.Count).ThenByDescending(p => p.Count).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        if (people.Count == 0) return;
        sb.Append("PEOPLE (each party of the communications above: per device, its events with the first and the last)\n");
        foreach (var p in people.Take(PeopleMax))
        {
            sb.AppendJoin(" / ", p.Events.Select(e => e.PartyShown).Where(s => s != "").GroupBy(s => s).OrderByDescending(x => x.Count()).Select(x => x.Key).Take(3));
            var owner = Enumerable.Range(0, g.Owners.Count).Where(d => g.Owners[d].Contains(p.Key)).ToList();
            if (owner.Count == 1 && owner[0] < names.Count) sb.Append(" (the account of ").Append(names[owner[0]]).Append(')');
            foreach (var d in p.Devices)
            {
                var (first, last, n) = (d.First(), d.Last(), d.Count());   // in time order, as sent
                sb.Append(" · ");
                if (names.Count > 1 && d.Key < names.Count) sb.Append("on ").Append(names[d.Key]).Append(": ");
                sb.Append(CultureInfo.InvariantCulture, $"{n} events ({d.Count(e => e.IsSent)} sent), {CoeLinker.When(first.Epoch, zone)} {KeyOf(first.Ref)}");
                if (n > 1) sb.Append(CultureInfo.InvariantCulture, $" to {CoeLinker.When(last.Epoch, zone)} {KeyOf(last.Ref)}");
            }
            sb.Append('\n');
        }
        if (people.Count > PeopleMax) sb.Append(CultureInfo.InvariantCulture, $"… and {people.Count - PeopleMax} more parties\n");
    }

    /// <summary>The lines of <paramref name="previous"/> that cite a record sent, none of whose records <paramref name="updated"/>
    /// still cites: what a model asked to update its answer with the next part of the chain left out of it.</summary>
    public static List<string> Lost(string previous, string updated, IReadOnlySet<string> keys)
    {
        var still = AiText.Check(updated, keys).Known.ToHashSet(StringComparer.Ordinal);
        return [.. previous.Split('\n').Select(l => l.Trim()).Where(l => AiText.Check(l, keys).Known is { Count: > 0 } k && !k.Any(still.Contains))];
    }

    /// <summary>The answer with those lines under their own heading: nothing an earlier part's answer stated with a source is
    /// lost when a later answer drops it. The model never reads this block.</summary>
    public static string WithKept(string text, IReadOnlyList<string> kept) =>
        kept.Count == 0 ? text : text + "\n\n" + Loc.T("Kept from the earlier parts:") + "\n" + string.Join("\n", kept);

    /// <summary>The titles of the sections of <see cref="Serialize"/>'s text.</summary>
    static readonly string[] Sections = ["EVENTS (", "STEPS (", "OTHER EVENTS (", "LINKS (", "PEOPLE (", "UNDATED RECORDS ("];

    /// <summary>The text sent cut into parts of about <paramref name="max"/> characters, for a review in steps: each part starts
    /// with the header (anchor, devices, counts) and "Part i of n"; one that starts inside a section repeats its title marked
    /// (continued); a step stays whole with its events and supports, a title with what follows it. A step longer than a part is
    /// cut between its events, its own line repeated marked (continued); one line longer than a part goes alone.
    /// A part can be cut again (<see cref="Halve"/>): its own "Part i of n" and (continued) are not repeated.</summary>
    public static IReadOnlyList<string> Parts(string text, int max)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool Title(string l) => Sections.Any(l.StartsWith);
        var first = Array.FindIndex(lines, Title) is var f and >= 0 ? f : lines.Length;
        var head = PartLine.Replace(string.Concat(lines[..first].Select(l => l + "\n")), "");
        var blocks = new List<(string Text, string? Section)>();
        string? section = null;
        foreach (var l in lines[first..])
        {
            var glued = blocks.Count > 0 && (l.StartsWith(' ') || blocks[^1].Text.IndexOf('\n') == blocks[^1].Text.Length - 1 && Title(blocks[^1].Text));   // under a line, or after a title
            if (Title(l)) section = l.Replace(" (continued)", "");
            if (glued && !Title(l)) blocks[^1] = (blocks[^1].Text + l + "\n", blocks[^1].Section);
            else blocks.Add((l + "\n", section));
        }
        var room = Math.Max(1, max - head.Length - 128);   // the line "Part i of n" and a title (continued)
        blocks = [.. blocks.SelectMany(b => Cut(b.Text, room).Select(t => (t, b.Section)))];
        var bodies = new List<string>();
        var sb = new StringBuilder();
        foreach (var (t, s) in blocks)
        {
            if (sb.Length > 0 && sb.Length + t.Length > room) { bodies.Add(sb.ToString()); sb.Clear(); }
            if (sb.Length == 0 && bodies.Count > 0 && s is not null && !Title(t)) sb.Append(s).Append(" (continued)\n");
            sb.Append(t);
        }
        if (sb.Length > 0) bodies.Add(sb.ToString());
        return [.. bodies.Select((b, i) => head + $"Part {i + 1} of {bodies.Count} of the chain of events.\n" + b)];
    }

    const string Continued = " (continued)";

    /// <summary>A block (a step with the lines under it) longer than <paramref name="room"/>, cut between the lines under it:
    /// each piece after the first starts with the step's own line marked (continued). A block of one line stays whole.</summary>
    static IEnumerable<string> Cut(string block, int room)
    {
        var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var own = Array.FindIndex(lines, l => l.StartsWith(' '));   // before it: a title, and the step's line
        if (block.Length <= room || own <= 0) { yield return block; yield break; }
        var step = lines[own - 1];
        var again = (step.EndsWith(Continued, StringComparison.Ordinal) ? step : step + Continued) + "\n";
        var sb = new StringBuilder(string.Concat(lines[..own].Select(l => l + "\n")));
        var filled = false;   // a piece takes one line at least, however long
        foreach (var l in lines[own..])
        {
            if (filled && sb.Length + l.Length + 1 > room) { yield return sb.ToString(); sb.Clear().Append(again); filled = false; }
            sb.Append(l).Append('\n');
            filled = true;
        }
        yield return sb.ToString();
    }

    static readonly System.Text.RegularExpressions.Regex PartLine = new(@"^Part \d+ of \d+ of the chain of events\.\n", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>The parts with part <paramref name="i"/> cut in smaller ones, all renumbered, for a model whose answer to it was cut
    /// even with all the context it takes: more requests rather than an answer left half; null when that part is one line.</summary>
    public static IReadOnlyList<string>? Halve(IReadOnlyList<string> parts, int i)
    {
        var smaller = Parts(parts[i], parts[i].Length / 2);
        if (smaller.Count < 2) return null;
        List<string> all = [.. parts.Take(i), .. smaller, .. parts.Skip(i + 1)];
        return [.. all.Select((p, k) => PartLine.Replace(p, $"Part {k + 1} of {all.Count} of the chain of events.\n"))];
    }

    /// <summary>A chain of events read in parts. <paramref name="ask"/> sends part i of the parts it is given with the answer so
    /// far ("" for a first request) and returns the reply, which is the whole answer updated; it throws an
    /// <see cref="AiException"/> the provider words as a context refusal (<see cref="AiText.ContextRefused"/>) when the request
    /// does not fit. Every part is read and no answer is lost: a part refused, or whose reply was cut, goes again in smaller
    /// ones (<see cref="Halve"/>); when it is the answer so far that no longer fits with another part, that answer is closed
    /// and the part starts a new one, so the result can hold several answers, in order. A cut answer is closed too: it is
    /// not updated. <paramref name="textOf"/>: the account of a reply, without its JSON.</summary>
    /// <exception cref="AiException">The first request does not fit and cannot be made smaller: nothing was answered.</exception>
    public static async Task<CoeAnswers> InParts(IReadOnlyList<string> parts, Func<IReadOnlyList<string>, int, string, Task<string>> ask,
        Func<string, string> textOf, IReadOnlySet<string> keys)
    {
        var (closed, kept, answer, cut) = (new List<string>(), new List<string>(), "", false);
        void Close() { closed.Add(answer); answer = ""; }
        for (var i = 0; i < parts.Count; i++)
        {
            var fresh = answer == "";
            string reply;
            try { reply = await ask(parts, i, answer); }
            catch (AiException e) when (AiText.ContextRefused(e.Message))
            {
                if (!fresh && answer.Length >= parts[i].Length) Close();    // the answer so far is what does not fit
                else if (Halve(parts, i) is { } halves) parts = halves;
                else if (!fresh) Close();
                else if (closed.Count == 0) throw;                           // one line alone the model does not take, and nothing answered
                else { cut = true; continue; }                               // that line is left out, and the cut is said
                i--;
                continue;
            }
            var isCut = AiText.IsCut(reply);   // a model stopped repeating itself too: the part again smaller, a new prompt
            if (isCut && (fresh || parts[i].Length > answer.Length) && Halve(parts, i) is { } smaller) { parts = smaller; i--; continue; }
            if (isCut && !fresh) { Close(); i--; continue; }                 // the reply is dropped: the answer so far stands, the part starts a new one
            if (!fresh)
                foreach (var l in Lost(textOf(answer), textOf(reply), keys))
                    if (!kept.Contains(l)) kept.Add(l);
            answer = reply;
            if (isCut) { cut = true; Close(); }                              // one line alone too large: the cut is said
        }
        if (answer != "") closed.Add(answer);
        return new(closed, kept, cut, parts.Count);
    }

    /// <summary>The AI result a version references (a review; with a request, the answer to it or to a question) and the
    /// examiner's revision of it. Null: the version references none, or its AI base does not hold it any more.</summary>
    public static (AiResult Result, AiRevision? Revision)? ResultOf(CoeVersion v)
    {
        if (v.AiResultId is not { } id || v.AiDb is not { } db) return null;
        var store = new AiStore(db);
        string[] kinds = v.Request is null ? ["COE review", "COE description"] : ["COE request", "COE question"];
        return kinds.Select(k => store.Results(k).FirstOrDefault(r => r.Id == id)).FirstOrDefault(r => r is not null) is { } res
            ? (res, store.Revisions([id]).GetValueOrDefault(id)) : null;
    }

    /// <summary>The account to read of a COE result: as the examiner revised it, without the reorganization a review or a
    /// request ends with (the answer to a question has none to cut off).</summary>
    public static string AccountOf(AiResult res, AiRevision? rev) =>
        res.Kind == "COE question" ? rev?.Text ?? res.Output : Split(rev?.Text ?? res.Output).Text;

    /// <summary>The account before the line <see cref="Marker"/>, and the JSON object after it (null: none).</summary>
    public static (string Text, string? Json) Split(string answer)
    {
        var at = answer.LastIndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return (answer.Trim(), null);
        var tail = answer[(at + Marker.Length)..];
        int a = tail.IndexOf('{'), b = tail.LastIndexOf('}');
        return (answer[..at].Trim(), a >= 0 && b > a ? tail[a..(b + 1)] : tail.Trim());
    }

    sealed record WRecord(string? Key, string? Reason);
    sealed record WKind(string? Lane, string? Kind, string? Reason);
    sealed record WLink(string? From, string? To, string? Reason);
    sealed record WEpisode(string? Title, List<string>? Keys, string? Reason);
    sealed record WCheck(string? Kind, List<string>? Keys, string? Reason);
    sealed record WLanes(List<string>? Lanes, string? Reason);
    sealed record WProposal(List<WRecord>? Highlight, List<WKind>? HideKinds, List<WRecord>? Hide, List<WLink>? Links,
        List<WEpisode>? Episodes = null, List<WRecord>? Focus = null, List<WCheck>? Checks = null, WLanes? LaneOrder = null);

    static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>The proposal in the JSON. A JSON outside the schema (a field not in it, not an object) throws FormatException with
    /// the reason. An entry with a key not sent, a lane and kind not in the events sent, no reason, a link from a record to itself
    /// or the anchor hidden is left out alone, its reason in Dropped (spec 2026-11-10 §7).</summary>
    public static CoeProposal Parse(string json, CoeSent sent)
    {
        WProposal w;
        try { w = JsonSerializer.Deserialize<WProposal>(json, Strict) ?? throw new FormatException("empty"); }
        catch (JsonException e) { throw new FormatException(e.Message, e); }
        string Why(string? reason) => string.IsNullOrWhiteSpace(reason) ? throw new FormatException("a proposal has no reason") : reason.Trim();
        CoeRef Ref(string? key)
        {
            var k = (key ?? "").Trim();
            if (!k.StartsWith('[')) k = "[" + k + "]";
            return sent.Keys.TryGetValue(k, out var r) ? r : throw new FormatException($"{k} is not an event of the COE");
        }
        CoeProposedKind Kind(WKind x)
        {
            var kind = (x.Kind ?? "").Trim();
            return Enum.TryParse<CoeLane>(x.Lane, true, out var lane) && sent.Kinds.Contains((lane, kind))
                ? new CoeProposedKind(lane, kind, Why(x.Reason)) : throw new FormatException($"{x.Lane} {kind} is not a type of the COE");
        }
        CoeProposedRecord Hidden(WRecord x)
        {
            var r = Ref(x.Key);
            return sent.Anchors.Contains(r) ? throw new FormatException("the anchor cannot be hidden") : new(r, Why(x.Reason));
        }
        CoeProposedLink Link(WLink x)
        {
            var (a, b) = (Ref(x.From), Ref(x.To));
            return a == b ? throw new FormatException("a link from a record to itself") : new(a, b, Why(x.Reason));
        }
        // the records an episode or a check cites: each sent, none twice; fewer than min → left out
        List<CoeRef> Refs(List<string>? keys, int min, string what)
        {
            var refs = (keys ?? []).Select(Ref).Distinct().ToList();
            return refs.Count >= min ? refs : throw new FormatException($"{what} cites fewer than {min} records");
        }
        CoeProposedEpisode Episode(WEpisode x) => string.IsNullOrWhiteSpace(x.Title)
            ? throw new FormatException("an episode has no title") : new(x.Title.Trim(), Refs(x.Keys, 2, "an episode"), Why(x.Reason));
        CoeProposedFocus Focus(WRecord x)
        {
            var r = Ref(x.Key);
            return new(sent.Parties.TryGetValue(KeyOf(r), out var party) ? party : "", r, Why(x.Reason));
        }
        CoeProposedCheck Check(WCheck x)
        {
            var name = (x.Kind ?? "").Replace("_", "").Replace("-", "").Replace(" ", "");
            if (!Enum.TryParse<CoeCheckKind>(name, true, out var kind) || !Enum.IsDefined(kind)) throw new FormatException($"{x.Kind} is not a data check");
            var refs = Refs(x.Keys, kind == CoeCheckKind.Unconfirmed ? 1 : 2, "a check");
            // times that disagree: LEXIS reads the times itself; records all at one time do not disagree
            if (kind == CoeCheckKind.TimesDisagree && refs.Select(r => sent.Times.TryGetValue(KeyOf(r), out var t) ? t : (DateTime?)null).Distinct().Count() < 2)
                throw new FormatException("the times of the records cited do not disagree");
            return new(kind, refs, Why(x.Reason));
        }
        // P6: the four lanes, each once; another list is left out
        CoeProposedLanes Order(WLanes x)
        {
            var lanes = (x.Lanes ?? []).Select(n => Enum.TryParse<CoeLane>(n, true, out var l) && Enum.IsDefined(l) ? l
                : throw new FormatException($"{n} is not a lane")).ToList();
            return lanes.Distinct().Count() == 4 && lanes.Count == 4 ? new(lanes, Why(x.Reason))
                : throw new FormatException("the lane order must name each of the four lanes once");
        }
        var dropped = new List<string>();
        List<T>? Keep<TW, T>(List<TW>? items, Func<TW, T> read)
        {
            if (items is null) return null;
            var kept = new List<T>();
            foreach (var x in items)
                try { kept.Add(read(x)); }
                catch (FormatException e) { dropped.Add(e.Message); }
            return kept;
        }
        return new CoeProposal(
            Keep(w.Highlight, x => new CoeProposedRecord(Ref(x.Key), Why(x.Reason))),
            Keep(w.HideKinds, x => Kind(x)),
            Keep(w.Hide, x => Hidden(x)),
            Keep(w.Links, x => Link(x)),
            Keep(w.Episodes, x => Episode(x)),
            Keep(w.Focus, x => Focus(x)),
            Keep(w.Checks, x => Check(x)),
            w.LaneOrder is null ? null : Keep([w.LaneOrder], x => Order(x))!.FirstOrDefault()) { Dropped = dropped };
    }
}

