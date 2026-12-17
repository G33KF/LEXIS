using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace AleappReader.Core.Coe;

/// <summary>What a version changes in the drawing, saved as its layout JSON: tiers per kind, the rules, the highlighted records,
/// the AI links approved, and in an AI proposal version the proposal itself. Never data: the same focus always collects the same events.</summary>
public sealed record CoeLayout(IReadOnlyDictionary<string, CoeTier>? Tiers = null, CoeRuleSet? Rules = null, IReadOnlyList<CoeRef>? Highlighted = null,
    IReadOnlyList<CoeProposedLink>? AiLinks = null, CoeProposal? Proposal = null,
    IReadOnlyList<CoeProposedEpisode>? Episodes = null, IReadOnlyList<CoeProposedFocus>? Focus = null, IReadOnlyList<CoeProposedCheck>? Checks = null,
    IReadOnlyList<CoeLane>? Lanes = null)
{
    /// <summary>The lanes from the top when a version sets no order (P6): Device, Positions, Communications, Media.</summary>
    public static readonly IReadOnlyList<CoeLane> DefaultLanes = Enum.GetValues<CoeLane>();
    /// <summary>The lanes from the top in this version: its own order (an AI proposal approved), else the default.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<CoeLane> LaneOrder => Lanes is { Count: 4 } l ? l : DefaultLanes;
    public static CoeLayout Parse(string json) => JsonSerializer.Deserialize<CoeLayout>(json, CoeStore.Json) ?? new();
    public string ToJson() => JsonSerializer.Serialize(this, CoeStore.Json);
    /// <summary>The key of a kind in <see cref="Tiers"/>: the kind itself in the Device lane (the catalogue's names), "&lt;lane&gt;|&lt;kind&gt;"
    /// in the others, whose kinds are macro categories ("other" in Positions is not the Device kind "other").</summary>
    public static string KeyOf(CoeLane lane, string kind) => lane == CoeLane.Device ? kind : $"{lane}|{kind}";

    /// <summary>The record is highlighted in this version: same device, table and row, as the exclusions; its TimeColumn is not
    /// compared, since another window can give the record's first time another column.</summary>
    public bool Marks(CoeRef r) => Highlighted?.Any(h => Same(h, r)) == true;
    public static bool Same(CoeRef a, CoeRef b) => (a.Device, a.TableName, a.RowId) == (b.Device, b.TableName, b.RowId);

    /// <summary>The version's own choice for the kind of that lane, else the catalogue's tier (Device), else Primary.</summary>
    public CoeTier TierOf(CoeLane lane, string kind) =>
        Tiers is not null && Tiers.TryGetValue(KeyOf(lane, kind), out var t) ? t
        : lane == CoeLane.Device ? CoeKinds.ByName(kind)?.Tier ?? CoeTier.Primary : CoeTier.Primary;
}

/// <summary>One COE being looked at: its current version, and the changes that each make a new child version of it (spec §7).
/// Opening another version is looking, not changing: it writes nothing. A change from a version that already has children starts a branch.</summary>
public sealed class CoeDocument
{
    readonly CoeStore _store;
    public long CoeId { get; }
    public IReadOnlyList<CoeVersion> Versions { get; private set; } = [];
    public IReadOnlyList<CoeVersionNode> Tree { get; private set; } = [];
    public CoeVersion Current { get; private set; } = null!;
    public CoeLayout Layout { get; private set; } = new();
    public IReadOnlyList<CoeExclusion> Exclusions { get; private set; } = [];

    public CoeDocument(CoeStore store, long coeId, long? versionId = null)
    {
        _store = store;
        CoeId = coeId;
        Open(versionId);
    }

    /// <summary>Shows a version (the newest when null or unknown). Read only; everything is read before anything is assigned, so a
    /// failed read leaves the version shown as it was.</summary>
    public void Open(long? versionId = null)
    {
        var versions = _store.Versions(CoeId);
        if (versions.Count == 0) throw new InvalidDataException($"COE {CoeId} not found.");
        var current = versions.FirstOrDefault(v => v.Id == versionId) ?? versions[^1];
        CoeLayout layout;
        try { layout = CoeLayout.Parse(current.LayoutJson); }
        catch (JsonException e) { throw _store.Damaged(e); }
        var exclusions = _store.Exclusions(current.Id);
        (Versions, Tree, Current, Layout, Exclusions) = (versions, CoeStore.Tree(versions), current, layout, exclusions);
    }

    /// <summary>The longest Before or After the header takes: 10 years of minutes (the seconds stay far from overflow).</summary>
    public const long MaxMinutes = 10L * 366 * 24 * 60;

    /// <summary>A Before/After typed in the header, whatever the interface language: whole minutes up to <see cref="MaxMinutes"/>.
    /// A sign is read, so that SetWindow names a negative value; anything else throws (the status bar shows the message).</summary>
    public static long ParseMinutes(string text) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m is >= -MaxMinutes and <= MaxMinutes
            ? m : throw new ArgumentException(Loc.T("Write Before and After as whole minutes, at most 10 years."));

    /// <summary>The period of a new COE as the examiner types it, in the display time zone. From alone with a time (09:02 or
    /// 09:02:30) is an instant, read with <paramref name="around"/> minutes before and after it (15 when empty); From alone with
    /// no time is that whole day; From and To are a period (a To with no time runs to the end of its day). A time typed to the
    /// minute is that whole minute. Around widens a day or a period on both sides (0 when empty). Anything else throws with
    /// the message the status bar shows. Around comes back in seconds; Shown is the anchor's label, as typed.</summary>
    public static (long From, long To, long Around, string Shown) ParsePeriod(string from, string to, string around)
    {
        (from, to, around) = (from.Trim(), to.Trim(), around.Trim());
        if (from == "") throw new ArgumentException(Loc.T("Write a date in From: a day, or a day and a time (09:02) for an instant."));
        var t = default(DateTime);
        if (!ValueFormatter.TryParseTyped(from, out var f) || to != "" && !ValueFormatter.TryParseTyped(to, out t))
            throw new ArgumentException(Loc.T("Write the date as 21/06/2026 or 2026-06-21, with a time (09:02) for an instant."));
        var last = to != "" ? to : from;   // the text the end is read from
        if (to == "") t = f;
        var start = from.Contains(':') ? ValueFormatter.ToUnixSeconds(f) : ValueFormatter.DayStart(f);
        var end = !last.Contains(':') ? ValueFormatter.DayStart(t.AddDays(1)) - 1
            // an instant is its own minute also in the hour a clock change repeats (the first of the two: From and To both
            // typed with that time take both)
            : to == "" ? start + (from.Count(c => c == ':') == 1 ? 59 : 0)
            : ValueFormatter.ToUnixSeconds(t, upper: true) + (last.Count(c => c == ':') == 1 ? 59 : 0);
        if (end < start) throw new ArgumentException(Loc.T("The period ends before it starts."));
        var minutes = around != "" ? ParseMinutes(around) : to == "" && from.Contains(':') ? CoeCollector.DefaultHalfWindow / 60 : 0;
        if (minutes < 0) throw new ArgumentException(Loc.T("Minutes cannot be negative."));
        return (start, end, minutes * 60, to == "" ? from : from + " → " + to);
    }

    /// <summary>Before/After of the anchor, in seconds. A negative value, or 0/0 around an instant (a record anchor, or the
    /// records of an element, a place or an app, also when a period limits them: the collector would still take ±15 min, not
    /// what the version says), throws before anything is written (no parameter name: shown as is).</summary>
    public bool SetWindow(long before, long after)
    {
        if (before < 0 || after < 0) throw new ArgumentOutOfRangeException(paramName: null, Loc.T("Minutes cannot be negative."));
        var f = Current.Focus;
        if (before == 0 && after == 0 && f.Anchors is not [{ Kind: CoeAnchorKind.Period }])
            throw new ArgumentOutOfRangeException(paramName: null, Loc.T("An instant needs a window: at least 1 minute before or after."));
        if (f.Before == before && f.After == after) return false;
        return Add(Loc.T("Before {0} → {1} min, after {2} → {3} min", f.Before / 60, before / 60, f.After / 60, after / 60),
            focus: f with { Before = before, After = after });
    }

    /// <summary>Task 112: the part read of an element followed in the whole extraction, a version of its own (Previous / Next);
    /// a negative part throws before anything is written, one past the last is read as the last by the collector.</summary>
    public bool SetPart(int part)
    {
        if (part < 0) throw new ArgumentOutOfRangeException(paramName: null, Loc.T("There is no part before the first."));
        var f = Current.Focus;
        if (f.Part == part) return false;
        return Add(Loc.T("Part {0} → {1}", f.Part + 1, part + 1), focus: f with { Part = part });
    }

    public bool SetTier(CoeLane lane, string kind, CoeTier tier) => Configure([((lane, kind), tier)], Layout.Rules ?? CoeRuleSet.Default);

    /// <summary>The configuration window's Apply: every tier and rule that changed in ONE version, its change line naming each;
    /// nothing changed, no version. A negative or not finite number throws before anything is written.</summary>
    public bool Configure(IEnumerable<((CoeLane Lane, string Kind) Kind, CoeTier Tier)> tiers, CoeRuleSet rules)
    {
        if (rules.DeletedButLoggedSeconds < 0 || rules.SamePlaceMeters < 0 || !double.IsFinite(rules.SamePlaceMeters) || rules.SamePlaceSeconds < 0
            || rules.SequenceSeconds < 0 || rules.CausedBySeconds < 0 || rules.OtherSideSeconds < 0
            || rules.CoPresentMeters < 0 || !double.IsFinite(rules.CoPresentMeters) || rules.CoPresentSeconds < 0)
            throw new ArgumentOutOfRangeException(paramName: null, Loc.T("Seconds and meters cannot be negative."));
        var changes = new List<string>();
        var map = Layout.Tiers?.ToDictionary() ?? new Dictionary<string, CoeTier>();
        foreach (var ((lane, kind), tier) in tiers)
        {
            var old = Layout.TierOf(lane, kind);
            if (old == tier) continue;
            map[CoeLayout.KeyOf(lane, kind)] = tier;
            changes.Add(TierChange(lane, kind, old, tier));
        }
        var tiersChanged = changes.Count > 0;
        var oldRules = Layout.Rules ?? CoeRuleSet.Default;
        if (rules != oldRules) changes.Add(Loc.T("Rules: {0}", string.Join(", ", RuleDiff(oldRules, rules))));
        if (changes.Count == 0) return false;
        return Add(string.Join("; ", changes),
            layout: Layout with { Tiers = tiersChanged ? map : Layout.Tiers, Rules = rules == oldRules ? Layout.Rules : rules });
    }

    /// <summary>As the Types panel names them: the kind, its lane (the same kind exists in several lanes), the tiers translated.</summary>
    static string TierChange(CoeLane lane, string kind, CoeTier from, CoeTier to) => Loc.T("Type {0} ({1}): {2} → {3}",
        CoeKinds.KindText(lane, kind), CoeKinds.LaneText(lane), CoeKinds.TierText(from), CoeKinds.TierText(to));

    /// <summary>Leaves a record out of the COE from this version on; the reason is required and saved with the version.</summary>
    public bool Exclude(CoeRef r, string label, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException(Loc.T("An exclusion needs a reason."), nameof(reason));
        if (Exclusions.Any(e => e.Device == r.Device && e.TableName == r.TableName && e.RowId == r.RowId)) return false;
        return Add(Loc.T("Excluded {0}: {1}", label, reason.Trim()), exclusions: [new CoeExclusion(r.Device, r.TableName, r.RowId, reason.Trim())]);
    }

    /// <summary>Rules on or off and their parameters; the change line names each value that changed. A negative number of
    /// seconds or meters, or meters not finite, throws before anything is written (no parameter name: the message is shown as is).</summary>
    public bool SetRules(CoeRuleSet rules) => Configure([], rules);

    /// <summary>Each rule value that differs, "name old → new", named in words as the configuration window does (on/off for a switch).</summary>
    static List<string> RuleDiff(CoeRuleSet a, CoeRuleSet b) => [.. typeof(CoeRuleSet).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => !Equals(p.GetValue(a), p.GetValue(b)))
        .Select(p => string.Format(CultureInfo.InvariantCulture, "{0} {1} → {2}", CoeRuleSet.Label(p.Name), Shown(p.GetValue(a)), Shown(p.GetValue(b))))];

    static object? Shown(object? v) => v is bool on ? on ? Loc.T("on") : Loc.T("off") : v;

    /// <summary>Highlights the record, or removes its highlight.</summary>
    public bool Highlight(CoeRef r, string label)
    {
        var list = Layout.Highlighted ?? Array.Empty<CoeRef>();
        var on = !Layout.Marks(r);
        return Add(on ? Loc.T("Highlighted {0}", label) : Loc.T("Highlight removed from {0}", label),
            layout: Layout with { Highlighted = on ? list.Append(r).ToList() : list.Where(x => !CoeLayout.Same(x, r)).ToList() });
    }

    /// <summary>The zone the times are shown in (a TimeZoneInfo id); an unknown id throws before anything is written.</summary>
    public bool SetZone(string zoneId)
    {
        if (zoneId == Current.Zone) return false;
        TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        return Add(Loc.T("Time zone {0} → {1}", Current.Zone, zoneId), zone: zoneId);
    }

    /// <summary>The COE's events were collected again from a report that changed (Task 180): a child version says when.</summary>
    public bool Rebuilt(string when) => Add(Loc.T("Rebuilt from the report of {0}", when));

    /// <summary>The name of the version shown (v4a).</summary>
    public string Name => Tree.First(x => x.Version.Id == Current.Id).Name;

    /// <summary>An AI review's reorganization as a new version, origin ai and a proposal, child of the current one: nothing is
    /// applied until <see cref="Approve"/>; the version references the review's result (its id and AI base). No proposal (none made,
    /// or its JSON discarded): still an AI version referencing the result, but not a proposal, the same drawing as its parent.</summary>
    public void Propose(CoeProposal? proposal, string change, string? request, long aiResultId, string aiDb)
    {
        var any = proposal?.Items.Count > 0;
        var id = _store.AddVersion(CoeId, Current.Id, "ai", change, Current.Focus, (Layout with { Proposal = any ? proposal : null }).ToJson(), Current.Zone,
            Array.Empty<CoeExclusion>(), request, aiResultId, aiDb, isProposal: any);
        Open(id);
    }

    /// <summary>The proposal shown, all of it (null) or the items chosen (numbered as <see cref="CoeProposal.Items"/>), applied in a
    /// child version of the examiner: kinds Hidden, records excluded with the AI's reason, highlights and AI links added.</summary>
    public bool Approve(IReadOnlySet<int>? chosen)
    {
        if (!Current.IsProposal || Layout.Proposal is not { } p) throw new InvalidOperationException(Loc.T("This version is not an AI proposal."));
        var total = p.Items.Count;
        bool On(int i) => chosen?.Contains(i) ?? true;
        var picked = Enumerable.Range(0, total).Count(On);
        if (picked == 0) throw new ArgumentException(Loc.T("Choose at least one proposal to approve."), nameof(chosen));
        int h = p.Highlight?.Count ?? 0, k = p.HideKinds?.Count ?? 0, x = p.Hide?.Count ?? 0, l = p.Links?.Count ?? 0,
            ep = p.Episodes?.Count ?? 0, f = p.Focus?.Count ?? 0;   // the ranges of Items
        var marks = (p.Highlight ?? []).Where((_, i) => On(i)).Select(r => r.Ref).Where(r => !Layout.Marks(r)).ToList();
        var kinds = (p.HideKinds ?? []).Where((_, i) => On(h + i)).ToList();
        var hide = (p.Hide ?? []).Where((_, i) => On(h + k + i)).ToList();
        var links = (p.Links ?? []).Where((_, i) => On(h + k + x + i)).ToList();
        var episodes = (p.Episodes ?? []).Where((_, i) => On(h + k + x + l + i)).ToList();
        var focus = (p.Focus ?? []).Where((_, i) => On(h + k + x + l + ep + i)).ToList();
        var checks = (p.Checks ?? []).Where((_, i) => On(h + k + x + l + ep + f + i)).ToList();
        var order = p.LaneOrder is { } o && On(h + k + x + l + ep + f + (p.Checks?.Count ?? 0)) ? o.Lanes : null;
        var tiers = Layout.Tiers?.ToDictionary() ?? new Dictionary<string, CoeTier>();
        foreach (var kind in kinds) tiers[CoeLayout.KeyOf(kind.Lane, kind.Kind)] = CoeTier.Hidden;
        var layout = Layout with
        {
            Proposal = null,
            Tiers = kinds.Count > 0 ? tiers : Layout.Tiers,
            Highlighted = marks.Count > 0 ? [.. Layout.Highlighted ?? [], .. marks] : Layout.Highlighted,
            AiLinks = links.Count > 0 ? [.. Layout.AiLinks ?? [], .. links] : Layout.AiLinks,
            Episodes = episodes.Count > 0 ? [.. Layout.Episodes ?? [], .. episodes] : Layout.Episodes,
            Focus = focus.Count > 0 ? focus : Layout.Focus,   // a new focus replaces the old one
            Checks = checks.Count > 0 ? [.. Layout.Checks ?? [], .. checks] : Layout.Checks,
            Lanes = order ?? Layout.Lanes,
        };
        var excluded = hide.Select(r => new CoeExclusion(r.Ref.Device, r.Ref.TableName, r.Ref.RowId, Loc.T("Approved: AI – {0}", r.Reason))).ToList();
        var change = Loc.T("Approved the proposal of {0}", Name) + (picked < total ? " " + Loc.T("({0} of {1})", picked, total) : "");
        return Add(change, layout: layout, exclusions: excluded);
    }

    /// <summary>What changes from the version shown to another version of this COE (spec §9, Compare), one line each, in the words of
    /// the change lines: Before/After, zone, type tiers, rules, exclusions, highlights, AI links, a proposal not applied. Events that
    /// another window or a hidden type adds or removes are named by that line, not one by one. Read only; no line: the same drawing.</summary>
    public IReadOnlyList<string> Compare(long otherId, Func<CoeRef, string> label)
    {
        var b = Versions.FirstOrDefault(v => v.Id == otherId) ?? throw new InvalidDataException($"Version {otherId} not found.");
        CoeLayout lb;
        try { lb = CoeLayout.Parse(b.LayoutJson); }
        catch (JsonException e) { throw _store.Damaged(e); }
        var (a, la) = (Current, Layout);
        var (xa, xb) = (Exclusions.Select(Ref).ToList(), _store.Exclusions(otherId));
        var lines = new List<string>();
        if ((a.Focus.Before, a.Focus.After) != (b.Focus.Before, b.Focus.After))
            lines.Add(Loc.T("Before {0} → {1} min, after {2} → {3} min", a.Focus.Before / 60, b.Focus.Before / 60, a.Focus.After / 60, b.Focus.After / 60));
        if (a.Zone != b.Zone) lines.Add(Loc.T("Time zone {0} → {1}", a.Zone, b.Zone));
        foreach (var key in (la.Tiers?.Keys ?? []).Union(lb.Tiers?.Keys ?? []).Order(StringComparer.Ordinal))
        {
            var (lane, kind) = key.Split('|') is [var l, var k] && Enum.TryParse<CoeLane>(l, out var parsed) ? (parsed, k) : (CoeLane.Device, key);
            if ((la.TierOf(lane, kind), lb.TierOf(lane, kind)) is var (ta, tb) && ta != tb) lines.Add(TierChange(lane, kind, ta, tb));
        }
        if (RuleDiff(la.Rules ?? CoeRuleSet.Default, lb.Rules ?? CoeRuleSet.Default) is { Count: > 0 } rules) lines.Add(Loc.T("Rules: {0}", string.Join(", ", rules)));
        if (!la.LaneOrder.SequenceEqual(lb.LaneOrder))
            lines.Add(Loc.T("Lane order: {0} → {1}", string.Join(", ", la.LaneOrder), string.Join(", ", lb.LaneOrder)));
        lines.AddRange(xb.Where(x => !xa.Any(r => CoeLayout.Same(r, Ref(x)))).Select(x => Loc.T("Excluded {0}: {1}", label(Ref(x)), x.Reason)));
        lines.AddRange(xa.Where(r => !xb.Any(x => CoeLayout.Same(r, Ref(x)))).Select(r => Loc.T("No longer excluded {0}", label(r))));
        lines.AddRange((lb.Highlighted ?? []).Where(r => !la.Marks(r)).Select(r => Loc.T("Highlighted {0}", label(r))));
        lines.AddRange((la.Highlighted ?? []).Where(r => !lb.Marks(r)).Select(r => Loc.T("Highlight removed from {0}", label(r))));
        static bool In(CoeProposedLink x, IReadOnlyList<CoeProposedLink>? ls) => ls?.Any(y => CoeLayout.Same(x.From, y.From) && CoeLayout.Same(x.To, y.To)) == true;
        lines.AddRange((lb.AiLinks ?? []).Where(x => !In(x, la.AiLinks)).Select(x => Loc.T("Link {0} → {1}: {2}", label(x.From), label(x.To), x.Reason)));
        lines.AddRange((la.AiLinks ?? []).Where(x => !In(x, lb.AiLinks)).Select(x => Loc.T("Link removed {0} → {1}", label(x.From), label(x.To))));
        lines.AddRange((lb.Episodes ?? []).Where(e => la.Episodes?.Any(y => y.Title == e.Title) != true).Select(e => Loc.T("Episode {0}", e.Title)));
        lines.AddRange((la.Episodes ?? []).Where(e => lb.Episodes?.Any(y => y.Title == e.Title) != true).Select(e => Loc.T("Episode removed {0}", e.Title)));
        if (!(la.Focus ?? []).Select(y => y.Party).SequenceEqual((lb.Focus ?? []).Select(y => y.Party)))
            lines.Add(Loc.T("Story focus: {0}", string.Join(", ", (lb.Focus ?? []).Select(y => label(y.Ref)))));
        if ((lb.Checks?.Count ?? 0) != (la.Checks?.Count ?? 0)) lines.Add(Loc.T("Data checks {0} → {1}", la.Checks?.Count ?? 0, lb.Checks?.Count ?? 0));
        foreach (var (v, l) in new[] { (a, la), (b, lb) })
            if (v.IsProposal && l.Proposal is { } p) lines.Add(Loc.T("{0} is an AI proposal: {1} items not applied", Tree.First(n => n.Version.Id == v.Id).Name, p.Items.Count));
        return lines;
    }

    static CoeRef Ref(CoeExclusion x) => new(x.Device, x.TableName, x.RowId, "");

    /// <summary>A change of the examiner: a child of the current version; a proposal shown is not carried into it.</summary>
    bool Add(string change, CoeFocus? focus = null, CoeLayout? layout = null, string? zone = null, IReadOnlyList<CoeExclusion>? exclusions = null)
    {
        var id = _store.AddVersion(CoeId, Current.Id, "user", change, focus ?? Current.Focus, ((layout ?? Layout) with { Proposal = null }).ToJson(),
            zone ?? Current.Zone, exclusions ?? Array.Empty<CoeExclusion>());
        Open(id);
        return true;
    }
}
