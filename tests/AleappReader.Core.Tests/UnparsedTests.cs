using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AleappReader.Core.Tests;

/// <summary>The stores no module reads: inventory by content, recipes checked against the schema, values read by LEXIS.</summary>
public sealed class UnparsedTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    const string App = "Dump/data/data/com.example.app";

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    string Put(string rel, byte[] bytes)
    {
        var p = Path.Combine(_root, "x", rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    void PutText(string rel, string text) => Put(rel, Encoding.UTF8.GetBytes(text));

    void PutDb(string rel, params string[] sql)
    {
        var p = Put(rel, []);
        File.Delete(p);
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = p, Pooling = false }.ToString());
        con.Open();
        foreach (var s in sql)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = s;
            cmd.ExecuteNonQuery();
        }
    }

    // a time in milliseconds, built at run time
    static readonly long Ms = SyntheticCase.T0 * 1000;

    void BuildExtraction()
    {
        PutDb($"{App}/databases/msgs",
            "CREATE TABLE android_metadata(locale TEXT)", "INSERT INTO android_metadata VALUES ('en_US')",
            "CREATE TABLE message(_id INTEGER PRIMARY KEY, body TEXT, ts INTEGER, peer TEXT)",
            $"INSERT INTO message(body, ts, peer) VALUES ('hello', {Ms}, 'p1'), ('again', {Ms + 60_000}, 'p2'), ('odd', 42, 'p1')",
            "CREATE VIRTUAL TABLE msg_fts USING fts5(body)", "INSERT INTO msg_fts VALUES ('hello')",
            "CREATE TABLE empty_one(a TEXT)");
        Put($"{App}/databases/msgs-wal", [1, 2, 3]);
        PutDb($"{App}/databases/parsed.db", "CREATE TABLE t(a TEXT)", "INSERT INTO t VALUES ('x')");
        PutDb($"{App}/databases/matched.db", "CREATE TABLE t(a TEXT)", "INSERT INTO t VALUES ('x')");
        PutText($"{App}/shared_prefs/prefs.xml",
            "<?xml version='1.0' encoding='utf-8' standalone='yes' ?><map><string name=\"user\">u1</string>" +
            "<boolean name=\"on\" value=\"true\" /><set name=\"s\"><string>a</string><string>b</string></set></map>");
        PutText($"{App}/files/conf.plist",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>a</key><string>x</string>" +
            "<key>n</key><integer>5</integer></dict></plist>");
        PutText($"{App}/files/state.json", "{\"a\":{\"b\":1},\"list\":[1,2]}");
        PutText($"{App}/files/items.json", "[{\"id\":1,\"t\":\"x\"},{\"id\":2,\"u\":\"y\"}]");
        Put($"{App}/files/default.realm", [.. new byte[16], .. "T-DB"u8.ToArray(), .. new byte[8]]);
        PutText($"{App}/app_webview/leveldb/CURRENT", "MANIFEST-000001\n");
        Put($"{App}/app_webview/leveldb/MANIFEST-000001", [0, 1, 2, 3]);
        Put($"{App}/databases/secret.db", [9, 0, 7, 0, 5]);
        PutText($"{App}/files/readme.txt", "plain text is not a store");
    }

    List<UnparsedStore> Inventory()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var reads = new ModuleReads([$"{App}/databases/parsed.db"], [$"/data/data/com.example.app/databases/matched.db"]);
        return UnparsedStores.Inventory(x, reads, d => d.Contains("com.example.app") ? "com.example.app" : null);
    }

    [Fact]
    public void Inventory_finds_stores_by_content_with_how_the_modules_cover_them()
    {
        var stores = Inventory();
        var by = stores.ToDictionary(s => s.Path);

        var msgs = by[$"{App}/databases/msgs"];
        Assert.Equal(UnparsedStores.Sqlite, msgs.Type);
        Assert.Equal("com.example.app", msgs.App);
        Assert.Equal(2, msgs.Tables); // message and empty_one: not android_metadata, not the full-text table nor its shadows
        Assert.Equal(3, msgs.Rows);
        Assert.False(msgs.Matched);
        Assert.Equal(UnparsedStores.NotRead, msgs.Coverage);
        Assert.Equal(16, msgs.Fingerprint.Length);

        // a store a result names is listed too, as parsed by a module
        Assert.Equal(UnparsedStores.Parsed, by[$"{App}/databases/parsed.db"].Coverage);
        Assert.DoesNotContain($"{App}/databases/msgs-wal", by.Keys);
        Assert.DoesNotContain($"{App}/files/readme.txt", by.Keys);
        Assert.True(by[$"{App}/databases/matched.db"].Matched);
        Assert.Equal(UnparsedStores.NotRead, by[$"{App}/databases/matched.db"].Coverage); // a pattern's hit alone reads nothing

        Assert.Equal(UnparsedStores.Preferences, by[$"{App}/shared_prefs/prefs.xml"].Type);
        Assert.Equal(3, by[$"{App}/shared_prefs/prefs.xml"].Fields);
        Assert.Equal(UnparsedStores.Plist, by[$"{App}/files/conf.plist"].Type);
        Assert.Equal(2, by[$"{App}/files/conf.plist"].Fields);
        Assert.Equal(2, by[$"{App}/files/state.json"].Fields); // a.b and list: a list of plain values is one value
        Assert.Equal(2, by[$"{App}/files/items.json"].Rows);
        Assert.Equal(3, by[$"{App}/files/items.json"].Fields); // id, t, u
        Assert.Equal(UnparsedStores.Realm, by[$"{App}/files/default.realm"].Type);
        Assert.False(by[$"{App}/files/default.realm"].Readable);
        Assert.Equal(UnparsedStores.LevelDb, by[$"{App}/app_webview/leveldb"].Type);
        Assert.Equal(UnparsedStores.NotSqlite, by[$"{App}/databases/secret.db"].Type);

        Assert.Equal(msgs, stores[0]); // not read by a module first, then readable first, most rows first
        Assert.True(stores.TakeWhile(s => s.NotRead).Count() == stores.Count(s => s.NotRead));
    }

    [Fact]
    public void Inventory_of_one_app_reads_only_its_folders_and_finds_what_the_whole_census_finds_there()
    {
        BuildExtraction();
        PutDb("Dump/data/data/com.other.app/databases/o.db", "CREATE TABLE t(a TEXT)", "INSERT INTO t VALUES ('x')");
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var reads = new ModuleReads([$"{App}/databases/parsed.db"], []);
        string? AppOf(string d) => d.Contains("com.example.app") ? "com.example.app" : d.Contains("com.other.app") ? "com.other.app" : null;
        var whole = UnparsedStores.Inventory(x, reads, AppOf);
        var one = UnparsedStores.Inventory(x, reads, AppOf, only: rel => AppOf(EvidenceOrigin.DevicePath(rel)) == "com.example.app");

        Assert.Contains(whole, s => s.App == "com.other.app");
        Assert.DoesNotContain(one, s => s.App == "com.other.app");
        Assert.Equal(whole.Where(s => s.App == "com.example.app"), one);   // same stores, same coverage, same order
    }

    [Fact]
    public void Coverage_counts_artifacts_without_records_and_a_folder_covers_only_a_LevelDB()
    {
        var reads = new ModuleReads([$"{App}/databases/Parsed.DB", "/data/data/com.example.app/app_webview/Default/Local Storage/leveldb/"],
            ["/data/data/com.example.app/databases/matched.db"], [$"{App}/databases/empty.db"]);
        Assert.Equal(UnparsedStores.Parsed, reads.Coverage($"{App}/databases/parsed.db")); // another case, no file spelled as recorded
        Assert.Equal(UnparsedStores.ReadEmpty, reads.Coverage($"{App}/databases/empty.db")); // named by an artifact with no records
        Assert.Equal(UnparsedStores.NotRead, reads.Coverage($"{App}/databases/matched.db")); // a module's pattern found it, none read it
        Assert.True(reads.Matches($"{App}/databases/matched.db"));
        Assert.Equal(UnparsedStores.Parsed, reads.Coverage($"{App}/app_webview/Default/Local Storage/leveldb")); // the folder itself
        Assert.Equal(UnparsedStores.NotRead, reads.Coverage($"{App}/app_webview/Default/Local Storage/leveldb/000003.log")); // not a file in it
        Assert.Equal(UnparsedStores.NotRead, reads.Coverage($"{App}/databases/other.db"));
        // an extraction root, /data/data or a package root named covers no database under databases/
        Assert.Equal(UnparsedStores.NotRead, new ModuleReads(["Dump", "/data/data", "/data/data/com.example.app"], []).Coverage($"{App}/databases/other.db"));
        var files = new ModuleReads([$"{App}/files"], []);
        Assert.Equal(UnparsedStores.NotRead, files.Coverage($"{App}/files/state.json")); // a folder recorded covers no file in it
        // a pattern's hit is the file itself, never the files of a folder it found
        var hits = new ModuleReads([], [$"{App}/databases"]);
        Assert.False(hits.Matches($"{App}/databases/msgs"));
        Assert.True(new ModuleReads([], ["/data/data/com.example.app/databases/msgs"]).Matches($"{App}/databases/msgs"));

        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var by = UnparsedStores.Inventory(x, new ModuleReads(["/data/data/com.example.app/app_webview/leveldb", $"{App}/files"], [],
            [$"{App}/databases/msgs"]), _ => null).ToDictionary(s => s.Path);
        Assert.Equal(UnparsedStores.Parsed, by[$"{App}/app_webview/leveldb"].Coverage); // a LevelDB folder a module names
        Assert.Equal(UnparsedStores.NotRead, by[$"{App}/files/state.json"].Coverage); // its folder recorded: not this file
        Assert.Equal(UnparsedStores.ReadEmpty, by[$"{App}/databases/msgs"].Coverage);
        Assert.Equal(UnparsedStores.NotRead, by[$"{App}/shared_prefs/prefs.xml"].Coverage);
        // a LevelDB one of whose files a module names
        var one = UnparsedStores.Inventory(x, new ModuleReads([$"{App}/app_webview/leveldb/CURRENT"], []), _ => null).ToDictionary(s => s.Path);
        Assert.Equal(UnparsedStores.Parsed, one[$"{App}/app_webview/leveldb"].Coverage);
    }

    [Fact]
    public void A_path_matches_exactly_and_ignoring_case_only_when_no_file_is_spelled_as_recorded()
    {
        // device file systems tell case: Msg.db is another file when msg.db, as recorded, is there too
        var lower = new ModuleReads([$"{App}/databases/msg.db"], []);
        var both = lower.Known([$"{App}/databases/Msg.db", $"{App}/databases/msg.db", $"{App}/databases/other.db"]);
        Assert.Equal(UnparsedStores.Parsed, lower.Coverage($"{App}/databases/msg.db", both));
        Assert.Equal(UnparsedStores.NotRead, lower.Coverage($"{App}/databases/Msg.db", both));
        // only the paths a module recorded are kept, never every file of the extraction
        Assert.Contains($"{App}/databases/msg.db", both);
        Assert.DoesNotContain($"{App}/databases/Msg.db", both);
        Assert.DoesNotContain($"{App}/databases/other.db", both);
        // recorded MSG.db, and only msg.db there: that is the file
        var upper = new ModuleReads([$"{App}/databases/MSG.db"], []);
        Assert.Empty(upper.Known([$"{App}/databases/msg.db"]));
        Assert.Equal(UnparsedStores.Parsed, upper.Coverage($"{App}/databases/msg.db", upper.Known([$"{App}/databases/msg.db"])));
    }

    [Fact]
    public void The_deeper_look_reads_sample_rows_from_the_artifact_table_and_nothing_when_no_artifact_names_the_store()
    {
        const string chat = "Dump/data/data/com.example.chat/databases/chat.db";
        using var c = new SyntheticCase();
        // a column of the report table the artifact does not declare never goes to the AI
        using (var con = new SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("ALTER TABLE get_chat ADD COLUMN hidden TEXT; UPDATE get_chat SET hidden = 'undeclared';");
        }
        using (var s = CaseSession.Open(c.Root))
        {
            Assert.Empty(UnparsedStores.ParsedOf(s, "Dump/data/data/com.example.other/databases/x.db", 3));
            Assert.Empty(UnparsedStores.ParsedOf(s, "Dump/data/data/com.example.chat/databases/Chat.db", 3)); // the exact path only
            var a = Assert.Single(UnparsedStores.ParsedOf(s, chat, 2));
            Assert.Equal(("Chat Messages", 4L, false), (a.Name, a.Records, a.Several));
            Assert.Contains("Body", a.Columns);
            Assert.Equal(2, a.Samples.Count); // read from get_chat, named as the artifact shows its columns
            Assert.Contains("\"Body\":\"Hello 100% sure\"", a.Samples[0]);
            Assert.All(a.Samples, r => Assert.DoesNotContain("undeclared", r));
            Assert.Empty(Assert.Single(UnparsedStores.ParsedOf(s, chat, 0)).Samples); // no rows sent: none read
        }

        // an artifact whose rows come from this store and another file: its columns only
        using var m = new SyntheticCase();
        var lava = Path.Combine(m.Report, "_lava_data.lava");
        File.WriteAllText(lava, File.ReadAllText(lava).Replace(@"chat.db""", @"chat.db\nDump\\data\\data\\com.example.chat\\databases\\other.db"""));
        using var ms = CaseSession.Open(m.Root);
        var several = Assert.Single(UnparsedStores.ParsedOf(ms, chat, 3));
        Assert.True(several.Several);
        Assert.Empty(several.Samples);
        Assert.Contains("Body", several.Columns);
        Assert.Contains("columns only: its rows come from several files\n", AiText.ParsedBlock([several], 3));
    }

    [Fact]
    public void Stores_parsed_by_a_module_never_go_to_the_batch_and_an_old_inventory_loads_as_version_1()
    {
        UnparsedStore Covered(string path, string coverage) => new(path, "a", UnparsedStores.Sqlite, 1, 1, 1, 1, "f" + path, false, "", coverage);
        UnparsedStore[] stores = [Covered("a/1", UnparsedStores.NotRead), Covered("a/2", UnparsedStores.Parsed), Covered("a/3", UnparsedStores.ReadEmpty)];
        Assert.Equal(new[] { "a/1", "a/3" }, UnparsedEnrich.Plan(stores, new Dictionary<string, string>(), new HashSet<string>()).Select(p => p.Store.Path));
        var app = Assert.Single(UnparsedEnrich.Apps(stores));
        // counted and analyzed as the list shows them: those no module reads, with Show all those read without records too
        Assert.Equal(new[] { "a/1" }, app.Scope.Select(s => s.Path));
        Assert.Equal((1, 1, 1, 1L), (app.Count, app.Readable, app.Databases, app.Rows));
        app.All = true;
        Assert.Equal(new[] { "a/1", "a/3" }, app.Scope.Select(s => s.Path));
        Assert.Equal((2, 2, 2, 2L), (app.Count, app.Readable, app.Databases, app.Rows)); // never the parsed one
        Assert.Equal(1, app.NotRead);
        Assert.StartsWith("1 stores not read by any module (1 readable), 1 parsed by modules, 1 read by a module", UnparsedStores.Summary(stores));

        // saved before the coverage: no version, no coverage
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Root);
        var path = UnparsedStores.InventoryPath(s);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {"At":"2026-11-01T10:00:00+00:00","Stores":[{"Path":"a/x.db","App":"a","Type":"SQLite database","Size":1,"Tables":1,
             "Rows":2,"Fields":3,"Fingerprint":"f","Matched":true,"Note":""}]}
            """);
        var old = UnparsedStores.Load(path)!;
        Assert.Equal(1, old.Version);
        Assert.Equal(UnparsedStores.NotRead, Assert.Single(old.Stores).Coverage);
        // with none of this version, the older one is shown: its stores not read, the pattern's hit kept
        var older = UnparsedStores.Saved(s)!;
        Assert.Equal(1, older.Version);
        Assert.True(Assert.Single(older.Stores) is { NotRead: true, Matched: true });
        UnparsedStores.Save(path, old with { Version = UnparsedStores.InventoryVersion, Stores = [old.Stores[0] with { Coverage = UnparsedStores.Parsed }] });
        var now = UnparsedStores.Saved(s)!;
        Assert.Equal((2, UnparsedStores.Parsed), (now.Version, now.Stores[0].Coverage));
    }

    [Fact]
    public void An_app_without_artifacts_is_analyzed_from_its_readable_stores_no_module_gave_records()
    {
        UnparsedStore St(string path, string app, int tables, string coverage) =>
            new(path, app, UnparsedStores.Sqlite, 10, tables, 4, 2, "f" + path, false, "", coverage);
        var census = new[]
        {
            St("a/databases/main.db", "com.example.app", 2, UnparsedStores.NotRead),
            St("a/databases/empty.db", "com.Example.App", 1, UnparsedStores.ReadEmpty),
            St("a/databases/parsed.db", "com.example.app", 1, UnparsedStores.Parsed),
            St("a/databases/locked.db", "com.example.app", 0, UnparsedStores.NotRead),
            St("b/databases/other.db", "com.example.other", 1, UnparsedStores.NotRead),
        };
        Assert.Equal(["a/databases/main.db", "a/databases/empty.db"],
            UnparsedEnrich.StoresOf(census, "com.example.app").Select(s => s.Path));
        Assert.Empty(UnparsedEnrich.StoresOf(census, "com.example.none"));
    }

    [Fact]
    public void The_deeper_look_carries_the_parsed_artifacts_in_every_prompt_with_fewer_rows_before_a_table_is_cut()
    {
        var store = new UnparsedStore("Dump/data/data/a/databases/x", "a", UnparsedStores.Sqlite, 10, 2, 4, 2, "f", false, "", UnparsedStores.Parsed);
        var tables = new[] { new UnparsedTable("one", 2, ["c"], ["TEXT"]), new UnparsedTable("two", 2, ["d"], ["TEXT"]) };
        var parsed = new List<ParsedArtifact> { new("Chats", "Messages", 12, ["body", "time"], ["s1", new string('p', 300), new string('q', 300)]) };
        string Block(UnparsedTable t) => AiText.TableBlock(t, null, [new string('v', 900)]);

        var p = Assert.Single(AiText.StoreRecipePrompts(store, tables, Block, "English", 100_000, null, n => AiText.ParsedBlock(parsed, n)));
        Assert.Contains("Artifact Chats (category Messages, 12 records)\ncolumns: body, time\nsample: s1\n", p);
        Assert.Contains(new string('q', 300), p);
        Assert.Contains("END OF PARSED", p);
        Assert.Contains("Propose a recipe ONLY for the tables and columns of forensic value those artifacts leave out", p);
        Assert.DoesNotContain("Include only tables an investigator would read", p);
        Assert.DoesNotContain("PARSED", AiText.StoreRecipePrompts(store, tables, Block, "English", 100_000)[0]);

        // the budget of one table beside the artifacts with one row: three rows do not fit, so one is sent, a table a prompt
        int Size(int rows) => AiText.StoreRecipePrompts(store, [tables[0]], Block, "English", 100_000, null, _ => AiText.ParsedBlock(parsed, rows))[0].Length;
        var split = AiText.StoreRecipePrompts(store, tables, Block, "English", Size(1), null, n => AiText.ParsedBlock(parsed, n));
        Assert.Equal(2, split.Count);
        Assert.All(split, q => Assert.Contains("sample: s1\n", q));
        Assert.All(split, q => Assert.DoesNotContain(new string('p', 300), q));
        Assert.All(split, q => Assert.Contains(new string('v', 900), q)); // each table whole
        // the artifacts without rows and one table fit: no rows, each table whole in its own prompt
        var bare = AiText.StoreRecipePrompts(store, tables, Block, "English", Size(0), null, n => AiText.ParsedBlock(parsed, n));
        Assert.Equal(2, bare.Count);
        Assert.All(bare, q => Assert.Contains("columns: body, time\nEND OF PARSED", q));
        Assert.All(bare, q => Assert.Contains(new string('v', 900), q));
        // not even those fit: nothing is sent, the characters needed are said
        var e = Assert.Throws<AiException>(() => AiText.StoreRecipePrompts(store, tables, Block, "English", Size(0) - 1, null, n => AiText.ParsedBlock(parsed, n)));
        Assert.Contains($"{Size(0):N0}", e.Message);
        Assert.Contains($"{Size(0) - 1:N0}", e.Message);
    }

    [Fact]
    public void Flatten_reads_keys_as_paths_and_a_list_of_values_as_one_value()
    {
        var f = UnparsedStores.Flatten(UnparsedStores.Json, Encoding.UTF8.GetBytes("{\"a\":{\"b\":1},\"list\":[1,2],\"a.b\":3}"))!.Value;
        Assert.Equal(new[] { "a.b", "list", "a.b (2)" }, f.Table.Columns);
        Assert.Equal(new string?[] { "1", "[1,2]", "3" }, f.Rows[0]);
        Assert.Null(UnparsedStores.Flatten(UnparsedStores.Json, Encoding.UTF8.GetBytes("{not json")));
        Assert.Null(UnparsedStores.Flatten(UnparsedStores.Preferences, Encoding.UTF8.GetBytes("<root/>")));
        var dtd = "<?xml version=\"1.0\"?><!DOCTYPE map [<!ENTITY e \"x\">]><map><string name=\"k\">&e;</string></map>";
        Assert.Null(UnparsedStores.Flatten(UnparsedStores.Preferences, Encoding.UTF8.GetBytes(dtd))); // no DTD is ever read
    }

    [Fact]
    public void Recipe_is_parsed_from_a_fenced_answer_with_loose_types()
    {
        var answer = "Here it is:\n```json\n{\"tables\":[{\"table\":\"MESSAGE\",\"artifact\":\"Messages\",\"columns\":[\"body\"," +
                     "{\"column\":\"ts\",\"label\":\"Sent\",\"epoch\":\"unix_ms\"},{\"column\":\"nope\",\"label\":7}]}],\"notes\":\"chat\"}\n```";
        var (recipe, error) = Recipe.Parse(answer);
        Assert.Equal("", error);
        Assert.Equal("chat", recipe!.Notes);
        Assert.Equal(3, recipe.Tables[0].Columns.Count);
        Assert.Equal("7", recipe.Tables[0].Columns[2].Label);

        var tables = new[] { new UnparsedTable("message", 3, ["_id", "body", "ts", "peer"], ["INTEGER", "TEXT", "INTEGER", "TEXT"]) };
        var (ok, problems) = recipe.Check(tables);
        Assert.Equal("message", ok.Tables[0].Table);
        Assert.Equal(new[] { "body", "ts" }, ok.Tables[0].Columns.Select(c => c.Column));
        Assert.Equal(("unix", "ms"), (ok.Tables[0].Columns[1].Epoch, ok.Tables[0].Columns[1].Unit));
        Assert.Single(problems); // the unknown column

        Assert.Null(Recipe.Parse("no json here").Recipe);
        Assert.Empty(Recipe.Parse("{\"tables\":[],\"notes\":\"cache only\"}").Recipe!.Tables);
        Assert.Single(new Recipe([new RecipeTable("ghost", "", [])]).Check(tables).Problems);

        // Row and Flags are the tool's own columns of the rows it showed the AI: copied into a recipe, dropped without a problem
        var echo = new Recipe([new RecipeTable("message", "", [new("Row", ""), new("body", ""), new(Loc.T("Flags"), "")])]).Check(tables);
        Assert.Equal(new[] { "body" }, echo.Checked.Tables[0].Columns.Select(c => c.Column));
        Assert.Empty(echo.Problems);
    }

    [Fact]
    public void Extract_reads_every_value_from_the_store_and_flags_an_implausible_time()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        using var s = OpenedStore.Open(x, $"{App}/databases/msgs", UnparsedStores.Sqlite)!;
        var t = s.Tables.First(t => t.Name == "message");
        Assert.Equal(3, s.Samples(t, 3).Count);
        Assert.Contains("\"body\":\"hello\"", s.Samples(t, 3)[0]);

        var rt = new RecipeTable("message", "Messages", [new("body", "Text"), new("ts", "Sent", "unix", "ms")]);
        var e = Recipe.Extract(s, rt, 200);
        Assert.Equal(new[] { "Row", "Text", "Sent", "Sent (as stored)", "Flags" }, e.Headers);
        Assert.Equal(3, e.Rows.Count);
        Assert.Equal("1", e.Rows[0][0]); // the row id
        Assert.Equal(ValueFormatter.FormatTime(DateTimeOffset.FromUnixTimeMilliseconds(Ms)), e.Rows[0][2]);
        Assert.Equal(Ms.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Rows[0][3]);
        Assert.Equal("", e.Rows[2][2]); // 42 ms after 1970 is no plausible time
        Assert.NotEqual("", e.Rows[2][4]);
        Assert.Equal(1, e.Flagged);
        Assert.Equal(new[] { 2 }, e.Times); // the decoded time's header, with its seconds per row
        Assert.Equal(new long?[] { SyntheticCase.T0, SyntheticCase.T0 + 60, null }, e.Seconds!.Select(r => r[0]));
    }

    [Fact]
    public void Column_facts_are_read_from_every_row_and_a_check_with_test_rows_sends_the_flags_and_the_range()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        using var s = OpenedStore.Open(x, $"{App}/databases/msgs", UnparsedStores.Sqlite)!;
        var t = s.Tables.First(t => t.Name == "message");
        var ts = s.Facts(t).Single(f => f.Column == "ts");
        Assert.Equal((3L, "integer", "42"), (ts.Filled, ts.Stored, ts.Min));
        Assert.Equal((Ms + 60_000).ToString(System.Globalization.CultureInfo.InvariantCulture), ts.Max);
        Assert.Contains("(13 digits)", ts.Line(t.Rows)); // the digits of the largest tell unix ms
        Assert.Contains("(2 digits)", ts.Line(t.Rows));
        var block = AiText.TableBlock(t, s.Facts(t), []);
        Assert.Contains("- body TEXT: filled in 3/3 rows; stored as text", block);
        Assert.DoesNotContain("sample:", block);

        var recipe = new Recipe([new RecipeTable("message", "Messages", [new("body", "Text"), new("ts", "Sent", "unix", "ms")])]);
        var trial = recipe.Tables.Select(r => Recipe.Extract(s, r, 200)).ToList();
        var store = new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 1, 3, 4, "f", false, "");
        var prompt = AiText.StoreReviewPrompt(store, recipe, s.Tables, trial, "Italian", 100_000);
        Assert.Contains("3 rows read, 1 flagged (a time that is not plausible", prompt);
        Assert.Contains("all its columns: _id, body, ts, peer", prompt);
        Assert.Contains("decoded times from ", prompt);
        Assert.Contains("\"unit\": \"ms\"", prompt); // the recipe itself
        Assert.True(AiText.StoreReviewPrompt(store, recipe, s.Tables, trial, "Italian", 100).Length < prompt.Length); // fewer rows
    }

    [Fact]
    public void Task108_blobs_are_told_by_content_counted_in_the_facts_and_read_with_the_recipe_decoder()
    {
        static byte[] Gz(string s)
        {
            using var m = new MemoryStream();
            using (var g = new System.IO.Compression.GZipStream(m, System.IO.Compression.CompressionLevel.Fastest)) g.Write(Encoding.UTF8.GetBytes(s));
            return m.ToArray();
        }
        var gz = Convert.ToHexString(Gz("{\"a\":1}"));
        var proto = Convert.FromHexString("0896011203616263"); // field 1 = 150, field 2 = "abc"
        PutDb($"{App}/databases/blobs", "CREATE TABLE b(_id INTEGER PRIMARY KEY, data BLOB)",
            $"INSERT INTO b(data) VALUES (X'{gz}'), (X'{gz}'), (X'{Convert.ToHexString(proto)}'), (X'00FF00')");
        Assert.Equal(Blobs.Gzip, Blobs.Kind(Gz("x")));
        Assert.Equal(Blobs.Protobuf, Blobs.Kind(proto));
        Assert.Equal(Blobs.Json, Blobs.Kind("{\"a\":1}"u8.ToArray()));
        Assert.Equal(Blobs.Utf8, Blobs.Kind("hello"u8.ToArray()));
        Assert.Equal(Blobs.Utf16, Blobs.Kind(Encoding.Unicode.GetBytes("ciao")));
        Assert.Equal(Blobs.Hex, Blobs.Kind([0x00, 0xFF, 0x00]));
        var tree = Blobs.Decode(proto, Blobs.Protobuf);
        Assert.Null(tree.Error);
        Assert.Contains("abc", tree.Text);
        Assert.Contains("150", tree.Text);

        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        using var s = OpenedStore.Open(x, $"{App}/databases/blobs", UnparsedStores.Sqlite)!;
        var t = s.Tables.Single(t => t.Name == "b");
        var f = s.Facts(t).Single(f => f.Column == "data");
        Assert.Equal("gzip 2, hex 1, protobuf 1", f.Content);
        Assert.Contains("content of the blobs: gzip 2, hex 1, protobuf 1", f.Line(t.Rows));

        var (recipe, problems) = new Recipe([new RecipeTable("b", "Blobs", [new("data", "Data", Decode: "GZIP"), new("_id", "Id", Decode: "rot13")])])
            .Check(s.Tables);
        Assert.Equal(Blobs.Gzip, recipe.Tables[0].Columns[0].Decode);
        Assert.Null(recipe.Tables[0].Columns[1].Decode); // a decoder LEXIS does not have is dropped, said as a problem
        Assert.Single(problems);
        var e = Recipe.Extract(s, recipe.Tables[0], 200);
        Assert.StartsWith("gzip → json", e.Rows[0][1]);
        Assert.EndsWith("{\"a\":1}", e.Rows[0][1]);
        Assert.Equal("00ff00", e.Rows[3][1]); // not gzip: in hex, with the reason in Flags
        Assert.NotEqual("", e.Rows[3][^1]);
        Assert.Equal(2, e.Flagged);
        Assert.Equal(["Data: 2 of 4 read as gzip"], e.Decodes!);
        Assert.Contains("\"decode\": \"gzip\"", recipe.ToJson());
        Assert.Equal("gzip", Recipe.Parse("{\"tables\":[{\"table\":\"b\",\"columns\":[{\"column\":\"data\",\"decode\":\"gzip\"}]}]}").Recipe!.Tables[0].Columns[0].Decode);
    }

    [Fact]
    public void Facts_of_a_flattened_store_and_the_whole_file_of_a_json_store()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var rel = $"{App}/files/items.json";
        using var s = OpenedStore.Open(x, rel, UnparsedStores.Json)!;
        var id = s.Facts(s.Tables[0]).Single(f => f.Column == "id");
        Assert.Equal((2L, "integer", "1", "2"), (id.Filled, id.Stored, id.Min, id.Max));
        var st = new UnparsedStore(rel, "", UnparsedStores.Json, 40, 1, 2, 3, "f", false, "");
        Assert.Contains("\"u\":\"y\"", UnparsedStores.FileText(x, st, 10_000));
        Assert.Null(UnparsedStores.FileText(x, st, 5)); // longer than the model can read
        Assert.Null(UnparsedStores.FileText(x, st with { Type = UnparsedStores.Sqlite }, 10_000));
    }

    [Fact]
    public void Tables_read_with_a_recipe_are_kept_in_the_case_and_listed_again_when_it_is_reopened()
    {
        using var c = new SyntheticCase();
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        using var store = OpenedStore.Open(x, $"{App}/databases/msgs", UnparsedStores.Sqlite)!;
        var read = Recipe.Read(store, new RecipeTable("message", "Messages", [new("body", "Text"), new("ts", "Sent", "unix", "ms")]));
        int before;
        string table;
        using (var s = CaseSession.Open(c.Root))
        {
            before = s.Manifest.Artifacts.Count;
            Assert.Equal((3L, 1L), Assert.Single(AiReadTables.Save(s.AiDbPath, $"{App}/databases/msgs", "/data/data/com.example.app/databases/msgs",
                "com.example.app", RecipeStore.Validated, "{}", "m", [read])));
            Assert.Equal(before, s.Manifest.Artifacts.Count); // listed only when refreshed
            s.RefreshAiTables();
            s.RefreshAiTables(); // again: replaces, never adds twice
            Assert.Equal(before + 1, s.Manifest.Artifacts.Count);
            table = s.Manifest.Artifacts[^1].TableName;
        }
        using (var s = CaseSession.Open(c.Root)) // reopened: still there, a datetime column of unix seconds, read-only
        {
            var a = s.Manifest.Artifacts.Single(AiReadTables.Is);
            Assert.Equal((table, "com.example.app", "com.example.app - Messages", 3L), (a.TableName, a.Category, a.Name, a.RecordCount));
            Assert.Equal(new[] { "Row", "Text", "Sent", "Sent (as stored)", "Flags" }, a.Columns.Select(col => col.Display));
            Assert.True(a.Columns[2].IsDateTime);
            using var con = s.OpenDb();
            using (var q = con.CreateCommand())
            {
                q.CommandText = $"SELECT c1, c2 FROM {ArtifactQuery.Q(table)} ORDER BY rowid";
                using var r = q.ExecuteReader();
                Assert.True(r.Read());
                Assert.Equal(("hello", SyntheticCase.T0), (r.GetString(0), r.GetInt64(1)));
            }
            using (var w = con.CreateCommand())
            {
                w.CommandText = $"DELETE FROM {ArtifactQuery.Q(table)}";
                Assert.Throws<SqliteException>(() => w.ExecuteNonQuery()); // the case's tables are only read through the session
            }
            Assert.Equal(1, AiReadTables.Remove(s.AiDbPath, $"{App}/databases/msgs"));
        }
        using (var s = CaseSession.Open(c.Root))
        {
            Assert.Equal(before, s.Manifest.Artifacts.Count); // a rejected recipe's tables are gone
            // the AI's check reads the first rows only; the case keeps every row, whatever the length of the table
            Assert.True(Recipe.Extract(store, new RecipeTable("message", "Messages", [new("body", "Text")]), 2).Cut);
            Assert.Equal(3L, Assert.Single(AiReadTables.Save(s.AiDbPath, $"{App}/databases/msgs", "/data/data/com.example.app/databases/msgs",
                "com.example.app", RecipeStore.Validated, "{}", "m", [Recipe.Read(store, new RecipeTable("message", "Messages", [new("body", "Text")]))])).Rows);
            s.RefreshAiTables();
            Assert.Equal(("com.example.app - Messages", 3L), (s.Manifest.Artifacts.Single(AiReadTables.Is).Name, s.Manifest.Artifacts.Single(AiReadTables.Is).RecordCount));
        }
    }

    [Fact]
    public void Task108_a_recipe_tells_the_app_the_store_and_a_category_of_the_list_kept_with_the_case_tables()
    {
        var (parsed, error) = Recipe.Parse("""
            {"title":"Chats","description":"A chat app:\n messages and contacts.","notes":"n",
             "tables":[{"table":"message","artifact":"Messages","category":"messages","columns":[{"column":"body","label":"Text"}]},
                       {"table":"contact","artifact":"Contacts","category":"Gossip","columns":[{"column":"name","label":"Name"}]},
                       {"table":"other","artifact":"Other","category":"none","columns":[{"column":"a","label":"A"}]}]}
            """);
        Assert.Equal("", error);
        var tables = new List<UnparsedTable> { new("message", 3, ["body"], ["TEXT"]), new("contact", 1, ["name"], ["TEXT"]), new("other", 1, ["a"], ["TEXT"]) };
        var (ok, problems) = parsed!.Check(tables);
        Assert.Equal(("Chats", "A chat app: messages and contacts."), (ok.Title, ok.Description));
        Assert.Equal(new string?[] { "Messages", null, null }, ok.Tables.Select(t => t.Category)); // the list's name; one not of the list left out
        Assert.Contains(problems, p => p.Contains("Gossip"));
        Assert.Single(problems);
        var kept = Recipe.Parse(ok.WithoutNotes().ToJson()).Recipe!; // what the recipe store and the case index keep
        Assert.Equal(("Chats", "Messages", ""), (kept.Title, kept.Tables[0].Category, kept.Notes));
        Assert.Equal("Chats", Recipe.Merge([new([], Title: ""), ok]).Title);
        Assert.Contains("\"category\":\"Application|Calendar|", AiText.StoreRecipePrompts(new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 3, 5, 3, "f", false, ""),
            tables, _ => "", "English", 100_000)[0]);

        using var c = new SyntheticCase();
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        using var store = OpenedStore.Open(x, $"{App}/databases/msgs", UnparsedStores.Sqlite)!;
        using var s = CaseSession.Open(c.Root);
        // a case database kept before the index told category, title and description: its columns are added
        using (var old = new SqliteConnection($"Data Source={s.AiDbPath};Pooling=False"))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(s.AiDbPath)!);
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE lexis_ai_index (tbl TEXT PRIMARY KEY, store TEXT NOT NULL, source TEXT NOT NULL, app TEXT NOT NULL,
                  artifact TEXT NOT NULL, store_table TEXT NOT NULL, status TEXT NOT NULL, recipe TEXT NOT NULL, model TEXT NOT NULL,
                  at TEXT NOT NULL, rows INTEGER NOT NULL, columns TEXT NOT NULL)
                """;
            cmd.ExecuteNonQuery();
        }
        AiReadTables.Save(s.AiDbPath, $"{App}/databases/msgs", "/data/data/com.example.app/databases/msgs", "com.example.app", RecipeStore.Validated,
            ok.ToJson(), "m", [Recipe.Read(store, new RecipeTable("message", "Messages", [new("body", "Text")]))]);
        var e = Assert.Single(AiReadTables.Entries(s.AiDbPath));
        Assert.Equal(("Messages", "Chats", "A chat app: messages and contacts."), (e.Category, e.Title, e.Description));
        var a = Assert.Single(AiReadTables.Load(s.AiDbPath));
        Assert.Equal(("com.example.app", "Messages"), (a.Category, a.ReportCategory));
        Assert.Equal(MacroCategories.Messages, MacroCategories.Classify(new ArtifactInfo { Category = "zzz", Name = "zzz", TableName = a.TableName, Columns = [], ReportCategory = a.ReportCategory }).Macro);
    }

    [Fact]
    public async Task Task108_joins_across_the_stores_of_an_app_measured_and_applied_by_LEXIS_at_the_threshold()
    {
        BuildExtraction();
        // p1 twice: a key of two rows shows the first and says so
        PutDb($"{App}/databases/contacts.db", "CREATE TABLE contact(_id TEXT, name TEXT)", "INSERT INTO contact VALUES ('p1', 'n1'), ('p3', 'n3'), ('p1', 'n9')");
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var msgs = new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 4, 5, 9, "fa", false, "");
        var contacts = new UnparsedStore($"{App}/databases/contacts.db", "com.example.app", UnparsedStores.Sqlite, 10, 1, 2, 2, "fb", false, "");
        var aiDb = Path.Combine(_root, "airead.db");
        var reads = new RecipeTable("message", "Messages", [new("body", "Text"), new("peer", "Peer")]);
        using (var m = OpenedStore.Open(x, msgs.Path, msgs.Type)!)
            AiReadTables.Save(aiDb, msgs.Path, "/m", msgs.App, RecipeStore.Validated, new Recipe([reads]).ToJson(), "m", [Recipe.Read(m, reads)]);
        var names = new RecipeTable("contact", "Contacts", [new("name", "Name")]);
        using (var o = OpenedStore.Open(x, contacts.Path, contacts.Type)!)
            AiReadTables.Save(aiDb, contacts.Path, "/c", contacts.App, RecipeStore.Validated, new Recipe([names]).ToJson(), "m", [Recipe.Read(o, names)]);

        // a store path told by its end, a column of the to table not in it, a join to a table that is not there
        var (parsed, error) = Recipe.Parse($$"""
            {"tables":[],"joins":[{"from":"{{msgs.Path}}:message.peer","to":"databases/contacts.db:contact._id",
                                   "show":[{"column":"name","label":"Peer name"},{"column":"nope","label":"X"}],"artifact":"Messages with names"},
                                  {"from":"{{msgs.Path}}:message.peer","to":"databases/contacts.db:nothing._id","show":[{"column":"name"}]}]}
            """);
        Assert.Equal("", error);
        Assert.Equal(2, parsed!.Joins!.Count);
        var recipes = new RecipeStore(Path.Combine(_root, "recipes.db"));
        var fp = UnparsedJoins.Fingerprint([msgs, contacts]);
        recipes.Add(fp, msgs.App, "Joins", "m", RecipeStore.Validated, parsed);

        // no AI: the joins kept are read; p1 and p2 are the values, p1 is found
        var (joins, problems) = await UnparsedEnrich.JoinApp(x, aiDb, recipes, msgs.App, [msgs, contacts], null, null, null, "", "", 0.5, default);
        var j = Assert.Single(joins);
        Assert.Contains(problems, p => p.Contains("nothing._id"));
        Assert.Equal((2L, 1L, true, 3L), (j.Rate.Values, j.Rate.Found, j.Applied, j.Rows));
        var kept = Assert.Single(AiReadTables.Entries(aiDb), e => UnparsedJoins.IsJoin(e.Store));
        Assert.Equal((UnparsedJoins.StoreOf(msgs.App), RecipeStore.Validated, "Messages with names"), (kept.Store, kept.Status, kept.Artifact));
        Assert.Contains(kept.Columns, c => c.Display == "Peer name");
        // the name of the matching contact beside each message (p1 has one, p2 none)
        using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = aiDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"SELECT c0, {kept.Columns.First(c => c.Display == "Peer name").Sql}, {kept.Columns.Last().Sql} FROM {kept.Table} ORDER BY c0";
            using var r = cmd.ExecuteReader();
            var joined = new List<string>();
            var flags = new List<string>();
            while (r.Read()) { joined.Add(r.GetString(0) + "=" + r.GetString(1)); flags.Add(r.IsDBNull(2) ? "" : r.GetString(2)); }
            Assert.Equal(new[] { "1=n1", "2=", "3=n1" }, joined);
            Assert.Equal(new[] { true, false, true }, flags.Select(f => f.Contains("contact: 2 rows match, the first shown")));
        }
        Assert.DoesNotContain(kept.Columns, c => c.Display == "X");
        Assert.Single(Recipe.Parse(kept.Recipe).Recipe!.Joins!);

        // above the threshold of the examiner, the join is not applied and the earlier joined table leaves the case
        (joins, _) = await UnparsedEnrich.JoinApp(x, aiDb, recipes, msgs.App, [msgs, contacts], null, null, null, "", "", 0.6, default);
        Assert.False(Assert.Single(joins).Applied);
        Assert.DoesNotContain(AiReadTables.Entries(aiDb), e => UnparsedJoins.IsJoin(e.Store));
        // rejected: nothing proposed, nothing applied
        recipes.Add(fp, msgs.App, "Joins", "m", RecipeStore.Rejected, parsed);
        Assert.Empty((await UnparsedEnrich.JoinApp(x, aiDb, recipes, msgs.App, [msgs, contacts], null, null, null, "", "", 0, default)).Joins);
    }

    [Fact]
    public void Task108_a_module_written_from_validated_recipes_and_checked_row_by_row_against_LEXIS()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var msgs = new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 4, 5, 9, "fa", false, "");
        var prefs = new UnparsedStore($"{App}/shared_prefs/prefs.xml", "com.example.app", UnparsedStores.Preferences, 10, 1, 3, 3, "fp", false, "");
        var table = new RecipeTable("message", "Messages", [new("body", "Text"), new("ts", "Sent", "unix", "ms"), new("peer", "Text")], "", "Messages");
        var recipe = new Recipe([table], "", "A notes app", "Example");
        var m = ModuleGenerator.Generate("aleapp", msgs.App, [(msgs, recipe), (prefs, recipe)], "2026-11-30");

        var a = Assert.Single(m.Artifacts);
        Assert.Equal("LEXIS_AI_com_example_app.py", m.FileName);
        Assert.StartsWith("lexis_ai_com_example_app_message_", a.Key);
        Assert.Contains("'paths': (\"*/com.example.app/databases/msgs*\",)", m.Code);
        Assert.Contains("(\"Sent\", 'datetime'), \"Sent (as stored)\", \"Text 2\", 'Flags'", m.Code); // a label told twice gets a number
        Assert.Contains("tables.table_artifact(globals(), \"" + a.Key + "\", \"msgs\"", m.Code);
        Assert.Contains("'author': '@G33KF, Claude'", m.Code);
        Assert.Contains(m.Left, l => l.Contains("prefs.xml"));   // not a database: LEXIS reads it, the module does not
        Assert.Contains("test_each_table_reads_a_row_with_every_header", m.Test);
        var ios = ModuleGenerator.Generate("ileapp", msgs.App, [(msgs, recipe)], "2026-11-30");
        Assert.Contains("@artifact_processor\ndef " + Assert.Single(ios.Artifacts).Key + "(context):", ios.Code);
        Assert.DoesNotContain("lexis_tables", ios.Code);
        // Task 176: an iOS store in a container is found from the container on, and read only where its metadata names the app
        var held = new UnparsedStore("private/var/mobile/Containers/Data/Application/0A1B2C3D-0000-4000-8000-00000000000A/Library/Application Support/db/msgs",
            "com.example.app", UnparsedStores.Sqlite, 10, 4, 5, 9, "fb", false, "");
        var heldCode = ModuleGenerator.Generate("ileapp", held.App, [(held, recipe)], "2026-11-30").Code;
        Assert.Contains("'paths': (\"*/Application/*/Library/Application Support/db/msgs*\", \"*/Application/*/" + ModuleGenerator.ContainerMetadata + "\",)", heldCode);
        Assert.Contains("_row0, \"com.example.app\")", heldCode);
        Assert.Null(ModuleGenerator.MetadataOf(msgs));   // Android: the path names the app
        Assert.DoesNotContain(ModuleGenerator.ContainerMetadata + "\",)", ios.Code);
        // Task 101: what the module needs, read back from its source; a run that skipped it names why
        var needs = ModuleGenerator.Needs(m.Code);
        Assert.Equal([a.Key], needs.Keys);
        Assert.Equal(["none"], needs.Requirements);
        Assert.Contains("sqlite3", needs.Imports);
        Assert.Contains("scripts", needs.Imports);
        Assert.Contains("Requirements: runs inside ALEAPP", m.Code);
        Assert.Contains("Requirements: runs inside iLEAPP", ios.Code);
        Assert.Empty(ModuleGenerator.Needs("import os\nX = {\n    'a': {}\n}\n").Keys);   // no __artifacts_v2__: not a module
        Assert.Null(ModuleGenerator.NotLoaded(m.FileName, ["[1/1] " + a.Key + " artifact started"]));
        Assert.Contains("ModuleNotFoundError", ModuleGenerator.NotLoaded(m.FileName,
            ["Warning: skipped plugin " + m.FileName + ": ModuleNotFoundError: No module named 'pandas'"]));
        if (Environment.GetEnvironmentVariable("LEXIS_DUMP_MODULE") is { Length: > 0 } dump)   // to run the module with LEAPP by hand
        {
            Directory.CreateDirectory(dump);
            File.WriteAllText(Path.Combine(dump, m.FileName), m.Code);
            File.WriteAllText(Path.Combine(dump, m.TestFileName), m.Test);
        }

        // the module's LAVA table, as LEAPP writes it: the rows LEXIS reads, one recovered by carving, a time as a second
        var lava = Path.Combine(_root, "_lava_artifacts.db");
        void Lava(string secondText)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(lava);
            using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = lava, Pooling = false }.ToString());
            con.Open();
            using var cmd = con.CreateCommand();
            var src = "data/data/com.example.app/databases/msgs";
            cmd.CommandText = $"""
                CREATE TABLE "{a.Key}" (row TEXT, text TEXT, sent INTEGER, sent_as_stored TEXT, text_2 TEXT, flags TEXT, source_file TEXT, record_status TEXT);
                INSERT INTO "{a.Key}" VALUES ('1', 'hello', {SyntheticCase.T0}, '{Ms}', 'p1', '', '{src}', ''),
                  ('2', '{secondText}', {SyntheticCase.T0 + 60}, '{Ms + 60_000}', 'p2', '', '{src}', ''),
                  ('3', 'odd', NULL, '42', 'p1', 'Sent: not a plausible time as unix ms', '{src}', ''),
                  ('9', 'gone', NULL, '', '', '', '{src}', 'Recovered');
                """;
            cmd.ExecuteNonQuery();
        }
        Lava("again");
        using (var o = OpenedStore.Open(x, msgs.Path, msgs.Type)!)
        {
            var c = ModuleGenerator.Compare(lava, a, o);
            Assert.True(c.Verified, string.Join("\n", c.Differences));
            Assert.Equal((3L, 3L, 0L, 1L), (c.Rows, c.Compared, c.Different, c.Recovered));
        }
        Lava("changed");
        using (var o = OpenedStore.Open(x, msgs.Path, msgs.Type)!)
        {
            var c = ModuleGenerator.Compare(lava, a, o);
            Assert.False(c.Verified);
            Assert.Equal(1L, c.Different);
            Assert.Contains(c.Differences, d => d.Contains("again") && d.Contains("changed"));
        }
    }

    [Fact]
    public void Task101_the_census_by_app_analyzed_with_every_store_of_its_data()
    {
        UnparsedStore St(string app, string path, string type, int tables, long rows) => new(path, app, type, 10, tables, rows, 1, "f" + path, false, "");
        var apps = UnparsedEnrich.Apps([
            St("com.b", "b/databases/x.db", UnparsedStores.Sqlite, 2, 5), St("com.b", "b/shared_prefs/p.xml", UnparsedStores.Preferences, 1, 3),
            St("", "misc/a.json", UnparsedStores.Json, 1, 1), St("com.A", "a/databases/y.db", UnparsedStores.Sqlite, 1, 2),
            St("com.b", "b/databases/z.db", UnparsedStores.Sqlite, 0, 0)]);
        Assert.Equal(new[] { "com.A", "com.b", "" }, apps.Select(a => a.App)); // by name, the stores of no app last
        var b = apps[1];
        Assert.Equal((3, 2, 1, 8L), (b.Stores.Count, b.Readable, b.Databases, b.Rows));
        Assert.Equal(new[] { UnparsedStores.Preferences, UnparsedStores.Sqlite }, b.Types);
        Assert.Equal(3, b.Scope.Count());
    }

    [Fact]
    public void Task165_the_files_an_app_installs_are_no_store_of_data()
    {
        Assert.True(UnparsedStores.Installed("private/var/containers/Bundle/Application/3BCB4483-C262-4D58-BFE5-487B7F2F1811/Drive.app/Info.plist"));
        Assert.True(UnparsedStores.Installed("Dump/data/app/~~x==/com.example-y==/base.apk"));
        Assert.False(UnparsedStores.Installed("private/var/mobile/Containers/Data/Application/3BCB4483-C262-4D58-BFE5-487B7F2F1811/Library/Preferences/a.plist"));
        Assert.False(UnparsedStores.Installed("data/data/com.samsung.android.rubin.app/databases/x.db")); // a package named .app
        // an inventory saved before the census left them out: listed, not to read
        UnparsedStore St(string path) => new(path, "com.google.Drive", UnparsedStores.Plist, 10, 1, 1, 1, "f", false, "");
        var app = UnparsedEnrich.Apps([St("private/var/containers/Bundle/Application/X/Drive.app/Info.plist"),
                                       St("private/var/mobile/Containers/Data/Application/X/Library/Preferences/a.plist")])[0];
        Assert.Equal((1, 1), (app.NotRead, app.Scope.Count()));
    }

    [Fact]
    public void Recipe_store_keeps_a_history_by_fingerprint_without_notes()
    {
        var store = new RecipeStore(Path.Combine(_root, "recipes.db"));
        Assert.Null(store.Current("f1"));
        var r = new Recipe([new RecipeTable("t", "Things", [new("a", "A")], "notes about the device")], "store notes");
        store.Add("f1", "app", "x.db", "model", RecipeStore.Proposal, r);
        store.Add("f1", "other", "y.db", "", RecipeStore.Validated, r);
        Assert.Equal(RecipeStore.Validated, store.Current("f1")!.Status);
        Assert.Equal(2, store.History("f1").Count);
        Assert.DoesNotContain("about the device", store.Current("f1")!.Json);
        Assert.DoesNotContain("store notes", store.Current("f1")!.Json);
        Assert.Equal(RecipeStore.Validated, store.Statuses()["f1"]);
        Assert.Empty(store.History("f2"));
    }

    [Fact]
    public void Prompts_split_over_the_budget_and_only_name_empty_tables()
    {
        var store = new UnparsedStore("Dump/data/data/a/databases/x", "a", UnparsedStores.Sqlite, 10, 3, 4, 3, "f", false, "");
        var tables = new[]
        {
            new UnparsedTable("one", 2, ["c"], ["TEXT"]), new UnparsedTable("two", 2, ["d"], ["TEXT"]), new UnparsedTable("none", 0, ["e"], [""]),
        };
        IReadOnlyList<string> Samples(UnparsedTable t) => [new string('v', 900), "s2", "s3", "s4"];
        var one = AiText.StoreRecipePrompts(store, tables, t => AiText.TableBlock(t, null, Samples(t)), "Italian", 100_000);
        Assert.Single(one);
        Assert.Contains("Empty tables (no rows): none", one[0]);
        Assert.DoesNotContain("Table none", one[0]);
        Assert.DoesNotContain("s4", one[0]); // three samples a table
        var split = AiText.StoreRecipePrompts(store, tables, t => AiText.TableBlock(t, null, Samples(t)), "Italian", 3_000);
        Assert.Equal(2, split.Count);
        Assert.Contains("Table one", split[0]);
        Assert.Contains("Table two", split[1]);
        Assert.Contains("/data/data/a/databases/x", split[1]);
    }

    [Fact]
    public void Task116_enrich_all_asks_a_schema_without_recipe_reads_one_kept_and_skips_rejected_or_in_case()
    {
        UnparsedStore St(string path, string fp, int tables = 1) => new(path, "a", UnparsedStores.Sqlite, 1, tables, 1, 1, fp, false, "");
        var statuses = new Dictionary<string, string>
        {
            ["v"] = RecipeStore.Validated, ["e"] = RecipeStore.Edited, ["p"] = RecipeStore.Proposal, ["r"] = RecipeStore.Rejected,
        };
        var inCase = new HashSet<string> { "kept" };
        Assert.Equal(UnparsedEnrich.Step.Ask, UnparsedEnrich.Todo(St("x", "new"), statuses, inCase));
        Assert.Equal(UnparsedEnrich.Step.Apply, UnparsedEnrich.Todo(St("x", "v"), statuses, inCase));
        Assert.Equal(UnparsedEnrich.Step.Apply, UnparsedEnrich.Todo(St("x", "e"), statuses, inCase));
        Assert.Equal(UnparsedEnrich.Step.Apply, UnparsedEnrich.Todo(St("x", "p"), statuses, inCase)); // a stopped run's proposal
        Assert.Equal(UnparsedEnrich.Step.Skip, UnparsedEnrich.Todo(St("kept", "p"), statuses, inCase)); // resumed: done already
        Assert.Equal(UnparsedEnrich.Step.Skip, UnparsedEnrich.Todo(St("x", "r"), statuses, inCase));
        Assert.Equal(UnparsedEnrich.Step.Skip, UnparsedEnrich.Todo(St("x", "new", 0), statuses, inCase)); // nothing to read
        Assert.Equal(UnparsedEnrich.Step.Skip, UnparsedEnrich.Todo(St("x", ""), statuses, inCase));
        var plan = UnparsedEnrich.Plan([St("b/2", "new") with { App = "b" }, St("a/1", "r"), St("a/3", "v")], statuses, inCase);
        Assert.Equal(new[] { "a/3", "b/2" }, plan.Select(q => q.Store.Path));
        // complete processing: a store kept under data/data and under data/user/0 is read under both (the examiner compares them)
        plan = UnparsedEnrich.Plan([St("data/user/0/p/databases/x.db", "new"), St("data/data/p/databases/x.db", "new")], statuses, inCase);
        Assert.Equal(new[] { "data/data/p/databases/x.db", "data/user/0/p/databases/x.db" }, plan.Select(q => q.Store.Path));
    }

    [Fact]
    public async Task Task116_a_store_is_asked_checked_with_its_rows_and_read_into_the_case_as_a_proposal_then_not_asked_again()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var st = new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 4, 5, 9, "fp116", false, "");
        var asked = new List<string>();
        // a model that answers every request with the same recipe, the second time without the peer
        using var http = FakeModel(asked, n => "{\"tables\":[{\"table\":\"message\",\"artifact\":\"Messages\",\"columns\":[{\"column\":\"body\",\"label\":\"Text\"}," +
                             "{\"column\":\"ts\",\"label\":\"Sent\",\"epoch\":\"unix\",\"unit\":\"ms\"}" + (n == 1 ? ",{\"column\":\"peer\",\"label\":\"Peer\"}" : "") + "]}]}",
            out var provider);
        var client = new AiClient(provider, null);
        var log = new AiStore(Path.Combine(_root, "ai.db"));
        var recipes = new RecipeStore(Path.Combine(_root, "recipes.db"));
        var aiDb = Path.Combine(_root, "airead.db");

        var o = await UnparsedEnrich.One(x, aiDb, recipes, st, UnparsedEnrich.Step.Ask, client, log, provider, "m", null, "English", default);
        Assert.Equal(2, asked.Count); // the recipe, then its check with the rows it read
        Assert.Contains("hello", asked[1]); // the check carries the rows LEXIS read
        Assert.Equal((RecipeStore.Proposal, 1, 3L), (o.Status, o.Tables, o.Rows));
        Assert.Equal(2, recipes.History("fp116").Count);
        var kept = Assert.Single(AiReadTables.Entries(aiDb));
        Assert.Equal((st.Path, RecipeStore.Proposal), (kept.Store, kept.Status));
        Assert.Equal(5, kept.Columns.Count); // the corrected recipe, no peer: row, text, sent, sent as stored, flags
        var shown = Assert.Single(AiReadTables.Load(aiDb));
        Assert.Equal("com.example.app", shown.Category);
        Assert.EndsWith(Loc.T("(AI proposal, to validate)"), shown.Name);

        // resumed: in the case already, nothing to do; validated and removed from the case, read again without asking
        var inCase = AiReadTables.Entries(aiDb).Select(e => e.Store).ToHashSet();
        Assert.Empty(UnparsedEnrich.Plan([st], recipes.Statuses(), inCase));
        recipes.Add("fp116", st.App, "msgs", "", RecipeStore.Validated, Recipe.Parse(recipes.Current("fp116")!.Json).Recipe!);
        AiReadTables.Remove(aiDb, st.Path);
        var plan = UnparsedEnrich.Plan([st], recipes.Statuses(), new HashSet<string>());
        var done = await UnparsedEnrich.Run(x, aiDb, recipes, plan, client, log, provider, "m", "English", null, default);
        Assert.Equal(UnparsedEnrich.Step.Apply, Assert.Single(done).Step);
        Assert.Equal(2, asked.Count(b => b.Contains("\"messages\""))); // no request: the recipe kept is read
        Assert.Equal(RecipeStore.Validated, Assert.Single(AiReadTables.Entries(aiDb)).Status);
    }

    [Fact]
    public async Task An_answer_with_no_table_to_read_is_no_recipe_so_the_store_is_asked_again()
    {
        BuildExtraction();
        using var x = ExtractionFiles.Open(Path.Combine(_root, "x"))!;
        var st = new UnparsedStore($"{App}/databases/msgs", "com.example.app", UnparsedStores.Sqlite, 10, 4, 5, 9, "fp0", false, "");
        var asked = new List<string>();
        using var http = FakeModel(asked, n => n == 1 ? "{\"tables\":[],\"notes\":\"cache only\"}"
                                                      : "{\"tables\":[{\"table\":\"ghost\",\"columns\":[\"a\"]}]}", out var provider);
        var client = new AiClient(provider, null);
        var log = new AiStore(Path.Combine(_root, "ai.db"));
        var recipes = new RecipeStore(Path.Combine(_root, "recipes.db"));
        var aiDb = Path.Combine(_root, "airead.db");

        // the AI says none; then its only table is not in the store
        foreach (var why in new[] { Loc.T("The AI proposed no table to read: {0}", "cache only"), Loc.T("None of the tables the AI proposed is in the store.") })
        {
            var o = await UnparsedEnrich.One(x, aiDb, recipes, st, UnparsedEnrich.Step.Ask, client, log, provider, "m", null, "English", default);
            Assert.Equal(("", 0), (o.Status, o.Tables));
            Assert.Contains(why, o.Problems);
            Assert.Empty(recipes.History("fp0")); // nothing kept as a recipe
            Assert.Equal(UnparsedEnrich.Step.Ask, Assert.Single(UnparsedEnrich.Plan([st], recipes.Statuses(), new HashSet<string>())).Step);
        }
        Assert.Equal(2, asked.Count); // no check of a recipe without tables
        Assert.Empty(AiReadTables.Entries(aiDb));

        // an empty proposal kept already (the single-store view keeps one, so did a run before Task 123): planned as read, asked again
        recipes.Add("fp0", st.App, "msgs", "m", RecipeStore.Proposal, new Recipe([], "cache only"));
        var plan = UnparsedEnrich.Plan([st], recipes.Statuses(), new HashSet<string>());
        Assert.Equal(UnparsedEnrich.Step.Apply, Assert.Single(plan).Step);
        var again = Assert.Single(await UnparsedEnrich.Run(x, aiDb, recipes, plan, client, log, provider, "m", "English", null, default));
        Assert.Equal((UnparsedEnrich.Step.Ask, 3), (again.Step, asked.Count));
    }

    [Fact]
    public async Task Task108_an_analysis_view_of_an_app_joins_its_report_artifacts_shows_a_conversation_and_keeps_each_rows_origin()
    {
        // a synthetic report: the app's messages and contacts, and a table of another app
        var report = Path.Combine(_root, "report", "_lava_artifacts.db");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = report, Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE app_messages(chat_id TEXT, sender_id TEXT, body TEXT, ts INTEGER, direction TEXT);
                INSERT INTO app_messages VALUES ('c1', 'u1', 'm1', 1714557600, 'Incoming'), ('c1', 'u2', 'm2', 1714557660, 'Outgoing'),
                                                ('c2', 'u1', 'm3', 1714557720, 'Incoming');
                CREATE TABLE app_contacts(contact_id TEXT, display TEXT);
                INSERT INTO app_contacts VALUES ('u1', 'n1'), ('u2', 'n2');
                CREATE TABLE other_app(x TEXT);
                INSERT INTO other_app VALUES ('u1');
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(report)));
        const string app = "com.example.app";
        ArtifactInfo[] artifacts = [new() { Category = "Example", Columns = [], TableName = "app_messages", Name = "Example - Messages" },
                                  new() { Category = "Example", Columns = [], TableName = "app_contacts", Name = "Example - Contacts" }];
        var asked = new List<string>();
        using var http = FakeModel(asked, _ => "{\"tables\":[{\"table\":\"app_messages\",\"artifact\":\"Conversations\",\"columns\":[" +
            "{\"column\":\"chat_id\",\"label\":\"Chat\"},{\"column\":\"body\",\"label\":\"Message\"},{\"column\":\"ts\",\"label\":\"Time\",\"epoch\":\"unix\",\"unit\":\"s\"}," +
            "{\"column\":\"direction\",\"label\":\"Direction\"}]}],\"joins\":[{\"from\":\"report:app_messages.sender_id\",\"to\":\"report:app_contacts.contact_id\"," +
            "\"show\":[{\"column\":\"display\",\"label\":\"Sender\"}]}],\"title\":\"Chats\",\"description\":\"d\"}", out var provider);
        var client = new AiClient(provider, null);
        var log = new AiStore(Path.Combine(_root, "ai.db"));
        var recipes = new RecipeStore(Path.Combine(_root, "recipes.db"));
        var aiDb = Path.Combine(_root, "airead.db");

        var o = await AppAnalysis.Run(report, aiDb, recipes, app, AppAnalysis.Whole(artifacts), client, log, provider, "m", "English", 0.5, default);

        // the AI saw the app's tables with their artifacts and the values two columns share, never another app's table
        Assert.Equal(2, asked.Count); // the view, then its check with the rows read
        Assert.Contains("app_messages.sender_id ~ app_contacts.contact_id: 2 shared", asked[0]);
        Assert.Contains("Example - Messages", asked[0]);
        Assert.DoesNotContain("other_app", asked[0]);
        Assert.Equal((RecipeStore.Proposal, 1, 3L), (o.Status, o.Tables, o.Rows));
        var j = Assert.Single(o.Joins);
        Assert.Equal((2L, 2L, true, 3L), (j.Rate.Values, j.Rate.Found, j.Applied, j.Rows));

        // kept in the case with its origin: the app's analysis store, the report table it reads, the rowid of each row
        var e = Assert.Single(AiReadTables.Entries(aiDb));
        Assert.Equal((AppAnalysis.StoreOf(app), "app_messages + app_contacts", app), (e.Store, e.StoreTable, e.App));
        var a = Assert.Single(AiReadTables.Load(aiDb));
        Assert.True(AppAnalysis.Is(a));
        Assert.NotNull(a.Conversation);
        Assert.NotNull(a.Conversation!.Direction);
        Assert.NotNull(a.Conversation.Sender);
        using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = aiDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            var sender = e.Columns.First(c => c.Display == "Sender").Sql;
            cmd.CommandText = $"SELECT c0, {sender} FROM {e.Table} ORDER BY c0";
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read()) rows.Add(r.GetString(0) + "=" + r.GetString(1));
            Assert.Equal(new[] { "1=n1", "2=n2", "3=n1" }, rows);
        }

        // validated by the examiner: read again without asking; the report is never written
        var (st, opened) = AppAnalysis.Open(report, app, AppAnalysis.Whole(artifacts));
        var fp = st.Fingerprint;
        opened.Dispose();
        recipes.Add(fp, app, "AI Analysis", "m", RecipeStore.Validated, Recipe.Parse(recipes.Current(fp)!.Json).Recipe!);
        o = await AppAnalysis.Run(report, aiDb, recipes, app, AppAnalysis.Whole(artifacts), null, null, null, "", "", 0.5, default);
        Assert.Equal((RecipeStore.Validated, 2), (o.Status, asked.Count));
        Assert.Equal(RecipeStore.Validated, Assert.Single(AiReadTables.Entries(aiDb)).Status);
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(report))));
    }

    [Fact]
    public void Task139_an_app_is_analyzed_over_its_rows_of_a_shared_table_with_their_report_rowids_and_the_report_untouched()
    {
        // a synthetic report: a table of the device every app writes to (one column names the app), and an app's own table
        var report = Path.Combine(_root, "report139", "_lava_artifacts.db");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = report, Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE notifications(package TEXT, title TEXT, ts INTEGER);
                INSERT INTO notifications VALUES ('com.example.app', 't1', 1), ('com.example.other', 't2', 2),
                                                 ('com.example.app.sub', 't3', 3), ('com.example.other', 't4', 4);
                CREATE TABLE app_files(path TEXT);
                INSERT INTO app_files VALUES ('p1'), ('p2');
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(report)));
        var shared = new ArtifactInfo { Category = "Notifications", TableName = "notifications", Name = "Notifications",
            Columns = [new ColumnInfo("package", "Package", null), new ColumnInfo("title", "Title", null), new ColumnInfo("ts", "Time", null)] };
        var files = new ArtifactInfo { Category = "Example", Columns = [], TableName = "app_files", Name = "Example - Files" };
        AppAnalysis.AppPart[] parts =
        [
            new(files, []),
            new(shared, [new ColumnFilter("package", "equals", "com.example.app"), new ColumnFilter("package", "equals", "com.example.app.sub")], true),
        ];

        var (st, opened) = AppAnalysis.Open(report, "com.example.app", parts);
        using (opened)
        {
            var t = opened.Tables.Single(x => x.Name == "notifications");
            Assert.Equal((2L, "package,title,ts", "INTEGER"), (t.Rows, string.Join(",", t.Columns), t.Types[2]));
            // the app's rows only, each with its rowid in the report (1 and 3), the other app's rows never read
            Assert.Equal(new[] { "1:t1", "3:t3" }, opened.Stream(t, ["title"]).Select(r => $"{r[0]}:{r[1]}"));
            Assert.Equal(2L, opened.Tables.Single(x => x.Name == "app_files").Rows);
        }
        // the same tables and columns: the same view as the whole tables (a recipe kept for it is found again)
        var (whole, all) = AppAnalysis.Open(report, "com.example.app", AppAnalysis.Whole([files, shared]));
        all.Dispose();
        Assert.Equal(whole.Fingerprint, st.Fingerprint);
        // Task 144: the fingerprint read without copying the rows; a stopped analysis stops the copy and leaves the report as it was
        Assert.Equal(st.Fingerprint, AppAnalysis.Fingerprint(report, "com.example.app", parts));
        Assert.ThrowsAny<OperationCanceledException>(() => AppAnalysis.Open(report, "com.example.app", parts, new CancellationToken(true)));
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(report))));
    }

    /// <summary>Task 144: an app's tables over more than one request fits are sent over several, a table never cut and the
    /// shared values in each; a table larger than one request stops the analysis with what it needs. Synthetic tables.</summary>
    [Fact]
    public void Task144_an_apps_tables_over_the_models_context_go_over_several_requests_never_cut()
    {
        var report = Path.Combine(_root, "report144", "_lava_artifacts.db");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = report, Pooling = false }.ToString()))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            var cols = string.Join(", ", Enumerable.Range(1, 40).Select(i => $"column_with_a_long_name_{i} TEXT"));
            var vals = string.Join(", ", Enumerable.Range(1, 40).Select(i => $"'value {i}'"));
            cmd.CommandText = string.Concat(new[] { "a", "b", "c" }.Select(t => $"CREATE TABLE table_{t}({cols}); INSERT INTO table_{t} VALUES ({vals}), ({vals});"));
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var arts = new[] { "a", "b", "c" }.Select(t => new ArtifactInfo { Category = "Example", Columns = [], TableName = "table_" + t, Name = "Example - " + t }).ToList();
        var (_, opened) = AppAnalysis.Open(report, "com.example.app", AppAnalysis.Whole(arts));
        using (opened)
        {
            var facts = opened.Tables.ToDictionary(t => t.Name, t => opened.Facts(t), StringComparer.Ordinal);
            var named = arts.ToDictionary(a => a.TableName, a => a.Name, StringComparer.Ordinal);
            var one = AiText.AnalysisPrompts("com.example.app", opened, facts, named, [], "English", int.MaxValue);
            Assert.Single(one);
            var whole = AiText.AnalysisPrompts("com.example.app", opened, facts, named, [], "English", one[0].Length - 1);
            var budget = whole.Max(p => p.Length) * 6 / 10 + 1;
            var split = AiText.AnalysisPrompts("com.example.app", opened, facts, named, [], "English", budget);
            Assert.True(split.Count > 1);
            Assert.All(split, p => Assert.True(p.Length <= budget));
            Assert.All(split, p => Assert.Contains("SHARED VALUES", p));
            Assert.All(new[] { "a", "b", "c" }, t => Assert.Single(split, p => p.Contains($"Table table_{t} (", StringComparison.Ordinal)));
            Assert.Throws<AiException>(() => AiText.AnalysisPrompts("com.example.app", opened, facts, named, [], "English", 3_000));
        }
    }

    /// <summary>A local OpenAI-compatible model answering request n (from 1) with <paramref name="answer"/>(n).</summary>
    static System.Net.HttpListener FakeModel(List<string> asked, Func<int, string> answer, out AiProvider provider)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                int n;
                lock (asked) { asked.Add(body); n = asked.Count; }
                var reply = new System.Text.Json.Nodes.JsonObject { ["choices"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                    { ["message"] = new System.Text.Json.Nodes.JsonObject { ["content"] = answer(n) } }) };
                var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
        provider = new AiProvider("fake", AiKind.OpenAi, $"http://127.0.0.1:{port}");
        return http;
    }
}
