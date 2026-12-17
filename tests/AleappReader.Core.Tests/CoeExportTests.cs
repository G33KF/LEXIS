using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeExportTests : IDisposable
{
    readonly CoeCase _c = new();
    public void Dispose() => _c.Dispose();

    [Fact]
    public void The_page_holds_the_accounts_the_events_with_their_keys_the_links_the_exclusions_and_the_versions()
    {
        const long T0 = CoeCase.T0;
        using var s = CaseSession.Open(_c.Report);
        var store = new CoeStore(Path.Combine(_c.Root, "_reader_coe.db"));
        var focus = new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [(T0 - 3600).ToString(), (T0 + 3600).ToString()], "the morning <1>", "user")], 0, 0);
        var doc = new CoeDocument(store, store.CreateCoe("Case <A>", ["0"], focus, "UTC").CoeId);
        Assert.True(doc.Exclude(new CoeRef(0, "get_calls", 1, "timestamp"), "Call Logs #1", "wrong <number>"));
        var aiDb = Path.Combine(_c.Root, "_reader_ai.db");
        var ai = new AiStore(aiDb);
        var provider = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        var review = ai.Save(provider, "m", "COE review", "q", "s",
            "He wrote [get_chat#2] & left; unknown [get_chat#99]\n" + CoeReview.Marker + "\n{}", ["[get_chat#2]"], ["[get_chat#99]"], 0);
        doc.Propose(null, "AI review: no proposal", null, review.Id, aiDb);

        var collected = CoeCollector.Collect([s], doc.Current.Focus);
        var g = collected with { Events = [.. collected.Events.Where(e => !doc.Exclusions.Any(x => x.TableName == e.Ref.TableName && x.RowId == e.Ref.RowId))] };
        var links = CoeLinker.Link(collected, CoeRuleSet.Default, TimeZoneInfo.Utc, doc.Exclusions);
        var dir = Directory.CreateDirectory(Path.Combine(_c.Root, "out")).FullName;
        var path = Path.Combine(dir, "coe.html");
        string Write()
        {
            CoeExport.WriteHtml(path, new CoePage("Case <A>", [("Phone", s)], CoeExport.PathOf(doc), doc.Layout, doc.Exclusions, g, links, TimeZoneInfo.Utc),
                Path.Combine(dir, "coe.png"));
            return File.ReadAllText(path);
        }

        var html = Write();
        Assert.Equal(new[] { "coe.html" }, Directory.GetFiles(dir).Select(Path.GetFileName));   // no temporary file left
        // what the examiner wrote is text, not markup
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);   // the page's encoding: the middle dot too
        Assert.Contains(E("Chain of Events · Case <A>"), html);
        Assert.Contains("the morning &lt;1&gt;", html);
        Assert.DoesNotContain("Case <A>", html);
        Assert.Contains("<img class=\"chain\" src=\"coe.png\"", html);
        // the review: its text without the reorganization, the key of a listed record a link to its row, an unknown one plain
        Assert.Contains($"<h3>{E("v3 · review")}</h3>", html);
        Assert.Contains(E("AI-generated · m · p (local)"), html);
        Assert.Contains("He wrote <a href=\"#k.get_chat.2\">[get_chat#2]</a> &amp; left; unknown [get_chat#99]", html);
        Assert.DoesNotContain(CoeReview.Marker, html);
        Assert.Contains("not among the records sent to it: [get_chat#99]", html);
        // the events: each under its key, with its artifact and row; the excluded call and the technical (Hidden) one are no rows
        Assert.Contains("<td class=\"k\" id=\"k.get_chat.2\">[get_chat#2]<div class=\"src\">WhatsApp - Messages #2</div></td>", html);
        Assert.DoesNotContain("id=\"k.get_calls.1\"", html);
        Assert.DoesNotContain("id=\"k.get_net.1\"", html);
        Assert.Contains("1 technical events (Hidden types) not listed", html);
        // the links between the listed events, the record left out with its reason, the versions gone through
        bool Listed(CoeLink l) => l.From.TableName != "get_net" && l.To.TableName != "get_net";
        var first = links.First(Listed);
        Assert.Contains($"<h2>Links ({links.Count(Listed)})</h2>", html);
        Assert.Contains($"<td class=\"k\"><a href=\"#k.{first.From.TableName}.{first.From.RowId}\">[{first.From.TableName}#{first.From.RowId}]</a></td>", html);
        Assert.Contains("<td class=\"k\">[get_calls#1]<div class=\"src\">Call Logs #1</div></td><td>wrong &lt;number&gt;</td>", html);
        Assert.Contains("<h2>Versions gone through (3)</h2>", html);
        Assert.Contains("<td class=\"k\">v3</td><td>ai</td><td>AI review: no proposal</td>", html);

        // an answer that cites a technical event: the event is listed, so that the citation leads to a row; the answer is shown whole
        var answer = ai.Save(provider, "m", "COE question", "q", "s", "The network moved [get_net#1].", ["[get_net#1]"], [], 0);
        doc.Propose(null, "AI answer", "what about the network?", answer.Id, aiDb);
        html = Write();
        Assert.Contains($"<h3>{E("v4 · question: what about the network?")}</h3>", html);
        Assert.Contains("The network moved <a href=\"#k.get_net.1\">[get_net#1]</a>.", html);
        Assert.Contains("id=\"k.get_net.1\"", html);
        Assert.Contains("technical event, listed because an AI account cites it", html);
        Assert.Contains($"<h3>{E("v3 · review")}</h3>", html);   // the earlier account stays
    }

    [Fact]
    public void The_page_holds_every_view_the_summary_the_lanes_the_story_and_the_graph()
    {
        const long T0 = CoeCase.T0;
        using var s = CaseSession.Open(_c.Report);
        var store = new CoeStore(Path.Combine(_c.Root, "_reader_coe.db"));
        var focus = new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [(T0 - 3600).ToString(), (T0 + 3600).ToString()], "the morning", "user")], 0, 0);
        var doc = new CoeDocument(store, store.CreateCoe("Views", ["0"], focus, "UTC").CoeId);
        var g = CoeCollector.Collect([s], doc.Current.Focus);
        var links = CoeLinker.Link(g, CoeRuleSet.Default, TimeZoneInfo.Utc, doc.Exclusions);
        var story = CoeStoryBuilder.Build(g, links, CoeRuleSet.Default, ["Phone"], TimeZoneInfo.Utc);
        var path = Path.Combine(_c.Root, "views.html");
        CoeExport.WriteHtml(path, new CoePage("Views", [("Phone", s)], CoeExport.PathOf(doc), doc.Layout, doc.Exclusions, g, links, TimeZoneInfo.Utc, story));
        var html = File.ReadAllText(path);
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        var summary = CoeSynopsis.Build(g, story, e => doc.Layout.TierOf(e.Lane, e.Kind) != CoeTier.Hidden, TimeZoneInfo.Utc);
        Assert.Contains("<h2>Summary</h2>", html);
        Assert.Contains(E(summary[0].Text), html);
        Assert.Contains("<h2>Lanes</h2>", html);
        Assert.Contains("The drawing was not laid out on screen at the export", html);   // no picture given
        Assert.Contains("<h2>Story</h2>", html);
        Assert.Contains($"<p>{story.Steps.Count} steps;", html);
        if (story.Steps.Count > 0) Assert.Contains($"Step {story.Steps[0].Number} · {E(story.Steps[0].Rule)}", html);
        var net = CoeNets.Build(g, links, ["Phone"], TimeZoneInfo.Utc);
        Assert.Contains($"<h2>Graph ({net.Nodes.Count} objects)</h2>", html);
        Assert.Contains($"<td>device</td><td>{E(net.Nodes.First(n => n.Kind == "device").Label)}</td>", html);

        // a page written without the Story says so instead of leaving the view out
        CoeExport.WriteHtml(path, new CoePage("Views", [("Phone", s)], CoeExport.PathOf(doc), doc.Layout, doc.Exclusions, g, links, TimeZoneInfo.Utc));
        Assert.Contains("The Story was not built for this version.", File.ReadAllText(path));
    }
}
