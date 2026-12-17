using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class CrossDeviceTests : IDisposable
{
    readonly SyntheticCase _a = new(), _b = new();
    public void Dispose() { _a.Dispose(); _b.Dispose(); }

    [Theory]
    [InlineData("Messenger - Messages", "Messenger")]
    [InlineData("Facebook Messenger - Chats", "Facebook")]
    [InlineData("Wire Messenger", "Wire")]           // "Messenger" only as the first word
    [InlineData("Session Messenger", null)]
    [InlineData("Telegram Messages", "Telegram")]
    public void AppOf_takes_Messenger_only_as_the_first_word(string name, string? app) =>
        Assert.Equal(app, CrossDevice.AppOf(new ArtifactInfo { Category = "Chats", Name = name, TableName = "t", Columns = [] }));

    [Theory]
    [InlineData("+39 333 111 1111", false, "tel:+393331111111")]
    [InlineData("0039 333-111-1111", false, "tel:+393331111111")]
    [InlineData("333 111 1111", true, "tel:3331111111")]      // without its country code: as written, resolved over the set
    [InlineData("06 1234 5678", true, "tel:0612345678")]
    [InlineData("+39 06 1234 5678", false, "tel:+390612345678")]
    [InlineData("07700 900123", true, "tel:07700900123")]
    [InlineData("+44 7700 900123", false, "tel:+447700900123")]
    [InlineData("0000000001", true, "tel:0000000001")]        // zero-padded, not "00" and a country code
    [InlineData("333 111 1111", false, null)]               // national number where only international ones are read
    [InlineData("12345", true, null)]                       // too short for a phone number
    [InlineData("192.168.100.1", true, null)]               // an IP address
    [InlineData("anna@example.com", true, null)]
    [InlineData("call me", true, null)]
    public void Phone_keys_keep_the_country_code_when_written(string raw, bool national, string? expected) =>
        Assert.Equal(expected, CrossDevice.PhoneKey(raw, national));

    [Fact]
    public void Numbers_of_different_countries_ending_alike_never_meet_and_a_national_one_joins_only_a_unique_match()
    {
        string K(string v) => CrossDevice.PhoneKey(v, true)!;
        // two countries, same last 9 (and 10) digits: two numbers
        Assert.NotEqual(K("+39 333 111 1111"), K("+44 333 111 1111"));
        // a national number joins the only international number it ends with: Italian mobile, Italian landline (0 kept), UK (trunk 0 dropped)
        var one = CrossDevice.PhoneAliases([K("+39 333 111 1111"), K("333 111 1111"), K("+39 06 1234 5678"), K("06 1234 5678"),
                                            K("+44 7700 900123"), K("07700 900123"), K("393331111111")]);
        Assert.Equal(K("+39 333 111 1111"), one[K("333 111 1111")]);
        Assert.Equal(K("+39 06 1234 5678"), one[K("06 1234 5678")]);
        Assert.Equal(K("+44 7700 900123"), one[K("07700 900123")]);
        Assert.Equal(K("+39 333 111 1111"), one[K("393331111111")]);     // the same number written without "+"
        // two international numbers end with it: it stays apart
        Assert.Empty(CrossDevice.PhoneAliases([K("+39 333 111 1111"), K("+44 333 111 1111"), K("333 111 1111")]));
        // a longer leftover is no country code
        Assert.Empty(CrossDevice.PhoneAliases([K("+1234 333 111 1111"), K("3331111111")]));
        Assert.True(CrossDevice.SamePhone("333 111 1111", "+39 333 111 1111", []));
        Assert.False(CrossDevice.SamePhone("333 111 1111", "+39 333 111 1111", ["+44 333 111 1111"]));
        Assert.False(CrossDevice.SamePhone("+39 333 111 1111", "+44 333 111 1111", []));
        // "+" and 0 is no country code; with no international form, a national number without its trunk 0 joins the one with it
        Assert.Equal("tel:0612345678", K("+0612345678"));
        Assert.Equal(K("06 12 34 56 78"), CrossDevice.PhoneAliases([K("0612345678"), K("612345678")])[K("612345678")]);
        var fr = CrossDevice.PhoneAliases([K("0612345678"), K("612345678"), K("+33 6 12 34 56 78")]);
        Assert.Equal((K("+33612345678"), K("+33612345678")), (fr[K("0612345678")], fr[K("612345678")]));
    }

    [Fact]
    public void A_phone_number_shows_its_international_form_when_any_record_has_it()
    {
        Assert.Equal("+393331111111", CrossDevice.PhoneShown(["333 111 1111", "+39 333 111 1111"]));
        Assert.Equal("3331111111", CrossDevice.PhoneShown(["333 111 1111"]));
    }

    static GeoPoint P(double lat, double lon, long? epoch) => new(lat, lon, "Trips", "get_trips", 1, "", "", epoch);

    [Fact]
    public void Co_presence_keeps_pairs_close_in_space_and_time_only()
    {
        const long t = SyntheticCase.T0;
        var a = new[] { P(45.4642, 9.19, t), P(41.9028, 12.4964, t + 7200), P(45.4642, 9.19, null) };
        var b = new[]
        {
            P(45.4645, 9.1902, t + 300),   // ~35 m, 5 min: close
            P(45.4642, 9.19, t + 3600),    // same place, an hour later: outside the window
            P(45.0703, 7.6869, t),         // Turin, same time: too far
            P(41.9028, 12.4964, t + 7100), // Rome, 100 s before a's Rome point
        };
        var (hits, truncated) = CrossDevice.CoPresences([a, b], 100, TimeSpan.FromMinutes(10));
        Assert.False(truncated);
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => { Assert.Equal(0, h.A.Device); Assert.Equal(1, h.B.Device); });
        Assert.Equal(300, hits[0].Seconds);
        Assert.InRange(hits[0].Meters, 20, 50);
        Assert.Equal(100, hits[1].Seconds);
        Assert.Equal(0, hits[1].Meters, 3);

        var (one, cut) = CrossDevice.CoPresences([a, b], 100, TimeSpan.FromMinutes(10), max: 1);
        Assert.True(cut);
        Assert.Single(one);
        Assert.Empty(CrossDevice.CoPresences([a, []], 100, TimeSpan.FromHours(1)).Hits);
    }

    [Fact]
    public void Co_presence_leaves_out_positions_the_record_only_names()
    {
        const long t = SyntheticCase.T0;
        var a = new[] { P(45.4642, 9.19, t) };
        var shared = new[] { P(45.4642, 9.19, t + 60) with { Cited = true } };  // a's place, received in a chat a minute later
        Assert.Empty(CrossDevice.CoPresences([a, shared], 100, TimeSpan.FromMinutes(10)).Hits);
        Assert.Single(CrossDevice.CoPresences([a, [shared[0] with { Cited = false }]], 100, TimeSpan.FromMinutes(10)).Hits);
    }

    [Fact]
    public void Co_presences_join_into_groups_of_every_device_close_at_the_time()
    {
        const long t = SyntheticCase.T0;
        var a = new[] { P(45.4642, 9.19, t), P(41.9028, 12.4964, t + 7200) };
        var b = new[] { P(45.4645, 9.1902, t + 300), P(41.9028, 12.4964, t + 7100) };
        var c = new[] { P(45.4643, 9.1901, t + 120) };                 // near a and b in Milan, not in Rome
        var (hits, _) = CrossDevice.CoPresences([a, b, c], 100, TimeSpan.FromMinutes(10));
        var groups = CrossDevice.Groups(hits);
        Assert.Equal(2, groups.Count);
        Assert.Equal([0, 1, 2], groups[0].Devices);                   // one group of three devices, not three pairs
        Assert.Equal(3, groups[0].Points.Count);
        Assert.Equal((t, t + 300), (groups[0].From, groups[0].To));
        Assert.Equal([0, 1], groups[1].Devices);
        Assert.Equal([1, 2], groups.Select(g => g.Number));
        Assert.Equal([1], CrossDevice.Groups(hits, minDevices: 3).Select(g => g.Number));
    }

    [Fact]
    public void Investigation_case_round_trips_with_paths_relative_to_its_file()
    {
        var file = Path.Combine(_a.Root, "case" + LexisCase.Extension);
        var c = new LexisCase("Op. Test", "123/2026 RGNR", [
            new LexisDevice(_a.Report, "Phone A", LexisCase.Palette[0]),
            new LexisDevice(_b.Report, "Phone B", LexisCase.Palette[1])]);
        c.Save(file);
        Assert.Equal(2, LexisCase.FormatOf(file));
        var stored = new List<string>();
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Mode=ReadOnly;Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT path FROM devices ORDER BY ord";
            using var r = cmd.ExecuteReader();
            while (r.Read()) stored.Add(r.GetString(0));
        }
        Assert.Equal(new[] { "ALEAPP_Reports_test", Path.GetFullPath(_b.Report) }, stored); // below the case folder: relative; elsewhere: absolute

        var back = LexisCase.Load(file);
        Assert.Equal(c.Name, back.Name);
        Assert.Equal(c.Number, back.Number);
        Assert.Equal(c.Devices.Select(d => (Path.GetFullPath(d.Path), d.Label, d.Color)), back.Devices.Select(d => (d.Path, d.Label, d.Color)));

        Assert.Throws<InvalidDataException>(() => (c with { Devices = [c.Devices[0], c.Devices[1] with { Label = "phone a" }] }).Save(file));
        Assert.Equal(2, LexisCase.Load(file).Devices.Count); // the refused save left the file as it was
        (c with { Devices = [] }).Save(file);
        Assert.Empty(LexisCase.Load(file).Devices); // a case may have no device yet
        File.WriteAllText(file, """{"lexis": "something else", "format_version": 1, "devices": []}""");
        Assert.Throws<InvalidDataException>(() => LexisCase.Load(file));
    }

    [Fact]
    public void Joint_timeline_merges_devices_in_time_order_and_filters_by_device()
    {
        using var a = CaseSession.Open(_a.Report);
        using var b = CaseSession.Open(_b.Report);
        var one = Timeline.Open(a).Count;
        Assert.True(one > 0);

        var joint = Timeline.Open([a, b]);
        Assert.Equal(2 * one, joint.Count);
        var ev = joint.Fetch(0, (int)joint.Count);
        Assert.True(ev.Zip(ev.Skip(1)).All(p => p.First.Epoch <= p.Second.Epoch));
        Assert.Equal(one, ev.Count(e => e.Device == 0 && e.Session == a));
        Assert.Equal(one, ev.Count(e => e.Device == 1 && e.Session == b));

        var onlyB = Timeline.Open([a, b], devices: [1]);
        Assert.Equal(one, onlyB.Count);
        Assert.All(onlyB.Fetch(0, (int)one), e => Assert.Same(b, e.Session));
        Assert.Equal(2 * one, Timeline.Activities(a, b).Sum(x => x.Count));
    }

    [Fact]
    public void Tags_of_two_devices_with_the_same_tables_do_not_mix()
    {
        using var a = CaseSession.Open(_a.Report);
        using var b = CaseSession.Open(_b.Report);
        a.Tags.Set("get_chat", 2, "Evidence");
        Assert.Equal("Evidence", a.Tags.ForTable("get_chat")[2].Tag);
        Assert.Empty(b.Tags.ForTable("get_chat"));
        Assert.Empty(b.Tags.All());
    }

    [Fact]
    public void Common_contacts_match_numbers_written_differently_on_each_device()
    {
        using var a = CaseSession.Open(_a.Report);
        using var b = CaseSession.Open(_b.Report);
        var common = CrossDevice.CommonContacts([a, b]);

        // each device holds "333 111 1111" in its contacts and +39 333 111 1111 in its chat, +39 333 222 2222 only in its
        // chat (a number not in the contacts), and +39 333 333 3333 twice in its contacts ("+39 333 333 3333", "3333333333") and once in its chat
        Assert.Equal(["+393331111111", "+393332222222", "+393333333333"], common.Select(c => c.Key));
        Assert.All(common, c => { Assert.Equal("phone", c.Kind); Assert.Equal(2, c.Devices); });
        Assert.Equal(["get_chat", "get_chat", "get_contacts", "get_contacts"], common[0].Sources.Select(s => s.Artifact.TableName).Order());
        Assert.Equal(["get_chat", "get_chat"], common[1].Sources.Select(s => s.Artifact.TableName));
        Assert.Equal(["", "Dup One", "Dup Two"], common[2].Sources.Where(s => s.Device == 0).Select(s => s.Name).Order());
        Assert.Equal(6, common[2].Sources.Count);

        Assert.Empty(CrossDevice.CommonContacts([a])); // one device: nothing is common
    }

    [Fact]
    public void Common_contacts_are_kept_in_a_format_2_case_until_a_report_changes()
    {
        var file = Path.Combine(_a.Root, "case" + LexisCase.Extension);
        new LexisCase("Op. Test", "", [new LexisDevice(_a.Report, "A", LexisCase.Palette[0]), new LexisDevice(_b.Report, "B", LexisCase.Palette[1])]).Save(file);
        IReadOnlyList<CommonContact> common;
        using (var a = CaseSession.Open(_a.Report))
        using (var b = CaseSession.Open(_b.Report))
        {
            common = CrossDevice.CommonContacts([a, b]);
            Assert.Null(CommonContactStore.Load(file, [a, b]));          // nothing kept yet
            CommonContactStore.Save(file, [a, b], common);
            var back = CommonContactStore.Load(file, [a, b])!;
            Assert.Equal(common.Select(c => (c.Key, c.Kind)), back.Select(c => (c.Key, c.Kind)));
            Assert.Equal(common.SelectMany(c => c.Sources).Select(s => (s.Device, s.Artifact.TableName, s.RowId, s.Field, s.Value, s.Name)),
                back.SelectMany(c => c.Sources).Select(s => (s.Device, s.Artifact.TableName, s.RowId, s.Field, s.Value, s.Name)));
            Assert.Null(CommonContactStore.Load(file, [b, a]));          // made on other reports (order counts: devices are indexes)
            Assert.Equal(2, LexisCase.Load(file).Devices.Count);         // the case's own tables untouched
        }
        using (var a = CaseSession.Open(_a.Report))
        using (var b = CaseSession.Open(_b.Report))
        {
            File.SetLastWriteTimeUtc(a.DbPath, File.GetLastWriteTimeUtc(a.DbPath).AddMinutes(1));
            Assert.Null(CommonContactStore.Load(file, [a, b]));          // a report changed: compare again
        }

        var v1 = Path.Combine(_b.Root, "v1" + LexisCase.Extension);
        File.WriteAllText(v1, """{"lexis": "case", "format_version": 1, "devices": []}""");
        using (var a = CaseSession.Open(_a.Report))
        using (var b = CaseSession.Open(_b.Report))
            CommonContactStore.Save(v1, [a, b], common);
        Assert.Equal(1, LexisCase.FormatOf(v1));                         // a format 1 case is not converted behind the examiner
    }

    /// <summary>Adds an artifact of text columns to a synthetic report: manifest entry and LAVA table.</summary>
    static void AddArtifact(SyntheticCase c, string category, string table, string name, string[] cols, params string[][] rows)
    {
        var path = Path.Combine(c.Report, "_lava_data.lava");
        var m = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        string Sql(string col) => col.ToLowerInvariant().Replace(' ', '_');
        var map = new System.Text.Json.Nodes.JsonObject();
        foreach (var col in cols) map[Sql(col)] = col;
        var arts = m["artifacts"]!.AsObject();
        if (!arts.ContainsKey(category)) arts[category] = new System.Text.Json.Nodes.JsonArray();
        arts[category]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
        {
            ["artifact_key"] = table, ["name"] = name, ["tablename"] = table, ["module"] = "test", ["column_map"] = map,
            ["record_count"] = rows.Length, ["object_columns"] = new System.Text.Json.Nodes.JsonArray(),
        });
        File.WriteAllText(path, m.ToJsonString());
        using var con = new SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec($"CREATE TABLE \"{table}\" ({string.Join(", ", cols.Select(x => $"\"{Sql(x)}\" TEXT"))})");
        foreach (var row in rows)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"INSERT INTO \"{table}\" VALUES ({string.Join(", ", row.Select((_, i) => $"$p{i}"))})";
            for (var i = 0; i < row.Length; i++) cmd.Parameters.AddWithValue($"$p{i}", row[i]);
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public void A_WhatsApp_LID_is_the_contact_its_jid_map_names()
    {
        string digits = "1" + new string('0', 13) + "9", lid = digits + "@lid", jid = "39333" + new string('4', 7) + "@s.whatsapp.net"; // synthetic
        string[] receipts = ["Recipient JID", "Chat JID"];
        AddArtifact(_a, "WhatsApp", "get_whatsapp_lid_map", "WhatsApp - LID Map", ["LID JID", "Phone JID", "WhatsApp Name"], [lid, jid, "Zed"]);
        AddArtifact(_a, "WhatsApp", "get_whatsapp_message_receipts", "WhatsApp - Message Receipts", receipts, [lid, lid]);
        AddArtifact(_b, "WhatsApp", "get_whatsapp_message_receipts", "WhatsApp - Message Receipts", receipts, [jid, jid]);
        using var a = CaseSession.Open(_a.Report);
        using var b = CaseSession.Open(_b.Report);
        using (var con = a.OpenDb())
            Assert.Equal("tel:+39333" + new string('4', 7), CrossDevice.LidPhones(a, con)["whatsapp-lid:" + digits]);
        using (var con = b.OpenDb())
            Assert.Empty(CrossDevice.LidPhones(b, con));   // no LID Map: nothing to resolve

        var common = CrossDevice.CommonContacts([a, b]);
        var zed = Assert.Single(common, c => c.Sources.Any(s => s.Value == lid));
        Assert.Equal("phone", zed.Kind);
        Assert.Equal(2, zed.Devices);
        Assert.Contains(zed.Sources, s => s.Device == 1 && s.Value == jid);
        Assert.DoesNotContain(common, c => c.Kind == "WhatsApp LID");
    }

    [Fact]
    public void An_iOS_WhatsApp_LID_sender_is_named_by_the_phone_LID_sqlite_links_it_to()
    {
        string digits = "2" + new string('0', 12) + "9", lid = digits + "@lid", phone = "39333" + new string('5', 7); // synthetic
        AddArtifact(_a, "WhatsApp", "whatsapp_lid_phone_numbers", "WhatsApp - LID Phone Numbers",
            ["LID", "Phone Number", "LID Display Name", "Address Book Name"], [digits, phone, "", "Zed"], ["999", "", "", "Nobody"]);
        using (var w = new SqliteConnection($"Data Source={Path.Combine(_a.Report, "_lava_artifacts.db")};Pooling=False"))
        {
            w.Open();
            w.Exec($"CREATE TABLE msgs (chat_id TEXT, message TEXT, sender_id TEXT, direction TEXT); INSERT INTO msgs VALUES " +
                   $"('{lid}', 'a', '{lid}', 'Incoming'), ('{lid}', 'b', '', 'Outgoing'), ('x@lid', 'c', '777@lid', 'Incoming')");
        }
        using var s = CaseSession.Open(_a.Report);
        using var con = s.OpenDb();
        Assert.Equal($"tel:+{phone}", CrossDevice.LidPhones(s, con)["whatsapp-lid:" + digits]);
        var art = new ArtifactInfo
        {
            Category = "WhatsApp", Name = "WhatsApp - Messages", TableName = "msgs", RecordCount = 3,
            Columns = [.. new[] { "Chat ID", "Message", "Sender ID", "Direction" }.Select(c => new ColumnInfo(c.ToLowerInvariant().Replace(' ', '_'), c, null))],
            Conversation = new ConversationView("chat_id", null, "message", "direction", "Outgoing", null, "sender_id", null, null, []),
        };
        var chats = ConversationBuilder.Build(con, s, art, 100).Conversations;
        var zed = Assert.Single(chats.Single(c => c.Key == lid).Participants, p => !p.IsOwner);
        Assert.Equal(("Zed", lid, $"{phone}@s.whatsapp.net"), (zed.Name, zed.Id, zed.Phone));
        Assert.Equal($"{phone}@s.whatsapp.net", zed.LookupId);   // contacts are looked up by the linked phone
        var unlinked = Assert.Single(chats.Single(c => c.Key == "x@lid").Participants, p => !p.IsOwner);
        Assert.Equal(("777@lid", ""), (unlinked.Name, unlinked.Phone));   // no link: shown as stored
    }

    [Theory]
    [InlineData("393331234567@s.whatsapp.net", false, false, null, "tel:+393331234567", "phone")]       // JID = the account's number
    [InlineData("393331234567:12@s.whatsapp.net", false, false, null, "tel:+393331234567", "phone")]    // device suffix dropped
    [InlineData("123456789012345@lid", false, false, null, "whatsapp-lid:123456789012345", "WhatsApp LID")]
    [InlineData("393331234567-1600000000@g.us", false, false, null, "whatsapp-group:393331234567-1600000000@g.us", "WhatsApp group")]
    [InlineData("Some.One@Example.org", false, false, null, "some.one@example.org", "e-mail")]
    [InlineData("333 123 4567", true, false, null, "tel:3331234567", "phone")]
    [InlineData("987654321", false, true, "Telegram", "telegram:987654321", "Telegram ID")]
    [InlineData("@Some_User", false, true, "Telegram", "telegram:@some_user", "Telegram username")]
    [InlineData("some_user", false, true, "Instagram", "instagram:@some_user", "Instagram username")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", false, true, "Signal", "signal:0f8fad5b-d9cb-469f-a165-70867728950e", "Signal ID")]
    public void Identifiers_are_keyed_by_what_they_name(string v, bool phoneCol, bool appCol, string? app, string key, string kind) =>
        Assert.Equal((key, kind), CrossDevice.Identify(v, phoneCol, appCol, app, true));

    [Theory]
    [InlineData("333 123 4567", false, false, "WhatsApp")] // a national number outside a phone column says nothing
    [InlineData("42", false, true, "Telegram")]            // short numbers are row ids
    [InlineData("Some One", false, true, "Telegram")]      // a display name, not a username
    [InlineData("some_user", false, false, "Telegram")]    // a username outside an account column
    [InlineData("some_user", false, true, null)]           // no app: an ID means nothing
    public void Values_that_name_no_account_are_left_out(string v, bool phoneCol, bool appCol, string? app) =>
        Assert.Null(CrossDevice.Identify(v, phoneCol, appCol, app, true));
}
