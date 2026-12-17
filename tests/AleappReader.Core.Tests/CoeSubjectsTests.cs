using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Task 83: "Subjects at a glance", counts of records per phase, never a guess.</summary>
public sealed class CoeSubjectsTests
{
    static int _row;

    static CoeEvent Ev(int device, long t, CoeLane lane, string kind, string party = "", bool sent = false) =>
        new(new CoeRef(device, "t", ++_row, "ts"), t, lane, kind, kind, party, party, sent, RecoveryKind.None, "", null, [], "", false);

    static GeoPoint P(long t) => new(45, 9, "a", "t", 1, "", "", t);

    static CoeGraph G(int devices, params CoeEvent[] ev) =>
        new(new CoeFocus([new CoeAnchor(CoeAnchorKind.Period, ["1000", "1000"], "", "user")], 900, 1100),
            [.. Enumerable.Range(0, devices)], [new CoeSegment(100, 2100)], ev.OrderBy(e => e.Epoch).ToList(), [],
            [new CoPresenceGroup(1, [new DevicePoint(0, P(1030), 1030), new DevicePoint(1, P(1035), 1035)], 40)], [], false)
        { Period = new CoeSegment(1000, 1000), Owners = [new HashSet<string> { "tel:100" }, new HashSet<string> { "tel:200" }, new HashSet<string>()] };

    static readonly CoeEvent[] Case =
    [
        Ev(0, 500, CoeLane.Communications, "messages", "tel:200", sent: true),
        Ev(1, 505, CoeLane.Communications, "messages", "tel:100"),
        Ev(0, 1000, CoeLane.Communications, "calls", "tel:200", sent: true),
        Ev(0, 300, CoeLane.Communications, "messages", "tel:999"),
        Ev(2, 1500, CoeLane.Communications, "messages", "tel:999", sent: true),
        Ev(1, 2000, CoeLane.Communications, "messages", "tel:999"),
        Ev(2, 1600, CoeLane.Communications, "messages", "tel:888"),
        Ev(1, 1700, CoeLane.Communications, "messages", "t|Mario"),
        Ev(2, 1800, CoeLane.Communications, "messages", "t|Mario"),
        Ev(0, 990, CoeLane.Device, "unlock"),
        Ev(0, 1010, CoeLane.Media, "media"),
        Ev(1, 1020, CoeLane.Positions, "positions"),
    ];

    [Fact]
    public void Two_devices_records_of_each_other_are_counted_per_phase()
    {
        var s = CoeSubjectsBuilder.Build(G(3, Case), 600)!;
        Assert.Equal(new[] { new CoeSubjectPair(0, 1, CoePhase.Before, 1, 1, 500, 505), new CoeSubjectPair(0, 1, CoePhase.During, 1, 0, 1000, 1000) }, s.Pairs);
    }

    [Fact]
    public void Each_device_says_what_it_did_in_each_phase()
    {
        var s = CoeSubjectsBuilder.Build(G(3, Case), 600)!;
        Assert.Contains(new CoeSubjectActivity(0, CoePhase.Before, 2, 0, 0, 0), s.Activity);
        Assert.Contains(new CoeSubjectActivity(0, CoePhase.During, 1, 1, 1, 0), s.Activity);
        Assert.Contains(new CoeSubjectActivity(1, CoePhase.During, 0, 0, 0, 1), s.Activity);
        Assert.DoesNotContain(s.Activity, a => a.Device == 2 && a.Phase == CoePhase.Before);   // nothing: no row
        var near = Assert.Single(s.CoPresent);
        Assert.Equal((CoePhase.During, 1030L), (near.Phase, near.At));
        Assert.Equal(new[] { 0, 1 }, near.Devices);
    }

    [Fact]
    public void A_common_contact_is_an_identifier_no_device_owns_on_two_or_more_devices()
    {
        var c = Assert.Single(CoeSubjectsBuilder.Build(G(3, Case), 600)!.Common);   // not tel:888 (one device), not "t|Mario" (a name), not the owners
        Assert.Equal("tel:999", c.Party);
        Assert.Equal(new[] { new CoeContactSide(0, 1, 300, 300), new CoeContactSide(1, 1, 2000, 2000), new CoeContactSide(2, 1, 1500, 1500) }, c.Sides);
    }

    [Fact]
    public void One_device_or_no_period_no_subjects()
    {
        Assert.Null(CoeSubjectsBuilder.Build(G(1, Case), 600));
        Assert.Null(CoeSubjectsBuilder.Build(G(3, Case) with { Period = null }, 600));
    }

    [Fact]
    public void The_summary_and_the_AI_text_have_the_section()
    {
        var g = G(3, Case);
        var rows = CoeSynopsis.Build(g, null, _ => true, TimeZoneInfo.Utc);
        var at = rows.ToList().FindIndex(r => r.Role == CoeSynopsisRole.Section && r.Text == "Subjects at a glance");
        Assert.True(at > 0);
        Assert.Contains(rows, r => r.Text == "Device 1 and Device 2: 1 records on Device 1 name Device 2, 1 on Device 2 name Device 1; first 1970-01-01 00:08:20, last 1970-01-01 00:08:25");
        Assert.Contains(rows, r => r.Text.StartsWith("tel:999: Device 1 1 records", StringComparison.Ordinal));
        var text = CoeReview.Serialize(g, [], new CoeLayout(), ["A", "B", "C"], TimeZoneInfo.Utc).Text;
        Assert.Contains("SUBJECTS AT A GLANCE", text);
        Assert.Contains("- Before: 1 records on A name B, 1 on B name A", text);
        Assert.Contains("- common contact tel:999: A 1 records", text);
    }
}
