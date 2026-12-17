using System.Globalization;
using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>A COE anchored on a place (the records with a position within a radius) or on an app (the records of its own
/// artifacts and those that name it), alone, together or limited to a period: the records found are the anchors, each with
/// its own window, as for an element.</summary>
public sealed class CoeAnchorsTests : IDisposable
{
    readonly CoeCase _c = new();
    public void Dispose() => _c.Dispose();
    const long T0 = CoeCase.T0;
    // the first GPS point of the fixture; the second is about 118 m from it
    const double Lat = 45.4642;
    const double Lon = 9.19;

    static CoeFocus On(long around, params CoeAnchor[] anchors) => new(anchors, around, around);
    static CoeAnchor Period(long from, long to) => CoeAnchorMatch.OfPeriod(from, to, "the period");
    static (string, long) R(CoeEvent e) => (e.Ref.TableName, e.Ref.RowId);
    static string Typed(string separator) => string.Create(CultureInfo.InvariantCulture, $"{Lat}{separator}{Lon}");

    /// <summary>A device whose logs name fourteen packages: one of Telegram's, thirteen with "google" in the name.</summary>
    string Packages()
    {
        var rep = Path.Combine(_c.Root, "ALEAPP_Reports_packages");
        Directory.CreateDirectory(rep);
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), """
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/t.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": { "System & Logs": [
            { "artifact_key": "get_use", "name": "App Usage", "tablename": "get_use", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "package": "Package"}, "record_count": 14,
              "object_columns": [{"name": "timestamp", "type": "datetime"}] }] } }
        """);
        using var con = new SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec($"""
            CREATE TABLE get_use (timestamp INTEGER, package TEXT);
            INSERT INTO get_use VALUES ({T0},'org.telegram.messenger');
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 13)
            INSERT INTO get_use SELECT {T0} + i, 'com.google.tool' || i FROM n;
            """);
        return rep;
    }

    [Fact]
    public void A_place_anchors_the_records_with_a_position_within_its_radius()
    {
        using var s = CaseSession.Open(_c.Report);
        var near = CoeAnchorMatch.OfPlace(Lat, Lon, 50);
        Assert.Equal(new long[] { 1 }, Assert.Single(CoeAnchorMatch.Rows(s, near, 0)).Value);
        Assert.Equal(new long[] { 1, 2 }, CoeAnchorMatch.Rows(s, CoeAnchorMatch.OfPlace(Lat, Lon, 200), 0)["get_gps"].Order());
        var g = CoeCollector.Collect([s], On(60, near));
        Assert.Equal(new CoeSegment(T0 - 90, T0 + 30), Assert.Single(g.Segments));
        Assert.Null(g.Period);
        Assert.Equal(("get_gps", 1L), R(Assert.Single(g.Events, e => e.IsAnchor)));
        Assert.Contains(g.Events, e => !e.IsAnchor && e.Lane == CoeLane.Communications);   // what the device did there, in the window
        Assert.Equal((1, 0, 0), (g.Element!.Dated, g.Element.DatedLeft, g.Element.Undated.Count));
        // the wider place is seen twice, ten minutes apart: a window around each
        Assert.Equal(new[] { new CoeSegment(T0 - 90, T0 + 30), new CoeSegment(T0 + 540, T0 + 660) },
            CoeCollector.Collect([s], On(60, CoeAnchorMatch.OfPlace(Lat, Lon, 200))).Segments);
    }

    [Fact]
    public void An_app_anchors_its_own_records_and_those_that_name_it()
    {
        using var s = CaseSession.Open(_c.Report);
        var a = CoeAnchorMatch.OfApp([s], "WhatsApp");
        Assert.Equal((CoeAnchorKind.App, "WhatsApp"), (a.Kind, a.Shown));
        Assert.Equal(new[] { "n:WhatsApp", "p:com.whatsapp" }, a.Keys);
        var rows = CoeAnchorMatch.Rows(s, a, 0);
        Assert.Equal(new[] { "get_chat", "get_logcat", "get_notif" }, rows.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, rows["get_chat"].Order());   // its messages: the artifact is the app's by its name
        Assert.Equal(new long[] { 3 }, rows["get_logcat"]);                         // the one log line whose package it is
        // the package finds the same records as the name
        var byPackage = CoeAnchorMatch.Rows(s, CoeAnchorMatch.OfApp([s], "com.whatsapp"), 0);
        Assert.Equal(rows.Keys.Order(StringComparer.Ordinal), byPackage.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(6, byPackage["get_chat"].Count);
        var g = CoeCollector.Collect([s], On(60, a));
        Assert.Equal(8, g.Element!.Dated);
        Assert.Equal(new[] { new CoeSegment(T0 - 160, T0 + 90), new CoeSegment(T0 + 19940, T0 + 20080) }, g.Segments);
    }

    [Fact]
    public void An_app_is_found_by_a_word_of_its_package_unless_too_many_hold_it()
    {
        using var s = CaseSession.Open(Packages());
        Assert.Equal(new[] { "n:telegram", "p:org.telegram.messenger" }, CoeAnchorMatch.OfApp([s], "telegram").Keys);
        var many = Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfApp([s], "google"));
        Assert.Contains("13", many.Message);
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfApp([s], "ab"));
        // an app no record of the device names: a COE on it is refused with the reason
        var none = Assert.Throws<InvalidDataException>(() => CoeCollector.AnchorSpan([s], On(60, CoeAnchorMatch.OfApp([s], "Signal"))));
        Assert.Equal(Loc.T("No record found for {0}.", "Signal"), none.Message);
    }

    [Fact]
    public void A_period_keeps_the_records_of_the_anchor_dated_in_it()
    {
        using var s = CaseSession.Open(_c.Report);
        var app = CoeAnchorMatch.OfApp([s], "WhatsApp");
        var focus = On(60, app, Period(T0 - 100, T0 + 100));
        Assert.Equal(new CoeSegment(T0 - 100, T0 + 30), CoeCollector.AnchorSpan([s], focus));
        var g = CoeCollector.Collect([s], focus);
        Assert.Equal(new CoeSegment(T0 - 160, T0 + 90), Assert.Single(g.Segments));
        Assert.Null(g.Period);   // the records are the anchors, not the period
        Assert.Equal((5, 0, 0), (g.Element!.Dated, g.Element.DatedLeft, g.Element.Undated.Count));   // the three later messages are neither
        Assert.Equal(new[] { ("get_notif", 1L), ("get_logcat", 3L), ("get_chat", 1L), ("get_chat", 2L), ("get_chat", 3L) },
            g.Events.Where(e => e.IsAnchor).Select(R));
        // a period the app has no record in: refused, saying how many it has outside
        var e = Assert.Throws<InvalidDataException>(() => CoeCollector.AnchorSpan([s], On(60, app, Period(T0 + 1000, T0 + 2000))));
        Assert.Equal(Loc.T("The records found for {0} have no time in the period: {1} are dated outside it.", "WhatsApp", 8), e.Message);
    }

    [Fact]
    public void Anchors_together_keep_the_records_all_of_them_find()
    {
        using var s = CaseSession.Open(_c.Report);
        var (place, app) = (CoeAnchorMatch.OfPlace(Lat, Lon, 50), CoeAnchorMatch.OfApp([s], "WhatsApp"));
        // no record is both at the place and the app's
        var e = Assert.Throws<InvalidDataException>(() => CoeCollector.AnchorSpan([s], On(60, place, app)));
        Assert.Equal(Loc.T("No record found for {0}.", place.Shown + "; WhatsApp"), e.Message);
        // an element and an app: the app's records that name the element
        var g = CoeCollector.Collect([s], On(60, app, CoeAnchorMatch.OfElement("Anna")));
        Assert.Equal(("get_notif", 1L), R(Assert.Single(g.Events, x => x.IsAnchor)));
        Assert.Equal(6, CoeAnchorMatch.Rows(s, app, 0)["get_chat"].Count);   // the rows kept for a reload are not cut by the other anchor
        // two periods, or a period with a record, are not a COE
        Assert.Throws<NotSupportedException>(() => CoeCollector.AnchorSpan([s], On(60, app, Period(T0, T0 + 1), Period(T0, T0 + 2))));
        Assert.Throws<NotSupportedException>(() => CoeCollector.AnchorSpan([s], On(60, Period(T0, T0 + 1),
            new CoeAnchor(CoeAnchorKind.Record, ["0", "get_calls", "1"], "", "user"))));
    }

    [Fact]
    public void The_element_field_reads_an_app_a_place_or_a_text()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(CoeAnchorKind.App, CoeAnchorMatch.OfTyped([s], " app:WhatsApp ").Kind);
        var p = CoeAnchorMatch.OfTyped([s], Typed(", "));
        Assert.Equal((CoeAnchorKind.Place, (Lat, Lon, CoeAnchorMatch.PlaceMeters)), (p.Kind, CoeAnchorMatch.PlaceOf(p)));
        Assert.Equal(250, CoeAnchorMatch.PlaceOf(CoeAnchorMatch.OfTyped([s], Typed("; ") + " 250 m")).Meters);
        Assert.Equal(CoeAnchorKind.Term, CoeAnchorMatch.OfTyped([s], "\"" + Typed(", ") + "\"").Kind);   // quoted: a text
        Assert.Equal(CoeAnchorKind.Term, CoeAnchorMatch.OfTyped([s], "IMG_7.jpg").Kind);
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfTyped([s], "app:ab"));
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfPlace(95, Lon));
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfPlace(Lat, Lon, 0));
    }

    [Fact]
    public void The_text_for_the_AI_says_what_a_place_or_an_app_anchor_is()
    {
        using var s = CaseSession.Open(_c.Report);
        string Text(params CoeAnchor[] anchors) =>
            CoeReview.Serialize(CoeCollector.Collect([s], On(60, anchors)), [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc).Text;
        var place = Text(CoeAnchorMatch.OfPlace(Lat, Lon, 50));
        Assert.Contains("\nAnchor element: a place: the records with a position within 50 m of ", place);
        Assert.Contains(" · 1 dated records match it: the ★ ANCHOR events", place);
        Assert.Contains(" · no undated record matches it\n", place);
        var app = Text(CoeAnchorMatch.OfApp([s], "WhatsApp"), Period(T0 - 100, T0 + 100));
        Assert.Contains("\nAnchor element: an app (WhatsApp): the records of its own artifacts and those that name it by package (com.whatsapp)"
            + ", dated in the period ", app);
        Assert.Contains(" · 5 dated records match it", app);
        Assert.DoesNotContain("Anchor time:", app);
        Assert.Contains("Tell the story of the element", AiText.CoeDescribe(app, "English"));
        Assert.Contains("give its story", AiText.CoeAsk(place, "who was there?", "English"));
    }

    [Fact]
    public void An_instant_window_is_refused_unless_the_anchor_is_a_period_alone()
    {
        var store = new CoeStore(Path.Combine(_c.Root, "_reader_coe.db"));
        var period = Period(T0 - 100, T0 + 100);
        var (p, _) = store.CreateCoe("P", ["0"], On(60, period), "UTC");
        Assert.True(new CoeDocument(store, p).SetWindow(0, 0));   // a period is a span: 0/0 is the period itself
        var app = new CoeAnchor(CoeAnchorKind.App, ["n:WhatsApp", "p:com.whatsapp"], "WhatsApp", "user");
        var (a, _) = store.CreateCoe("A", ["0"], On(60, app, period), "UTC");
        var both = new CoeDocument(store, a);
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => both.SetWindow(0, 0));   // each record found is an instant
        Assert.Equal(Loc.T("An instant needs a window: at least 1 minute before or after."), e.Message);
        Assert.Single(both.Versions);
    }
}
