using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class CoeReviewTests : IDisposable
{
    readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("coereview");
    public void Dispose() { SqliteConnection.ClearAllPools(); try { _dir.Delete(true); } catch (IOException) { } }

    static CoeEvent Ev(int device, string table, long row, long t, CoeLane lane, string kind, string party = "", bool anchor = false,
        RecoveryKind rec = RecoveryKind.None, string label = "")
        => new(new CoeRef(device, table, row, "ts"), t, lane, kind, label == "" ? kind : label, party, party, false, rec, "", null, [], "", anchor);

    static CoeGraph G(params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "p", "user")], 0, 0), [0, 1], [new CoeSegment(0, 100000)],
            ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false);

    static readonly CoeEvent Chat = Ev(0, "get_chat", 7, 10, CoeLane.Communications, "messages", "Mario Rossi", label: "ci vediamo alle 8");
    static readonly CoeEvent Call = Ev(1, "get_calls", 3, 70, CoeLane.Communications, "calls", "Mario Rossi", rec: RecoveryKind.Deleted);
    static readonly CoeEvent Wifi = Ev(0, "wifi", 4, 30, CoeLane.Device, "wifi");

    static CoeSent Sent(CoeLayout? layout = null, params CoeEvent[] ev) =>
        CoeReview.Serialize(G(ev), [new CoeLink(Chat.Ref, Call.Ref, CoeLinkKind.SameParty, "R1", "same party", 60, null)],
            layout ?? new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc);

    [Fact]
    public void A_question_on_the_minutes_around_an_event_sends_only_the_events_of_that_window()
    {
        var sent = CoeReview.Serialize(G(Chat, Call, Wifi), [new CoeLink(Chat.Ref, Call.Ref, CoeLinkKind.SameParty, "R1", "same party", 60, null)],
            new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc, full: true, window: new CoeSegment(0, 40));
        Assert.Equal(["get_chat#7", "wifi#4"], sent.Keys.Keys.Select(k => k.Trim('[', ']')).Order().ToArray());
        Assert.DoesNotContain("[d1.get_calls#3]", sent.Text);   // the call is outside, and the link to it with it
        foreach (var q in new[] { AiText.CoeAround("[get_chat#7]", 30), AiText.CoeOrigin("[get_chat#7]"), AiText.CoeTies("[get_chat#7]") })
            Assert.Contains("[get_chat#7]", q);
        Assert.Contains("30 minutes", AiText.CoeAround("[get_chat#7]", 30));
    }

    [Fact]
    public void The_use_at_the_anchor_time_is_in_the_header_of_every_part()
    {
        var g = G(Chat, Call, Wifi) with { Period = new CoeSegment(50, 50), UsageSources = [["Biome - In Focus"], []] };
        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc).Text;
        Assert.Contains("USE AT THE ANCHOR TIME", text);
        Assert.Contains("- Phone A: passive only: received, nothing the user did · by 1970-01-01 00:00:10 [get_chat#7] messages", text);
        Assert.Contains("- Phone B: passive only", text);
        Assert.True(text.IndexOf("USE AT THE ANCHOR TIME", StringComparison.Ordinal) < text.IndexOf("EVENTS (", StringComparison.Ordinal));
        Assert.All(CoeReview.Parts(text, 400), p => Assert.Contains("USE AT THE ANCHOR TIME", p));
        Assert.DoesNotContain("USE AT THE ANCHOR TIME", Sent(null, Chat, Call, Wifi).Text);   // no period, no answer
        // the span a record states is written in its line
        Assert.Contains("Mario Rossi · until 1970-01-01 00:01:52 (42 s)", Sent(null, Call with { End = 112 }).Text);
    }

    [Fact]
    public void Serialization_has_a_key_per_event_and_the_pseudonymizer_masks_names_but_not_keys()
    {
        var sent = Sent(null, Chat, Call, Wifi);
        Assert.Equal(Chat.Ref, sent.Keys["[get_chat#7]"]);
        Assert.Equal(Call.Ref, sent.Keys["[d1.get_calls#3]"]);
        Assert.Contains("[get_chat#7] → [d1.get_calls#3] · R1 · same party", sent.Text);
        Assert.Contains("Deleted", sent.Text);
        Assert.Contains("ci vediamo alle 8", sent.Text);
        Assert.Contains("Phone B", sent.Text);

        var mask = new Pseudonymizer(new AiStore(Path.Combine(_dir.FullName, "_reader_ai.db")), ["Mario Rossi"], [], []);
        var masked = mask.Mask(sent.Text);
        Assert.DoesNotContain("Mario Rossi", masked);
        Assert.Contains("PERSON_1", masked);
        Assert.Contains("[get_chat#7]", masked);
        Assert.Contains("[d1.get_calls#3]", masked);
        Assert.Equal(sent.Text, mask.Restore(masked));
        // the citations of an answer are read back by the existing check, the prefixed key too
        Assert.Equal(new[] { "[get_chat#7]", "[d1.get_calls#3]" }, AiText.Check("a [get_chat#7] b d1.get_calls#3", sent.Keys.Keys.ToHashSet()).Known);
    }

    [Fact]
    public void A_call_says_its_direction_and_one_with_no_direction_column_is_never_written_received()
    {
        var unknown = Ev(1, "get_calls", 4, 80, CoeLane.Communications, "calls", "Luca Bianchi") with { DirectionUnknown = true };
        var text = Sent(null, Chat, Call, unknown).Text;
        Assert.Contains("incoming call from Mario Rossi", text);
        Assert.Contains("with (direction not recorded) Luca Bianchi", text);
        Assert.DoesNotContain("received from Luca Bianchi", text);
        Assert.Contains("received from Mario Rossi", text);   // the chat message
    }

    [Fact]
    public void A_time_the_text_sent_or_the_question_writes_is_copied_not_claimed()
    {
        // invented values; the shapes are those a real model's answers were marked for (Task 181)
        var sent = new CoeSent(string.Join("\n",
                "Window read: 1970-01-01 00:00:00 - 1970-01-01 23:59:59",
                "S1 · E1 call · 1970-01-01 10:00:00 - 1970-01-01 10:20:00",
                "[calls#1] 1970-01-01 10:00:00 outgoing call · duration 00:00:21 · until 10:00:21 · backup last message 1971-03-02 07:30:44",
                "[clock#2] 1970-01-01 10:05:00 clock gap · received 10:05:09 (UTC+02:00)",
                "- Device A: in use · by [calls#1]; [clock#2] 16:40:00"),
            new Dictionary<string, CoeRef> { ["[calls#1]"] = new(0, "calls", 1, null), ["[clock#2]"] = new(0, "clock", 2, null) },
            new HashSet<(CoeLane, string)>(), new HashSet<CoeRef>(), 0)
        {
            Times = new Dictionary<string, DateTime> { ["[calls#1]"] = new(1970, 1, 1, 10, 0, 0), ["[clock#2]"] = new(1970, 1, 1, 10, 5, 0) },
        };
        var answer = string.Join("\n",
            "- In the window 1970-01-01 00:00:00 - 23:59:59 one call, of 00:00:21, until 10:00:21 [calls#1]",
            "- Its backup holds a last message of 1971-03-02 07:30:44 [calls#1]",
            "- The clock gap was received at 10:05:09 (UTC+02:00) [clock#2]",
            "- Between 12:00 and 15:00 nothing [calls#1]",
            "- At 18:00 a call [calls#1]",
            "- At 10:00:21 a clock gap [clock#2]",
            "- On 1970-01-03 a call [calls#1]",
            "- The call at 16:40 [calls#1]",
            "- Received (utc-05:00) [clock#2]");
        Assert.Equal(["- Between 12:00 and 15:00 nothing [calls#1]", "- At 18:00 a call [calls#1]", "- At 10:00:21 a clock gap [clock#2]",
            "- On 1970-01-03 a call [calls#1]", "- The call at 16:40 [calls#1]"], CoeReview.WrongTimes(answer, sent));
        Assert.Equal(["- At 18:00 a call [calls#1]", "- At 10:00:21 a clock gap [clock#2]", "- On 1970-01-03 a call [calls#1]",
            "- The call at 16:40 [calls#1]"],
            CoeReview.WrongTimes(answer, sent, "Who called between 12:00:00 and 15:00?"));
    }

    [Fact]
    public void A_line_whose_time_or_date_no_record_it_cites_holds_is_found_and_marked()
    {
        var sent = Sent(null, Chat, Call);   // 1970-01-01 00:00:10 and 00:01:10 UTC
        var answer = string.Join("\n",
            "Chronology:",
            "- At 00:00 Mario wrote [get_chat#7]",
            "- At 03:00 Mario called [d1.get_calls#3]",
            "- Between 00:00 and 00:01 two contacts [get_chat#7] [d1.get_calls#3]",
            "- On 1970-01-02 Mario wrote [get_chat#7]",
            "- On 01/01/1970 Mario wrote [get_chat#7]",
            "- He wrote \"see you at 08:30\" [get_chat#7]",
            "- At 05:00 something");
        Assert.Equal(["- At 03:00 Mario called [d1.get_calls#3]", "- On 1970-01-02 Mario wrote [get_chat#7]"], CoeReview.WrongTimes(answer, sent));
        var marked = CoeReview.MarkTimes(answer, sent);
        Assert.Contains(CoeReview.WrongTime + "- At 03:00", marked);
        Assert.Contains("\n- At 00:00 Mario wrote", marked);
        Assert.Contains("have no record key:\n- At 05:00 something", AiText.CiteAgain("Q", answer, ["- At 05:00 something"], CoeReview.WrongTimes(answer, sent)));
        Assert.Contains("none of the records they cite holds", AiText.CiteAgain("Q", answer, [], CoeReview.WrongTimes(answer, sent)));
    }

    [Fact]
    public void Hidden_events_are_left_out_and_counted_while_the_anchor_stays()
    {
        var anchorWifi = Ev(0, "wifi", 5, 40, CoeLane.Device, "wifi", anchor: true);
        var sent = Sent(new CoeLayout(Tiers: new Dictionary<string, CoeTier> { ["wifi"] = CoeTier.Hidden }), Chat, Wifi, anchorWifi);
        Assert.Equal(1, sent.Left);
        Assert.False(sent.Keys.ContainsKey("[wifi#4]"));
        Assert.True(sent.Keys.ContainsKey("[wifi#5]"));
        Assert.Contains("★ ANCHOR", sent.Text);
        Assert.Contains("1 technical events", sent.Text);
        Assert.DoesNotContain("R1", sent.Text);   // the link's other end (the call) is not in the COE
    }

    const string Valid = """
        {"highlight":[{"key":"[get_chat#7]","reason":"first contact"}],
         "hideKinds":[{"lane":"Device","kind":"wifi","reason":"noise"}],
         "hide":[{"key":"wifi#4","reason":"scan"}],
         "links":[{"from":"[get_chat#7]","to":"[d1.get_calls#3]","reason":"the call follows the message"}]}
        """;

    [Fact]
    public void A_valid_JSON_gives_the_proposal_with_its_items_in_order()
    {
        var p = CoeReview.Parse(Valid, Sent(null, Chat, Call, Wifi));
        Assert.Equal(4, p.Items.Count);
        Assert.Equal(Chat.Ref, p.Highlight![0].Ref);
        Assert.Equal((CoeLane.Device, "wifi"), (p.HideKinds![0].Lane, p.HideKinds[0].Kind));
        Assert.Equal(Wifi.Ref, p.Hide![0].Ref);   // a key without brackets is read as the key
        Assert.Equal((Chat.Ref, Call.Ref), (p.Links![0].From, p.Links[0].To));
    }

    [Theory]
    [InlineData("""{"hide":[],"order":["Device"]}""", "order")]
    [InlineData("""{"hide":[{"key":"[wifi#4]","reason":"scan","weight":2}]}""", "weight")]
    [InlineData("""[1,2]""", "")]
    public void A_JSON_outside_the_schema_is_discarded_with_the_reason(string json, string named)
    {
        var e = Assert.Throws<FormatException>(() => CoeReview.Parse(json, Sent(null, Chat, Call, Wifi)));
        Assert.Contains(named, e.Message);
    }

    [Theory]
    [InlineData("""{"hide":[{"key":"[wifi#99]","reason":"scan"}]}""", "[wifi#99]")]
    [InlineData("""{"hide":[{"key":"[wifi#4]","reason":" "}]}""", "reason")]
    [InlineData("""{"hideKinds":[{"lane":"Device","kind":"bluetooth","reason":"x"}]}""", "bluetooth")]
    [InlineData("""{"links":[{"from":"[wifi#4]","to":"wifi#4","reason":"x"}]}""", "itself")]
    public void A_wrong_entry_is_dropped_alone_with_the_reason(string json, string named)
    {
        var p = CoeReview.Parse(json, Sent(null, Chat, Call, Wifi));
        Assert.Empty(p.Items);
        Assert.Contains(named, Assert.Single(p.Dropped));
    }

    [Fact]
    public void One_wrong_key_drops_only_its_entry()
    {
        var p = CoeReview.Parse("""{"highlight":[{"key":"[get_chat#7]","reason":"first"},{"key":"[get_chat#99]","reason":"x"}]}""",
            Sent(null, Chat, Call, Wifi));
        Assert.Equal(Chat.Ref, Assert.Single(p.Highlight!).Ref);
        Assert.Contains("[get_chat#99]", Assert.Single(p.Dropped));
    }

    [Fact]
    public void Episodes_focus_and_data_checks_cite_records_sent_and_LEXIS_checks_them()
    {
        var same = Ev(0, "get_chat", 8, 10, CoeLane.Communications, "messages", "Mario Rossi");
        var p = CoeReview.Parse("""
            {"episodes":[{"title":"The meeting","keys":["[get_chat#7]","[d1.get_calls#3]"],"reason":"they agree and call"},
                         {"title":"Alone","keys":["[get_chat#7]","get_chat#7"],"reason":"x"}],
             "focus":[{"key":"[d1.get_calls#3]","reason":"the other party"},{"key":"[wifi#4]","reason":"x"}],
             "checks":[{"kind":"times_disagree","keys":["[get_chat#7]","[d1.get_calls#3]"],"reason":"one appointment, two times"},
                       {"kind":"timesDisagree","keys":["[get_chat#7]","[get_chat#8]"],"reason":"x"},
                       {"kind":"unconfirmed","keys":["[get_chat#7]"],"reason":"no screen use"},
                       {"kind":"guess","keys":["[get_chat#7]"],"reason":"x"}]}
            """, Sent(null, Chat, Call, Wifi, same));
        Assert.Equal(("The meeting", 2), (Assert.Single(p.Episodes!).Title, p.Episodes![0].Refs.Count));
        // a communication's focus is its party; another event (Task 50 B: a position that matters) only opens its group in the Graph
        Assert.Equal([("Mario Rossi", Call.Ref), ("", Wifi.Ref)], p.Focus!.Select(f => (f.Party, f.Ref)));
        Assert.Equal(new[] { CoeCheckKind.TimesDisagree, CoeCheckKind.Unconfirmed }, p.Checks!.Select(c => c.Kind));
        Assert.Equal(3, p.Dropped.Count);   // one record twice, the same time, a kind not a check
        Assert.Equal(5, p.Items.Count);

        var doc = New(out _);
        doc.Propose(p, "AI review: proposal", null, 1, "ai.db");
        Assert.True(doc.Approve(new HashSet<int> { 0, 1, 4 }));   // the episode, the focus on the call, the unconfirmed event
        Assert.Equal("The meeting", Assert.Single(doc.Layout.Episodes!).Title);
        Assert.Equal("Mario Rossi", Assert.Single(doc.Layout.Focus!).Party);
        Assert.Equal(CoeCheckKind.Unconfirmed, Assert.Single(doc.Layout.Checks!).Kind);
    }

    [Fact]
    public void P6_a_lane_order_names_the_four_lanes_once_and_an_approval_sets_it()
    {
        var p = CoeReview.Parse("""
            {"highlight":[{"key":"[get_chat#7]","reason":"x"}],
             "laneOrder":{"lanes":["communications","Positions","Device","Media"],"reason":"the messages tell it"}}
            """, Sent(null, Chat, Call, Wifi));
        Assert.Equal(new[] { CoeLane.Communications, CoeLane.Positions, CoeLane.Device, CoeLane.Media }, p.LaneOrder!.Lanes);
        Assert.Equal(2, p.Items.Count);
        foreach (var bad in new[] { """["Device","Media"]""", """["Device","Device","Media","Positions"]""", """["Device","Media","Positions","Calls"]""" })
        {
            var q = CoeReview.Parse("{\"laneOrder\":{\"lanes\":" + bad + ",\"reason\":\"x\"}}", Sent(null, Chat));
            Assert.Null(q.LaneOrder);
            Assert.Single(q.Dropped);
        }
        var doc = New(out _);
        Assert.Equal(CoeLayout.DefaultLanes, doc.Layout.LaneOrder);
        doc.Propose(p, "AI review: proposal", null, 1, "ai.db");
        var proposal = doc.Current.Id;
        Assert.True(doc.Approve(new HashSet<int> { 0 }));   // the highlight only: the order stays
        Assert.Equal(CoeLayout.DefaultLanes, doc.Layout.LaneOrder);
        doc.Open(proposal);
        Assert.True(doc.Approve(new HashSet<int> { 1 }));
        Assert.Equal(p.LaneOrder.Lanes, doc.Layout.LaneOrder);
        Assert.Contains(doc.Compare(doc.Versions[0].Id, r => r.ToString()), l => l.Contains("Communications, Positions, Device, Media"));
    }

    [Fact]
    public void The_anchor_cannot_be_hidden()
    {
        var anchor = Ev(0, "get_chat", 9, 20, CoeLane.Communications, "messages", anchor: true);
        var p = CoeReview.Parse("""{"hide":[{"key":"[get_chat#9]","reason":"x"}]}""", Sent(null, Chat, anchor));
        Assert.Empty(p.Items);
        Assert.Contains("anchor", Assert.Single(p.Dropped));
    }

    [Fact]
    public void Split_takes_the_account_and_the_JSON_after_REORGANIZATION()
    {
        var (text, json) = CoeReview.Split("Account:\n- a message [get_chat#7]\n\nREORGANIZATION\n```json\n{\"hide\":[]}\n```\n");
        Assert.Equal("Account:\n- a message [get_chat#7]", text);
        Assert.Equal("{\"hide\":[]}", json);
        Assert.Null(CoeReview.Split("Account only [get_chat#7]").Json);
    }

    CoeDocument New(out CoeStore store)
    {
        store = new CoeStore(Path.Combine(_dir.FullName, "_reader_coe.db"));
        var (coe, _) = store.CreateCoe("T", ["0", "1"], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "p", "user")], 0, 0), "UTC");
        return new CoeDocument(store, coe);
    }

    static CoeProposal Proposal() => new(
        Highlight: [new CoeProposedRecord(Chat.Ref, "first contact")],
        HideKinds: [new CoeProposedKind(CoeLane.Device, "wifi", "noise")],
        Hide: [new CoeProposedRecord(Wifi.Ref, "scan")],
        Links: [new CoeProposedLink(Chat.Ref, Call.Ref, "the call follows")]);

    [Fact]
    public void A_proposal_is_an_ai_version_child_of_the_current_with_the_result_referenced()
    {
        var doc = New(out _);
        var v1 = doc.Current.Id;
        doc.Propose(Proposal(), "AI review: proposal", null, 42, "ai.db");
        Assert.Equal(("ai", true, (long?)v1, (long?)42, "ai.db"), (doc.Current.Origin, doc.Current.IsProposal, doc.Current.ParentId, doc.Current.AiResultId, doc.Current.AiDb));
        Assert.Equal(4, doc.Layout.Proposal!.Items.Count);
        Assert.Empty(doc.Exclusions);   // nothing applied before the approval
        Assert.Null(doc.Layout.Highlighted);
    }

    [Fact]
    public void A_review_without_a_proposal_is_an_ai_version_that_cannot_be_approved()
    {
        var doc = New(out _);
        doc.Propose(null, "AI review: no proposal", null, 7, "ai.db");
        Assert.Equal(("ai", false, (long?)7), (doc.Current.Origin, doc.Current.IsProposal, doc.Current.AiResultId));
        Assert.Null(doc.Layout.Proposal);
        doc.Propose(new CoeProposal(Hide: []), "AI review: no proposal", null, 8, "ai.db");
        Assert.False(doc.Current.IsProposal);
        Assert.Throws<InvalidOperationException>(() => doc.Approve(null));
    }

    [Fact]
    public void Partial_approval_applies_only_the_chosen_items_and_v1_is_intact()
    {
        var doc = New(out var store);
        var v1 = doc.Versions[0];
        doc.Propose(Proposal(), "AI review: proposal", null, 42, "ai.db");
        var proposal = doc.Current.Id;
        Assert.True(doc.Approve(new HashSet<int> { 2 }));   // only "hide wifi#4"
        Assert.Equal(("user", false, (long?)proposal), (doc.Current.Origin, doc.Current.IsProposal, doc.Current.ParentId));
        Assert.Contains("v2", doc.Current.Change);
        Assert.Contains("1 of 4", doc.Current.Change);
        Assert.Equal(new[] { new CoeExclusion(0, "wifi", 4, "Approved: AI – scan") }, doc.Exclusions);
        Assert.Null(doc.Layout.Proposal);
        Assert.Null(doc.Layout.Tiers);
        Assert.Null(doc.Layout.Highlighted);
        Assert.Null(doc.Layout.AiLinks);

        doc.Open(proposal);
        Assert.True(doc.Approve(null));   // all of it, a branch beside the partial one
        Assert.Equal(CoeTier.Hidden, doc.Layout.TierOf(CoeLane.Device, "wifi"));
        Assert.True(doc.Layout.Marks(Chat.Ref));
        Assert.Equal("the call follows", Assert.Single(doc.Layout.AiLinks!).Reason);
        Assert.Single(doc.Exclusions);
        Assert.Equal(new[] { "v1", "v2", "v3a", "v3b" }, doc.Tree.Select(n => n.Name));

        var again = store.Versions(doc.CoeId)[0];
        Assert.Equal((v1.LayoutJson, v1.Origin, v1.Change), (again.LayoutJson, again.Origin, again.Change));
        Assert.Empty(store.Exclusions(v1.Id));
    }

    [Fact]
    public void Approve_needs_a_proposal_and_at_least_one_item()
    {
        var doc = New(out _);
        Assert.Throws<InvalidOperationException>(() => doc.Approve(null));
        doc.Propose(Proposal(), "AI review: proposal", null, 42, "ai.db");
        Assert.Throws<ArgumentException>(() => doc.Approve(new HashSet<int>()));
        Assert.Equal(2, doc.Versions.Count);
    }

    [Fact]
    public void A_change_made_on_a_proposal_does_not_carry_it()
    {
        var doc = New(out _);
        doc.Propose(Proposal(), "AI review: proposal", null, 42, "ai.db");
        Assert.True(doc.SetWindow(600, 600));
        Assert.Equal(("user", false), (doc.Current.Origin, doc.Current.IsProposal));
        Assert.Null(doc.Layout.Proposal);
    }

    // ---- P7: AI request and Compare (docs/superpowers/plans/2026-11-10-coe-p7-ai-request-compare.md) ----

    [Fact]
    public void A_request_prompt_carries_the_request_before_and_after_the_events_and_the_task_keeps_it()
    {
        var sent = Sent(null, Chat, Call, Wifi);
        var p = AiText.CoeRequest(sent.Text, "highlight what was deleted", "English");
        Assert.Equal(2, p.Split("highlight what was deleted").Length - 1);
        Assert.Contains(CoeReview.Marker, p);
        Assert.Contains("[get_chat#7]", p);
        var task = AiText.CoeReviewTask(p);
        Assert.Contains("highlight what was deleted", task);
        Assert.DoesNotContain("[get_chat#7]", task);
    }

    [Fact]
    public void Three_requests_leave_v1_identical_and_keep_their_request()
    {
        var doc = New(out var store);
        var v1 = doc.Versions[0];
        doc.Propose(Proposal(), "AI request on v1: 4 proposals", "highlight what was deleted", 1, "ai.db");
        doc.Open(v1.Id);
        doc.Propose(null, "AI request on v1: nothing to reorganize", "group by place", 2, "ai.db");
        doc.Open(v1.Id);
        doc.Propose(new CoeProposal(Hide: [new CoeProposedRecord(Wifi.Ref, "scan")]), "AI request on v1: 1 proposals", "hide the scans", 3, "ai.db");
        Assert.True(doc.Approve(null));
        var all = store.Versions(doc.CoeId);
        var ai = all.Where(v => v.Origin == "ai").ToList();
        Assert.Equal(new[] { "highlight what was deleted", "group by place", "hide the scans" }, ai.Select(v => v.Request));
        Assert.All(ai, v => Assert.Equal(v1.Id, v.ParentId));
        Assert.Equal((v1.LayoutJson, v1.Origin, v1.Change, v1.Zone, v1.Request, v1.IsProposal),
            (all[0].LayoutJson, all[0].Origin, all[0].Change, all[0].Zone, all[0].Request, all[0].IsProposal));
        Assert.Empty(store.Exclusions(v1.Id));
    }

    static string L(CoeRef r) => $"{r.TableName}#{r.RowId}";

    [Fact]
    public void Compare_lists_what_changes_from_the_version_shown_to_the_other_and_back()
    {
        var doc = New(out _);
        var v1 = doc.Current.Id;
        Assert.Empty(doc.Compare(v1, L));
        var seq = CoeRuleSet.Default.SequenceSeconds;
        doc.SetWindow(600, 1200);
        doc.SetZone("W. Europe Standard Time");
        doc.SetTier(CoeLane.Positions, "other", CoeTier.Hidden);
        doc.SetRules(CoeRuleSet.Default with { SequenceSeconds = seq + 1 });
        doc.Exclude(Call.Ref, "call", "not relevant");
        doc.Highlight(Chat.Ref, "chat");
        var marked = doc.Current.Id;
        doc.Propose(new CoeProposal(Links: [new CoeProposedLink(Chat.Ref, Call.Ref, "the call follows")]), "AI review: proposal", null, 9, "ai.db");
        var proposal = doc.Current.Id;
        doc.Approve(null);
        var last = doc.Current.Id;
        doc.Open(v1);
        Assert.Equal(new[]
        {
            "Before 0 → 10 min, after 0 → 20 min", "Time zone UTC → W. Europe Standard Time", "Type Other (Positions): Primary → Hidden",
            $"Rules: Unlock, app, message: window (s) {seq} → {seq + 1}", "Excluded get_calls#3: not relevant", "Highlighted get_chat#7",
            "Link get_chat#7 → get_calls#3: the call follows",
        }, doc.Compare(last, L));
        doc.Open(last);
        Assert.Equal(new[]
        {
            "Before 10 → 0 min, after 20 → 0 min", "Time zone W. Europe Standard Time → UTC", "Type Other (Positions): Hidden → Primary",
            $"Rules: Unlock, app, message: window (s) {seq + 1} → {seq}", "No longer excluded get_calls#3", "Highlight removed from get_chat#7",
            "Link removed get_chat#7 → get_calls#3",
        }, doc.Compare(v1, L));
        doc.Open(marked);
        Assert.Equal($"{doc.Tree.First(n => n.Version.Id == proposal).Name} is an AI proposal: 1 items not applied", Assert.Single(doc.Compare(proposal, L)));
        Assert.Throws<InvalidDataException>(() => doc.Compare(-1, L));
    }

    [Fact]
    public void With_a_story_the_steps_carry_full_text_supports_and_keys()
    {
        var unlock = Ev(0, "screen", 1, 5, CoeLane.Device, "unlock");
        var longText = new string('x', 300);
        var msg = Ev(0, "get_chat", 8, 20, CoeLane.Communications, "messages", "Mario Rossi", label: "short") with { Text = longText, IsSent = true };
        var g = G(unlock, msg);
        var story = CoeStoryBuilder.Build(g, [], CoeRuleSet.Default, ["Phone A", "Phone B"], TimeZoneInfo.Utc);
        var sent = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc, story);
        Assert.Contains("STEPS", sent.Text);
        Assert.Contains("S2 · E1 Conversation", sent.Text);
        Assert.Contains("Mario Rossi", sent.Text);
        Assert.Contains(longText, sent.Text);
        Assert.Contains("T1 Supported", sent.Text);
        Assert.Contains("[screen#1]", sent.Text);
        Assert.True(sent.Keys.ContainsKey("[get_chat#8]"));
    }

    const string Head = "COE anchored on: x · times in UTC\nDevices: [table#row] = A; [d1.table#row] = B\n9 events, 2 links; 0 technical events (Hidden types) left out.\n";
    static readonly string Step1 = "S1 · E1 Conversation · a - b · people: P · strong\n" + string.Concat(Enumerable.Range(1, 4).Select(i => $"  2026-01-01 00:00:0{i} [chat#{i}] · {new string('m', 40)}\n"));
    const string Step2 = "S2 · E2 File · a - b · people: P · weak\n  2026-01-01 00:01:00 [files#1] · photo\n  T1 Supported: unlock before [screen#1]\n";
    static readonly string Body = "STEPS (built by fixed rules)\n" + Step1 + Step2 + "OTHER EVENTS (in no step)\n" +
        string.Concat(Enumerable.Range(1, 6).Select(i => $"2026-01-01 00:02:0{i} [screen#{i}] · Device · unlock\n")) +
        "LINKS (drawn by fixed rules)\n[chat#1] → [chat#2] · R1 · same party\n[chat#2] → [chat#3] · R1 · same party\n";

    /// <summary>Each part's text after its line "Part i of n", without the lines it repeats (continued), a section's title and a
    /// step's own line: together, the whole body.</summary>
    static string Bodies(IEnumerable<string> parts) => string.Concat(parts.Select(p => System.Text.RegularExpressions.Regex.Replace(
        p[(p.IndexOf("chain of events.\n", StringComparison.Ordinal) + 17)..], @"^[^\n]* \(continued\)\n", "",
        System.Text.RegularExpressions.RegexOptions.Multiline)));

    [Fact]
    public void A_chain_too_large_for_one_request_goes_in_parts_each_with_the_header_and_whole_steps()
    {
        var parts = CoeReview.Parts(Head + Body, Head.Length + 528);   // room for the longest step

        Assert.True(parts.Count >= 3, $"{parts.Count} parts");
        for (var i = 0; i < parts.Count; i++) Assert.StartsWith(Head + $"Part {i + 1} of {parts.Count} of the chain of events.\n", parts[i]);
        Assert.Single(parts, p => p.Contains(Step1));   // a step stays whole with its events and supports
        Assert.Single(parts, p => p.Contains(Step2));
        var bodies = parts.Select(p => p[(p.IndexOf("chain of events.\n", StringComparison.Ordinal) + 17)..]).ToList();
        Assert.All(bodies.Skip(1), b => Assert.Matches(@"^(STEPS|OTHER EVENTS|LINKS) \(", b));   // a part inside a section says which
        Assert.Equal(Body, Bodies(parts));
    }

    [Fact]
    public void A_part_whose_answer_was_cut_goes_again_in_smaller_parts_all_renumbered()
    {
        var parts = CoeReview.Parts(Head + Body, Head.Length + 528);
        var i = parts.ToList().FindIndex(p => p.Contains("OTHER EVENTS (in no step)\n"));

        var smaller = CoeReview.Halve(parts, i)!;

        Assert.True(smaller.Count > parts.Count, $"{smaller.Count} parts, were {parts.Count}");
        for (var k = 0; k < smaller.Count; k++) Assert.StartsWith(Head + $"Part {k + 1} of {smaller.Count} of the chain of events.\n", smaller[k]);
        Assert.All(smaller, p => Assert.Single(System.Text.RegularExpressions.Regex.Matches(p, "^Part ", System.Text.RegularExpressions.RegexOptions.Multiline)));
        Assert.All(smaller, p => Assert.DoesNotContain("(continued) (continued)", p));
        Assert.Equal(Body, Bodies(smaller));                                            // nothing lost, nothing twice
        Assert.Equal(Body, Bodies(CoeReview.Halve(parts, parts.ToList().FindIndex(p => p.Contains(Step1)))!));   // one step alone: cut between its events
        Assert.Null(CoeReview.Halve([Head + "EVENTS (x)\n2026-01-01 00:00:01 [chat#1] · one line\n"], 0));          // one line alone: nothing smaller to send
        Assert.Equal(Body, Bodies(CoeReview.Halve([Head + Body], 0)!));                 // the whole chain, sent in one request, cut: in parts
    }

    [Fact]
    public void A_step_longer_than_a_part_is_cut_between_its_events_each_piece_under_the_step_s_own_line()
    {
        const string Again = "STEPS (built by fixed rules) (continued)\nS1 · E1 Conversation · a - b · people: P · strong (continued)\n  2026-01-01";
        var parts = CoeReview.Parts(Head + Body, Head.Length + 300);   // room for one event of S1 with its line, not for its four

        var pieces = parts.Where(p => p.Contains("] · mmmm")).ToList();
        Assert.Equal(4, pieces.Count);
        Assert.Contains("STEPS (built by fixed rules)\nS1 · E1 Conversation · a - b · people: P · strong\n  2026-01-01", pieces[0]);
        Assert.All(pieces.Skip(1), p => Assert.Contains(Again, p));    // whose events they are, said in every piece
        Assert.Equal(Body, Bodies(parts));                              // nothing lost, nothing twice
        Assert.Null(CoeReview.Halve(parts, parts.ToList().IndexOf(pieces[1])));   // one event under its step: nothing smaller to send

        // a piece of two events, cut again: the step's line is marked once
        var wider = CoeReview.Parts(Head + Body, Head.Length + 400);
        var two = wider.ToList().FindIndex(p => p.Contains(Again));
        var cut = CoeReview.Halve(wider, two)!;
        Assert.Equal(wider.Count + 1, cut.Count);
        Assert.All(cut, p => Assert.DoesNotContain("(continued) (continued)", p));
        Assert.Equal(2, cut.Count(p => p.Contains(Again)));
        Assert.Equal(Body, Bodies(cut));
    }

    // ---- a chain read in parts: every part read, no answer lost ----

    static readonly HashSet<string> PartKeys = ["[chat#1]", "[chat#2]", "[files#1]", "[screen#1]"];
    const string Refusal = "The request exceeds the available context size. Try increasing it.";

    /// <summary>A model as InParts asks it: each request noted as "part/parts", with + when it carries an answer to update.</summary>
    static Func<IReadOnlyList<string>, int, string, Task<string>> Model(List<string> calls, Func<IReadOnlyList<string>, int, string, string> reply) =>
        (ps, i, soFar) =>
        {
            calls.Add($"{i + 1}/{ps.Count}{(soFar == "" ? "" : "+")}");
            return Task.FromResult(reply(ps, i, soFar));
        };

    [Fact]
    public async Task Each_part_updates_one_answer_and_a_line_an_update_dropped_is_kept()
    {
        var calls = new List<string>();
        string[] replies = ["- sent [chat#1]\n- call [chat#2]", "- sent [chat#1]\n- file [files#1]", "- sent [chat#1]\n- file [files#1]\n- unlock [screen#1]"];
        var got = await CoeReview.InParts(["one", "two", "three"], Model(calls, (_, i, _) => replies[i]), a => a, PartKeys);

        Assert.Equal(new[] { "1/3", "2/3+", "3/3+" }, calls);
        Assert.Equal((replies[2], false, 3), (Assert.Single(got.Answers), got.Cut, got.Parts));
        Assert.Equal(new[] { "- call [chat#2]" }, got.Kept);            // the second answer left it out
    }

    [Fact]
    public async Task A_part_the_model_refuses_goes_again_in_smaller_ones_and_every_line_is_read_once()
    {
        var (calls, read) = (new List<string>(), new List<string>());
        var parts = CoeReview.Parts(Head + Body, Head.Length + 528);
        var got = await CoeReview.InParts(parts, Model(calls, (ps, i, _) =>
        {
            if (ps[i].Length > 450) throw new AiException(Refusal);     // two of the three parts
            read.Add(ps[i]);
            return "- point [chat#1]";
        }), a => a, PartKeys);

        Assert.True(got.Parts > parts.Count, $"{got.Parts} parts, were {parts.Count}");
        Assert.Equal(("- point [chat#1]", false), (Assert.Single(got.Answers), got.Cut));
        Assert.Equal(Body, Bodies(read));                               // what the model took: the whole chain, in order
    }

    [Fact]
    public async Task An_answer_that_no_longer_fits_with_another_part_is_closed_and_that_part_starts_a_new_one()
    {
        var calls = new List<string>();
        string First(IReadOnlyList<string> ps, int i) => $"- what part {i + 1} of {ps.Count} shows [chat#1]";   // longer than a part
        var refused = await CoeReview.InParts(["PART-A", "PART-B", "PART-C"],
            Model(calls, (ps, i, soFar) => soFar == "" ? First(ps, i) : throw new AiException("This model's maximum context length is 4096 tokens.")),
            a => a, PartKeys);

        Assert.Equal(new[] { "1/3", "2/3+", "2/3", "3/3+", "3/3" }, calls);   // each part asked again alone: none skipped
        Assert.Equal(new[] { "- what part 1 of 3 shows [chat#1]", "- what part 2 of 3 shows [chat#1]", "- what part 3 of 3 shows [chat#1]" }, refused.Answers);
        Assert.False(refused.Cut);

        // the same when the update comes back cut: the cut reply is dropped, the answer so far stands
        var cut = await CoeReview.InParts(["PART-A", "PART-B"],
            Model([], (ps, i, soFar) => soFar == "" ? First(ps, i) : "- half\n\n" + AiText.Cut), a => a, PartKeys);
        Assert.Equal((2, false), (cut.Answers.Count, cut.Cut));
        Assert.All(cut.Answers, a => Assert.DoesNotContain(AiText.Cut, a));
    }

    [Fact]
    public async Task One_line_the_model_does_not_take_is_said_never_hidden()
    {
        var line = Head + "EVENTS (x)\n2026-01-01 00:00:01 [chat#1] · one line, long\n";   // nothing smaller to send
        // nothing answered: the refusal comes out, for the examiner to load a larger context
        await Assert.ThrowsAsync<AiException>(() => CoeReview.InParts([line], Model([], (_, _, _) => throw new AiException(Refusal)), a => a, PartKeys));

        // after an answer: that line is left out and the result says it was cut
        var calls = new List<string>();
        var got = await CoeReview.InParts(["small", line],
            Model(calls, (ps, i, _) => ps[i] == line ? throw new AiException(Refusal) : "- a [chat#1]"), a => a, PartKeys);
        Assert.Equal(new[] { "1/2", "2/2+", "2/2" }, calls);            // with the answer, then alone
        Assert.Equal(("- a [chat#1]", true), (Assert.Single(got.Answers), got.Cut));

        // an answer cut that cannot be asked in smaller parts is kept, marked
        var half = await CoeReview.InParts([line], Model([], (_, _, _) => "- half [chat#1]\n\n" + AiText.Cut), a => a, PartKeys);
        Assert.Equal(("- half [chat#1]\n\n" + AiText.Cut, true), (Assert.Single(half.Answers), half.Cut));
    }

    [Theory]
    [InlineData("The request exceeds the available context size. Try increasing it.", true)]   // LM Studio
    [InlineData("This model's maximum context length is 4096 tokens.", true)]
    [InlineData("the prompt is longer than the Context Window", true)]
    [InlineData("Connection refused", false)]
    [InlineData("model not found", false)]
    public void A_provider_s_words_for_a_request_too_large_are_told_from_its_other_errors(string error, bool refused) =>
        Assert.Equal(refused, AiText.ContextRefused(error));

    [Fact]
    public void A_later_part_carries_the_task_the_answer_so_far_and_that_part_only()
    {
        var first = AiText.CoeRequest("PART ONE EVENTS\n", "highlight what was deleted", "Italian");
        var next = AiText.CoeContinue(first, "Story so far [chat#1]\nREORGANIZATION\n{}", "PART TWO EVENTS\n");
        Assert.StartsWith(AiText.CoeReviewTask(first), next);
        Assert.DoesNotContain("PART ONE EVENTS", next);
        Assert.Contains("ANSWER SO FAR\nStory so far [chat#1]\nREORGANIZATION\n{}", next);
        Assert.Contains("\n\nCHAIN OF EVENTS\nPART TWO EVENTS\nEND OF CHAIN OF EVENTS\n\nEXAMINER'S REQUEST: highlight what was deleted", next);
    }

    [Fact]
    public void The_description_asks_for_the_story_headings_and_the_review_ends_with_its_reorganization()
    {
        var p = AiText.CoeDescribe("S1 · E1 Conversation", "English");
        foreach (var h in new[] { "Key findings:", "Chronology:", "People and accounts:", "Technical corroboration:", "Gaps and limits:", "forensic consultant",
            "Never write codes in the text", "make ONE point that cites them all" })
            Assert.Contains(h, p);
        Assert.DoesNotContain("Account by lane", p);
        Assert.DoesNotContain(CoeReview.Marker, p);   // Task 181: the account has no reorganization; the review has
        var r = AiText.CoeReview("S1 · E1 Conversation", "English");
        Assert.Contains("End with the line " + CoeReview.Marker, r[r.IndexOf("END OF CHAIN OF EVENTS", StringComparison.Ordinal)..]);
    }

    // ---- COE with AI: the question on every record, the people, the answer in parts ----

    [Fact]
    public void A_question_sends_every_record_with_all_its_fields_its_source_and_its_app()
    {
        var wifi = Wifi with { Detail = "SSID: Casa · Signal: -60", App = "Settings" };
        var chat = Chat with { Text = "ci vediamo alle 8", Detail = "Status: read", App = "Signal" };
        var layout = new CoeLayout(Tiers: new Dictionary<string, CoeTier> { ["wifi"] = CoeTier.Hidden });
        var g = G(chat, wifi) with { Period = new CoeSegment(20, 20) };
        string[] names = ["Phone A", "Phone B"];

        var shown = CoeReview.Serialize(g, [], layout, names, TimeZoneInfo.Utc);
        Assert.False(shown.Keys.ContainsKey("[wifi#4]"));                      // a review: the Hidden type is left out and counted
        Assert.DoesNotContain("Status: read", shown.Text);
        Assert.Contains("1 technical events", shown.Text);

        var full = CoeReview.Serialize(g, [], layout, names, TimeZoneInfo.Utc, full: true,
            artifact: r => r.TableName == "wifi" ? "Wi-Fi connections" : "", excluded: 2);
        Assert.Equal(0, full.Left);
        Assert.Contains("[wifi#4] Phone A · Device · wifi · source: Wi-Fi connections · app Settings · SSID: Casa · Signal: -60\n", full.Text);
        Assert.Contains("app Signal · received from Mario Rossi · ci vediamo alle 8 · Status: read\n", full.Text);
        Assert.Contains("Anchor time: 1970-01-01 00:00:20\n", full.Text);
        Assert.Contains("Window read: 1970-01-01 00:00:00" + " - " + "1970-01-02 03:46:40\n", full.Text);
        Assert.Contains("2 events, 0 links; every record of the window", full.Text);
        Assert.Contains("A field longer than 300 characters, and the fields of a record beyond 1,000, are cut and end with ….\n", full.Text);
        Assert.DoesNotContain("are cut and end with", shown.Text);              // a review sends no fields
        Assert.Contains("2 records excluded by the examiner are not shown.\n", full.Text);
        Assert.DoesNotContain("left out", full.Text);
    }

    [Fact]
    public void The_people_section_puts_what_each_device_records_of_one_party_on_one_line()
    {
        const string Key = "tel:332222222";
        CoeEvent M(int device, long row, long t, bool sent, string shown) =>
            Ev(device, "get_chat", row, t, CoeLane.Communications, "messages", Key) with { PartyShown = shown, IsSent = sent };
        var alone = Ev(0, "get_calls", 9, 50, CoeLane.Communications, "calls", "tel:334444444");
        var g = G(M(0, 1, 10, true, "Mario"), M(0, 2, 40, false, "Mario"), M(1, 3, 20, false, "Zio"), alone, Wifi) with
            { Owners = [new HashSet<string>(), new HashSet<string> { "tel:334444444" }] };

        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc).Text;
        var people = text[text.IndexOf("PEOPLE (", StringComparison.Ordinal)..].Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(3, people.Length);                                         // the title, the party on two devices first, then the other
        Assert.Equal("Mario / Zio · on Phone A: 2 events (1 sent), 1970-01-01 00:00:10 [get_chat#1] to 1970-01-01 00:00:40 [get_chat#2]"
            + " · on Phone B: 1 events (0 sent), 1970-01-01 00:00:20 [d1.get_chat#3]", people[1]);
        Assert.Equal("tel:334444444 (the account of Phone B) · on Phone A: 1 events (0 sent), 1970-01-01 00:00:50 [get_calls#9]", people[2]);
        Assert.DoesNotContain("PEOPLE (", CoeReview.Serialize(G(Wifi), [], new CoeLayout(), ["Phone A", "Phone B"], TimeZoneInfo.Utc).Text);
    }

    [Fact]
    public void A_line_an_updated_answer_dropped_with_all_its_sources_is_kept_under_its_own_heading()
    {
        var keys = new HashSet<string> { "[get_chat#7]", "[d1.get_calls#3]", "[wifi#4]" };
        const string Before = "Chronology:\n- The message is sent [get_chat#7]\n- The call follows [d1.get_calls#3]\n- Nothing else is known";
        const string After = "Chronology:\n- At 08:00 the message leaves the device [get_chat#7]\n- The network changes [wifi#4]";

        Assert.Equal(new[] { "- The call follows [d1.get_calls#3]" }, CoeReview.Lost(Before, After, keys));
        Assert.Empty(CoeReview.Lost(Before, Before, keys));
        Assert.Empty(CoeReview.Lost("- A source never sent [other#1]", After, keys));   // not a record of this COE: nothing to keep

        Assert.Equal(After, CoeReview.WithKept(After, []));
        var kept = CoeReview.WithKept(After, CoeReview.Lost(Before, After, keys));
        Assert.StartsWith(After + "\n\n", kept);
        Assert.EndsWith(":\n- The call follows [d1.get_calls#3]", kept);
        Assert.Empty(AiText.Uncited(kept, keys));                                       // the heading added is no statement without a source
    }

    [Fact]
    public void A_review_gives_each_story_step_its_description_and_opens_with_its_key_findings()
    {
        var keys = new HashSet<string> { "[get_chat#7]", "[get_calls#3]" };
        var points = AiText.Points("Punti chiave:\n- Mario wrote first [get_chat#7]\n- Then a call [get_calls#3]\nCronologia:\n- 21:40 Mario writes [get_chat#7]\n"
            + "Passi:\n- S1 · E1: Mario writes to the phone [get_chat#7]\n- **S2**: a call follows [get_calls#3]\n- S1: said again\n- Session 3 is no step", keys);
        var steps = CoeReview.StepTexts(points);
        Assert.Equal([1, 2], steps.Keys.Order());
        Assert.Equal(("Mario writes to the phone", "[get_chat#7]"), (steps[1].Text, steps[1].Keys.Single()));   // the first point of a step
        Assert.Equal("a call follows", steps[2].Text);
        Assert.Equal(["Mario wrote first", "Then a call"], CoeReview.Opening(points).Select(p => p.Text));
        Assert.Empty(CoeReview.Opening(AiText.Points("- no heading [get_chat#7]", keys)));
        Assert.Contains("starting with its code as sent", AiText.CoeDescribe("S1 · E1 events", "Italian"));
    }

    [Fact]
    public void Each_event_gets_the_points_of_the_answer_that_cite_it_as_its_ai_notes()
    {
        var keys = new HashSet<string> { "[get_chat#7]", "[get_calls#3]" };
        var notes = CoeReview.Notes(AiText.Points("Key findings:\n- Mario wrote first [get_chat#7]\n- Then a call [get_calls#3, get_chat#7]\n"
            + "- Then a call [get_calls#3]\n- A guess with no source", keys));
        Assert.Equal(["Mario wrote first", "Then a call"], notes["[get_chat#7]"]);
        Assert.Equal(["Then a call"], notes["[get_calls#3]"]);   // the same text once
        Assert.Equal(2, notes.Count);                             // no heading, no point without a source
    }

    [Fact]
    public void A_review_describes_each_lane_and_what_it_says_of_a_group_is_read_from_its_points()
    {
        var keys = new HashSet<string> { "[get_chat#7]", "[d1.get_calls#3]", "[wifi#4]" };
        var points = AiText.Points("Corsie:\n- **Communications**: Mario writes, then calls [get_chat#7] [d1.get_calls#3]\n"
            + "- Device: the phone scans wifi [wifi#4]\n- Media: nothing [get_chat#7]\n- Devices are two", keys);
        var lanes = CoeReview.LaneTexts(points);
        Assert.Equal([CoeLane.Device, CoeLane.Communications, CoeLane.Media], lanes.Keys.Order());
        Assert.Equal("Mario writes, then calls", lanes[CoeLane.Communications].Text);
        var events = new[] { Chat, Call, Wifi };
        Assert.True(CoeReview.Describes(lanes[CoeLane.Communications], CoeLane.Communications, events));
        Assert.False(CoeReview.Describes(lanes[CoeLane.Media], CoeLane.Media, events));   // it cites no Media event: not drawn
        Assert.Equal(["Device: the phone scans wifi"], CoeReview.About(points, [Wifi], 2));
        Assert.Contains("\"Communications:\"", AiText.CoeDescribe("events", "Italian"));
    }

    [Fact]
    public void A_question_prompt_asks_for_answer_evidence_and_limits_and_no_reorganization()
    {
        var sent = Sent(null, Chat, Call, Wifi);
        var p = AiText.CoeAsk(sent.Text, "who wrote first?", "Italian");
        Assert.Equal(2, p.Split("EXAMINER'S QUESTION: who wrote first?").Length - 1);   // before and after the events
        foreach (var h in new[] { "Answer:", "Evidence:", "Limits:", "Not in the records.", "[get_chat#7]", "Italian" }) Assert.Contains(h, p);
        Assert.DoesNotContain(CoeReview.Marker, p);
        Assert.DoesNotContain("[get_chat#7]", AiText.CoeReviewTask(p));                 // the task of a later part: without the first part's events
        Assert.Contains("who wrote first?", AiText.CoeReviewTask(p));

        var next = AiText.CoeContinue(p, "Answer:\n- Mario [get_chat#7]", "PART TWO EVENTS\n", json: false);
        Assert.StartsWith(AiText.CoeReviewTask(p), next);
        Assert.Contains("ANSWER SO FAR\nAnswer:\n- Mario [get_chat#7]", next);
        Assert.Contains("\n\nCHAIN OF EVENTS\nPART TWO EVENTS\nEND OF CHAIN OF EVENTS\n\nEXAMINER'S QUESTION: who wrote first?", next);
        Assert.DoesNotContain(CoeReview.Marker, next);
        Assert.DoesNotContain("JSON", next);
        Assert.Contains("is replaced when the new part answers it", next);
    }

    [Theory]
    [InlineData(4_096, 4_096)]       // half the context is kept for the answer: about two characters per token of the rest
    [InlineData(32_768, 32_768)]
    [InlineData(262_144, 491_520)]   // a large context keeps 16,384 tokens for the answer, the rest carries the chain
    [InlineData(1_024, 4_000)]       // never less than a part that holds a step
    public void The_room_of_one_request_follows_the_context_the_model_has_loaded(int context, int chars) =>
        Assert.Equal(chars, AiText.CharsFor(context));
}
