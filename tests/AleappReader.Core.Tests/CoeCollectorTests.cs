using System.Globalization;
using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeCollectorTests : IDisposable
{
    readonly CoeCase _c = new();
    public void Dispose() => _c.Dispose();
    const long T0 = CoeCase.T0;

    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);
    static CoeFocus Period(long from, long to, long before = 0, long after = 0) =>
        new([new CoeAnchor(CoeAnchorKind.Period, [S(from), S(to)], "", "user")], before, after);
    static CoeFocus Record(string table, long rowId) =>
        new([new CoeAnchor(CoeAnchorKind.Record, ["0", table, S(rowId)], "", "user")], 0, 0);
    static CoeEvent One(CoeGraph g, string table, long rowId) => Assert.Single(g.Events, e => e.Ref.TableName == table && e.Ref.RowId == rowId);

    [Fact]
    public void Period_window_collects_four_lanes_and_skips_outside_rows()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        Assert.Equal(new[] { 0 }, g.Devices);
        Assert.Equal(new CoeSegment(T0 - 3600, T0 + 3600), Assert.Single(g.Segments));
        Assert.Equal(new CoeSegment(T0 - 3600, T0 + 3600), g.Period);
        Assert.False(g.Truncated);
        Assert.Equal(3, g.Events.Count(e => e.Lane == CoeLane.Communications && e.Ref.TableName == "get_chat"));
        Assert.Single(g.Events, e => e.Lane == CoeLane.Communications && e.Ref.TableName == "get_calls");
        Assert.Equal(2, g.Events.Count(e => e.Lane == CoeLane.Positions));
        Assert.Equal(2, g.Events.Count(e => e.Lane == CoeLane.Media));
        Assert.Equal(6, g.Events.Count(e => e.Lane == CoeLane.Device)); // 4 logcat + notifica + netstats
        Assert.DoesNotContain(g.Events, e => e.Epoch > T0 + 3600);
        Assert.Equal(g.Events.OrderBy(e => e.Epoch).Select(e => e.Ref), g.Events.Select(e => e.Ref));
    }

    [Fact]
    public void Device_events_get_kinds_tiers_and_packages()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        CoeTier Tier(CoeEvent e) => CoeKinds.ByName(e.Kind)!.Tier;
        Assert.Equal(("screen-on", CoeTier.Primary), (One(g, "get_logcat", 1).Kind, Tier(One(g, "get_logcat", 1))));
        Assert.Equal("unlock", One(g, "get_logcat", 2).Kind);
        var fg = One(g, "get_logcat", 3);
        Assert.Equal(("app-foreground", CoeTier.Secondary, "com.whatsapp"), (fg.Kind, Tier(fg), fg.App));
        var n = One(g, "get_notif", 1);
        Assert.Equal(("notification", CoeTier.Primary, "com.whatsapp"), (n.Kind, Tier(n), n.App));
        Assert.Equal("screen-off", One(g, "get_logcat", 4).Kind);
        var net = One(g, "get_net", 1);
        Assert.Equal((CoeLane.Device, "netstats", CoeTier.Hidden), (net.Lane, net.Kind, Tier(net)));
    }

    [Fact]
    public void Communications_carry_normalized_party_readable_party_and_app()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        var sent = One(g, "get_chat", 2);
        Assert.True(sent.IsSent);
        Assert.Equal("arrivo", sent.Label);
        Assert.Equal("arrivo", sent.Text);   // the whole message, for the AI; Label is cut at 120 characters
        Assert.Equal("ref1", Assert.Single(sent.Media).RefId);
        Assert.Equal("WhatsApp", sent.App);
        var recv = One(g, "get_chat", 1);
        Assert.False(recv.IsSent);
        Assert.Equal("tel:+393331111111", recv.Party);
        Assert.Equal(recv.Party, sent.Party);                       // same chat
        Assert.Contains("+393331111111", recv.PartyShown);
        Assert.NotEqual(recv.Party, One(g, "get_chat", 3).Party);  // other chat, other number
        var call = One(g, "get_calls", 1);
        Assert.Equal(recv.Party, call.Party);                       // message and call of the same number: same party
        Assert.Equal("+393331111111", call.PartyShown);
        Assert.Equal("Calls", call.App);
    }

    [Fact]
    public void Every_event_carries_the_filled_fields_of_its_record_and_a_message_not_its_text_twice()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        Assert.EndsWith(": 100", One(g, "get_net", 1).Detail);              // a technical record a review leaves out: there for a question
        var sent = One(g, "get_chat", 2);
        Assert.Contains(": Sent", sent.Detail);
        Assert.Contains(": m2", sent.Detail);
        Assert.DoesNotContain("arrivo", sent.Detail);                        // the message is in Text
        Assert.DoesNotContain("ref1", sent.Detail);                          // the media cell is in Media
        Assert.Contains(": 40", One(g, "get_calls", 1).Detail);
        Assert.All(g.Events, e => Assert.InRange(e.Detail.Length, 1, 1000));
    }

    [Fact]
    public void Party_column_is_a_whole_name_and_skips_flags_and_short_numbers()
    {
        ColumnInfo C(string display) => new(display.ToLowerInvariant().Replace(' ', '_'), display, null);
        Assert.Equal("+393331111111", CoeCollector.PartyIn(
            [C("Total Duration"), C("Phone Account Address"), C("From Me"), C("To"), C("Partner")],
            [40L, "+393330000000", 1L, "1", "+393331111111"]));       // "To" = 1: a row id, skipped
        Assert.Equal("", CoeCollector.PartyIn([C("Token"), C("Topic")], ["abc", "x"]));
        Assert.Equal("+393332222222", CoeCollector.PartyIn([C("Caller"), C("Contact")], ["False", "+393332222222"])); // a flag, skipped
        Assert.Equal("", CoeCollector.PartyIn([C("Number")], ["-2"]));       // Android's private number: as a row id, no party
        Assert.Equal("+393333333333", CoeCollector.PartyIn([C("Number"), C("Caller"), C("Contact")], ["  ", new byte[] { 1 }, " +393333333333 "])); // blank, BLOB skipped; trimmed
    }

    [Fact]
    public void Party_is_the_other_end_by_the_rows_direction_and_none_when_both_ends_are_filled_without_one()
    {
        ColumnInfo C(string display) => new(display.ToLowerInvariant().Replace(' ', '_'), display, null);
        const string Owner = "+393330000000", Peer = "+393331111111";
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("Direction")], [Owner, Peer, "Outgoing"]));
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("Type")], [Peer, Owner, "Incoming"]));
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("From Me")], [Owner, Peer, 1L]));
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("Is Sent")], [Peer, Owner, "false"]));
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("Folder")], [Owner, Peer, "Sent Items"]));
        Assert.Equal("", CoeCollector.PartyIn([C("From"), C("To")], [Owner, Peer]));     // either could be the owner
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To")], [Peer, ""]));      // one end only: that one
        // LEXIS_WhatsApp names it Call Direction (segnalazioni Task 55: an incoming call was told "direction not recorded")
        Assert.Equal(Peer, CoeCollector.PartyIn([C("From"), C("To"), C("Call Direction")], [Peer, Owner, "Incoming"]));
        Assert.False(CoeCollector.Outgoing([C("Call Type"), C("Call Direction")], ["Audio", "Incoming"]));
        Assert.True(CoeCollector.Outgoing([C("Message Direction")], ["Outgoing"]));
    }

    [Fact]
    public void Type_column_tells_a_call_among_messages_the_media_and_view_once()
    {
        ColumnInfo C(string display) => new(display.ToLowerInvariant().Replace(' ', '_'), display, null);
        Assert.True(CoeCollector.TypeOf([C("Message Type"), C("Content")], ["Call", "Video call, duration 00:07:21, answered"]).IsCall);
        Assert.Equal(new CoeCollector.TypeNote(false, "audio", true), CoeCollector.TypeOf([C("Type"), C("Direction")], ["View Once Audio", "Outgoing"]));
        Assert.Equal(new CoeCollector.TypeNote(false, "image", true), CoeCollector.TypeOf([C("Message Type"), C("View Once")], ["Image", "1"]));
        Assert.Equal(new CoeCollector.TypeNote(false, "", false), CoeCollector.TypeOf([C("Message Type"), C("View Once")], ["Text", "0"]));
        Assert.True(CoeCollector.Outgoing([C("Type"), C("Direction")], ["View Once Audio", "Outgoing"]));
    }

    [Fact]
    public void A_view_once_audio_with_no_copy_says_why_it_cannot_be_seen()
    {
        var e = new CoeEvent(new CoeRef(0, "t", 1, null), 0, CoeLane.Media, "media", "x", "", "", true, RecoveryKind.None, "", null, [], "", false)
            { MediaKind = "audio", Ephemeral = true };
        Assert.True(e.NoCopy);
        Assert.Equal("Audio x (view once or disappearing: the app keeps no copy)", CoeSynopsis.Sentence(e));
        Assert.Equal("", CoeKinds.GlyphOf(e));
        Assert.Equal("audio, view once or disappearing: the app keeps no copy", e.MediaNote);
    }

    /// <summary>A second report: an edited message with its earlier version, three messages with no thread, calls with two time columns.</summary>
    string Mini()
    {
        var rep = Path.Combine(_c.Root, "ALEAPP_Reports_mini");
        Directory.CreateDirectory(rep);
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), """
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/x.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": {
            "Messages": [{ "artifact_key": "get_chat", "name": "WhatsApp - Messages", "tablename": "get_chat", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "thread_id": "Thread ID", "body": "Body", "direction": "Direction", "from": "From", "to": "To",
                             "record_status": "Record Status"},
              "record_count": 5, "object_columns": [{"name": "timestamp", "type": "datetime"}],
              "data_views": {"conversation": {"conversationDiscriminatorColumn": "thread_id", "textColumn": "body", "directionColumn": "direction",
                "directionSentValue": "Sent", "timeColumn": "timestamp", "senderColumn": "from", "sentMessageStaticLabel": "Local User"}} }],
            "Calls": [{ "artifact_key": "get_calls", "name": "Call Logs", "tablename": "get_calls", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "first": "First Seen", "number": "Number"}, "record_count": 3,
              "object_columns": [{"name": "timestamp", "type": "datetime"}, {"name": "first", "type": "datetime"}] }],
            "Contacts": [{ "artifact_key": "get_contacts", "name": "Contacts", "tablename": "get_contacts", "module": "coe",
              "column_map": {"name": "Name", "number": "Number"}, "record_count": 1 }] } }
        """);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec($"""
            CREATE TABLE get_chat (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, "from" TEXT, "to" TEXT, record_status TEXT);
            INSERT INTO get_chat VALUES ({T0},'1','arrivo (edited)','Sent','+393330000000','+393331111111','');
            INSERT INTO get_chat VALUES ({T0 - 5},'1','arrivo','Sent','+393330000000','+393331111111','earlier version');
            INSERT INTO get_chat VALUES ({T0 + 10},'','a te','Received','+393332222222',NULL,'');
            INSERT INTO get_chat VALUES ({T0 + 20},'','e a te','Received','+393334444444',NULL,'');
            INSERT INTO get_chat VALUES ({T0 + 30},'','risposta','Sent','+393330000000',NULL,'');
            CREATE TABLE get_calls (timestamp INTEGER, first INTEGER, number TEXT);
            INSERT INTO get_calls VALUES (0,{T0 + 40},'+393335555555');
            INSERT INTO get_calls VALUES ({T0 + 60},{T0 + 50},'+393336666666');
            INSERT INTO get_calls VALUES ({T0 + 70},-1,'+393337777777');
            CREATE TABLE get_contacts (name TEXT, number TEXT);
            INSERT INTO get_contacts VALUES ('Mario','+393335555555');
            """);
        return rep;
    }

    /// <summary>A second device, owned by +39 333 1111111 (the other side of the first device's chat 1): an account, a dialed
    /// call and an incoming one.</summary>
    internal static string Peer(string root)
    {
        var rep = Path.Combine(root, "ALEAPP_Reports_peer");
        Directory.CreateDirectory(rep);
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), """
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/y.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": {
            "Accounts": [{ "artifact_key": "get_accounts", "name": "Accounts", "tablename": "get_accounts", "module": "coe",
              "column_map": {"account_name": "Account Name", "account_type": "Account Type"}, "record_count": 1 }],
            "SIM": [{ "artifact_key": "get_sim", "name": "SIM - UUID", "tablename": "get_sim", "module": "coe",
              "column_map": {"iccid": "ICCID", "mdn": "MDN"}, "record_count": 1 }],
            "Calls": [{ "artifact_key": "get_calls", "name": "Call Logs", "tablename": "get_calls", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "number": "Number", "type": "Type"}, "record_count": 2,
              "object_columns": [{"name": "timestamp", "type": "datetime"}] }] } }
        """);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec($"""
            CREATE TABLE get_accounts (account_name TEXT, account_type TEXT);
            INSERT INTO get_accounts VALUES ('+39 333 1111111','com.whatsapp');
            CREATE TABLE get_sim (iccid TEXT, mdn TEXT);
            INSERT INTO get_sim VALUES ('8939010000000000001','+39 332 2222222');
            CREATE TABLE get_calls (timestamp INTEGER, number TEXT, type TEXT);
            INSERT INTO get_calls VALUES ({T0 + 100},'+393330000000','Outgoing');
            INSERT INTO get_calls VALUES ({T0 + 200},'+393330000000','Incoming');
            """);
        return rep;
    }

    /// <summary>A chat and its backup artifact, which holds every message once per backup file (b1, b2); the live chat has
    /// two identical messages in the same second, which stay two; a message deleted from the live chat is in the backups only.</summary>
    string Backups()
    {
        var rep = Path.Combine(_c.Root, "ALEAPP_Reports_backups");
        Directory.CreateDirectory(rep);
        static string Chat(string table, string name, string backup = "") => $$$"""
            { "artifact_key": "{{{table}}}", "name": "{{{name}}}", "tablename": "{{{table}}}", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "thread_id": "Thread ID", "body": "Body", "direction": "Direction", "from": "From", "to": "To"{{{backup}}}},
              "record_count": 3, "object_columns": [{"name": "timestamp", "type": "datetime"}],
              "data_views": {"conversation": {"conversationDiscriminatorColumn": "thread_id", "textColumn": "body", "directionColumn": "direction",
                "directionSentValue": "Sent", "timeColumn": "timestamp", "senderColumn": "from", "sentMessageStaticLabel": "Local User"}} }
            """;
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), $$$"""
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/z.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": { "Messages": [{{{Chat("get_chat", "WhatsApp - Messages")}}}, {{{Chat("get_chat_backup", "WhatsApp Backups - Messages", ", \"backup\": \"Backup\"")}}}] } }
        """);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        string Rows(string b) => $"({T0},'1','ciao','Sent','+393330000000','+393331111111'{b}), ({T0 + 10},'1','foto','Received','+393331111111','+393330000000'{b}), "
                 + $"({T0 + 10},'1','foto','Received','+393331111111','+393330000000'{b})";
        string Deleted(string b) => $"({T0 + 20},'1','cancellato','Received','+393331111111','+393330000000','{b}')";
        con.Exec($"""
            CREATE TABLE get_chat (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, "from" TEXT, "to" TEXT);
            INSERT INTO get_chat VALUES {Rows("")};
            CREATE TABLE get_chat_backup (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, "from" TEXT, "to" TEXT, backup TEXT);
            INSERT INTO get_chat_backup VALUES {Rows(",'b1'")}, {Deleted("b1")}, {Rows(",'b2'")}, {Deleted("b2")};
            """);
        return rep;
    }

    [Fact]
    public void A_message_in_the_live_chat_and_in_its_backups_is_one_event_with_its_copies()
    {
        using var s = CaseSession.Open(Backups());
        var ev = CoeCollector.Collect([s], Period(T0 - 600, T0 + 600)).Events.Where(e => e.Lane == CoeLane.Communications).ToList();
        Assert.Equal(4, ev.Count);                                                // ciao, the two photos of the same second, the deleted one
        var live = ev.Where(e => e.Text != "cancellato").ToList();
        Assert.All(live, e => Assert.Equal("get_chat", e.Ref.TableName));        // the live chat's record is the event
        Assert.All(live, e => Assert.Equal(2, e.Copies.Count));                  // one copy per backup file
        Assert.Equal(6, live.SelectMany(e => e.Copies).Distinct().Count());
        Assert.All(live.SelectMany(e => e.Copies), r => Assert.Equal("get_chat_backup", r.TableName));
        var deleted = Assert.Single(ev, e => e.Text == "cancellato");            // in the two backups only: one event, one copy
        Assert.Equal(("get_chat_backup", "b1"), (deleted.Ref.TableName, deleted.Backup));
        Assert.Single(deleted.Copies);
    }

    [Fact]
    public void Two_devices_collect_into_one_graph_with_each_device_its_index_and_its_owners()
    {
        using var a = CaseSession.Open(_c.Report);
        using var b = CaseSession.Open(Peer(_c.Root));
        var g = CoeCollector.Collect([a, b], Period(T0 - 3600, T0 + 3600));
        Assert.Equal(new[] { 0, 1 }, g.Devices);
        Assert.Equal(2, g.Owners.Count);
        Assert.Empty(g.Owners[0]);                                       // no account artifact on the first device
        Assert.Equal(new[] { "tel:+393322222222", "tel:+393331111111" }, g.Owners[1].Order());   // the account and the SIM's line, not its ICCID
        Assert.Equal(2, g.Events.Count(e => e.Ref.Device == 1));
        Assert.Equal(3, g.Events.Count(e => e.Ref.Device == 0 && e.Ref.TableName == "get_chat"));
        Assert.Empty(CoeCollector.Collect([a], Period(T0 - 3600, T0 + 3600)).Owners);   // one device: no owners to compare
    }

    [Fact]
    public void A_dialed_call_is_sent_and_an_incoming_one_is_not()
    {
        using var b = CaseSession.Open(Peer(_c.Root));
        var calls = CoeCollector.Collect([b], Period(T0, T0 + 3600)).Events.Where(e => e.Ref.TableName == "get_calls").ToList();
        Assert.Equal(new[] { true, false }, calls.Select(e => e.IsSent));
        Assert.All(calls, e => Assert.Equal("tel:+393330000000", e.Party));
    }

    [Fact]
    public void Earlier_versions_are_no_events_and_messages_with_no_thread_have_no_party()
    {
        using var s = CaseSession.Open(Mini());
        var g = CoeCollector.Collect([s], Period(T0 - 600, T0 + 600));
        Assert.True(One(g, "get_chat", 1).IsSent);
        Assert.DoesNotContain(g.Events, e => e.Ref.TableName == "get_chat" && e.Ref.RowId == 2); // the text before the edit
        Assert.Equal(new[] { "", "", "" }, new long[] { 3, 4, 5 }.Select(r => One(g, "get_chat", r).Party));
        Assert.DoesNotContain(CoeCollector.Collect([s], Record("get_chat", 3)).Events, e => e.Highlighted); // another sender, no tie
        var v = CoeCollector.Collect([s], Record("get_chat", 2));                               // the anchor on an earlier version: still its event
        Assert.Equal(2, Assert.Single(v.Events, e => e.IsAnchor).Ref.RowId);
    }

    [Fact]
    public void Record_time_skips_zero_and_is_the_earliest_of_its_columns()
    {
        using var s = CaseSession.Open(Mini());
        Assert.Equal(new CoeSegment(T0 + 40, T0 + 40), CoeCollector.AnchorSpan([s], Record("get_calls", 1))); // Timestamp 0: no time, as in the Timeline
        Assert.True(One(CoeCollector.Collect([s], Record("get_calls", 1)), "get_calls", 1).IsAnchor);
        var g = CoeCollector.Collect([s], Record("get_calls", 2));
        Assert.Equal(new CoeSegment(T0 + 50, T0 + 50), g.Period);                              // First Seen, before Timestamp
        var a = One(g, "get_calls", 2);                                                          // one event for two times in the window
        Assert.Equal((true, T0 + 50), (a.IsAnchor, a.Epoch));
        Assert.Equal(new[] { T0 + 60 }, a.OtherTimes);                                        // its Timestamp too, for R2
        Assert.Equal(new CoeSegment(T0 + 70, T0 + 70), CoeCollector.AnchorSpan([s], Record("get_calls", 3))); // First Seen -1: a placeholder, no time
    }

    /// <summary>"Open COE on this…" checks the anchor with AnchorSpan before saving: a record with no time fails here, with a message.</summary>
    [Fact]
    public void Record_with_no_time_or_no_time_column_has_no_anchor()
    {
        var rep = Mini();
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("INSERT INTO get_calls VALUES (0, NULL, '+393338888888');"); // row 4: every time cell 0 or empty
        }
        using var s = CaseSession.Open(rep);
        Assert.Equal(Loc.T("Row {0} of {1} has no time.", 4, "get_calls"),
            Assert.Throws<CoeCollector.UndatedRecordException>(() => CoeCollector.AnchorSpan([s], Record("get_calls", 4))).Message);
        Assert.Equal(Loc.T("{0} has no time column.", "Contacts"),
            Assert.Throws<CoeCollector.UndatedRecordException>(() => CoeCollector.AnchorSpan([s], Record("get_contacts", 1))).Message);
    }

    [Fact]
    public void Lane_cap_keeps_the_anchor()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Record("get_chat", 3), laneCap: 1);
        Assert.Equal(new[] { 1L, 3L }, g.Events.Where(e => e.Lane == CoeLane.Communications).Select(e => e.Ref.RowId)); // the earliest, and the anchor
        var d = CoeCollector.Collect([s], Record("get_logcat", 4), laneCap: 1);
        Assert.Equal(new[] { ("get_logcat", 1L), ("get_logcat", 4L) },   // the earliest (T0-120, not get_notif#1 at T0-100), and the anchor
            d.Events.Where(e => e.Lane == CoeLane.Device && e.Kind != "netstats").Select(e => (e.Ref.TableName, e.Ref.RowId)));
    }

    [Fact]
    public void Hidden_communications_do_not_count_toward_the_lane_cap()
    {
        using var s = CaseSession.Open(_c.Report);
        int Comms(CoeGraph g) => g.Events.Count(e => e.Lane == CoeLane.Communications);
        var all = Comms(CoeCollector.Collect([s], Record("get_chat", 3)));
        Assert.True(all > 2, $"{all}");
        Assert.Equal(2, Comms(CoeCollector.Collect([s], Record("get_chat", 3), laneCap: 1)));
        Assert.Equal(all, Comms(CoeCollector.Collect([s], Record("get_chat", 3), laneCap: 1,
            tierOf: (lane, _) => lane == CoeLane.Communications ? CoeTier.Hidden : CoeTier.Primary)));   // kept, drawn only on request
    }

    [Fact]
    public void A_group_never_takes_a_members_party_and_a_chat_of_sent_messages_takes_its_peer_from_the_chat_id()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 + 19000, T0 + 21000));
        Assert.Equal(("get_chat|family", "get_chat|family"), (One(g, "get_chat", 4).Party, One(g, "get_chat", 5).Party));
        var mario = One(g, "get_chat", 6);
        Assert.Equal(("tel:+393335555555", "Mario"), (mario.Party, mario.PartyShown));
        Assert.Equal(mario.Party, One(g, "get_calls", 3).Party);    // the sent-only chat and the call of the same number
        Assert.Equal((mario.Party, ""), (One(g, "get_chat", 4).From, mario.From));   // a group message names its sender (R6), a private one does not
        var r = CoeCollector.Collect([s], Record("get_chat", 4));   // a group message: the member's private chat and call are not tied to it
        Assert.Equal(new[] { ("get_chat", 5L) }, r.Events.Where(e => e.Highlighted).Select(e => (e.Ref.TableName, e.Ref.RowId)));
    }

    [Fact]
    public void Positions_carry_coordinates_and_media_carry_refs_and_direction()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        var p = One(g, "get_gps", 1);
        Assert.Equal(45.4642, p.Where!.Lat, 4);
        Assert.Equal(9.19, p.Where!.Lon, 4);
        var received = One(g, "get_gallery", 1);
        Assert.Equal((CoeLane.Media, "ref2", false), (received.Lane, Assert.Single(received.Media).RefId, received.IsSent));
        var sent = One(g, "get_gallery", 2);
        Assert.Equal((CoeLane.Media, "ref3", true), (sent.Lane, Assert.Single(sent.Media).RefId, sent.IsSent)); // own ref, the file of ref1, sent in chat 2
    }

    [Fact]
    public void Record_anchor_defaults_to_15_minutes_marks_the_row_and_highlights_what_is_tied_to_it()
    {
        using var s = CaseSession.Open(_c.Report);
        var focus = Record("get_chat", 2);
        Assert.Equal(new CoeSegment(T0, T0), CoeCollector.AnchorSpan([s], focus));
        Assert.Equal(new CoeSegment(T0 - 900, T0 + 900), CoeCollector.Window([s], focus));
        var g = CoeCollector.Collect([s], focus);
        Assert.Equal(2, Assert.Single(g.Events, e => e.IsAnchor).Ref.RowId);
        Assert.DoesNotContain(g.Events, e => e.Ref.TableName == "get_calls" && e.Ref.RowId == 2);
        Assert.Equal(new[] { ("get_chat", 1L), ("get_gallery", 2L), ("get_calls", 1L) },
            g.Events.Where(e => e.Highlighted).Select(e => (e.Ref.TableName, e.Ref.RowId)));   // same party (chat, call), same media ref
        Assert.False(One(g, "get_gallery", 1).Highlighted);                                // same bytes, other file: not compared here
    }

    [Fact]
    public void MarkRelated_highlights_places_within_the_radius_only()
    {
        CoeEvent At(long row, double lon, bool anchor) => new(new CoeRef(0, "t", row, null), row, CoeLane.Positions, "location related", "", "", "",
            false, RecoveryKind.None, "", new GeoPoint(45, lon, "a", "t", row, "", ""), [], "", anchor);
        var marked = CoeCollector.MarkRelated([At(1, 9, true), At(2, 9.000630, false), At(3, 9.000642, false)]);
        Assert.Equal(new[] { false, true, false }, marked.Select(e => e.Highlighted)); // ≈ 49,5 m in, ≈ 50,5 m out; the anchor itself is not highlighted
    }

    [Fact]
    public void MarkRelated_leaves_the_same_apps_other_contacts_out_unless_asked()
    {
        CoeEvent C(long row, string party, bool anchor, CoeLane lane = CoeLane.Communications) => new(new CoeRef(0, "t", row, null), row, lane, "message",
            "", party, party, false, RecoveryKind.None, "", null, [], "WhatsApp", anchor);
        var apps = new Dictionary<int, IReadOnlySet<string>> { [0] = new HashSet<string> { "WhatsApp" } };
        CoeEvent[] ev = [C(1, "+39 1", true), C(2, "+39 2", false), C(3, "", false, CoeLane.Device)];
        Assert.Equal(new[] { false, true, true }, CoeCollector.MarkRelated(ev, apps: apps).Select(e => e.Highlighted));
        Assert.Equal(new[] { false, false, true }, CoeCollector.MarkRelated(ev, apps: apps, otherParties: false).Select(e => e.Highlighted));
        Assert.False(CoeRuleSet.Default.SameAppOtherParties); // a subject's COE starts without them (option B, 2026-11-26)
    }

    [Fact]
    public void MarkRelated_compares_media_on_the_anchors_device_only()
    {
        CoeEvent M(int device, bool anchor) => new(new CoeRef(device, "t", 1, null), 1, CoeLane.Media, "media", "", "", "",
            false, RecoveryKind.None, "", null, [new MediaRef("ref1", "IMG_0001.jpg", "image/jpeg", "DCIM/IMG_0001.jpg", null, null, "m", "a")], "", anchor);
        var marked = CoeCollector.MarkRelated([M(0, true), M(0, false), M(1, false)]);
        Assert.Equal(new[] { false, true, false }, marked.Select(e => e.Highlighted)); // the same path hashes to the same ref id on another phone
        Assert.Equal(CoeTie.File, marked[1].Tie);
    }

    [Fact]
    public void MarkRelated_ties_a_record_citing_the_anchors_file_name_on_its_device_and_says_why()
    {
        CoeEvent E(int device, long row, string detail, bool anchor, string party = "") => new(new CoeRef(device, "t", row, null), row, CoeLane.Device,
            "file", "", party, party, false, RecoveryKind.None, "", null, [], "", anchor) { Detail = detail };
        var marked = CoeCollector.MarkRelated([E(0, 1, "Path: DCIM/IMG_0042.JPG", true, "+39 1"), E(0, 2, "Shared: img_0042.jpg · to cloud", false),
            E(1, 3, "Path: IMG_0042.JPG", false), E(0, 4, "Path: DCIM", false), E(0, 5, "", false, "+39 1")]);
        Assert.Equal(new[] { CoeTie.None, CoeTie.Identifier, CoeTie.None, CoeTie.None, CoeTie.Party }, marked.Select(e => e.Tie));
        Assert.Equal("img_0042.jpg", marked[1].TieBy);     // the other phone's IMG_0042 is another camera's file
        Assert.Equal(new[] { false, true, false, false, true }, marked.Select(e => e.Highlighted));
        Assert.Equal("both records cite img_0042.jpg", string.Format(marked[1].TieFormat, marked[1].TieBy));
    }

    [Fact]
    public void Lane_cap_cuts_each_lane_but_not_hidden_events()
    {
        using var s = CaseSession.Open(_c.Report);
        var g = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600), laneCap: 2);
        Assert.True(g.Truncated);
        Assert.Equal(new[] { 1L, 2L }, g.Events.Where(e => e.Lane == CoeLane.Device && e.Kind != "netstats").Select(e => e.Ref.RowId)); // the first two in time
        Assert.Single(g.Events, e => e.Kind == "netstats");                                  // Hidden: not counted
        Assert.Equal(new[] { 1L, 2L }, g.Events.Where(e => e.Lane == CoeLane.Communications).Select(e => e.Ref.RowId)); // chat 1 and 2, the earliest
        Assert.Equal(2, g.Events.Count(e => e.Lane == CoeLane.Positions));
    }

    [Fact]
    public void Before_and_After_widen_the_period_and_the_period_is_kept()
    {
        using var s = CaseSession.Open(_c.Report);
        Assert.Equal(new CoeSegment(T0 - 60, T0 + 120), CoeCollector.Window([s], Period(T0, T0, before: 60, after: 120)));
        var g = CoeCollector.Collect([s], Period(T0 - 60, T0 + 60, before: 30, after: 30));
        Assert.Equal(new CoeSegment(T0 - 90, T0 + 90), g.Segments[0]);
        Assert.Equal(new CoeSegment(T0 - 60, T0 + 60), g.Period);
    }

    [Fact]
    public void A_record_of_a_device_not_open_throws()
    {
        using var s = CaseSession.Open(_c.Report);
        var other = new CoeFocus([new CoeAnchor(CoeAnchorKind.Record, ["1", "get_chat", "1"], "", "user")], 0, 0); // a saved COE of a device not open
        Assert.Throws<InvalidDataException>(() => CoeCollector.Collect([s], other));
    }

    [Fact]
    public void Clusters_group_by_lane_and_kind_then_split_on_gaps()
    {
        CoeEvent E(long t, string kind, CoeLane lane = CoeLane.Device) =>
            new(new CoeRef(0, "t", t, null), t, lane, kind, "", "", "", false, RecoveryKind.None, "", null, [], "", false);
        var cl = CoeClusters.Of([E(0, "a"), E(5, "a"), E(7, "b"), E(9, "a"), E(30, "a"), E(31, "b"), E(32, "a", CoeLane.Media)], 10);
        Assert.Equal(5, cl.Count);
        Assert.Equal(new long[] { 0, 5, 9 }, cl[0].Select(e => e.Epoch)); // the "b" at 7 does not split it
        Assert.Equal(new long[] { 7 }, cl[1].Select(e => e.Epoch));
        Assert.Equal(new long[] { 30 }, cl[2].Select(e => e.Epoch));     // 21 s after 9
        Assert.Equal(new long[] { 31 }, cl[3].Select(e => e.Epoch));
        Assert.Equal(CoeLane.Media, Assert.Single(cl[4]).Lane);           // same kind, other lane
    }
}
