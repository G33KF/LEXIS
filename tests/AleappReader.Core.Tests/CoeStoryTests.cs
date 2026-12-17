using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeStoryTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    const CoeLane Comm = CoeLane.Communications, Dev = CoeLane.Device, Pos = CoeLane.Positions;
    static int _row;

    static CoeEvent Ev(long t, CoeLane lane, string kind, string party = "", bool sent = false, int device = 0, string app = "",
        string label = "", GeoPoint? where = null)
        => new(new CoeRef(device, "t", ++_row, "ts"), t, lane, kind, label == "" ? kind : label, party, party, sent, RecoveryKind.None, "",
               where, [], app, false);

    static CoeGraph G(IReadOnlyList<IReadOnlySet<string>>? owners, params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100000"], "", "user")], 0, 0), [0, 1], [new CoeSegment(0, 100000)],
            ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false) { Owners = owners ?? [] };
    static CoeGraph G(params CoeEvent[] ev) => G(null, ev);

    static CoeStory Story(CoeGraph g, params CoeLink[] links) => CoeStoryBuilder.Build(g, links, CoeRuleSet.Default, ["Phone A", "Phone B"], Utc);
    static CoeLink L(CoeEvent a, CoeEvent b, CoeLinkKind kind) => new(a.Ref, b.Ref, kind, "", "", null, null);
    static CoeStep Conv(CoeStory s) => s.Steps.Single(x => x.Kind == CoeStepKind.Conversation);
    static GeoPoint At(double lat, double lon) => new(lat, lon, "a", "t", 0, "", "");

    [Fact]
    public void E1_groups_one_partys_communications_with_gaps_up_to_ten_minutes()
    {
        var a = Ev(1000, Comm, "messages", "p", sent: true);
        var b = Ev(1500, Comm, "messages", "p");
        var c = Ev(2101, Comm, "messages", "p");        // 601 s after b: a new step
        var d = Ev(1200, Comm, "calls", "q");
        var conv = Story(G(a, b, c, d)).Steps.Where(x => x.Kind == CoeStepKind.Conversation).ToList();
        Assert.Equal(new[] { new[] { a.Ref, b.Ref }, new[] { d.Ref }, new[] { c.Ref } }, conv.Select(x => x.Events.Select(e => e.Ref).ToArray()));
        Assert.Equal(new[] { 1, 2, 3 }, conv.Select(x => x.Number));
        Assert.All(conv, x => Assert.Equal(("E1", CoeStrength.Recorded, true), (x.Rule, x.Strength, x.IsUser)));
        Assert.Equal((1000L, 1500L), (conv[0].From, conv[0].To));
    }

    [Fact]
    public void Two_devices_sharing_one_message_are_one_step_and_an_owner_is_the_devices_column()
    {
        var owners = new List<IReadOnlySet<string>> { new HashSet<string> { "tel:a" }, new HashSet<string> { "tel:b" } };
        var sent = Ev(1000, Comm, "messages", "tel:b", sent: true, device: 0);
        var recv = Ev(1010, Comm, "messages", "tel:a", device: 1);
        var s = Story(G(owners, sent, recv), L(sent, recv, CoeLinkKind.OtherSide));
        var step = Assert.Single(s.Steps);
        Assert.Equal(new[] { sent.Ref, recv.Ref }, step.Events.Select(e => e.Ref));
        Assert.Equal(new[] { "d0", "d1" }, step.People);
        Assert.Equal(new[] { "d0", "d1" }, s.People.Select(p => p.Key));   // no party column: both parties are devices of the case
        Assert.Equal(("Phone B", 1), (s.People[1].Shown, s.People[1].Device));
    }

    [Fact]
    public void The_same_chat_on_two_devices_is_one_step_only_when_they_hold_the_same_message()
    {
        // one account on two phones: both record the message to tel:c at the same second
        var a = Ev(1000, Comm, "messages", "tel:c", sent: true, device: 0) with { Text = "ciao" };
        var b = Ev(1000, Comm, "messages", "tel:c", sent: true, device: 1) with { Text = "ciao" };
        var c = Ev(1100, Comm, "messages", "tel:c", device: 1) with { Text = "dopo" };
        var step = Assert.Single(Story(G(a, b, c)).Steps);
        Assert.Equal(new[] { a.Ref, b.Ref, c.Ref }, step.Events.Select(e => e.Ref));
        // same party, no message in common: two steps
        var d = Ev(1000, Comm, "messages", "tel:c", sent: true, device: 0) with { Text = "uno" };
        var e = Ev(1000, Comm, "messages", "tel:c", sent: true, device: 1) with { Text = "altro" };
        Assert.Equal(2, Story(G(d, e)).Steps.Count);
        // a group message with no text (a media with no caption) received on two phones: one step; with no party, two
        var f = Ev(1000, Comm, "messages", "grp", device: 0);
        var h = Ev(1000, Comm, "messages", "grp", device: 1);
        Assert.Single(Story(G(f, h)).Steps);
        Assert.Equal(2, Story(G(Ev(1000, Comm, "messages", "", device: 0), Ev(1000, Comm, "messages", "", device: 1))).Steps.Count);
        Assert.Equal(("+391234567", "Mario"), (CoeStoryText.Readable("391234567@s.whatsapp.net"), CoeStoryText.Readable("Mario")));
    }

    [Fact]
    public void Parties_follow_the_devices_most_steps_first()
    {
        var s = Story(G(Ev(1000, Comm, "calls", "x"), Ev(2000, Comm, "calls", "y"), Ev(4000, Comm, "calls", "y")));
        Assert.Equal(new[] { "d0", "d1", "y", "x" }, s.People.Select(p => p.Key));
        Assert.Equal(-1, s.People[2].Device);
    }

    [Fact]
    public void E2_joins_a_media_and_the_messages_carrying_it_and_leaves_them_out_of_the_conversation()
    {
        var photo = Ev(1000, CoeLane.Media, "media");
        var msg = Ev(1005, Comm, "messages", "p", sent: true);
        var other = Ev(1100, Comm, "messages", "p");
        var s = Story(G(photo, msg, other), L(photo, msg, CoeLinkKind.SameMedia));
        Assert.Equal(new[] { (CoeStepKind.File, 2), (CoeStepKind.Conversation, 1) }, s.Steps.Select(x => (x.Kind, x.Events.Count)));
        Assert.Equal(("E2", CoeStrength.Recorded), (s.Steps[0].Rule, s.Steps[0].Strength));
        Assert.Equal(new[] { "d0", "p" }, s.Steps[0].People);
        Assert.Equal(CoeStepKind.File, Assert.Single(Story(G(Ev(3000, CoeLane.Media, "media"))).Steps).Kind);   // a media no link joins
    }

    [Fact]
    public void E3_is_a_use_from_wake_to_screen_off_only_when_no_user_step_is_inside()
    {
        var on = Ev(1000, Dev, "screen-on");
        var un = Ev(1005, Dev, "unlock");
        var fg = Ev(1010, Dev, "app-foreground", app: "com.x");
        var wifi = Ev(1020, Dev, "wifi");
        var off = Ev(1100, Dev, "screen-off");
        var un2 = Ev(2000, Dev, "unlock");
        var msg = Ev(2010, Comm, "messages", "p", sent: true);
        var off2 = Ev(2100, Dev, "screen-off");
        var use = Assert.Single(Story(G(on, un, fg, wifi, off, un2, msg, off2)).Steps, x => x.Kind == CoeStepKind.DeviceUse);
        Assert.Equal(new[] { on.Ref, un.Ref, fg.Ref, off.Ref }, use.Events.Select(e => e.Ref));
        Assert.Equal(("E3", CoeStrength.Inferred, false), (use.Rule, use.Strength, use.IsUser));
    }

    [Fact]
    public void E4_is_a_stay_within_200_m_or_a_move()
    {
        var s = Story(G(Ev(1000, Pos, "location", where: At(45, 9)), Ev(1300, Pos, "location", where: At(45.0005, 9)),   // about 56 m
                        Ev(5000, Pos, "location", where: At(45, 9)), Ev(5300, Pos, "location", where: At(45.01, 9))));    // about 1.1 km
        Assert.Equal(new[] { false, true }, s.Steps.Select(x => x.Moved));
        Assert.InRange(s.Steps[0].Meters!.Value, 50, 60);
        Assert.All(s.Steps, x => Assert.Equal(("E4", CoeStrength.Measured), (x.Rule, x.Strength)));
    }

    [Fact]
    public void Context_bands_hold_the_technical_events_between_steps()
    {
        var s = Story(G(Ev(1000, Comm, "calls", "p"), Ev(2000, Dev, "wifi"), Ev(2500, Dev, "bluetooth"), Ev(3000, Comm, "calls", "p"),
                        Ev(4000, Dev, "wifi")));
        Assert.Equal(new[] { new CoeContext(2000, 2500, 2), new CoeContext(4000, 4000, 1) }, s.Context);
    }

    [Fact]
    public void T1_supports_a_sent_message_after_an_unlock_unless_the_screen_went_off_or_it_is_too_early()
    {
        var un = Ev(1000, Dev, "unlock");
        var step = Conv(Story(G(un, Ev(1060, Comm, "messages", "p", sent: true, app: "WhatsApp"))));
        var t = Assert.Single(step.Supports);
        Assert.Equal(("T1", CoeOutcome.Supported, un.Ref), (t.Rule, t.Outcome, Assert.Single(t.Records)));
        Assert.Equal(CoeOutcome.Supported, step.Outcome);
        Assert.Equal("T5", Assert.Single(Conv(Story(G(un, Ev(1030, Dev, "screen-off"), Ev(1060, Comm, "messages", "p", sent: true)))).Supports).Rule);
        Assert.Equal("T5", Assert.Single(Conv(Story(G(Ev(939, Dev, "unlock"), Ev(1060, Comm, "messages", "p", sent: true)))).Supports).Rule);
        Assert.Equal(CoeOutcome.NotSupported, Conv(Story(G(Ev(939, Dev, "unlock"), Ev(1060, Comm, "messages", "p", sent: true)))).Outcome);
    }

    [Fact]
    public void T2_notification_T3_system_log_and_T4_position_support_a_step()
    {
        var n = Ev(1000, Dev, "notification", app: "com.whatsapp");
        Assert.Equal("T2", Assert.Single(Conv(Story(G(n, Ev(1030, Comm, "messages", "p", app: "WhatsApp")))).Supports).Rule);
        Assert.Equal("T3", Assert.Single(Conv(Story(G(Ev(2000, Dev, "call-log"), Ev(2040, Comm, "calls", "q")))).Supports).Rule);
        var pos = Ev(3000, Pos, "location", where: At(45, 9));
        var t4 = Assert.Single(Conv(Story(G(pos, Ev(3500, Comm, "messages", "r", app: "WhatsApp")))).Supports);
        Assert.Equal(("T4", pos.Ref), (t4.Rule, t4.Records[0]));
    }

    [Fact]
    public void T6_contradicts_a_sent_SMS_in_airplane_mode_but_not_a_chat_message_and_any_message_sent_while_off()
    {
        var air = Ev(1000, Dev, "airplane", label: "airplane_mode_on = 1");
        var sms = Ev(1100, Comm, "messages", "p", sent: true, app: "SMS & MMS");
        var chat = Ev(1100, Comm, "messages", "q", sent: true, app: "WhatsApp");
        var s = Story(G(air, sms, chat));
        Assert.Equal(CoeOutcome.Contradicted, s.Steps.Single(x => x.Events[0].Ref == sms.Ref).Outcome);
        Assert.Equal(CoeOutcome.NotSupported, s.Steps.Single(x => x.Events[0].Ref == chat.Ref).Outcome);   // Wi-Fi may be on
        Assert.NotEqual(CoeOutcome.Contradicted,
            Conv(Story(G(air, Ev(1050, Dev, "airplane", label: "airplane_mode_on = 0"), Ev(1100, Comm, "messages", "p", sent: true, app: "SMS & MMS")))).Outcome);

        var off = Ev(2000, Dev, "power", label: "DEVICE_SHUTDOWN");
        var t6 = Conv(Story(G(off, Ev(2100, Comm, "messages", "r", sent: true, app: "WhatsApp")))).Supports.Single(x => x.Rule == "T6");
        Assert.Equal((CoeOutcome.Contradicted, off.Ref), (t6.Outcome, t6.Records[0]));
        Assert.DoesNotContain(Conv(Story(G(off, Ev(2050, Dev, "power", label: "boot completed"), Ev(2100, Comm, "messages", "r", sent: true, app: "WhatsApp")))).Supports,
            x => x.Rule == "T6");
        // no start recorded, but an unlock after the shutdown: the device was on, no contradiction
        Assert.DoesNotContain(Conv(Story(G(off, Ev(2050, Dev, "unlock"), Ev(2100, Comm, "messages", "r", sent: true, app: "WhatsApp")))).Supports,
            x => x.Rule == "T6");
    }

    [Fact]
    public void Device_use_and_places_carry_no_supports()
    {
        var s = Story(G(Ev(1000, Dev, "unlock"), Ev(1100, Dev, "screen-off"), Ev(5000, Pos, "location", where: At(45, 9))));
        Assert.All(s.Steps, x => Assert.Empty(x.Supports));
    }

    [Fact]
    public void A_step_reads_as_a_plain_sentence_with_its_detail_and_outcome()
    {
        var a = Ev(1000, Comm, "messages", "p", app: "WhatsApp") with { Text = new string('x', 90) };
        var b = Ev(1500, Comm, "messages", "p", sent: true, app: "WhatsApp");
        var s = Story(G(a, b));
        var step = Conv(s);
        Assert.Equal("p writes to Phone A on WhatsApp", CoeStoryText.Sentence(step, s));
        Assert.Equal("“" + new string('x', 80) + "…” · 2 messages · until 00:25", CoeStoryText.Detail(step, Utc));
        Assert.Equal("no technical confirmation", CoeStoryText.Badge(step));

        var call = Ev(1000, Comm, "calls", "tel:c", sent: true) with { Text = "" };
        var c2 = Ev(1000, Comm, "messages", "tel:c", sent: true, device: 1) with { Text = "ciao" };
        var c1 = Ev(1001, Comm, "messages", "tel:c", sent: true, device: 0) with { Text = "ciao" };
        Assert.Equal("Phone A calls tel:c", CoeStoryText.Sentence(Conv(Story(G(call))), Story(G(call))));
        var shared = Story(G(c1, c2 with { Epoch = 1001 }));
        Assert.Equal("Phone A writes to tel:c, also on Phone B", CoeStoryText.Sentence(Conv(shared), shared));

        var owners = new List<IReadOnlySet<string>> { new HashSet<string> { "tel:a" }, new HashSet<string> { "tel:b" } };
        var sent = Ev(1000, Comm, "messages", "tel:b", sent: true, device: 0);
        var recv = Ev(1010, Comm, "messages", "tel:a", device: 1);
        var two = Story(G(owners, sent, recv), L(sent, recv, CoeLinkKind.OtherSide));
        Assert.Equal("Phone A writes to Phone B", CoeStoryText.Sentence(Conv(two), two));
    }

    [Fact]
    public void Files_device_use_and_places_read_as_plain_sentences()
    {
        var photo = Ev(1000, CoeLane.Media, "media", device: 1) with { Media = [new MediaRef("1", "IMG_1.jpg", "image/jpeg", null, null, null, "m", "a")] };
        var s = Story(G(photo));
        // the photo's file is not in the report (no FullPath): the sentence says so (segnalazioni Task 54)
        Assert.Equal("Phone B holds a photo (no copy of the file in the report)", CoeStoryText.Sentence(s.Steps[0], s));
        Assert.Equal("IMG_1.jpg", CoeStoryText.Detail(s.Steps[0], Utc));

        // the same photo received in the chat of both phones (R5 by content): one file step, said once, "also on" the other phone
        MediaRef Pic(string id) => new(id, "IMG_2.jpg", "image/jpeg", null, null, null, "m", "a");
        var onA = Ev(2000, CoeLane.Communications, "messages", party: "tel:333") with { Media = [Pic("2")], PartyShown = "Anna" };
        var onB = Ev(2000, CoeLane.Communications, "messages", party: "tel:333", device: 1) with { Media = [Pic("3")], PartyShown = "Anna" };
        var both = Story(G(onA, onB), L(onA, onB, CoeLinkKind.SameMedia));
        Assert.Equal("Phone A receives a photo from Anna, also on Phone B (no copy of the file in the report)", CoeStoryText.Sentence(both.Steps.Single(), both));

        var use = Story(G(Ev(1000, Dev, "unlock"), Ev(1100, Dev, "app-foreground", app: "Maps"), Ev(1300, Dev, "screen-off")));
        var u = use.Steps.Single(x => x.Kind == CoeStepKind.DeviceUse);
        Assert.Equal(("Phone A in use for 5 min", "apps: Maps", ""), (CoeStoryText.Sentence(u, use), CoeStoryText.Detail(u, Utc), CoeStoryText.Badge(u)));

        var moved = Story(G(Ev(1000, Pos, "location", where: At(45, 9)), Ev(1600, Pos, "location", where: At(45.02, 9))));
        var m = moved.Steps.Single();
        Assert.Equal(("Phone A moves 2.2 km", "2 positions · for 10 min"), (CoeStoryText.Sentence(m, moved), CoeStoryText.Detail(m, Utc)));
        var still = Story(G(Ev(1000, Pos, "location", where: At(45, 9))));
        Assert.Equal("Phone A stays in one place", CoeStoryText.Sentence(still.Steps.Single(), still));
    }

    [Fact]
    public void A_step_is_tied_when_it_holds_the_anchor_or_an_event_tied_to_it()
    {
        var anchor = Ev(1000, CoeLane.Media, "media") with { IsAnchor = true };
        var tied = Ev(5000, Comm, "messages", "p") with { Highlighted = true };
        var other = Ev(9000, Comm, "messages", "q");
        var steps = Story(G(anchor, tied, other)).Steps;
        Assert.Equal(new[] { true, true, false }, steps.Select(s => s.Tied));
    }
}
