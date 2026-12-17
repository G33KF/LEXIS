namespace AleappReader.Core.Coe;

/// <summary>A node of the COE's graph view. Kind: element (the anchor, at the centre), device, group (the events of one kind on
/// one device: a click lists them at the side, Task 85), person, app, file (the anchor file and its copies), episode (an AI episode
/// approved, tied to the groups of its records). Proven: holding an event of <see cref="CoeNets.ProvenRefs"/>, or for a person or an
/// app, reached by one.
/// Focus: a group holding the approved focus or an episode's records, a person the approved focus names.</summary>
public sealed record CoeNetNode(string Id, string Kind, string Label, string Tip = "", int Device = -1, bool Anchor = false, bool Proven = false,
    int Count = 0, bool Focus = false);

/// <summary>An edge of the graph view: Kind = "has" (element → device → group, element → file), "with" (group → person),
/// "app" (group → app), "tie" (group → element: Count of its events tied, Label how), "episode" (episode → a group of its records)
/// or a <see cref="CoeLinkKind"/> (group → group: Count links of that kind between their events, Label their rules).</summary>
public sealed record CoeNetEdge(string From, string To, string Kind, string Label = "", bool Proven = false, int Count = 0);

public sealed record CoeNet(IReadOnlyList<CoeNetNode> Nodes, IReadOnlyList<CoeNetEdge> Edges);

/// <summary>An event in the list at the side of the COE (Task 85): a group's events in time order, each with its parsed fields.</summary>
public sealed record CoeListRow(CoeEvent Event, string When, string What, string Text, string Party, string App, string Tie, string Source);

/// <summary>The COE as objects and their ties (segnalazioni Task 49): the element at the centre, its phones, per phone the kinds
/// of event as groups, the people and apps of each group, the file's copies, the CoeLinker links and the collector's ties as edges
/// between groups with how many and why. The events themselves are not drawn: a click on a group lists them at the side (Task 85).</summary>
public static class CoeNets
{
    /// <summary>The group an event is drawn in: one per device, lane and kind.</summary>
    public static string GroupId(CoeEvent e) => $"g{e.Ref.Device}:{e.Lane}:{e.Kind}";

    public static CoeNet Build(CoeGraph g, IReadOnlyList<CoeLink> links, IReadOnlyList<string> names, TimeZoneInfo zone,
        IReadOnlyList<CoeProposedEpisode>? episodes = null, IReadOnlyList<CoeProposedFocus>? focus = null)
    {
        var nodes = new List<CoeNetNode>();
        var edges = new List<CoeNetEdge>();
        nodes.Add(new("c", "element", g.Focus.Anchors.Count > 0 ? string.Join(" + ", g.Focus.Anchors.Select(a => a.Shown)) : Loc.T("The period")));
        var proof = ProvenRefs(g.Events, links);
        bool Proven(CoeEvent e) => proof.Contains(e.Ref);
        static string Id(CoeRef r) => $"e{r.Device}:{r.TableName}:{r.RowId}";
        // Task 50 B: the focus approved (a person's communication, a position or any event that matters) and the episodes' records:
        // their groups stand out, the focus's person too, each episode is a node tied to the groups of its records
        var open = (focus ?? []).Select(f => Id(f.Ref)).Concat((episodes ?? []).SelectMany(e => e.Refs).Select(Id)).ToHashSet(StringComparer.Ordinal);
        var people = (focus ?? []).Select(f => f.PartyIn(g)).Where(p => p != "").ToHashSet(StringComparer.Ordinal);

        // the file and its copies, as CoeProvenance found them (a heading, then its facts; the first heading is the anchor file)
        var i = -1;
        var facts = new List<string>();
        void File()
        {
            if (i < 0) return;
            var n = nodes[^1];
            nodes[^1] = n with { Tip = string.Join("\n", facts.Take(8)) };
            facts.Clear();
        }
        foreach (var f in g.Element?.Origin ?? [])
        {
            if (!f.IsHeading) { if (i >= 0) facts.Add(f.Text); continue; }
            File();
            i++;
            nodes.Add(new($"f{i}", "file", f.Text, Proven: true));
            edges.Add(new("c", $"f{i}", "has", i == 0 ? Loc.T("the file") : Loc.T("a copy"), true));
        }
        File();

        var groupOf = new Dictionary<string, string>(StringComparer.Ordinal);   // an event's id → its group
        foreach (var dev in g.Events.GroupBy(e => e.Ref.Device).OrderBy(x => x.Key))
        {
            var d = $"d{dev.Key}";
            nodes.Add(new(d, "device", dev.Key < names.Count ? names[dev.Key] : Loc.T("Device {0}", dev.Key + 1), Device: dev.Key, Proven: true));
            edges.Add(new("c", d, "has", "", true));
            foreach (var kind in dev.GroupBy(e => (e.Lane, e.Kind)).OrderBy(x => x.Key.Lane).ThenBy(x => x.Key.Kind, StringComparer.Ordinal))
            {
                var list = kind.ToList();
                var gid = GroupId(list[0]);
                var proven = list.Any(Proven);
                nodes.Add(new(gid, "group", $"{CoeKinds.KindText(kind.Key.Lane, kind.Key.Kind)} ({list.Count:N0})", Tip: kind.Key.Lane.ToString(),
                    Anchor: list.Any(e => e.IsAnchor), Proven: proven, Count: list.Count, Focus: list.Any(e => open.Contains(Id(e.Ref)))));
                edges.Add(new(d, gid, "has", "", proven));
                foreach (var e in list) groupOf[Id(e.Ref)] = gid;
                // the group's ties to the element as one edge: how many of its events and on what
                var tied = list.Where(e => e.Tie != CoeTie.None).ToList();
                if (tied.Count > 0)
                    edges.Add(new(gid, "c", "tie", Loc.T("{0} tied: {1}", tied.Count, string.Join("; ", tied.Select(CoeSynopsis.TieShown).Distinct().Take(3))),
                        tied.Any(Proven), tied.Count));
                foreach (var p in list.Where(e => e.Party != "").GroupBy(e => e.Party, StringComparer.Ordinal))
                {
                    var pid = "p:" + p.Key;
                    if (!nodes.Any(n => n.Id == pid)) nodes.Add(new(pid, "person", p.First().PartyShown != "" ? p.First().PartyShown : p.Key, Focus: people.Contains(p.Key)));
                    edges.Add(new(gid, pid, "with", p.Count().ToString("N0"), p.Any(Proven)));
                }
                foreach (var a in list.Where(e => e.App != "").GroupBy(e => e.App, StringComparer.OrdinalIgnoreCase))
                {
                    var aid = $"a{dev.Key}:{a.Key.ToLowerInvariant()}";
                    if (!nodes.Any(n => n.Id == aid)) nodes.Add(new(aid, "app", a.Key, Device: dev.Key));
                    edges.Add(new(gid, aid, "app", "", a.Any(Proven)));
                }
            }
        }
        // the links between events as links between their groups: one edge per pair of groups and kind, its rules and how many
        foreach (var k in links.Select(l => (l, a: groupOf.GetValueOrDefault(Id(l.From)), b: groupOf.GetValueOrDefault(Id(l.To))))
                     .Where(x => x.a is not null && x.b is not null && x.a != x.b).GroupBy(x => (x.a, x.b, x.l.Kind)))
            edges.Add(new(k.Key.a!, k.Key.b!, k.Key.Kind.ToString(), string.Join(", ", k.Select(x => x.l.Rule).Distinct().Take(3)) + $" ×{k.Count():N0}",
                k.Key.Kind != CoeLinkKind.AiProposed, k.Count()));
        foreach (var (ep, n) in (episodes ?? []).Select((ep, n) => (ep, n)))
        {
            var members = ep.Refs.Select(r => groupOf.GetValueOrDefault(Id(r))).OfType<string>().Distinct().ToList();
            if (members.Count == 0) continue;
            nodes.Add(new($"ep{n}", "episode", ep.Title, Tip: ep.Reason));
            edges.AddRange(members.Select(x => new CoeNetEdge($"ep{n}", x, "episode")));
        }
        // a person or an app is proven when a proven event reaches it (it had no proof of its own, so the filter hid them all)
        var reached = edges.Where(e => e.Proven && e.Kind is "with" or "app").Select(e => e.To).ToHashSet(StringComparer.Ordinal);
        for (var n = 0; n < nodes.Count; n++)
            if (nodes[n].Kind is "person" or "app" && reached.Contains(nodes[n].Id)) nodes[n] = nodes[n] with { Proven = true };
        return new(nodes, edges);
    }

    /// <summary>The events proven tied to the element: its own records, those tied by the same file, a cited name or id or the
    /// same party (the same number or account), and every event an identity link reaches from them, one link after the other:
    /// the same file (R5) or the same message on the other phone (R6). Links by time, place or a common party prove nothing.</summary>
    public static IReadOnlySet<CoeRef> ProvenRefs(IEnumerable<CoeEvent> events, IEnumerable<CoeLink> links) =>
        Reach(events.Where(e => e.IsAnchor || e.Tie is CoeTie.File or CoeTie.Identifier or CoeTie.Party).Select(e => e.Ref),
            links.Where(l => l.Kind is CoeLinkKind.SameMedia or CoeLinkKind.OtherSide));

    /// <summary>The refs given and every ref the links reach from them, either way, one link after the other.</summary>
    static HashSet<CoeRef> Reach(IEnumerable<CoeRef> start, IEnumerable<CoeLink> links)
    {
        var next = links.SelectMany(l => new[] { (l.From, l.To), (l.To, l.From) }).ToLookup(p => p.Item1, p => p.Item2);
        var seen = start.ToHashSet();
        var todo = new Queue<CoeRef>(seen);
        while (todo.TryDequeue(out var r))
            foreach (var n in next[r])
                if (seen.Add(n)) todo.Enqueue(n);
        return seen;
    }

    /// <summary>Events as the side list shows them (Task 85): in time order, each with when, what in a sentence, the record's text,
    /// the party, the app, why it is tied to the anchor and its source (the device when more than one, the table).</summary>
    public static IReadOnlyList<CoeListRow> List(IEnumerable<CoeEvent> events, IReadOnlyList<string> names, TimeZoneInfo zone) =>
        [.. events.OrderBy(e => e.Epoch).ThenBy(e => e.Ref.Device).ThenBy(e => e.Ref.TableName, StringComparer.Ordinal).ThenBy(e => e.Ref.RowId)
            .Select(e => new CoeListRow(e, CoeLinker.When(e.Epoch, zone), CoeSynopsis.Sentence(e), e.Label, e.PartyShown, e.App,
                e.IsAnchor ? Loc.T("the anchor") : CoeSynopsis.TieShown(e),
                (names.Count > 1 && e.Ref.Device < names.Count ? names[e.Ref.Device] + " · " : "") + e.Ref.TableName))];

    /// <summary>The "Records of this file" view (Task 19): the event and every record of the COE reached from it through the R5
    /// SameMedia links, one link after the other (same id or path on the phone, same path in shared storage, same SHA-256 or app
    /// hash across phones), so each record holding the same file, on any phone. Empty when the event names no file and has no
    /// such link.</summary>
    public static IReadOnlyList<CoeEvent> SameFile(CoeEvent start, IEnumerable<CoeEvent> events, IEnumerable<CoeLink> links)
    {
        var seen = Reach([start.Ref], links.Where(l => l.Kind == CoeLinkKind.SameMedia));
        return seen.Count == 1 && start.Media.Count == 0 ? [] : [.. events.Where(e => seen.Contains(e.Ref))];
    }
}
