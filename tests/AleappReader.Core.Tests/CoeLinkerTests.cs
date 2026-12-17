using System.Globalization;
using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeLinkerTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    static readonly CoeRuleSet None = new(false, false, false, false, false, false, OtherSide: false, CoPresent: false, CommonParty: false);
    static int _row;

    static CoeEvent Ev(long t, CoeLane lane, string kind, string party = "", bool sent = false, GeoPoint? where = null,
        IReadOnlyList<MediaRef>? media = null, string app = "", int device = 0)
        => new(new CoeRef(device, "t", ++_row, "ts"), t, lane, kind, kind, party, party, sent, RecoveryKind.None, "",
               where, media ?? [], app, false);

    static CoeGraph G(IReadOnlyList<CoeSegment> segments, params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "", "user")], 0, 0),
            [0, 1], segments, ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false);
    static CoeGraph G(params CoeEvent[] ev) => G([new CoeSegment(0, 100000)], ev);

    static GeoPoint At(double lat, double lon) => new(lat, lon, "a", "t", 0, "", "");
    static MediaRef M(string id, string? path = null) => new(id, id, null, null, null, path, "m", "a");
    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);
    static (CoeRef, CoeRef)[] Pairs(IReadOnlyList<CoeLink> links) => links.Select(l => (l.From, l.To)).ToArray();

    [Fact]
    public void R1_chains_communications_of_the_same_party_in_time_order()
    {
        var rules = None with { SameParty = true };
        var a = Ev(100, CoeLane.Communications, "messages", party: "tel:331111111");
        var b = Ev(200, CoeLane.Communications, "messages", party: "get_chat|2");
        var c = Ev(300, CoeLane.Communications, "messages", party: "tel:331111111");
        var d = Ev(400, CoeLane.Communications, "calls", party: "tel:331111111");
        var e = Ev(500, CoeLane.Communications, "calls", party: "tel:331111111", device: 1);
        var links = CoeLinker.Link(G(a, b, c, d, e), rules, Utc);
        Assert.Equal(new[] { (a.Ref, c.Ref), (c.Ref, d.Ref) }, Pairs(links));   // a message and a call of one number; not across devices
        Assert.All(links, l => Assert.Equal(("R1", CoeLinkKind.SameParty), (l.Rule, l.Kind)));
        Assert.Equal((double?)200, links[0].Seconds);
        Assert.Contains("tel:331111111", links[0].Explanation);
        Assert.Contains("200", links[0].Explanation);                           // the Δ is shown
    }

    [Fact]
    public void R1_stays_in_its_segment_and_ignores_empty_party_or_a_disabled_rule()
    {
        var rules = None with { SameParty = true };
        var a = Ev(1000, CoeLane.Communications, "messages", party: "p");       // last second of segment 0
        var outside = Ev(3000, CoeLane.Communications, "messages", party: "p"); // in no segment
        var b = Ev(5000, CoeLane.Communications, "messages", party: "p");       // first second of segment 1
        var c = Ev(5001, CoeLane.Communications, "messages", party: "p");
        Assert.Equal(new[] { (b.Ref, c.Ref) },
            Pairs(CoeLinker.Link(G([new CoeSegment(0, 1000), new CoeSegment(5000, 6000)], a, outside, b, c), rules, Utc)));
        Assert.Empty(CoeLinker.Link(G(Ev(100, CoeLane.Communications, "calls"), Ev(200, CoeLane.Communications, "calls")), rules, Utc));
        Assert.Empty(CoeLinker.Link(G(Ev(100, CoeLane.Communications, "messages", party: "p"), Ev(200, CoeLane.Communications, "messages", party: "p")),
            CoeRuleSet.Default with { SameParty = false }, Utc));
    }

    [Fact]
    public void When_formats_in_the_given_zone()
    {
        Assert.Equal("2024-05-01 10:00:00", CoeLinker.When(1714557600, Utc));
        Assert.Equal("2024-05-01 12:00:00", CoeLinker.When(1714557600, TimeZoneInfo.CreateCustomTimeZone("p2", TimeSpan.FromHours(2), "p2", "p2")));
    }

    [Fact]
    public void AppMatches_knows_packages_whose_name_differs_from_the_app()
    {
        Assert.True(CoeLinker.AppMatches("com.whatsapp", "WhatsApp"));
        Assert.True(CoeLinker.AppMatches("org.telegram.messenger", "Telegram"));
        Assert.True(CoeLinker.AppMatches("org.thoughtcrime.securesms", "Signal"));
        Assert.True(CoeLinker.AppMatches("WeChat", "com.tencent.mm"));
        Assert.True(CoeLinker.AppMatches("com.facebook.orca", "Messenger"));
        Assert.True(CoeLinker.AppMatches("com.google.android.apps.messaging", "SMS"));
        Assert.True(CoeLinker.AppMatches("", "WhatsApp"));
        Assert.False(CoeLinker.AppMatches("org.thoughtcrime.securesms", "WhatsApp"));
        Assert.False(CoeLinker.AppMatches("com.android.chrome", "WhatsApp"));
    }

    [Fact]
    public void AppMatches_knows_the_iOS_bundle_ids_whose_parts_name_no_app()
    {
        Assert.True(CoeLinker.AppMatches("ph.telegra.Telegraph", "Telegram"));
        Assert.True(CoeLinker.AppMatches("com.tencent.xin", "WeChat"));
        Assert.True(CoeLinker.AppMatches("com.toyopagroup.picaboo", "Snapchat"));
        Assert.True(CoeLinker.AppMatches("com.apple.MobileSMS", "iMessage"));
        Assert.True(CoeLinker.AppMatches("com.facebook.Messenger", "Messenger"));
        Assert.True(CoeLinker.AppMatches("net.whatsapp.WhatsAppSMB", "WhatsApp Business"));
        Assert.False(CoeLinker.AppMatches("ph.telegra.Telegraph", "WhatsApp"));
    }

    [Fact]
    public void R4_on_iOS_ties_a_Telegram_message_to_the_Telegram_bundle_in_foreground()
    {
        var rules = None with { Sequence = true };
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var launcher = Ev(1005, CoeLane.Device, "app-foreground", app: "com.apple.springboard");
        var telegram = Ev(1010, CoeLane.Device, "app-foreground", app: "ph.telegra.Telegraph");
        var msg = Ev(1020, CoeLane.Communications, "messages", app: "Telegram");
        Assert.Equal(new[] { (unlock.Ref, telegram.Ref), (telegram.Ref, msg.Ref) }, Pairs(CoeLinker.Link(G(unlock, launcher, telegram, msg), rules, Utc)));
    }

    [Fact]
    public void R4_passes_the_launcher_for_the_app_whose_message_follows_and_Messenger_is_no_part_of_Telegram()
    {
        var rules = None with { Sequence = true };
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var launcher = Ev(1005, CoeLane.Device, "app-foreground", app: "com.android.launcher3");
        var fg = Ev(1010, CoeLane.Device, "app-foreground", app: "com.whatsapp");
        var msg = Ev(1020, CoeLane.Communications, "messages", app: "WhatsApp");
        Assert.Equal(new[] { (unlock.Ref, fg.Ref), (fg.Ref, msg.Ref) }, Pairs(CoeLinker.Link(G(unlock, launcher, fg, msg), rules, Utc)));
        Assert.Equal(new[] { (unlock.Ref, launcher.Ref) }, Pairs(CoeLinker.Link(G(unlock, launcher, fg), rules, Utc)));   // no message: the first
        var tg = Ev(1010, CoeLane.Device, "app-foreground", app: "org.telegram.messenger");
        var fb = Ev(1020, CoeLane.Communications, "messages", app: "Messenger");
        Assert.Equal(new[] { (unlock.Ref, tg.Ref) }, Pairs(CoeLinker.Link(G(unlock, tg, fb), rules, Utc)));             // "messenger" names no app
    }

    [Fact]
    public void R5_pairs_every_event_carrying_a_file_with_every_event_of_the_same_content_once()
    {
        var rules = None with { SameMedia = true };
        var dir = Directory.CreateTempSubdirectory("coe").FullName;
        try
        {
            string F(string name) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, [4, 5, 6]); return p; }
            var (a, b) = (F("a.jpg"), F("b.jpg"));
            var sent = Ev(100, CoeLane.Communications, "messages", media: [M("r1", a)]);
            var m1 = Ev(105, CoeLane.Media, "media", media: [M("r2", b)]);
            var m2 = Ev(106, CoeLane.Media, "media", media: [M("r3", b)]);   // the same file in a second event: hashed once with m1
            var links = CoeLinker.Link(G(sent, m1, m2), rules, Utc);
            Assert.Equal(new[] { (sent.Ref, m1.Ref), (sent.Ref, m2.Ref) }, Pairs(links).OrderBy(p => p.Item2.RowId));
            Assert.All(links, l => Assert.Contains("SHA-256", l.Explanation));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void R1_on_the_collected_graph_joins_a_chat_and_a_call_of_one_number_but_never_a_group_and_a_member()
    {
        using var c = new CoeCase();
        using var s = CaseSession.Open(c.Report);
        const long T0 = CoeCase.T0;
        var g = CoeCollector.Collect([s], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [S(T0 + 19000), S(T0 + 21000)], "", "user")], 0, 0));
        static string R(CoeRef r) => $"{r.TableName}#{r.RowId}";
        Assert.Equal(new[] { "get_chat#4 > get_chat#5", "get_chat#6 > get_calls#3" },   // the group's two messages; Mario's sent-only chat and his call
            CoeLinker.Link(g, None with { SameParty = true }, Utc).Select(l => $"{R(l.From)} > {R(l.To)}"));
    }

    [Fact]
    public void R2_marks_a_logged_call_with_no_call_within_60_seconds()
    {
        var rules = None with { DeletedButLogged = true };
        var log = Ev(1000, CoeLane.Device, "call-log");
        var l = Assert.Single(CoeLinker.Link(G(log, Ev(1061, CoeLane.Communications, "calls")), rules, Utc));   // 61 s after
        Assert.Equal((CoeLinkKind.DeletedButLogged, "R2", log.Ref, log.Ref), (l.Kind, l.Rule, l.From, l.To));
        Assert.Contains("60", l.Explanation);
        Assert.Empty(CoeLinker.Link(G(log, Ev(1060, CoeLane.Communications, "calls")), rules, Utc));            // 60 s after
        Assert.Empty(CoeLinker.Link(G(Ev(940, CoeLane.Communications, "calls"), log), rules, Utc));             // 60 s before
        Assert.Single(CoeLinker.Link(G(Ev(939, CoeLane.Communications, "calls"), log), rules, Utc));            // 61 s before
    }

    [Fact]
    public void R2_wants_the_same_kind_and_for_a_notification_the_same_app_on_the_same_device()
    {
        var rules = None with { DeletedButLogged = true };
        var sms = Ev(1000, CoeLane.Device, "sms-log");
        Assert.StartsWith("SMS in the system logs", Assert.Single(CoeLinker.Link(G(sms, Ev(1010, CoeLane.Communications, "calls")), rules, Utc)).Explanation); // sms-log wants "messages"
        Assert.Empty(CoeLinker.Link(G(sms, Ev(1010, CoeLane.Communications, "messages")), rules, Utc));
        var n = Ev(1000, CoeLane.Device, "notification", app: "com.whatsapp");
        Assert.Empty(CoeLinker.Link(G(n, Ev(1030, CoeLane.Communications, "messages", app: "WhatsApp")), rules, Utc));
        Assert.StartsWith("Notification at", Assert.Single(CoeLinker.Link(G(n, Ev(1030, CoeLane.Communications, "messages", app: "Telegram")), rules, Utc)).Explanation);
        Assert.Single(CoeLinker.Link(G(n, Ev(1030, CoeLane.Communications, "messages", app: "WhatsApp", device: 1)), rules, Utc));
        Assert.Empty(CoeLinker.Link(G(Ev(1000, CoeLane.Device, "notification-other", app: "com.android.vending")), rules, Utc));
        Assert.Empty(CoeLinker.Link(G(Ev(1000, CoeLane.Device, "call-log")), CoeRuleSet.Default with { DeletedButLogged = false }, Utc));
    }

    [Fact]
    public void R2_finds_a_communication_at_any_of_its_times_in_the_window()
    {
        var rules = None with { DeletedButLogged = true };
        var sms = Ev(1000, CoeLane.Device, "sms-log");
        var msg = Ev(910, CoeLane.Communications, "messages");                    // Date Sent 910 (the SMSC's clock), Date 1000 (received)
        Assert.Single(CoeLinker.Link(G(msg, sms), rules, Utc));
        Assert.Empty(CoeLinker.Link(G(msg with { OtherTimes = [1000] }, sms), rules, Utc));
    }

    [Fact]
    public void An_excluded_record_loses_its_links_but_R2_still_sees_it()
    {
        var rules = None with { DeletedButLogged = true, SameParty = true };
        var msg = Ev(1000, CoeLane.Communications, "messages", party: "p", app: "WhatsApp");
        var n = Ev(1005, CoeLane.Device, "notification", app: "com.whatsapp");
        var next = Ev(1100, CoeLane.Communications, "messages", party: "p", app: "WhatsApp");   // 95 s after the notification
        var g = G(msg, n, next);
        Assert.Equal(new[] { (msg.Ref, next.Ref) }, Pairs(CoeLinker.Link(g, rules, Utc)));
        Assert.Empty(CoeLinker.Link(g, rules, Utc, [new CoeExclusion(0, "t", msg.Ref.RowId, "x")]));   // hidden, not absent: no R2
        Assert.Equal("R2", Assert.Single(CoeLinker.Link(g with { Events = [n, next] }, rules, Utc)).Rule);  // a record really missing
    }

    [Fact]
    public void R2_claims_no_absence_where_the_graph_does_not_hold_the_whole_window()
    {
        var rules = None with { DeletedButLogged = true };
        var log = Ev(1000, CoeLane.Device, "call-log");
        Assert.Empty(CoeLinker.Link(G([new CoeSegment(0, 1030)], log), rules, Utc));     // a call at 1031..1060 would not be in the graph
        Assert.Single(CoeLinker.Link(G([new CoeSegment(0, 1060)], log), rules, Utc));
        Assert.Empty(CoeLinker.Link(G([new CoeSegment(941, 2000)], log), rules, Utc));
        Assert.Single(CoeLinker.Link(G([new CoeSegment(940, 2000)], log), rules, Utc));
    }

    [Fact]
    public void R2_on_a_truncated_graph_claims_nothing_after_the_last_kept_communication()
    {
        var rules = None with { DeletedButLogged = true };
        var early = Ev(1000, CoeLane.Device, "call-log");                         // ±60 s ends at 1060, before the cut
        var late = Ev(1001, CoeLane.Device, "call-log");                          // ends at 1061: that second may be partly cut
        var anchor = Ev(5000, CoeLane.Communications, "messages") with { IsAnchor = true };  // kept past the cap: no cut of its own
        var g = G(early, late, Ev(1061, CoeLane.Communications, "messages"), anchor);
        Assert.Equal(2, CoeLinker.Link(g, rules, Utc).Count);
        Assert.Equal(new[] { (early.Ref, early.Ref) }, Pairs(CoeLinker.Link(g with { Truncated = true }, rules, Utc)));
        Assert.Empty(CoeLinker.Link(G(early, anchor) with { Truncated = true }, rules, Utc));   // no communication kept but the anchor
    }

    [Fact]
    public void R3_links_a_position_and_an_event_with_a_place_at_the_exact_limits()
    {
        var rules = None with { SamePlace = true };
        var p = Ev(1000, CoeLane.Positions, "location related", where: At(45, 9));
        CoeEvent Near(long t, double lon, CoeLane lane = CoeLane.Communications, int device = 0) =>
            Ev(t, lane, "messages", party: "x", where: At(45, lon), device: device);
        var near = Near(1300, 9.000630);                                                              // ≈ 49,5 m, 300 s
        var l = Assert.Single(CoeLinker.Link(G(p, near), rules, Utc));
        Assert.Equal(("R3", CoeLinkKind.SamePlace, p.Ref, near.Ref, (double?)300), (l.Rule, l.Kind, l.From, l.To, l.Seconds));
        Assert.InRange(l.Meters!.Value, 49, 50);
        Assert.Empty(CoeLinker.Link(G(p, Near(1300, 9.000642)), rules, Utc));                         // ≈ 50,5 m
        Assert.Empty(CoeLinker.Link(G(p, Near(1301, 9.000630)), rules, Utc));                         // 301 s
        var before = Near(700, 9.000630);                                                             // 300 s before: earlier → later
        Assert.Equal(new[] { (before.Ref, p.Ref) }, Pairs(CoeLinker.Link(G(p, before), rules, Utc)));
        Assert.Empty(CoeLinker.Link(G(p, Near(1000, 9, CoeLane.Positions)), rules, Utc));            // two positions: never
        Assert.Empty(CoeLinker.Link(G(p, Near(1000, 9, device: 1)), rules, Utc));                    // other device: R7 (P4)
    }

    [Fact]
    public void R4_unlock_then_foreground_then_communication_at_30_and_31_seconds()
    {
        var rules = None with { Sequence = true };
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var fg = Ev(1030, CoeLane.Device, "app-foreground", app: "com.whatsapp");                          // 30 s
        var late = Ev(1061, CoeLane.Communications, "messages", app: "WhatsApp");                         // 31 s after fg
        var l = Assert.Single(CoeLinker.Link(G(unlock, fg, late), rules, Utc));
        Assert.Equal(("R4", CoeLinkKind.Sequence, unlock.Ref, fg.Ref, (double?)30), (l.Rule, l.Kind, l.From, l.To, l.Seconds));
        Assert.Contains("30", l.Explanation);
        Assert.Contains("Screen unlock", l.Explanation);
        var msg = Ev(1060, CoeLane.Communications, "messages", app: "WhatsApp");                          // 30 s after fg
        Assert.Equal(new[] { (unlock.Ref, fg.Ref), (fg.Ref, msg.Ref) }, Pairs(CoeLinker.Link(G(unlock, fg, msg), rules, Utc)));
        Assert.Empty(CoeLinker.Link(G(unlock, Ev(1031, CoeLane.Device, "app-foreground", app: "com.whatsapp"), msg), rules, Utc)); // fg 31 s after
    }

    [Fact]
    public void R4_second_step_needs_the_same_app_and_each_link_appears_once()
    {
        var rules = None with { Sequence = true };
        var on = Ev(990, CoeLane.Device, "screen-on");
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var fg = Ev(1010, CoeLane.Device, "app-foreground", app: "org.telegram.messenger");
        var wa = Ev(1020, CoeLane.Communications, "messages", app: "WhatsApp");
        Assert.Equal(new[] { (on.Ref, fg.Ref), (unlock.Ref, fg.Ref) }, Pairs(CoeLinker.Link(G(on, unlock, fg, wa), rules, Utc)));
        var tg = Ev(1020, CoeLane.Communications, "messages", app: "Telegram");
        Assert.Single(CoeLinker.Link(G(on, unlock, fg, tg), rules, Utc), l => l.From == fg.Ref);         // reached from two starts, linked once
    }

    [Fact]
    public void R8_notification_foreground_sent_reply_at_30_and_31_seconds()
    {
        var rules = None with { CausedBy = true };
        var n = Ev(1000, CoeLane.Device, "notification", app: "com.whatsapp");
        var fg = Ev(1030, CoeLane.Device, "app-foreground", app: "com.whatsapp");
        var recv = Ev(1035, CoeLane.Communications, "messages", app: "WhatsApp");
        var reply = Ev(1060, CoeLane.Communications, "messages", sent: true, app: "WhatsApp");
        var links = CoeLinker.Link(G(n, fg, recv, reply), rules, Utc);
        Assert.All(links, l => Assert.Equal(("R8", CoeLinkKind.CausedBy), (l.Rule, l.Kind)));
        Assert.Equal(new[] { (n.Ref, fg.Ref), (fg.Ref, reply.Ref) }, Pairs(links));                       // the received message is skipped
        Assert.Contains("30", links[1].Explanation);
        Assert.Single(CoeLinker.Link(G(n, fg, recv, Ev(1061, CoeLane.Communications, "messages", sent: true, app: "WhatsApp")), rules, Utc)); // reply 31 s after
        Assert.Empty(CoeLinker.Link(G(n, Ev(1031, CoeLane.Device, "app-foreground", app: "com.whatsapp"), reply), rules, Utc));           // fg 31 s after
        Assert.Empty(CoeLinker.Link(G(n, Ev(1010, CoeLane.Device, "app-foreground", app: "com.android.chrome"), reply), rules, Utc));    // other app
    }

    [Fact]
    public void R8_follows_signal_by_its_package()
    {
        var n = Ev(1000, CoeLane.Device, "notification", app: "org.thoughtcrime.securesms");
        var fg = Ev(1010, CoeLane.Device, "app-foreground", app: "org.thoughtcrime.securesms");
        var reply = Ev(1020, CoeLane.Communications, "messages", sent: true, app: "Signal");
        Assert.Equal(new[] { (n.Ref, fg.Ref), (fg.Ref, reply.Ref) }, Pairs(CoeLinker.Link(G(n, fg, reply), None with { CausedBy = true }, Utc)));
    }

    [Fact]
    public void R4_and_R8_link_by_app_only_when_both_apps_are_known()
    {
        var r8 = None with { CausedBy = true };
        var n = Ev(1000, CoeLane.Device, "notification", app: "com.whatsapp");
        var fg = Ev(1005, CoeLane.Device, "app-foreground");                                              // no package in the row
        var tg = Ev(1010, CoeLane.Communications, "messages", sent: true, app: "Telegram");
        Assert.Empty(CoeLinker.Link(G(n, fg, tg), r8, Utc));
        Assert.Empty(CoeLinker.Link(G(Ev(1000, CoeLane.Device, "notification"),
            Ev(1005, CoeLane.Device, "app-foreground", app: "com.android.chrome")), r8, Utc));               // notification of no app
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var r4 = None with { Sequence = true };
        Assert.Equal(new[] { (unlock.Ref, fg.Ref) }, Pairs(CoeLinker.Link(G(unlock, fg, tg), r4, Utc)));
        var wa = Ev(1005, CoeLane.Device, "app-foreground", app: "com.whatsapp");
        Assert.Equal(new[] { (unlock.Ref, wa.Ref) }, Pairs(CoeLinker.Link(G(unlock, wa, Ev(1010, CoeLane.Communications, "messages")), r4, Utc))); // message of no app
        var w4b = Ev(1010, CoeLane.Device, "app-foreground", app: "com.whatsapp.w4b");                     // WhatsApp Business is another app
        Assert.Empty(CoeLinker.Link(G(n, w4b, Ev(1020, CoeLane.Communications, "messages", sent: true, app: "WhatsApp")), r8, Utc));
        var jelly = Ev(1005, CoeLane.Device, "app-foreground", app: "org.lineageos.jelly");                // "line" in a part is not the app Line
        Assert.Equal(new[] { (unlock.Ref, jelly.Ref) },
            Pairs(CoeLinker.Link(G(unlock, jelly, Ev(1010, CoeLane.Communications, "messages", app: "Line")), r4, Utc)));
    }

    [Fact]
    public void R4_and_R8_go_forward_in_time_on_one_device()
    {
        var r4 = None with { Sequence = true };
        var unlock = Ev(1000, CoeLane.Device, "unlock");
        var fg = Ev(1010, CoeLane.Device, "app-foreground", app: "com.whatsapp");
        Assert.Empty(CoeLinker.Link(G(Ev(990, CoeLane.Device, "app-foreground", app: "com.whatsapp"), unlock), r4, Utc));   // fg before the unlock
        Assert.Equal(new[] { (unlock.Ref, fg.Ref) },
            Pairs(CoeLinker.Link(G(unlock, Ev(1005, CoeLane.Communications, "messages", app: "WhatsApp"), fg), r4, Utc))); // message before the fg
        Assert.Empty(CoeLinker.Link(G(unlock, Ev(1010, CoeLane.Device, "app-foreground", app: "com.whatsapp", device: 1)), r4, Utc)); // fg on device 1
        Assert.Equal(new[] { (unlock.Ref, fg.Ref) },
            Pairs(CoeLinker.Link(G(unlock, fg, Ev(1020, CoeLane.Communications, "messages", app: "WhatsApp", device: 1)), r4, Utc))); // message on device 1
        var n = Ev(1000, CoeLane.Device, "notification", app: "com.whatsapp");
        var chrome = Ev(1005, CoeLane.Device, "app-foreground", app: "com.android.chrome");
        Assert.Equal(new[] { (n.Ref, fg.Ref) }, Pairs(CoeLinker.Link(G(n, chrome, fg), None with { CausedBy = true }, Utc))); // past another app's fg
    }

    [Fact]
    public void R5_links_a_message_and_a_media_event_by_reference_by_file_and_by_content()
    {
        var rules = None with { SameMedia = true };
        var msg = Ev(100, CoeLane.Communications, "messages", media: [M("r1", @"C:\case\a.jpg")]);
        Assert.Equal("R5", Assert.Single(CoeLinker.Link(G(msg, Ev(105, CoeLane.Media, "media", media: [M("r1")])), rules, Utc)).Rule);
        Assert.Single(CoeLinker.Link(G(msg, Ev(105, CoeLane.Media, "media", media: [M("r9", @"C:\CASE\A.JPG")])), rules, Utc)); // own ref, same file
        Assert.Empty(CoeLinker.Link(G(Ev(100, CoeLane.Media, "media", media: [M("r1")]), Ev(105, CoeLane.Media, "media", media: [M("r1")])), rules, Utc));
        var dir = Directory.CreateTempSubdirectory("coe").FullName;
        try
        {
            string F(string name, byte[] bytes) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, bytes); return p; }
            var sent = Ev(100, CoeLane.Communications, "messages", media: [M("r1", F("a.jpg", [1, 2, 3]))]);
            var same = Ev(105, CoeLane.Media, "media", media: [M("r2", F("b.jpg", [1, 2, 3]))]);
            var other = Ev(106, CoeLane.Media, "media", media: [M("r3", F("c.jpg", [1, 2, 4]))]);
            var l = Assert.Single(CoeLinker.Link(G(sent, same, other), rules, Utc));
            Assert.Equal((sent.Ref, same.Ref, (double?)5), (l.From, l.To, l.Seconds));
            Assert.Contains("3", l.Explanation);                                                   // the size in bytes
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void R5_links_the_same_file_in_two_messages_forwarded_on_one_phone_or_held_by_two_phones()
    {
        var rules = None with { SameMedia = true };
        var received = Ev(100, CoeLane.Communications, "messages", media: [M("r1", "/sdcard/WhatsApp/Media/IMG-1.jpg")]);
        var forwarded = Ev(160, CoeLane.Communications, "messages", media: [M("r1", "/sdcard/WhatsApp/Media/IMG-1.jpg")]);
        Assert.Equal((received.Ref, forwarded.Ref), Assert.Single(Pairs(CoeLinker.Link(G(received, forwarded), rules, Utc))));
        var dir = Directory.CreateTempSubdirectory("coe").FullName;
        try
        {
            string F(string name) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, [3, 1, 4]); return p; }
            var onA = Ev(100, CoeLane.Communications, "messages", media: [M("r1", F("a.jpg"))]);
            var onB = Ev(101, CoeLane.Communications, "messages", media: [M("r2", F("b.jpg"))], device: 1);
            Assert.Contains("SHA-256", Assert.Single(CoeLinker.Link(G(onA, onB), rules, Utc)).Explanation);   // the same photo in the chat of two phones
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void R5_links_a_record_naming_the_file_only_by_its_shared_storage_path_on_the_same_phone()
    {
        var rules = None with { SameMedia = true };
        static MediaRef P(string id, string path) => new(id, Path.GetFileName(path), null, path, null, null, "m", "a");
        var msg = Ev(100, CoeLane.Communications, "messages", media: [P("r1", "Dump/data/media/0/WhatsApp/Media/IMG-1.jpg")]);
        var files = Ev(200, CoeLane.Device, "file", media: [P("path:1", "/storage/emulated/0/WhatsApp/Media/IMG-1.jpg")]);
        var photos = Ev(300, CoeLane.Media, "media", media: [P("path:2", "/sdcard/WhatsApp/Media/IMG-1.jpg")]);
        // the message with each record; the two records of the phone stay apart
        Assert.Equal([(msg.Ref, files.Ref), (msg.Ref, photos.Ref)], Pairs(CoeLinker.Link(G(msg, files, photos), rules, Utc)));
        // another phone, another Android user of the phone: not the same file
        Assert.Empty(CoeLinker.Link(G(msg, Ev(200, CoeLane.Device, "file", media: [P("path:3", "/storage/emulated/0/WhatsApp/Media/IMG-1.jpg")], device: 1)), rules, Utc));
        Assert.Empty(CoeLinker.Link(G(msg, Ev(200, CoeLane.Device, "file", media: [P("path:4", "/storage/emulated/10/WhatsApp/Media/IMG-1.jpg")])), rules, Utc));
        Assert.Equal("0/DCIM/a.jpg", CoeLinker.SharedPath(@"C:\x\data\media\0\DCIM\a.jpg"));
        Assert.Null(CoeLinker.SharedPath("/data/data/com.whatsapp/databases/msgstore.db"));
        Assert.Null(CoeLinker.SharedPath("https://example.com/sdcard/a.jpg"));
        // Files by Google: the root in one cell, the path under it in another; a URL and a bare name are not paths
        Assert.Equal(["/storage/emulated/0/DCIM/Camera/a.jpg"], CoeCollector.FilePaths(["/storage/emulated/0", "DCIM/Camera/a.jpg", "a.jpg", "image/jpeg"]));
        Assert.Equal(["/sdcard/Download/b.mp4"], CoeCollector.FilePaths(["/sdcard/Download/b.mp4", "https://example.com/b.mp4", "/data/data/x/databases/y.db"]));
    }

    [Fact]
    public void R5_by_reference_or_path_stays_on_one_device_by_content_it_crosses_devices()
    {
        var rules = None with { SameMedia = true };
        var msg = Ev(100, CoeLane.Communications, "messages", media: [M("r1", "/sdcard/DCIM/IMG_0001.jpg")]);
        Assert.Empty(CoeLinker.Link(G(msg, Ev(105, CoeLane.Media, "media", media: [M("r1")], device: 1)), rules, Utc));   // LAVA's id: a hash of the path
        Assert.Empty(CoeLinker.Link(G(msg, Ev(105, CoeLane.Media, "media", media: [M("r9", "/sdcard/DCIM/IMG_0001.jpg")], device: 1)), rules, Utc));
        var dir = Directory.CreateTempSubdirectory("coe").FullName;
        try
        {
            string F(string name) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, [7, 8, 9]); return p; }
            var sent = Ev(100, CoeLane.Communications, "messages", media: [M("r1", F("a.jpg"))]);
            var other = Ev(105, CoeLane.Media, "media", media: [M("r2", F("b.jpg"))], device: 1);
            Assert.Contains("SHA-256", Assert.Single(CoeLinker.Link(G(sent, other), rules, Utc)).Explanation);        // the same bytes: true on any device
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void R5_ties_two_phones_by_the_hash_the_app_stored_also_with_no_copy_in_the_report()
    {
        var rules = None with { SameMedia = true };
        var sent = Ev(100, CoeLane.Communications, "messages") with { AppHash = "q83vEjRWeJA=" };
        var got = Ev(102, CoeLane.Communications, "messages", device: 1) with { AppHash = "q83vEjRWeJA=" };
        var other = Ev(103, CoeLane.Communications, "messages", device: 1) with { AppHash = "AQI=" };
        var l = Assert.Single(CoeLinker.Link(G(sent, got, other, Ev(104, CoeLane.Communications, "messages")), rules, Utc));
        Assert.Equal((sent.Ref, got.Ref, "R5"), (l.From, l.To, l.Rule));
        Assert.Contains("q83vEjRWeJA=", l.Explanation);
        Assert.Contains("not computed by LEXIS", l.Explanation);
    }

    [Fact]
    public void Linking_the_collected_CoeCase_graph_gives_exact_links_per_rule()
    {
        using var c = new CoeCase();
        using var s = CaseSession.Open(c.Report);
        const long T0 = CoeCase.T0;
        var g = CoeCollector.Collect([s], new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, [S(T0 - 3600), S(T0 + 3600)], "", "user")], 0, 0));
        static string R(CoeRef r) => $"{r.TableName}#{r.RowId}";
        Assert.Equal(new[]
        {
            "R4 get_logcat#2 > get_logcat#3", // unlock (T0-110) → foreground (T0-85), 25 s; screen on (T0-120) is 35 s away
            "R8 get_notif#1 > get_logcat#3",  // notification (T0-100) → foreground, 15 s; the sent message (T0) is 85 s later: no second link
            "R4 get_logcat#3 > get_chat#1",   // foreground → chat 1 (T0-60), 25 s, com.whatsapp ~ WhatsApp
            "R1 get_chat#1 > get_chat#2",     // party tel:331111111
            "R1 get_chat#2 > get_calls#1",    // the call to the same number (T0+300)
            "R5 get_chat#2 > get_gallery#1",  // bbb.jpg: other file, same bytes
            "R5 get_chat#2 > get_gallery#2",  // aaa.jpg: the same file under the gallery's own reference ref3
        }, CoeLinker.Link(g, CoeRuleSet.Default, Utc).Select(l => $"{l.Rule} {R(l.From)} > {R(l.To)}"));
        // no R2: the notification has chat 1 (WhatsApp) 40 s later; no R3: only the two GPS points have a place
    }

    const string OwnerA = "tel:330000000", OwnerB = "tel:331111111";

    static CoeEvent Msg(long t, int device, bool sent, string party, string text = "ciao", string kind = "messages", RecoveryKind rec = RecoveryKind.None)
        => new(new CoeRef(device, "chat", ++_row, "ts"), t, CoeLane.Communications, kind, text, party, party, sent, rec, "", null, [], "WhatsApp", false);

    /// <summary>Device 0 (A) owned by OwnerA, device 1 (B) by OwnerB.</summary>
    static CoeGraph Two(params CoeEvent[] ev) =>
        G(ev) with { Owners = [new HashSet<string> { OwnerA }, new HashSet<string> { OwnerB }], Names = ["A", "B"] };

    static readonly CoeRuleSet R6 = None with { OtherSide = true };

    [Fact]
    public void R6_links_a_sent_message_to_its_other_side_on_the_other_device()
    {
        var sent = Msg(1000, 0, true, OwnerB, rec: RecoveryKind.Deleted);
        var got = Msg(1003, 1, false, OwnerA);
        var other = Msg(1001, 1, false, OwnerA, text: "altro");                     // another text: not this message
        var l = Assert.Single(CoeLinker.Link(Two(sent, got, other), R6, Utc));
        Assert.Equal((sent.Ref, got.Ref, "R6", CoeLinkKind.OtherSide, (double?)3), (l.From, l.To, l.Rule, l.Kind, l.Seconds));
        Assert.Contains("A", l.Explanation);
        Assert.Contains("B", l.Explanation);
        Assert.Contains(ConversationBuilder.LabelOf(RecoveryKind.Deleted, ""), l.Explanation);
        Assert.Empty(CoeLinker.Link(G(sent, got), R6, Utc));                         // no owners known: no other side
        Assert.Empty(CoeLinker.Link(Two(sent, got), None, Utc));                     // the rule off
    }

    [Fact]
    public void R6_links_a_group_message_to_its_other_side_on_each_member_device()
    {
        const string Group = "1-2@g.us", OwnerC = "tel:332222222";
        var sent = Msg(1000, 0, true, Group);
        var fromThird = Msg(1001, 1, false, Group) with { From = "tel:339999999" };   // the same text from another member
        var onB = Msg(1002, 1, false, Group) with { From = OwnerA };
        var onC = Msg(1004, 2, false, Group) with { From = OwnerA };
        var g = G(sent, fromThird, onB, onC) with
            { Owners = [new HashSet<string> { OwnerA }, new HashSet<string> { OwnerB }, new HashSet<string> { OwnerC }], Names = ["A", "B", "C"] };
        var links = CoeLinker.Link(g, R6, Utc);
        Assert.Equal([(sent.Ref, onB.Ref), (sent.Ref, onC.Ref)], Pairs(links));
        Assert.Contains("in the group", links[0].Explanation);
        Assert.Empty(CoeLinker.Link(g with { Events = [sent, Msg(1002, 1, false, "3-4@g.us") with { From = OwnerA }] }, R6, Utc)); // another group
    }

    [Fact]
    public void R6_needs_the_other_direction_the_owners_and_the_tolerance()
    {
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1003, 1, true, OwnerA)), R6, Utc));          // both sent
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, "tel:339999999"), Msg(1003, 1, false, OwnerA)), R6, Utc)); // A wrote to a third
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1003, 1, false, "tel:339999999")), R6, Utc)); // B got it from a third
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1003, 0, false, OwnerA)), R6, Utc));         // same device
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1121, 1, false, OwnerA)), R6, Utc));         // beyond ±120 s
        Assert.Single(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(880, 1, false, OwnerA)), R6, Utc));         // at the limit, B's clock behind
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1003, 1, false, OwnerA, kind: "calls")), R6, Utc)); // a message is no call
        Assert.Single(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB, "x", "calls"), Msg(1003, 1, false, OwnerA, "y", "calls")), R6, Utc)); // calls: no text
    }

    [Fact]
    public void R6_leaves_out_a_number_both_devices_own()
    {
        // one SIM moved from one phone to the other (seen on a real case): a call to that number on A, one from it on B
        const string Shared = "tel:332222222";
        var g = G(Msg(1000, 0, true, Shared, "x", "calls"), Msg(1003, 1, false, Shared, "y", "calls")) with
            { Owners = [new HashSet<string> { OwnerA, Shared }, new HashSet<string> { OwnerB, Shared }], Names = ["A", "B"] };
        Assert.Empty(CoeLinker.Link(g, R6, Utc));
    }

    [Fact]
    public void R6_pairs_the_nearest_first_and_each_event_once()
    {
        var (a1, a2) = (Msg(1000, 0, true, OwnerB), Msg(1010, 0, true, OwnerB));
        var (b1, b2) = (Msg(1009, 1, false, OwnerA), Msg(1030, 1, false, OwnerA));
        Assert.Equal(new[] { (a1.Ref, b2.Ref), (a2.Ref, b1.Ref) }, Pairs(CoeLinker.Link(Two(a1, a2, b1, b2), R6, Utc)));
    }

    [Fact]
    public void R6_compares_the_whole_text_and_pairs_two_media_messages_with_none()
    {
        var head = new string('x', 119) + "…";   // the lanes' label, cut: the same for both
        var sent = Msg(1000, 0, true, OwnerB, head) with { Text = new string('x', 130) + " alle 8" };
        var got = Msg(1003, 1, false, OwnerA, head) with { Text = new string('x', 130) + " alle 9" };
        Assert.Empty(CoeLinker.Link(Two(sent, got), R6, Utc));                                    // same first characters, another message
        Assert.Single(CoeLinker.Link(Two(sent, got with { Text = sent.Text }), R6, Utc));
        // a photo with no caption: each app labels it its own way, the media on both sides says it is one message
        var photoA = Msg(2000, 0, true, OwnerB, "IMG_1.jpg") with { Media = [M("r1")] };
        var photoB = Msg(2002, 1, false, OwnerA, "photo") with { Media = [M("r2")] };
        Assert.Single(CoeLinker.Link(Two(photoA, photoB), R6, Utc));
        Assert.Empty(CoeLinker.Link(Two(photoA, photoB with { Media = [] }), R6, Utc));
    }

    [Fact]
    public void R6_pairs_a_recovered_text_cut_short_with_the_whole_one_and_says_it()
    {
        var whole = "ci vediamo domani alle otto davanti alla stazione";
        var sent = Msg(1000, 0, true, OwnerB, whole[..30], rec: RecoveryKind.Deleted) with { Text = whole[..30] + "…" };
        var got = Msg(1003, 1, false, OwnerA, whole) with { Text = whole };
        var l = Assert.Single(CoeLinker.Link(Two(sent, got), R6, Utc));
        Assert.Contains(Loc.T("the recovered text is cut short: its {0} characters are the start of the other side's {1}", 30, whole.Length), l.Explanation);
        // both live, too short, or not the start: no pair
        Assert.Empty(CoeLinker.Link(Two(sent with { Recovery = RecoveryKind.None }, got), R6, Utc));
        Assert.Empty(CoeLinker.Link(Two(sent with { Text = whole[..12] }, got), R6, Utc));
        Assert.Empty(CoeLinker.Link(Two(sent with { Text = whole[5..40] }, got), R6, Utc));
    }

    static readonly CoeRuleSet R9 = None with { CommonParty = true };
    const string Third = "tel:332222222";

    [Fact]
    public void R9_links_the_first_communication_with_a_common_contact_on_each_device()
    {
        var (a1, a2) = (Msg(1000, 0, true, Third), Msg(1500, 0, false, Third));
        var b1 = Msg(1200, 1, false, Third, text: "altro");                           // no need for the same text: it is the contact that is common
        var l = Assert.Single(CoeLinker.Link(Two(a1, a2, b1), R9, Utc));
        Assert.Equal((a1.Ref, b1.Ref, "R9", CoeLinkKind.CommonParty, (double?)200), (l.From, l.To, l.Rule, l.Kind, l.Seconds));
        Assert.Contains("200 s", l.Explanation);
        Assert.Contains("not proof", l.Explanation);
        Assert.Empty(CoeLinker.Link(Two(a1, a2, b1), None, Utc));                      // the rule off
        Assert.Empty(CoeLinker.Link(G(a1, a2, b1), R9, Utc));                          // one device, or owners not read: no common contact
        Assert.True(CoeRuleSet.Default.CommonParty);
    }

    [Fact]
    public void R9_leaves_out_the_owners_a_name_alone_and_a_contact_of_one_device()
    {
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, OwnerB), Msg(1003, 1, true, OwnerB)), R9, Utc));          // B itself: R6's matter
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, "chat|Mario"), Msg(1003, 1, false, "chat|Mario")), R9, Utc)); // a name, no identifier
        Assert.Empty(CoeLinker.Link(Two(Msg(1000, 0, true, Third), Msg(1003, 0, false, Third)), R9, Utc));           // on one device only
        Assert.Empty(CoeLinker.Link(Two(Ev(1000, CoeLane.Device, "notification", Third), Ev(1003, CoeLane.Device, "notification", Third, device: 1)), R9, Utc)); // no communication
    }

    [Fact]
    public void R9_chains_three_devices_in_the_order_of_their_first_contact()
    {
        var (c, a, b) = (Msg(900, 2, false, Third), Msg(1000, 0, true, Third), Msg(1200, 1, false, Third));
        var g = G(a, b, c) with { Owners = [new HashSet<string> { OwnerA }, new HashSet<string> { OwnerB }, new HashSet<string>()], Names = ["A", "B", "C"] };
        Assert.Equal(new[] { (c.Ref, a.Ref), (a.Ref, b.Ref) }, Pairs(CoeLinker.Link(g, R9, Utc)));
    }

    [Fact]
    public void R9_says_when_the_own_accounts_of_a_device_were_not_found()
    {
        var (a, b) = (Msg(1000, 0, true, Third), Msg(1200, 1, false, Third));
        Assert.DoesNotContain("own accounts", Assert.Single(CoeLinker.Link(Two(a, b), R9, Utc)).Explanation);
        // B's own accounts not read: Third can be B itself, and the link says so
        var g = Two(a, b) with { Owners = [new HashSet<string> { OwnerA }, new HashSet<string>()] };
        Assert.EndsWith(" · own accounts not found for B: the contact can be the own account of one of these devices",
            Assert.Single(CoeLinker.Link(g, R9, Utc)).Explanation);
    }

    static CoeExclusion Excl(CoeEvent e) => new(e.Ref.Device, e.Ref.TableName, e.Ref.RowId, "x");

    [Fact]
    public void R6_and_R9_choose_among_the_records_left_when_the_examiner_excluded_one()
    {
        // R6: one message twice on A (live and recovered): the nearer copy takes the pair, and leaves it to the other when excluded
        var (far, near, got) = (Msg(1000, 0, true, OwnerB), Msg(1002, 0, true, OwnerB), Msg(1003, 1, false, OwnerA));
        var g = Two(far, near, got);
        Assert.Equal(new[] { (near.Ref, got.Ref) }, Pairs(CoeLinker.Link(g, R6, Utc)));
        Assert.Equal(new[] { (far.Ref, got.Ref) }, Pairs(CoeLinker.Link(g, R6, Utc, [Excl(near)])));
        Assert.Empty(CoeLinker.Link(g, R6, Utc, [Excl(got)]));                      // the only other side

        // R9: the first communication with the contact on A excluded: A's next one is linked
        var (a1, a2, b1) = (Msg(2000, 0, true, Third), Msg(2500, 0, false, Third), Msg(2200, 1, false, Third));
        g = Two(a1, a2, b1);
        Assert.Equal(new[] { (a1.Ref, b1.Ref) }, Pairs(CoeLinker.Link(g, R9, Utc)));
        Assert.Equal(new[] { (b1.Ref, a2.Ref) }, Pairs(CoeLinker.Link(g, R9, Utc, [Excl(a1)])));
        Assert.Empty(CoeLinker.Link(g, R9, Utc, [Excl(b1)]));                       // nothing left on B
    }

    [Fact]
    public void R6_reads_one_text_alike_whatever_its_line_ends_the_spaces_around_it_and_the_form_of_its_accents()
    {
        var sent = Msg(1000, 0, true, OwnerB, "a") with { Text = "Ci vediamo\r\nalle otto, perché no " };   // CRLF, a space after, the accent composed
        var got = Msg(1003, 1, false, OwnerA, "b") with { Text = "Ci vediamo\nalle otto, perché no" };      // LF, the letter and its accent
        Assert.Single(CoeLinker.Link(Two(sent, got), R6, Utc));
        Assert.Empty(CoeLinker.Link(Two(sent, got with { Text = "Ci vediamo\nalle nove, perché no" }), R6, Utc));   // another text
    }

    static CoeEvent Pos(long t, int device, double lat) => Ev(t, CoeLane.Positions, "location related", where: At(lat, 9.0), device: device);
    static readonly CoeRuleSet R7 = None with { CoPresent = true };

    [Fact]
    public void R7_chains_the_positions_of_devices_together_in_one_place()
    {
        var (p0, p1, p2) = (Pos(1000, 0, 45.0), Pos(1060, 1, 45.0003), Pos(1120, 2, 45.0006));   // about 33 m apart in turn
        var links = CoeLinker.Link(G(p0, p1, p2), R7, Utc);
        Assert.Equal(new[] { (p0.Ref, p1.Ref), (p1.Ref, p2.Ref) }, Pairs(links));
        Assert.All(links, l => Assert.Equal(("R7", CoeLinkKind.SamePlace), (l.Rule, l.Kind)));
        Assert.Equal((double?)60, links[0].Seconds);
        Assert.InRange(links[0].Meters!.Value, 30, 36);
        Assert.Contains("3", links[0].Explanation);                                   // three devices in the group
    }

    [Fact]
    public void R7_needs_two_devices_within_the_radius_and_the_window()
    {
        Assert.Empty(CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1060, 0, 45.0003)), R7, Utc));   // one device
        Assert.Empty(CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1301, 1, 45.0003)), R7, Utc));   // 301 s apart
        Assert.Empty(CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1060, 1, 45.001)), R7, Utc));    // about 111 m apart
        Assert.Single(CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1300, 1, 45.0003)), R7, Utc));  // at the limit
    }

    [Fact]
    public void R7_says_when_two_positions_at_the_same_second_are_probably_one_record_copied()
    {
        const string copied = "probably one record copied";
        var same = CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1000, 1, 45.0)), R7, Utc);   // a synced place, a location sent in a chat
        Assert.Contains(copied, Assert.Single(same).Explanation);
        var apart = CoeLinker.Link(G(Pos(1000, 0, 45.0), Pos(1060, 1, 45.0)), R7, Utc);
        Assert.DoesNotContain(copied, Assert.Single(apart).Explanation);
    }

    [Fact]
    public void Layouts_saved_before_R6_and_R7_get_their_defaults()
    {
        var r = CoeLayout.Parse("""{"rules":{"same_party":false,"sequence_seconds":10}}""").Rules!;
        Assert.Equal((false, 10, true, 120, true, 100.0, 300), (r.SameParty, r.SequenceSeconds, r.OtherSide, r.OtherSideSeconds, r.CoPresent, r.CoPresentMeters, r.CoPresentSeconds));
    }
}
