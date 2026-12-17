using System.Text.Json;
using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

public sealed class CoeModelTests
{
    [Fact]
    public void Focus_json_keeps_anchors_and_window_but_not_the_computed_period()
    {
        var f = new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["1", "2"], "p", "user")], 60, 120);
        var json = JsonSerializer.Serialize(f);
        Assert.DoesNotContain("\"Period\"", json);
        var back = JsonSerializer.Deserialize<CoeFocus>(json)!;
        Assert.Equal((60L, 120L), (back.Before, back.After));
        Assert.Equal(new[] { "1", "2" }, back.Anchors[0].Keys);
        Assert.Equal(CoeAnchorKind.Period, back.Period!.Kind);
    }

    [Fact]
    public void Highlighted_and_Period_are_init_only_extras()
    {
        var e = new CoeEvent(new CoeRef(0, "t", 1, null), 10, CoeLane.Device, "other", "", "", "", false, RecoveryKind.None, "", null, [], "", false);
        Assert.False(e.Highlighted);
        Assert.True((e with { Highlighted = true }).Highlighted);
        var g = new CoeGraph(new CoeFocus([], 0, 0), [0], [new CoeSegment(0, 10)], [e], [], [], [], false) { Period = new CoeSegment(2, 8) };
        Assert.Equal(new CoeSegment(2, 8), g.Period);
    }
}
