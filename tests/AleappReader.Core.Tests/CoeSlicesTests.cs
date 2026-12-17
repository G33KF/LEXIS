using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Task 181: the COE read by the AI in time slices, condensed in Quick mode, the reorganizations merged without the AI.
/// Events invented; no model is asked (fake chat delegates).</summary>
public sealed class CoeSlicesTests
{
    static CoeEvent Ev(string table, long row, long t, CoeLane lane, string kind, bool anchor = false, GeoPoint? at = null, string app = "") =>
        new(new CoeRef(0, table, row, "ts"), t, lane, kind, kind, "", "", false, RecoveryKind.None, "", at, [], app, anchor);

    static GeoPoint P(double lat, double lon) => new(lat, lon, "", "", 0, "", "");

    static readonly CoeLayout Wifi2nd = new(new Dictionary<string, CoeTier> { ["wifi"] = CoeTier.Secondary, ["battery"] = CoeTier.Hidden });

    static CoeGraph G(params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "p", "user")], 0, 0), [0], [new CoeSegment(0, 100000)],
            ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false);

    static CoeSent Quick(CoeLayout layout, params CoeEvent[] ev) =>
        CoeReview.Serialize(G(ev), [], layout, ["Phone A"], TimeZoneInfo.Utc, condensed: true);

    [Fact]
    public void Condensed_positions_become_a_stay_or_a_move_with_their_first_and_last_keys()
    {
        var sent = Quick(new CoeLayout(),
            Ev("pos", 1, 100, CoeLane.Positions, "gps", at: P(45.0, 9.0)), Ev("pos", 2, 160, CoeLane.Positions, "gps", at: P(45.0005, 9.0)),
            Ev("pos", 3, 220, CoeLane.Positions, "gps", at: P(45.0, 9.0005)),
            Ev("pos", 4, 5000, CoeLane.Positions, "gps", at: P(45.0, 9.0)), Ev("pos", 5, 5100, CoeLane.Positions, "gps", at: P(45.1, 9.0)));
        Assert.Contains("STAY from 1970-01-01 00:01:40 to 1970-01-01 00:03:40 near 45.00000,9.00000, 3 points [pos#1] … [pos#3]", sent.Text);
        Assert.Contains("MOVE from 1970-01-01 01:23:20 to 1970-01-01 01:25:00, from 45.00000,9.00000 to 45.10000,9.00000, 2 points [pos#4] … [pos#5]", sent.Text);
        Assert.Equal(["[pos#1]", "[pos#3]", "[pos#4]", "[pos#5]"], sent.Keys.Keys.Order(StringComparer.Ordinal));   // a point in the middle is no source
        Assert.False(sent.Times.ContainsKey("[pos#2]"));
    }

    [Fact]
    public void Condensed_secondary_events_are_counted_per_minute_kind_and_app_and_hidden_only_counted()
    {
        var layout = Wifi2nd;
        var sent = CoeReview.Serialize(G(Ev("wifi", 1, 60, CoeLane.Device, "wifi"), Ev("wifi", 2, 70, CoeLane.Device, "wifi"),
                Ev("wifi", 3, 130, CoeLane.Device, "wifi"), Ev("bat", 1, 65, CoeLane.Device, "battery"), Ev("bat", 2, 66, CoeLane.Device, "battery")),
            [], layout, ["Phone A"], TimeZoneInfo.Utc, full: true, condensed: true);
        Assert.Contains("1970-01-01 00:01:00 wifi ×2 [wifi#1]", sent.Text);
        Assert.Contains("1970-01-01 00:02:00 wifi ×1 [wifi#3]", sent.Text);
        Assert.Contains("Hidden technical events: battery ×2", sent.Text);
        Assert.DoesNotContain("[bat#1]", sent.Text);
        Assert.Equal(["[wifi#1]", "[wifi#3]"], sent.Keys.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Condensed_lines_of_two_devices_never_share_a_line_and_name_their_device()
    {
        CoeEvent On(int d, string table, long row, long t, string kind, GeoPoint? at = null) =>
            new(new CoeRef(d, table, row, "ts"), t, at is null ? CoeLane.Device : CoeLane.Positions, kind, kind, "", "", false, RecoveryKind.None, "", at, [], "", false);
        var g = new CoeGraph(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "p", "user")], 0, 0), [0, 1], [new CoeSegment(0, 100000)],
            [On(0, "wifi", 1, 60, "wifi"), On(1, "wifi", 1, 70, "wifi"), On(0, "bat", 1, 61, "battery"), On(1, "bat", 2, 62, "battery"),
             On(0, "pos", 1, 100, "gps", P(45, 9)), On(0, "pos", 2, 160, "gps", P(45, 9)), On(1, "pos", 1, 110, "gps", P(46, 9)), On(1, "pos", 2, 170, "gps", P(46, 9))],
            [], [], [], false);
        var text = CoeReview.Serialize(g, [], Wifi2nd, ["Phone A", "Phone B"], TimeZoneInfo.Utc, full: true, condensed: true).Text;
        Assert.Contains("1970-01-01 00:01:00 Phone A · wifi ×1 [wifi#1]", text);
        Assert.Contains("1970-01-01 00:01:00 Phone B · wifi ×1 [d1.wifi#1]", text);
        Assert.Contains("Phone A · Hidden technical events: battery ×1", text);
        Assert.Contains("Phone B · Hidden technical events: battery ×1", text);
        Assert.Contains("Phone A · STAY from 1970-01-01 00:01:40", text);
        Assert.Contains("Phone B · STAY from 1970-01-01 00:01:50", text);
    }

    [Fact]
    public void Condensed_primary_events_and_the_anchor_stay_whole()
    {
        var chat = Ev("chat", 7, 10, CoeLane.Communications, "messages");
        var anchor = Ev("wifi", 9, 20, CoeLane.Device, "wifi", anchor: true);
        var sent = Quick(Wifi2nd, chat, anchor, Ev("wifi", 1, 30, CoeLane.Device, "wifi"));
        Assert.Contains("1970-01-01 00:00:10 [chat#7] Communications · messages", sent.Text);
        Assert.Contains("★ ANCHOR 1970-01-01 00:00:20 [wifi#9]", sent.Text);
        Assert.Contains("1970-01-01 00:00:00 wifi ×1 [wifi#1]", sent.Text);
    }

    [Fact]
    public void A_slice_without_overview_has_no_use_at_the_anchor_time()
    {
        var g = G(Ev("chat", 7, 10, CoeLane.Communications, "messages"), Ev("chat", 8, 50, CoeLane.Communications, "messages"))
            with { Period = new CoeSegment(50, 50), UsageSources = [["Biome - In Focus"]] };
        Assert.Contains("USE AT THE ANCHOR TIME", CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc).Text);
        Assert.DoesNotContain("USE AT THE ANCHOR TIME", CoeReview.Serialize(g, [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc, overview: false).Text);
    }

    // ---- the slices ----

    static int Count(IReadOnlyList<CoeEvent> ev, CoeSegment s) => ev.Count(e => e.Epoch >= s.From && e.Epoch <= s.To);

    [Fact]
    public void Empty_hours_have_no_slice_and_sparse_hours_are_joined_while_they_fit()
    {
        var ev = new[] { 100L, 200, 3700, 3800, 4 * 3600 + 10 }.Select((t, i) => Ev("chat", i, t, CoeLane.Communications, "messages")).ToList();
        // room for 4 events: the first two hours join, the fifth hour (the hours between empty) stands apart
        var plan = CoeSlices.Plan(ev, [], TimeZoneInfo.Utc, s => Count(ev, s), 4);
        Assert.Equal([new CoeSegment(100, 3800), new CoeSegment(4 * 3600 + 10, 4 * 3600 + 10)], plan);
        // room for 1: each hour alone, then halved
        Assert.Equal(5, CoeSlices.Plan(ev, [], TimeZoneInfo.Utc, s => Count(ev, s), 1).Count);
    }

    [Fact]
    public void A_dense_hour_is_halved_until_it_fits()
    {
        var ev = Enumerable.Range(0, 40).Select(i => Ev("chat", i, 60L * i, CoeLane.Communications, "messages")).ToList();
        var plan = CoeSlices.Plan(ev, [], TimeZoneInfo.Utc, s => Count(ev, s), 10);
        Assert.All(plan, s => Assert.True(Count(ev, s) <= 10));
        Assert.Equal(40, plan.Sum(s => Count(ev, s)));   // every event in one slice, none in two
    }

    [Fact]
    public void Around_the_anchor_the_slices_are_minutes_and_the_anchor_minute_is_never_joined()
    {
        var ev = new[] { 10L, 3000, 3030, 3090, 3150, 7000 }.Select((t, i) => Ev("chat", i, t, CoeLane.Communications, "messages")).ToList();
        Assert.Equal([new CoeSegment(10, 10), new CoeSegment(3000, 3030), new CoeSegment(3090, 7000)],
            CoeSlices.Plan(ev, [3050], TimeZoneInfo.Utc, s => Count(ev, s), 100));
        // little room: the minutes near the anchor stay minutes, the hour stays an hour
        Assert.Equal([new CoeSegment(10, 10), new CoeSegment(3000, 3030), new CoeSegment(3090, 3090), new CoeSegment(3150, 3150), new CoeSegment(7000, 7000)],
            CoeSlices.Plan(ev, [3050], TimeZoneInfo.Utc, s => Count(ev, s), 1));
    }

    [Fact]
    public void Slices_start_on_the_hour_of_the_COE_zone()
    {
        var plus30 = TimeZoneInfo.CreateCustomTimeZone("plus30", TimeSpan.FromMinutes(30), "plus30", "plus30");
        var ev = new[] { 1000L, 1700, 1900 }.Select((t, i) => Ev("chat", i, t, CoeLane.Communications, "messages")).ToList();
        // one UTC hour, halved in time; at +00:30 the hour ends between 1700 (00:58) and 1900 (01:01)
        Assert.Equal([new CoeSegment(1000, 1000), new CoeSegment(1700, 1900)], CoeSlices.Plan(ev, [], TimeZoneInfo.Utc, s => Count(ev, s), 2));
        Assert.Equal([new CoeSegment(1000, 1700), new CoeSegment(1900, 1900)], CoeSlices.Plan(ev, [], plus30, s => Count(ev, s), 2));
    }

    // ---- slices asked, then a synthesis ----

    static readonly CoeEvent[] Three = [Ev("chat", 1, 100, CoeLane.Communications, "messages"),
        Ev("chat", 2, 4000, CoeLane.Communications, "messages"), Ev("chat", 3, 8000, CoeLane.Communications, "messages")];

    static CoeSent SliceOf(CoeSegment s) => CoeReview.Serialize(G(Three), [], new CoeLayout(), ["Phone A"], TimeZoneInfo.Utc, window: s);

    [Fact]
    public async Task Three_slices_and_a_synthesis_are_four_calls()
    {
        var calls = new List<string>();
        var plan = CoeSlices.Plan(Three, [], TimeZoneInfo.Utc, s => Count(Three, s), 1);
        var got = await CoeSlices.Ask(plan, [.. Three.Select(e => e.Epoch)], SliceOf, t => "PROMPT\n" + t, 100_000, "LIMIT", TimeZoneInfo.Utc,
            (p, i, n) => { calls.Add($"{i}/{n}"); return Task.FromResult(i == 0 ? "- together [chat#1]" : $"- slice {i} [chat#{i}]"); },
            answers => "SYNTH " + string.Join("|", answers));
        Assert.Equal(["1/3", "2/3", "3/3", "0/3"], calls);
        Assert.Equal("- together [chat#1]", got.Synthesis);
        Assert.Equal(3, got.Slices.Count);
        Assert.Contains("[chat#3]", CoeSlices.Union([.. got.Slices.Select(s => s.Sent)]).Keys.Keys);
    }

    [Fact]
    public async Task A_cut_slice_is_halved_and_sent_again_and_a_cut_synthesis_keeps_the_slice_answers()
    {
        var prompts = new List<string>();
        var plan = new[] { new CoeSegment(100, 8000) };   // one slice over all three events
        var got = await CoeSlices.Ask(plan, [.. Three.Select(e => e.Epoch)], SliceOf, t => t, 100_000, "LIMIT", TimeZoneInfo.Utc,
            (p, i, n) =>
            {
                prompts.Add(p);
                var many = System.Text.RegularExpressions.Regex.Matches(p, @"\[chat#\d\]").Select(m => m.Value).Distinct().Count() > 1;   // the context is full
                return Task.FromResult(i == 0 || many ? "partial " + AiText.Cut : "- one [chat#1]");
            },
            answers => "SYNTH");
        Assert.StartsWith("Slice 1 of 1, from 1970-01-01 00:01:40 to 1970-01-01 02:13:20 (UTC). LIMIT\n", prompts[0]);
        Assert.All(got.Slices, s => Assert.Single(s.Sent.Keys));
        Assert.Equal(3, got.Slices.Count);
        Assert.Null(got.Synthesis);
        Assert.True(got.SynthesisCut);
    }

    [Fact]
    public async Task A_slice_the_model_fails_on_keeps_the_slices_answered_and_a_failed_synthesis_keeps_them_too()
    {
        var plan = CoeSlices.Plan(Three, [], TimeZoneInfo.Utc, s => Count(Three, s), 1);
        var got = await CoeSlices.Ask(plan, [.. Three.Select(e => e.Epoch)], SliceOf, t => t, 100_000, "LIMIT", TimeZoneInfo.Utc,
            (p, i, n) => i == 2 ? throw new AiException("server down") : Task.FromResult("- one [chat#1]"), answers => "SYNTH");
        Assert.Single(got.Slices);
        Assert.Equal(("server down", 2), (got.Failed, got.Left));
        var noSynthesis = await CoeSlices.Ask(plan, [.. Three.Select(e => e.Epoch)], SliceOf, t => t, 100_000, "LIMIT", TimeZoneInfo.Utc,
            (p, i, n) => i == 0 ? throw new AiException("refused") : Task.FromResult("- one [chat#1]"), answers => "SYNTH");
        Assert.Equal((3, true, (string?)null), (noSynthesis.Slices.Count, noSynthesis.SynthesisCut, noSynthesis.Synthesis));
        var tooLong = await CoeSlices.Ask(plan, [.. Three.Select(e => e.Epoch)], SliceOf, t => t, 100_000, "LIMIT", TimeZoneInfo.Utc,
            (p, i, n) => Task.FromResult("- one [chat#1]"), answers => new string('x', 100_001));
        Assert.True(tooLong.SynthesisCut);
    }

    [Fact]
    public void The_prompts_of_the_three_jobs()
    {
        var describe = AiText.CoeDescribe("S1 · E1 events", "English");
        Assert.Contains("Key findings:", describe);
        Assert.DoesNotContain(CoeReview.Marker, describe);
        var review = AiText.CoeReview("events", "English");
        Assert.Contains("3 to 15 lines", review);
        Assert.Contains("\"relevant because\"", review);
        Assert.Contains(CoeReview.Marker, review);
        Assert.DoesNotContain("Key findings:", review);
        var synthesis = AiText.CoeSynthesis("the account", ["- a [chat#1]", "- b [chat#2]"], "who?", "English");
        Assert.Contains("SLICE 2\n- b [chat#2]", synthesis);
        Assert.Contains("EXAMINER'S QUESTION: who?", synthesis);
    }

    // ---- the reorganizations merged ----

    static readonly CoeRef A = new(0, "chat", 1, "ts"), B = new(0, "chat", 2, "ts");

    [Fact]
    public void Merged_proposals_have_each_entry_once_with_its_first_reason_and_the_majority_lane_order()
    {
        IReadOnlySet<(CoeLane, string)> wifi = new HashSet<(CoeLane, string)> { (CoeLane.Device, "wifi") };
        IReadOnlySet<(CoeLane, string)> none = new HashSet<(CoeLane, string)>();
        CoeLane[] comFirst = [CoeLane.Communications, CoeLane.Positions, CoeLane.Device, CoeLane.Media];
        var one = new CoeProposal(Highlight: [new(A, "first")], HideKinds: [new(CoeLane.Device, "wifi", "noise")],
            Focus: [new("", B, "later")], LaneOrder: new(comFirst, "x"));
        var two = new CoeProposal(Highlight: [new(A, "second"), new(B, "b")], Focus: [new("", A, "earlier")], LaneOrder: new(CoeLayout.DefaultLanes, "y"))
            { Dropped = ["bad key"] };
        var three = new CoeProposal(LaneOrder: new(CoeLayout.DefaultLanes, "z"));
        var m = CoeMerge.Proposals([(one, wifi), (two, none), (three, none)], r => r.RowId);
        Assert.Equal(["first", "b"], m.Highlight!.Select(h => h.Reason));
        Assert.Single(m.HideKinds!);                                            // the slices with no wifi do not count
        Assert.Equal([A, B], m.Focus!.Select(f => f.Ref));                      // in time order
        Assert.Equal(CoeLayout.DefaultLanes, m.LaneOrder!.Lanes);               // given twice out of three
        Assert.Equal(["bad key"], m.Dropped);
        var shown = CoeMerge.Proposals([(one, wifi), (new CoeProposal(), wifi)], r => r.RowId);
        Assert.Empty(shown.HideKinds!);                                         // a slice with wifi did not hide it
    }
}
