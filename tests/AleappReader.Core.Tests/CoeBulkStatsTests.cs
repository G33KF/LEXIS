using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Network statistics (2 h buckets, one row per app) are grouped; alone only when a user event of their app is in the bucket.</summary>
public sealed class CoeBulkStatsTests
{
    static CoeEvent Ev(int device, long row, long t, CoeLane lane, string kind, string app, long? end = null, string package = "")
        => new(new CoeRef(device, "t", row, "ts"), t, lane, kind, kind, "", "", false, RecoveryKind.None, "", null, [], app, false)
            { End = end, Package = package };

    [Fact]
    public void A_netstats_bucket_is_linked_to_a_call_of_its_app_in_the_bucket_and_only_then()
    {
        var messenger = Ev(0, 1, 0, CoeLane.Device, "netstats", "com.facebook.orca", 7200);
        var system = Ev(0, 2, 0, CoeLane.Device, "netstats", "android.uid.system", 7200);
        var later = Ev(0, 3, 7200, CoeLane.Device, "netstats", "com.facebook.orca", 14400);   // no call in this bucket
        var otherDevice = Ev(1, 4, 0, CoeLane.Device, "netstats", "com.facebook.orca", 7200);
        // the call reads "Facebook" (the artifact's name) but comes from Messenger's folder
        var call = Ev(0, 5, 3600, CoeLane.Communications, "calls", "Facebook", package: "com.facebook.orca");
        var linked = CoeClusters.LinkedBulk([messenger, system, later, otherDevice, call], _ => true);
        Assert.Equal([messenger.Ref], linked);
    }

    [Fact]
    public void An_app_in_foreground_by_name_links_its_bucket_and_a_hidden_event_does_not()
    {
        var whatsapp = Ev(0, 1, 0, CoeLane.Device, "netstats", "com.whatsapp", 7200);
        var msg = Ev(0, 2, 100, CoeLane.Communications, "messages", "WhatsApp");
        Assert.Single(CoeClusters.LinkedBulk([whatsapp, msg], _ => true));
        Assert.Empty(CoeClusters.LinkedBulk([whatsapp, msg], e => e.Lane != CoeLane.Communications));
    }

    [Fact]
    public void Consecutive_buckets_are_one_group_and_other_kinds_keep_their_60_seconds()
    {
        var rows = Enumerable.Range(0, 12).Select(i => Ev(0, i, i * 7200, CoeLane.Device, "netstats", "com.x")).ToList();
        rows.Add(Ev(0, 100, 0, CoeLane.Device, "wifi", ""));
        rows.Add(Ev(0, 101, 120, CoeLane.Device, "wifi", ""));
        var groups = CoeClusters.Of(rows, 60);
        Assert.Single(groups, c => c[0].Kind == "netstats" && c.Count == 12);
        Assert.Equal(2, groups.Count(c => c[0].Kind == "wifi"));
    }

    [Fact]
    public void A_package_with_its_uid_is_the_app_of_the_row()
    {
        Assert.Equal("com.facebook.orca", CoeKinds.AppOf(["7200000", "uid", "com.facebook.orca (10234)"]));
        Assert.Equal("", CoeKinds.AppOf(["[Tethering] (-5)", "1052"]));
    }
}
