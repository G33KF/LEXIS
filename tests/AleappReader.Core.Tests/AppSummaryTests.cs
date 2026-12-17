namespace AleappReader.Core.Tests;

/// <summary>An app's summary (spec 2026-11-03 app summary panel §4, Origin and Name of spec 2026-11-06 §5): every value as
/// recorded with its artifact and column, sources never merged.</summary>
public class AppSummaryTests
{
    static ArtifactInfo Art(string name, string category, params string[] cols) => AppCatalogTests.Art(name, category, cols);

    /// <summary>An artifact with these columns typed datetime.</summary>
    static ArtifactInfo Dated(string name, string category, string[] cols, params string[] dates) => new()
    {
        Category = category, Name = name, TableName = name.ToLowerInvariant().Replace(' ', '_'), RecordCount = 1,
        Columns = [.. cols.Select(c => new ColumnInfo(c.ToLowerInvariant().Replace(' ', '_'), c, dates.Contains(c) ? "datetime" : null))],
    };

    static void Table(SyntheticCase c, ArtifactInfo a, params string[][] rows) => AppCatalogTests.Table(c, a, rows);

    static AppSummary Read(SyntheticCase c, string id, bool android, params ArtifactInfo[] arts)
    {
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var app = AppCatalog.Read(con, arts, android).Apps.Single(a => a.Id == id);
        return AppSummaries.Read(con, app, arts, android);
    }

    [Fact]
    public void Each_value_names_its_artifact_and_column()
    {
        using var c = new SyntheticCase();
        var meta = Art("Apps - Itunes Metadata", "Installed Apps", "Bundle ID", "Item Name", "Version Number");
        Table(c, meta, ["com.x.app", "X", "1.0"]);
        var s = Read(c, "com.x.app", false, meta);
        Assert.Contains(s.Facts, f => f is { Section: AppSection.Installation, Label: "Version Number", Value: "1.0", Source: "Apps - Itunes Metadata · Version Number" });
        Assert.All(s.Facts, f => Assert.NotEqual("", f.Source));
    }

    [Fact]
    public void Disagreeing_sources_are_all_shown_and_every_recorded_name_with_its_source()
    {
        using var c = new SyntheticCase();
        var meta = Art("Apps - Itunes Metadata", "Installed Apps", "Bundle ID", "Item Name");
        var store = Art("Installed Apps (storeUser)", "Installed Apps", "Bundle ID", "App Name");
        Table(c, meta, ["com.x.app", "Foo"]);
        Table(c, store, ["com.x.app", "Foo Pro"]);
        var s = Read(c, "com.x.app", false, meta, store);
        Assert.Contains(s.Facts, f => f is { Value: "Foo", Source: "Apps - Itunes Metadata · Item Name" });
        Assert.Contains(s.Facts, f => f is { Value: "Foo Pro", Source: "Installed Apps (storeUser) · App Name" });
    }

    [Fact]
    public void Uninstalled_only_from_an_uninstall_record()
    {
        using var c = new SyntheticCase();
        var store = Art("Installed Apps (storeUser)", "Installed Apps", "Bundle ID", "deletion_date (as stored)");
        Table(c, store, ["com.x.app", "700000000"]);
        var s = Read(c, "com.x.app", false, store);
        Assert.DoesNotContain(s.Facts, f => f.Label == AppSummaries.Uninstalled);
        Assert.Contains(s.Facts, f => f is { Label: "deletion_date (as stored)", Value: "700000000" });

        using var c2 = new SyntheticCase();
        var gone = Art("Apps - Uninstalled", "Installed Apps", "Last Uninstalled", "Bundle ID");
        Table(c2, gone, ["2024-05-01 10:00:00", "com.x.app"]);
        Assert.Contains(Read(c2, "com.x.app", false, gone).Facts, f => f is { Label: AppSummaries.Uninstalled, Value: "2024-05-01 10:00:00" });
    }

    [Fact]
    public void Not_listed_only_when_install_lists_with_rows_lack_the_app()
    {
        using (var c = new SyntheticCase())
        {
            var installed = Art("Apps - Installed", "Installed Apps", "Last Installed", "Bundle ID");
            Table(c, installed, ["2024-01-01", "com.x.app"]);
            Assert.False(Read(c, "com.x.app", false, installed).NotListed);
        }
        using (var c = new SyntheticCase())
        {
            var installed = Art("Apps - Installed", "Installed Apps", "Last Installed", "Bundle ID");
            var biome = Art("Biome - ScreenTime App Usage", "Biome", "Timestamp", "Bundle ID");
            Table(c, installed, ["2024-01-01", "com.other.app"]);
            Table(c, biome, ["1", "com.only.biome"]);
            var s = Read(c, "com.only.biome", false, installed, biome);
            Assert.True(s.NotListed);
            Assert.Equal(["Apps - Installed"], s.ListsChecked);
        }
        using (var c = new SyntheticCase())
        {
            var biome = Art("Biome - ScreenTime App Usage", "Biome", "Timestamp", "Bundle ID");
            Table(c, biome, ["1", "com.only.biome"]);
            var s = Read(c, "com.only.biome", false, biome);
            Assert.False(s.NotListed);
            Assert.Empty(s.ListsChecked);
        }
    }

    [Fact]
    public void Android_users_stay_apart_and_usage_stats_give_the_latest_row_per_user_type_and_interval()
    {
        using var c = new SyntheticCase();
        var state = Art("Package State Per User", "Installed Apps", "First Install Time", "Package", "User ID", "Installed");
        var usage = Art("Usage Stats", "Usage Stats", "User (UID)", "Timestamp / Last Time Active", "Usage Type", "Package", "Event Type", "Interval");
        Table(c, state, ["1", "com.x.app", "0", "true"], ["2", "com.x.app", "10", "false"]);
        Table(c, usage, ["0", "100", "packages", "com.x.app", "", "daily"], ["0", "200", "packages", "com.x.app", "", "daily"],
            ["0", "150", "packages", "com.x.app", "", "weekly"]);
        var s = Read(c, "com.x.app", true, state, usage);
        Assert.Equal(["User ID: 0", "User ID: 10"], s.Facts.Where(f => f.Label == "Installed").Select(f => f.Scope).Order());
        Assert.Contains(s.Facts, f => f is { Label: "Installed", Value: "false", Scope: "User ID: 10" });
        var daily = s.Facts.Single(f => f.Label == "Timestamp / Last Time Active" && f.Scope.Contains("daily"));
        Assert.Equal(("200", "User (UID): 0 · Usage Type: packages · Interval: daily", 2L), (daily.Value, daily.Scope, daily.Rows));
        Assert.Equal(2, s.Facts.Count(f => f.Label == "Timestamp / Last Time Active"));
    }

    [Fact]
    public void The_latest_row_by_the_sources_own_date_and_knowledgeC_and_Biome_apart()
    {
        using var c = new SyntheticCase();
        var state = Art("Application State", "Installed Apps", "Bundle ID", "Bundle Path");
        var kc = Art("knowledgeC - App Usage", "KnowledgeC", "Start Time", "End Time", "Application");
        var biome = Art("Biome - ScreenTime App Usage", "Biome", "Timestamp", "SEGB State", "Bundle ID", "Event (as stored)");
        Table(c, state, ["com.x.app", "/x"]);
        Table(c, kc, ["090", "100", "com.x.app"], ["290", "300", "com.x.app"]);
        Table(c, biome, ["200", "Written", "com.x.app", "1"]);
        var s = Read(c, "com.x.app", false, state, kc, biome);
        Assert.Contains(s.Facts, f => f is { Label: "End Time", Value: "300", When: "300", Source: "knowledgeC - App Usage · End Time", Rows: 2 });
        Assert.Contains(s.Facts, f => f is { Label: "Timestamp", Value: "200", Source: "Biome - ScreenTime App Usage · Timestamp" });
    }

    [Fact]
    public void Standby_counters_stay_as_recorded_without_a_row_date()
    {
        using var c = new SyntheticCase();
        var standby = Dated("App Standby Buckets", "App Standby", ["Package Name", "User ID", "Standby Bucket", "Next Estimated App Launch",
            "Last Used By User (device-on ms)"], "Next Estimated App Launch");
        Table(c, standby, ["com.x.app", "0", "ACTIVE", "", "123456"]);
        var f = Read(c, "com.x.app", true, standby).Facts.Single(x => x.Label == "Last Used By User (device-on ms)");
        Assert.Equal(("123456", "", "User ID: 0"), (f.Value, f.When, f.Scope));
    }

    [Fact]
    public void Permissions_list_every_row_per_android_user_and_runtime_permissions_match_on_name()
    {
        using var c = new SyntheticCase();
        var grants = Art("Permission Grants (Permission Store)", "Permissions", "Package Name", "App ID", "Android User", "Permission", "Granted", "Permission Flags");
        var runtime = Art("runtimePerms", "Permissions", "User", "Type", "Name", "Permission", "Granted?", "Flag");
        Table(c, grants, ["com.x.app", "10123", "0", "android.permission.CAMERA", "true", "0"],
            ["com.x.app", "10123", "0", "android.permission.RECORD_AUDIO", "false", "0"],
            ["com.x.app", "1010123", "10", "android.permission.CAMERA", "true", "0"]);
        Table(c, runtime, ["0", "runtime", "com.x.app", "android.permission.CAMERA", "true", "0"]);
        var s = Read(c, "com.x.app", true, grants, runtime);
        var store = s.Facts.Where(f => f.Source == "Permission Grants (Permission Store) · Permission").ToList();
        Assert.Equal(3, store.Count);
        Assert.All(store, f => Assert.Equal(("no date recorded in this source", AppSection.Permissions), (f.When, f.Section)));
        Assert.Equal(["Android User: 0", "Android User: 0", "Android User: 10"], store.Select(f => f.Scope).Order());
        Assert.Contains(store, f => f is { Label: "android.permission.RECORD_AUDIO", Value: "Granted: false · Permission Flags: 0" });
        Assert.Contains(s.Facts, f => f is { Label: "android.permission.CAMERA", Source: "runtimePerms · Permission", Scope: "User: 0" });
    }

    [Fact]
    public void Usage_stats_event_rows_are_not_called_last_use_and_carry_their_event_type()
    {
        using var c = new SyntheticCase();
        var usage = Art("Usage Stats", "Usage Stats", "User (UID)", "Timestamp / Last Time Active", "Usage Type", "Package", "Event Type", "Interval");
        Table(c, usage, ["0", "500", "event-log", "com.x.app", "ACTIVITY_PAUSED", ""]);
        var s = Read(c, "com.x.app", true, usage);
        Assert.DoesNotContain(s.Facts, f => f.Label.Contains("last use", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(s.Facts, f => f is { Label: "Event Type", Value: "ACTIVITY_PAUSED", When: "500" });
    }

    [Fact]
    public void Biome_rows_keep_their_SEGB_state_scope_and_extension_rows_name_the_recorded_id()
    {
        using var c = new SyntheticCase();
        var state = Art("Application State", "Installed Apps", "Bundle ID", "Bundle Path");
        var biome = Art("Biome - ScreenTime App Usage", "Biome", "Timestamp", "SEGB State", "Bundle ID", "Event (as stored)");
        Table(c, state, ["net.app.X", "/x"]);
        Table(c, biome, ["1", "Written", "net.app.X", "1"], ["2", "Deleted", "net.app.X.Widget", "0"]);
        var s = Read(c, "net.app.X", false, state, biome);
        var events = s.Facts.Where(f => f.Label == "Event (as stored)").ToList();
        Assert.Equal(["SEGB State: Deleted", "SEGB State: Written"], events.Select(f => f.Scope).Order());
        Assert.Equal("net.app.X.Widget", events.Single(f => f.Scope.EndsWith("Deleted")).As);
        Assert.Equal("", events.Single(f => f.Scope.EndsWith("Written")).As);
    }

    [Fact]
    public void Content_keeps_app_values_apart_without_backups_and_counts_messages_with_media()
    {
        using var c = new SyntheticCase();
        ArtifactInfo Chat(string name, params string[] cols) => new()
        {
            Category = "WhatsApp", Name = name, TableName = name.ToLowerInvariant().Replace(' ', '_'), RecordCount = 3,
            Columns = [.. cols.Select(x => new ColumnInfo(x.ToLowerInvariant().Replace(' ', '_'), x,x == "Media" ? "media" : null))],
            Conversation = new ConversationView("chat_id", null, "message", null, null, null, null, null, "media", []),
        };
        var live = Chat("WhatsApp - Messages", "Chat ID", "Message", "App", "Media");
        var backup = Chat("WhatsApp - Backup Messages", "Chat ID", "Message", "Backup", "Media");
        Table(c, live, ["c1", "hi", "WhatsApp", ""], ["c1", "pic", "WhatsApp", "a.jpg"], ["c2", "yo", "WhatsApp (Android user 10)", "b.jpg"]);
        Table(c, backup, ["c1", "hi", "msgstore.db.crypt14", "a.jpg"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var app = new AppEntry("com.whatsapp", "WhatsApp", AppOrigin.Installed, [live, backup], []);
        var content = AppSummaries.Read(con, app, [live, backup], true).Content.OrderBy(x => x.App).ToList();
        Assert.Equal([new AppContent("WhatsApp", 1, 2, 1, 0), new AppContent("WhatsApp (Android user 10)", 1, 1, 1, 0)], content);
    }

    [Fact]
    public void Origin_states_the_group_and_what_it_was_read_from()
    {
        using var c = new SyntheticCase();
        var info = Art("package_info", "Installed Apps", "Name", "Public Flags", "Code Path");
        var usage = Art("Usage Stats", "Usage Stats", "Timestamp / Last Time Active", "Package");
        Table(c, info, ["com.pre.app", "0x81", "/product/app/Pre"], ["com.user.app", "0x0", "/data/app/User"]);
        Table(c, usage, ["1", "com.gone.app"]);
        string Origin(string id) => Read(c, id, true, info, usage).Facts.Single(f => f.Label == "Origin").Value;
        Assert.Equal("Preinstalled: Public Flags 0x81 with SYSTEM (0x1), UPDATED_SYSTEM_APP (0x80); Code Path under /product", Origin("com.pre.app"));
        Assert.Equal("Installed by the user: Public Flags 0x0 without SYSTEM (0x1)", Origin("com.user.app"));
        Assert.Equal("Not installed (traces only): absent from package_info", Origin("com.gone.app"));
        Assert.Contains(Read(c, "com.pre.app", true, info, usage).Facts, f => f is { Section: AppSection.Storage, Label: "Code Path", Value: "/product/app/Pre" });
    }

    [Fact]
    public void On_iOS_the_origin_reads_factory_install_source_app_vpp_and_the_Screen_Time_distributor()
    {
        using var c = new SyntheticCase();
        var meta = Art("Apps - Itunes Metadata", "Installed Apps", "Bundle ID", "Factory Install", "Source App", "Sideloaded?");
        var screen = Art("Screen Time Store - Installed Apps", "Screen Time", "Store", "Bundle Identifier", "Distributor ID");
        Table(c, meta, ["com.pre.app", "True", "com.apple.AppStore", "False"], ["com.store.app", "False", "com.apple.AppStore", "False"],
            ["com.tf.app", "False", "com.apple.TestFlight", "False"], ["com.vpp.app", "False", "com.apple.AppStore", "True"], ["com.alt.app", "False", "", "False"]);
        Table(c, screen, ["Local", "com.alt.app", "eu.alt.market"], ["Local", "com.store.app", "com.apple.AppStore"]);
        string Origin(string id) => Read(c, id, false, meta, screen).Facts.Single(f => f.Label == "Origin").Value;
        Assert.Equal("Preinstalled: iTunesMetadata isFactoryInstall True", Origin("com.pre.app"));
        Assert.Equal("Installed by the user from the App Store: iTunesMetadata Source App com.apple.AppStore", Origin("com.store.app"));
        Assert.Equal("Installed by the user, not from the App Store: iTunesMetadata Source App com.apple.TestFlight", Origin("com.tf.app"));
        Assert.StartsWith("Installed through device management: iTunesMetadata sideLoadedDeviceBasedVPP True", Origin("com.vpp.app"));
        Assert.Equal("Installed by the user, not from the App Store: Screen Time distributor eu.alt.market", Origin("com.alt.app"));
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [meta, screen]).Apps;
        Assert.Equal(AppOrigin.Preinstalled, apps.Single(a => a.Id == "com.pre.app").Origin);
        Assert.Equal(AppOrigin.Installed, apps.Single(a => a.Id == "com.store.app").Origin);
    }
}
