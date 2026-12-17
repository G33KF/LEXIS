using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>A COE anchored on an element (a text, a number, an account) or on a file: the records that name it are the
/// anchors, each with its own window; those with no time are listed, never drawn.</summary>
public sealed class CoeElementTests : IDisposable
{
    readonly CoeCase _c = new();
    public void Dispose() => _c.Dispose();
    const long T0 = CoeCase.T0, Day = 86400;

    static CoeFocus On(CoeAnchor a, long around = 60) => new([a], around, around);
    static (string, long) R(CoeEvent e) => (e.Ref.TableName, e.Ref.RowId);
    static (string, long) U(CoeUndated u) => (u.Ref.TableName, u.Ref.RowId);

    string Report(string name, string artifacts, FormattableString sql)
    {
        var rep = Path.Combine(_c.Root, "ALEAPP_Reports_" + name);
        Directory.CreateDirectory(rep);
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), """
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/t.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": { "Files": [
        """ + artifacts + "] } }");
        using var con = new SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec(FormattableString.Invariant(sql));
        return rep;
    }

    /// <summary>A device on which one photo leaves a trail: created, shared, trashed three days later; a longer name that
    /// holds its name; a thumbnail and two notes with no time; a file written near it and one far from it.</summary>
    string Trail() => Report("trail", """
        { "artifact_key": "get_files", "name": "File System", "tablename": "get_files", "module": "coe",
          "column_map": {"modified": "Modified", "path": "Path"}, "record_count": 5,
          "object_columns": [{"name": "modified", "type": "datetime"}] },
        { "artifact_key": "get_share", "name": "Share Targets", "tablename": "get_share", "module": "coe",
          "column_map": {"timestamp": "Timestamp", "target": "Target", "file": "File"}, "record_count": 1,
          "object_columns": [{"name": "timestamp", "type": "datetime"}] },
        { "artifact_key": "get_thumbs", "name": "Thumbnails", "tablename": "get_thumbs", "module": "coe",
          "column_map": {"path": "Path"}, "record_count": 2 },
        { "artifact_key": "get_notes", "name": "Notes", "tablename": "get_notes", "module": "coe",
          "column_map": {"timestamp": "Timestamp", "text": "Text"}, "record_count": 2,
          "object_columns": [{"name": "timestamp", "type": "datetime"}] }
        """, $"""
        CREATE TABLE get_files (modified INTEGER, path TEXT);
        INSERT INTO get_files VALUES ({T0},'/sdcard/DCIM/IMG_7.jpg');
        INSERT INTO get_files VALUES ({T0 + 3 * Day},'/sdcard/.trash/.trashed-IMG_7.jpg');
        INSERT INTO get_files VALUES ({T0 + 50},'/sdcard/DCIM/2IMG_7.jpg');
        INSERT INTO get_files VALUES ({T0 + 20},'/sdcard/x.txt');
        INSERT INTO get_files VALUES ({T0 + 40 * Day},'/sdcard/far.txt');
        CREATE TABLE get_share (timestamp INTEGER, target TEXT, file TEXT);
        INSERT INTO get_share VALUES ({T0 + 120},'com.whatsapp','IMG_7.jpg');
        CREATE TABLE get_thumbs (path TEXT);
        INSERT INTO get_thumbs VALUES ('/sdcard/DCIM/IMG_7.jpg');
        INSERT INTO get_thumbs VALUES ('/sdcard/DCIM/other.jpg');
        CREATE TABLE get_notes (timestamp INTEGER, text TEXT);
        INSERT INTO get_notes VALUES (NULL,'sent IMG_7.jpg to Anna');
        INSERT INTO get_notes VALUES (0,'IMG_7.jpg again');
        """);

    /// <summary>A log that names one element five times more than a COE takes, ten seconds apart.</summary>
    string Many() => Report("many", """
        { "artifact_key": "get_log", "name": "Radio Log", "tablename": "get_log", "module": "coe",
          "column_map": {"timestamp": "Timestamp", "line": "Line"}, "record_count": 2005,
          "object_columns": [{"name": "timestamp", "type": "datetime"}] }
        """, $"""
        CREATE TABLE get_log (timestamp INTEGER, line TEXT);
        WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < {CoeAnchorMatch.DatedCap + 4})
        INSERT INTO get_log SELECT {T0} + i * 10, 'beacon-xyz seen' FROM n;
        """);

    /// <summary>Task 112: 2,500 notes naming one word, an hour apart: in the whole extraction they are read in two parts
    /// (2,000 then 500), each a version; with a period, the earliest in it as before.</summary>
    string ZebraNotes() => Report("zebra", """
        { "artifact_key": "get_notes", "name": "Notes", "tablename": "get_notes", "module": "coe",
          "column_map": {"timestamp": "Timestamp", "text": "Text"}, "record_count": 2500,
          "object_columns": [{"name": "timestamp", "type": "datetime"}] }
        """, $"""
        CREATE TABLE get_notes (timestamp INTEGER, text TEXT);
        WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 2499)
        INSERT INTO get_notes SELECT {T0} + i * 3600, 'meet zebra' FROM n;
        """);

    [Fact]
    public void An_element_beyond_the_cap_is_read_a_part_at_a_time()
    {
        using var s = CaseSession.Open(ZebraNotes());
        var focus = On(CoeAnchorMatch.OfElement("zebra"));
        var first = CoeCollector.Collect([s], focus).Element!;
        Assert.Equal((0, 2, 2000, 500), (first.Part, first.Parts, first.Dated, first.DatedLeft));
        var second = CoeCollector.Collect([s], focus with { Part = 1 }).Element!;
        Assert.Equal((1, 2, 500, 2000), (second.Part, second.Parts, second.Dated, second.DatedLeft));
        Assert.Contains(" → ", second.PartLabel);
        // one past the last is read as the last
        Assert.Equal(1, CoeCollector.Collect([s], focus with { Part = 9 }).Element!.Part);
        // with a period: the earliest records in it, as before, one part
        var within = CoeCollector.Collect([s], focus with { Anchors = [.. focus.Anchors,
            new CoeAnchor(CoeAnchorKind.Period, [$"{T0}", $"{T0 + 3000 * 3600L}"], "", "user")] }).Element!;
        Assert.Equal((1, 2000), (within.Parts, within.Dated));
    }

    [Fact]
    public void Parts_by_month_follow_the_calendar_and_divide_a_month_beyond_the_cap()
    {
        var utc = TimeZoneInfo.Utc;
        var jan1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        // January: 2,500 records a minute apart (beyond the cap); March: 3 (February empty, skipped)
        var times = Enumerable.Range(0, 2500).Select(i => jan1 + i * 60L)
            .Concat(Enumerable.Range(0, 3).Select(i => jan1 + 60 * Day + i)).ToList();
        Assert.Equal(new[] { 2000, 500, 3 }, CoeCollector.Parts(times, t => t, CoePartBy.Month, utc).Select(p => p.Count));
        Assert.Equal(new[] { 2000, 503 }, CoeCollector.Parts(times, t => t, CoePartBy.Records, utc).Select(p => p.Count));
        // weeks start on Monday: Sunday 4 January and Monday 5 January are two parts
        Assert.Equal(2, CoeCollector.Parts(new[] { jan1 + 3 * Day, jan1 + 4 * Day }, t => t, CoePartBy.Week, utc).Count);
        Assert.Empty(CoeCollector.Parts(Array.Empty<long>(), t => t, CoePartBy.Week, utc));
    }

    [Fact]
    public void An_element_anchors_every_record_that_names_it_each_with_its_own_window()
    {
        using var s = CaseSession.Open(Trail());
        var focus = On(CoeAnchorMatch.OfElement("IMG_7.jpg"));
        Assert.Equal(new CoeSegment(T0, T0 + 3 * Day), CoeCollector.AnchorSpan([s], focus));
        Assert.Equal(new CoeSegment(T0 - 60, T0 + 3 * Day + 60), CoeCollector.Window([s], focus));
        var g = CoeCollector.Collect([s], focus);
        // the three times of the first day touch: one window; the fourth, three days later, has its own
        Assert.Equal(new[] { new CoeSegment(T0 - 60, T0 + 180), new CoeSegment(T0 + 3 * Day - 60, T0 + 3 * Day + 60) }, g.Segments);
        Assert.Null(g.Period);
        // x.txt (get_files 4) is near, not the element: tied to nothing of it, left out and counted
        Assert.Equal(new[] { ("get_files", 1L), ("get_files", 3L), ("get_share", 1L), ("get_files", 2L) }, g.Events.Select(R));
        Assert.All(g.Events, e => Assert.True(e.IsAnchor));
        var el = g.Element!;
        Assert.Equal((4, 0, 0, 1), (el.Dated, el.DatedLeft, el.UndatedLeft, el.Unrelated));
        Assert.Equal(new[] { ("get_notes", 1L), ("get_notes", 2L), ("get_thumbs", 1L) }, el.Undated.Select(U));   // a time of 0 is no time
        Assert.Equal("Thumbnails", el.Undated[2].Artifact);
        Assert.Contains("IMG_7.jpg", el.Undated[0].Label);
    }

    /// <summary>A contact (no time) and the messages that name its number: a COE on the contact follows its number and
    /// e-mail address, as a subject, instead of refusing the record for its lack of a time.</summary>
    [Fact]
    public void A_contact_with_no_time_is_followed_by_its_numbers_and_addresses()
    {
        var rep = Report("contact", """
            { "artifact_key": "get_contacts", "name": "Contacts", "tablename": "get_contacts", "module": "coe",
              "column_map": {"name": "Name", "phone": "Phone Number", "mail": "E-mail", "note": "Note"}, "record_count": 1 },
            { "artifact_key": "get_sms", "name": "SMS messages", "tablename": "get_sms", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "address": "Address", "body": "Body"}, "record_count": 2,
              "object_columns": [{"name": "timestamp", "type": "datetime"}] }
            """, $"""
            CREATE TABLE get_contacts (name TEXT, phone TEXT, mail TEXT, note TEXT);
            INSERT INTO get_contacts VALUES ('Test Person','+1 555-010-4477; +15550104477','someone@example.test','12345');
            CREATE TABLE get_sms (timestamp INTEGER, address TEXT, body TEXT);
            INSERT INTO get_sms VALUES ({T0},'+15550104477','hello');
            INSERT INTO get_sms VALUES ({T0 + Day},'+19990001111','other');
            """);
        using var s = CaseSession.Open(rep);
        var record = new CoeFocus([new CoeAnchor(CoeAnchorKind.Record, ["0", "get_contacts", "1"], "Contacts #1", "user")], 60, 60);
        Assert.Throws<CoeCollector.UndatedRecordException>(() => CoeCollector.AnchorSpan([s], record));
        // the same number written twice counts once; a short number in a note is no identifier
        var ids = CoeAnchorMatch.IdentifiersOf(s, "get_contacts", 1);
        Assert.Equal(new[] { "+1 555-010-4477", "someone@example.test" }, ids);
        var g = CoeCollector.Collect([s], On(CoeAnchorMatch.OfSubject(string.Join(", ", ids))));
        Assert.Equal(new[] { ("get_sms", 1L) }, g.Events.Where(e => e.IsAnchor).Select(R));
    }

    [Fact]
    public void A_period_has_no_element()
    {
        using var s = CaseSession.Open(Trail());
        var g = CoeCollector.Collect([s], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [$"{T0}", $"{T0 + 60}"], "", "user")], 0, 0));
        Assert.Null(g.Element);
        Assert.Equal(new CoeSegment(T0, T0 + 60), g.Period);
        Assert.DoesNotContain(g.Events, e => e.IsAnchor);
    }

    [Fact]
    public void A_file_name_is_not_found_inside_a_longer_name()
    {
        using var s = CaseSession.Open(Trail());
        var a = new CoeAnchor(CoeAnchorKind.File, ["n:IMG_7.jpg"], "IMG_7.jpg", "user");
        var rows = CoeAnchorMatch.Rows(s, a, 0);
        Assert.Equal(new[] { "get_files", "get_notes", "get_share", "get_thumbs" }, rows.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new long[] { 1, 2 }, rows["get_files"].Order());   // 2IMG_7.jpg is another file
        Assert.Equal(new long[] { 1 }, rows["get_thumbs"]);
        var g = CoeCollector.Collect([s], On(a));
        Assert.Equal(3, g.Element!.Dated);
        Assert.DoesNotContain(g.Events, e => R(e) == ("get_files", 3L));   // 2IMG_7.jpg is not the file: left out
        Assert.True(g.Element.Unrelated > 0);
    }

    [Theory]
    [InlineData("/sdcard/DCIM/IMG_7.jpg", true)]
    [InlineData("/sdcard/.trash/.trashed-IMG_7.jpg", true)]
    [InlineData("img_7.JPG", true)]
    [InlineData("IMG_7.jpg2 and IMG_7.jpg", true)]
    [InlineData("/sdcard/DCIM/2IMG_7.jpg", false)]
    [InlineData("IMG_7.jpgx", false)]
    [InlineData("", false)]
    public void Whole_finds_a_name_that_is_not_part_of_a_longer_one(string text, bool found) =>
        Assert.Equal(found, CoeAnchorMatch.Whole(text, "IMG_7.jpg"));

    [Fact]
    public void ElementQuery_makes_one_phrase_keeps_operators_and_searches_a_number_by_its_tail_too()
    {
        Assert.Equal("IMG_7.jpg", CoeAnchorMatch.ElementQuery(" IMG_7.jpg "));
        Assert.Equal("\"mario rossi\"", CoeAnchorMatch.ElementQuery("mario rossi"));
        Assert.Equal("\"a b\" | c", CoeAnchorMatch.ElementQuery("\"a b\" | c"));
        Assert.Equal("anna | mario", CoeAnchorMatch.ElementQuery("anna | mario"));
        Assert.Equal("/ab+c/", CoeAnchorMatch.ElementQuery("/ab+c/"));
        Assert.Equal("report -draft", CoeAnchorMatch.ElementQuery("report -draft"));
        var number = "+39" + "333" + "1234567";   // built here, as every number of these tests
        Assert.Equal($"\"{number}\" | {number[^9..]}", CoeAnchorMatch.ElementQuery(number));
        Assert.Equal("331234567", CoeAnchorMatch.ElementQuery("331234567"));   // its own tail: one search
        foreach (var day in new[] { "2026-06-21", "21/06/2026", "21.06.2026" })   // a date is not a number: never by its digits
            Assert.DoesNotContain(" | ", CoeAnchorMatch.ElementQuery(day));
    }

    [Fact]
    public void A_value_taken_from_a_cell_is_searched_as_it_is_never_as_operators()
    {
        Assert.Equal("\"-12.5\"", CoeAnchorMatch.ElementQuery("-12.5", literal: true));
        Assert.Equal("\"anna | mario\"", CoeAnchorMatch.ElementQuery("anna | mario", literal: true));
        Assert.Equal("\"/ab+c/\"", CoeAnchorMatch.ElementQuery("/ab+c/", literal: true));
        Assert.Equal("\"said hello\"", CoeAnchorMatch.ElementQuery("x \"said hello\" y", literal: true));   // no quote in a phrase: its longest piece
        var a = CoeAnchorMatch.OfElement("-abc", literal: true);
        Assert.Equal(("-abc", "\"-abc\""), (a.Shown, Assert.Single(a.Keys)));
    }

    [Fact]
    public void OfElement_refuses_what_is_too_short_or_only_excludes()
    {
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfElement(" ab "));
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfElement("-abc"));
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfElement("anna | b"));   // b is in every other record
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfElement("a\"b", literal: true));
        Assert.Equal("\"ab\" mario", Assert.Single(CoeAnchorMatch.OfElement("\"ab\" mario").Keys));   // mario narrows it
        var a = CoeAnchorMatch.OfElement(" mario rossi ");
        Assert.Equal((CoeAnchorKind.Term, "mario rossi", "\"mario rossi\""), (a.Kind, a.Shown, Assert.Single(a.Keys)));
    }

    [Fact]
    public void OfSubject_takes_its_identifiers_separated_by_commas_and_refuses_too_short_ones()
    {
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfSubject(" , "));
        Assert.Throws<ArgumentException>(() => CoeAnchorMatch.OfSubject("331111111, ab"));
        var s = CoeAnchorMatch.OfTyped([], "subject: 331111111; mario@example.com, MARIO@example.com");
        Assert.Equal(CoeAnchorKind.Subject, s.Kind);
        Assert.Equal(new[] { "331111111", "mario@example.com" }, s.Keys);
        Assert.Equal("331111111, mario@example.com", s.Shown);
    }

    [Fact]
    public void A_subject_is_followed_by_its_identifiers_on_every_device_and_its_own_device_is_kept_whole()
    {
        using var a = CaseSession.Open(_c.Report);
        using var b = CaseSession.Open(CoeCollectorTests.Peer(_c.Root));
        var g = CoeCollector.Collect([a, b], On(CoeAnchorMatch.OfSubject("331111111, mario@example.com"), 300));
        Assert.Equal(new[] { ("get_chat", 1L), ("get_chat", 2L), ("get_calls", 1L) },
            g.Events.Where(e => e.IsAnchor).Select(R));                                 // the records on A that name its number
        Assert.All(g.Events.Where(e => e.IsAnchor), e => Assert.Equal(0, e.Ref.Device));
        var el = g.Element!;
        Assert.Equal(new[] { 1 }, el.SubjectDevices);                                    // B's account is the subject's number
        Assert.Equal(new[] { ("get_calls", 1L), ("get_calls", 2L) },
            g.Events.Where(e => e.Ref.Device == 1).Select(R));                           // what the subject did meanwhile
        Assert.All(g.Events.Where(e => e.Ref.Device == 1), e => Assert.False(e.IsAnchor));
        Assert.Contains(el.Undated, u => u.Ref is { Device: 1, TableName: "get_accounts", RowId: 1 });   // written with spaces there
        // another party on a phone not the subject's: left out by default (option B, Task 96), kept by the weakest tie when asked
        Assert.DoesNotContain(g.Events, e => e.Ref is { Device: 0, TableName: "get_chat", RowId: 3 });
        var wide = CoeCollector.Collect([a, b], On(CoeAnchorMatch.OfSubject("331111111, mario@example.com"), 300), sameAppOtherParties: true);
        var other = Assert.Single(wide.Events, e => e.Ref is { Device: 0, TableName: "get_chat", RowId: 3 });
        Assert.Equal((false, CoeTie.App), (other.IsAnchor, other.Tie));
        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc).Text;
        Assert.Contains("a subject (a person), by the identifiers the examiner gave (331111111, mario@example.com)", text);
        Assert.Contains("The subject's own device (one of the identifiers is its account or SIM line): Phone B", text);
    }

    [Fact]
    public void Two_subjects_are_followed_together_the_records_of_either()
    {
        var two = CoeAnchorMatch.OfTypedAll([], "subject: 331111111; subject: mario@example.com, x@example.org");
        Assert.Equal(new[] { "331111111", "mario@example.com, x@example.org" }, two.Select(a => a.Shown));
        Assert.Single(CoeAnchorMatch.OfTypedAll([], "subject: 331111111; mario@example.com"));   // one person, two identifiers
        using var a = CaseSession.Open(_c.Report);
        using var b = CaseSession.Open(CoeCollectorTests.Peer(_c.Root));
        var one = CoeCollector.Collect([a, b], On(CoeAnchorMatch.OfSubject("331111111, mario@example.com"), 300));
        var both = CoeCollector.Collect([a, b], new CoeFocus([CoeAnchorMatch.OfSubject("331111111"), CoeAnchorMatch.OfSubject("mario@example.com")], 300, 300));
        Assert.Equal(one.Events.Where(e => e.IsAnchor).Select(R), both.Events.Where(e => e.IsAnchor).Select(R));
        Assert.Equal(one.Element!.SubjectDevices, both.Element!.SubjectDevices);
    }

    [Fact]
    public void An_element_with_no_dated_record_is_refused_with_the_reason()
    {
        using var s = CaseSession.Open(Trail());
        var none = Assert.Throws<InvalidDataException>(() => CoeCollector.Collect([s], On(CoeAnchorMatch.OfElement("nowhere.bin"))));
        Assert.Contains("nowhere.bin", none.Message);
        var undated = Assert.Throws<InvalidDataException>(() => CoeCollector.AnchorSpan([s], On(CoeAnchorMatch.OfElement("other.jpg"))));
        Assert.Contains("other.jpg", undated.Message);
        Assert.NotEqual(none.Message.Replace("nowhere.bin", ""), undated.Message.Replace("other.jpg", ""));
    }

    [Fact]
    public void Beyond_the_cap_the_earliest_dated_records_are_kept_and_the_rest_counted()
    {
        using var s = CaseSession.Open(Many());
        var g = CoeCollector.Collect([s], On(CoeAnchorMatch.OfElement("beacon-xyz"), around: 2));
        const int cap = CoeAnchorMatch.DatedCap;
        Assert.Equal((cap, 5), (g.Element!.Dated, g.Element.DatedLeft));
        Assert.Equal(cap, g.Segments.Count);   // ten seconds apart, two around each: no window touches the next
        Assert.Equal(new CoeSegment(T0 - 2, T0 + 2), g.Segments[0]);
        Assert.Equal(T0 + (cap - 1) * 10 + 2, g.Segments[^1].To);
        Assert.Equal(cap, g.Events.Count);     // the anchors are never cut by a lane's cap; the five left out are in no window
        Assert.All(g.Events, e => Assert.True(e.IsAnchor));
        Assert.False(g.Truncated);
        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc).Text;
        // in the whole extraction the rest is the next part (Task 112), read in its own version
        Assert.Equal((0, 2), (g.Element.Part, g.Element.Parts));
        Assert.Contains($"\nPART 1 OF 2 ({g.Element.PartLabel}): the other parts hold 5 more dated records that name it, read in their own versions.", text);
        Assert.Contains($"; … and {cap - 20} more, the last ending ", text);
        Assert.Equal(cap, new CoeViewport(g.Segments).InView(g.Events).Count());
    }

    [Fact]
    public void A_file_is_followed_by_its_names_its_copies_and_every_reference_to_them()
    {
        using var s = CaseSession.Open(_c.Report);
        MediaRef file;
        using (var con = s.OpenDb()) file = new MediaResolver(s).Get(con, "ref3")!;
        var a = CoeAnchorMatch.OfFile([s], 0, file);
        // a.jpg in the gallery, the same file in a chat (ref1), and b.jpg with the same bytes (ref2)
        Assert.Equal((CoeAnchorKind.File, "a.jpg"), (a.Kind, a.Shown));
        Assert.Equal(new[] { "n:a.jpg", "n:b.jpg", "r:0:ref3", "r:0:ref1", "r:0:ref2" }, a.Keys);
        var g = CoeCollector.Collect([s], On(a));
        Assert.Equal(new CoeSegment(T0 - 60, T0 + 66), Assert.Single(g.Segments));
        Assert.Null(g.Period);
        Assert.Equal(new[] { ("get_chat", 2L), ("get_gallery", 1L), ("get_gallery", 2L) }, g.Events.Where(e => e.IsAnchor).Select(R));
        Assert.Equal((3, 0, 0, 0), (g.Element!.Dated, g.Element.DatedLeft, g.Element.Undated.Count, g.Element.UndatedLeft));
        // its origin first (the chosen file), then its copy with the same bytes under where it went
        var origin = g.Element.Origin;
        Assert.Equal((CoeProvenance.OriginSection, "a.jpg", true), (origin[0].Section, origin[0].Text, origin[0].IsHeading));
        Assert.Contains(origin, f => f.Section == CoeProvenance.OriginSection && f.Text.StartsWith("Saved in: ", StringComparison.Ordinal));
        Assert.Contains(origin, f => f.IsHeading && f.Section == CoeProvenance.WentSection && f.Text.EndsWith("b.jpg", StringComparison.Ordinal));
        var summary = CoeSynopsis.Build(g, null, _ => true, TimeZoneInfo.Utc);
        Assert.Equal(CoeProvenance.OriginSection, summary[1].Text);   // right under the title
        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc).Text;
        Assert.Contains("\nAnchor element: a file, followed by its names (a.jpg, b.jpg) and by the media references of its copies · 3 dated records", text);
        Assert.DoesNotContain("UNDATED RECORDS (", text);
        // the AI reads the file's origin too: where it is saved, under the anchor line and before the events
        var at = text.IndexOf("\nFILE ORIGIN (", StringComparison.Ordinal);
        Assert.True(at > 0 && at < text.IndexOf("EVENTS (", StringComparison.Ordinal));
        Assert.Contains("\n## " + CoeProvenance.OriginSection + ": a.jpg\n- " + CoeProvenance.OriginSection + ": Saved in: ", text);
    }

    [Fact]
    public void An_element_is_followed_on_every_device()
    {
        using var a = CaseSession.Open(Trail());
        using var b = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([a, b], On(CoeAnchorMatch.OfElement("com.whatsapp")));
        Assert.Equal(new[] { 0, 1 }, g.Devices);
        Assert.Equal(new[] { (1, "get_notif", 1L), (1, "get_logcat", 3L), (0, "get_share", 1L) },
            g.Events.Where(e => e.IsAnchor).Select(e => (e.Ref.Device, e.Ref.TableName, e.Ref.RowId)));
        Assert.Equal(new[] { new CoeSegment(T0 - 160, T0 - 25), new CoeSegment(T0 + 60, T0 + 180) }, g.Segments);
        Assert.Equal(3, g.Element!.Dated);
    }

    [Fact]
    public void The_text_for_the_AI_names_the_element_lists_the_undated_records_and_asks_for_its_story()
    {
        using var s = CaseSession.Open(Trail());
        var g = CoeCollector.Collect([s], On(CoeAnchorMatch.OfElement("IMG_7.jpg")));
        var sent = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc);
        const string line = "\nAnchor element: searched as IMG_7.jpg · 4 dated records name it";
        Assert.Contains(line, sent.Text);
        Assert.Contains(" · 3 undated records name it", sent.Text);
        Assert.DoesNotContain("Anchor time:", sent.Text);
        Assert.Contains("\nUNDATED RECORDS (3 records", sent.Text);
        var note = new CoeRef(0, "get_notes", 1, null);
        Assert.Contains("\n" + CoeReview.KeyOf(note) + " source: Notes · ", sent.Text);
        Assert.Equal(note, sent.Keys[CoeReview.KeyOf(note)]);   // an undated record can be cited as a source
        Assert.Equal(4, sent.Anchors.Count);

        var review = AiText.CoeDescribe(sent.Text, "English");
        Assert.Contains("Tell the story of the element", review);
        Assert.Contains("give its story", AiText.CoeAsk(sent.Text, "where was it stored?", "English"));
        var head = sent.Text[..sent.Text.IndexOf("EVENTS (", StringComparison.Ordinal)];
        var parts = CoeReview.Parts(sent.Text, head.Length + 400);
        Assert.True(parts.Count > 1);
        Assert.All(parts, p => Assert.Contains(line, p));   // every part says what the chain is anchored on
        Assert.Contains("Tell the story of the element", AiText.CoeContinue(AiText.CoeDescribe(parts[0], "English"), "so far", parts[1]));

        using var c = CaseSession.Open(_c.Report);
        var period = CoeCollector.Collect([c], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [$"{T0}", $"{T0 + 60}"], "", "user")], 0, 0));
        var plain = CoeReview.Serialize(period, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc).Text;
        Assert.DoesNotContain("story of the element", AiText.CoeDescribe(plain, "English"));
        Assert.DoesNotContain("give its story", AiText.CoeAsk(plain, "who wrote first?", "English"));
    }
}
