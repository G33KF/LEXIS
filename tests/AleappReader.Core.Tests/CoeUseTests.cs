using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Task 82: "Use at the moment", per device, strongest outcome first; "no use recorded" only with a usage source.</summary>
public sealed class CoeUseTests
{
    static int _row;
    const long T = 100_000;

    static CoeEvent Ev(long t, CoeLane lane, string kind, int device = 0, bool sent = false, long? end = null, string source = "")
        => new(new CoeRef(device, "t", ++_row, "ts"), t, lane, kind, kind, "p", "p", sent, RecoveryKind.None, "", null,
               source == "" ? [] : [new MediaRef("r" + _row, "IMG_1.jpg", "image/jpeg", source, null, null, "m", "a")], "", false) { End = end };

    static CoeGraph G(int devices, IReadOnlyList<IReadOnlyList<string>> sources, params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["0", "1"], "", "user")], 0, 0),
            [.. Enumerable.Range(0, devices)], [new CoeSegment(T - 3600, T + 3600)], ev.OrderBy(e => e.Epoch).ToList(), [], [], [], false)
        { Period = new CoeSegment(T, T), UsageSources = sources };

    static readonly IReadOnlyList<string> Read = ["Biome - Screen Locked"];

    [Fact]
    public void A_sent_message_in_the_minute_is_active_and_cites_it()
    {
        var sent = Ev(T + 20, CoeLane.Communications, "messages", sent: true);
        var r = Assert.Single(CoeUse.Build(G(1, [Read], Ev(T - 30, CoeLane.Device, "unlock"), sent), 600));
        Assert.Equal(CoeUseOutcome.Active, r.Outcome);
        Assert.Equal(sent.Ref, Assert.Single(r.Evidence).Ref);
    }

    [Fact]
    public void A_call_that_started_before_and_lasted_over_the_moment_is_active()
    {
        var call = Ev(T - 600, CoeLane.Communications, "calls", end: T + 300);
        Assert.Equal(CoeUseOutcome.Active, CoeUse.Build(G(1, [Read], call), 600)[0].Outcome);
        // a call with no duration (missed, or not stated) received at the moment is passive
        Assert.Equal(CoeUseOutcome.Passive, CoeUse.Build(G(1, [Read], Ev(T, CoeLane.Communications, "calls")), 600)[0].Outcome);
    }

    [Fact]
    public void A_photo_in_the_camera_folder_is_active_a_cached_one_is_not()
    {
        Assert.Equal(CoeUseOutcome.Active,
            CoeUse.Build(G(1, [Read], Ev(T, CoeLane.Media, "media", source: "/private/var/mobile/Media/DCIM/100APPLE/IMG_1.jpg")), 600)[0].Outcome);
        Assert.Equal(CoeUseOutcome.NoneRecorded,
            CoeUse.Build(G(1, [Read], Ev(T, CoeLane.Media, "media", source: "/data/data/com.app/cache/IMG_1.jpg")), 600)[0].Outcome);
    }

    [Fact]
    public void An_unlock_before_and_no_lock_until_after_is_screen_or_app()
    {
        var unlock = Ev(T - 300, CoeLane.Device, "unlock");
        var r = CoeUse.Build(G(1, [Read], unlock, Ev(T - 100, CoeLane.Device, "app-foreground"), Ev(T + 200, CoeLane.Device, "lock")), 600)[0];
        Assert.Equal(CoeUseOutcome.ScreenOrApp, r.Outcome);
        Assert.Contains(r.Evidence, e => e.Ref == unlock.Ref);
        // locked before the moment: the use ended, nothing covers it
        var ended = CoeUse.Build(G(1, [Read], unlock, Ev(T - 200, CoeLane.Device, "lock")), 600)[0];
        Assert.Equal(CoeUseOutcome.NoneRecorded, ended.Outcome);
        Assert.Equal("lock", ended.Before?.Kind);
    }

    [Fact]
    public void An_app_in_focus_whose_span_covers_the_moment_is_screen_or_app()
    {
        var focus = Ev(T - 900, CoeLane.Device, "app-foreground", end: T + 60);
        Assert.Equal(CoeUseOutcome.ScreenOrApp, CoeUse.Build(G(1, [Read], focus), 600)[0].Outcome);
    }

    [Fact]
    public void A_received_message_or_a_notification_alone_is_passive()
    {
        Assert.Equal(CoeUseOutcome.Passive, CoeUse.Build(G(1, [Read], Ev(T, CoeLane.Communications, "messages")), 600)[0].Outcome);
        Assert.Equal(CoeUseOutcome.Passive, CoeUse.Build(G(1, [Read], Ev(T + 10, CoeLane.Device, "notification")), 600)[0].Outcome);
    }

    [Fact]
    public void Nothing_at_the_moment_is_no_use_recorded_only_with_a_usage_source()
    {
        var before = Ev(T - 1000, CoeLane.Communications, "messages", sent: true);
        var after = Ev(T + 500, CoeLane.Device, "unlock");
        var rows = CoeUse.Build(G(2, [Read, []], before, after, Ev(T + 900, CoeLane.Device, "time-zone", device: 1)), 600);
        Assert.Equal(CoeUseOutcome.NoneRecorded, rows[0].Outcome);
        Assert.Equal(before.Ref, rows[0].Before?.Ref);
        Assert.Equal(after.Ref, rows[0].After?.Ref);
        Assert.Equal(CoeUseOutcome.CannotDetermine, rows[1].Outcome);
        Assert.Single(rows[1].TimeChanges);
        Assert.Contains("knowledgeC", CoeUse.SourcesText(rows[1]));
    }

    [Fact]
    public void No_period_no_answer() =>
        Assert.Empty(CoeUse.Build(G(1, [Read]) with { Period = null }, 600));

    [Theory]
    [InlineData("Biome - In Focus", true)]
    [InlineData("knowledgeC - Device Lock Status", true)]
    [InlineData("Digital Wellbeing - Events", true)]
    [InlineData("Usage Stats", true)]
    [InlineData("Turbo_AppUsage", true)]
    [InlineData("Digital Wellbeing - App Settings", false)]
    [InlineData("Biome - Battery Level", false)]
    public void Usage_sources_are_named_by_artifact(string name, bool source) => Assert.Equal(source, CoeUse.IsUsageSource(name));
}
