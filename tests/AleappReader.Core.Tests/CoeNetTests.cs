using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeNetTests
{
    static CoeEvent Ev(int device, string table, long row, long t, CoeLane lane, string kind, string party = "", bool anchor = false, string app = "")
        => new(new CoeRef(device, table, row, "ts"), t, lane, kind, kind, party, party, false, RecoveryKind.None, "", null, [], app, anchor);

    [Fact]
    public void A_focus_kept_on_a_number_of_the_old_rule_follows_its_party_and_any_other_is_kept()
    {
        var call = Ev(1, "get_calls", 3, 30, CoeLane.Communications, "calls", "tel:+393331112222");
        var g = new CoeGraph(new CoeFocus([], 0, 0), [0, 1], [new CoeSegment(0, 100)], [call], [], [], [], false);
        Assert.Equal("tel:+393331112222", new CoeProposedFocus("tel:331112222", call.Ref, "").PartyIn(g));                 // its event
        Assert.Equal("tel:+393331112222", new CoeProposedFocus("tel:331112222", call.Ref with { RowId = 9 }, "").PartyIn(g)); // the only one ending so
        Assert.Equal("tel:+443331112222", new CoeProposedFocus("tel:+443331112222", call.Ref, "").PartyIn(g));              // a party with its country code stays
        Assert.Equal("Mario Rossi", new CoeProposedFocus("Mario Rossi", call.Ref, "").PartyIn(g));
    }

    [Fact]
    public void Graph_has_the_element_its_phones_a_group_per_kind_the_people_the_ties_and_the_links_between_shown_events()
    {
        var photo = Ev(0, "photos", 1, 10, CoeLane.Media, "photo", anchor: true);
        var chat = Ev(0, "get_chat", 7, 20, CoeLane.Communications, "messages", "Mario Rossi", app: "WhatsApp") with { Highlighted = true, Tie = CoeTie.Identifier, TieBy = "IMG_1.jpg" };
        var call = Ev(1, "get_calls", 3, 30, CoeLane.Communications, "calls", "Mario Rossi");
        var g = new CoeGraph(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100"], "p", "user")], 0, 0), [0, 1], [new CoeSegment(0, 100)],
            [photo, chat, call], [], [], [], false)
        {
            Element = new CoeElement(1, 0, [], 0) { Origin = [new("Origin", "IMG_1.jpg", IsHeading: true), new("Origin", "Saved in: /DCIM/IMG_1.jpg")] },
        };
        var net = CoeNets.Build(g, [new CoeLink(chat.Ref, call.Ref, CoeLinkKind.SameParty, "R1", "same party", 10, null)], ["Phone A", "Phone B"], TimeZoneInfo.Utc);

        Assert.Equal("Phone A", net.Nodes.Single(n => n.Id == "d0").Label);
        Assert.Equal("Saved in: /DCIM/IMG_1.jpg", net.Nodes.Single(n => n.Kind == "file").Tip);
        Assert.Equal(3, net.Nodes.Count(n => n.Kind == "group"));
        // Task 85: no event is drawn; the group holds them, its ties and links are edges between groups with how many
        Assert.DoesNotContain(net.Nodes, n => n.Kind is "event" or "more");
        Assert.Equal("g0:Communications:messages", CoeNets.GroupId(chat));
        Assert.True(net.Nodes.Single(n => n.Id == "g0:Communications:messages").Proven);
        Assert.True(net.Nodes.Single(n => n.Id == "g0:Media:photo").Anchor);
        Assert.Single(net.Nodes, n => n.Kind == "person");              // one person node for both phones
        Assert.Equal(2, net.Edges.Count(e => e.Kind == "with"));
        Assert.Contains(net.Edges, e => e.Kind == "tie" && e.From == "g0:Communications:messages" && e.To == "c" && e.Count == 1 && e.Label.Contains("IMG_1.jpg"));
        Assert.Contains(net.Edges, e => e.Kind == "SameParty" && e.From == "g0:Communications:messages" && e.To == "g1:Communications:calls"
            && e.Proven && e.Count == 1 && e.Label == "R1 ×1");
        Assert.Single(net.Nodes, n => n.Kind == "app");
        Assert.All(net.Edges, e => Assert.Contains(net.Nodes, n => n.Id == e.From));
    }

    [Fact]
    public void An_episode_is_a_node_tied_to_its_records_and_the_focus_opens_its_groups()
    {
        var chat = Ev(0, "get_chat", 7, 20, CoeLane.Communications, "messages", "Mario Rossi");
        var call = Ev(0, "get_calls", 3, 30, CoeLane.Communications, "calls", "Mario Rossi");
        var place = Ev(0, "gps", 5, 40, CoeLane.Positions, "location related");
        var wifi = Ev(0, "wifi", 9, 50, CoeLane.Device, "wifi");
        var g = new CoeGraph(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "100"], "p", "user")], 0, 0), [0], [new CoeSegment(0, 100)],
            [chat, call, place, wifi], [], [], [], false);
        var net = CoeNets.Build(g, [], ["Phone A"], TimeZoneInfo.Utc, [new("The meeting", [chat.Ref, call.Ref], "they agree and call")],
            [new("Mario Rossi", chat.Ref, "the other party"), new("", place.Ref, "where it happened")]);

        var ep = net.Nodes.Single(n => n.Kind == "episode");
        Assert.Equal(("The meeting", "they agree and call"), (ep.Label, ep.Tip));
        Assert.Equal(["g0:Communications:calls", "g0:Communications:messages"], net.Edges.Where(e => e.Kind == "episode").Select(e => e.To).Order());
        // the groups of the episode's and the focus's records stand out; the wifi's does not
        Assert.Equal(["g0:Communications:calls", "g0:Communications:messages", "g0:Positions:location related"],
            net.Nodes.Where(n => n.Kind == "group" && n.Focus).Select(n => n.Id).Order());
        Assert.True(net.Nodes.Single(n => n.Kind == "person").Focus);
    }

    [Fact]
    public void Proof_runs_from_the_element_through_the_same_file_or_message_and_reaches_its_people_and_apps()
    {
        var anchor = Ev(0, "get_chat", 1, 10, CoeLane.Communications, "messages", "Anna", anchor: true, app: "WhatsApp");
        var reply = Ev(0, "get_chat", 2, 20, CoeLane.Communications, "messages", "Anna", app: "WhatsApp") with { Tie = CoeTie.Party, TieBy = "Anna" };
        var other = Ev(1, "get_chat", 5, 21, CoeLane.Communications, "messages", "Marco", app: "Telegram");   // the same message on Anna's phone (R6)
        var photo = Ev(1, "photos", 6, 30, CoeLane.Media, "photo");                                          // the same file as that message (R5)
        var near = Ev(0, "gps", 7, 25, CoeLane.Positions, "location related") with { Tie = CoeTie.Place, TieBy = "40 m" };
        var call = Ev(0, "get_calls", 8, 40, CoeLane.Communications, "calls", "Luca");                      // only close in time
        var links = new[]
        {
            new CoeLink(reply.Ref, other.Ref, CoeLinkKind.OtherSide, "R6", "same message", 1, null),
            new CoeLink(other.Ref, photo.Ref, CoeLinkKind.SameMedia, "R5", "same SHA-256", 9, null),
            new CoeLink(photo.Ref, call.Ref, CoeLinkKind.Sequence, "R4", "then", 10, null),
            new CoeLink(near.Ref, call.Ref, CoeLinkKind.SamePlace, "R3", "40 m", 15, null),
        };
        var g = new CoeGraph(new CoeFocus([], 0, 0), [0, 1], [new CoeSegment(0, 100)], [anchor, reply, other, photo, near, call], [], [], [], false);

        Assert.Equal([anchor.Ref, reply.Ref, other.Ref, photo.Ref], CoeNets.ProvenRefs(g.Events, links).OrderBy(r => r.RowId));
        var net = CoeNets.Build(g, links, ["Phone A", "Phone B"], TimeZoneInfo.Utc);
        bool P(string id) => net.Nodes.Single(n => n.Id == id).Proven;
        Assert.True(P("g1:Communications:messages") && P("g1:Media:photo") && P("p:Anna") && P("p:Marco") && P("a1:telegram"));
        Assert.False(P("g0:Positions:location related") || P("g0:Communications:calls") || P("p:Luca"));
    }

    [Fact]
    public void The_side_list_gives_a_groups_events_in_time_order_with_their_parsed_fields()
    {
        var late = Ev(1, "get_chat", 9, 50, CoeLane.Communications, "messages", "Mario Rossi", app: "WhatsApp") with { Label = "see you", Tie = CoeTie.Party, TieBy = "Mario Rossi" };
        var early = Ev(0, "get_chat", 7, 20, CoeLane.Communications, "messages", "Mario Rossi", anchor: true, app: "WhatsApp");
        var rows = CoeNets.List([late, early], ["Phone A", "Phone B"], TimeZoneInfo.Utc);

        Assert.Equal([early, late], rows.Select(r => r.Event));
        Assert.Equal(CoeLinker.When(20, TimeZoneInfo.Utc), rows[0].When);
        Assert.Equal(CoeSynopsis.Sentence(early), rows[0].What);
        Assert.Equal(("the anchor", "Phone A · get_chat"), (rows[0].Tie, rows[0].Source));
        Assert.Equal(("see you", "Mario Rossi", "WhatsApp", CoeSynopsis.TieShown(late), "Phone B · get_chat"),
            (rows[1].Text, rows[1].Party, rows[1].App, rows[1].Tie, rows[1].Source));
        Assert.Equal("get_chat", CoeNets.List([late], ["Phone A"], TimeZoneInfo.Utc)[0].Source);   // one device: no name
    }

    [Fact]
    public void Records_of_this_file_follow_the_same_media_links_across_phones_and_nothing_else()
    {
        var file = new MediaRef("r1", "IMG_1.jpg", "image/jpeg", "/DCIM/IMG_1.jpg", null, null, "m", "a");
        var photo = Ev(0, "photos", 1, 10, CoeLane.Media, "photo") with { Media = [file] };
        var sent = Ev(0, "get_chat", 7, 20, CoeLane.Communications, "messages", "Mario Rossi") with { Media = [file] };
        var got = Ev(1, "get_chat", 3, 30, CoeLane.Communications, "messages", "Anna");          // the same SHA-256 on the other phone
        var call = Ev(1, "get_calls", 4, 40, CoeLane.Communications, "calls", "Anna");             // same party, not the file
        var links = new[]
        {
            new CoeLink(photo.Ref, sent.Ref, CoeLinkKind.SameMedia, "R5", "same file", 10, null),
            new CoeLink(sent.Ref, got.Ref, CoeLinkKind.SameMedia, "R5", "same SHA-256", 10, null),
            new CoeLink(got.Ref, call.Ref, CoeLinkKind.SameParty, "R1", "same party", 10, null),
        };
        var all = new[] { call, got, sent, photo };

        Assert.Equal([got, sent, photo], CoeNets.SameFile(got, all, links));                   // reached one link after the other
        Assert.Empty(CoeNets.SameFile(call, all, links));                                       // no file, no same-media link
        var alone = Ev(0, "photos", 2, 50, CoeLane.Media, "photo") with { Media = [file with { RefId = "r2" }] };
        Assert.Equal([alone], CoeNets.SameFile(alone, [.. all, alone], links));                 // its file, held by no other record
    }
}
