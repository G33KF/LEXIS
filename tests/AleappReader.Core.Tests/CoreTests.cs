using System.Security.Cryptography;
using System.Text;

namespace AleappReader.Core.Tests;

[Collection("Display settings")] // some set the display time zone, which the tests of other classes read
public class CoreTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Fact]
    public void Manifest_is_read_generically_from_a_nested_report_folder()
    {
        using var s = CaseSession.Open(_c.Root); // finds ALEAPP_Reports_test/_lava_data.lava
        var m = s.Manifest;
        Assert.Equal(["Contacts", "Locations", "Messages"], m.ByCategory.Select(g => g.Key));
        var chat = m.Artifacts.Single(a => a.Name == "Chat Messages");
        Assert.Equal(["Timestamp", "Thread ID", "Body", "Direction", "From", "Media", "Message ID", "Account ID"], chat.Columns.Select(c => c.Display));
        Assert.True(chat.Column("timestamp")!.IsDateTime);
        Assert.True(chat.Column("Media")!.IsMedia);
        Assert.Equal("thread_id", chat.Conversation!.Discriminator);
        Assert.Equal("Sent", chat.Conversation.SentValue);
        Assert.Equal("ALEAPP", m.ParserInfo["leapp_name"]);
        Assert.Equal("zip", m.Params["type"]);
        Assert.True(s.HasTimeline);
    }

    [Fact]
    public void Query_pages_sorts_and_filters_including_reserved_words_and_datetime_text()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");

        var all = ArtifactQuery.Query(con, chat, new PageRequest(0, 2));
        Assert.Equal(4, all.Total);
        Assert.Equal(2, all.Rows.Count);

        var sorted = ArtifactQuery.Query(con, chat, new PageRequest(SortColumn: "from", Descending: true));
        Assert.Equal("+393333333333", sorted.Rows[0].Values[4]);

        Assert.Equal(1, ArtifactQuery.Query(con, chat, new PageRequest(Filter: "100%")).Total);   // % is literal
        Assert.Equal(0, ArtifactQuery.Query(con, chat, new PageRequest(Filter: "1_0")).Total);    // _ is literal
        Assert.Equal(1, ArtifactQuery.Query(con, chat, new PageRequest(Filter: "2024-06")).Total); // epoch matched as date
        Assert.Equal(0, ArtifactQuery.Query(con, chat, new PageRequest(Filter: "x' OR 1=1 --")).Total);
        Assert.Equal(2, ArtifactQuery.Query(con, chat, new PageRequest(RowIds: [1, 3])).Total);
        Assert.Equal(0, ArtifactQuery.Query(con, chat, new PageRequest(RowIds: [])).Total);
    }

    [Fact]
    public void A_date_search_in_sql_reads_the_time_as_the_grid_shows_it()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        long Count(string f) => ArtifactQuery.Query(con, chat, new PageRequest(Filter: f)).Total;
        Assert.Equal(1, Count("\"2024-05-01 10:00\""));
        try
        {
            ValueFormatter.Zone = TimeZoneInfo.CreateCustomTimeZone("p2", TimeSpan.FromHours(2), "p2", "p2");
            Assert.Equal(1, Count("\"2024-05-01 12:00\""));   // T0 as shown in UTC+2
            Assert.Equal(0, Count("\"2024-05-01 10:00\""));   // its UTC text is not what is shown
            Assert.Equal(1, Count("/^2024-05-01 12:01/"));    // regexes too
        }
        finally { ValueFormatter.Zone = TimeZoneInfo.Utc; }
        try
        {
            ValueFormatter.DateFormat = "dd/MM/yyyy";
            Assert.Equal(1, Count("\"01/05/2024 10:00\""));  // as the grid shows it with that format
            Assert.Equal(1, Count("\"2024-05-01 10:00\""));  // the ISO form still found
        }
        finally { ValueFormatter.DateFormat = "yyyy-MM-dd"; }
    }

    [Fact]
    public void Column_filters_bind_values_and_ignore_unknown_columns()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        long Count(params ColumnFilter[] f) => ArtifactQuery.Query(con, chat, new PageRequest(ColumnFilters: f)).Total;

        static ColumnFilter F(string c, string op, string? v = null, string? v2 = null) => new(c, op, v, v2);
        Assert.Equal(2, Count(F("direction", "equals", "Sent")));
        Assert.Equal(1, Count(F("body", "contains", "100%")));
        Assert.Equal(3, Count(F("body", "notcontains", "June")));
        Assert.Equal(1, Count(F("media", "empty")));
        Assert.Equal(2, Count(F("timestamp", "between", "1714557650", "1714557800")));
        Assert.Equal(1, Count(F("timestamp", "between", "1717000000", null)));
        Assert.Equal(3, Count(F("msg_id", "between", "502", null)));         // numbers kept as text still compare
        Assert.Equal(0, Count(F("body", "between", null, "5000")));          // text is not a number (CAST would make it 0)
        Assert.Equal(1, Count(F("direction", "equals", "Sent"), F("body", "contains", "June")));
        Assert.Equal(0, Count(F("body", "equals", "x' OR 1=1 --")));

        var directions = ArtifactQuery.ValueCounts(con, chat, "Direction");
        Assert.Equal(2, directions.Single(x => x.Value == "Sent").Count);
        Assert.Equal(4, directions.Sum(x => x.Count));
        Assert.Empty(ArtifactQuery.ValueCounts(con, chat, "Browser Name"));
        Assert.Equal("Samsung Internet (Browser)", MacroCategories.BrowserLabel("Browser"));
        Assert.Equal("Chrome", MacroCategories.BrowserLabel("Chrome"));
        Assert.Equal(4, Count(F("1=1) OR (1", "equals", "x")));       // not a column: ignored, never SQL
    }

    [Fact]
    public void Sorting_a_text_column_puts_its_numbers_in_number_order()
    {
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE t (size TEXT); INSERT INTO t VALUES ('10'), ('2'), ('abc'), ('1.5'), ('-3'), ('');";
            cmd.ExecuteNonQuery();
        }
        var a = new ArtifactInfo { Category = "c", Name = "n", TableName = "t", Columns = [new ColumnInfo("size", "Size", null)] };
        Assert.Equal(["", "abc", "-3", "1.5", "2", "10"], ArtifactQuery.Query(con, a, new PageRequest(SortColumn: "size")).Rows.Select(r => r.Values[0]));
        Assert.Equal(["10", "2", "1.5", "-3", "abc", ""], ArtifactQuery.Query(con, a, new PageRequest(SortColumn: "size", Descending: true)).Rows.Select(r => r.Values[0]));
    }

    [Fact]
    public void Cursor_reads_the_same_rows_as_paged_queries_on_a_read_only_database()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        foreach (var req in new PageRequest[] { new(), new(SortColumn: "from", Descending: true),
                     new(ColumnFilters: [new("direction", "equals", "Sent")]), new(Filter: "photo") })
        {
            using var cur = new RecordCursor(con, chat, req);
            var expected = ArtifactQuery.Query(con, chat, req with { Limit = 100 }).Rows.Select(r => r.RowId).ToList();
            Assert.Equal(expected.Count, cur.Count);
            Assert.Equal(expected, cur.RowIds());
            Assert.Equal(expected.Skip(1).Take(2), cur.Fetch(1, 2).Select(r => r.RowId));
            Assert.Equal(expected.Count - 1, cur.PositionOf(expected[^1]));
        }
        Assert.Equal([2L, 4L], ArtifactQuery.All(con, chat, columnFilters: [new("direction", "equals", "Sent")]).Select(r => r.RowId));
    }

    [Fact]
    public void Column_filters_hold_on_values_in_memory()
    {
        Assert.True(new ColumnFilter("c", "contains", "OB").Matches("Bob", false));
        Assert.False(new ColumnFilter("c", "notcontains", "ob").Matches("Bob", false));
        Assert.True(new ColumnFilter("c", "between", "3", null).Matches("1,200", false));
        Assert.False(new ColumnFilter("c", "between", "3", "10").Matches("2", false));
        Assert.False(new ColumnFilter("c", "between", "3", "10").Matches("", false));
        var t0 = SyntheticCase.T0.ToString(System.Globalization.CultureInfo.InvariantCulture); // 2024-05-01 10:00:00 UTC
        Assert.True(new ColumnFilter("t", "between", t0, null).Matches("2024-05-01 10:00:00 UTC", true));
        Assert.False(new ColumnFilter("t", "between", null, t0).Matches("2024-05-01 10:00:01 UTC", true));
        Assert.True(new ColumnFilter("t", "empty").Matches("", true));
    }

    [Fact]
    public void Datetime_cells_format_in_the_chosen_zone()
    {
        var col = new ColumnInfo("t", "T", "datetime");
        Assert.Equal("2024-05-01 10:00:00 UTC", ValueFormatter.Format(SyntheticCase.T0, col));
        try
        {
            ValueFormatter.Zone = TimeZoneInfo.CreateCustomTimeZone("p2", TimeSpan.FromHours(2), "p2", "p2");
            Assert.Equal("2024-05-01 12:00:00 (UTC+02:00)", ValueFormatter.Format(SyntheticCase.T0, col));
        }
        finally { ValueFormatter.Zone = TimeZoneInfo.Utc; }
        Assert.Equal("not a time", ValueFormatter.Format("not a time", col));
    }

    [Fact]
    public void Summer_time_is_applied_per_date_and_its_changes_lose_no_hour()
    {
        try
        {
            ValueFormatter.Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");
            Assert.Equal("2026-01-15 13:00:00 (UTC+01:00)", ValueFormatter.FormatTime(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero)));
            Assert.Equal("2026-07-15 14:00:00 (UTC+02:00)", ValueFormatter.FormatTime(new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero)));
            long U(int mo, int d, int h, int mi) => new DateTimeOffset(2026, mo, d, h, mi, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            // 29 March: 02:30 does not exist on the clock, it reads as 03:30 summer time
            Assert.Equal(U(3, 29, 1, 30), ValueFormatter.ToUnixSeconds(new DateTime(2026, 3, 29, 2, 30, 0)));
            // 25 October: 02:30 happens twice, the first as a lower bound and the second as an upper one
            Assert.Equal(U(10, 25, 0, 30), ValueFormatter.ToUnixSeconds(new DateTime(2026, 10, 25, 2, 30, 0)));
            Assert.Equal(U(10, 25, 1, 30), ValueFormatter.ToUnixSeconds(new DateTime(2026, 10, 25, 2, 30, 0), upper: true));
            // a COE on the instant 02:30 of that day is its own minute (the first of the two), not the hour between them;
            // From and To both at 02:30 take both
            var instant = Coe.CoeDocument.ParsePeriod("25/10/2026 02:30", "", "");
            Assert.Equal((U(10, 25, 0, 30), 59L, 900L), (instant.From, instant.To - instant.From, instant.Around));
            var both = Coe.CoeDocument.ParsePeriod("25/10/2026 02:30", "25/10/2026 02:30", "");
            Assert.Equal((U(10, 25, 0, 30), 3659L), (both.From, both.To - both.From));
            // the day of the change is 23 and 25 hours long, each end at its own offset
            var (from, to) = ValueFormatter.Days(new DateTime(2026, 3, 29), new DateTime(2026, 3, 29));
            Assert.Equal((U(3, 28, 23, 0), U(3, 29, 22, 0) - 1), (from!.Value, to!.Value));
            (from, to) = ValueFormatter.Days(new DateTime(2026, 10, 25), new DateTime(2026, 10, 25));
            Assert.Equal((U(10, 24, 22, 0), U(10, 25, 23, 0) - 1), (from!.Value, to!.Value));
        }
        finally { ValueFormatter.Zone = TimeZoneInfo.Utc; }
    }

    [Fact]
    public void Dates_written_as_text_read_in_the_display_zone_only_when_their_zone_is_stated()
    {
        Assert.Null(ValueFormatter.DateReading("2026-07-15T12:00:00Z")); // display zone UTC: nothing to convert
        try
        {
            ValueFormatter.Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");
            Assert.Equal("in the display zone: 2026-07-15 14:00:00 (UTC+02:00)", ValueFormatter.DateReading("2026-07-15T12:00:00Z"));
            Assert.Equal("in the display zone: 2026-07-15 14:00:00 (UTC+02:00)", ValueFormatter.DateReading("2026-07-15 12:00:00 UTC"));
            Assert.Equal("in the display zone: 2026-01-15 13:00:00 (UTC+01:00)", ValueFormatter.DateReading("2026-01-15T17:00:00.250+05:00"));
            Assert.Equal("no time zone in the text; read as UTC: 2026-07-15 14:00:00 (UTC+02:00)", ValueFormatter.DateReading("2026-07-15 12:00:00"));
            Assert.Equal("in the display zone: 2026-07-15 14:00:00 (UTC+02:00)", ValueFormatter.DateReading(new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc)));
            Assert.Null(ValueFormatter.DateReading("2026-07-15 14:00:00 (UTC+02:00)")); // already shown in the display zone
            Assert.Null(ValueFormatter.DateReading("15/07/2026 12:00")); // day and month order not known
            Assert.Null(ValueFormatter.DateReading("call me at 2026-07-15 12:00"));
            Assert.Null(ValueFormatter.DateReading("1752580800"));
            var node = new PlistNode("when", "string", "2026-07-15T12:00:00Z", "when");
            Assert.Equal("in the display zone: 2026-07-15 14:00:00 (UTC+02:00)", node.Reading);
        }
        finally { ValueFormatter.Zone = TimeZoneInfo.Utc; }
    }

    [Theory]
    [InlineData("2026 %E5%B9%B4 FIFA %E4%B8%96%E7%95%8C%E6%9D%AF", "2026 年 FIFA 世界杯")]
    [InlineData("q=caf%C3%A9+au+lait", "q=café au lait")]
    [InlineData("100% sure + done", "100% sure + done")]
    [InlineData("bad %C3%28 utf8", "bad %C3%28 utf8")]
    [InlineData("a%2520b", "a b")]
    [InlineData("nul %00 here", "nul %00 here")]
    public void Percent_encoded_text_reads_decoded(string stored, string shown)
    {
        Assert.Equal(shown, ValueFormatter.Readable(stored));
        Assert.Equal(shown, ValueFormatter.Display(stored, new ColumnInfo("q", "Q", "text")));
    }

    [Theory]
    [InlineData("Outgoing <i data-feather=\"phone-outgoing\" stroke=\"green\"></i>", "Outgoing")]
    [InlineData("Answered Externally <i data-feather=\"phone-forwarded\"></i>", "Answered Externally")]
    [InlineData("<i>not an icon</i>", "<i>not an icon</i>")]
    public void The_icons_of_the_LEAPP_html_report_are_left_out_on_screen(string stored, string shown) =>
        Assert.Equal(shown, ValueFormatter.Display(stored, new ColumnInfo("t", "Type", "text")));

    [Fact]
    public void A_bare_number_lists_its_plausible_timestamp_readings()
    {
        Assert.Contains("Apple Cocoa seconds (2001): 2024-05-01 10:00:00 UTC", ValueFormatter.TimestampCandidates("736250400"));
        Assert.Contains("WebKit/Chrome microseconds (1601): 2024-05-01 10:00:00 UTC", ValueFormatter.TimestampCandidates("13359031200000000"));
        Assert.Contains("Unix milliseconds: 2024-05-01 10:00:00 UTC", ValueFormatter.TimestampCandidates("1714557600000"));
        Assert.DoesNotContain("Unix seconds", ValueFormatter.TimestampCandidates("1714557600000"));
        Assert.Null(ValueFormatter.TimestampCandidates("42"));
        Assert.Null(ValueFormatter.TimestampCandidates("abc"));
    }

    [Fact]
    public void Media_resolves_single_and_list_refs_and_refuses_paths_outside_the_case()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var r = new MediaResolver(s);
        var one = r.Resolve(con, "ref1");
        Assert.Single(one);
        Assert.True(one[0].Exists);
        Assert.Equal("image", one[0].Kind);
        Assert.Equal(2, r.Resolve(con, "[\"ref1\",\"ref2\"]").Count);
        var evil = r.Resolve(con, "ref_evil").Single();
        Assert.Null(evil.FullPath);
        Assert.Equal(3, r.All(con).Count);
    }

    [Fact]
    public void The_whole_extraction_gallery_keeps_the_report_media_and_adds_only_the_files_the_report_lacks()
    {
        File.Delete(Path.Combine(_c.Report, "media", "bbb.png"));
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var report = new MediaResolver(s).All(con);
        Assert.Null(s.Extraction); // detached: the gallery is the report's media, nothing is added
        var dir = Path.Combine(_c.Root, "gallery-extraction");
        Directory.CreateDirectory(Path.Combine(dir, "Dump", "data"));
        var bytes = File.ReadAllBytes(Path.Combine(_c.Report, "media", "aaa.jpg")); // the report's copy of /data/a.jpg
        foreach (var f in new[] { "a.jpg", "b.png", "c.jpg", "notes.txt" }) File.WriteAllBytes(Path.Combine(dir, "Dump", "data", f), bytes);
        using var x = ExtractionFiles.Open(dir)!;
        // a.jpg is the report's /data/a.jpg: listed once, as the report's; the report's b.png has no copy in media/, so the
        // extraction's stays, the one that opens; c.jpg only the extraction has
        Assert.Equal(["Dump/data/b.png", "Dump/data/c.jpg"], x.MediaNotIn(report).Order());

        // a zip keeps paths whose case differs, as Android does: A.jpg is another file; a JPEG rendered from c.jpg (embedded)
        // is not c.jpg; a report file recorded as "/data/d.jpg " is not the extraction's d.jpg, nor "/data/e.jpg" the file
        // " Dump/data/e.jpg"; a copy of other bytes is not f.jpg; the report's one copy of /data/a.jpg hides one file of two
        var zip = Path.Combine(_c.Root, "gallery-extraction.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var f in new[] { "Dump/data/a.jpg", "Dump/data/A.jpg", "Dump/data/c.jpg", "Dump/data/d.jpg", " Dump/data/e.jpg", "Dump/data/f.jpg", "data/a.jpg" })
                using (var e = z.CreateEntry(f).Open()) e.Write(f.EndsWith("f.jpg") ? bytes[1..] : bytes);
        using var xz = ExtractionFiles.Open(zip)!;
        var a = report.Single(m => m.Exists);
        Assert.Equal([" Dump/data/e.jpg", "Dump/data/A.jpg", "Dump/data/c.jpg", "Dump/data/d.jpg", "Dump/data/f.jpg", "data/a.jpg"],
            xz.MediaNotIn([.. report, a with { SourcePath = "/data/c.jpg", Embedded = true }, a with { SourcePath = "/data/d.jpg " },
                a with { SourcePath = "/data/e.jpg" }, a with { SourcePath = "/data/f.jpg" }]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_JPEG_a_module_rendered_from_a_HEIC_names_the_HEIC_as_its_original()
    {
        const string heic = "/private/var/mobile/Media/DCIM/100APPLE/IMG_0001.HEIC";
        var jpeg = new MediaRef("r", "IMG_0001.HEIC.jpg", "image/jpeg", heic, null, null, "photosDbexif", "a") { Embedded = true };
        Assert.Equal(heic, jpeg.RenderedFrom);
        Assert.Null((jpeg with { Embedded = false }).RenderedFrom); // the file itself
        Assert.Null((jpeg with { SourcePath = "/data/msgstore.db" }).RenderedFrom); // a blob of a database is no picture's rendering
        Assert.Null((jpeg with { SourcePath = "/private/var/mobile/Media/DCIM/100APPLE/IMG_0002.JPG" }).RenderedFrom); // same format
    }

    [Fact]
    public void The_documents_view_is_the_report_documents_and_the_extraction_documents_the_report_lacks()
    {
        static MediaRef M(string name, string? mime = null, string? source = null) => new("r", name, mime, source, null, null, "m", "a");
        Assert.True(RawFiles.IsDocument(M("x", source: "/sdcard/WhatsApp/Media/WhatsApp Documents/Busta paga.pdf")));
        Assert.True(RawFiles.IsDocument(M("contract.docx")));
        Assert.True(RawFiles.IsDocument(M("blob", "application/pdf"))); // a PDF recorded with no extension, by its MIME type
        Assert.False(RawFiles.IsDocument(M("photo.jpg")));
        Assert.False(RawFiles.IsDocument(M("x", source: "/data/data/com.google.android.apps.maps/cache/map_cache.key")));
        Assert.False(RawFiles.IsDocument(M("x", source: "/data/data/com.whatsapp/databases/msgstore.db")));

        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var report = new MediaResolver(s).All(con);
        var bytes = File.ReadAllBytes(Path.Combine(_c.Report, "media", "aaa.jpg")); // the report's copy of /data/a.jpg
        var dir = Path.Combine(_c.Root, "documents-extraction");
        Directory.CreateDirectory(Path.Combine(dir, "Dump", "data"));
        foreach (var f in new[] { "a.jpg", "b.pdf", "notes.txt" }) File.WriteAllBytes(Path.Combine(dir, "Dump", "data", f), bytes);
        using var x = ExtractionFiles.Open(dir)!;
        // the candidates are the caller's: a.jpg, the report's file, is still hidden when it is one of them
        Assert.Equal(["Dump/data/b.pdf"], x.NotIn(report, x.Files().Select(f => f.Path).Where(p => p.EndsWith(".pdf") || p.EndsWith("a.jpg"))));
    }

    [Fact]
    public void A_safe_name_never_leaves_its_folder_or_names_what_Windows_trims()
    {
        foreach (var n in new[] { "", ".", "..", "...", " ", ". ." })
            Assert.Equal("_", HtmlReportExporter.SafeName(n));
        Assert.Equal("Messages", HtmlReportExporter.SafeName("Messages. "));
        Assert.Equal("A_B", HtmlReportExporter.SafeName("A:B"));
        Assert.Equal("_CON", HtmlReportExporter.SafeName("CON."));
        foreach (var n in new[] { "COM0", "LPT0", "COM¹", "lpt³.txt" }) Assert.StartsWith("_", HtmlReportExporter.SafeName(n));
        Assert.Equal(".nomedia", HtmlReportExporter.SafeName(".nomedia"));
        Assert.Equal("a_b", HtmlReportExporter.SafeName("a/b"));
    }

    [Fact]
    public void Media_without_a_reference_name_is_named_after_its_file()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var r = new MediaResolver(s);
        var named = r.Get(con, "ref1")!;
        Assert.Equal(("a.jpg", "a.jpg", false), (named.Name, named.FileName, named.Embedded));
        var blank = r.Get(con, "ref2")!; // the module passed no name: the device file's
        Assert.Equal(("b.png", "b.png", false), (blank.Name, blank.FileName, blank.Embedded));
        var carved = r.Get(con, "ref_evil")!; // embedded: /data/x is the container, so the report copy's name
        Assert.Equal(("win.ini", "win.ini", true), (carved.Name, carved.FileName, carved.Embedded));
    }

    [Fact]
    public void Timeline_is_built_from_the_records_datetime_columns_in_time_order()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal([("Chat Messages", 4L), ("Trips", 3L)], Timeline.Activities(s));
        var (total, ev) = Timeline.Query(s, 0, 10);
        Assert.Equal(7, total);                                          // tl.db's 3 rows are not the source
        Assert.Equal(ev.Select(e => e.Epoch).Order(), ev.Select(e => e.Epoch));
        Assert.Equal(SyntheticCase.T0, ev[0].Epoch);
        Assert.Equal("2024-05-01 10:00:00 UTC", ev[0].Timestamp);
        Assert.Equal("Timestamp", ev[0].EventType);
        Assert.Equal(1717236000, Timeline.Query(s, 0, 1, descending: true).Events[0].Epoch);
        Assert.Equal(3, Timeline.Query(s, 0, 10, activity: "Trips").Total);
        var rome = Timeline.Query(s, 0, 10, filter: "Rome");
        Assert.Equal(1, rome.Total);
        Assert.Equal("Trips", rome.Events[0].Activity);
        Assert.Equal(1, rome.Events[0].RowId);
        Assert.Contains("Body: Hello 100% sure", ev.Single(e => e.Activity == "Chat Messages" && e.RowId == 1).Summary);
        Assert.Equal(2, Timeline.Query(s, 2, 2).Events.Count);
    }

    [Fact]
    public void Events_per_day_give_the_display_position_of_each_days_first_event()
    {
        using var s = CaseSession.Open(_c.Report);
        DateOnly may = new(2024, 5, 1), june = new(2024, 6, 1);
        Assert.Equal([new DayCount(may, 6, 0), new DayCount(june, 1, 6)], Timeline.Open(s).PerDay());
        Assert.Equal([new DayCount(may, 6, 1), new DayCount(june, 1, 0)], Timeline.Open(s, descending: true).PerDay());
    }

    [Fact]
    public void Timeline_keeps_the_chosen_artifacts_and_period()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(Timeline.Open([s]).Count, Timeline.Count(s)); // the tree's count, without a view
        Assert.Equal(7, Timeline.Open([s], activities: ["Trips", "Chat Messages"]).Count);
        Assert.Equal(0, Timeline.Open([s], activities: []).Count);
        Assert.Equal(6, Timeline.Open([s], to: 1717236000 - 1).Count);                       // May only
        Assert.Equal(1, Timeline.Open([s], from: 1717236000).Count);                         // bounds included
        Assert.Equal(1, Timeline.Open([s], activities: ["Chat Messages"], from: SyntheticCase.T0, to: SyntheticCase.T0).Count);
    }

    [Fact]
    public void A_timeline_filter_searches_only_the_artifacts_shown_and_holds_each_event_once()
    {
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(
                   $"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            db.Open();
            db.Exec("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 300000)
                INSERT INTO get_chat SELECT unixepoch('2024-05-01 10:00:00') + i, '3', 'bulk ' || i, 'Sent', '+39', NULL, i, 'acc1' FROM n
                """);
        }
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(300_007, Timeline.Open(s).Count); // builds the index
        long Ms(Action a) { a(); var w = System.Diagnostics.Stopwatch.StartNew(); a(); return w.ElapsedMilliseconds; }
        var everywhere = Ms(() => Timeline.Open([s], "zzzz"));
        var tripsOnly = Ms(() => Timeline.Open([s], "zzzz", ["Trips"]));
        Assert.True(tripsOnly * 5 < everywhere, $"Trips only {tripsOnly} ms, every artifact {everywhere} ms");

        var before = GC.GetAllocatedBytesForCurrentThread();
        var all = Timeline.Open(s);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < 2L * 32 * all.Count, $"{bytes:N0} bytes for {all.Count:N0} events (a Ref is 32 bytes)");
    }

    [Fact]
    public void A_timeline_exclusion_drops_the_records_that_hold_it_even_when_the_artifact_name_matches()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(6, Timeline.Query(s, 0, 10, filter: "-hello").Total);             // 7 events but the Hello message
        Assert.Equal(3, Timeline.Query(s, 0, 10, filter: "chat -june").Total);         // the chat's events but June note
        Assert.Equal(3, Timeline.Query(s, 0, 10, filter: "timestamp -hello").Total);   // event type Timestamp, not Hello
    }

    [Fact]
    public void A_slash_wrapped_filter_is_a_case_insensitive_regex_everywhere()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(2, Timeline.Query(s, 0, 10, filter: "/^(hello|june)\\b/").Total);      // Hello 100% sure, June note
        Assert.Equal(0, Timeline.Query(s, 0, 10, filter: "/^ello/").Total);
        Assert.Equal(1, Timeline.Query(s, 0, 10, filter: "/2024-06-01/").Total);            // datetime text, as plain filters
        var hit = Assert.Single(GlobalSearch.Run(s, "/^\\+39 333/"));                      // not the chats' +39333...
        Assert.Equal("Contacts", hit.Artifact.Name);
        Assert.Equal(0, Timeline.Query(s, 0, 10, filter: "/[unclosed/").Total);              // invalid: read as plain text
    }

    [Fact]
    public void A_negated_term_next_to_a_bar_stays_an_exclusion()
    {
        Assert.Equal([false, true], SearchQuery.Parse("hello | -june").Clauses.Select(c => c.Not));
        Assert.False(SearchQuery.Parse("hello | -june").Matches(["hello june"]));
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        long Count(string f) => ArtifactQuery.Query(con, chat, new PageRequest(Filter: f)).Total;
        Assert.Equal(1, Count("hello | -june"));   // Hello 100% sure
        Assert.Equal(1, Count("-hello | june"));   // June note
        Assert.Equal(2, Count("-hello | -june"));  // neither: =cmd|calc, photo pair
    }

    [Fact]
    public void Search_syntax_combines_terms_phrases_exclusions_and_regexes()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        long Count(string f) => ArtifactQuery.Query(con, chat, new PageRequest(Filter: f)).Total;

        Assert.Equal(1, Count("pair photo"));             // both, in any order
        Assert.Equal(1, Count("note June"));
        Assert.Equal(0, Count("\"note June\""));          // the exact phrase only
        Assert.Equal(2, Count("hello | june"));
        Assert.Equal(2, Count("-sent"));
        Assert.Equal(2, Count("-ref1"));                  // a row whose media cell is empty is still "not ref1"
        Assert.Equal(2, Count("/^june/ | photo"));
        Assert.Equal(1, Count("=cmd|calc"));              // a | inside a word is text
        Assert.Equal(1, Count("/hello 100/"));            // a regex may hold spaces
        Assert.Equal(1, Count("\"100%\" -june"));
        Assert.Equal(4, Count(""));
        Assert.True(ArtifactQuery.TextMatches("a -b", "a c"));
        Assert.False(ArtifactQuery.TextMatches("a -b", "a b"));
        Assert.True(ArtifactQuery.TextMatches("33312345", "tel. 333-12.34 5"));          // a number, by its digits
        Assert.True(ArtifactQuery.TextMatches("\"(333) 1234 56\"", "333123456"));
        Assert.False(ArtifactQuery.TextMatches("3331234", "333 1234"));                   // under 8 digits: as typed only
        Assert.False(ArtifactQuery.TextMatches("33312345", "333 a 12345"));               // a letter is no separator
        Assert.Null(new SearchAtom("v1.2.3.4.5.6.7.8", false).Digits);
        Assert.Equal(["hello", "june", "\"two words\"", "/x y/"],
            SearchQuery.Parse("hello | june -sent \"two words\" /x y/").Terms.Select(t => t.ToString()));

        // the advanced form composes the same syntax
        Assert.Equal("hello june -sent", SearchQuery.Compose("hello  june", SearchQuery.Mode.AllWords, false, "sent"));
        Assert.Equal("hello | june", SearchQuery.Compose("hello june", SearchQuery.Mode.AnyWord, false, ""));
        Assert.Equal("\"two words\"", SearchQuery.Compose("two \"words\"", SearchQuery.Mode.ExactPhrase, false, ""));
        Assert.Equal("/x y/ -\"-a\"", SearchQuery.Compose(" x y ", SearchQuery.Mode.RegularExpression, false, "-a"));
        Assert.Null(SearchQuery.Compose("(", SearchQuery.Mode.RegularExpression, false, ""));
        Assert.Equal(1, Count(SearchQuery.Compose("hello", SearchQuery.Mode.AllWords, true, "")!));
        Assert.Equal(0, Count(SearchQuery.Compose("hell", SearchQuery.Mode.AllWords, true, "")!));
        var whole = SearchQuery.Parse(SearchQuery.Compose("a/b c", SearchQuery.Mode.ExactPhrase, true, ""));
        Assert.True(Assert.Single(whole.Terms).Regex);
        Assert.True(whole.Matches(["x a/b c y"]));
        Assert.False(whole.Matches(["xa/b c"]));

        Assert.Equal([1L, 1L, 2L], ArtifactQuery.TermCounts(con, chat, "hello | june | sent"));
        var hits = GlobalSearch.Run(s, "anna | rome");
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal(1, h.TermCounts.Sum()));
        Assert.Equal([4L, 4L], Assert.Single(GlobalSearch.Run(s, "acc1 2024")).TermCounts); // no "either": every term counts every record
    }

    [Fact]
    public void File_contents_are_read_once_and_kept_with_scanned_pdfs_flagged()
    {
        var dir = Path.Combine(_c.Root, "content-extraction");
        var app = Path.Combine(dir, "data", "data", "com.example.chat");
        var dl = Path.Combine(dir, "sdcard", "Download");
        Directory.CreateDirectory(Path.Combine(app, "databases"));
        Directory.CreateDirectory(dl);
        File.WriteAllText(Path.Combine(dl, "notes.txt"), "meet at the harbour");
        File.WriteAllText(Path.Combine(app, "prefs.plist"),
            "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>city</key><string>harbour town</string></dict></plist>");
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(app, "databases", "msgstore")};Pooling=false"))
        {
            con.Open();
            con.Exec("CREATE TABLE messages(body TEXT, ts INTEGER); INSERT INTO messages VALUES('see you at the harbour', 1), ('other', 2)");
        }
        using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(dl, "plan.docx"), System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("word/document.xml").Open()))
            w.Write("<w:document xmlns:w=\"urn:w\"><w:body><w:p><w:r><w:t>harbour plan</w:t></w:r></w:p></w:body></w:document>");
        static byte[] Pdf(bool text)
        {
            var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var page = b.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            if (text) page.AddText("harbour on page one", 12, new UglyToad.PdfPig.Core.PdfPoint(25, 700),
                                   b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica));
            else page.AddPng(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="),
                             new UglyToad.PdfPig.Core.PdfRectangle(0, 0, 100, 100));
            return b.Build();
        }
        File.WriteAllBytes(Path.Combine(dl, "report.pdf"), Pdf(true));
        File.WriteAllBytes(Path.Combine(dl, "scan.pdf"), Pdf(false));

        using var x = ExtractionFiles.Open(dir)!;
        // each extraction file has its own media id: the AI keeps each file's results and done marks apart
        Assert.NotEqual(x.ToMedia("sdcard/Download/report.pdf").RefId, x.ToMedia("sdcard/Download/scan.pdf").RefId);
        Assert.Equal(x.ToMedia("sdcard/Download/scan.pdf").RefId, x.ToMedia("sdcard/Download/scan.pdf", "copy").RefId);
        Assert.True(ExtractionFiles.IsExtraction(x.ToMedia("sdcard/Download/scan.pdf")));
        var store = new TextStore(Path.Combine(_c.Root, "content-text.db"));
        Assert.Equal(6, ContentIndex.Build(store, x, ContentIndex.Kinds));
        Assert.Equal(["data/data/com.example.chat/databases/msgstore | messages #1", "data/data/com.example.chat/prefs.plist | ",
                      "sdcard/Download/notes.txt | ", "sdcard/Download/plan.docx | word/document", "sdcard/Download/report.pdf | page 1"],
                     store.Search("harbour").Select(h => h.File.Path + " | " + h.Part).Order(StringComparer.Ordinal));
        Assert.Contains("body: see you at the harbour", store.Search("harbour").First(h => h.File.Kind == RawFiles.Databases).Text);
        Assert.Equal(["sdcard/Download/plan.docx"], store.Search("harbour", [RawFiles.Documents]).Select(h => h.File.Path).Where(p => p.EndsWith(".docx")));
        var scan = Assert.Single(store.Files(s => s.Contains("scanned")));
        Assert.Equal(("sdcard/Download/scan.pdf", TextStore.Scanned, 1), (scan.Path, scan.Status, scan.Pages));
        Assert.Equal(0, ContentIndex.Build(store, x, ContentIndex.Kinds)); // read once, kept
    }

    [Fact]
    public void Every_row_of_a_large_database_is_read_and_searched()
    {
        var dir = Path.Combine(_c.Root, "rows-extraction", "data", "data", "com.example.log", "databases");
        Directory.CreateDirectory(dir);
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(dir, "events.db")};Pooling=false"))
        {
            con.Open();
            // past the 200,000 rows the index used to stop at: the last row only holds the term
            con.Exec("""
                CREATE TABLE events(body TEXT);
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 210000) INSERT INTO events SELECT 'event ' || i FROM n;
                INSERT INTO events VALUES('the needle at the end');
                """);
        }
        using var x = ExtractionFiles.Open(Path.Combine(_c.Root, "rows-extraction"))!;
        var store = new TextStore(Path.Combine(_c.Root, "rows-text.db"));
        Assert.Equal(1, ContentIndex.Build(store, x, [RawFiles.Databases]));
        var hit = Assert.Single(store.Search("needle"));
        Assert.Equal("events #210001", hit.Part);
        Assert.Equal((TextStore.HasText, "SQLite rows"), (hit.File.Status, hit.File.Method));
    }

    [Fact]
    public void A_file_whose_text_stops_part_way_is_not_recorded_as_read()
    {
        var store = new TextStore(Path.Combine(_c.Root, "stopped-text.db"));
        static IEnumerable<(string, string)> Parts()
        {
            yield return ("t #1", "first row");
            throw new IOException("the source went away");
        }
        Assert.Throws<IOException>(() => store.Save(new TextFile("a.db", 10, "", RawFiles.Databases, "SQLite database", TextStore.HasText, 0, ""), Parts()));
        Assert.Empty(store.Files(_ => true)); // read again next time, never taken as searched
        Assert.Empty(store.Search("first"));
    }

    [Fact]
    public void A_targz_file_that_fails_is_reported_and_the_pass_goes_on()
    {
        var tgz = Path.Combine(_c.Root, "fail.tar.gz");
        using (var f = File.Create(tgz))
        using (var gz = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionLevel.Fastest))
        using (var tw = new System.Formats.Tar.TarWriter(gz))
            foreach (var n in new[] { "a.txt", "b.txt", "c.txt" })
                tw.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, n) { DataStream = new MemoryStream("x"u8.ToArray()) });
        using var x = ExtractionFiles.Open(tgz)!;
        List<string> read = [], failed = [];
        x.Each(["a.txt", "b.txt", "c.txt"], (rel, _) => { if (rel == "b.txt") throw new IOException("disk full"); read.Add(rel); }, failed: failed.Add);
        Assert.Equal(["a.txt", "c.txt"], read);
        Assert.Equal(["b.txt"], failed);
    }

    [Fact]
    public void Xml_nested_past_any_record_is_refused_not_a_crash()
    {
        var deep = string.Concat(Enumerable.Repeat("<a>", 5000)) + string.Concat(Enumerable.Repeat("</a>", 5000));
        Assert.Null(StructuredValue.Pretty(deep, StructuredValue.Xml));
        Assert.Contains("<b>x</b>", StructuredValue.Pretty("<a><b>x</b></a>", StructuredValue.Xml));
    }

    [Fact]
    public void A_keyword_search_says_which_files_it_could_not_read_to_their_end()
    {
        var tgz = Path.Combine(_c.Root, "cut.tar.gz");
        var rnd = new Random(7);
        var noise = new byte[400_000];
        rnd.NextBytes(noise); // incompressible: the cut below lands inside b.bin
        using (var f = File.Create(tgz))
        using (var gz = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionLevel.Fastest))
        using (var tw = new System.Formats.Tar.TarWriter(gz))
        {
            tw.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream("the needle"u8.ToArray()) });
            tw.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "b.bin") { DataStream = new MemoryStream([.. "needle "u8, .. noise]) });
        }
        using var x = ExtractionFiles.Open(tgz)!; // listed whole, then damaged: the pass meets the cut inside b.bin
        using (var f = new FileStream(tgz, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) f.SetLength(f.Length / 2);
        var unreadable = new List<string>();
        var hits = RawFiles.Search(x, ["a.txt", "b.bin"], "needle", unreadable: unreadable);
        Assert.Contains("a.txt", hits.Select(h => h.Path)); // a match read before a cut is kept too, when the cut leaves it readable
        Assert.Equal(["b.bin"], unreadable);
        var (manifest, _, notRead) = x.ContentManifest(); // a cut file has no hash of its part: it is listed apart
        Assert.Equal(["b.bin"], notRead);
        Assert.DoesNotContain("b.bin", manifest);
        Assert.Null(x.Read<byte[]?>("b.bin", s => { var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); })); // never as if whole
    }

    [Fact]
    public void The_search_covers_the_chosen_categories_and_gives_one_filterable_row_per_record()
    {
        using var s = CaseSession.Open(_c.Report);
        var all = GlobalSearch.Run(s, "anna | rome");
        var category = all[0].Artifact.Category;
        Assert.All(GlobalSearch.Run(s, "anna | rome", categories: [category]), h => Assert.Equal(category, h.Artifact.Category));
        Assert.Empty(GlobalSearch.Run(s, "anna | rome", categories: ["No such category"]));

        var rows = all.SelectMany(h => GlobalSearch.Rows(h, "anna | rome", "Phone A")).ToList();
        Assert.Equal(all.Sum(h => h.Rows.Count), rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(SearchRow.ReportData, r.Origin);
            Assert.Equal("Phone A", r.Device);
            Assert.NotEqual("", r.Where);                                   // the column that matched
            Assert.True(SearchQuery.Parse("anna | rome").Matches([r.Snippet]));
        });

        var none = new Dictionary<string, string>();
        Assert.All(rows, r => Assert.True(SearchRows.Keep(r, "", none, [])));
        Assert.Equal(rows.Count(r => r.Kind == rows[0].Kind),
                     rows.Count(r => SearchRows.Keep(r, "", new Dictionary<string, string> { ["Kind"] = rows[0].Kind }, [])));
        Assert.Equal(rows.Count(r => r.Snippet.Contains("anna", StringComparison.OrdinalIgnoreCase)),
                     rows.Count(r => SearchRows.Keep(r, "anna", none, [])));
        Assert.Equal(rows.Count(r => r.Where.Contains(rows[0].Where)),
                     rows.Count(r => SearchRows.Keep(r, "", none, [new ColumnFilter("Where", "contains", rows[0].Where)])));
        var kinds = SearchRows.Count(rows, "Kind");
        Assert.Equal(rows.Count, kinds.Sum(k => k.Count));
        Assert.True(kinds.SequenceEqual(kinds.OrderByDescending(k => k.Count).ThenBy(k => k.Value, StringComparer.OrdinalIgnoreCase)));

        var dated = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");      // has a datetime column
        var hit = Assert.Single(GlobalSearch.Run(s, "hello", categories: [dated.Category]), h => h.Artifact == dated);
        var row = Assert.Single(GlobalSearch.Rows(hit, "hello"));
        Assert.NotNull(row.Epoch);
        Assert.NotEqual("", row.Date);
        Assert.True(SearchRows.Keep(row, "", none, [new ColumnFilter("Date", "between", row.Epoch.ToString(), row.Epoch.ToString())]));
        Assert.False(SearchRows.Keep(row, "", none, [new ColumnFilter("Date", "between", (row.Epoch + 1).ToString(), null)]));
    }

    [Fact]
    public void A_keyword_list_file_is_read_per_line_and_separator_in_any_encoding()
    {
        Assert.Equal(["alpha", "beta gamma", "δέλτα", "中文", "#tag"],
            KeywordList.Parse("alpha, beta gamma\r\n\n# a comment\n δέλτα ,中文,alpha\n#tag\nALPHA"));
        Assert.Equal(["a,b", "c"], KeywordList.Parse("a,b;c", ";"));
        Assert.Equal(["a,b", "c"], KeywordList.Parse("a,b\nc", ""));          // no separator: lines only
        Assert.Equal(["a", "b"], KeywordList.Parse("a\tb", "\\t"));
        Assert.Equal(("中文,毒品", "UTF-8"), KeywordList.Decode([0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("中文,毒品")]));
        Assert.Equal(("中文", "UTF-8"), KeywordList.Decode(System.Text.Encoding.UTF8.GetBytes("中文")));
        Assert.Equal(("中文", "UTF-16"), KeywordList.Decode([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("中文")]));
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk = System.Text.Encoding.GetEncoding(936);
        Assert.Equal("中文", KeywordList.Decode(gbk.GetBytes("中文"), gbk).Text);   // GBK without BOM: not UTF-8, so the code page
    }

    [Fact]
    public void Search_matches_Chinese_whole_words_and_non_latin_case()
    {
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("INSERT INTO get_chat VALUES (1714557800,'3','我说中文很好','Received','+393334444444',NULL,'510','acc1');" +
                              "INSERT INTO get_chat VALUES (1714557860,'3','ПРИВЕТ, Città','Sent','+393334444444',NULL,'511','acc1');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        long Count(string f) => ArtifactQuery.Query(con, chat, new PageRequest(Filter: f)).Total;

        Assert.Equal(1, Count("中文"));
        Assert.Equal(1, Count(SearchQuery.Compose("中文", SearchQuery.Mode.AllWords, true, "")!));   // no spaces in Chinese: no \b
        Assert.Equal(1, Count("привет"));                                                          // LIKE alone would miss it
        Assert.Equal(1, Count("CITTÀ"));
        Assert.Equal(1, Count(SearchQuery.Compose("привет", SearchQuery.Mode.AllWords, true, "")!));
        Assert.Equal(0, Count(SearchQuery.Compose("приве", SearchQuery.Mode.AllWords, true, "")!));
        Assert.Equal(2, Count(SearchQuery.Compose("", SearchQuery.Mode.AnyWord, false, "", KeywordList.Parse("中文\nпривет"))!));
        Assert.Equal("hello | \"two words\" | 中文", SearchQuery.Compose("hello", SearchQuery.Mode.AnyWord, false, "", ["two words", "中文"]));
        Assert.Equal("hello \"two words\"", SearchQuery.Compose("hello", SearchQuery.Mode.AllWords, false, "", ["two words"]));
        Assert.Equal("/a+/ | /b/", SearchQuery.Compose("a+", SearchQuery.Mode.RegularExpression, false, "", ["b"]));
        Assert.Null(SearchQuery.Compose("", SearchQuery.Mode.RegularExpression, false, "", ["("]));
        Assert.Equal("/中文x\\b/", SearchQuery.Compose("中文x", SearchQuery.Mode.AllWords, true, ""));       // \b on the Latin side only
        Assert.Equal(1, Assert.Single(GlobalSearch.Run(s, "中文 | привет")).TermCounts[0]);
    }

    [Fact]
    public void Technical_fields_are_left_out_on_request_by_their_values()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        Assert.Equal(["media", "msg_id", "thread_id"], TechnicalColumns.Of(con, chat).Order());  // not account_id (text), not from (numbers in a "From")
        Assert.Null(s.SearchSkips(chat));
        Assert.Single(GlobalSearch.Run(s, "501"));
        s.SkipTechnical = true;
        Assert.Empty(GlobalSearch.Run(s, "501"));
        Assert.Empty(GlobalSearch.Run(s, "ref1"));
        Assert.Equal(1, Timeline.Query(s, 0, 10, filter: "hello").Total);

        Assert.True(TechnicalColumns.Technical("Note", ["d41d8cd98f00b204e9800998ecf8427e", "a3f0c1b2d4e5f60718293a4b5c6d7e8f"]));
        Assert.False(TechnicalColumns.Technical("Body", ["/see/this", "a/b"]));                 // a path-like message is a message
        Assert.True(TechnicalColumns.Technical("File path", ["/private/var/a.db", "/private/var/b.db"]));
        Assert.False(TechnicalColumns.Technical("File path", ["holiday photos", "/private/var/b.db"]));
    }

    [Fact]
    public void Searches_are_remembered_per_case_newest_first_and_results_tag_in_bulk()
    {
        using var s = CaseSession.Open(_c.Report);
        try
        {
            s.AddSearch("rome");
            s.AddSearch("hello | june");
            s.AddSearch("rome ");
            Assert.Equal(["rome", "hello | june"], s.SearchHistory);
            s.RemoveSearch("rome");
            Assert.Equal(["hello | june"], s.SearchHistory);
        }
        finally { s.ClearSearchHistory(); }
        Assert.Empty(s.SearchHistory);

        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        s.Tags.SetMany("get_chat", ArtifactQuery.MatchingRowIds(con, chat, "hello | june"), "Evidence");
        Assert.Equal([1L, 4L], s.Tags.ForTable("get_chat").Keys.Order());
        s.Tags.SetMany("get_chat", [1L], null);
        Assert.Equal([4L], s.Tags.ForTable("get_chat").Keys);

        // a file no record names is tagged by its path, beside the records (counted, listed, removable)
        var before = s.Tags.All().Count;
        s.Tags.SetFiles(["/sdcard/DCIM/a.jpg", "/sdcard/DCIM/b.jpg"], "Evidence");
        Assert.Equal("Evidence", s.Tags.FileTags()["SDCARD/DCIM/A.JPG"]);  // keyed by the path in the extraction, any case
        Assert.Equal(before + 2, s.Tags.All().Count);
        s.Tags.SetFiles(["/sdcard/DCIM/a.jpg", "/sdcard/DCIM/b.jpg"], null);
        Assert.Empty(s.Tags.FileTags());
    }

    [Fact]
    public void Media_know_every_message_they_came_with_earliest_first_and_their_file_dates()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var uses = MediaUses.Build(con, s.Manifest);
        Assert.Equal(["ref1", "ref2", "ref_evil"], uses.Keys.Order(StringComparer.Ordinal));
        var r1 = uses["ref1"];                                   // sent in row 2, received again in row 3
        Assert.Equal([(2L, "1", "Local User", (bool?)true, (long?)1714557660), (3L, "2", "+393333333333", false, 1714557720)],
            r1.Select(u => (u.RowId, u.Chat, u.Sender, u.Sent, u.Epoch)));
        Assert.Equal(("Received", "+393333333333"), (uses["ref2"].Single().Direction, uses["ref2"].Single().Sender));
        Assert.DoesNotContain(r1, u => u.Group);                 // chat ids "1" and "2" are not group ids
        var media = new MediaResolver(s);
        Assert.Equal((1714557600L, 1714557700L), (media.Get(con, "ref2")!.Created, media.Get(con, "ref2")!.Modified)); // ms scaled to s
        Assert.Null(media.Get(con, "ref1")!.Created);            // 0: unknown
    }

    [Fact]
    public void A_chat_account_is_named_by_what_identifies_it_and_unidentified_when_nothing_does()
    {
        Assert.Equal("@someone (42)", ConversationBuilder.AccountTitle("42", "@someone"));
        Assert.Equal("42", ConversationBuilder.AccountTitle("42", ""));
        Assert.Equal("Some Name", ConversationBuilder.AccountTitle("", "Some Name"));
        Assert.Equal("Unidentified Account", ConversationBuilder.AccountTitle("", ""));
    }

    [Fact]
    public void Files_with_the_same_bytes_are_grouped_by_size_then_hash()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["sent.jpg"] = [1, 2, 3], ["received.jpg"] = [1, 2, 3], ["other.jpg"] = [1, 2, 4], ["alone.jpg"] = [9], ["empty.jpg"] = [], ["empty2.jpg"] = [],
        };
        var groups = MediaUses.SameContent(files.Keys.Append("gone.jpg"), f => files.TryGetValue(f, out var b) ? b.Length : 3,
            f => files.TryGetValue(f, out var b) ? new MemoryStream(b) : throw new FileNotFoundException(f));
        Assert.Equal(["received.jpg", "sent.jpg"], Assert.Single(groups).Order(StringComparer.Ordinal)); // same size, other bytes, empty or unreadable: apart
    }

    [Fact]
    public void Geo_pairs_columns_by_name_and_drops_invalid_points()
    {
        using var s = CaseSession.Open(_c.Report);
        var trips = s.Manifest.Artifacts.Single(a => a.TableName == "get_trips");
        var pairs = GeoExtractor.GeoPairs(trips);
        Assert.Equal(2, pairs.Count);                         // "Long Name" is not a longitude
        Assert.Equal("To Longitude", pairs[1].Lon.Display);
        Assert.Single(GeoExtractor.GeoArtifacts(s.Manifest));
        using var con = s.OpenDb();
        var pts = GeoExtractor.Extract(con, trips);
        Assert.Equal(2, pts.Count);                           // 0,0 / non-numeric / out of range dropped
        Assert.Contains(pts, p => p.Lat == 41.9028 && p.Lon == 12.4964);
        // one record from Latitude to To Latitude: a route, Milan then Rome
        Assert.Equal([(45.4642, 1), (41.9028, 2)], pts.Select(p => (p.Lat, p.Step ?? 0)));
    }

    static string[]? Route(params string[] headers) => GeoExtractor.RouteOrder(GeoExtractor.GeoPairs(new ArtifactInfo
        { Category = "c", Name = "n", TableName = "t", Columns = [.. headers.Select((h, i) => new ColumnInfo($"c{i}", h, null))] }))?.Select(p => p.Lat.Display).ToArray();

    [Fact]
    public void A_record_is_a_route_only_when_its_pair_headers_name_a_start_or_an_end()
    {
        // ALEAPP googleMapsGmm, LEXIS WhatsApp live location, LEXIS Maps Sync: unnamed pairs go between start and end
        Assert.Equal(["Latitude", "To Latitude"], Route("Latitude", "Longitude", "To Latitude", "To Longitude")!);
        Assert.Equal(["Shared Latitude/Starting Latitude (Live Location)", "Final Live Latitude"],
            Route("Shared Latitude/Starting Latitude (Live Location)", "Shared Longitude/Starting Longitude (Live Location)", "Final Live Latitude", "Final Live Longitude")!);
        Assert.Equal(["Journey From Latitude", "Latitude", "Latitude1", "Journey To Latitude"],
            Route("Latitude", "Longitude", "Latitude1", "Longitude1", "Journey To Latitude", "Journey To Longitude", "Journey From Latitude", "Journey From Longitude")!);
        // photos: the asset's and the moment's positions, the EXIF and the database's; a single pair
        Assert.Null(Route("zAsset-Latitude-47", "zAsset-Longitude-49", "zExtAttr-Latitude-48", "zExtAttr-Longitude-50"));
        Assert.Null(Route("Latitude", "Longitude", "Moment Approx Latitude", "Moment Approx Longitude"));
        Assert.Null(Route("DB Latitude", "DB Longitude", "Latitude", "Longitude"));
        Assert.Null(Route("To Latitude", "To Longitude"));
        Assert.Null(Route("Photo Latitude", "Photo Longitude", "Address Latitude", "Address Longitude")); // "to" only as a word
    }

    [Fact]
    public void A_record_with_only_unnamed_positions_is_not_a_route()
    {
        // LEXIS Maps Sync: Latitude and Latitude1 are two entities' columns; the journey's From and To make the route
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE t(la, lo, la1, lo1, fla, flo, tla, tlo);" +
                "INSERT INTO t VALUES (45.1, 9.1, 45.2, 9.2, NULL, NULL, NULL, NULL);" +   // unnamed only: no route
                "INSERT INTO t VALUES (NULL, NULL, NULL, NULL, 41.9, 12.5, 43.7, 11.2);";  // From then To
            cmd.ExecuteNonQuery();
        }
        string[] h = ["Latitude", "Longitude", "Latitude1", "Longitude1", "Journey From Latitude", "Journey From Longitude", "Journey To Latitude", "Journey To Longitude"];
        var a = new ArtifactInfo { Category = "c", Name = "Maps Sync", TableName = "t",
            Columns = [.. new[] { "la", "lo", "la1", "lo1", "fla", "flo", "tla", "tlo" }.Select((c, i) => new ColumnInfo(c, h[i], null))] };
        var pts = GeoExtractor.Extract(con, a);
        Assert.Equal([(45.1, 0), (45.2, 0), (41.9, 1), (43.7, 2)], pts.Select(p => (p.Lat, p.Step ?? 0)));
        // a route's points are positions the record names, not where the device was: said in the label
        Assert.Equal([false, false, true, true], pts.Select(p => p.Cited));
        Assert.StartsWith("Position named in the record", pts[2].Label);
    }

    [Fact]
    public void A_position_label_shows_the_accuracy_the_record_states()
    {
        // invented values in the shape of a location table: a cell fix 1500 m wide
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE t(la, lo, s, a1, a2, a3, acc); INSERT INTO t VALUES (45.1, 9.1, 'cell', 'x', 'y', 'z', 1500);";
            cmd.ExecuteNonQuery();
        }
        string[] h = ["Latitude", "Longitude", "Source", "A", "B", "C", "Horizontal Accuracy"];
        var a = new ArtifactInfo { Category = "c", Name = "Locations", TableName = "t",
            Columns = [.. new[] { "la", "lo", "s", "a1", "a2", "a3", "acc" }.Select((c, i) => new ColumnInfo(c, h[i], null))] };
        var p = Assert.Single(GeoExtractor.Extract(con, a));
        Assert.Equal("cell | x | y | Horizontal Accuracy: 1500", p.Label);
        Assert.False(p.Cited);
    }

    [Fact]
    public void Tags_live_outside_the_evidence_database()
    {
        var dbHash = Sha(Path.Combine(_c.Report, "_lava_artifacts.db"));
        using (var s = CaseSession.Open(_c.Report))
        {
            s.Tags.Set("get_chat", 2, "Evidence", "formula text");
            s.Tags.Set("get_chat", 2, "Suspicious", "updated");
            s.Tags.Set("get_trips", 1, "Important");
            Assert.Equal("Suspicious", s.Tags.ForTable("get_chat")[2].Tag);
            Assert.Equal(2, s.Tags.All().Count);
            s.Tags.Remove("get_trips", 1);
            Assert.Single(s.Tags.All());
            using var con = s.OpenDb();
            Assert.NotEmpty(GlobalSearch.Run(s, "Rome"));
        }
        Assert.Equal(dbHash, Sha(Path.Combine(_c.Report, "_lava_artifacts.db")));
        Assert.True(File.Exists(Path.Combine(_c.Report, TagStore.FileName)));
    }

    [Fact]
    public void Csv_quotes_and_neutralises_formulas()
    {
        Assert.Equal("'=cmd|calc", CsvExporter.Cell("=cmd|calc"));
        Assert.Equal(("+39 333 1234567", "-12.5", "'+1+cmd|calc", "'-", "'@x"),
            (CsvExporter.Cell("+39 333 1234567"), CsvExporter.Cell("-12.5"), CsvExporter.Cell("+1+cmd|calc"), CsvExporter.Cell("-"), CsvExporter.Cell("@x")));
        Assert.Equal("\"a,\"\"b\"\"\"", CsvExporter.Cell("a,\"b\""));
        Assert.Equal("plain", CsvExporter.Cell("plain"));
    }

    [Fact]
    public void Json_export_writes_each_row_keyed_by_column()
    {
        using var s = CaseSession.Open(_c.Report);
        var a = s.Manifest.Artifacts.First(x => x.Name == "Chat Messages");
        var path = Path.Combine(_c.Root, "x.json");
        using (var con = s.OpenDb())
            JsonExporter.Write(path, [new ExportSection(a.Name, ArtifactQuery.ExistingColumns(con, a), ArtifactQuery.All(con, a), null, a, "f")]);
        var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)).RootElement[0];
        Assert.Equal(("Chat Messages", "f"), (doc.GetProperty("artifact").GetString(), doc.GetProperty("filter").GetString()));
        Assert.Contains(doc.GetProperty("rows").EnumerateArray(), r => r.GetProperty("Body").GetString() == "=cmd|calc");
    }

    [Theory]
    [InlineData("WeChat - Messages", "WeChat", "Messages › Instant Messages")]
    [InlineData("SMS Messages", "SMS & MMS", "Messages › SMS / MMS")]
    [InlineData("FCM Dump", "Firebase Cloud Messaging", "Application › Notifications")]
    [InlineData("Call logs", "Call Logs", "Calls › Call Log")]
    [InlineData("Calendar - Events", "Calendar", "Calendar › Calendar")]
    [InlineData("WeChat - Payments", "WeChat", "Finance & Purchase › Transfers & Payments")]
    [InlineData("bunq - Account Holders", "bunq", "Finance & Purchase › Transfers & Payments")]
    [InlineData("Google Password Manager - Saved Logins", "Accounts", "User Accounts & Details › Passwords")]
    [InlineData("WeChat - Shared Locations", "WeChat", "Location Related › Locations")]
    [InlineData("Gmail - App Emails", "Email", "Messages › Emails")]
    [InlineData("Web Visits", "Chromium", "Search & Web › Web History")]
    [InlineData("Chrome - Cookies", "Chromium", "Search & Web › Cookies")]
    [InlineData("WiFi Config Store", "WiFi Profiles", "Networks & Connections › Wireless Networks")]
    [InlineData("MMKV - Recovered Records", "MMKV", "Other › Other")]
    [InlineData("Biome - App Intents", "Biome", "Application › Application Usage")]
    [InlineData("PowerLog - Device Wake", "PowerLog", "System & Logs › Logs & Events")]
    [InlineData("Spotify - Tracks", "Spotify", "Media › Audio")]
    [InlineData("Biome - Battery Level", "Biome", "System & Logs › Logs & Events")]
    [InlineData("Biome - Audio Route", "Biome", "Media › Audio")]
    [InlineData("Dynamic Code Loading - Loaded Files", "Android System", "Application › Installed Applications")]
    [InlineData("Disk Stats - App Sizes at Last Query", "Android System", "Application › Installed Applications")]
    [InlineData("Network Policy - App Policies", "Network Usage", "Networks & Connections › Network Usage")]
    public void Artifacts_sort_into_groups_and_types(string name, string category, string expected)
    {
        var a = new ArtifactInfo { Category = category, Name = name, TableName = "t", Columns = [] };
        var (group, type) = MacroCategories.Classify(a);
        Assert.Equal(expected, $"{group.Name} › {type}");
    }

    [Fact]
    public void Applications_group_categories_reading_one_app_folder()
    {
        static ArtifactInfo A(string cat, string name, string src) => new() { Category = cat, Name = name, TableName = name, Columns = [], SourcePath = src };
        Assert.Equal("com.tencent.mm", MacroCategories.AppOf("/data/data/com.tencent.mm/MicroMsg/x.db"));
        Assert.Equal("com.whatsapp", MacroCategories.AppOf("/storage/emulated/0/Android/media/com.whatsapp/WhatsApp/Media/a.jpg"));
        Assert.Equal("ABC-1", MacroCategories.AppOf("/private/var/mobile/Containers/Shared/AppGroup/ABC-1/ChatStorage.sqlite"));
        Assert.Null(MacroCategories.AppOf("/data/data/com.android.providers.contacts/databases/contacts2.db")); // system store
        Assert.Null(MacroCategories.AppOf("/data/data/com.google.android.gms/databases/x.db"));
        Assert.Null(MacroCategories.AppOf("/data/system/packages.xml"));
        Assert.Null(MacroCategories.AppOf("/data/data/com.samsung.android.providers.contacts/databases/calllog.db"));
        Assert.Null(MacroCategories.AppOf("/data/data/com.sec.android.provider.logsprovider/databases/logs.db"));
        Assert.Equal("com.acme.weatherprovider", MacroCategories.AppOf("/data/data/com.acme.weatherprovider/databases/w.db")); // an app, whatever its name
        Assert.Equal("com.android.chrome", MacroCategories.AppOf("/data/data/com.android.chrome/app_chrome/Default/History"));
        var apps = MacroCategories.Applications([
            A("Chromium", "History", "Dump/data/data/com.android.chrome/app_chrome/Default/History"),
            A("Chromium", "Cookies", "Dump/data/data/com.android.chrome/app_chrome/Default/Cookies"),
            A("Chrome Sync", "Sync", "Dump/data/data/com.android.chrome/app_chrome/Default/Sync Data/x"),
            A("SQLite Journaling", "Journals", "Dump/data/data/com.a.b/databases/x-wal\nDump/data/data/com.c.d/databases/y-wal"),
            A("Contacts", "Contacts", "Dump/data/data/com.android.providers.contacts/databases/contacts2.db"),
            A("WeChat", "Messages", "Dump/data/data/com.tencent.mm/MicroMsg/EnMicroMsg.db"),
            A("Call Logs", "Call Logs", "Dump/data/data/com.vendor.dialer/databases/calls.db"), // a kind of data, not an app
        ]);
        Assert.Equal(["Chromium", "WeChat"], apps.Select(x => x.Name));  // largest category names the app
        Assert.Equal(3, apps[0].Artifacts.Count);                         // Chrome Sync joins Chromium: same folder
    }

    [Fact]
    public void Applications_give_a_category_reading_apps_of_one_developer_to_each()
    {
        static ArtifactInfo A(string cat, string name, string src) => new() { Category = cat, Name = name, TableName = name, Columns = [], SourcePath = src };
        var apps = MacroCategories.Applications([
            A("Facebook Messenger", "Chats", "D/data/data/com.facebook.katana/databases/msys_database_1\nD/data/data/com.facebook.orca/databases/msys_database_2"),
            A("Facebook Messenger", "Contacts", "D/data/data/com.facebook.katana/databases/msys_database_1"),
            A("WhatsApp", "Messages", "D/data/data/com.whatsapp/databases/msgstore.db\nD/data/data/com.whatsapp.w4b/databases/msgstore.db"),
            A("WhatsApp", "User Profile", "D/data/data/com.whatsapp.w4b/shared_prefs/startup_prefs.xml"),
            A("WhatsApp", "Backups", "D/sdcard/WhatsApp/Databases/msgstore.db.crypt14"),                       // no app folder: both apps
            A("ExoPlayer Cache", "Cache", "D/data/data/com.facebook.katana/cache/a\nD/data/data/com.facebook.orca/cache/b"), // one artifact: a scanner
            A("MMKV", "One", "D/data/data/com.coloros.a/files/mmkv/x"), A("MMKV", "Two", "D/data/data/com.oppo.b/files/mmkv/y"), // two developers
        ]);
        string[] Of(string app) => [.. apps.Single(x => x.App == app).Artifacts.Select(a => a.Name)];
        Assert.Equal(["com.facebook.katana", "com.facebook.orca", "com.whatsapp", "com.whatsapp.w4b"], apps.Select(x => x.App).Order());
        Assert.Equal(["Chats", "Contacts"], Of("com.facebook.katana"));
        Assert.Equal(["Chats"], Of("com.facebook.orca"));                // Contacts reads only katana's folder
        Assert.Equal(["Messages", "Backups"], Of("com.whatsapp"));
        Assert.Equal(["Messages", "User Profile", "Backups"], Of("com.whatsapp.w4b"));
    }

    [Fact]
    public void Chat_messages_carry_the_locations_a_sibling_artifact_keeps_by_message_id()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"Contacts\": [{", """
            "Places": [{"artifact_key": "get_places", "name": "Shared Locations", "tablename": "get_places", "module": "chat",
              "column_map": {"lat": "Latitude", "lon": "Longitude", "mid": "Message ID"}, "record_count": 2}],
            "Contacts": [{
            """));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE get_places (lat TEXT, lon TEXT, mid TEXT); INSERT INTO get_places VALUES ('45.4642','9.19','502'), ('0','0','503');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var ms = ConversationBuilder.Build(con, s, chat, 100).Conversations.SelectMany(c => c.Messages).ToList();

        var shared = Assert.Single(ms, m => m.Location is not null);
        Assert.Equal("=cmd|calc", shared.Text);                     // message 502; 503's 0,0 is no position
        Assert.Equal("45.4642, 9.19", shared.LocationText);
        Assert.Equal(("get_places", 1L), (shared.Location!.TableName, shared.Location.RowId));
        var page = Path.Combine(_c.Root, "loc.html");
        ChatHtmlExporter.Write(page, s, chat, ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1"));
        Assert.Contains("Location 45.4642, 9.19 (Shared Locations, record 1)", File.ReadAllText(page));
    }

    [Fact]
    public void An_attachment_whose_file_the_report_lacks_is_shown_with_its_recorded_values_and_counts_as_media()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}",
            "\"account_id\": \"Account ID\", \"kind\": \"Message Type\", \"lp\": \"Local Path To Media\", \"sz\": \"Media File Size\", \"act\": \"Action Data\", \"fp\": \"File Path\", \"at\": \"Attachment Type\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN kind TEXT; ALTER TABLE get_chat ADD COLUMN lp TEXT; ALTER TABLE get_chat ADD COLUMN sz TEXT; ALTER TABLE get_chat ADD COLUMN act TEXT;" +
                              "ALTER TABLE get_chat ADD COLUMN fp TEXT; ALTER TABLE get_chat ADD COLUMN at TEXT;" +
                              "UPDATE get_chat SET kind = 'Text', sz = '0';" +
                              "INSERT INTO get_chat VALUES (1714557700,'1','look','Received','+393331111111',NULL,'601','acc1','Picture','Media/IMG-1.jpg','2048',NULL,NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557710,'1','￼','Received','+393331111111',NULL,'602','acc1','Picture','Media/IMG-2.jpg','N/A',NULL,NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557720,'1','caption','Received','+393331111111',NULL,'603','acc1','9',NULL,NULL,'File: report.pdf (MIME: application/pdf)',NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557730,'1','','Received','+393331111111',NULL,'604','acc1','9',NULL,NULL,'File: notes.txt',NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557740,'1','','Received','+393331111111',NULL,'605','acc1','Picture',NULL,'-1',NULL,NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557750,'1','hello','Received','+393331111111',NULL,'606','acc1','Text',NULL,NULL,NULL,'Dump\\data\\data\\com.example.chat\\databases\\chat.db',NULL);" +
                              "INSERT INTO get_chat VALUES (1714557780,'1','','Received','+393331111111',NULL,'609','acc1','9',NULL,NULL,NULL,'Download/report.pdf','file');" +
                              "INSERT INTO get_chat VALUES (1714557760,'1','','Received','+393331111111',NULL,'607','acc1','9',NULL,NULL,NULL,NULL,'location');" +
                              "INSERT INTO get_chat VALUES (1714557770,'1','￼ ￼ ','Received','+393331111111',NULL,'608','acc1','Picture',NULL,NULL,NULL,NULL,NULL);");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var ms = ConversationBuilder.Build(con, s, chat, 100).Conversations.SelectMany(c => c.Messages).ToDictionary(m => m.MessageId);

        // beside its text: the path and size the record stores, with their columns, and that the file is not in the report
        Assert.Equal("Local Path To Media: Media/IMG-1.jpg · Media File Size: 2048 · file not in the report", ms["601"].Attachment);
        Assert.Equal("look", ms["601"].Text);
        // iOS's U+FFFC is no text; "N/A" no size
        Assert.Equal(("", "Local Path To Media: Media/IMG-2.jpg · file not in the report", ""), (ms["602"].Text, ms["602"].Attachment, ms["602"].Placeholder));
        // a media descriptor is the attachment, beside a caption or alone: not text, and counted as media
        Assert.Equal("File: report.pdf (MIME: application/pdf) · file not in the report", ms["603"].Attachment);
        Assert.Equal(("", "File: notes.txt · file not in the report"), (ms["604"].Text, ms["604"].Attachment));
        // the source file the row was read from (ChatGPT's File Path) and a type that is no file ("location") make no line;
        // a File Path naming another file is the attachment, its type beside it
        Assert.Equal(("hello", ""), (ms["606"].Text, ms["606"].Attachment));
        Assert.Equal("", ms["607"].Attachment);
        Assert.Equal("File Path: Download/report.pdf · Attachment Type: file · file not in the report", ms["609"].Attachment);
        // U+FFFC with spaces is no text either
        Assert.Equal(("", "Picture · no text in the report"), (ms["608"].Text, ms["608"].Placeholder));
        // a type alone is no attachment: a text message has one too
        Assert.Equal(("", "Picture · no text in the report"), (ms["605"].Attachment, ms["605"].Placeholder));
        // a resolved file is the media, not an attachment line; a text message has none
        Assert.Equal("", ms["502"].Attachment);
        Assert.Equal("", ms["501"].Attachment);

        var page = Path.Combine(_c.Root, "att.html");
        ChatHtmlExporter.Write(page, s, chat, ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1"));
        Assert.Contains("Local Path To Media: Media/IMG-1.jpg · Media File Size: 2048 · file not in the report", System.Net.WebUtility.HtmlDecode(File.ReadAllText(page)));
    }

    [Fact]
    public void A_bubble_with_empty_text_shows_the_content_column()
    {
        // WhatsApp Android: LEXIS_WhatsApp's Content column describes what a textless message carried (contact card, poll…)
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"ct\": \"Content\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN ct TEXT;" +
                   "INSERT INTO get_chat VALUES (1714557700,'1','','Received','+393331111111',NULL,'701','acc1','Contact card: Mario');" +
                   "INSERT INTO get_chat VALUES (1714557710,'1','hi','Received','+393331111111',NULL,'702','acc1','Poll: lunch?');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var ms = ConversationBuilder.Build(con, s, chat, 100).Conversations.SelectMany(c => c.Messages).ToDictionary(m => m.MessageId);
        Assert.Equal("Contact card: Mario", ms["701"].Text);
        Assert.Equal("hi", ms["702"].Text);   // a message's own text comes first
    }

    [Fact]
    public void System_messages_are_marked_and_an_empty_record_is_not_an_empty_bubble()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"kind\": \"Message Type\", \"call\": \"Call Result\", \"sysev\": \"System Event\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN kind TEXT; ALTER TABLE get_chat ADD COLUMN call TEXT; ALTER TABLE get_chat ADD COLUMN sysev TEXT; UPDATE get_chat SET kind = 'Text';" +
                              "INSERT INTO get_chat VALUES (1714557700,'1',NULL,'Sent','+393332222222',NULL,'505','acc1','System Message',NULL,NULL);" +
                              "INSERT INTO get_chat VALUES (1714557710,'1','','Received','+393331111111',NULL,'506','acc1','Text','','');" +
                              "INSERT INTO get_chat VALUES (1714557720,'1','','Sent','+393332222222',NULL,'507','acc1','59','Outgoing voice call · Not answered (outcome 1) · 00:00:00','');" +
                              "INSERT INTO get_chat VALUES (1714557730,'1','','Received','+393331111111',NULL,'508','acc1','10','','End-to-end encryption notice');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
        var sys = one.Messages.Single(m => m.MessageId == "505");
        Assert.True(sys.IsSystem);
        Assert.Equal(1714557700, sys.Epoch);   // the chat's date filter compares this, not the shown "(UTC+01:00)" text
        Assert.Equal(("505", "System message · no text in the report"), (sys.MessageId, sys.Placeholder));
        Assert.Equal("Text · no text in the report", one.Messages.Single(m => m.MessageId == "506").Placeholder);
        Assert.Equal("", one.Messages.Single(m => m.MessageId == "501").Placeholder);
        var call = one.Messages.Single(m => m.MessageId == "507");
        Assert.Equal(("Outgoing voice call · Not answered (outcome 1) · 00:00:00", true, false), (call.Text, call.IsSent, call.IsSystem));
        var ev = one.Messages.Single(m => m.MessageId == "508");
        Assert.Equal(("System Message: End-to-end encryption notice", true), (ev.Text, ev.IsSystem));
        var page = Path.Combine(_c.Root, "sys.html");
        ChatHtmlExporter.Write(page, s, chat, one);
        Assert.Contains("<div class=\"msg sys\">", File.ReadAllText(page));
    }

    [Fact]
    public void A_TikTok_message_with_no_text_shows_its_local_response_and_shared_content_named_by_column()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"lr\": \"Local Response\", \"cdn\": \"Content Display Name\", \"curl\": \"Content URL\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN lr TEXT; ALTER TABLE get_chat ADD COLUMN cdn TEXT; ALTER TABLE get_chat ADD COLUMN curl TEXT;" +
                   "INSERT INTO get_chat VALUES (86400,'1',NULL,'Received','user_a',NULL,'601','acc1','Tap the emoji to play {{key1}}',NULL,NULL);" +
                   "INSERT INTO get_chat VALUES (86410,'1','','Received','user_a',NULL,'602','acc1',NULL,'A video','https://example.test/v/1');" +
                   "INSERT INTO get_chat VALUES (86420,'1','hello','Sent','user_b',NULL,'603','acc1','tip','name','https://example.test/v/2');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var ms = ConversationBuilder.Build(con, s, chat, 100).Conversations.SelectMany(c => c.Messages).ToDictionary(m => m.MessageId);
        Assert.Equal("Local Response: Tap the emoji to play {{key1}}", ms["601"].Text);
        Assert.Equal("Content Display Name: A video · Content URL: https://example.test/v/1", ms["602"].Text);
        Assert.Equal("hello", ms["603"].Text);   // a message's own text comes first
    }

    [Fact]
    public void A_textless_call_reads_its_kind_and_named_call_fields_and_no_value_flags_are_left_out()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"ct\": \"Chat Type\", \"mt\": \"Message Type\", \"dur\": \"Call Duration (seconds)\", \"vo\": \"View Once\", \"att\": \"Attachment(s)\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN ct TEXT; ALTER TABLE get_chat ADD COLUMN mt TEXT; ALTER TABLE get_chat ADD COLUMN dur TEXT; ALTER TABLE get_chat ADD COLUMN vo TEXT; ALTER TABLE get_chat ADD COLUMN att TEXT;" +
                   "INSERT INTO get_chat VALUES (86400,'1',NULL,'Received','user_a',NULL,'701','acc1','One-on-one','Call','95','No',NULL);" +
                   "INSERT INTO get_chat VALUES (86410,'1',NULL,'Received','user_a',NULL,'702','acc1',NULL,NULL,'0','No',NULL);" +
                   "INSERT INTO get_chat VALUES (86420,'1',NULL,'Sent','user_b',NULL,'703','acc1',NULL,'Message',NULL,NULL,'IMG_1.jpg (https://cdn.example.test/a/IMG_1.jpg)');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var ms = ConversationBuilder.Build(con, s, chat, 100).Conversations.SelectMany(c => c.Messages).ToDictionary(m => m.MessageId);
        Assert.Equal("Call · Call Duration (seconds): 95", ms["701"].Text);   // the message's type, not the chat's
        Assert.Equal("Call", ms["701"].Kind);
        Assert.Equal("", ms["702"].Text);                       // a zero duration and a "No" flag say nothing
        Assert.Equal("No text in the report", ms["702"].Placeholder);
        Assert.Contains("file not in the report", ms["703"].Attachment);   // Discord's Attachment(s) names the file
        Assert.Equal("", ms["703"].Placeholder);
    }

    [Fact]
    public void A_whatsapp_row_without_text_shows_its_content_in_the_bubble()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"kind\": \"Message Type\", \"content\": \"Content\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN kind TEXT; ALTER TABLE get_chat ADD COLUMN content TEXT;" +
                              "INSERT INTO get_chat VALUES (1714557700,'1','','Received','+393331111111',NULL,'509','acc1','Deleted For Everyone','Deleted for everyone at 2023-11-14 22:13:20 UTC');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
        Assert.Equal("Deleted for everyone at 2023-11-14 22:13:20 UTC", one.Messages.Single(m => m.MessageId == "509").Text);
        var page = Path.Combine(_c.Root, "content.html");
        ChatHtmlExporter.Write(page, s, chat, one);
        Assert.Contains("Deleted for everyone at 2023-11-14 22:13:20 UTC", File.ReadAllText(page));
    }

    [Fact]
    public void Whatsapp_quote_and_reactions_are_in_the_bubble_and_the_report()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}",
            "\"account_id\": \"Account ID\", \"quoted_sender\": \"Quoted Sender\", \"quoted_message\": \"Quoted Message\", \"reactions\": \"Reactions\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN quoted_sender TEXT; ALTER TABLE get_chat ADD COLUMN quoted_message TEXT; ALTER TABLE get_chat ADD COLUMN reactions TEXT;" +
                   "INSERT INTO get_chat VALUES (1714557700,'1','Sure','Received','+393331111111',NULL,'509','acc1','Self','Lunch?','👍 Self; ❤ +393331111111');");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
        var m = one.Messages.Single(x => x.MessageId == "509");
        Assert.Equal(("Self: Lunch?", "👍 Self; ❤ +393331111111"), (m.QuoteText, m.Reactions));
        Assert.DoesNotContain("Reactions", m.Extra);
        var page = Path.Combine(_c.Root, "reactions.html");
        ChatHtmlExporter.Write(page, s, chat, one);
        Assert.Contains("Reactions: " + System.Net.WebUtility.HtmlEncode("👍 Self; ❤ +393331111111"), File.ReadAllText(page));
    }

    [Fact]
    public void Chat_report_links_replies_marks_records_and_carries_tags_only_when_asked()
    {
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("\"account_id\": \"Account ID\"}", "\"account_id\": \"Account ID\", \"reply\": \"Reply To Message ID\"}"));
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("ALTER TABLE get_chat ADD COLUMN reply TEXT; UPDATE get_chat SET reply = '501' WHERE msg_id = '502'; UPDATE get_chat SET reply = '999' WHERE msg_id = '503';");
        }
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var chats = ConversationBuilder.Build(con, s, chat, 100).Conversations;
        var one = chats.Single(c => c.Key == "1");
        var reply = one.Messages.Single(m => m.MessageId == "502");
        Assert.Same(one.Messages.Single(m => m.MessageId == "501"), reply.ReplyTo);
        Assert.Equal("+393331111111: Hello 100% sure", reply.QuoteText);
        Assert.Equal("Reply to message 999 (not in this chat)", chats.Single(c => c.Key == "2").Messages.Single(m => m.MessageId == "503").QuoteText);

        s.Tags.Set("get_chat", 1, "Relevant", "check sender");
        string Page(ChatExportOptions? o)
        {
            var p = Path.Combine(_c.Root, $"r{Guid.NewGuid():N}.html");
            ChatHtmlExporter.Write(p, s, chat, one, null, o);
            return File.ReadAllText(p);
        }
        var plain = Page(null);
        Assert.Contains("<a href=\"#r1\"", plain);                       // the quote links to the quoted message's row
        Assert.Contains("id=\"r2\"", plain);
        Assert.Contains(" &#183; Message ID 502</div>", plain); // record reference: the source's own identifiers
        Assert.Contains("Not included", plain);
        Assert.DoesNotContain("Relevant", plain);
        Assert.DoesNotContain("class=\"chat telegram\"", plain);
        Assert.True(plain.IndexOf("Evidence and report", StringComparison.Ordinal) < plain.IndexOf("Participants", StringComparison.Ordinal));

        var tagged = Page(new ChatExportOptions(ChatTheme.Telegram, TagsAndNotes: true));
        Assert.Contains("Examiner tag: Relevant · Note: check sender", tagged);
        Assert.Contains("Included (1 tagged messages)", tagged);
        Assert.Contains("class=\"chat telegram\"", tagged);
        Assert.Contains("class=\"av\"", tagged);
    }

    [Fact]
    public void The_newest_transcription_of_an_audio_goes_into_the_chat_page_and_the_portable_case()
    {
        string zip = Path.Combine(_c.Root, "heard.zip");
        var p = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        var key = AiText.Key("media", "ref1");
        using (var s = CaseSession.Open(_c.Report))
        {
            var store = AiStore.For(s);
            store.Save(p, "whisper-old", "Transcription", "Speech to text", "a.jpg " + key, "old words", [key], [], 0);
            var newest = store.Save(p, "whisper", "Transcription", "Speech to text", "a.jpg " + key, "new wrods", [key], [], 0);
            store.Revise(newest.Id, AiStore.Edit, "new words");
            var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
            ConversationItem one;
            using (var con = s.OpenDb()) one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
            var page = Path.Combine(_c.Root, "heard.html");
            ChatHtmlExporter.Write(page, s, chat, one);
            var html = File.ReadAllText(page);
            // in the facts beside the audio (Task 140)
            Assert.Contains("<td>Transcription</td><td>new words\n(AI transcription &#183; whisper, corrected by the examiner)</td>", html);
            Assert.DoesNotContain("old words", html);
            Assert.Contains("Included (1 audio)", html);
            PortableCase.Build(s, zip, new PortableSelection(Tables: new HashSet<string> { "get_chat" }), null);
        }
        using var pc = CaseSession.Open(zip);
        Assert.True(pc.Package!.Intact);
        var (r, text, edited) = AiStore.For(pc).Transcripts()[key];
        Assert.Equal(("whisper", "new words", true), (r.Model, text, edited));
        Assert.Single(AiStore.For(pc).Results("Transcription")); // only the newest travels
    }

    [Fact]
    public void An_ai_result_exports_with_numbered_citations_and_its_sources()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = AiStore.For(s);
        var p = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        store.Save(AiProvider.Manual, "examiner", "Translation", AiText.ManualPrompt("Italian"), "s", AiText.OneTranslation("[get_chat#1]", "ciao"), ["[get_chat#1]"], [], 0);
        var r = store.Save(p, "m", "Summary", "Summarise", "2 records", "A [get_chat#2] and [get_chat#1, get_chat#2].\nX [get_chat#99] \u0001",
                           ["[get_chat#1]", "[get_chat#2]"], ["[get_chat#99]"], 0);

        var x = AiResultExporter.Build(s, r);
        Assert.Equal("A [2] and [1, 2].\nX [3] \u0001", x.Body); // numbered in the order of the cited list, then the unverifiable
        Assert.Equal([1, 2, 3], x.Sources.Select(v => v.Number));
        Assert.Equal([true, true, false], x.Sources.Select(v => v.Verifiable));
        Assert.Contains(("Translation", "ciao (Italian · translation by the examiner)"), x.Sources[0].Fields);
        Assert.Contains(("Note", AiResultExporter.Caveat), x.Header);

        var html = Path.Combine(_c.Root, "r.html");
        AiResultExporter.WriteHtml(html, s, x);
        var page = File.ReadAllText(html);
        Assert.Contains("Cited but not among the records sent: not verifiable", page);
        Assert.DoesNotContain("<script", page);

        var docx = Path.Combine(_c.Root, "r.docx");
        AiResultExporter.WriteDocx(docx, x);
        using var zip = System.IO.Compression.ZipFile.OpenRead(docx);
        using var st = zip.GetEntry("word/document.xml")!.Open();
        var doc = System.Xml.Linq.XDocument.Load(st); // well-formed: the control byte from device data is left out
        Assert.Contains("A [2] and [1, 2].", doc.ToString());
        Assert.Contains(AiResultExporter.Caveat, doc.ToString());
    }

    [Fact]
    public void Task140_every_html_export_writes_beside_each_preview_what_lexis_shows_of_the_file()
    {
        using var s = CaseSession.Open(_c.Report);
        s.Tags.SetFiles(["/data/a.jpg"], "Relevant");
        AiStore.For(s).Save(new AiProvider("p", AiKind.OpenAi, "http://localhost:1"), "m", "Explanation", "Explain", "1 file",
                            "[media#ref1] a.jpg: a red car", ["[media#ref1]"], [], 0);
        var sha = Sha(Path.Combine(_c.Report, "media", "aaa.jpg")).ToLowerInvariant();
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.First(c => c.Messages.Any(m => m.Media.Any(md => md.RefId == "ref1")));
        var chatPage = Path.Combine(_c.Root, "facts-chat.html");
        ChatHtmlExporter.Write(chatPage, s, chat, one);

        // the artifact's own HTML export: its media column with the same facts
        var cols = ArtifactQuery.ExistingColumns(con, chat);
        Assert.Contains(cols, c => c.IsMedia);
        var tablePage = Path.Combine(_c.Root, "facts-table.html");
        HtmlReportExporter.Write(tablePage, s, [new ExportSection(chat.Name, cols, ArtifactQuery.All(con, chat), Artifact: chat)], "r");

        foreach (var page in new[] { chatPage, tablePage }.Select(File.ReadAllText))
        {
            Assert.Contains("<table class=\"facts\">", page);
            Assert.Contains(sha, page);                                  // the copy's hash, checked against the file read
            Assert.Contains("Source on the device", page);
            Assert.Matches("<td>(Sent|Received)</td><td>Chat Messages, record", page); // the message that sent or received it
            Assert.Contains("Relevant", page);                           // its tag
            Assert.Contains("AI: Explanation", page);                    // the AI analysis citing it
        }
    }

    [Fact]
    public void Files_export_with_verified_copies_a_card_each_sums_a_csv_and_a_checked_zip()
    {
        using var s = CaseSession.Open(_c.Report);
        s.Tags.SetFiles(["/data/a.jpg"], "Relevant");
        AiStore.For(s).Save(new AiProvider("p", AiKind.OpenAi, "http://localhost:1"), "m", "Explanation", "Explain", "1 file",
                            "[media#ref1] a.jpg: a red car", ["[media#ref1]"], [], 0);
        List<MediaRef> media;
        using (var con = s.OpenDb()) media = [.. new MediaResolver(s).All(con).Where(m => m.RefId is "ref1" or "ref_evil").OrderBy(m => m.RefId, StringComparer.Ordinal)];

        var dir = Path.Combine(_c.Root, "export");
        var r = FileExport.Write(dir, s, media, new FileExportOptions(Zip: true));

        Assert.Equal(1, r.Copied);
        Assert.Single(r.Missing); // the media whose path leaves the case is not copied, and said so
        var copy = Path.Combine(dir, "files", "00001_a.jpg");
        Assert.Equal(File.ReadAllBytes(Path.Combine(_c.Report, "media", "aaa.jpg")), File.ReadAllBytes(copy));
        var sums = File.ReadAllText(Path.Combine(dir, "SHA256SUMS"));
        Assert.Contains($"{Sha(copy).ToLowerInvariant()}  files/00001_a.jpg\n", sums);
        Assert.Contains("  index.html\n", sums);
        Assert.Contains("  items.csv\n", sums);
        var page = File.ReadAllText(Path.Combine(dir, "index.html"));
        Assert.Contains("Chat Messages, record", page); // the messages that carry it
        Assert.Contains("Relevant", page);
        Assert.Contains("AI: Explanation", page);
        Assert.Contains("red car", page);
        Assert.Contains("NOT EXPORTED", page);
        Assert.Equal(3, File.ReadAllLines(Path.Combine(dir, "items.csv")).Length);
        Assert.Equal(Sha(r.Zip!).ToLowerInvariant(), r.ZipSha256);
        using (var z = System.IO.Compression.ZipFile.OpenRead(r.Zip!)) Assert.Contains(z.Entries, e => e.FullName == "export/files/00001_a.jpg");

        Assert.Throws<IOException>(() => FileExport.Write(dir, s, media, new FileExportOptions())); // never over an earlier export

        var tagged = FileExport.OfPaths(s, ["data/a.jpg", "nowhere/z.jpg"]); // tagged paths: the case's media, else not in the case
        Assert.Equal("ref1", tagged[0].RefId);
        Assert.False(tagged[1].Exists);
    }

    [Fact]
    public void Reports_carry_each_records_newest_translation_under_it_when_asked_and_say_so()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var store = AiStore.For(s);
        var ai = store.Save(new AiProvider("p", AiKind.OpenAi, "http://localhost:1"), "m", "Translation", AiText.PromptOf(AiText.Translate("Italian", "")),
                            "s", "[get_chat#1]: ciao tradotto\n[get_chat#2]: altro", ["[get_chat#1]", "[get_chat#2]"], [], 0);
        store.Save(AiProvider.Manual, "examiner", "Translation", AiText.ManualPrompt("Italian", ai.Id), "s",
                   AiText.OneTranslation("[get_chat#2]", "mio testo"), ["[get_chat#2]"], [], 0);

        var tr = ExportTranslation.For(s, "get_chat");
        Assert.Equal(new ExportTranslation("ciao tradotto", "Italian · AI translation · m"), tr[1]);
        Assert.Equal(new ExportTranslation("mio testo", "Italian · translation by the examiner"), tr[2]);

        var one = ConversationBuilder.Build(con, s, chat, 100).Conversations.Single(c => c.Key == "1");
        string Page(bool? t)
        {
            var p = Path.Combine(_c.Root, $"t{Guid.NewGuid():N}.html");
            ChatHtmlExporter.Write(p, s, chat, one, null, new ChatExportOptions(Translations: t));
            return File.ReadAllText(p);
        }
        var with = Page(true);
        Assert.Contains("ciao tradotto<div class=\"by\">Italian &#183; AI translation &#183; m</div>", with);
        Assert.Contains("translated messages): under each message", with);
        var without = Page(false);
        Assert.DoesNotContain("ciao tradotto", without);
        Assert.Contains("Translations", without);
        Assert.DoesNotContain("<td>Translations</td>", Page(null)); // none to include: the page says nothing about them

        var cols = ArtifactQuery.ExistingColumns(con, chat);
        var csv = Path.Combine(_c.Root, "t.csv");
        CsvExporter.Write(csv, new ExportSection(chat.Name, cols, ArtifactQuery.All(con, chat), Artifact: chat, Translations: tr));
        var lines = File.ReadAllLines(csv);
        Assert.EndsWith(",Translation,Translated by", lines[0]);
        Assert.EndsWith(",ciao tradotto,Italian · AI translation · m", lines[1]);

        var html = Path.Combine(_c.Root, "t.html");
        HtmlReportExporter.Write(html, s, [new ExportSection(chat.Name, cols, ArtifactQuery.All(con, chat), Artifact: chat, Translations: tr)], "r", true);
        var page = File.ReadAllText(html);
        Assert.Contains("<td>Translations</td><td>Included", page);
        Assert.Contains($"<tr class=\"tr\"><td colspan=\"{cols.Count}\">mio testo<span class=\"by\">Italian &#183; translation by the examiner</span></td></tr>", page);
    }

    [Fact]
    public void Chat_export_writes_one_page_per_chat_with_participants_and_evidence_source()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var set = ConversationBuilder.Build(con, s, chat, 100);
        Assert.Equal(2, set.Conversations.Count);
        var dir = Directory.CreateDirectory(Path.Combine(_c.Root, "chats")).FullName;
        var (pages, failed) = ChatHtmlExporter.WriteEach(dir, s, chat, set.Conversations);
        Assert.Empty(failed);
        Assert.Equal(2, pages.Count);
        var one = File.ReadAllText(pages.Single(p => p.EndsWith("+393331111111 (1).html")));
        var two = File.ReadAllText(pages.Single(p => p.EndsWith("+393333333333 (2).html")));

        Assert.Contains("class=\"msg out\"", one);
        Assert.Contains("class=\"msg in\"", one);
        Assert.Contains("Device user (sent messages)", one);
        Assert.Contains("Matched: +393331111111 = Phone Number &quot;333 111 1111&quot; (national number, one international match) in Contacts", one);
        Assert.Contains("Anna Example", one);
        Assert.Contains("Source on the device: /data/b.png", one);    // contact picture, with its path on the phone
        Assert.Contains("2024-05-01 10:00:00", one);                    // first message in the header
        Assert.DoesNotContain("Matched:", two);                       // +393333333333 is held by two contacts: ambiguous
        Assert.Contains("2024-06-01", two);                             // last message of chat 2

        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("source db copy")));
        foreach (var page in new[] { one, two })
        {
            Assert.Contains("/data/data/com.example.chat/databases/chat.db", page);
            Assert.DoesNotContain("Dump/", page);
            Assert.Contains(sha, page);
            Assert.Contains("extraction.zip", page);
            Assert.DoesNotContain("C:/in/", page);                      // the examiner's paths stay out of the report
            Assert.Contains("class=\"pager\"", page);
            Assert.DoesNotContain("LEAPP module", page);               // processing origin is not the evidence origin
            Assert.DoesNotContain("get_chat #", page);
        }
        Assert.Contains("Message ID 502", one);
        Assert.Contains("(file not in case)", two);                     // ref_evil escapes the case and is never copied
        var files = Directory.GetFiles(Path.Combine(dir, "+393333333333 (2)_files"));
        Assert.Equal(2, files.Length);                                  // aaa.jpg once, bbb.png once
        Assert.DoesNotContain(files, f => f.EndsWith("win.ini"));
        Assert.Null(ContactDirectory.Key("12"));                        // too short to identify anyone
        Assert.Null(ContactDirectory.Key("123456"));                    // short number: a count or id, not a phone
        Assert.Equal("tel:331111111", ContactDirectory.TelKey("+39 333 111-1111"));
        var dirx = new ContactDirectory(con, s, chat);
        Assert.Null(dirx.Find("Anna Example"));                         // names are never matched, only identifiers
        Assert.Null(dirx.Find("5331111111"));                           // same last nine digits, different number
        Assert.Null(dirx.Find("+393333333333"));                        // two records hold it: ambiguous
        Assert.NotNull(dirx.Find("+393331111111"));
        Assert.Equal("_CON", ChatHtmlExporter.FileName("CON"));
        Assert.Equal("_NUL", ChatHtmlExporter.FileName("NUL" + new string(' ', 77) + "x")); // reserved only once cut to 80
        Assert.DoesNotContain(ChatHtmlExporter.FileName(new string('a', 79) + "😀"), char.IsSurrogate);

        var rows = Path.Combine(_c.Root, "rows.html");
        HtmlReportExporter.Write(rows, s, [new ExportSection(chat.Name, ArtifactQuery.ExistingColumns(con, chat),
            ArtifactQuery.All(con, chat, rowIds: [2]), Artifact: chat, Filter: "1 selected rows")], chat.Name);
        var r = File.ReadAllText(rows);
        Assert.Contains("=cmd|calc", r);
        Assert.DoesNotContain("Hello 100% sure", r);
        Assert.Contains("<img src=\"rows_files/", r);
    }

    [Fact]
    public void Recovered_records_are_marked_from_Recovered_or_In_Active_Database()
    {
        ColumnInfo C(string d) => new(d.ToLowerInvariant(), d, "text");
        Assert.Null(ConversationBuilder.RecoveredReader([C("Message"), C("Account ID")]));
        var rec = ConversationBuilder.RecoveredReader([C("Message"), C("Recovered")])!;
        Assert.Equal("Deleted · recovered from backup: Deleted: recovered from backup x.crypt15", rec(["hi", "Deleted: recovered from backup x.crypt15"]));
        Assert.Equal("", rec(["hi", null]));
        Assert.Equal("", rec(["hi", "No"]));
        var act = ConversationBuilder.RecoveredReader([C("Message"), C("Backup"), C("In Active Database")])!;
        Assert.Equal("Not in the active database (as recorded)", act(["hi", "WhatsApp: x", "No"])); // never "Deleted"
        Assert.Equal("", act(["hi", "WhatsApp: x", "Yes"]));
        Assert.Equal("Recovered: /data/x.db", ConversationBuilder.RecoveredReader([C("Recovered From")])!(["/data/x.db"]));
        // LEAPP Record Origin: Live is no mark, the others carry their method and location; LEXIS's Recovered comes first
        var origin = ConversationBuilder.RecoveredReader([C("Message"), C("Record Origin"), C("Recovery Method"), C("Recovery Location")])!;
        Assert.Equal("", origin(["hi", "Live", "", ""]));
        Assert.Equal("Recovered · WAL committed states · states 2-5", origin(["hi", "Recovered", "WAL committed states", "states 2-5"]));
        Assert.Equal("", origin(["hi", "Earlier version", null, ""])); // an edit, not a recovered record (spec 2026-11-03)
        var both = ConversationBuilder.RecoveredReader([C("Message"), C("Record Origin"), C("Recovered")])!;
        Assert.Equal("Deleted: carved", both(["hi", "Recovered", "Deleted: carved"]));
        Assert.Equal("Recovered", both(["hi", "Recovered", ""]));
    }

    [Fact]
    public void Coordinates_kept_as_stored_in_an_unsourced_scale_are_not_plotted()
    {
        // ALEAPP's Google Maps destination history: integers whose scale LEAPP does not source; no guessed division
        Assert.Null(GeoExtractor.Coord(45123456L, -9500000L));
        Assert.Equal((45.5, 9.25), GeoExtractor.Coord("45.5", 9.25)!.Value);
    }

    [Fact]
    public void Sms_split_per_sim_and_ios_messages_per_destination_caller_id()
    {
        ArtifactInfo Art(params string[] cols) => new() { Category = "SMS", Name = "x", TableName = "x", Columns = cols.Select(c => new ColumnInfo(c, c, null)).ToList() };
        Assert.Equal("SIM", ConversationBuilder.AccountOf(Art("Body", "SIM Name", "SIM", "SIM ICCID"))!.Display);
        Assert.Equal("Destination Caller ID", ConversationBuilder.AccountOf(Art("Message", "Account", "Destination Caller ID"))!.Display);
        Assert.Null(ConversationBuilder.AccountOf(Art("Body", "SIM Slot", "SIM ICCID")));
        // Telegram Android: files/account1..3 read as Account Slot (spec 2026-11-09 multi-account §A)
        Assert.Equal("Account Slot", ConversationBuilder.AccountOf(Art("Message", "User ID", "Account Slot"))!.Display);
        Assert.Equal("Carrier A (+391110000001)", new ConversationItem { Key = "1", Label = "x", Account = "+391110000001", AccountName = "Carrier A" }.AccountDisplay);
        Assert.Equal("+391110000001", new ConversationItem { Key = "1", Label = "x", Account = "+391110000001" }.AccountDisplay);
    }

    [Fact]
    public void Parsed_by_says_lexis_or_the_leapp()
    {
        static LavaManifest M(string info, string modules) => LavaManifest.Parse(System.Text.Json.JsonDocument.Parse(
            $$"""{"parser_info":{"leapp_name":"ALEAPP","leapp_version":"3.4.0"{{info}}},"modules":[{{modules}}]}""").RootElement);
        Assert.Equal("LEXIS (ALEAPP 3.4.0 with the LEXIS modules)", M(""","processed_with":"LEXIS" """, "").ParsedBy);
        Assert.Equal("LEXIS (ALEAPP 3.4.0 with the LEXIS modules)", M("", """{"module_name":"LEXIS_WhatsApp"},{"module_name":"weChat"}""").ParsedBy);
        Assert.Equal("ALEAPP 3.4.0", M(""","processed_with":"ALEAPP" """, """{"module_name":"weChat"}""").ParsedBy);
        Assert.Equal("ALEAPP 3.4.0", M("", "").ParsedBy);
    }

    [Fact]
    public void Chat_type_is_group_by_id_or_by_several_other_senders_and_the_owner_falls_back_to_the_sent_messages()
    {
        static MessageItem In(string who) => new() { RowId = 0, Raw = [], Sender = who };
        static ConversationItem Chat(string key, params MessageItem[] ms) { var c = new ConversationItem { Key = key, Label = key }; c.Messages.AddRange(ms); return c; }
        Assert.Equal("Group", Chat("123-456@g.us").Type);
        Assert.Equal("Group", Chat("123@chatroom").Type);
        Assert.Equal("Group", Chat("x", In("A"), In("B")).Type);
        Assert.Equal("Private", Chat("x", In("A"), In("A")).Type);
        Assert.Equal("Private", Chat("x").Type);
        Assert.Equal("Me", Chat("x", In("A"), new MessageItem { RowId = 1, Raw = [], Sender = "Me", IsSent = true }).Owner);
        Assert.Equal("", Chat("x", In("A")).Owner);
        Assert.Equal("Carrier A (+391110000001)", new ConversationItem { Key = "1", Label = "x", Account = "+391110000001", AccountName = "Carrier A" }.Owner);
    }

    [Fact]
    public void Chats_group_by_local_account_and_list_the_owner_first()
    {
        using var s = CaseSession.Open(_c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        Assert.Equal("Account ID", ConversationBuilder.AccountOf(chat)!.Display);
        var acc = Assert.Single(ConversationBuilder.Accounts(con, chat));
        Assert.Equal(("acc1", 2L, 4L), (acc.Account, acc.Chats, acc.Messages));
        Assert.Empty(ConversationBuilder.Build(con, s, chat, 100, account: "other").Conversations);
        var one = ConversationBuilder.Build(con, s, chat, 100, account: "acc1").Conversations.Single(c => c.Key == "1");
        Assert.Equal("acc1", one.Account);
        Assert.True(one.Participants[0].IsOwner);
        Assert.Equal("acc1", one.Participants[0].Id);
        Assert.Equal("+393331111111", one.Participants[1].Name);
        Assert.Equal(2, one.ParticipantCount);
        Assert.Null(one.Participants[0].LookupId);                      // the local account is never matched to a contact
        Assert.Equal("+393331111111", one.Participants[1].LookupId);    // a phone-shaped name is an identifier
        Assert.NotEqual("", one.Participants[1].First);
        Assert.True(string.CompareOrdinal(one.Participants[1].First, one.Participants[1].Last) <= 0);
        Assert.Equal("/data/data/com.example.chat/databases/chat.db", EvidenceOrigin.Sources(chat).Single());
    }

    [Theory]
    [InlineData("Dump/data/data/com.x/db/a.db", "/data/data/com.x/db/a.db")]           // full file-system dump, Android
    [InlineData("filesystem1/private/var/mobile/a.db", "/private/var/mobile/a.db")]    // full file-system dump, iOS
    [InlineData("\\data\\media\\0\\DCIM\\a.jpg", "/data/media/0/DCIM/a.jpg")]
    [InlineData("extra/KeychainDump/k.plist", "extra/KeychainDump/k.plist")]          // not a device path: as recorded
    [InlineData("AppDomain-com.a/Library/Preferences/p.plist", "AppDomain-com.a/Library/Preferences/p.plist")] // iOS backup domain kept
    [InlineData("", "")]
    public void Source_paths_are_shown_as_paths_on_the_device(string recorded, string device) =>
        Assert.Equal(device, EvidenceOrigin.DevicePath(recorded));

    [Theory]
    [InlineData("CameraRollDomain/Media/DCIM/100APPLE/IMG_1.JPG", "/private/var/mobile/Media/DCIM/100APPLE/IMG_1.JPG")]
    [InlineData("AppDomain-net.whatsapp.WhatsApp/Documents/a.jpg", "/private/var/mobile/Containers/Data/Application/net.whatsapp.WhatsApp/Documents/a.jpg")]
    [InlineData("AppDomainGroup-group.net.whatsapp/Message/Media/b.jpg", "/private/var/mobile/Containers/Shared/AppGroup/group.net.whatsapp/Message/Media/b.jpg")]
    [InlineData("Dump/data/media/0/DCIM/a.jpg", "/data/media/0/DCIM/a.jpg")]          // not a backup: as DevicePath
    [InlineData("UnknownDomain/x.jpg", "UnknownDomain/x.jpg")]
    public void A_backup_file_is_matched_at_the_path_iLEAPP_records(string inBackup, string recorded) =>
        Assert.Equal(recorded, EvidenceOrigin.RecordedPath(inBackup));

    [Fact]
    public void Source_export_copies_the_extraction_file_and_its_wal_verified_and_falls_back_to_the_working_copy()
    {
        using (var fallback = CaseSession.Open(_c.Report)) // extraction not reachable: ALEAPP's data/ copy
        {
            var chat0 = fallback.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
            var (f0, m0) = EvidenceOrigin.ExportSources(fallback, "Chat", EvidenceOrigin.RecordedSources(chat0), Path.Combine(_c.Root, "out0"));
            Assert.False(Assert.Single(f0).FromExtraction);
            Assert.Empty(m0);
        }
        var zipPath = Path.Combine(_c.Root, "EXTRACTION_FFS.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Dump/data/data/com.example.chat/databases/chat.db").Open())) w.Write("original evidence");
            using (var w = new StreamWriter(z.CreateEntry("Dump/data/data/com.example.chat/databases/chat.db-wal").Open())) w.Write("wal");
        }
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("C:/in/extraction.zip", zipPath.Replace('\\', '/')));

        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var dir = Path.Combine(_c.Root, "out");
        var (files, missing) = EvidenceOrigin.ExportSources(s, "Chat", [.. EvidenceOrigin.RecordedSources(chat), "Dump/../../outside.db", "Dump/gone.db", "C:/Windows/win.ini", "Dump/data/a:b.db"], dir);
        Assert.Equal(["/data/data/com.example.chat/databases/chat.db", "/data/data/com.example.chat/databases/chat.db-wal"], files.Select(f => f.DevicePath));
        Assert.All(files, f => Assert.True(f.FromExtraction));
        Assert.Equal("original evidence", File.ReadAllText(Path.Combine(dir, "data", "data", "com.example.chat", "databases", "chat.db")));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("original evidence"))), files[0].Sha256);
        Assert.Equal(4, missing.Count); // traversal, rooted and invalid paths refused, the absent file reported
        Assert.Empty(Directory.EnumerateFiles(dir, "*.part", SearchOption.AllDirectories));
        Assert.Contains($"{files[0].Sha256}  data/data/com.example.chat/databases/chat.db", File.ReadAllText(Path.Combine(dir, "SHA256SUMS.txt")));
        Assert.Contains("NOT EXPORTED", File.ReadAllText(Path.Combine(dir, "PROVENANCE.txt")));
        Assert.False(File.Exists(Path.Combine(_c.Root, "outside.db")));
    }

    [Fact]
    public void Tar_targz_and_iTunes_backups_read_like_a_zip()
    {
        (string Name, string Text)[] files = [("./filesystem1/private/var/mobile/sms.db", "sms"), ("filesystem1/DCIM/IMG_1.jpg", "jpeg bytes")];
        var zip = Path.Combine(_c.Root, "x.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var (n, t) in files) using (var w = new StreamWriter(z.CreateEntry(n.TrimStart('.', '/')).Open())) w.Write(t);
        void Tar(Stream to)
        {
            using var tw = new System.Formats.Tar.TarWriter(to, leaveOpen: true);
            tw.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, "./filesystem1/"));
            foreach (var (n, t) in files)
                tw.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, n) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(t)) });
        }
        var tar = Path.Combine(_c.Root, "x.tar");
        using (var f = File.Create(tar)) Tar(f);
        var tgz = Path.Combine(_c.Root, "x.tar.gz");
        using (var f = File.Create(tgz)) using (var gz = new System.IO.Compression.GZipStream(f, System.IO.Compression.CompressionLevel.Fastest)) Tar(gz);

        string? root = null;
        foreach (var (path, kind) in new[] { (zip, "zip"), (tar, "tar"), (tgz, "tar.gz") })
        {
            using var x = ExtractionFiles.Open(path)!;
            Assert.Equal(kind, x.Kind);
            Assert.Equal(["filesystem1/DCIM/IMG_1.jpg"], x.Media);
            Assert.Equal("sms", x.Read("filesystem1/private/var/mobile/sms.db", s => new StreamReader(s).ReadToEnd()));
            Assert.Equal("eg", Encoding.UTF8.GetString(RawFiles.ReadAt(x, "filesystem1/DCIM/IMG_1.jpg", 2, 2)));
            Assert.Equal(["filesystem1/DCIM/IMG_1.jpg"], RawFiles.Search(x, [.. x.Files().Select(f => f.Path)], "JPEG").Select(h => h.Path));
            var (_, r, unreadable) = x.ContentManifest();
            Assert.Empty(unreadable);
            Assert.Equal(root ??= r, r); // the same content names the same root, whatever the container
        }

        var backup = Path.Combine(_c.Root, "00008030-backup");
        var id = "3d0d7e5fb2ce288813306e4d4636395e047a3d28";
        Directory.CreateDirectory(Path.Combine(backup, id[..2]));
        File.WriteAllText(Path.Combine(backup, id[..2], id), "sms");
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(backup, "Manifest.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("CREATE TABLE Files(fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB);" +
                              $"INSERT INTO Files VALUES('{id}','HomeDomain','Library/SMS/sms.db',1,NULL),('ab','HomeDomain','Library/SMS',2,NULL)," +
                              "('../../evil','HomeDomain','x.db',1,NULL);");
        }
        using (var b = ExtractionFiles.Open(backup)!)
        {
            Assert.Equal("iTunes backup", b.Kind);
            Assert.Equal([("HomeDomain/Library/SMS/sms.db", 3L)], b.Files());
            Assert.Equal("sms", b.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
        }
        File.WriteAllBytes(Path.Combine(backup, "Manifest.db"), new byte[64]); // encrypted: not SQLite, browsed as a plain folder
        using (var b = ExtractionFiles.Open(backup)!)
        {
            Assert.Equal("folder", b.Kind);
            Assert.False(b.Contains("../x.zip")); // a real file beside the folder: never reached through it
            Assert.Null(b.Read("../x.zip", 1 << 20));
            Assert.Throws<FileNotFoundException>(() => b.Open("../x.zip", s => 0));
        }
    }

    [Fact]
    public void Archives_inside_the_extraction_are_browsed_in_place_and_nest()
    {
        byte[] Zip(params (string Name, byte[] Data)[] files)
        {
            var ms = new MemoryStream();
            using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (n, d) in files) using (var w = z.CreateEntry(n).Open()) w.Write(d);
            return ms.ToArray();
        }
        var inner = Zip(("deep/note.txt", "inner text"u8.ToArray()));
        var gz = new MemoryStream();
        using (var g = new System.IO.Compression.GZipStream(gz, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) g.Write("{\"a\":1}"u8);
        var dir = Path.Combine(_c.Root, "nested-extraction");
        Directory.CreateDirectory(Path.Combine(dir, "sdcard", "x!"));
        File.WriteAllBytes(Path.Combine(dir, "sdcard", "outer.zip"), Zip(("a.txt", "outer text"u8.ToArray()), ("in/inner.zip", inner)));
        File.WriteAllBytes(Path.Combine(dir, "sdcard", "data.json.gz"), gz.ToArray());
        File.WriteAllText(Path.Combine(dir, "sdcard", "x!", "real.txt"), "real");

        using var x = ExtractionFiles.Open(dir)!;
        Assert.True(x.Contains("sdcard/x!/real.txt")); // a folder named "x!" is a folder, not an archive
        using (var longPath = ExtractionFiles.Open(@"\\?\" + Path.GetFullPath(dir))!) // as ALEAPP records its input
            Assert.Equal("real", longPath.Read("sdcard/x!/real.txt", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal("zip", x.ArchiveKind("sdcard/outer.zip"));
        Assert.Null(x.ArchiveKind("sdcard/x!/real.txt"));
        Assert.Empty(x.ArchiveFiles("sdcard/x!/real.txt"));
        Assert.False(x.Contains("sdcard/outer.zip!/a.txt")); // not listed yet
        Assert.Equal(["sdcard/outer.zip!/a.txt", "sdcard/outer.zip!/in/inner.zip"], x.ArchiveFiles("sdcard/outer.zip").Select(f => f.Path));
        Assert.Equal("outer text", x.Read("sdcard/outer.zip!/a.txt", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal(10, x.SizeOf("sdcard/outer.zip!/a.txt"));
        var deep = Assert.Single(x.ArchiveFiles("sdcard/outer.zip!/in/inner.zip"));
        Assert.Equal("sdcard/outer.zip!/in/inner.zip!/deep/note.txt", deep.Path);
        Assert.Equal("inner text", Encoding.UTF8.GetString(RawFiles.ReadAt(x, deep.Path, 0, 100)));
        Assert.Equal([deep.Path], RawFiles.Search(x, [deep.Path, "sdcard/outer.zip!/a.txt"], "INNER").Select(h => h.Path));
        Assert.Equal(("sdcard/data.json.gz!/data.json", 7L), Assert.Single(x.ArchiveFiles("sdcard/data.json.gz")));
        Assert.Equal("{\"a\":1}", x.Read("sdcard/data.json.gz!/data.json", s => new StreamReader(s).ReadToEnd()));
        var note = x.CopyOut(deep.Path)!;
        Assert.EndsWith("note.txt", note);
        Assert.True(TempWork.DeleteTree(Path.GetDirectoryName(Path.GetDirectoryName(note))!)); // this input's copies, archives included
        Assert.Equal(RawFiles.Structured, RawFiles.Category("sdcard/data.json", "Text"));
        Assert.Equal(RawFiles.Databases, RawFiles.Category("data/com.x/databases/msgstore", "SQLite database"));
        Assert.Equal(RawFiles.Pictures, RawFiles.Category("cache/0a1b2c", "JPEG image"));
        Assert.Equal(RawFiles.Documents, RawFiles.Category("Download/a.docx", "ZIP archive (also APK, JAR, Office)"));
        Assert.Equal(RawFiles.PlainText, RawFiles.Category("notes", "Text"));
        Assert.Equal("é", RawFiles.AsText([0xFF, 0xFE, 0xE9, 0x00]));
        Assert.Null(RawFiles.AsText([0x01, 0x00, 0x02]));
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", RawFiles.Hashes(new MemoryStream("abc"u8.ToArray())).Md5);
    }

    [Fact]
    public void A_moved_extraction_is_verified_against_the_working_copies_and_located_per_machine()
    {
        string Zip(string name, string content)
        {
            var p = Path.Combine(_c.Root, name);
            using var z = System.IO.Compression.ZipFile.Open(p, System.IO.Compression.ZipArchiveMode.Create);
            using var w = new StreamWriter(z.CreateEntry("Dump/data/data/com.example.chat/databases/chat.db").Open());
            w.Write(content);
            return p;
        }
        var same = Zip("moved.zip", "source db copy");
        var other = Zip("other.zip", "another phone");
        Directory.CreateDirectory(Path.Combine(_c.Root, "empty"));

        using var s = CaseSession.Open(_c.Report);
        try
        {
            Assert.Null(s.Extraction); // the recorded C:/in/extraction.zip is not here
            Assert.True(EvidenceOrigin.VerifyExtraction(s, same).Same);
            var diff = EvidenceOrigin.VerifyExtraction(s, other);
            Assert.Equal((1, 1, 0), (diff.Checked, diff.Different.Count, diff.Absent.Count));
            Assert.Single(EvidenceOrigin.VerifyExtraction(s, Path.Combine(_c.Root, "empty")).Absent);

            s.LocateExtraction(same);
            Assert.Equal(Path.GetFullPath(same), EvidenceOrigin.InputPath(s));
            Assert.Equal("C:/in/extraction.zip", EvidenceOrigin.RecordedInputPath(s));
            Assert.True(s.Extraction!.Contains("Dump/data/data/com.example.chat/databases/chat.db"));
            var used = EvidenceOrigin.UsedBy(s);
            var readers = used["Dump/data/data/com.example.chat/databases/chat.db"];
            Assert.Equal(readers, used["Dump/data/data/com.example.chat/databases/chat.db-wal"]); // SQLite reads its log with it
            var h = EvidenceOrigin.Hashes(s, readers[0]).Single(x => x.Path == "/data/data/com.example.chat/databases/chat.db");
            Assert.Equal((true, 14L), (h.FromExtraction, h.Size)); // read from the located zip, not the working copy
            using (var again = CaseSession.Open(_c.Report)) Assert.Equal(Path.GetFullPath(same), again.LocatedExtraction); // remembered
            Assert.DoesNotContain(Directory.EnumerateFiles(_c.Report, "*", SearchOption.AllDirectories),
                f => File.ReadAllText(f).Contains("moved.zip"));                                  // and never written into the case
        }
        finally { s.LocateExtraction(null); }
        Assert.Equal("C:/in/extraction.zip", EvidenceOrigin.InputPath(s));
    }

    [Fact]
    public void Source_hashes_are_read_from_the_extraction_not_the_working_copy()
    {
        var zipPath = Path.Combine(_c.Root, "EXTRACTION_FFS.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("Dump/data/data/com.example.chat/databases/chat.db").Open()))
            w.Write("original evidence");
        File.WriteAllText(Path.Combine(_c.Root, "EXTRACTION_FFS.ufd"), "[General]\nFullName=Acme Phone 1\n[SHA256]\nEXTRACTION_FFS.zip=ABC123\n");
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("C:/in/extraction.zip", zipPath.Replace('\\', '/')));

        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var h = Assert.Single(EvidenceOrigin.Hashes(s, chat));
        Assert.Equal("/data/data/com.example.chat/databases/chat.db", h.Path);
        Assert.True(h.FromExtraction);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("original evidence"))), h.Sha256);
        Assert.Equal(17, h.Size);

        using var con = s.OpenDb();
        var page = Path.Combine(_c.Root, "chat.html");
        ChatHtmlExporter.Write(page, s, chat, ConversationBuilder.Build(con, s, chat, 100).Conversations[0], null);
        var html = File.ReadAllText(page);
        Assert.Contains("SHA-256 (read from the extraction)", html);
        Assert.Contains("<td>Extraction</td><td>EXTRACTION_FFS.zip</td>", html);
        Assert.Contains("<td>SHA-256 of EXTRACTION_FFS.zip (UFD)</td><td>ABC123</td>", html);
        Assert.DoesNotContain(_c.Root.Replace('\\', '/'), html.Replace('\\', '/'));
        Assert.Contains("Acme Phone 1", html);
    }

    [Fact]
    public async Task Ufd_beside_the_extraction_gives_device_case_and_a_verifiable_hash()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_c.Root, "EXTRACTION_FFS 01")).FullName;
        var zip = Path.Combine(dir, "EXTRACTION_FFS.zip");
        File.WriteAllText(zip, "zip bytes");
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("zip bytes")));
        File.WriteAllText(Path.Combine(dir, "EXTRACTION_FFS.ufd"), $"""
            [Crime Case]
            Case Identifier=C-1
            Examiner Name=Examiner A
            Location=
            [DeviceInfo]
            Vendor=Acme
            IMEI1=000000000000001
            [Dumps]
            FileDump=EXTRACTION_FFS.zip
            [General]
            FullName=Acme Phone 1
            ExtractionType=FullFileSystem
            Date=22/07/2026 10:00:00(UTC+2)
            [SHA256]
            EXTRACTION_FFS.zip={sha.ToUpperInvariant()}
            """);

        var ufd = UfdInfo.ForExtraction(zip)!;
        Assert.Equal(zip, ufd.Extraction);
        Assert.Equal("C-1", ufd.Get("crime case", "case identifier"));
        var sum = ufd.Summary();
        Assert.Contains(("Device", "Model", "Acme Phone 1"), sum);
        Assert.Contains(("Device", "IMEI 1", "000000000000001"), sum);
        Assert.Contains(("Extraction", "Started", "22/07/2026 10:00:00(UTC+2)"), sum);   // as stored
        Assert.Contains(("Case", "Examiner Name", "Examiner A"), sum);
        Assert.DoesNotContain(sum, x => x.Name == "Location");                          // empty values are left out
        Assert.Equal((sha, true), await UfdInfo.VerifyAsync(ufd, zip));
        File.AppendAllText(zip, "!");
        Assert.False((await UfdInfo.VerifyAsync(ufd, zip)).Matches);
        Assert.Null(UfdInfo.ForExtraction(Path.Combine(_c.Root, "missing.zip")));
    }

    [Fact]
    public void Portable_case_all_items_round_trips_with_valid_hashes()
    {
        string zip = Path.Combine(_c.Root, "all.zip");
        var readerDir = Path.Combine(_c.Root, "build");
        Directory.CreateDirectory(readerDir);
        File.WriteAllText(Path.Combine(readerDir, "AleappReader.exe"), "stub");
        using (var s = CaseSession.Open(_c.Report)) PortableCase.Build(s, zip, new PortableSelection(), readerDir);

        using var pc = CaseSession.Open(zip);
        Assert.Equal(3, pc.Manifest.Artifacts.Count);
        Assert.True(pc.HasTimeline);
        Assert.True(pc.Package!.Intact);
        Assert.Null(pc.Package.SignatureValid);                                          // not signed
        Assert.True(File.Exists(Path.Combine(_c.Root, "Reader", "AleappReader.exe")));   // the reader beside the zip, not in it
        Assert.Contains("all.zip", File.ReadAllText(Path.Combine(_c.Root, "Open Case.cmd")));
        Assert.Equal(zip, PortableCase.FindBeside(_c.Root));
        // The examiner's paths stay out; the data source is kept as it was, and source hashes come from the copies inside.
        Assert.Equal("extraction.zip", pc.Manifest.Params["input"]);
        Assert.DoesNotContain("C:/in", File.ReadAllText(pc.ManifestPath));
        Assert.Contains(EvidenceOrigin.Provenance(pc), p => p.Name == "Extraction" && p.Value == "extraction.zip");
        Assert.Equal("", EvidenceOrigin.InputPath(pc));
        Assert.NotNull(EvidenceOrigin.Hashes(pc, pc.Manifest.Artifacts.Single(a => a.TableName == "get_chat"))[0].Sha256);
        Assert.False(Directory.Exists(Path.Combine(pc.RootDir, "media"))); // media are read from the zip
        string media;
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            media = z.Entries.First(e => e.FullName.StartsWith("Case/media/", StringComparison.Ordinal) && e.Name == "aaa.jpg").FullName;
        Rewrite(zip, media, "tamper");
        Rewrite(zip, "Case/extra.txt", "added");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update)) z.GetEntry("Case/_Timeline/tl.db")!.Delete();
        var check = PortableCase.Check(zip)!;
        Assert.False(check.Intact);
        Assert.Equal(["Added: Case/extra.txt", "Missing: Case/_Timeline/tl.db", "Modified: " + media], check.Problems.Order());
        Assert.StartsWith("Portable case ALTERED: 3 problem(s)", check.Describe());
    }

    [Fact]
    public void A_portable_case_exported_again_from_its_zip_still_carries_its_media()
    {
        string first = Path.Combine(_c.Root, "first.zip"), again = Path.Combine(_c.Root, "again.zip");
        using (var s = CaseSession.Open(_c.Report)) PortableCase.Build(s, first, new PortableSelection(), null);
        using (var pc = CaseSession.Open(first))
        {
            Assert.False(Directory.Exists(Path.Combine(pc.RootDir, "media")));   // the media stay in the zip
            PortableCase.Build(pc, again, new PortableSelection(), null);
        }
        static List<string> Media(string zip)
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(zip);
            return z.Entries.Where(e => e.FullName.StartsWith("Case/media/", StringComparison.Ordinal))
                .Select(e => e.FullName).Order().ToList();
        }
        Assert.NotEmpty(Media(first));
        Assert.Equal(Media(first), Media(again));
        Assert.True(PortableCase.Check(again)!.Intact);
    }

    /// <summary>Replaces (or adds) one entry of a zip, as someone altering a package would.</summary>
    static void Rewrite(string zip, string entry, string content)
    {
        using var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update);
        z.GetEntry(entry)?.Delete();
        using var w = new StreamWriter(z.CreateEntry(entry).Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    static string ReadEntry(string zip, string entry)
    {
        using var z = System.IO.Compression.ZipFile.OpenRead(zip);
        using var r = new StreamReader(z.GetEntry(entry)!.Open());
        return r.ReadToEnd();
    }

    [Fact]
    public void Portable_case_signature_names_the_key_and_catches_a_rewritten_hash_list()
    {
        string zip = Path.Combine(_c.Root, "signed.zip");
        using var examiner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using (var s = CaseSession.Open(_c.Report)) PortableCase.Build(s, zip, new PortableSelection(), null, signer: examiner);
        var ok = PortableCase.Check(zip)!;
        Assert.True(ok.Intact);
        Assert.True(ok.SignatureValid);
        Assert.Equal(PortableCase.Fingerprint(examiner), ok.Fingerprint);
        Assert.Contains(ok.Fingerprint!, ok.Describe());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ReadEntry(zip, PortableCase.HashFile)))), ok.Root);

        // a file changed and its line in SHA256SUMS.txt rewritten to match: only the signature can tell
        var sums = ReadEntry(zip, PortableCase.HashFile);
        var line = sums.Split('\n').First(l => l.EndsWith("_lava_data.lava"));
        var name = line[(line.IndexOf("  ") + 2)..];
        Rewrite(zip, name, "{}");
        Rewrite(zip, PortableCase.HashFile, sums.Replace(line, Convert.ToHexStringLower(SHA256.HashData("{}"u8)) + "  " + name));
        var forged = PortableCase.Check(zip)!;
        Assert.False(forged.Intact);
        Assert.False(forged.SignatureValid);
        Assert.Equal(["Signature: it does not match SHA256SUMS.txt"], forged.Problems);

        // re-signed with another key: intact, but the fingerprint is not the examiner's
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Rewrite(zip, PortableCase.SignatureFile, Convert.ToBase64String(other.SignData(Encoding.UTF8.GetBytes(ReadEntry(zip, PortableCase.HashFile)), HashAlgorithmName.SHA256)));
        Rewrite(zip, PortableCase.PublicKeyFile, other.ExportSubjectPublicKeyInfoPem());
        var resigned = PortableCase.Check(zip)!;
        Assert.True(resigned.Intact);
        Assert.NotEqual(PortableCase.Fingerprint(examiner), resigned.Fingerprint);

        using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(_c.Root, "x.zip"), System.IO.Compression.ZipArchiveMode.Create)) z.CreateEntry("a.txt");
        Assert.Null(PortableCase.Check(Path.Combine(_c.Root, "x.zip")));                   // not a portable case
    }

    [Fact]
    public void Portable_case_tagged_only_keeps_rowids_and_referenced_media()
    {
        string zip = Path.Combine(_c.Root, "tagged.zip");
        using (var s = CaseSession.Open(_c.Report))
        {
            s.Tags.Set("get_chat", 3, "Evidence", "two photos");
            PortableCase.Build(s, zip, new PortableSelection(TaggedOnly: true), null);
        }
        using var pc = CaseSession.Open(zip);
        var chat = pc.Manifest.Artifacts.Single();
        Assert.Equal("get_chat", chat.TableName);
        Assert.Equal(1, chat.RecordCount);
        using var con = pc.OpenDb();
        var row = ArtifactQuery.Query(con, chat, new PageRequest()).Rows.Single();
        Assert.Equal(3, row.RowId);
        Assert.Equal("Evidence", pc.Tags.ForTable("get_chat")[3].Tag);
        Assert.False(pc.Tags.Path.StartsWith(pc.RootDir, StringComparison.OrdinalIgnoreCase)); // not in the temp copy
        pc.Tags.Set("get_chat", 3, "Important");
        using (var again = CaseSession.Open(zip)) Assert.Equal("Important", again.Tags.ForTable("get_chat")[3].Tag);
        File.Delete(pc.Tags.Path);
        var media = new MediaResolver(pc).Resolve(con, row.Values[5]);
        Assert.Equal(2, media.Count);
        Assert.All(media, m => Assert.True(m.Exists));
        Assert.True(pc.Package!.Intact);

        // The media stay in the zip: read from it, written out only for a player, and checked against SHA256SUMS.txt.
        var (first, second) = (media[0], media[1]);
        Assert.False(File.Exists(first.FullPath));
        Assert.Equal(first.ReadAllBytes().Length, first.Size);
        Assert.Equal(first.ReadAllBytes(), File.ReadAllBytes(first.LocalFile()));
        pc.Deferred!.Dispose(); // lets the zip be rewritten; the next read reopens it as it then is
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Update))
        {
            var name = z.Entries.Single(x => Path.GetFullPath(Path.Combine(pc.ExtractedTempDir!, x.FullName)) == second.FullPath).FullName;
            z.GetEntry(name)!.Delete();
            using var w = new StreamWriter(z.CreateEntry(name).Open());
            w.Write("swapped");
        }
        Assert.Throws<IOException>(() => second.ReadAllBytes());
    }

    [Fact] // reported and fixed in Alessio Ferrara's fork (github.com/Medvjed80/LEXIS)
    public void Portable_case_copies_media_references_declared_with_their_foreign_key_as_lava_writes_them()
    {
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE name='_lava_media_info'";
            var view = (string)cmd.ExecuteScalar()!; // a rename would point the view at the old table
            cmd.CommandText = """
                DROP VIEW _lava_media_info;
                ALTER TABLE _lava_media_references RENAME TO old_refs;
                CREATE TABLE _lava_media_references (id TEXT PRIMARY KEY, media_item_id TEXT, module_name TEXT, artifact_name TEXT,
                  name TEXT, FOREIGN KEY (media_item_id) REFERENCES _lava_media_items(id));
                INSERT INTO _lava_media_references SELECT * FROM old_refs;
                DROP TABLE old_refs;
                """ + view;
            cmd.ExecuteNonQuery();
        }
        string zip = Path.Combine(_c.Root, "fk.zip");
        using (var s = CaseSession.Open(_c.Report))
        {
            s.Tags.Set("get_chat", 3, "Evidence");
            PortableCase.Build(s, zip, new PortableSelection(TaggedOnly: true), null);
        }
        using var pc = CaseSession.Open(zip);
        using var db = pc.OpenDb();
        var row = ArtifactQuery.Query(db, pc.Manifest.Artifacts.Single(), new PageRequest()).Rows.Single();
        Assert.Equal(2, new MediaResolver(pc).Resolve(db, row.Values[5]).Count);
    }

    [Fact]
    public void Portable_case_keeps_only_the_chosen_artifacts_with_all_their_records()
    {
        string zip = Path.Combine(_c.Root, "chosen.zip");
        using (var s = CaseSession.Open(_c.Report))
        {
            s.Tags.Set("get_chat", 1, "Evidence");
            s.Tags.Set("get_trips", 1, "Important", "note on a left-out artifact");
            PortableCase.Build(s, zip, new PortableSelection(new HashSet<string> { "get_chat" }, Media: false), null);
        }
        using var pc = CaseSession.Open(zip);
        var chat = pc.Manifest.Artifacts.Single();
        Assert.Equal(4, chat.RecordCount);
        Assert.Equal("get_chat", Assert.Single(pc.Tags.All()).TableName);  // the left-out artifact's tags stay home
        File.Copy(zip, Path.Combine(_c.Root, "second.zip"));
        Assert.Null(PortableCase.FindBeside(_c.Root));                       // two cases: no guessing
        Assert.False(Directory.Exists(Path.Combine(pc.RootDir, "media")));  // media left out
        Assert.True(pc.Package!.Intact);
    }

    [Fact]
    public void Portable_case_carries_the_extraction_files_checked_against_the_working_copies()
    {
        const string chat = "Dump/data/data/com.example.chat/databases/chat.db";
        string Zip(string name, string content)
        {
            var p = Path.Combine(_c.Root, name);
            using var z = System.IO.Compression.ZipFile.Open(p, System.IO.Compression.ZipArchiveMode.Create);
            using var w = new StreamWriter(z.CreateEntry(chat).Open());
            w.Write(content);
            return p;
        }
        var same = Zip("moved.zip", "source db copy");
        var other = Zip("other.zip", "another phone");
        string zip = Path.Combine(_c.Root, "fs.zip"), bad = Path.Combine(_c.Root, "bad.zip");
        var sel = new PortableSelection(new HashSet<string> { "get_chat" }, Media: false, FileSystem: FileSystemScope.Sources);
        using (var s = CaseSession.Open(_c.Report))
            try
            {
                s.LocateExtraction(same);
                var files = PortableCase.FileSystemFiles(s, sel);
                Assert.Contains(files, f => f.Rel == chat && f.FromExtraction && f.Size == 14);
                Assert.Empty(PortableCase.FileSystemFiles(s, sel with { FileSystem = FileSystemScope.None }));
                PortableCase.Build(s, zip, sel, null);
                s.LocateExtraction(other);
                Assert.Throws<InvalidDataException>(() => PortableCase.Build(s, bad, sel, null));
            }
            finally { s.LocateExtraction(null); }
        Assert.False(File.Exists(bad));       // a file that differs from ALEAPP's copy: nothing written
        Assert.False(File.Exists(bad + ".part"));

        using var pc = CaseSession.Open(zip);
        Assert.True(pc.Manifest.PortableFileSystem);
        Assert.Contains("\"file_system\"", File.ReadAllText(pc.ManifestPath));
        Assert.Equal(Path.GetFullPath(zip) + " › Case/extraction", EvidenceOrigin.InputPath(pc));
        Assert.False(Directory.Exists(Path.Combine(pc.RootDir, PortableCase.ExtractionDir)));  // read from the zip, not unpacked
        Assert.Equal("portable case", pc.Extraction!.Kind);
        Assert.Equal("source db copy", pc.Extraction.Read(chat, st =>new StreamReader(st).ReadToEnd()));
        Assert.True(pc.Package!.Intact);
    }

    [Fact]
    public void Portable_case_carries_the_tagged_files_of_the_extraction()
    {
        const string photo = "Dump/data/media/0/DCIM/a.jpg", archive = "Dump/sdcard/x.zip";
        var extraction = Path.Combine(_c.Root, "tagged.zip");
        using (var z = System.IO.Compression.ZipFile.Open(extraction, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, text) in new[] { (photo, "jpeg bytes"), ("Dump/data/data/com.example.chat/databases/chat.db", "source db copy") })
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }
            using var inner = new MemoryStream();
            using (var iz = new System.IO.Compression.ZipArchive(inner, System.IO.Compression.ZipArchiveMode.Create, true))
            using (var w = new StreamWriter(iz.CreateEntry("in.txt").Open())) w.Write("inside");
            using var e = z.CreateEntry(archive).Open();
            inner.Position = 0;
            inner.CopyTo(e);
        }
        var zip = Path.Combine(_c.Root, "tagged-pc.zip");
        var sel = new PortableSelection(new HashSet<string> { "get_chat" }, Media: false, TaggedFiles: true);
        ExtractionFiles.FileTimes? photoTimes, archiveTimes;
        using (var s = CaseSession.Open(_c.Report))
            try
            {
                s.LocateExtraction(extraction);
                (photoTimes, archiveTimes) = (s.Extraction!.Times(photo), s.Extraction.Times(archive));
                Assert.NotNull(photoTimes);
                s.Tags.SetFiles(["/" + photo, archive + ExtractionFiles.Inside + "in.txt"], "Evidence"); // keyed alike whatever the slashes
                Assert.Equal("Evidence", s.Tags.FileTags()[photo]);
                var files = PortableCase.FileSystemFiles(s, sel).Select(f => f.Rel).ToList();
                Assert.Equal([photo, archive], files.Order());                // the archive, not the file inside; no source files
                PortableCase.Build(s, zip, sel, null);
            }
            finally { s.LocateExtraction(null); s.Tags.SetFiles([photo, archive + ExtractionFiles.Inside + "in.txt"], null); }

        using var pc = CaseSession.Open(zip);
        // the times of the files it carries travel with it: its zip holds only the time it was written
        Assert.Equal((photoTimes, ""), ExtractionFiles.TimesOf(pc, photo));
        Assert.Equal(photoTimes, ExtractionFiles.TimesOf(pc, "/" + photo).Times);
        Assert.Equal(archiveTimes, ExtractionFiles.TimesOf(pc, archive).Times);
        Assert.Null(ExtractionFiles.TimesOf(pc, "Dump/none.txt").Times);
        Assert.True(pc.Manifest.PortableFileSystem);
        Assert.Equal("jpeg bytes", pc.Extraction!.Read(photo, st => new StreamReader(st).ReadToEnd()));
        Assert.False(pc.Extraction.Contains("Dump/data/data/com.example.chat/databases/chat.db"));
        Assert.Equal("Evidence", pc.Tags.FileTags()[photo]);
        Assert.True(pc.Package!.Intact);
    }

    [Fact]
    public void Geo_pairs_ignore_column_numbers_and_skip_deltas()
    {
        ColumnInfo C(string d) => new(d.Replace(' ', '_'), d, null);
        var photos = new ArtifactInfo { Category = "Photos.sqlite", Name = "Ph", TableName = "t",
            Columns = [C("zAsset-Latitude-47"), C("zExtAttr-Latitude-48"), C("zAsset-Longitude-49"), C("zExtAttr-Longitude-50")] };
        var pairs = GeoExtractor.GeoPairs(photos);
        Assert.Equal(2, pairs.Count);
        Assert.Equal("zAsset-Longitude-49", pairs[0].Lon.Display);
        Assert.Equal("zExtAttr-Longitude-50", pairs[1].Lon.Display);
        var tiles = new ArtifactInfo { Category = "Locations", Name = "Tiles", TableName = "t",
            Columns = [C("Latitude"), C("Longitude"), C("Delta Latitude"), C("Delta Longitude")] };
        Assert.Single(GeoExtractor.GeoPairs(tiles));
    }

    [Fact]
    public void Extraction_media_is_found_by_path_or_name_and_copied_out_read_only()
    {
        var zipPath = Path.Combine(_c.Root, "EXTRACTION_FFS.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var e in new[] { "Dump/data/media/0/DCIM/Camera/IMG_1.jpg", "Dump/data/media/0/Pictures/IMG_1.jpg",
                                      "Dump/data/media/0/DCIM/Camera/unique.heic", "Dump/data/x.db" })
                using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write(e);
        var lava = Path.Combine(_c.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace("C:/in/extraction.zip", zipPath.Replace('\\', '/')));

        using var s = CaseSession.Open(_c.Report);
        var x = s.Extraction!;
        Assert.Equal(3, x.Media.Count);
        Assert.Equal("Dump/data/media/0/DCIM/Camera/IMG_1.jpg", x.Find("/storage/emulated/0/DCIM/Camera/IMG_1.jpg", []));
        Assert.Null(x.Find("IMG_1.jpg", []));                                   // ambiguous: two folders
        Assert.Equal("Dump/data/media/0/Pictures/IMG_1.jpg", x.Find("IMG_1.jpg", ["0/Pictures"]));
        Assert.Equal("Dump/data/media/0/DCIM/Camera/unique.heic", x.Find("unique.heic", []));
        var copy = x.CopyOut("Dump/data/media/0/DCIM/Camera/unique.heic")!;
        Assert.Equal("Dump/data/media/0/DCIM/Camera/unique.heic", File.ReadAllText(copy));
        Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
        Assert.StartsWith(ExtractionFiles.CopyRoot + Path.DirectorySeparatorChar, copy); // this LEXIS's own folder
        File.SetAttributes(copy, FileAttributes.Normal);
        File.WriteAllText(copy, "changed"); // a copy that lost its mark (left writable, then saved over) is not handed out
        Assert.Equal(copy, x.CopyOut("Dump/data/media/0/DCIM/Camera/unique.heic"));
        Assert.Equal("Dump/data/media/0/DCIM/Camera/unique.heic", File.ReadAllText(copy));
        Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
        Assert.True(TempWork.DeleteTree(Path.GetDirectoryName(Path.GetDirectoryName(copy))!));
        x.Dispose(); // the case closed while a background job still asks for copies: none is made again
        Assert.Null(x.CopyOut("Dump/data/media/0/DCIM/Camera/unique.heic"));
        Assert.False(Directory.Exists(x.CopyDir));
    }

    [Fact]
    public void Ileapp_checkout_is_found_beside_aleapp_and_takes_itunes_backups()
    {
        var root = Path.Combine(_c.Root, "repo");
        Directory.CreateDirectory(Path.Combine(root, "ILEAPP", ".venv", "Scripts"));
        File.WriteAllText(Path.Combine(root, "ILEAPP", "ileapp.py"), "");
        Assert.False(AleappInstall.Detect(Path.Combine(root, "ILEAPP"), "ileapp").IsSource); // not a LEXIS source tree
        File.WriteAllText(Path.Combine(root, "AleappReader.slnx"), "");
        Assert.False(AleappInstall.Detect(Path.Combine(root, "ILEAPP"), "ileapp").IsSource); // no .venv: never the python of PATH
        File.WriteAllText(Path.Combine(root, "ILEAPP", ".venv", "Scripts", "python.exe"), "");
        var ios = AleappInstall.Detect(Path.Combine(root, "ILEAPP"), "ileapp");
        Assert.True(ios.IsSource);
        Assert.Equal("iLEAPP", ios.Name);
        Assert.False(AleappInstall.Detect(root).IsSource); // no ALEAPP here
        Assert.Contains("itunes", ExtractionRunner.InputTypes("ileapp"));
        Assert.DoesNotContain("itunes", ExtractionRunner.InputTypes("aleapp"));
        Assert.Contains("ab", ExtractionRunner.InputTypes("aleapp"));
        Assert.Contains("ram", ExtractionRunner.InputTypes("aleapp"));   // a phone RAM dump, read by ALEAPP's RAM artifacts
        Assert.DoesNotContain("ram", ExtractionRunner.InputTypes("ileapp"));
        Assert.DoesNotContain("ab", ExtractionRunner.InputTypes("ileapp"));
    }

    [Fact]
    public void Gmail_html_body_is_read_from_the_source_store()
    {
        static byte[] Len(int field, byte[] v) => [(byte)(field << 3 | 2), (byte)v.Length, .. v];
        var html = "<p>Hi <b>there</b></p>";
        var proto = Len(6, Len(2, Len(3, Len(2, Encoding.UTF8.GetBytes(html)))));
        var zipped = new MemoryStream();
        zipped.WriteByte(1);
        using (var z = new System.IO.Compression.ZLibStream(zipped, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(proto);
        var rel = "Dump/data/data/com.google.android.gm/databases/bigTopDataDB.-1";
        var db = Path.Combine(_c.Report, "data", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE item_messages (row_id INTEGER, server_perm_id TEXT, zipped_message_proto BLOB); " +
                              "INSERT INTO item_messages VALUES (1, 'msg-f:1', $b)";
            cmd.Parameters.AddWithValue("$b", zipped.ToArray());
            cmd.ExecuteNonQuery();
        }
        using var s = CaseSession.Open(_c.Report);
        var a = new ArtifactInfo { Category = "Email", Name = "Gmail - App Emails", TableName = "t", Module = "gmailEmails", Columns = [] };
        ColumnInfo[] cols = [new("email_id", "Email ID", null), new("source_file", "Source File", null)];
        Assert.Equal(html, EmailBody.Html(s, a, cols, ["msg-f:1", rel]));
        Assert.Null(EmailBody.Html(s, a, cols, ["missing", rel]));
    }
}

public class RunProgressTests
{
    [Fact]
    public void Counts_artifacts_from_the_LEAPP_log()
    {
        var p = new RunProgress();
        Assert.Equal("Reading the input", p.Phase);
        Assert.False(p.Feed("Processing file system"));
        Assert.True(p.Feed("[1/3] SMS messages [sms] artifact started at 10:00:00 UTC"));
        Assert.Equal("SMS messages [sms]", p.Current);
        p.Feed("SMS messages [sms] artifact completed in 1.2s");
        p.Feed("[2/3] Chrome [chrome] artifact started at 10:00:02 UTC");
        p.Feed("No file found");
        p.Feed("Chrome [chrome] artifact completed in 0.0s");
        p.Feed("[3/3] Bad [bad] artifact started at 10:00:03 UTC");
        p.Feed("Reading Bad artifact had errors!");
        p.Feed("Bad [bad] artifact failed after 0.4s");
        Assert.Equal((3, 3, 1, 1, ""), (p.Done, p.Total, p.NoFiles, p.Failed, p.Current));
        Assert.Equal("Writing the report", p.Phase);

        var snap = p.Snapshot();
        p.Feed("[1/3] Again [again] artifact started at 10:00:04 UTC");
        Assert.Equal("", snap.Current); // the UI's copy does not move under it

        var other = new RunProgress();
        Assert.True(other.Feed("[4/12] Photos [photos] processing"));
        Assert.Equal(12, other.Total);
    }

    [Fact]
    public void A_chat_list_opens_into_the_messages_of_its_app()
    {
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        ArtifactInfo List(string name, string category) => new() { Category = category, Name = name, TableName = "x", Columns = [] };
        var messages = s.Manifest.Artifacts.Single(a => a.Conversation is not null);
        Assert.Same(messages, ConversationBuilder.MessagesOf(s.Manifest.Artifacts, List("Chat - Conversations", messages.Category)));
        Assert.Null(ConversationBuilder.MessagesOf(s.Manifest.Artifacts, List("Chat - Contacts", messages.Category)));
        Assert.Null(ConversationBuilder.MessagesOf(s.Manifest.Artifacts, List("Mail - Threads", "Email")));
        Assert.Null(ConversationBuilder.MessagesOf(s.Manifest.Artifacts, messages));
    }

    [Fact]
    public void Accounts_are_listed_once_per_service_with_their_names_and_never_a_password()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE accts (account_type TEXT, account_name TEXT, password TEXT);
                INSERT INTO accts VALUES ('com.google', 'a@example.com', 'p1'), ('com.google', 'A@example.com', 'p1'), ('com.whatsapp', '+10000000000', NULL), ('com.google', '', NULL);
                CREATE TABLE prof (full_name TEXT, email TEXT, phone TEXT);
                INSERT INTO prof VALUES ('Ann Example', 'a@example.com', NULL), ('', '', '+20000000000');
                """);
        }
        ArtifactInfo Art(string name, string table, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 4,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var list = AccountRoster.Collect(con, [Art("Accounts_de", "accts", "account_type", "account_name", "password"),
            Art("Chrome Autofill - Profiles", "prof", "full_name", "email", "phone"), Art("Browser History", "accts", "account_name")]);
        Assert.Equal(["Chrome Autofill|+20000000000|", "Chrome Autofill|a@example.com|Ann Example", "com.google|a@example.com|", "com.whatsapp|+10000000000|"],
            list.Select(e => $"{e.Service}|{e.Account}|{e.Names}"));
        Assert.DoesNotContain(list, e => e.Account == "p1" || e.Names.Contains("p1"));
        Assert.Equal("Accounts_de", list.Single(e => e.Service == "com.google").Sources);
    }

    [Fact]
    public void Accounts_overview_merges_an_account_across_artifacts_into_one_card_per_service_and_android_user()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE accts (account_type TEXT, account_name TEXT, password TEXT);
                INSERT INTO accts VALUES ('com.google', 'a@example.com', 'p1'), ('com.example.app', 'user42', 'p2');
                CREATE TABLE chrome (email TEXT, full_name TEXT, gaia_id TEXT, picture_url TEXT, source_file TEXT);
                INSERT INTO chrome VALUES ('A@example.com', 'Ann Example', '111', 'https://example.com/p.jpg', 'x/data/data/com.android.chrome/app_chrome/Default/Preferences');
                CREATE TABLE wa (package TEXT, name TEXT, registration_screen_country_code TEXT, registration_screen_phone_number TEXT, source_files TEXT);
                INSERT INTO wa VALUES ('com.whatsapp', 'Ann', '1', '0000000001', 'Dump/data/data/com.whatsapp/shared_prefs/a.xml'),
                                      ('com.whatsapp.w4b', 'Ann B', '1', '0000000002', 'Dump/data/user/10/com.whatsapp.w4b/shared_prefs/a.xml');
                CREATE TABLE pkgs (name TEXT, installer TEXT);
                INSERT INTO pkgs VALUES ('com.whatsapp', 'com.android.vending'), ('com.whatsapp.w4b', 'com.example.store');
                CREATE TABLE wechat (field_id_as_stored TEXT, value TEXT, account_uin TEXT);
                INSERT INTO wechat VALUES ('2', 'wxid_a', '123'), ('4', 'Nick', '123');
                """);
        }
        static string Md5(string s) => Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(s)));
        var folder = $"Dump/data/data/com.tencent.mm/MicroMsg/{Md5("mm123")}";
        ArtifactInfo Art(string name, string table, string? source, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 2, SourcePath = source,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var cards = AccountsOverview.Build(con, [
            Art("Accounts_ce", "accts", "Dump/data/system_ce/0/accounts_ce.db", "account_type", "account_name", "password"),
            Art("Chrome Accounts", "chrome", null, "email", "full_name", "gaia_id", "picture_url", "source_file"),
            Art("WhatsApp - User Profile", "wa", null, "package", "name", "registration_screen_country_code", "registration_screen_phone_number", "source_files"),
            Art("package_info", "pkgs", null, "name", "installer"),
            Art("WeChat - Account", "wechat", $"{folder}/EnMicroMsg.db", "field_id_as_stored", "value", "account_uin")]);

        Assert.Equal(["Google", "WhatsApp", "WhatsApp Business (Android user 10)", "WeChat", "example"], cards.Select(x => x.Title));
        var g = cards[0];
        string Of(AccountCard card, string label) => card.Values.Single(v => v.Label == label).Value;
        Assert.Equal("a@example.com", Of(g, "E-mail"));
        Assert.Contains("Accounts_ce · Account Name", g.Values.Single(v => v.Label == "E-mail").Source);
        Assert.Contains("Chrome Accounts · Email", g.Values.Single(v => v.Label == "E-mail").Source);
        Assert.Equal(("Ann Example", "111", "https://example.com/p.jpg"), (Of(g, "Full name"), Of(g, "UID"), Of(g, "Picture URL")));
        Assert.Empty(g.Pictures); // a picture held online is a value, never fetched
        Assert.DoesNotContain(g.Values, v => v.Label == "Installation source");
        Assert.DoesNotContain(cards.SelectMany(x => x.Values), v => v.Value is "p1" or "p2");

        var wa = cards[1];
        Assert.Equal("Google Play (com.android.vending)", Of(wa, "Installation source"));
        Assert.Contains(wa.Values, v => v is { Label: "Phone", Value: "+10000000001", Derived: true });
        Assert.Contains(wa.Values, v => v is { Label: "UID", Value: "10000000001@s.whatsapp.net", Derived: true });
        Assert.Equal(["Dump/data/data/com.whatsapp/files/me.jpg"], wa.Pictures);
        Assert.Equal("com.example.store", Of(cards[2], "Installation source"));

        var wx = cards[3];
        Assert.Equal(("wxid_a", "Nick"), (Of(wx, "UID"), Of(wx, "Nickname")));
        Assert.Equal($"{folder}/avatar/{Md5("wxid_a")[..2]}/{Md5("wxid_a")[2..4]}/user_hd_{Md5("wxid_a")}.png", wx.Pictures[0]);
        Assert.Equal("user42", Of(cards[4], "Account"));
    }

    [Fact]
    public void Accounts_overview_joins_an_id_under_another_label_and_keeps_a_number_once()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE accts (account_type TEXT, account_name TEXT);
                INSERT INTO accts VALUES ('com.instagram.android', '555');
                CREATE TABLE insta (user_id TEXT, username TEXT);
                INSERT INTO insta VALUES ('555', 'ann_example');
                CREATE TABLE wa (package TEXT, registration_screen_country_code TEXT, registration_screen_phone_number TEXT);
                INSERT INTO wa VALUES ('com.whatsapp', '1', '00000001');
                """);
        }
        ArtifactInfo Art(string name, string table, string? source, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 1, SourcePath = source,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var cards = AccountsOverview.Build(con, [
            Art("Accounts_ce", "accts", "Dump/data/system_ce/0/accounts_ce.db", "account_type", "account_name"),
            Art("Instagram - Accounts", "insta", null, "user_id", "username"),
            Art("WhatsApp - User Profile", "wa", null, "package", "registration_screen_country_code", "registration_screen_phone_number")]);
        // the system account's name is the app's user id: one Instagram card
        var ig = Assert.Single(cards, x => x.Title.StartsWith("Instagram"));
        Assert.Contains(ig.Values, v => v is { Label: "Username", Value: "ann_example" });
        // the number stored without its country code and the one built with it: once, the international one, from both
        var phone = Assert.Single(cards.Single(x => x.Title == "WhatsApp").Values, v => v.Label == "Phone");
        Assert.Equal("+100000001", phone.Value);
        Assert.Contains("Registration Screen Phone Number", phone.Source);
    }

    [Fact]
    public void An_account_type_of_an_unknown_app_names_its_maker_not_its_last_part()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE accts (account_type TEXT, account_name TEXT);
                INSERT INTO accts VALUES ('com.examplechat.account', 'user_a'), ('com.examplefit.di', 'user_b'), ('com.exampleim.android.imous', 'user_c');
                """);
        }
        using var con = CaseSession.OpenReadOnly(db);
        var cards = AccountsOverview.Build(con, [new ArtifactInfo
        {
            Category = "Accounts", Name = "Accounts_ce", TableName = "accts", RecordCount = 3, SourcePath = "Dump/data/system_ce/0/accounts_ce.db",
            Columns = [new ColumnInfo("account_type", "Account Type", null), new ColumnInfo("account_name", "Account Name", null)],
        }]);
        Assert.Equal(["examplechat", "examplefit", "exampleim"], cards.Select(x => x.Title).Order());
    }

    [Fact]
    public void Accounts_overview_reads_the_prefs_xml_and_account_uid_columns_of_the_new_leapp_versions()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE roblox (user_id_appstorage TEXT, user_id_prefs_xml TEXT, username_appstorage TEXT, username_prefs_xml TEXT,
                    display_name_appstorage TEXT, display_name_prefs_xml TEXT);
                INSERT INTO roblox VALUES ('', '777', '', 'rob_user', '', 'Rob');
                CREATE TABLE yandex (account_name TEXT, account_uid TEXT, default_email TEXT);
                INSERT INTO yandex VALUES ('yuser', '888', 'y@example.com');
                """);
        }
        ArtifactInfo Art(string name, string table, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 1,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var values = AccountsOverview.Build(con, [
            Art("Roblox - Account", "roblox", "user_id_appstorage", "user_id_prefs_xml", "username_appstorage", "username_prefs_xml",
                "display_name_appstorage", "display_name_prefs_xml"),
            Art("Yandex Disk Accounts", "yandex", "account_name", "account_uid", "default_email")]).SelectMany(x => x.Values).ToList();

        Assert.Contains(values, v => v is { Label: "UID", Value: "777" });
        Assert.Contains(values, v => v is { Label: "Username", Value: "rob_user" });
        Assert.Contains(values, v => v is { Label: "Full name", Value: "Rob" });
        Assert.Contains(values, v => v is { Label: "UID", Value: "888" });
        Assert.Contains(values, v => v is { Label: "E-mail", Value: "y@example.com" });
        Assert.Contains(AccountRoster.Collect(con, [Art("Roblox - Account", "roblox", "user_id_appstorage", "user_id_prefs_xml",
            "username_appstorage", "username_prefs_xml", "display_name_appstorage", "display_name_prefs_xml")]), e => e.Names.Contains("Rob"));
    }

    [Fact]
    public void Accounts_overview_on_ios_reads_the_apple_id_the_own_telegram_peer_and_the_account_of_the_chats()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE acct (account_desc TEXT, username TEXT, bundle_id TEXT);
                INSERT INTO acct VALUES ('iTunes Store', 'local', 'promotedcontentd'), ('iCloud', 'a@example.com', 'com.apple.Preferences'),
                                        ('Game Center', 'a@example.com', 'com.apple.Preferences'), ('CalDAV', '', 'com.apple.accountsd');
                CREATE TABLE buys (app_name TEXT, bundle_id TEXT, purchaser_apple_id TEXT, purchaser_id TEXT);
                INSERT INTO buys VALUES ('X', 'com.example.x', 'a@example.com', '123'), ('Y', 'com.example.y', 'a@example.com', '123');
                CREATE TABLE tga (account_id TEXT, user_id TEXT);
                INSERT INTO tga VALUES ('900', '555');
                CREATE TABLE tgp (account_id TEXT, peer_id TEXT, first_name TEXT, last_name TEXT, username TEXT, phone TEXT);
                INSERT INTO tgp VALUES ('900', '555', 'Ann', 'Example', '', '10000000003'), ('900', '777', 'Bob', 'Other', 'bob', '10000000009');
                CREATE TABLE tgm (text TEXT, account_id TEXT, account_user_id TEXT, account_name TEXT);
                INSERT INTO tgm VALUES ('hi', '900', '555', '10000000003');
                CREATE TABLE tgu (text TEXT, account_id TEXT);
                INSERT INTO tgu VALUES ('hi', '900');
                CREATE TABLE wam (message TEXT, account_id TEXT, account_name TEXT, app TEXT);
                INSERT INTO wam VALUES ('hi', '10000000004@s.whatsapp.net', 'Ann W', 'WhatsApp');
                """);
        }
        ArtifactInfo Art(string name, string table, bool chat, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 2,
            Conversation = chat ? new ConversationView(cols[1], null, cols[0], null, null, null, null, null, null, []) : null,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var cards = AccountsOverview.Build(con, [
            Art("Account Data", "acct", false, "account_desc", "username", "bundle_id"),
            Art("Purchased Apps History (storeUser)", "buys", false, "app_name", "bundle_id", "purchaser_apple_id", "purchaser_id"),
            Art("Telegram Accounts", "tga", false, "account_id", "user_id"),
            Art("Telegram Contacts & Peers", "tgp", false, "account_id", "peer_id", "first_name", "last_name", "username", "phone"),
            Art("Telegram Messages", "tgm", true, "text", "account_id", "account_user_id", "account_name"),
            Art("Telegram Messages (upstream)", "tgu", true, "text", "account_id"), // its Account ID is the account folder
            Art("WhatsApp - Messages", "wam", true, "message", "account_id", "account_name", "app")]);

        Assert.Equal(["Apple", "WhatsApp", "Telegram"], cards.Select(x => x.Title));
        string Of(AccountCard card, string label) => card.Values.Single(v => v.Label == label).Value;
        Assert.Equal(("a@example.com", "123"), (Of(cards[0], "E-mail"), Of(cards[0], "DSID")));
        Assert.Equal(["iCloud", "Game Center"], cards[0].Values.Where(v => v.Label == "Service").Select(v => v.Value));
        Assert.DoesNotContain(cards.SelectMany(x => x.Values), v => v.Value == "local");
        Assert.Contains(cards[1].Values, v => v is { Label: "UID", Value: "10000000004@s.whatsapp.net" });
        Assert.Contains(cards[1].Values, v => v is { Label: "Phone", Value: "+10000000004", Derived: true });
        Assert.Equal("Ann W", Of(cards[1], "Full name"));
        var tg = cards[2];
        Assert.Equal(("555", "900", "Ann Example", "10000000003"), (Of(tg, "UID"), Of(tg, "Account ID"), Of(tg, "Full name"), Of(tg, "Phone")));
        Assert.DoesNotContain(tg.Values, v => v.Value is "bob" or "Bob Other");
    }

    [Fact]
    public void Sim_history_merges_the_cards_by_iccid_then_imsi_then_number_with_first_and_last_dates()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE siminfo (user_id TEXT, number TEXT, imsi TEXT, display_name TEXT, carrier_name TEXT, icc_id TEXT);
                INSERT INTO siminfo VALUES ('0', '+391110000001', '222010000000001', 'Mine', 'Carrier A', '8939000000000000001F'), ('0', '', '222010000000002', '', 'Carrier B', '8939000000000000002');
                CREATE TABLE cst (verification_time INTEGER, phone_number TEXT, imsi TEXT, sim_slot TEXT);
                INSERT INTO cst VALUES (1700000000, '+391110000001', '222010000000001', '0'), (1710000000, '1110000001', '', '0'), (1720000000, '+399990000009', '', '1');
                CREATE TABLE calls (ts INTEGER, partner TEXT, sim_iccid TEXT, country_iso TEXT);
                INSERT INTO calls VALUES (1720000000, '+398880000008', '8939000000000000002', 'fr');
                CREATE TABLE uicc (icc_id TEXT, "phone_number_(as_stored)" TEXT);
                INSERT INTO uicc VALUES ('8939000000000000003', '+394440000004');
                """);
        }
        ArtifactInfo Art(string name, string table, (string Col, string? Type)[] cols) => new()
        {
            Category = "Device Information", Name = name, TableName = table, RecordCount = 3,
            Columns = cols.Select(x => new ColumnInfo(x.Col, string.Join(' ', x.Col.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), x.Type)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        DeviceFact[] facts = [new("Cellular", "SIM Cards", "Slot 2 -> ICCID: 8939000000000000002 | MSISDN: +392220000002 | Last Update: 2024-05-01 10:00:00+00:00", "subscriberInfo")];
        var cards = SimHistory.Collect(facts, con, [
            Art("siminfo", "siminfo", [("user_id", null), ("number", null), ("imsi", null), ("display_name", null), ("carrier_name", null), ("icc_id", null)]),
            Art("Constellation SIM Verifications", "cst", [("verification_time", "datetime"), ("phone_number", null), ("imsi", null), ("sim_slot", null)]),
            Art("Call Logs", "calls", [("ts", "datetime"), ("partner", null), ("sim_iccid", null), ("country_iso", null)]),
            Art("SIM Subscriptions Seen in UICC Log", "uicc", [("icc_id", null), ("phone_number_(as_stored)", null)])]);

        // card 1: the ICCID (F-padded), its IMSI's verification and the number-only one joined; card 2: the fact and the
        // siminfo row by ICCID and the call made with it (no country: a call's Country ISO is where it was made); a number
        // seen once stands alone; the UICC log's number is read as stored
        Assert.Equal(4, cards.Count);
        Assert.Contains(cards, x => x.Iccid == "8939000000000000003" && x.Number == "+394440000004");
        var one = cards[0];
        Assert.Equal("8939000000000000001F", one.Iccid);
        Assert.Equal("+391110000001\n1110000001", one.Number);
        Assert.Equal("Carrier A", one.Carrier);
        Assert.StartsWith(ValueFormatter.FormatTime(DateTimeOffset.FromUnixTimeSeconds(1700000000)), one.FirstSeen);
        Assert.StartsWith(ValueFormatter.FormatTime(DateTimeOffset.FromUnixTimeSeconds(1710000000)), one.LastSeen);
        Assert.Equal("siminfo\nConstellation SIM Verifications", one.Sources);
        var two = cards.Single(x => x.Iccid == "8939000000000000002");
        Assert.Equal(("+392220000002", "222010000000002", "Carrier B", "2"), (two.Number, two.Imsi, two.Carrier, two.Slot));
        Assert.Equal("2024-05-01 10:00:00+00:00 (subscriberInfo)", two.FirstSeen);
        Assert.Contains("Call Logs", two.Sources);
        Assert.Equal("", two.Country);
        Assert.Contains(cards, x => x.Number == "+399990000009" && x.Iccid == "" && x.Slot == "1");
        Assert.DoesNotContain(cards, x => x.Number.Contains("8880000008"));
        Assert.True(LeappDeviceInfo.IsSim("siminfo"));
    }

    [Fact]
    public void Life_events_take_only_the_wipes_of_the_recovery_history_and_the_backups_made()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE rh (timestamp TEXT, wipe TEXT, activity TEXT);
                INSERT INTO rh VALUES ('2026-04-17 11:37:27', '', 'Update package (--update_package)'), ('2026-05-01 08:00:00', 'Yes', 'Wipe requested (--wipe_data)');
                CREATE TABLE er (timestamp TEXT, event TEXT, details TEXT);
                INSERT INTO er VALUES ('2026-01-12 05:55:11+00:00', 'SHUTDOWN', 'REASON: [FactoryTest] powreset');
                CREATE TABLE bs (ts INTEGER, name TEXT);
                INSERT INTO bs VALUES (17145576 * 100, 'backup-1.xml');
                CREATE TABLE sm (ts INTEGER, body TEXT);
                INSERT INTO sm VALUES (17145576 * 100, 'hello');
                CREATE TABLE pp (timestamp TEXT, event TEXT, factory_reset_reason_present TEXT);
                INSERT INTO pp VALUES ('2026-06-27 02:02:01', 'reboot,ota', 'no');
                """);
        }
        ArtifactInfo Art(string cat, string name, string table, (string Col, string? Type)[] cols) => new()
        {
            Category = cat, Name = name, TableName = table, RecordCount = 2,
            Columns = cols.Select(x => new ColumnInfo(x.Col, char.ToUpperInvariant(x.Col[0]) + x.Col[1..], x.Type)).ToList(),
        };
        var arts = new[]
        {
            Art("Wipe & Setup", "sRecoveryhist", "rh", [("timestamp", null), ("wipe", null), ("activity", null)]),
            Art("Wipe & Setup", "Errp", "er", [("timestamp", null), ("event", null), ("details", null)]),
            Art("SMS", "SMS Backup and Restore Backup Sets", "bs", [("ts", "datetime"), ("name", null)]),
            Art("SMS", "SMS Backup and Restore Messages", "sm", [("ts", "datetime"), ("body", null)]),
            Art("Device Information", "Persistent Properties - Matched Text Observations", "pp",
                [("timestamp", null), ("event", null), ("factory_reset_reason_present", null)]),
        };
        using var con = CaseSession.OpenReadOnly(db);
        // an OTA restart whose "factory reset reason present" column says no is none either;
        // the update is not a wipe, a FactoryTest restart neither; the app "SMS Backup and Restore" restores nothing
        Assert.Equal(["Wiped (factory reset)|2026-05-01 08:00:00|sRecoveryhist|Wipe requested (--wipe_data)", "Backup made|2024-05-01 10:00:00 UTC|SMS Backup and Restore Backup Sets|backup-1.xml"],
            DeviceOverview.LifeEvents([], con, arts).Select(e => $"{e.Kind}|{e.When}|{e.Source}|{e.Event}"));
    }

    [Fact]
    public void The_overview_shows_the_last_sim_and_the_wipe_setup_and_restore_dates()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE siminfo (number TEXT, imsi TEXT, carrier_name TEXT, icc_id TEXT, user_id TEXT);
                INSERT INTO siminfo VALUES ('+10000000001', '222010000000001', 'Old Carrier', '8939000000000000001', '0'), ('+10000000002', '222010000000002', 'New Carrier', '8939000000000000002', '0');
                CREATE TABLE migr (ts INTEGER, kind TEXT);
                INSERT INTO migr VALUES (1714557600, 'restore'), (1717236000, 'update'), (NULL, 'x');
                CREATE TABLE wx (field_id TEXT, value TEXT, account_uin TEXT);
                INSERT INTO wx VALUES ('2', 'wxid_example', '1'), ('4', 'Ann W', '1'), ('6', '+390000000000', '1'), ('9', 'other', '1');
                CREATE TABLE pp (ts INTEGER, event TEXT);
                INSERT INTO pp VALUES (1739303385, 'reboot'), (1745833132, 'reboot factory_reset');
                CREATE TABLE sf (time_utc INTEGER, setting TEXT, value TEXT, source_file TEXT);
                INSERT INTO sf VALUES (NULL, 'user_setup_complete', '1', '/data/system/users/0/settings_secure.xml'), (NULL, 'device_provisioned', '1', '/data/system/users/0/settings_global.xml');
                CREATE TABLE au (created INTEGER, last_logged_in INTEGER, last_entered_foreground INTEGER, user_id TEXT, user_name TEXT, user_type TEXT, record_status TEXT);
                INSERT INTO au VALUES (1714557600, 1717236000, NULL, '150', 'Secure Folder', 'android.os.usertype.profile.MANAGED', 'User record'), (1700000000, NULL, NULL, '0', 'Owner', 'android.os.usertype.full.SYSTEM', 'User record'), (NULL, NULL, NULL, '10', NULL, NULL, 'Index entry without returned user record (missing)');
                CREATE TABLE cst (verification_time INTEGER, phone_number TEXT, imsi TEXT, state TEXT, sim_slot TEXT);
                INSERT INTO cst VALUES (1777398122, '+10000000009', '222010000000009', '3', '0'), (1700000000, '+10000000008', '222010000000008', '3', '1');
                """);
        }
        ArtifactInfo Art(string cat, string name, string table, (string Col, string? Type)[] cols) => new()
        {
            Category = cat, Name = name, TableName = table, RecordCount = 3,
            Columns = cols.Select(x => new ColumnInfo(x.Col, string.Join(' ', x.Col.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), x.Type)).ToList(),
        };
        var arts = new[]
        {
            Art("Device Information", "siminfo", "siminfo", [("number", null), ("imsi", null), ("carrier_name", null), ("icc_id", null), ("user_id", null)]),
            Art("OS Updates", "Migrations", "migr", [("ts", "datetime"), ("kind", null)]),
            Art("WeChat", "WeChat - Account", "wx", [("field_id", null), ("value", null), ("account_uin", null)]),
            Art("Wipe & Setup", "Persistent Properties - Matched Text Observations", "pp", [("ts", "datetime"), ("event", null)]),
            Art("Wipe & Setup", "Setup Flags", "sf", [("time_utc", "datetime"), ("setting", null), ("value", null), ("source_file", null)]),
            Art("Device Users", "Android Users and Profiles", "au", [("created", "datetime"), ("last_logged_in", "datetime"), ("last_entered_foreground", "datetime"), ("user_id", null), ("user_name", null), ("user_type", null), ("record_status", null)]),
            Art("Device Information", "Constellation SIM Verifications", "cst", [("verification_time", "datetime"), ("phone_number", null), ("imsi", null), ("state", null), ("sim_slot", null)]),
        };
        using var con = CaseSession.OpenReadOnly(db);
        // no SIM in the device information: the last row of the SIM artifact, its SIM columns only
        Assert.Equal(["Number=+10000000002", "Imsi=222010000000002", "Carrier Name=New Carrier", "Icc Id=8939000000000000002"],
            DeviceOverview.LastSim([], con, arts).Select(x => $"{x.Label}={x.Value}"));
        // without one with an ICCID: the latest row of an artifact named for SIM cards with an IMSI or a number, with its date
        Assert.Equal(["Verification Time=2026-04-28 17:42:02 UTC", "Phone Number=+10000000009", "Imsi=222010000000009", "Sim Slot=0"],
            DeviceOverview.LastSim([], con, arts.Where(a => a.Name != "siminfo")).Select(x => $"{x.Label}={x.Value}"));
        // SIM records in the device information: the one updated last, then the other SIM facts not in it
        DeviceFact F(string cat, string label, string value) => new(cat, label, value, "src");
        var facts = new[]
        {
            F("Cellular", "SIM Cards", "Slot 1 -> ICCID: 111 | MSISDN: +1 | Last Update: 2026-06-15 17:33:32+00:00"),
            F("Cellular", "SIM Cards", "Slot 1 -> ICCID: 222 | MSISDN: +2 | Last Update: 2026-07-01 08:00:00+00:00"),
            F("Cellular", "Last Known ICCID", "222"), F("Cellular", "Last Good IMSI", "333"),
            F("Wipe Indicators", ".obliterated", "2025-01-02 03:04:05+00:00"), F("Device Information", "Model", "X"),
        };
        Assert.Equal(["SIM slot=1", "ICCID=222", "MSISDN=+2", "Last Update=2026-07-01 08:00:00+00:00", "Last Good IMSI=333"],
            DeviceOverview.LastSim(facts, con, arts).Select(x => $"{x.Label}={x.Value}"));
        // the Android users by id, each with its name, type and dates as stored; the status only when it is not a user record
        Assert.Equal(["User 0=Owner\nandroid.os.usertype.full.SYSTEM\nCreated 2023-11-14 22:13:20 UTC", "User 10=Index entry without returned user record (missing)",
            "User 150=Secure Folder\nandroid.os.usertype.profile.MANAGED\nCreated 2024-05-01 10:00:00 UTC\nLast logged in 2024-06-01 10:00:00 UTC"],
            DeviceOverview.Users(con, arts).Select(x => $"{x.Label}={x.Value}"));
        var life = DeviceOverview.Lifecycle(facts, con, arts);
        // one entry per kind, a line per event "when · where · what": of the persistent properties only the factory reset, of
        // the migrations only the restore (an update is not one); a setting with no date says so, with its value
        Assert.Equal(["Wiped (factory reset)", "Set up", "Backup restored"], life.Select(x => x.Label));
        var wiped = life[0].Value.Split('\n');
        Assert.Equal(2, wiped.Length);
        Assert.StartsWith("2025-01-02 03:04:05", wiped[0]);
        Assert.EndsWith(" · Wipe Indicators · obliterated", wiped[0]);
        Assert.Equal("2025-04-28 09:38:52 UTC · Persistent Properties - Matched Text Observations · reboot factory_reset", wiped[1]);
        Assert.Equal("no date · Setup Flags · user_setup_complete = 1\nno date · Setup Flags · device_provisioned = 1", life[1].Value);
        Assert.Equal("2024-05-01 10:00:00 UTC · Migrations · restore", life[2].Value);
        // a key-value account artifact (WeChat's userinfo): its id, name and number by field id, the other fields not
        var wx = AccountRoster.Collect(con, arts).Single(x => x.Service == "WeChat");
        Assert.Equal(("WeChat", "wxid_example", "Ann W"), (wx.Service, wx.Account, wx.Names));
        Assert.Equal(["WeChat ID=wxid_example", "Phone Number=+390000000000"], wx.Ids.Select(i => $"{i.Label}={i.Value}"));
        // the users tab: one row per user id, the status blank for a user record
        Assert.Equal(["0|Owner|", "10||Index entry without returned user record (missing)", "150|Secure Folder|"],
            DeviceOverview.UserTable(con, arts).Select(u => $"{u.Id}|{u.Name}|{u.Status}"));
        Assert.Equal("2024-05-01 10:00:00 UTC", DeviceOverview.UserTable(con, arts).Single(u => u.Id == "150").Created);
    }

    [Fact]
    public void The_device_profile_reads_fixed_rows_per_group_per_user_and_falls_back_to_the_device_information()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE b (key TEXT, value TEXT);
                INSERT INTO b VALUES ('Manufacturer', 'Acme'), ('Android Version', '14'), ('Model', 'M-1');
                CREATE TABLE ss (user TEXT, name TEXT, value TEXT);
                INSERT INTO ss VALUES ('0', 'android_id', 'aaaa'), ('10', 'android_id', 'bbbb'), ('0', 'mock_location', '0'), ('10', 'mock_location', '0');
                CREATE TABLE sg (user TEXT, name TEXT, value TEXT, package TEXT);
                INSERT INTO sg VALUES ('0', 'adb_enabled', '1', ''), ('0', 'device_name', '', '');
                CREATE TABLE pp (property TEXT, value TEXT, record_order TEXT);
                INSERT INTO pp VALUES ('persist.sys.timezone', 'Europe/Rome', '1'), ('persist.sys.locale', 'it-IT', '2');
                """);
        }
        ArtifactInfo Art(string name, string table, string[] cols) => new()
        {
            Category = "Device Information", Name = name, TableName = table, RecordCount = 3,
            Columns = cols.Select(x => new ColumnInfo(x, char.ToUpperInvariant(x[0]) + x[1..], null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var p = DeviceOverview.Profile(con, [Art("Build", "b", ["key", "value"]), Art("settingsSecure", "ss", ["user", "name", "value"]),
            Art("Settings Global", "sg", ["user", "name", "value", "package"]), Art("Persistent Properties - Store Records", "pp", ["property", "value", "record_order"])],
            [("Model", "From UFD"), ("Serial number", "SN-1"), ("IMEI / MEID", "")]);
        // the artifact wins over the overview; a value per user when the users differ; a switch said in words; empty left out
        Assert.Equal(["Common info|Android version|14", "Common info|Android ID|aaaa (user 0)\nbbbb (user 10)", "Common info|Time zone|Europe/Rome", "Device|Manufacturer|Acme", "Device|Model|M-1",
            "Device|Serial number|SN-1", "Settings|Mock locations|0 (off)", "Settings|USB debugging (ADB)|1 (on)"], p.Select(e => $"{e.Group}|{e.Label}|{e.Value}"));
        Assert.Equal("Build · Model", p.Single(e => e.Label == "Model").Hint);
        Assert.StartsWith("Device information", p.Single(e => e.Label == "Serial number").Hint);
        Assert.Empty(DeviceOverview.Profile(con, [], []));
        // the MCC: the first three digits of an IMSI, nothing from anything else
        Assert.Equal(["222", "", "", ""], new[] { "222010000000001", "22201", "2220100000000x1", "" }.Select(SimHistory.MccOf));
    }

    [Fact]
    public void The_accounts_summary_lists_each_name_number_address_and_app_id_once_then_the_sites()
    {
        AccountEntry E(string service, string sources, string names, params (string Label, string Value)[] ids) =>
            new(service, ids[0].Value, names, sources, [.. ids.Select(i => new AccountId(i.Label, i.Value))]);
        var g = AccountRoster.Summarize([
            E("com.google", "Accounts_ce", "", ("Account Name", "a@example.com")),
            E("Google Account History", "Google Account History", "", ("Account Name", "b@example.com")),
            E("Chrome Autofill", "Chrome Autofill - Profiles", "Ann Example", ("Email", "a@example.com"), ("Phone Number", "+39 300 000 0000")),
            E("WhatsApp", "WhatsApp - User Profile", "Ann", ("Registration Screen Phone Number", "3000000000")),
            E("WhatsApp", "WhatsApp - Account Identification", "", ("Account ID", "com.whatsapp")), // the package, not the user
            E("com.bunq", "Account Extras", "", ("Account Name", "c@example.com")),
            E("MonetaryAccountBank", "bunq - Monetary Accounts", "A. Example", ("User Id", "71565419"), ("Account Id", "123456")),
            E("CloudKit", "Account Data", "", ("Username", "d@example.com")),
            E("Game Center", "Account Data", "", ("Username", "d@example.com")),
            E("https://www.example.com/login", "Google Password Manager - Saved Logins", "", ("Username", "ann1")),
            E("https://login.example.com/", "Google Password Manager - Saved Logins", "", ("Username", "ann2")),
            E("android://h@com.example.app/", "Google Password Manager - Saved Logins", "", ("Username", "ann3")),
        ]);
        // value | found in | detail
        IEnumerable<string> Lines(string title) => g.Single(x => x.Title == title).Rows.Select(r => $"{r.Value} | {r.Where} | {r.Detail}");
        Assert.Equal(["Names and nicknames", "Phone numbers", "E-mail addresses", "User IDs and usernames in apps", "Sites and apps with a saved login (password manager)"],
            g.Select(x => x.Title));
        Assert.Equal(["A. Example | bunq | bunq - Monetary Accounts", "Ann Example | Chrome, WhatsApp | Chrome Autofill - Profiles, WhatsApp - User Profile"],
            Lines("Names and nicknames")); // "Ann" is in "Ann Example"
        Assert.Equal(["+39 300 000 0000 | Chrome, WhatsApp | Chrome Autofill - Profiles, WhatsApp - User Profile"], Lines("Phone numbers")); // the same number without its country code
        Assert.Equal(["a@example.com | Google, Chrome | Accounts_ce, Chrome Autofill - Profiles", "b@example.com | Google | Google Account History",
            "c@example.com | bunq | Account Extras", "d@example.com | Apple | Account Data"], Lines("E-mail addresses"));
        Assert.Equal(["User Id: 71565419 | bunq | A. Example   ·   Account Id: 123456"], Lines("User IDs and usernames in apps"));
        Assert.Equal(["app com.example.app |  | ann3", "example.com |  | ann1, ann2"], Lines("Sites and apps with a saved login (password manager)"));
    }

    [Fact]
    public void The_accounts_leave_out_the_device_users_and_the_accounts_an_app_keeps_for_itself()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE ac (account_name TEXT, account_type TEXT);
                INSERT INTO ac VALUES ('Meet', 'com.google.android.apps.tachyon'), ('WhatsApp', 'com.whatsapp'), ('a@example.com', 'com.google'), ('s@example.com', 'com.osp.app.signin'),
                                      ('Intesa Sanpaolo', 'com.example.intesasanpaolo'), ('m@example.com', 'com.android.email');
                CREATE TABLE au (user_id TEXT, user_name TEXT);
                INSERT INTO au VALUES ('0', 'Owner'), ('150', 'Secure Folder');
                CREATE TABLE ld (username TEXT, origin_url TEXT);
                INSERT INTO ld VALUES ('ann1', 'https://www.example.com/login');
                """);
        }
        ArtifactInfo Art(string name, string table, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 2,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        ArtifactInfo[] arts = [Art("Accounts_ce", "ac", "account_name", "account_type"), Art("Android Users and Profiles", "au", "user_id", "user_name"),
            Art("Login Data", "ld", "username", "origin_url")];
        var g = AccountRoster.Summarize(AccountRoster.Collect(con, arts));
        IEnumerable<string> Lines(string title) => g.Single(x => x.Title == title).Rows.Select(r => $"{r.Value} | {r.Where}");
        // Meet, WhatsApp and Intesa Sanpaolo name the app, not an account; the users of the device are not accounts; Chrome's login is a site's
        Assert.Equal(["E-mail addresses", "Sites and apps with a saved login (password manager)"], g.Select(x => x.Title));
        Assert.Equal(["a@example.com | Google", "m@example.com | E-mail app", "s@example.com | Samsung"], Lines("E-mail addresses"));
        Assert.Equal(["example.com | "], Lines("Sites and apps with a saved login (password manager)"));
        Assert.Equal(["Google", "E-mail app", "Samsung"], AccountsOverview.Build(con, arts).Select(x => x.Title));
    }

    [Fact]
    public void The_phone_numbers_come_from_the_apps_own_account_stores_google_and_the_backup_info_never_from_someone_elses()
    {
        using var c = new SyntheticCase();
        var db = Path.Combine(c.Report, "_lava_artifacts.db");
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            w.Open();
            w.Exec("""
                CREATE TABLE th (threema_id TEXT, linked_mobile_number TEXT);
                INSERT INTO th VALUES ('ABCD1234', '+30000001');
                CREATE TABLE ds (email TEXT, mobile_number TEXT);
                INSERT INTO ds VALUES ('d@example.com', '3000002');
                CREATE TABLE gc (phone_number TEXT);
                INSERT INTO gc VALUES ('+39000003');
                CREATE TABLE ib (property TEXT, property_value TEXT);
                INSERT INTO ib VALUES ('Device Name', 'Phone 1'), ('Phone Number', '+39 0000 4');
                CREATE TABLE bk (email TEXT, contact_phone TEXT, has_confirmed_phone TEXT, phone_country_code TEXT);
                INSERT INTO bk VALUES ('b@example.com', '+40000005', '1', '+40');
                CREATE TABLE tu (display_name TEXT, phone_number TEXT);
                INSERT INTO tu VALUES ('Bob', '+50000006');
                """);
        }
        ArtifactInfo Art(string name, string table, params string[] cols) => new()
        {
            Category = "Accounts", Name = name, TableName = table, RecordCount = 2,
            Columns = cols.Select(x => new ColumnInfo(x, string.Join(' ', x.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), null)).ToList(),
        };
        using var con = CaseSession.OpenReadOnly(db);
        var g = AccountRoster.Summarize(AccountRoster.Collect(con, [Art("Threema - Account", "th", "threema_id", "linked_mobile_number"),
            Art("Deepseek User Info", "ds", "email", "mobile_number"), Art("Constellation SIM Verifications", "gc", "phone_number"),
            Art("iTunes Backup Information", "ib", "property", "property_value"),
            Art("Booking - Account Profile", "bk", "email", "contact_phone", "has_confirmed_phone", "phone_country_code"),
            Art("Teams User Information", "tu", "display_name", "phone_number")]));
        // a linked number, a national one, Google's check of the SIM and the backup's; a contact's and the users of a chat app are not the user's
        Assert.Equal(["+30000001 | Threema | Threema - Account", "3000002 | Deepseek User Info | Deepseek User Info",
            "+39000003 | Google | Constellation SIM Verifications", "+39 0000 4 | Apple | iTunes Backup Information"],
            g.Single(x => x.Title == "Phone numbers").Rows.Select(r => $"{r.Value} | {r.Where} | {r.Detail}"));
        Assert.Equal(["b@example.com", "d@example.com"], g.Single(x => x.Title == "E-mail addresses").Rows.Select(r => r.Value));
    }

    [Fact]
    public void Statistics_count_one_to_one_parties_positions_and_user_activity()
    {
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var st = Statistics.Compute(s);

        // two chats, one party each besides the device: one received and one sent message per party
        var parties = st.Interactions.OrderBy(i => i.Key).ToList();
        Assert.Equal(["tel:+393331111111", "tel:+393333333333"], parties.Select(i => i.Key));
        Assert.All(parties, i => { Assert.Equal(2, i.Count); Assert.Equal(1, i.Sent); });
        Assert.Equal(SyntheticCase.T0 + 60, parties[0].Last);
        Assert.True(parties[0].LastSent);

        var trips = Assert.Single(st.Positions);
        Assert.Equal("Trips", trips.Name);
        // a trip's start and destination are named by the record (a planned route), not visits: no frequent place
        Assert.All(trips.Points, p => Assert.True(p.Cited));
        Assert.Empty(Statistics.Places(trips.Points));

        // user activity: one event per chat message; trips are not the user's doing
        var map = Statistics.Activity(Statistics.UserEvents(s).Result.SelectMany(e => e.Epochs));
        Assert.Equal(4, map.Total);
        Assert.Equal(4, map.WeekHours.Sum());
    }

    [Fact]
    public void A_chat_picture_comes_from_Profile_Photos_by_JID_and_App_value_else_the_list_shows_initials()
    {
        using var c = new SyntheticCase();
        var lava = Path.Combine(c.Report, "_lava_data.lava");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(lava))!;
        foreach (var (key, cols) in new[] { ("get_pp", """{"jid": "JID", "photo": "Photo"}"""), ("get_pp_app", """{"jid": "JID", "app": "App", "photo": "Photo"}""") })
            json["artifacts"]!["Messages"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse($$"""
                {"artifact_key": "{{key}}", "name": "Chat {{key}} - Profile Photos", "tablename": "{{key}}", "module": "chat",
                 "column_map": {{cols}}, "record_count": 1, "object_columns": [{"name": "photo", "type": "media"}]}
                """));
        File.WriteAllText(lava, json.ToJsonString());
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            db.Open();
            db.Exec("""
                CREATE TABLE get_pp (jid TEXT, photo TEXT); INSERT INTO get_pp VALUES ('1', 'ref2');
                CREATE TABLE get_pp_app (jid TEXT, app TEXT, photo TEXT); INSERT INTO get_pp_app VALUES ('2', 'WhatsApp', 'ref1');
                INSERT INTO get_pp_app VALUES ('3', 'WhatsApp', 'ref1'); INSERT INTO get_pp_app VALUES ('3', 'WhatsApp Business', 'ref2');
                """);
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var chats = ConversationBuilder.Build(con, s, s.Manifest.Artifacts.Single(a => a.TableName == "get_chat"), 100).Conversations;
        ConversationBuilder.SetPhotos(con, s, chats);
        var one = chats.Single(x => x.Key == "1");
        var two = chats.Single(x => x.Key == "2");
        Assert.Equal("bbb.png", Path.GetFileName(one.Photo?.ExtractionPath));   // JID 1, artifact without an App column
        Assert.Equal("aaa.jpg", Path.GetFileName(two.Photo?.ExtractionPath));   // no App value here: the one App value holding JID 2
        Assert.Equal("#", two.Initials);                                         // a number has no letters
        Assert.Equal(1, one.AttachmentCount);
        Assert.Equal("+393331111111", one.ParticipantNames);

        // the chat details and the participants read the same records, each with where it comes from
        var photos = new ProfilePhotos(con, s, one.Artifact!.Category);
        var p1 = photos.Find("Telegram", "1")!;                                 // no record of that App value: the App-less record
        Assert.Equal(("Chat get_pp - Profile Photos", 1L, "1", ""), (p1.Artifact.Name, p1.RowId, p1.Jid, p1.App));
        Assert.Equal("bbb.png", Path.GetFileName(p1.Picture.ExtractionPath));
        var p2 = photos.Find("WhatsApp", "2")!;
        Assert.Equal(("Chat get_pp_app - Profile Photos", "WhatsApp"), (p2.Artifact.Name, p2.App));
        Assert.Equal("WhatsApp", photos.Find("", "2")!.App);                     // no App value: the only App value holding JID 2
        Assert.Null(photos.Find("Telegram", "2"));                               // another App value's record, never this one's
        Assert.Null(photos.Find("", "3"));                                       // two App values hold JID 3: neither
        Assert.Equal("WhatsApp Business", photos.Find("WhatsApp Business", "3")!.App);
        Assert.Null(photos.Find("", "4"));                                       // no record
    }
}
