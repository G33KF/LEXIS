using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeSynopsisTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    static int _row;

    static CoeEvent Ev(long t, CoeLane lane, string kind, string party = "", bool sent = false, int device = 0, bool anchor = false,
        IReadOnlyList<MediaRef>? media = null) =>
        new(new CoeRef(device, "t", ++_row, "ts"), t, lane, kind, kind, party, party, sent, RecoveryKind.None, "", null, media ?? [], "", anchor);

    static CoeGraph Element(CoeElement el, params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.File, ["n:IMG_1.jpg"], "IMG_1.jpg", "user")], 900, 900), [0], [new CoeSegment(0, 5000)],
            ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false) { Element = el };

    static IReadOnlyList<CoeSynopsisRow> Build(CoeGraph g, Func<CoeEvent, bool>? shown = null) =>
        CoeSynopsis.Build(g, CoeStoryBuilder.Build(g, [], CoeRuleSet.Default, ["Phone A"], Utc), shown ?? (_ => true), Utc);

    [Fact]
    public void A_file_COE_tells_each_record_that_names_it_with_only_what_is_tied_to_it()
    {
        var photo = new MediaRef("1", "IMG_1.jpg", "image/jpeg", "a/IMG_1.jpg", null, null, "m", "Photos");
        var anchor = Ev(1000, CoeLane.Media, "media", anchor: true, media: [photo]);
        var sent = Ev(1005, CoeLane.Communications, "messages", "tel:39333", sent: true, media: [photo]) with { Highlighted = true };
        var unrelated = Ev(1100, CoeLane.Communications, "messages", "tel:39444");
        var undated = new CoeUndated(new CoeRef(0, "u", 7, null), "Photos", "IMG_1.jpg", "");
        var rows = Build(Element(new CoeElement(1, 0, [undated], 0), anchor, sent, unrelated));

        Assert.Equal((CoeSynopsisRole.Title, "The story of IMG_1.jpg"), (rows[0].Role, rows[0].Text));
        var fact = rows.First(r => r.Role == CoeSynopsisRole.Fact);
        // the photo's file is not in the report (no FullPath): each sentence says so (segnalazioni Task 54)
        Assert.Equal((anchor.Ref, 1000L, "Photo IMG_1.jpg (no copy of the file in the report)"), (fact.Ref, fact.Epoch, fact.Text));
        var around = rows.Single(r => r.Role == CoeSynopsisRole.Around);
        Assert.Equal((sent.Ref, "A photo sent to tel:39333 (no copy of the file in the report)"), (around.Ref, around.Text));
        Assert.DoesNotContain(rows, r => r.Ref == unrelated.Ref);
        // the records with no date come last
        Assert.Equal(CoeSynopsisRole.Section, rows[^2].Role);
        Assert.Equal((undated.Ref, (long?)null), (rows[^1].Ref, rows[^1].Epoch));
    }

    [Fact]
    public void A_record_with_nothing_tied_says_so()
    {
        var anchor = Ev(1000, CoeLane.Media, "media", anchor: true);
        var rows = Build(Element(new CoeElement(1, 0, [], 0), anchor, Ev(1050, CoeLane.Communications, "messages", "tel:1")));
        Assert.Equal(CoeSynopsisRole.Note, rows[^1].Role);
        Assert.DoesNotContain(rows, r => r.Role == CoeSynopsisRole.Around);
    }

    [Fact]
    public void A_moment_is_told_before_at_and_after_by_what_the_user_and_the_phone_did_and_where()
    {
        var g = new CoeGraph(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["1000", "1000"], "", "user")], 600, 600), [0],
            [new CoeSegment(400, 1600)], [
                Ev(900, CoeLane.Communications, "calls", "tel:1", sent: true),
                Ev(1000, CoeLane.Device, "unlock"),
                Ev(1010, CoeLane.Device, "netstats"),
                Ev(1200, CoeLane.Positions, "positions"),
            ], [], [], [], false) { Period = new CoeSegment(1000, 1000) };
        var rows = Build(g, e => e.Kind != "netstats");
        Assert.Equal("What was happening at 1970-01-01 00:16", rows[0].Text);
        // Task 82: the use at the moment first, the unlock is its evidence, the call before is the nearest activity
        Assert.Equal("Section:Use at the moment", $"{rows[1].Role}:{rows[1].Text}");
        Assert.StartsWith("The device: Screen on or an app in the foreground", rows[2].Text);
        Assert.Equal("Screen unlock", rows[3].Text);
        Assert.Contains(rows, r => r.Text == "Nearest activity before, 40 s earlier: Outgoing call to tel:1");
        rows = [rows[0], .. rows.SkipWhile(r => !(r.Role == CoeSynopsisRole.Section && r.Text == "Before"))];
        // two columns in one time order: the user on the left, the phone (and where it was) on the right
        Assert.Equal(
            new[] { "Section:Before", "Columns:What the user did (1)|What the phone did and where it was (0)", "User:Outgoing call to tel:1",
                "Section:At the moment", "Columns:What the user did (0)|What the phone did and where it was (1)", "Phone:Screen unlock",
                "Section:After", "Columns:What the user did (0)|What the phone did and where it was (1)", "Phone:Position" },
            rows.Skip(1).Select(r => $"{r.Role}:{r.Text}" + (r.Right != "" ? "|" + r.Right : "")));
    }

    [Fact]
    public void A_sentence_says_the_direction_only_when_the_record_does()
    {
        Assert.Equal("Incoming call from +390001", CoeSynopsis.Sentence(Ev(1, CoeLane.Communications, "calls", "390001@s.whatsapp.net")));
        Assert.Equal("Call with tel:1", CoeSynopsis.Sentence(Ev(1, CoeLane.Communications, "calls", "tel:1") with { DirectionUnknown = true }));
        Assert.Equal("Message received from an unknown party", CoeSynopsis.Sentence(Ev(1, CoeLane.Communications, "messages")));
    }

    [Fact]
    public void Step_codes_written_by_the_AI_read_as_steps()
    {
        Assert.Equal("Step 31 and [Step 4] follow", CoeStoryText.PlainSteps("S31 · E1 and [S4] follow"));
        Assert.Equal("SMS 3 and S8x stay", CoeStoryText.PlainSteps("SMS 3 and S8x stay"));
    }
}
