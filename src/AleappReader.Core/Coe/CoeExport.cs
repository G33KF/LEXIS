using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Coe;

/// <summary>What a COE page is written from: read from the document and the graph on the thread that owns them.
/// <paramref name="Versions"/>: the versions gone through, the first to the one shown (<see cref="CoeExport.PathOf"/>).
/// <paramref name="Story"/>: the Story tab's steps (null: not built, the page says so).</summary>
public sealed record CoePage(string Title, IReadOnlyList<(string Label, CaseSession Session)> Devices, IReadOnlyList<CoeVersionNode> Versions,
    CoeLayout Layout, IReadOnlyList<CoeExclusion> Exclusions, CoeGraph Graph, IReadOnlyList<CoeLink> Links, TimeZoneInfo Zone, CoeStory? Story = null);

/// <summary>The COE of the version shown as a page of the LEXIS reports (spec 2026-11-09 §11, P8): what was read, every view
/// (the Summary, the Lanes as drawn, the Story's steps, the Graph's objects and ties), the AI accounts of the versions gone
/// through, the events with their keys, the links with their rules, what was left out and why, the versions. As on the
/// drawing, the technical events (Hidden types) are not listed, unless an account cites one.</summary>
public static partial class CoeExport
{
    const int SegmentsMax = 20, Few = 5;
    const string Css = """
        h3{font-size:13px;margin:18px 0 2px}
        .body{white-space:pre-wrap;word-break:break-word;border:1px solid #c9d3de;padding:8px 10px;background:#fbfcfd}
        .caveat{color:#8a4b00;font-weight:600;margin:2px 0 4px}
        .chain{max-width:100%;border:1px solid #c9d3de}
        tr.anchor td{background:#fff8dc}
        td.k{white-space:nowrap}
        """;

    /// <summary>The versions gone through: from the first to the one shown.</summary>
    public static IReadOnlyList<CoeVersionNode> PathOf(CoeDocument doc)
    {
        var byId = doc.Tree.ToDictionary(n => n.Version.Id);
        var path = new List<CoeVersionNode>();
        for (var n = byId.GetValueOrDefault(doc.Current.Id); n is not null; n = n.Version.ParentId is { } up ? byId.GetValueOrDefault(up) : null)
            path.Add(n);
        path.Reverse();
        return path;
    }

    /// <summary>An AI text of a version gone through. <paramref name="Question"/>: null when the result could not be read.</summary>
    sealed record Account(string Version, string? Asked, bool? Question, string Label, string Text, IReadOnlyList<string> Cited, IReadOnlyList<string> Unknown);

    /// <summary>The AI accounts of the versions, oldest first, each as the examiner revised it. One excluded, one no longer in
    /// its AI base and one that cannot be read are said in its place: the page is written all the same.</summary>
    static List<Account> Accounts(IReadOnlyList<CoeVersionNode> versions)
    {
        var list = new List<Account>();
        foreach (var n in versions.Where(n => n.Version.AiResultId is not null))
        {
            Account Said(string text, AiResult? r = null) => new(n.Name, n.Version.Request, r is null ? null : r.Kind == "COE question", r?.Label ?? "", text, [], []);
            try
            {
                list.Add(CoeReview.ResultOf(n.Version) is not ({ } res, var rev) ? Said("This AI account is not in its AI base any more.")
                    : rev?.Excluded == true ? Said("The examiner excluded this AI account.", res)
                    : new(n.Name, n.Version.Request, res.Kind == "COE question",
                        res.Label + (rev?.Text is null ? "" : " · revised by the examiner" + (rev.EditedAt is { } at ? " " + ValueFormatter.ShowTime(at) : "")),
                        CoeReview.AccountOf(res, rev), res.Cited, res.Unknown));
            }
            catch (SqliteException e) { list.Add(Said("This AI account could not be read: " + e.Message)); }
        }
        return list;
    }

    [GeneratedRegex(@"\[[\w.]+#\d+\]")]
    private static partial Regex KeyRegex();

    /// <summary>The id of a record's row in the page: its key without the characters a link would have to escape.</summary>
    static string Id(string key) => "k." + key.Trim('[', ']').Replace('#', '.');

    /// <summary>The text encoded, each key of a record listed in the page a link to its row.</summary>
    static string Linked(string text, HashSet<string> keys) =>
        KeyRegex().Replace(HtmlReport.E(text), m => keys.Contains(m.Value) ? $"<a href=\"#{Id(m.Value)}\">{m.Value}</a>" : m.Value);

    static string I(FormattableString s) => FormattableString.Invariant(s);

    /// <summary>Writes the page. <paramref name="image"/>: the drawing saved beside the page (null: none), shown in it.</summary>
    public static void WriteHtml(string path, CoePage p, string? image = null)
    {
        var (g, zone, layout) = (p.Graph, p.Zone, p.Layout);
        var joint = p.Devices.Count > 1;
        var artifacts = p.Devices.Select(d => d.Session.Manifest.Artifacts.GroupBy(a => a.TableName).ToDictionary(x => x.Key, x => x.First().Name)).ToList();
        string E(string? s) => HtmlReport.E(s);
        string When(long t) => CoeLinker.When(t, zone);
        string Span(CoeSegment s) => s.From == s.To ? When(s.From) : When(s.From) + " – " + When(s.To);
        string Device(int d) => d >= 0 && d < p.Devices.Count ? p.Devices[d].Label : I($"device {d + 1}");
        // a record as the examiner reads it: its artifact and row, under the key the accounts cite it with
        string Record(CoeRef r, bool id) => $"<td class=\"k\"{(id ? $" id=\"{E(Id(CoeReview.KeyOf(r)))}\"" : "")}>{E(CoeReview.KeyOf(r))}<div class=\"src\">"
            + E(I($"{(r.Device >= 0 && r.Device < artifacts.Count ? artifacts[r.Device].GetValueOrDefault(r.TableName) : null) ?? r.TableName} #{r.RowId}")) + "</div></td>";
        string Cite(CoeRef r) => $"<a href=\"#{E(Id(CoeReview.KeyOf(r)))}\">{E(CoeReview.KeyOf(r))}</a>";

        var accounts = Accounts(p.Versions);
        var cited = accounts.SelectMany(a => a.Cited).ToHashSet(StringComparer.Ordinal);
        bool Technical(CoeEvent e) => !e.IsAnchor && !e.Highlighted && !layout.Marks(e.Ref) && layout.TierOf(e.Lane, e.Kind) == CoeTier.Hidden;
        var listed = g.Events.Where(e => !Technical(e) || cited.Contains(CoeReview.KeyOf(e.Ref))).OrderBy(e => e.Epoch).ToList();
        var refs = listed.Select(e => e.Ref).ToHashSet();
        var links = p.Links.Where(l => refs.Contains(l.From) && refs.Contains(l.To)).ToList();
        var undated = g.Element?.Undated ?? [];
        var keys = listed.Select(e => e.Ref).Concat(undated.Select(u => u.Ref)).Select(CoeReview.KeyOf).ToHashSet(StringComparer.Ordinal);

        using var rep = new HtmlReport(path, p.Devices[0].Session, p.Title == "" ? "Chain of Events" : "Chain of Events · " + p.Title, Css, caseInfo: false);
        void Row(string k, string v) => rep.WriteLine($"<tr><td>{E(k)}</td><td>{E(v)}</td></tr>");
        rep.WriteLine("<table class=\"meta\">");
        Row("Anchored on", string.Join("; ", g.Focus.Anchors.Select(a => a.Shown)));
        if (g.Period is { } period) Row("Anchor time", Span(period));
        if (g.Element is { } el)
        {
            // an element or a file is named by its records; a place, an app or several anchors together are matched
            var verb = CoeAnchorMatch.Named(g.Focus.Anchors.Where(a => CoeAnchorMatch.IsElement(a.Kind))) ? "name" : "match";
            Row("Anchor element", I($"{el.Dated} dated records {verb} it (the ★ anchor events); {el.Undated.Count + el.UndatedLeft} undated records {verb} it")
                + (el.Parts > 1 ? I($". Part {el.Part + 1} of {el.Parts} ({el.PartLabel}): the other parts hold {el.DatedLeft} more dated records")
                : el.DatedLeft > 0 ? I($". INCOMPLETE: {el.DatedLeft} later dated records that {verb} it were left out") : ""));
        }
        Row("Window read", string.Join("; ", g.Segments.Take(SegmentsMax).Select(Span))
            + (g.Segments.Count > SegmentsMax ? I($"; … and {g.Segments.Count - SegmentsMax} more, the last ending {When(g.Segments[^1].To)}") : ""));
        Row("Times in", zone.Id);
        Row("Version shown", I($"{p.Versions[^1].Name} · {p.Versions[^1].Version.Origin} · {ValueFormatter.ShowTime(p.Versions[^1].Version.At)}"));
        Row("Events", I($"{listed.Count} listed; {g.Events.Count - listed.Count} technical events (Hidden types) not listed, as on the drawing")
            + (p.Exclusions.Count > 0 ? I($"; {p.Exclusions.Count} records left out by the examiner") : ""));
        Row("Links", I($"{links.Count}"));
        if (LeLicence.ReportLine is { } le) Row("LEXIS LE licence", le);
        if (g.Truncated) Row("Incomplete", "The window holds more events than a lane takes: the latest of the fullest lanes were left out.");
        for (var d = 0; d < p.Devices.Count; d++)
        {
            if (joint)
                rep.WriteLine($"<tr><th colspan=\"2\">{E(I($"Device {d + 1}: {p.Devices[d].Label} · its records are cited as {(d == 0 ? "[table#row]" : I($"[d{d}.table#row]"))}"))}</th></tr>");
            rep.WriteProvenance(p.Devices[d].Session);
        }
        rep.WriteLine($"<tr><td>Report generated</td><td>{E(ValueFormatter.ShowTime(DateTimeOffset.UtcNow))}</td></tr></table>");

        string CiteKey(CoeRef r) => keys.Contains(CoeReview.KeyOf(r)) ? Cite(r) : E(CoeReview.KeyOf(r));

        // Summary: the rows of the Summary tab, as it shows them
        rep.WriteLine("<h2>Summary</h2><table>");
        foreach (var r in CoeSynopsis.Build(g, p.Story, e => layout.TierOf(e.Lane, e.Kind) != CoeTier.Hidden, zone))
        {
            var t = r.Epoch is { } at ? E(When(at)) : "";
            var cite = r.Ref is { } k ? CiteKey(k) : "";
            var text = E(r.Text) + (r.Inferred ? " <i>(inferred)</i>" : "");
            rep.WriteLine(r.Role switch
            {
                CoeSynopsisRole.Title => $"<tr><th colspan=\"4\">{text}</th></tr>",
                CoeSynopsisRole.Section or CoeSynopsisRole.Group => $"<tr><td colspan=\"4\"><b>{text}</b></td></tr>",
                CoeSynopsisRole.Columns => $"<tr><th>Time ({E(zone.Id)})</th><th>{text}</th><th>{E(r.Right)}</th><th>Record</th></tr>",
                CoeSynopsisRole.User => $"<tr><td class=\"k\">{t}</td><td>{text}</td><td></td><td class=\"k\">{cite}</td></tr>",
                CoeSynopsisRole.Phone => $"<tr><td class=\"k\">{t}</td><td></td><td>{text}</td><td class=\"k\">{cite}</td></tr>",
                CoeSynopsisRole.Around => $"<tr><td class=\"k\">{t}</td><td colspan=\"2\">↳ {text}</td><td class=\"k\">{cite}</td></tr>",
                CoeSynopsisRole.Note => $"<tr><td></td><td colspan=\"3\" class=\"src\">{text}</td></tr>",
                _ => $"<tr><td class=\"k\">{t}</td><td colspan=\"2\">{text}</td><td class=\"k\">{cite}</td></tr>",
            });
        }
        rep.WriteLine("</table>");

        rep.WriteLine("<h2>Lanes</h2>");
        if (image is not null)
            rep.WriteLine($"<img class=\"chain\" src=\"{E(Uri.EscapeDataString(Path.GetFileName(image)))}\" alt=\"The chain of events\">"
                + "<div class=\"src\">The drawing as it was on screen at the export: the part of the time axis in view, the groups closed or open as left.</div>");
        else rep.WriteLine("<p>The drawing was not laid out on screen at the export: its events are listed under Events.</p>");

        // Story: its steps, the people of each, how strong the grouping is and what the technical checks found
        rep.WriteLine("<h2>Story</h2>");
        if (p.Story is not { } story) rep.WriteLine("<p>The Story was not built for this version.</p>");
        else
        {
            var people = story.People.ToDictionary(x => x.Key, x => x.Shown);
            rep.WriteLine(I($"<p>{story.Steps.Count} steps; {story.Context.Count} stretches with technical events only ({story.Context.Sum(c => c.Events)} events).</p>"));
            if (story.Steps.Count > 0)
            {
                rep.WriteLine($"<table><tr><th>Step</th><th>Time ({E(zone.Id)})</th><th>Kind</th><th>People</th><th>Strength</th><th>Checks</th><th>Records</th></tr>");
                foreach (var s in story.Steps)
                {
                    var checks = string.Join("<br>", s.Supports.Select(x => E($"{x.Rule} {x.Outcome}: {x.Explanation}")));
                    var kind = s.Kind + (s.Meters is { } m ? I($", {m:F0} m{(s.Moved ? ", moved" : "")}") : "") + (s.Tied ? ", tied to the anchor" : "");
                    rep.WriteLine(I($"<tr><td class=\"k\">Step {s.Number} · {E(s.Rule)}</td><td class=\"k\">{E(s.From == s.To ? When(s.From) : When(s.From) + " – " + When(s.To))}</td>")
                        + $"<td>{E(kind)}</td><td>{E(string.Join(", ", s.People.Select(x => people.GetValueOrDefault(x, x))))}</td><td>{E(s.Strength.ToString())}</td>"
                        + $"<td>{checks}</td><td class=\"k\">{string.Join(" ", s.Events.Select(e => CiteKey(e.Ref)))}</td></tr>");
                }
                rep.WriteLine("</table>");
            }
        }

        // Graph: its objects and what each is joined to; the events and their links are listed under Events and Links
        var net = CoeNets.Build(g, p.Links, [.. p.Devices.Select(d => d.Label)], zone);
        var label = net.Nodes.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
        rep.WriteLine(I($"<h2>Graph ({net.Nodes.Count} objects)</h2>"));
        rep.WriteLine("<table><tr><th>Kind</th><th>Object</th><th>Events</th><th>Joined to</th></tr>");
        foreach (var n in net.Nodes)
        {
            var joined = net.Edges.Where(x => x.From == n.Id && x.Kind != "tie" && label.ContainsKey(x.To)).Select(x => x.Kind + " " + label[x.To].Label)
                .Concat(net.Edges.Where(x => x.To == n.Id && x.Kind != "tie" && label.ContainsKey(x.From)).Select(x => "of " + label[x.From].Label))
                .Concat(net.Edges.Where(x => x.From == n.Id && x.Kind == "tie").Select(x => x.Label));
            var ties = net.Edges.Where(x => x.To == n.Id && x.Kind == "tie").Sum(x => x.Count);
            rep.WriteLine(I($"<tr><td>{E(n.Kind)}</td><td>{E(n.Label)}</td><td>{(n.Count > 0 ? n.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}</td>")
                + $"<td>{E(string.Join("; ", joined) + (ties > 0 ? I($"; {ties} events tied to it") : ""))}</td></tr>");
        }
        rep.WriteLine("</table>");

        rep.WriteLine("<h2>AI accounts</h2>");
        if (accounts.Count == 0) rep.WriteLine("<p>No AI review, request or question was made on the versions gone through.</p>");
        foreach (var a in accounts)
        {
            rep.WriteLine($"<h3>{E(a.Version + " · " + (a.Asked is null ? "review" : (a.Question switch { true => "question: ", false => "request: ", null => "asked: " }) + a.Asked))}</h3>");
            rep.WriteLine($"<div class=\"caveat\">{E((a.Label == "" ? "" : a.Label + " · ") + AiResultExporter.Caveat)}</div>");
            rep.WriteLine($"<div class=\"body\">{Linked(a.Text, keys)}</div>");
            if (a.Unknown.Count > 0)
                rep.WriteLine($"<div class=\"src\">⚠ Cited by the AI but not among the records sent to it: {E(string.Join(" ", a.Unknown))}</div>");
        }

        rep.WriteLine(I($"<h2>Events ({listed.Count})</h2>"));
        rep.WriteLine($"<table><tr><th>Time ({E(zone.Id)})</th>{(joint ? "<th>Device</th>" : "")}<th>Lane</th><th>Type</th><th>Record</th><th>With</th><th>Content</th><th>Notes</th></tr>");
        foreach (var e in listed)
        {
            var notes = new List<string>();
            if (e.IsAnchor) notes.Add("★ anchor");
            if (e.Highlighted) notes.Add(e.Tie == CoeTie.None ? "tied to the anchor" : "tied to the anchor by " + string.Format(System.Globalization.CultureInfo.InvariantCulture, e.TieFormat, e.TieBy));
            if (layout.Marks(e.Ref)) notes.Add("highlighted by the examiner");
            if (Technical(e)) notes.Add("technical event, listed because an AI account cites it");
            if (e.App != "") notes.Add("app " + e.App);
            if (e.Recovery != RecoveryKind.None) notes.Add(e.Recovery + (e.RecoveredVia != "" ? " via " + e.RecoveredVia : ""));
            if (e.Where is { } w) notes.Add(I($"at {w.Lat:F5},{w.Lon:F5}"));
            if (e.Backup != "") notes.Add("backup " + e.Backup);
            if (e.End is { } end) notes.Add(I($"until {When(end)} ({end - e.Epoch} s)"));
            if (e.OtherTimes.Count > 0)
                notes.Add("other times: " + string.Join(", ", e.OtherTimes.Take(Few).Select(When)) + (e.OtherTimes.Count > Few ? I($" and {e.OtherTimes.Count - Few} more") : ""));
            if (e.Copies.Count > 0)
                notes.Add("also in " + string.Join(" ", e.Copies.Take(Few).Select(CoeReview.KeyOf)) + (e.Copies.Count > Few ? I($" and {e.Copies.Count - Few} more") : ""));
            if (e.MediaNote != "") notes.Add(e.MediaNote);
            if (e.Media.Count > 0)
                notes.Add("media: " + string.Join(", ", e.Media.Take(Few).Select(m => m.Name + (m.Exists ? "" : m.RefId.StartsWith(CoeLinker.PathRef, StringComparison.Ordinal) ? " (named by its path, no copy)" : " (file not in the extraction)")))
                    + (e.Media.Count > Few ? I($" and {e.Media.Count - Few} more") : ""));
            var with = e.PartyShown == "" ? "" : (e.Lane == CoeLane.Communications ? e.DirectionUnknown ? "with " : e.IsSent ? "to " : "from " : "") + e.PartyShown;
            rep.WriteLine($"<tr{(e.IsAnchor ? " class=\"anchor\"" : "")}><td class=\"k\">{E(When(e.Epoch))}</td>{(joint ? $"<td>{E(Device(e.Ref.Device))}</td>" : "")}"
                + $"<td>{E(CoeKinds.LaneText(e.Lane))}</td><td>{E(CoeKinds.KindText(e.Lane, e.Kind))}</td>{Record(e.Ref, true)}<td>{E(with)}</td>"
                + $"<td>{E(e.Text != "" ? e.Text : e.Label)}</td><td>{E(string.Join(" · ", notes))}</td></tr>");
        }
        rep.WriteLine("</table>");

        if (undated.Count > 0)
        {
            rep.WriteLine(I($"<h2>Records with no date that name the anchor element ({undated.Count + g.Element!.UndatedLeft})</h2>"));
            rep.WriteLine($"<table><tr>{(joint ? "<th>Device</th>" : "")}<th>Record</th><th>Content</th></tr>");
            foreach (var u in undated)
                rep.WriteLine($"<tr>{(joint ? $"<td>{E(Device(u.Ref.Device))}</td>" : "")}{Record(u.Ref, true)}<td>{E(u.Label)}</td></tr>");
            rep.WriteLine("</table>");
            if (g.Element.UndatedLeft > 0) rep.WriteLine(I($"<div class=\"src\">The first {undated.Count} are listed; {g.Element.UndatedLeft} more were left out.</div>"));
        }

        rep.WriteLine(I($"<h2>Links ({links.Count})</h2>"));
        if (links.Count > 0)
        {
            rep.WriteLine("<table><tr><th>From</th><th>To</th><th>Rule</th><th>Why</th></tr>");
            foreach (var l in links)
                rep.WriteLine($"<tr><td class=\"k\">{Cite(l.From)}</td><td class=\"k\">{Cite(l.To)}</td><td>{E(l.Rule)}</td><td>{E(l.Explanation)}</td></tr>");
            rep.WriteLine("</table>");
        }

        rep.WriteLine(I($"<h2>Records left out by the examiner ({p.Exclusions.Count})</h2>"));
        if (p.Exclusions.Count > 0)
        {
            rep.WriteLine($"<table><tr>{(joint ? "<th>Device</th>" : "")}<th>Record</th><th>Reason</th></tr>");
            foreach (var x in p.Exclusions)
                rep.WriteLine($"<tr>{(joint ? $"<td>{E(Device(x.Device))}</td>" : "")}{Record(new CoeRef(x.Device, x.TableName, x.RowId, null), false)}<td>{E(x.Reason)}</td></tr>");
            rep.WriteLine("</table>");
        }

        rep.WriteLine(I($"<h2>Versions gone through ({p.Versions.Count})</h2>"));
        rep.WriteLine("<table><tr><th>Version</th><th>Author</th><th>Change</th><th>Asked of the AI</th><th>Date</th></tr>");
        foreach (var n in p.Versions)
            rep.WriteLine($"<tr><td class=\"k\">{E(n.Name)}</td><td>{E(n.Version.Origin)}</td><td>{E(n.Version.Change)}</td><td>{E(n.Version.Request)}</td>"
                + $"<td class=\"k\">{E(ValueFormatter.ShowTime(n.Version.At))}</td></tr>");
        rep.WriteLine("</table>");
        rep.Complete();
    }
}
