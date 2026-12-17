namespace AleappReader.Core.Tests;

/// <summary>Deleted and recovered chats (spec 2026-11-03 §2): one rule for the kind of a row, the chat status, the bucket of
/// keyless recovered rows, and Groups counting what Build lists.</summary>
public class RecoveredChatsTests
{
    static ArtifactInfo Art(string name, string[] cols) => new()
    {
        Category = "WhatsApp", Name = name, TableName = name.ToLowerInvariant().Replace(' ', '_'), RecordCount = 1,
        Columns = [.. cols.Select(c => new ColumnInfo(c.ToLowerInvariant().Replace(' ', '_'), c, null))],
        Conversation = new ConversationView("chat_id", null, "message", null, null, null, null, null, null, []),
    };

    [Theory]
    // Record Status decides, over any other mark (upstream Recovered From included)
    [InlineData("Deleted", "carving", "", "From backup x", "", "", RecoveryKind.Deleted, "Deleted · carved")]
    [InlineData("Chat deleted", "carving", "", "", "", "", RecoveryKind.ChatDeleted, "Message live · chat deleted (as recorded)")]
    [InlineData("Not compared", "backup", "", "Not compared: x", "Not compared", "", RecoveryKind.NotCompared, "In a backup · active database not compared")]
    [InlineData("Earlier version", "carving", "", "", "", "", RecoveryKind.EarlierVersion, "Earlier version (edit)")]
    // reports made before Record Status
    [InlineData("", "", "earlier version of a live row", "", "", "", RecoveryKind.EarlierVersion, "Earlier version (edit)")]
    [InlineData("", "", "row no longer in table", "", "", "", RecoveryKind.Deleted, "Deleted · carved")]
    [InlineData("", "", "search index entry (FTS)", "", "", "", RecoveryKind.Deleted, "Deleted · carved")]
    [InlineData("", "", "", "Deleted: not in the active database; recovered from backup b.crypt15", "No", "", RecoveryKind.Deleted, "Deleted · recovered from backup")]
    [InlineData("", "", "", "", "No", "", RecoveryKind.NotInActive, "Not in the active database (as recorded)")]
    [InlineData("", "", "", "", "", "Earlier version", RecoveryKind.EarlierVersion, "Earlier version (edit)")]
    [InlineData("", "", "", "", "", "Recovered", RecoveryKind.Recovered, "Recovered")]
    [InlineData("", "", "", "From backup x", "", "", RecoveryKind.Recovered, "Recovered")]
    [InlineData("", "", "", "No", "Yes", "Live", RecoveryKind.None, "")]
    public void RecoveryOf_reads_Record_Status_first_then_the_old_marks_and_never_upgrades_to_deleted(
        string status, string via, string ras, string rec, string inActive, string origin, RecoveryKind kind, string label)
    {
        var (k, v) = ConversationBuilder.RecoveryOf(status, via, ras, rec, inActive, origin);
        Assert.Equal((kind, label), (k, ConversationBuilder.LabelOf(k, v)));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("No", "")]
    [InlineData("0", "")]
    [InlineData("false", "")]
    [InlineData("Yes", "Edited")]
    [InlineData("1", "Edited")]
    [InlineData("2026-11-03 10:00:00", "Edited (2026-11-03 10:00:00)")]
    public void Edited_reads_no_values_as_not_edited(string value, string edited) => Assert.Equal(edited, ConversationBuilder.EditedOf(value));

    [Fact]
    public void Build_marks_chats_by_status_keeps_keyless_recovered_rows_apart_and_Groups_counts_what_Build_lists()
    {
        using var c = new SyntheticCase();
        using (var w = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            using var cmd = w.CreateCommand();
            // keyless live and keyless recovered rows interleave: Groups must not count a chat twice
            cmd.CommandText = """
                CREATE TABLE rec_chat (chat_id TEXT, message TEXT, record_status TEXT, recovered_via TEXT, recovered TEXT, chat_in_active_database TEXT, edit_history TEXT);
                INSERT INTO rec_chat VALUES ('a','x','','','','','Earlier message (main file page 2, reliability medium): x0');
                INSERT INTO rec_chat VALUES ('','k1','','','','','');
                INSERT INTO rec_chat VALUES ('a','y','Deleted','carving','Deleted: carved from msgstore.db, table message (medium)','','');
                INSERT INTO rec_chat VALUES ('','k2','Deleted','carving','Deleted: carved from msgstore.db, table message (low)','','');
                INSERT INTO rec_chat VALUES ('a','x0','Earlier version','carving','','','');
                INSERT INTO rec_chat VALUES ('b','z','Deleted','backup','Deleted: not in the active database; recovered from backup b.crypt15','No','');
                INSERT INTO rec_chat VALUES ('c','w','','','','','');
                INSERT INTO rec_chat VALUES ('','k3','Deleted','carving','','','');
                INSERT INTO rec_chat VALUES ('d','v','','','From backup x','','');
                INSERT INTO rec_chat VALUES ('e','m1','Deleted','carving','Deleted: carved','No','');
                INSERT INTO rec_chat VALUES ('e','m2','Deleted','carving','Deleted: carved','Yes','');
                """;
            cmd.ExecuteNonQuery();
        }
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var art = Art("Rec Chat", ["Chat ID", "Message", "Record Status", "Recovered Via", "Recovered", "Chat In Active Database", "Edit History"]);
        var chats = ConversationBuilder.Build(con, s, art, 100).Conversations;
        ConversationItem Chat(string key, bool unassoc = false) => chats.Single(x => x.Key == key && x.Unassociated == unassoc);

        var a = Chat("a");
        Assert.Equal((ChatStatus.PartlyRecovered, "1 of 2 messages recovered", 2, 1, 1), (a.Status, a.StatusText, a.MessageCount, a.RecoveredCount, a.EditedCount));
        Assert.Equal("1 earlier version", a.Messages.Single(m => m.Text == "x").EditText);
        Assert.True(a.Messages.Single(m => m.Text == "x0").IsVersion);
        Assert.Equal(ChatStatus.Deleted, Chat("b").Status);
        Assert.Equal(("Deleted · recovered from backup", "No"), (Chat("b").Messages[0].RecoveredLabel, Chat("b").ChatInActive));
        Assert.Equal(ChatStatus.Live, Chat("c").Status);
        Assert.Equal(ChatStatus.AllRecovered, Chat("d").Status); // recovered, but nothing says the chat is gone
        Assert.EndsWith("Chat In Active Database differs across its rows", Chat("e").StatusText);
        Assert.Equal(("Mixed", ChatStatus.AllRecovered), (Chat("e").ChatInActive, Chat("e").Status));
        var live = Chat("");
        Assert.Equal(("(no thread)", ChatStatus.Live, "Private"), (live.Label, live.Status, live.Type));
        var bucket = Chat("", unassoc: true);
        Assert.Equal(("Not associated with a chat", ChatStatus.Unassociated, "Unassociated", 2), (bucket.Label, bucket.Status, bucket.Type, bucket.MessageCount));

        var groups = ConversationBuilder.Groups(con, art);
        var expected = chats.GroupBy(x => x.Type).Select(g => new ChatGroup("", "", "", g.Key, g.Count(), g.Sum(x => x.MessageCount), "",
            g.Sum(x => x.RecoveredCount), g.Count(x => x.Status != ChatStatus.Live))).OrderBy(g => g.Type);
        Assert.Equal(expected, groups.OrderBy(g => g.Type));
    }

    [Fact]
    public void A_table_without_recovery_columns_groups_as_before()
    {
        var plain = Art("Plain", ["Chat ID", "Message"]);
        Assert.Null(ConversationBuilder.RecoveryReader(plain.Columns));
        Assert.Null(ConversationBuilder.RecoveredReader(plain.Columns));
    }

    [Fact]
    public void The_grid_mark_shows_recovered_rows_only_never_an_earlier_version()
    {
        var art = Art("Rec", ["Record Status", "Recovered Via", "Recovered"]);
        var mark = ConversationBuilder.RecoveredReader(art.Columns)!;
        Assert.Equal("Deleted · carved: Deleted: carved from x", mark(["Deleted", "carving", "Deleted: carved from x"]));
        Assert.Equal("", mark(["Earlier version", "carving", "earlier"]));
        Assert.Equal("", mark(["Not compared", "backup", "Not compared: x"]));
    }
}
