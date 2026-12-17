using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeViewportTests
{
    static CoeEvent Ev(long t) => new(new CoeRef(0, "t", t, "c"), t, CoeLane.Device, "other", "", "", "", false, RecoveryKind.None, "", null, [], "", false);

    [Fact]
    public void X_and_Time_map_the_visible_span_to_the_width()
    {
        var v = new CoeViewport(1000, 2000);
        Assert.Equal(100, v.X(1000, 100, 500));
        Assert.Equal(600, v.X(2000, 100, 500));
        Assert.Equal(1500, v.Time(350, 100, 500));
    }

    [Fact]
    public void Zoom_keeps_the_time_under_the_pointer_and_stays_inside()
    {
        var v = new CoeViewport(1000, 2000);
        v.Zoom(0.5, 1200);
        Assert.Equal((1100L, 1600L), (v.From, v.To));
        v.Zoom(0.001, 1200);
        Assert.Equal(CoeViewport.MinSpan, v.To - v.From);
        v.Zoom(1000, 1200);
        Assert.Equal((1000L, 2000L), (v.From, v.To));
    }

    [Fact]
    public void Pan_moves_and_stops_at_the_edges()
    {
        var v = new CoeViewport(1000, 2000);
        v.Zoom(0.5, 1500);
        Assert.Equal((1250L, 1750L), (v.From, v.To));
        v.Pan(100);
        Assert.Equal((1350L, 1850L), (v.From, v.To));
        v.Pan(10000);
        Assert.Equal((1500L, 2000L), (v.From, v.To));
        v.Pan(-10000);
        Assert.Equal((1000L, 1500L), (v.From, v.To));
    }

    [Fact]
    public void InView_gives_only_the_visible_events()
    {
        IReadOnlyList<CoeEvent> lane = [Ev(1000), Ev(1100), Ev(1200), Ev(1300), Ev(2000)];
        var v = new CoeViewport(1000, 2000);
        v.Zoom(0.2, 1150);                                     // [1120, 1320]
        Assert.Equal(new long[] { 1200, 1300 }, v.InView(lane).Select(e => e.Epoch));
        Assert.Equal(5, new CoeViewport(1000, 2000).InView(lane).Count());
    }

    /// <summary>Two windows of a COE on an element, three thousand seconds apart: the break is 100 wide, the axis 2100.</summary>
    static CoeViewport Two() => new([new CoeSegment(1000, 2000), new CoeSegment(5000, 6000)]);

    [Fact]
    public void Several_segments_lie_end_to_end_with_a_short_break()
    {
        var v = Two();
        Assert.Equal((1000L, 6000L, 0L, 2100L), (v.From, v.To, v.Start, v.Span));
        foreach (var (t, x) in new (long, double)[] { (1000, 0), (2000, 1000), (3000, 1000), (5000, 1100), (6000, 2100) })   // 3000: a time nobody read
            Assert.Equal(x, v.X(t, 0, 2100), 6);
        Assert.Equal(new long[] { 1500, 2000, 5500 }, new double[] { 500, 1050, 1600 }.Select(x => v.Time(x, 0, 2100)));
        Assert.Equal(1050, Assert.Single(v.Breaks(0, 2100)), 6);
        Assert.Throws<ArgumentException>(() => new CoeViewport([]));
    }

    [Fact]
    public void Zoom_and_pan_move_over_the_break()
    {
        var v = Two();
        v.Zoom(0.5, 5500);                                     // half the axis, 5500 where it was
        Assert.Equal((1800L, 5750L), (v.From, v.To));
        v.Pan(-800);
        Assert.Equal((1000L, 2000L), (v.From, v.To));          // ends in the break: the last time before it
        v.Pan(1050);
        Assert.Equal((5000L, 6000L), (v.From, v.To));          // starts in the break: the first time after it
    }

    [Fact]
    public void InView_of_several_segments_gives_what_lies_between_the_first_and_the_last_time_in_view()
    {
        IReadOnlyList<CoeEvent> lane = [Ev(1000), Ev(1900), Ev(5000), Ev(5800), Ev(6000)];
        var v = Two();
        Assert.Equal(5, v.InView(lane).Count());
        v.Zoom(0.5, 5500);                                     // [1800, 5750]
        Assert.Equal(new long[] { 1900, 5000 }, v.InView(lane).Select(e => e.Epoch));
    }
}
