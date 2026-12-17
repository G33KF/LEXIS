namespace AleappReader.Core.Tests;

/// <summary>The Chats tree: one chat type rule, the App column, chats per account, App value and type, and the tree an
/// app's artifacts make.</summary>
public class ChatTreeTests
{
    /// <summary>An artifact in memory: SQL names are the headers in lower case with "_" for spaces.</summary>
    static ArtifactInfo Art(string name, string[] cols, bool chat = true, long records = 1, string category = "WhatsApp") => new()
    {
        Category = category, Name = name, TableName = name.ToLowerInvariant().Replace(' ', '_'), RecordCount = records,
        Columns = [.. cols.Select(c => new ColumnInfo(c.ToLowerInvariant().Replace(' ', '_'), c, c == "Media" ? "media" : null))],
        Conversation = chat ? new ConversationView("chat_id", null, "message", null, null, null, null, null, null, []) : null,
    };

    [Theory]
    [InlineData("WhatsApp - One To One Messages", "123-456@g.us", 0, "Group")]
    [InlineData("WeChat - Messages", "123@chatroom", 0, "Group")]
    [InlineData("WhatsApp - One To One Messages", "120363000000000000@newsletter", 0, "Channel")]
    [InlineData("WhatsApp - Channel Messages", "News", 1, "Channel")]
    [InlineData("WhatsApp - One To One Messages", "status@broadcast", 5, "Status")]
    [InlineData("WhatsApp - One To One Messages", "x", 2, "Group")]
    [InlineData("WhatsApp - One To One Messages", "x", 1, "Private")]
    [InlineData(null, "x", 0, "Private")]
    public void TypeOf_reads_channels_the_status_thread_groups_and_private_chats(string? artifact, string key, int others, string type) =>
        Assert.Equal(type, ConversationItem.TypeOf(artifact is null ? null : Art(artifact, ["Chat ID"]), key, others));

    [Fact]
    public void A_category_whose_rows_all_come_from_another_listed_app_is_shown_under_that_app()
    {
        static ArtifactInfo From(string name, string category, string pkg) => new()
        {
            Category = category, Name = name, TableName = name, RecordCount = 1, Columns = [new ColumnInfo("chat_id", "Chat ID", null)],
            SourcePath = $"/data/data/{pkg}/databases/msgstore.db",
        };
        // the legacy WhatsApp module read only WhatsApp Business's database: one app, both categories
        var arts = new[] { From("WhatsApp Business - One To One Messages", "WhatsApp Business", "com.whatsapp.w4b"),
                           From("WhatsApp - System Events", "WhatsApp", "com.whatsapp.w4b"),
                           From("Signal - Messages", "Signal", "org.thoughtcrime.securesms") };
        var views = ChatTree.ByOrigin(arts, ["WhatsApp Business", "WhatsApp", "Signal"]);
        Assert.Equal(["WhatsApp Business", "Signal"], views.Select(v => v.Title));
        var business = views[0];
        Assert.Equal(["WhatsApp Business", "WhatsApp"], business.Categories);
        Assert.True(business.Mine!("WhatsApp Business (com.whatsapp.w4b)"));
        Assert.Null(views[1].Mine);
    }

    [Fact]
    public void Without_a_direction_a_chat_ID_that_wrote_with_one_other_writer_is_private()
    {
        var undirected = Art("Chats", ["Chat ID"], category: "Zangi");
        Assert.Equal("Private", ConversationItem.TypeOf(undirected, "100", 2, keyWrote: true));
        Assert.Equal("Group", ConversationItem.TypeOf(undirected, "100", 3, keyWrote: true));
        Assert.Equal("Group", ConversationItem.TypeOf(undirected, "100", 2)); // the chat ID did not write: two others
        var directed = Art("Chats", ["Chat ID"], category: "Zangi");
        directed.Conversation = directed.Conversation! with { Direction = "direction" };
        Assert.Equal("Group", ConversationItem.TypeOf(directed, "100", 2, keyWrote: true)); // the local account's messages are not counted
    }

    [Fact]
    public void Without_a_direction_the_tree_and_the_chat_count_two_writers_one_of_them_the_chat_ID_as_private()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE chats (chat_id TEXT, message TEXT, from_id TEXT); INSERT INTO chats VALUES " +
                   "('100', 'a', '100'), ('100', 'b', '200'), ('100', 'c', '100'), ('g1', 'd', '100'), ('g1', 'e', '200'), ('g1', 'f', '300');");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var art = Art("Chats", ["Chat ID", "Message", "From ID"], category: "Zangi");
        art.Conversation = art.Conversation! with { Sender = "from_id" };
        Assert.Equal(new[] { ("Group", 1L), ("Private", 1L) }, ConversationBuilder.Groups(con, art).Select(g => (g.Type, g.Chats)).Order());
        Assert.Equal(new[] { ("100", "Private"), ("g1", "Group") },
            ConversationBuilder.Build(con, s, art, 100).Conversations.Select(x => (x.Key, x.Type)).Order());
    }

    [Theory]
    [InlineData("Group", 1, "Group")]       // one other writer: the stated type wins
    [InlineData("Channel", 1, "Channel")]
    [InlineData("Private", 3, "Private")]   // three writers: still the stated type
    [InlineData("Direct", 3, "Private")]
    [InlineData("Distribution list", 3, "Group")] // a value it does not name: the writers rule
    [InlineData("", 1, "Private")]
    public void A_stated_chat_type_wins_over_the_writers(string stated, int others, string type) =>
        Assert.Equal(type, ConversationItem.TypeOf(Art("Chats", ["Chat ID", "Chat Type"]), "100", others, stated: stated));

    [Fact]
    public void The_tree_the_list_and_the_statistics_read_the_Chat_Type_column()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE chats (chat_id TEXT, message TEXT, from_id TEXT, chat_type TEXT); INSERT INTO chats VALUES " +
                   "('g', 'a', '200', 'Group'), ('g', 'b', '200', 'Group'), ('c', 'c', '300', 'Channel'), ('p', 'd', '400', 'Private'), " +
                   "('p', 'e', '500', 'Private'), ('p', 'f', '600', ''), ('x', 'g', '700', NULL);");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var art = Art("Chats", ["Chat ID", "Message", "From ID", "Chat Type"], category: "Telegram");
        art.Conversation = art.Conversation! with { Sender = "from_id" };
        Assert.Equal(new[] { ("Channel", 1L), ("Group", 1L), ("Private", 2L) }, ConversationBuilder.Groups(con, art).Select(g => (g.Type, g.Chats)).Order());
        Assert.Equal(new[] { ("c", "Channel"), ("g", "Group"), ("p", "Private"), ("x", "Private") },
            ConversationBuilder.Build(con, s, art, 100).Conversations.Select(x => (x.Key, x.Type)).Order());
    }

    [Fact]
    public void AccountDisplay_adds_the_App_value_only_when_it_is_not_the_app_itself()
    {
        var wa = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "App"]);
        ConversationItem Item(string account, string name, string app) =>
            new() { Key = "k", Label = "k", Account = account, AccountName = name, App = app, Artifact = wa };
        Assert.Equal("+391110000001", Item("+391110000001", "", "WhatsApp").AccountDisplay);
        Assert.Equal("+391110000001 · WhatsApp Business", Item("+391110000001", "", "WhatsApp Business").AccountDisplay);
        Assert.Equal("com.whatsapp · WhatsApp (Android user 10)", Item("com.whatsapp", "", "WhatsApp (Android user 10)").AccountDisplay);
        Assert.Equal("Me (+391110000001) · WhatsApp Business", Item("+391110000001", "Me", "WhatsApp Business").AccountDisplay);
        Assert.Equal("", Item("", "", "WhatsApp Business").AccountDisplay);
        // as the tree titles it: a name without an id alone, a name equal to its id once
        Assert.Equal(("Me", "+391110000001"), (Item("", "Me", "WhatsApp").AccountDisplay, Item("+391110000001", "+391110000001", "WhatsApp").AccountDisplay));
        Assert.Equal("+391110000001", ConversationBuilder.AccountTitle("+391110000001", "+391110000001"));
    }

    [Fact]
    public void The_App_column_is_the_header_App_only()
    {
        Assert.Equal("app", ConversationBuilder.AppColumnOf(Art("WhatsApp - Contacts", ["Name", "App"], chat: false))!.Sql);
        Assert.Null(ConversationBuilder.AppColumnOf(Art("Installed Apps", ["Application", "App Name"], chat: false)));
    }

    [Fact]
    public void Groups_sum_to_the_accounts_and_an_App_filter_on_an_artifact_without_the_column_keeps_every_chat()
    {
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        Assert.Equal(new ChatGroup("acc1", "", "", "Private", 2, 4), Assert.Single(ConversationBuilder.Groups(con, chat)));
        Assert.Equal(("acc1", "", 2L, 4L), Assert.Single(ConversationBuilder.Accounts(con, chat)));
        var all = ConversationBuilder.Build(con, s, chat, 100, account: "acc1", app: "Other").Conversations;
        Assert.Equal(2, all.Count);
        Assert.All(all, x =>
        {
            Assert.Same(chat, x.Artifact);
            Assert.Equal(("", "Private"), (x.App, x.Type));
            Assert.NotEmpty(x.Columns);
        });
    }

    [Fact]
    public void Build_keys_chats_on_the_stored_text_as_Groups_does_so_two_blob_IDs_of_one_length_stay_two_chats()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE blob_chat (chat_id BLOB, message TEXT); " +
                              "INSERT INTO blob_chat VALUES (CAST('aa@g.us' AS BLOB), 'x'), (CAST('bb@g.us' AS BLOB), 'y');");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var blob = Art("Blob Chat", ["Chat ID", "Message"]);
        Assert.Equal(new ChatGroup("", "", "", "Group", 2, 2), Assert.Single(ConversationBuilder.Groups(con, blob)));
        var chats = ConversationBuilder.Build(con, s, blob, 100).Conversations;
        Assert.Equal(new[] { "aa@g.us", "bb@g.us" }, chats.Select(x => x.Key).Order(StringComparer.Ordinal));
        Assert.All(chats, x => Assert.Equal("Group", x.Type));
    }

    [Fact]
    public void An_account_stored_as_a_number_is_grouped_and_filtered_by_its_digits()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE int_chat (chat_id TEXT, message TEXT, account_id INTEGER); " +
                              "INSERT INTO int_chat VALUES ('a', 'x', 123), ('b', 'y', 123), ('a', 'z', 456);");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var chat = Art("Int Chat", ["Chat ID", "Message", "Account ID"]);
        Assert.Equal(new[] { new ChatGroup("123", "", "", "Private", 2, 2), new ChatGroup("456", "", "", "Private", 1, 1) },
            ConversationBuilder.Groups(con, chat));
        Assert.Equal(new[] { "123", "456" }, ConversationBuilder.Accounts(con, chat).Select(x => x.Account));
        var mine = ConversationBuilder.Build(con, s, chat, 100, account: "123").Conversations;
        Assert.Equal(new[] { "a", "b" }, mine.Select(x => x.Key).Order(StringComparer.Ordinal));
        Assert.All(mine, x => Assert.Equal("123", x.Account));
    }

    [Fact]
    public void Groups_read_a_chat_once_when_its_account_is_NULL_in_some_rows_and_empty_in_others()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE null_chat (chat_id TEXT, message TEXT, account_id TEXT); " +
                              "INSERT INTO null_chat VALUES ('a', 'x', NULL), ('b', 'y', NULL), ('a', 'z', '');");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        // read one chat at a time: NULL sorting apart from '' would split chat a in two
        Assert.Equal(new ChatGroup("", "", "", "Private", 2, 3),
            Assert.Single(ConversationBuilder.Groups(con, Art("Null Chat", ["Chat ID", "Message", "Account ID"]))));
    }

    [Fact]
    public void An_Account_ID_or_App_column_only_the_manifest_names_is_ignored_by_the_filter_as_Groups_ignores_it()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE no_app_chat (chat_id TEXT, message TEXT); " +
                              "INSERT INTO no_app_chat VALUES ('a', 'x'), ('b', 'y');");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var chat = Art("No App Chat", ["Chat ID", "Message", "Account ID", "App"]);
        Assert.Equal(new ChatGroup("", "", "", "Private", 2, 2), Assert.Single(ConversationBuilder.Groups(con, chat)));
        var all = ConversationBuilder.Build(con, s, chat, 100, account: "", app: "").Conversations;
        Assert.Equal(new[] { "a", "b" }, all.Select(x => x.Key).Order(StringComparer.Ordinal));
    }

    static ChatGroup G(string account, string app, string type, long chats, long messages, string name = "") =>
        new(account, name, app, type, chats, messages);

    static IReadOnlyList<ChatNode> Shape(IReadOnlyList<ArtifactInfo> category, Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> groups,
        Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>? accounts = null) => ChatTree.Shape(category, groups, accounts ?? new());

    /// <summary>The section of that kind below a node (Chats, Calls, Contacts, Media, Other Analysis).</summary>
    static ChatNode Sec(ChatNode n, ChatNodeKind kind) => n.Children.Single(c => c.Kind == kind);

    /// <summary>Every node below the nodes, depth first.</summary>
    static IEnumerable<ChatNode> All(IEnumerable<ChatNode> nodes) => nodes.SelectMany(n => All(n.Children).Prepend(n));
    static IEnumerable<ChatNode> All(ChatNode n) => All(n.Children);

    [Fact]
    public void Without_an_account_column_the_types_sit_under_the_apps_Chats()
    {
        var one = Art("Telegram - Messages", ["Chat ID", "Message"], category: "Telegram");
        var chats = Assert.Single(Shape([one], new() { [one] = [G("", "", "Private", 3, 30), G("", "", "Group", 1, 5)] }));
        Assert.Equal((ChatNodeKind.Chats, 4L, 35L), (chats.Kind, chats.Chats, chats.Messages));
        var nodes = chats.Children;
        Assert.Equal(new[] { ChatNodeKind.Type, ChatNodeKind.Type }, nodes.Select(n => n.Kind));
        Assert.Equal(new[] { "Private", "Group" }, nodes.Select(n => n.Type));
        Assert.All(nodes, n => Assert.Null(n.Account));
        Assert.Equal((3L, 30L), (nodes[0].Chats, nodes[0].Messages));
        Assert.Equal(new[] { one }, nodes[0].Artifacts);
    }

    [Fact]
    public void One_account_still_gets_its_node_and_rows_without_one_go_under_Unidentified_Account()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "Account Name"]);
        var nodes = Shape([one], new() { [one] = [G("+391110000001", "", "Private", 2, 20, "Me"), G("", "", "Private", 1, 1)] });
        Assert.Equal(new[] { "Me (+391110000001)", "Unidentified Account" }, nodes.Select(n => n.Title));
        Assert.All(nodes, n => Assert.Equal(ChatNodeKind.Account, n.Kind));
        var t = Assert.Single(Sec(nodes[0], ChatNodeKind.Chats).Children);
        Assert.Equal((ChatNodeKind.Type, "Private", "+391110000001", "", 2L), (t.Kind, t.Type, t.Account, t.App, t.Chats));
    }

    [Fact]
    public void The_account_title_adds_the_App_value_as_AccountDisplay_does_and_beside_rows_without_one()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "App"]);
        Assert.Equal("com.whatsapp", Assert.Single(Shape([one], new() { [one] = [G("com.whatsapp", "WhatsApp", "Private", 1, 3)] })).Title);
        // only WhatsApp Business installed: the same name as AccountDisplay in the list and its Account picker
        Assert.Equal("Me (+391110000001) · WhatsApp Business",
            Assert.Single(Shape([one], new() { [one] = [G("+391110000001", "WhatsApp Business", "Private", 1, 3, "Me")] })).Title);
        var two = Shape([one], new() { [one] = [G("com.whatsapp", "WhatsApp", "Private", 1, 3), G("com.whatsapp", "WhatsApp (Android user 10)", "Private", 1, 2)] });
        Assert.Equal(new[] { "com.whatsapp", "com.whatsapp · WhatsApp (Android user 10)" }, two.Select(n => n.Title));
        Assert.Equal(new[] { "WhatsApp", "WhatsApp (Android user 10)" }, two.Select(n => n.App));
        // rows with no App value beside the app's own name: the suffix keeps the two sibling titles apart
        var unrecorded = Shape([one], new() { [one] = [G("com.whatsapp", "WhatsApp", "Private", 1, 3), G("com.whatsapp", "", "Private", 1, 2)] });
        Assert.Equal(new[] { "com.whatsapp · WhatsApp", "com.whatsapp" }, unrecorded.Select(n => n.Title));
    }

    [Fact]
    public void Backups_go_in_Local_backups_at_the_app_level_one_node_per_backup_shaped_like_an_account_and_stay_out_of_the_accounts()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var backup = Art("WhatsApp Backups - One To One Messages", ["Chat ID", "Backup", "In Active Database"]);
        var calls = Art("WhatsApp Backups - Call Logs", ["Timestamp", "Backup"], chat: false, records: 3);
        var polls = Art("WhatsApp Backups - Polls", ["Timestamp", "Backup"], chat: false, records: 1);
        Assert.True(ChatTree.IsBackup(backup));
        Assert.True(ChatTree.IsBackup(calls));
        Assert.False(ChatTree.IsBackup(one));
        Assert.Equal(new[] { one }, ChatTree.Live([one, backup]));
        const string b1 = "WhatsApp (com.whatsapp) \u00b7 +391110000001 \u00b7 msgstore-2024-05-01.1.db.crypt15 \u00b7 last message 2024-05-01 08:00:00 UTC";
        const string b2 = "WhatsApp (com.whatsapp) \u00b7 +391110000001 \u00b7 msgstore.db.crypt15 \u00b7 no message";
        var groups = new Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>>
        {
            [one] = [G("+391110000001", "", "Private", 1, 2)],
            [backup] = [G(b1, "", "Private", 1, 4), G(b1, "", "Group", 1, 3)],
        };
        var nodes = Shape([one, backup, calls, polls], groups, new() { [calls] = [(b1, 2), (b2, 1)], [polls] = [(b1, 1)] });
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Backups }, nodes.Select(n => n.Kind));
        Assert.Equal(new[] { one }, nodes[0].Artifacts);
        Assert.DoesNotContain(All(nodes[0]).SelectMany(n => n.Artifacts), a => a == backup || a == calls || a == polls);
        var folder = nodes[1];
        Assert.Equal(new[] { backup }, folder.Artifacts);
        Assert.Equal((2L, 7L), (folder.Chats, folder.Messages));
        // each backup is titled with its Backup value, so it says which backup it is
        Assert.Equal(new[] { (ChatNodeKind.Backup, b1), (ChatNodeKind.Backup, b2) }, folder.Children.Select(n => (n.Kind, n.Title)));
        var first = folder.Children[0];
        Assert.Equal(b1, first.Account);
        Assert.Equal(new[] { backup }, first.Artifacts);
        Assert.Equal(new[] { ChatNodeKind.Chats, ChatNodeKind.Calls, ChatNodeKind.OtherAnalysis }, first.Children.Select(n => n.Kind));
        Assert.Equal(new[] { "Private", "Group" }, Sec(first, ChatNodeKind.Chats).Children.Select(n => n.Type));
        Assert.All(Sec(first, ChatNodeKind.Chats).Children, t => Assert.Equal(b1, t.Account));
        var call = Assert.Single(Sec(first, ChatNodeKind.Calls).Children);
        Assert.Equal((ChatNodeKind.Filtered, 2L, new ColumnFilter("backup", "equals", b1)), (call.Kind, call.Messages, call.Filter));
        Assert.Equal(polls, Assert.Single(Sec(first, ChatNodeKind.OtherAnalysis).Children).Artifacts[0]);
        // a backup with rows only in the non-chat artifacts still gets its node; it opens no chat list itself
        var second = folder.Children[1];
        Assert.Empty(second.Artifacts);
        var only = Assert.Single(Assert.Single(second.Children).Children);
        Assert.Equal((1L, new ColumnFilter("backup", "equals", b2)), (only.Messages, only.Filter));
        // an app with no account column: the folder comes after the app's own sections
        var plain = Art("WhatsApp - One To One Messages", ["Chat ID"]);
        Assert.Equal(new[] { ChatNodeKind.Chats, ChatNodeKind.Backups },
            Shape([plain, backup], new() { [plain] = [G("", "", "Private", 1, 2)], [backup] = [G(b1, "", "Private", 1, 4)] }).Select(n => n.Kind));
    }

    [Fact]
    public void Under_one_of_two_apps_a_module_reads_the_tree_keeps_that_apps_accounts_backups_and_rows()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "App"]);
        var backup = Art("WhatsApp Backups - One To One Messages", ["Chat ID", "Backup"]);
        var list = Art("WhatsApp Backups", ["File", "Account ID", "App", "Backup"], chat: false, records: 3);
        var contacts = Art("WhatsApp - Contacts", ["Name", "Account ID", "App"], chat: false, records: 4);
        var calls = Art("WhatsApp - Call Logs", ["Timestamp", "Account ID", "App"], chat: false, records: 2);
        var carved = Art("WhatsApp - Unattributed Carved Records", ["Text", "Account ID", "App"], chat: false, records: 3);
        const string a1 = "+39111", a2 = "+39222";
        const string b1 = "WhatsApp (com.whatsapp) · +39111 · msgstore.db.crypt15 · no message",
                     b2 = "WhatsApp Business (com.whatsapp.w4b) · +39222 · msgstore.db.crypt15 · no message";
        var groups = new Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>>
        {
            [one] = [G(a1, "WhatsApp", "Private", 3, 30), G(a2, "WhatsApp Business", "Private", 1, 5)],
            [backup] = [G(b1, "", "Private", 2, 8), G(b2, "", "Private", 1, 2)],
        };
        var accounts = new Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>
        {
            [list] = [(a1, 2), (a2, 1)], [contacts] = [(a1, 2), (a2, 1), ("+39333", 1)], [calls] = [(a1, 1), (a2, 1)], [carved] = [(a1, 2), (a2, 1)],
        };
        var apps = new Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>
        {
            [list] = [("WhatsApp", 2), ("WhatsApp Business", 1)], [contacts] = [("WhatsApp", 2), ("WhatsApp Business", 2)],
            [calls] = [("WhatsApp", 1), ("WhatsApp Business", 1)], [carved] = [("WhatsApp", 2), ("WhatsApp Business", 1)],
        };
        AppEntry wa = new("com.whatsapp", "WhatsApp", AppOrigin.Installed, [], []), w4b = new("com.whatsapp.w4b", "", AppOrigin.Installed, [], []);
        IReadOnlyList<ChatNode> Of(AppEntry app) => ChatTree.Shape([one, backup, list, contacts, calls, carved], groups, accounts,
            mine: AppCatalog.Mine(app, [wa, w4b]), apps: apps);
        static ColumnFilter App(string v) => new("app", "equals", v);

        var mine = Of(wa);
        // the other app's account is no orphan: its Call Logs rows do not put the table whole in the app's sections
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Backups, ChatNodeKind.Contacts }, mine.Select(n => n.Kind));
        Assert.Equal((a1, 3L, 30L), (mine[0].Title, mine[0].Chats, mine[0].Messages));
        var grid = Assert.Single(Assert.Single(All(mine[0]), n => n.Kind == ChatNodeKind.Recovered).Children);
        Assert.Equal((App("WhatsApp"), 2L), (grid.Filter, grid.Messages));
        var folder = mine[1];
        Assert.Equal(new[] { "WhatsApp Backups", b1 }, folder.Children.Select(n => n.Title));
        Assert.Equal((App("WhatsApp"), 2L), (folder.Children[0].Filter, folder.Children[0].Messages));
        Assert.Equal((2L, 8L), (folder.Chats, folder.Messages));
        var whole = Assert.Single(mine[2].Children);   // a contact of an account with no chats: the table whole, this app's rows
        Assert.Equal((contacts, App("WhatsApp"), 2L), (whole.Artifacts[0], whole.Filter, whole.Messages));

        var business = Of(w4b);
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Backups, ChatNodeKind.Contacts }, business.Select(n => n.Kind));
        Assert.Equal(a2 + " · WhatsApp Business", business[0].Title);
        Assert.Equal(new[] { "WhatsApp Backups", b2 }, business[1].Children.Select(n => n.Title));
        Assert.Equal((1L, 2L), (business[1].Chats, business[1].Messages));
        Assert.Equal((App("WhatsApp Business"), 2L), (business[2].Children[0].Filter, business[2].Children[0].Messages));

        // the Communications tree (no app): both accounts, every backup, the tables whole
        var all = ChatTree.Shape([one, backup, list, contacts, calls, carved], groups, accounts, apps: apps);
        Assert.Equal(2, all.Count(n => n.Kind == ChatNodeKind.Account));
        Assert.Equal(new[] { "WhatsApp Backups", b1, b2 }, all.Single(n => n.Kind == ChatNodeKind.Backups).Children.Select(n => n.Title));
        Assert.Null(all.Single(n => n.Kind == ChatNodeKind.Contacts).Children[0].Filter);
    }

    [Fact]
    public void The_list_of_backup_files_goes_in_the_Backups_folder_not_under_the_account()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var backup = Art("WhatsApp Backups - One To One Messages", ["Chat ID", "Backup"]);
        var list = Art("WhatsApp Backups", ["Backup File", "Account ID", "Backup"], chat: false, records: 3);
        Assert.False(ChatTree.IsBackup(list));   // its account column is Account ID: Backup comes after it
        var nodes = Shape([one, backup, list], new() { [one] = [G("+391110000001", "", "Private", 1, 2)], [backup] = [G("b1", "", "Private", 1, 4)] },
            new() { [list] = [("+391110000001", 3)] });
        Assert.DoesNotContain(All(nodes[0]), n => n.Artifacts.Contains(list));
        var backups = All(nodes).Single(n => n.Kind == ChatNodeKind.Backups);
        Assert.Equal(new[] { (ChatNodeKind.Filtered, "WhatsApp Backups"), (ChatNodeKind.Backup, "b1") }, backups.Children.Select(n => (n.Kind, n.Title)));
        Assert.Null(backups.Children[0].Filter);
        // without backup messages the list stays under the account, as any other table
        Assert.Contains(All(Shape([one, list], new() { [one] = [G("+391110000001", "", "Private", 1, 2)] }, new() { [list] = [("+391110000001", 3)] })[0]),
            n => n.Kind == ChatNodeKind.Filtered && n.Artifacts.Contains(list));
    }

    [Fact]
    public void An_account_without_a_name_in_its_chats_takes_the_profile_name_matched_on_the_number()
    {
        var profile = new AccountEntry("WhatsApp", "3331112222", "Mario\nM.", "WhatsApp - User Profile",
            [new AccountId("Mobile Number", "3331112222")]);
        var nameOf = ChatTree.OwnerNames([profile]);
        Assert.Equal(("Mario", "", ""), (nameOf("+39 3331112222"), nameOf("+391112222"), nameOf("msgstore.db.crypt14")));
        Assert.Equal("Mario", nameOf("393331112222"));   // a WhatsApp JID's user part: the number with its country code, no "+"
        Assert.Equal("", ChatTree.OwnerNames([profile, profile with { Ids = [new AccountId("Mobile Number", "+44 3331112222")], Names = "Other" }])("+39 3331112222"));
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var node = Assert.Single(ChatTree.Shape([one], new Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> { [one] = [G("+393331112222", "", "Private", 1, 2)] },
            new Dictionary<ArtifactInfo, IReadOnlyList<(string, long)>>(), nameOf));
        Assert.Equal(ConversationBuilder.AccountTitle("+393331112222", "Mario"), node.Title);
        Assert.Contains("Mario", node.Title);
    }

    [Fact]
    public void A_combined_artifact_hides_the_ones_it_combines()
    {
        var sms = Art("SMS Messages", ["Thread ID"], category: "SMS & MMS");
        var mms = Art("MMS Messages", ["Thread ID"], category: "SMS & MMS");
        var both = Art("SMS and MMS Messages", ["Thread ID"], category: "SMS & MMS");
        var recovered = Art("SMS Messages - Recovered Records", ["Thread ID"], category: "SMS & MMS");
        Assert.Equal(new[] { both, recovered }, ChatTree.Live([sms, mms, both, recovered]));
        Assert.Equal(new[] { sms, mms }, ChatTree.Live([sms, mms]));
    }

    [Fact]
    public void Stories_with_an_account_column_are_filtered_under_each_account()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var stories = Art("WhatsApp - Stories", ["Caption", "Account ID"], chat: false, records: 3);
        var nodes = Shape([one, stories], new() { [one] = [G("+391110000001", "", "Private", 1, 2), G("", "", "Private", 1, 1)] },
            new() { [stories] = [("+391110000001", 2L), ("", 1L)] });
        Assert.DoesNotContain(All(nodes), n => n.Kind == ChatNodeKind.Stories);
        var mine = Sec(nodes[0], ChatNodeKind.OtherAnalysis).Children.Single(n => n.Kind == ChatNodeKind.Filtered);
        Assert.Equal(("WhatsApp - Stories", 2L), (mine.Title, mine.Messages));
        Assert.Equal(new ColumnFilter("account_id", "equals", "+391110000001"), mine.Filter);
        Assert.Equal(new[] { stories }, mine.Artifacts);
        Assert.Equal(new ColumnFilter("account_id", "empty"), All(nodes[1]).Single(n => n.Kind == ChatNodeKind.Filtered).Filter);
    }

    [Fact]
    public void Stories_without_an_account_column_go_in_the_app_Stories_folder_in_Other_Analysis()
    {
        var one = Art("Signal - Messages", ["Chat ID", "Account ID"], category: "Signal");
        var stories = Art("Signal - Stories", ["Caption"], chat: false, records: 4, category: "Signal");
        var nodes = Shape([one, stories], new() { [one] = [G("+391110000001", "", "Private", 1, 2)] });
        Assert.Equal(ChatNodeKind.OtherAnalysis, nodes[1].Kind);
        var folder = Sec(nodes[1], ChatNodeKind.Stories);
        Assert.Equal(new[] { stories }, folder.Artifacts);
        Assert.Empty(folder.Children);
        Assert.DoesNotContain(All(nodes[0]), n => n.Kind == ChatNodeKind.Filtered);
    }

    [Fact]
    public void Other_data_with_records_is_filtered_per_account_and_otherwise_listed_whole_in_the_apps_sections()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var calls = Art("WhatsApp - Call Logs", ["Number", "Account ID"], chat: false, records: 5);
        var contacts = Art("WhatsApp - Contacts", ["Name", "Number"], chat: false, records: 7);
        var history = Art("WhatsApp - Call History", ["Number"], chat: false, records: 2); // "History" is no story
        var none = Art("WhatsApp - Settings", ["Key", "Value"], chat: false, records: 0);
        var nodes = Shape([one, calls, contacts, history, none], new() { [one] = [G("+391110000001", "", "Private", 1, 2)] },
            new() { [calls] = [("+391110000001", 5L)] });
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Calls, ChatNodeKind.Contacts }, nodes.Select(n => n.Kind));
        var mine = Assert.Single(Sec(nodes[0], ChatNodeKind.Calls).Children);
        Assert.Equal(("WhatsApp - Call Logs", 5L), (mine.Title, mine.Messages));
        Assert.DoesNotContain(All(nodes[0]), n => n.Artifacts.Contains(contacts) || n.Artifacts.Contains(history));
        // no account column: the whole table, unfiltered, in the app's own section
        var h = Assert.Single(nodes[1].Children);
        Assert.Equal((history, (ColumnFilter?)null, 2L), (h.Artifacts[0], h.Filter, h.Messages));
        Assert.Equal(contacts, Assert.Single(nodes[2].Children).Artifacts[0]);
        Assert.DoesNotContain(All(nodes), n => n.Artifacts.Contains(none));
    }

    [Fact]
    public void An_account_is_titled_by_the_apps_own_user_id_when_the_artifact_gives_one_beside_its_folder_number()
    {
        var tg = Art("Telegram Messages", ["Chat ID", "Account ID", "Account User ID", "Account Name"]);
        var nodes = Shape([tg], new() { [tg] = [new("9000000000000000001", "390000000001", "", "Private", 2, 5, "123456789")] }, new());
        var account = Assert.Single(nodes);
        Assert.Equal(("390000000001 (123456789)", "9000000000000000001"), (account.Title, account.Account)); // filters stay on the folder
        var chat = new ConversationItem { Key = "k", Label = "k", Account = "9000000000000000001", AccountName = "390000000001", AccountUserId = "123456789" };
        Assert.Equal("390000000001 (123456789)", chat.AccountDisplay);
        Assert.Equal("390000000001 (9000000000000000001)", new ConversationItem { Key = "k", Label = "k", Account = "9000000000000000001", AccountName = "390000000001" }.AccountDisplay);
        // two folders of the same user (a leftover folder, a fork with the same layout): each keeps its folder number
        var twice = Shape([tg], new() { [tg] = [new("9000000000000000001", "390000000001", "", "Private", 2, 5, "123456789"),
                                                new("9000000000000000002", "390000000001", "", "Private", 1, 1, "123456789")] }, new());
        Assert.Equal(new[] { "390000000001 (9000000000000000001)", "390000000001 (9000000000000000002)" }, twice.Select(n => n.Title));
    }

    [Fact]
    public void An_account_is_titled_by_its_name_else_another_identifier_with_its_id_else_what_is_recorded()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec("CREATE TABLE telegram_messages (chat_id TEXT, message TEXT, account_id TEXT, account_user_id TEXT, account_name TEXT, " +
                              "account_username TEXT, account_phone TEXT); INSERT INTO telegram_messages VALUES " +
                              "('1', 'x', 'f1', '111', 'Ann Example', '@ann', '390000000001'), ('2', 'x', 'f2', '222', '', '@bob', '390000000002'), " +
                              "('3', 'x', 'f3', '333', '', NULL, '390000000003'), ('4', 'x', 'f4', '', 'Dee Example', '', ''), ('5', 'x', 'f5', '', '', '', '');");
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var tg = Art("Telegram Messages", ["Chat ID", "Message", "Account ID", "Account User ID", "Account Name", "Account Username", "Account Phone"], category: "Telegram");
        string[] want = ["390000000003 (333)", "@bob (222)", "Ann Example (111)", "Dee Example (f4)", "f5"];
        Assert.Equal(want, Shape([tg], new() { [tg] = ConversationBuilder.Groups(con, tg) }).Select(n => n.Title).Order(StringComparer.Ordinal));
        Assert.Equal(want, ConversationBuilder.Build(con, s, tg, 100).Conversations.Select(x => x.AccountDisplay).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Data_with_rows_of_an_account_that_has_no_chats_also_stays_whole_in_the_apps_sections()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID"]);
        var calls = Art("WhatsApp - Call Logs", ["Number", "Account ID"], chat: false, records: 5);
        var stories = Art("WhatsApp - Stories", ["Caption", "Account ID"], chat: false, records: 3);
        var nodes = Shape([one, calls, stories], new() { [one] = [G("A", "", "Private", 1, 2)] },
            new() { [calls] = [("A", 3L), ("B", 2L)], [stories] = [("A", 3L), ("B", 1L)] });
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Calls, ChatNodeKind.OtherAnalysis }, nodes.Select(n => n.Kind));
        Assert.Equal(new[] { ("WhatsApp - Call Logs", 3L), ("WhatsApp - Stories", 3L) },
            All(nodes[0]).Where(n => n.Kind == ChatNodeKind.Filtered).Select(n => (n.Title, n.Messages)));
        Assert.Equal(new[] { stories }, Sec(nodes[2], ChatNodeKind.Stories).Artifacts);
        Assert.Equal((calls, (ColumnFilter?)null), (Assert.Single(nodes[1].Children).Artifacts[0], nodes[1].Children[0].Filter));
        // only an account without chats: no filtered node, the whole table in the app's section
        var only = Shape([one, calls], new() { [one] = [G("A", "", "Private", 1, 2)] }, new() { [calls] = [("B", 5L)] });
        Assert.DoesNotContain(All(only[0]), n => n.Kind == ChatNodeKind.Filtered);
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Calls }, only.Select(n => n.Kind));
    }

    [Fact]
    public void Groups_split_one_account_by_App_value_and_by_chat_type()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var one = s.Manifest.Artifacts.Single(a => a.TableName == "wa_one");
        ChatGroup[] expected =
        [
            new(ChatTreeCase.Account, "", "WhatsApp", "Private", 1, 2), new(ChatTreeCase.Account, "", "WhatsApp", "Status", 1, 1),
            new(ChatTreeCase.Account, "", "WhatsApp", "Group", 1, 2), new(ChatTreeCase.Account, "", "WhatsApp Business", "Private", 1, 2),
            new("", "", "WhatsApp", "Private", 1, 1),
        ];
        Assert.Equal(expected.OrderBy(g => g.ToString(), StringComparer.Ordinal),
            ConversationBuilder.Groups(con, one).OrderBy(g => g.ToString(), StringComparer.Ordinal));
    }

    [Fact]
    public void Build_with_account_and_App_lists_only_that_install()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var one = s.Manifest.Artifacts.Single(a => a.TableName == "wa_one");
        var business = Assert.Single(ConversationBuilder.Build(con, s, one, 100, account: ChatTreeCase.Account, app: "WhatsApp Business").Conversations);
        Assert.Equal(("d@s.whatsapp.net", "WhatsApp Business", "+391110000001 · WhatsApp Business"), (business.Key, business.App, business.AccountDisplay));
        Assert.Equal(3, ConversationBuilder.Build(con, s, one, 100, account: ChatTreeCase.Account, app: "WhatsApp").Conversations.Count);
        Assert.Equal("e@s.whatsapp.net", Assert.Single(ConversationBuilder.Build(con, s, one, 100, account: "").Conversations).Key);
    }

    [Fact]
    public void Each_type_node_counts_the_chats_and_messages_its_list_shows()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var accounts = ChatTree.Read(con, [.. s.Manifest.Artifacts.Where(a => a.Category == "WhatsApp")]).Nodes.Where(n => n.Kind == ChatNodeKind.Account).ToList();
        Assert.Equal(3, accounts.Count);
        foreach (var acc in accounts)
            foreach (var t in All(acc).Where(n => n.Kind == ChatNodeKind.Type))
            {
                var listed = t.Artifacts.SelectMany(a => ConversationBuilder.Build(con, s, a, int.MaxValue, account: acc.Account, app: acc.App).Conversations)
                    .Where(x => x.Type == t.Type).ToList();
                Assert.Equal((t.Chats, t.Messages), ((long)listed.Count, (long)listed.Sum(x => x.Messages.Count)));
            }
    }

    [Fact]
    public void The_WhatsApp_tree_has_an_account_per_App_value_with_its_sections_and_the_apps_contacts_and_backups()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var arts = s.Manifest.Artifacts.ToDictionary(a => a.TableName);
        var nodes = ChatTree.Read(con, [.. s.Manifest.Artifacts.Where(a => a.Category == "WhatsApp")]).Nodes;
        Assert.Equal(new[] { ChatNodeKind.Account, ChatNodeKind.Account, ChatNodeKind.Account, ChatNodeKind.Backups, ChatNodeKind.Contacts },
            nodes.Select(n => n.Kind));
        Assert.Equal(new[] { "+391110000001", "+391110000001 · WhatsApp Business", "Unidentified Account" },
            nodes.Take(3).Select(n => n.Title));
        var main = nodes[0];
        var chats = Sec(main, ChatNodeKind.Chats);
        Assert.Equal(new[] { "Private", "Group", "Channel", "Status" }, chats.Children.Select(n => n.Type));
        var group = chats.Children[1];
        Assert.Equal((2L, 4L), (group.Chats, group.Messages));
        Assert.Equal(new[] { arts["wa_one"], arts["wa_group"], arts["wa_channel"] }, group.Artifacts);
        var stories = Assert.Single(Sec(main, ChatNodeKind.OtherAnalysis).Children);
        Assert.Equal((ChatNodeKind.Filtered, "WhatsApp - Stories", 2L), (stories.Kind, stories.Title, stories.Messages));
        Assert.DoesNotContain(nodes.Take(3).SelectMany(All).SelectMany(n => n.Artifacts), a => a == arts["wa_backup"]);
        Assert.Equal(arts["wa_contacts"], Assert.Single(nodes[4].Children).Artifacts[0]);       // no account column: the whole table
        var backup = Assert.Single(nodes[3].Children);                                            // Local backups, beside the accounts
        Assert.Equal((ChatNodeKind.Backup, ChatTreeCase.Backup), (backup.Kind, backup.Title));
    }

    [Fact]
    public void Contact_statistics_skip_groups_channels_and_the_status_thread()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var people = Statistics.Interactions(con, s, s.Manifest.Artifacts);
        Assert.Contains(people, i => i.Contact == "Anna");
        Assert.DoesNotContain(people, i => i.Contact == "Bruno" || i.Name == "Bruno"); // status@broadcast
        Assert.DoesNotContain(people, i => i.Contact == "News");                        // a channel
    }

    [Fact]
    public void Media_uses_mark_a_group_chat_and_not_a_channel_named_like_a_group()
    {
        using var c = new ChatTreeCase();
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var uses = MediaUses.Build(con, s.Manifest);
        Assert.Equal((true, false), (Assert.Single(uses["ref_group"]).Group, Assert.Single(uses["ref_channel"]).Group)); // "Group Deals" matches GroupId
    }

    [Fact]
    public void Recovered_records_go_apart_only_once_the_host_carries_Record_Status()
    {
        var host = Art("SMS and MMS Messages", ["Thread ID", "Record Status"], category: "SMS & MMS");
        var recovered = Art("SMS Messages - Recovered Records", ["Thread ID"], category: "SMS & MMS");
        Assert.Equal(new[] { host }, ChatTree.Live([host, recovered]));
        var nodes = Shape([host, recovered], new()
        {
            [host] = [G("", "", "Private", 2, 5)],
            [recovered] = [G("", "", "Private", 1, 3)],
        });
        var chats = Assert.Single(nodes).Children;
        Assert.Equal(new[] { ChatNodeKind.Type, ChatNodeKind.Separate }, chats.Select(n => n.Kind));
        Assert.Equal(("SMS Messages - Recovered Records", 1L, 3L), (chats[1].Title, chats[1].Chats, chats[1].Messages));
    }

    [Fact]
    public void Deleted_and_recovered_shows_only_with_flagged_chats_or_recovered_grids_and_the_bucket_is_no_type()
    {
        var chat = Art("Messages", ["Chat ID", "Record Status"]);
        Assert.DoesNotContain(All(Shape([chat], new() { [chat] = [G("", "", "Private", 2, 5)] })), n => n.Kind == ChatNodeKind.Recovered);

        var grid = Art("SMS & MMS - Unattributed Carved Records", ["Note"], chat: false, records: 7);
        var nodes = Shape([chat, grid], new()
        {
            [chat] = [new("", "", "", "Private", 2, 5, Recovered: 1, Flagged: 1), new("", "", "", ChatTree.Unassociated, 1, 4, Recovered: 4, Flagged: 1)],
        });
        var chats = Assert.Single(nodes).Children;   // the grid is the app's: not listed again in Other Analysis
        Assert.Equal(new[] { ChatNodeKind.Type, ChatNodeKind.Recovered }, chats.Select(n => n.Kind));
        Assert.Equal(("Private", 2L), (chats[0].Type, chats[0].Chats));
        var rec = chats[1];
        Assert.Equal((2L, 5L), (rec.Chats, rec.Messages));
        var g = Assert.Single(rec.Children);
        Assert.Equal((ChatNodeKind.Filtered, grid, 7L), (g.Kind, g.Artifacts[0], g.Messages));
    }

    [Fact]
    public void An_account_does_not_count_the_bucket_of_unassociated_records()
    {
        var chat = Art("Messages", ["Chat ID", "Account ID"]);
        var nodes = Shape([chat], new()
        {
            [chat] = [new("me", "", "", "Private", 2, 5), new("me", "", "", ChatTree.Unassociated, 1, 4, Recovered: 4, Flagged: 1)],
        });
        var acc = Assert.Single(nodes);
        Assert.Equal((2L, 5L), (acc.Chats, acc.Messages));
        Assert.Contains(All(acc), n => n.Kind == ChatNodeKind.Recovered);
    }

    [Fact]
    public void An_account_has_Chats_Calls_Contacts_Media_and_Other_Analysis_sorted_by_macro_category()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "Media"]);
        var calls = Art("WhatsApp - Call Logs", ["Number", "Account ID"], chat: false, records: 4);
        var contacts = Art("WhatsApp - Contacts", ["Name", "Account ID"], chat: false, records: 6);
        var reactions = Art("WhatsApp - Message Reactions", ["Reaction", "Account ID"], chat: false, records: 2);
        var events = Art("WhatsApp - System Events", ["Action Type (as stored)", "Account ID"], chat: false, records: 3); // no chat view: a table
        var nodes = Shape([one, calls, contacts, reactions, events], new() { [one] = [G("A", "", "Private", 2, 9)] },
            new() { [calls] = [("A", 4L)], [contacts] = [("A", 6L)], [reactions] = [("A", 2L)], [events] = [("A", 3L)] });
        var acc = Assert.Single(nodes);
        Assert.Equal(new[] { ChatNodeKind.Chats, ChatNodeKind.Calls, ChatNodeKind.Contacts, ChatNodeKind.Media, ChatNodeKind.OtherAnalysis },
            acc.Children.Select(n => n.Kind));
        Assert.Equal((2L, 9L), (acc.Children[0].Chats, acc.Children[0].Messages));
        Assert.Equal((calls, 4L), (Assert.Single(acc.Children[1].Children).Artifacts[0], acc.Children[1].Messages));
        Assert.Equal(contacts, Assert.Single(acc.Children[2].Children).Artifacts[0]);
        Assert.Equal(new[] { one }, acc.Children[3].Artifacts);
        Assert.Equal("A", acc.Children[3].Account);
        Assert.Equal(new[] { "WhatsApp - Message Reactions", "WhatsApp - System Events" }, acc.Children[4].Children.Select(n => n.Title));
        Assert.All(acc.Children.SelectMany(n => n.Children).Where(n => n.Kind == ChatNodeKind.Filtered),
            n => Assert.Equal(new ColumnFilter("account_id", "equals", "A"), n.Filter));
    }

    [Fact]
    public void An_app_whose_media_column_references_no_media_has_no_Media_section()
    {
        var one = Art("SMS - Messages", ["Chat ID", "Media"], category: "SMS");
        var groups = new Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> { [one] = [G("A", "", "Private", 1, 2)] };
        var none = new Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>();
        Assert.DoesNotContain(All(ChatTree.Shape([one], groups, none, media: new HashSet<string>())), n => n.Kind == ChatNodeKind.Media);
        Assert.Contains(All(ChatTree.Shape([one], groups, none, media: new HashSet<string> { one.Name })), n => n.Kind == ChatNodeKind.Media);
    }

    [Fact]
    public void Without_an_account_column_the_app_has_the_same_sections_with_whole_tables()
    {
        var one = Art("Signal - Messages", ["Chat ID", "Media"], category: "Signal");
        var calls = Art("Signal - Call Logs", ["Number"], chat: false, records: 4, category: "Signal");
        var reactions = Art("Signal - Reactions", ["Reaction"], chat: false, records: 2, category: "Signal");
        var nodes = Shape([one, calls, reactions], new() { [one] = [G("", "", "Private", 1, 3)] });
        Assert.Equal(new[] { ChatNodeKind.Chats, ChatNodeKind.Calls, ChatNodeKind.Media, ChatNodeKind.OtherAnalysis }, nodes.Select(n => n.Kind));
        Assert.All(nodes, n => Assert.Null(n.Account));
        Assert.Equal((reactions, (ColumnFilter?)null, 2L), (Assert.Single(nodes[3].Children).Artifacts[0], nodes[3].Children[0].Filter, nodes[3].Messages));
        // a chat artifact without a media column: no Media section
        var plain = Art("Signal - Messages", ["Chat ID"], category: "Signal");
        Assert.DoesNotContain(Shape([plain], new() { [plain] = [G("", "", "Private", 1, 3)] }), n => n.Kind == ChatNodeKind.Media);
    }

    [Fact]
    public void An_account_whose_number_was_not_found_says_why_with_the_push_name_first()
    {
        var one = Art("WhatsApp - One To One Messages", ["Chat ID", "Account ID", "App"]);
        var groups = new Dictionary<ArtifactInfo, IReadOnlyList<ChatGroup>>
            { [one] = [G("com.whatsapp", "WhatsApp", "Private", 1, 2), G("com.whatsapp", "WhatsApp (Android user 10)", "Private", 1, 1), G("+393330000000", "WhatsApp Business", "Private", 1, 1)] };
        var identity = new Dictionary<(string Account, string App), (string Push, string Reason)>
        {
            [("com.whatsapp", "WhatsApp")] = ("Ann", "app preferences not in the extraction"),
            [("com.whatsapp", "WhatsApp (Android user 10)")] = ("", "app data folder not in the extraction"),
            [("+393330000000", "WhatsApp Business")] = ("Bob", ""),
        };
        var titles = ChatTree.Shape([one], groups, new Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>(), identity: identity).Select(n => n.Title).ToList();
        Assert.Contains("Ann · com.whatsapp (number not found: app preferences not in the extraction)", titles);
        Assert.Contains("com.whatsapp (number not found: app data folder not in the extraction) · WhatsApp (Android user 10)", titles);
        Assert.Contains("Bob (+393330000000) · WhatsApp Business", titles);                // number found: the push name names it
    }
}
