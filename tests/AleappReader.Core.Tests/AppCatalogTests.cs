using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public class AppCatalogTests
{
    internal static ArtifactInfo Art(string name, string category, string[] cols, string? source = null) => new()
    {
        Category = category, Name = name, TableName = name.ToLowerInvariant().Replace(' ', '_'), RecordCount = 1, SourcePath = source,
        Columns = [.. cols.Select(c => new ColumnInfo(c.ToLowerInvariant().Replace(' ', '_'), c, null))],
    };

    internal static void Table(SyntheticCase c, ArtifactInfo a, params string[][] rows)
    {
        using var w = new SqliteConnection($"Data Source={Path.Combine(c.Report, "_lava_artifacts.db")};Pooling=False");
        w.Open();
        using var cmd = w.CreateCommand();
        cmd.CommandText = $"CREATE TABLE {ArtifactQuery.Q(a.TableName)} ({string.Join(", ", a.Columns.Select(x => ArtifactQuery.Q(x.Sql) + " TEXT"))})";
        cmd.ExecuteNonQuery();
        foreach (var r in rows)
        {
            cmd.CommandText = $"INSERT INTO {ArtifactQuery.Q(a.TableName)} VALUES ({string.Join(", ", r.Select((_, i) => "@p" + i))})";
            cmd.Parameters.Clear();
            for (var i = 0; i < r.Length; i++) cmd.Parameters.AddWithValue("@p" + i, r[i]);
            cmd.ExecuteNonQuery();
        }
    }

    [Fact]
    public void WhatsApp_and_WhatsApp_Business_stay_apart_also_in_one_table()
    {
        // the columns of LEXIS's WhatsApp - Account Identification (iOS keeps both apps in it); the values are invented
        using var c = new SyntheticCase();
        string[] cols = ["App", "Account ID", "Number Source", "Push Name", "Reason Number Not Found"];
        var both = Art("WhatsApp - Account Identification", "WhatsApp", cols);
        both.RecordCount = 2;
        Table(c, both, ["WhatsApp", "15550001111", "", "Ann", ""], ["WhatsApp Business", "15550002222", "", "Ann Shop", ""]);
        var business = Art("WhatsApp - LID Map", "WhatsApp", ["LID JID", "Phone JID", "App"]);
        business.RecordCount = 2;
        Table(c, business, ["1@lid", "15550003333@s.whatsapp.net", "WhatsApp Business"], ["2@lid", "15550004444@s.whatsapp.net", "WhatsApp Business (Android user 10)"]);
        // a backup's rows name the app in their Backup value
        var backup = Art("WhatsApp Backups - Call Logs", "WhatsApp", ["Call Start Timestamp", "Backup"]);
        Table(c, backup, ["1700000000", "WhatsApp Business (com.whatsapp.w4b) · +15550002222"]);
        var other = Art("Screen Time", "Screen Time", ["App"]);
        Table(c, other, ["WhatsApp Business"]);
        using var con = CaseSession.OpenReadOnly(Path.Combine(c.Report, "_lava_artifacts.db"));

        var parts = AppCatalog.PartsByApp(con, both);
        Assert.Equal(["WhatsApp 1", "WhatsApp Business 1"], parts.Select(p => $"{p.App} {p.Count}").Order());
        Assert.All(parts, p => Assert.Equal(1, ArtifactQuery.Query(con, both, new PageRequest(ColumnFilters: [p.Filter!])).Total));
        // one app only: the whole table, under that app; an artifact of any other app is never split
        Assert.Equal([new AppPart("WhatsApp Business", null, 2)], AppCatalog.PartsByApp(con, business));
        Assert.Equal([new AppPart("WhatsApp Business", null, 1)], AppCatalog.PartsByApp(con, backup));
        Assert.Equal([new AppPart("Screen Time", null, 1)], AppCatalog.PartsByApp(con, other));
        Assert.Equal("WhatsApp", AppCatalog.LabelOf("WhatsApp (Android user 10)"));
        Assert.Null(AppCatalog.LabelOf("com.whatsapp"));

        var roster = AccountRoster.Collect(con, [both]);
        Assert.Equal(["WhatsApp 15550001111", "WhatsApp Business 15550002222"], roster.Select(e => $"{e.Service} {e.Account}").Order());
    }

    [Fact]
    public void Anyof_matches_exactly_one_of_its_lines()
    {
        var f = new ColumnFilter("bundle_id", "anyof", "a.b\na.b.c");
        Assert.True(f.Matches("a.b.c", false));
        Assert.False(f.Matches("a.b.cd", false));
        using var c = new SyntheticCase();
        var t = Art("Biome - In Focus", "Biome", ["Bundle ID"]);
        Table(c, t, ["a.b"], ["a.b.c"], ["a.b.cd"], ["A.B"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        Assert.Equal(2, ArtifactQuery.Query(con, t, new PageRequest(ColumnFilters: [f])).Total);
    }

    [Fact]
    public void Values_go_to_the_longest_app_they_are_or_extend()
    {
        using var c = new SyntheticCase();
        var state = Art("Application State", "Installed Apps", ["Bundle ID", "Bundle Path", "Sandbox Path"]);
        var focus = Art("Biome - In Focus", "Biome", ["Timestamp", "Bundle ID", "Action"]);
        var perms = Art("Permissions", "Permissions", ["Name", "Package", "Protection"]);
        Table(c, state, ["net.whatsapp.WhatsApp", "", ""], ["net.whatsapp.WhatsAppSMB", "", ""], ["com.apple.mobilesafari", "", ""]);
        Table(c, focus, ["1", "net.whatsapp.WhatsApp", "x"], ["2", "net.whatsapp.WhatsApp", "x"], ["3", "net.whatsapp.WhatsApp.Intents", "x"],
            ["4", "net.whatsapp.WhatsAppSMB", "x"], ["5", "com.apple.mobilesafari", "x"], ["6", "com.example.gone", "x"], ["7", "backboardd", "x"],
            ["8", "com.apple.springboard.daemon", "x"]);
        Table(c, perms, ["net.whatsapp.WhatsApp.permission.X", "net.whatsapp.WhatsApp", "normal"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [state, focus, perms]).Apps.ToDictionary(a => a.Id);
        // daemons of the system and values that are no app ID are no apps
        Assert.Equal(["com.apple.mobilesafari", "com.example.gone", "net.whatsapp.WhatsApp", "net.whatsapp.WhatsAppSMB"], apps.Keys.Order(StringComparer.Ordinal));
        var wa = apps["net.whatsapp.WhatsApp"];
        var used = wa.Rows.Single(r => r.Artifact == focus);
        Assert.Equal((3L, "anyof"), (used.Count, used.Filter.Op));
        Assert.Equal(["net.whatsapp.WhatsApp", "net.whatsapp.WhatsApp.Intents"], used.Filter.Value!.Split('\n').Order(StringComparer.Ordinal));
        // WhatsApp Business is not an extension of WhatsApp
        Assert.Equal(new ColumnFilter("bundle_id", "equals", "net.whatsapp.WhatsAppSMB"), apps["net.whatsapp.WhatsAppSMB"].Rows.Single(r => r.Artifact == focus).Filter);
        // the permissions' Name column is no app column: one row, from Package
        // usage traces, app lists and permissions are technical data
        Assert.Equal([("Application State", true, 1L), ("Biome - In Focus", true, 3L), ("Permissions", true, 1L)],
            wa.Rows.Select(r => (r.Artifact.Name, r.Technical, r.Count)));
        Assert.True(apps["com.apple.mobilesafari"].System);
        Assert.False(apps["com.example.gone"].System);
        Assert.Empty(apps["com.example.gone"].Own);
    }

    [Fact]
    public void Containers_and_app_groups_resolve_to_the_bundle_and_data_splits_by_what_the_user_sees()
    {
        using var c = new SyntheticCase();
        const string data = "11111111-2222-3333-4444-555555555555", group = "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE";
        var state = Art("Application State", "Installed Apps", ["Bundle ID", "Bundle Path", "Sandbox Path"]);
        var groups = Art("Bundle ID by AppGroup and PluginKit IDs", "Installed Apps", ["Bundle ID", "Type", "Directory GUID", "Path"]);
        var chats = Art("WhatsApp - Messages", "WhatsApp", ["Message", "Chat"], $"private/var/mobile/Containers/Data/Application/{data}/Documents/ChatStorage.sqlite");
        var shared = Art("WhatsApp - Contacts", "WhatsApp Shared", ["Contact"], $"private/var/mobile/Containers/Shared/AppGroup/{group}/ContactsV2.sqlite");
        Table(c, state, ["net.whatsapp.WhatsApp", "", $"/private/var/mobile/Containers/Data/Application/{data}"]);
        Table(c, groups, ["group.net.whatsapp.WhatsApp.shared", "AppGroup", group, ""]);
        Table(c, chats, ["hi", "1"]);
        Table(c, shared, ["Ann"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var cat = AppCatalog.Read(con, [state, groups, chats, shared]);
        var wa = Assert.Single(cat.Apps);
        // no label recorded: the module's category does not name the app
        Assert.Equal(("net.whatsapp.WhatsApp", "", "net.whatsapp.WhatsApp"), (wa.Id, wa.Name, wa.Title));
        Assert.Equal([shared, chats], wa.Own.OrderBy(a => a.Name, StringComparer.Ordinal));
        Assert.Equal(["Application State", "Bundle ID by AppGroup and PluginKit IDs"], wa.Rows.Select(r => r.Artifact.Name));
        // what the user sees in the app is user data, the app's logs are technical, whichever module parsed them
        Assert.False(AppCatalog.IsTechnical(chats));
        Assert.True(AppCatalog.IsTechnical(Art("WhatsApp - Log Sessions", "WhatsApp", ["Session"])));
        Assert.False(AppCatalog.IsTechnical(Art("Siri Remembers - Messages", "Siri Remembers", ["Message"])));
        Assert.True(AppCatalog.IsTechnical(Art("Installed Apps - App Store Download Packages", "Installed Apps", ["Bundle ID"])));
        Assert.False(AppCatalog.IsTechnical(Art("Badoo - Users", "Badoo", ["Name"])));
        Assert.True(AppCatalog.IsTechnical(Art("ChatGPT - User Settings", "ChatGPT", ["Key"])));
        Assert.True(AppCatalog.IsTechnical(Art("Biome - User Activity Metadata", "Biome", ["Bundle ID"])));
    }

    [Fact]
    public void A_file_is_the_app_s_whose_folder_holds_it_or_whose_artifact_lists_it()
    {
        using var c = new SyntheticCase();
        const string data = "11111111-2222-3333-4444-555555555555", group = "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE",
            unmapped = "99999999-8888-7777-6666-555555555555";
        var state = Art("Application State", "Installed Apps", ["Bundle ID", "Bundle Path", "Sandbox Path"]);
        var groups = Art("Bundle ID by AppGroup and PluginKit IDs", "Installed Apps", ["Bundle ID", "Type", "Directory GUID", "Path"]);
        var chats = Art("WhatsApp - Messages", "WhatsApp", ["Message", "Chat"], $"private/var/mobile/Containers/Data/Application/{data}/Documents/ChatStorage.sqlite");
        Table(c, state, ["net.whatsapp.WhatsApp", "", $"/private/var/mobile/Containers/Data/Application/{data}"]);
        Table(c, groups, ["group.net.whatsapp.WhatsApp.shared", "AppGroup", group, ""]);
        Table(c, chats, ["hi", "1"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var cat = AppCatalog.Read(con, [state, groups, chats]);
        const string wa = "net.whatsapp.WhatsApp";
        Assert.Equal(wa, cat.AppOfPath($"/private/var/mobile/Containers/Data/Application/{data.ToLowerInvariant()}/Library/a.jpg"));
        Assert.Equal(wa, cat.AppOfPath($"/private/var/mobile/Containers/Shared/AppGroup/{group}/Message/Media/b.jpg"));
        Assert.Null(cat.AppOfPath($"/private/var/mobile/Containers/Data/Application/{unmapped}/c.jpg")); // no artifact maps it
        Assert.Null(cat.AppOfPath("/private/var/mobile/Media/DCIM/100APPLE/IMG_0001.HEIC"));
        // an iTunes backup names the bundle; an extension or group is the app's it extends
        Assert.Equal(wa, cat.AppOfPath("AppDomain-net.whatsapp.WhatsApp/Library/d.jpg"));
        Assert.Equal(wa, cat.AppOfPath("AppDomainPlugin-net.whatsapp.WhatsApp.ShareExtension/tmp/e.jpg"));
        Assert.Equal(wa, cat.AppOfPath("AppDomainGroup-group.net.whatsapp.WhatsApp.shared/Media/f.jpg"));
        Assert.Equal("com.whatsapp", cat.AppOfPath("/data/data/com.whatsapp/files/g.jpg")); // Android: the package folder
        Assert.Equal(wa, cat.Find("NET.WHATSAPP.WHATSAPP")?.Id);
        static MediaRef M(string path, string artifact) => new(path, Path.GetFileName(path), null, path, null, null, "m", artifact);
        MediaRef[] files = [M($"private/var/mobile/Containers/Shared/AppGroup/{group}/x.jpg", "Other - Media"),
            M("private/var/mobile/Media/DCIM/100APPLE/y.jpg", "WhatsApp - Messages"), M("private/var/mobile/Media/DCIM/100APPLE/z.jpg", "Photos")];
        Assert.Equal(new Dictionary<string, int> { [wa] = 2 }, cat.MediaCounts(files));
        Assert.Equal([true, true, false], files.Select(cat.Holds(cat.Find(wa)!)));
    }

    [Fact]
    public void A_value_names_an_app_by_its_package_its_recorded_name_or_the_label_its_module_gives_it()
    {
        AppEntry wa = new("com.whatsapp", "WhatsApp", AppOrigin.Installed, [], []), w4b = new("com.whatsapp.w4b", "", AppOrigin.Installed, [], []);
        Assert.True(AppCatalog.Names(wa, "WhatsApp"));
        Assert.True(AppCatalog.Names(wa, "WhatsApp (Android user 10)"));
        Assert.True(AppCatalog.Names(wa, "WhatsApp (com.whatsapp) · +39111 · msgstore.db.crypt15 · no message"));
        Assert.True(AppCatalog.Names(wa, "com.whatsapp"));
        Assert.False(AppCatalog.Names(wa, "WhatsApp Business"));
        Assert.False(AppCatalog.Names(wa, "WhatsApp Business (com.whatsapp.w4b) · +39222 · msgstore.db.crypt15 · no message"));
        Assert.True(AppCatalog.Names(w4b, "WhatsApp Business"));                 // no recorded name: the module's label
        Assert.True(AppCatalog.Names(w4b, "WhatsApp Business (Android user 10)"));
        Assert.False(AppCatalog.Names(w4b, "WhatsApp"));
        Assert.False(AppCatalog.Names(w4b, "+39222"));
        Assert.True(AppCatalog.Names(new AppEntry("net.whatsapp.WhatsAppSMB", "", AppOrigin.Installed, [], []), "WhatsApp Business")); // iOS
        Assert.False(AppCatalog.Names(new AppEntry("net.whatsapp.WhatsApp", "", AppOrigin.Installed, [], []), "WhatsApp Business"));
        // a value naming no app (an account number) stays with each app; one naming another app goes
        var mine = AppCatalog.Mine(w4b, [wa, w4b])!;
        Assert.Equal([true, false, true, true], new[] { "WhatsApp Business", "WhatsApp", "+39111", "" }.Select(mine));
        Assert.Null(AppCatalog.Mine(wa, [wa])); // one app reads the module: nothing to split
    }

    [Fact]
    public void A_module_reading_two_apps_gives_each_its_own_rows_and_files()
    {
        using var c = new SyntheticCase();
        const string src = "data/data/com.whatsapp/databases/msgstore.db\ndata/data/com.whatsapp.w4b/databases/msgstore.db";
        const string b1 = "WhatsApp (com.whatsapp) · +391 · msgstore.db.crypt15 · no message",
                     b2 = "WhatsApp Business (com.whatsapp.w4b) · +392 · msgstore.db.crypt15 · no message";
        var contacts = Art("WhatsApp - Contacts", "WhatsApp", ["Name", "Account ID", "App"], src);
        var profile = Art("WhatsApp - User Profile", "WhatsApp", ["Name"], src);
        var backups = Art("WhatsApp Backups - One To One Messages", "WhatsApp", ["Message", "Backup"], src);
        Table(c, contacts, ["a", "+391", "WhatsApp"], ["b", "+391", "WhatsApp"], ["c", "+392", "WhatsApp Business"], ["d", "+393", "WhatsApp (Android user 10)"]);
        Table(c, profile, ["me"]);
        Table(c, backups, ["hi", b1], ["yo", b2], ["x", b2]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var cat = AppCatalog.Read(con, [contacts, profile, backups], android: true);
        AppEntry wa = cat.Find("com.whatsapp")!, w4b = cat.Find("com.whatsapp.w4b")!;
        Assert.Equal(new[] { contacts, profile, backups }, w4b.Own);
        Assert.NotNull(cat.Mine(wa, [contacts]));
        // the App column, else the Backup value, says whose a row is; a table with neither stays whole with each app
        Assert.Equal((new ColumnFilter("app", "anyof", "WhatsApp\nWhatsApp (Android user 10)"), 3L), cat.Part(wa, contacts));
        Assert.Equal((new ColumnFilter("app", "equals", "WhatsApp Business"), 1L), cat.Part(w4b, contacts));
        Assert.Equal((new ColumnFilter("backup", "equals", b2), 2L), cat.Part(w4b, backups));
        Assert.Equal(((ColumnFilter?)null, 1L), cat.Part(wa, profile));
        // a file in one app's folder is that app's only; one in neither stays with both
        static MediaRef M(string path, string artifact) => new(path, Path.GetFileName(path), null, path, null, null, "m", artifact);
        MediaRef[] files = [M("data/data/com.whatsapp.w4b/files/a.jpg", "WhatsApp Backups - One To One Messages"),
            M("data/data/com.whatsapp/files/b.jpg", "WhatsApp - Contacts"), M("sdcard/DCIM/c.jpg", "WhatsApp - Contacts")];
        Assert.Equal(new Dictionary<string, int> { ["com.whatsapp"] = 2, ["com.whatsapp.w4b"] = 2 }, cat.MediaCounts(files));
        Assert.Equal([false, true, true], files.Select(cat.Holds(wa)));
    }

    [Fact]
    public void A_data_container_named_only_by_its_metadata_plist_resolves_to_the_bundle()
    {
        using var c = new SyntheticCase();
        const string data = "11111111-2222-3333-4444-555555555555", bundle = "99999999-8888-7777-6666-555555555555";
        var boxes = Art("Bundle ID by App Container", "Installed Apps", ["Bundle ID", "Type", "Directory GUID", "Path"]);
        var chats = Art("Signal - Messages", "Signal", ["Message"], $"private/var/mobile/Containers/Data/Application/{data}/Library/signal.sqlite");
        var shipped = Art("Signal - Bundled Settings", "Signal Bundle", ["Key"], $"private/var/containers/Bundle/Application/{bundle}/Signal.app/Info.plist");
        Table(c, boxes, ["org.whispersystems.signal", "Data/Application", data, ""], ["org.whispersystems.signal", "Bundle/Application", bundle, ""]);
        Table(c, chats, ["hi"]);
        Table(c, shipped, ["k"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var app = Assert.Single(AppCatalog.Read(con, [boxes, chats, shipped]).Apps);
        Assert.Equal("org.whispersystems.signal", app.Id);
        Assert.Equal([shipped, chats], app.Own.OrderBy(a => a.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void A_container_manager_row_naming_a_daemon_creates_no_app()
    {
        using var c = new SyntheticCase();
        const string daemon = "DDDDDDDD-0000-0000-0000-000000000001", app = "EEEEEEEE-0000-0000-0000-000000000002";
        var state = Art("Application State", "Installed Apps", ["Bundle ID", "Bundle Path", "Sandbox Path"]);
        var mcm = Art("Container Manager State", "Installed Apps", ["Container Class", "Identifier", "Container UUID"]);
        var traces = Art("Daemon Traces", "Daemon Traces", ["Line"], $"private/var/mobile/Containers/Data/Application/{daemon}/Library/t.db");
        var notes = Art("Notely - Notes", "Notely", ["Note"], $"private/var/mobile/Containers/Data/Application/{app}/Documents/n.db");
        Table(c, state, ["com.example.notely", "", ""]);
        Table(c, mcm, ["App Data", "com.apple.some.daemon", daemon], ["App Data", "com.example.notely", app]);
        Table(c, traces, ["x"]);
        Table(c, notes, ["n"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [state, mcm, traces, notes]).Apps.ToDictionary(a => a.Id);
        Assert.DoesNotContain("com.apple.some.daemon", apps.Keys);
        Assert.Equal([notes], apps["com.example.notely"].Own);
    }

    [Fact]
    public void An_android_package_is_its_own_app_and_installed_lists_name_the_apps()
    {
        using var c = new SyntheticCase();
        var packages = Art("package_info", "Installed Apps", ["Name", "Install Time"]);
        var usage = Art("Usage Stats", "App Usage", ["Time", "Package"]);
        var itunes = Art("Apps - Itunes Metadata", "Installed Apps", ["Bundle ID", "Item Name"]);
        Table(c, packages, ["com.whatsapp", "1"]);
        Table(c, usage, ["1", "com.whatsapp"], ["2", "com.whatsapp.w4b"], ["3", "com.whatsapp.w4b"]);
        Table(c, itunes, ["com.example.app", "Example"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        // an uninstalled WhatsApp Business, only in the usage rows, is not WhatsApp's
        var apps = AppCatalog.Read(con, [packages, usage], android: true).Apps.ToDictionary(a => a.Id);
        Assert.Equal(["com.whatsapp", "com.whatsapp.w4b"], apps.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(2, apps["com.whatsapp.w4b"].Rows.Single().Count);
        Assert.Equal("Example", Assert.Single(AppCatalog.Read(con, [itunes]).Apps).Name);
    }

    [Fact]
    public void Labels_by_source_priority_never_the_category()
    {
        using var c = new SyntheticCase();
        var chats = Art("Chats - Messages", "Chats", ["Message"], "/data/data/com.whatsapp/databases/msgstore.db");
        var vending = Art("InstalledappsVending", "Installed Apps", ["Package Name", "Title"]);
        var apks = Art("Play Protect - APK Records", "Play Protect", ["Package", "App Label"]);
        Table(c, chats, ["hi"]);
        Table(c, vending, ["com.whatsapp", "Store title"]);
        Table(c, apks, ["com.whatsapp", "WhatsApp"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var wa = Assert.Single(AppCatalog.Read(con, [chats, vending, apks], android: true).Apps);
        Assert.Equal(("WhatsApp", "WhatsApp (com.whatsapp)", AppOrigin.Installed), (wa.Name, wa.Title, wa.Origin));
        Assert.Equal([chats], wa.Own);
    }

    [Fact]
    public void Android_origin_from_public_flags_and_code_path()
    {
        using var c = new SyntheticCase();
        var packages = Art("package_info", "Installed Apps", ["Name", "Code Path", "Public Flags"]);
        var orphans = Art("Orphaned Package User States", "Packages", ["Package", "User"]);
        var vending = Art("InstalledappsVending", "Installed Apps", ["Package Name", "Title"]);
        Table(c, packages, ["com.example.user", "/data/app/~~a/com.example.user-1", "0x0"], ["com.vendor.pre", "/product/app/Pre", "0x1"],
            ["com.vendor.upd", "/data/app/~~b/com.vendor.upd-2", "0x81"], ["com.vendor.int", "/system_ext/app/Int", "129"],
            ["com.android.settings", "/system/priv-app/Settings", "0x1"]);
        Table(c, orphans, ["com.example.gone", "0"]);
        Table(c, vending, ["com.example.past", "Past"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [packages, orphans, vending], android: true).Apps.ToDictionary(a => a.Id, a => (a.Origin, a.Partition, a.Updated));
        Assert.Equal((AppOrigin.Installed, "/data", false), apps["com.example.user"]);
        Assert.Equal((AppOrigin.Preinstalled, "/product", false), apps["com.vendor.pre"]);
        Assert.Equal((AppOrigin.Preinstalled, "/data", true), apps["com.vendor.upd"]);
        Assert.Equal((AppOrigin.Preinstalled, "/system_ext", true), apps["com.vendor.int"]); // flags as an integer
        Assert.Equal(AppOrigin.System, apps["com.android.settings"].Origin);
        Assert.Equal(AppOrigin.NotInstalled, apps["com.example.gone"].Origin);
        // the Play Store's list keeps apps downloaded in the past: not in package_info, not installed
        Assert.Equal(AppOrigin.NotInstalled, apps["com.example.past"].Origin);
    }

    [Fact]
    public void Apex_modules_shared_users_netstats_and_a_label_that_is_the_package()
    {
        using var c = new SyntheticCase();
        var packages = Art("package_info", "Installed Apps", ["Name", "Code Path", "Public Flags"]);
        var states = Art("Package State Per User", "Installed Apps", ["Package", "User ID"]);
        var frosting = Art("App Updates (Frosting.db)", "Installed Apps", ["App Package Name", "APK Path"]);
        var grants = Art("Permission Grants (Permission Store)", "Permissions", ["Package Name", "Permission"]);
        var netstats = Art("Netstats", "Network Usage", ["UID/Package", "Rx Bytes"]);
        var apks = Art("Play Protect - APK Records", "Play Protect", ["Package", "App Label"]);
        Table(c, packages, ["com.example.user", "/data/app/~~a/com.example.user-1", "0x0"]);
        Table(c, states, ["com.example.user", "0"], ["com.google.android.art", "0"]);
        // an APEX module is not written to packages.xml; its recorded path ends in .apex
        Table(c, frosting, ["com.google.android.art", "/data/apex/active/com.google.android.art@1.apex"],
            ["com.example.user", "/data/app/~~a/com.example.user-1/base.apk"]);
        // shared user IDs (sharedUserId) are not apps
        Table(c, grants, ["android.uid.system", "p"], ["android.media", "p"], ["com.google.uid.shared", "p"], ["com.example.user", "p"]);
        // netstats.py:429 writes "{package} ({uid})"
        Table(c, netstats, ["com.example.user (10234)", "5"], ["com.example.user (10234)", "6"], ["android.uid.system (1000)", "7"],
            ["com.example.gone (10300)", "8"]);
        Table(c, apks, ["com.example.user", "com.example.user"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [packages, states, frosting, grants, netstats, apks], android: true).Apps.ToDictionary(a => a.Id);
        Assert.Equal(["com.example.gone", "com.example.user", "com.google.android.art"], apps.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(AppOrigin.System, apps["com.google.android.art"].Origin);
        Assert.Equal(("App Updates (Frosting.db) · APK Path", "/data/apex/active/com.google.android.art@1.apex"), apps["com.google.android.art"].Apex.GetValueOrDefault());
        Assert.Equal("com.example.user", apps["com.example.user"].Title); // a label that is the package adds nothing
        Assert.Equal(2, apps["com.example.user"].Rows.Single(r => r.Artifact == netstats).Count);
        Assert.Equal(AppOrigin.NotInstalled, apps["com.example.gone"].Origin);
    }

    [Fact]
    public void Ios_origin_and_a_purchase_only_app()
    {
        using var c = new SyntheticCase();
        var state = Art("Application State", "Installed Apps", ["Bundle ID"]);
        var bought = Art("Purchased Apps History (storeUser)", "Installed Apps", ["App Name", "Bundle ID"]);
        Table(c, state, ["com.example.here"], ["com.apple.mobilesafari"]);
        Table(c, bought, ["Gone App", "com.example.gone"], ["Here App", "com.example.here"]);
        using var s = CaseSession.Open(c.Report);
        using var con = s.OpenDb();
        var apps = AppCatalog.Read(con, [state, bought]).Apps.ToDictionary(a => a.Id);
        Assert.Equal(AppOrigin.System, apps["com.apple.mobilesafari"].Origin);
        Assert.Equal((AppOrigin.Installed, "Here App"), (apps["com.example.here"].Origin, apps["com.example.here"].Name));
        Assert.Equal((AppOrigin.NotInstalled, "Gone App (com.example.gone)"), (apps["com.example.gone"].Origin, apps["com.example.gone"].Title));
    }
}
