using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public class SecurityPostureTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public void Dispose() { SqliteConnection.ClearAllPools(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void Dangerous_settings_and_the_patch_age_are_read_from_name_value_artifacts()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "_lava_data.lava"), """
            {"parser_info": {"leapp_name": "ALEAPP", "start_timestamp": 1714557600}, "processing_status": "Complete",
             "lava_db_name": "_lava_artifacts.db", "modules": [],
             "artifacts": {"Device Information": [
               {"name": "Settings Global", "tablename": "settingsglobal", "module": "settingsGlobalSystem",
                "column_map": {"user": "User", "name": "Name", "value": "Value"}, "record_count": 4},
               {"name": "Build Info", "tablename": "build", "module": "build",
                "column_map": {"key": "Key", "value": "Value"}, "record_count": 1}]}}
            """);
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_root, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE settingsglobal (user TEXT, name TEXT, value TEXT);
                INSERT INTO settingsglobal VALUES ('0','adb_enabled','1'), ('0','package_verifier_enable','0'),
                                                  ('0','development_settings_enabled','0'), ('0','wifi_on','1');
                CREATE TABLE build (key TEXT, value TEXT);
                INSERT INTO build VALUES ('ro.build.version.security_patch','2022-02-05');
                """);
        }
        using var s = CaseSession.Open(_root);
        var hits = SecurityPosture.Check(s);
        Assert.Equal(["adb_enabled = 1", "package_verifier_enable = 0", "ro.build.version.security_patch = 2022-02-05"],
                     hits.Select(h => h.Cell).Order().ToArray());
        Assert.Equal("patch of 2022-02-05, 27 months older than the report",
                     hits.Single(h => h.Indicator.Type == "security patch level").Indicator.Value);
    }

    [Fact]
    public void On_iOS_the_version_age_and_passcode_changes_are_read_and_android_settings_are_not()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "_lava_data.lava"), """
            {"parser_info": {"leapp_name": "iLEAPP", "start_timestamp": 1714557600}, "processing_status": "Complete",
             "lava_db_name": "_lava_artifacts.db", "modules": [],
             "artifacts": {"IOS Build": [
               {"name": "iOS Information", "tablename": "last_build", "module": "lastBuild",
                "column_map": {"property": "Property", "property_value": "Property Value"}, "record_count": 3},
               {"name": "Lockdownd Events", "tablename": "lockdownevents", "module": "lockdownEvents",
                "column_map": {"timestamp": "Timestamp", "event": "Event"}, "record_count": 2}]}}
            """);
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_root, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE last_build (property TEXT, property_value TEXT);
                INSERT INTO last_build VALUES ('ProductVersion','15.4'), ('ProductName','iPhone OS'), ('adb_enabled','1');
                CREATE TABLE lockdownevents (timestamp TEXT, event TEXT);
                INSERT INTO lockdownevents VALUES ('01/02/24 10:00:00.000','Device passcode changed'), ('01/02/24 10:00:00.000','Lockdownd startup');
                """);
        }
        using var s = CaseSession.Open(_root);
        Assert.True(s.Manifest.IsIos);
        var hits = SecurityPosture.Check(s);
        Assert.Equal(["iOS version", "passcode change"], hits.Select(h => h.Indicator.Type).Order().ToArray());
        Assert.Equal("iOS 15.4: its major release came out in September 2021, 2 year(s) before the report",
                     hits.Single(h => h.Indicator.Type == "iOS version").Indicator.Value);
    }

    [Fact]
    public void On_iOS_apps_not_from_the_App_Store_are_read_from_iTunesMetadata_and_Screen_Time()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "_lava_data.lava"), """
            {"parser_info": {"leapp_name": "iLEAPP", "start_timestamp": 1}, "processing_status": "Complete",
             "lava_db_name": "_lava_artifacts.db", "modules": [],
             "artifacts": {"Installed Apps": [
               {"name": "Apps - Itunes Metadata", "tablename": "get_appitunesmeta", "module": "appItunesmeta",
                "column_map": {"bundle_id": "Bundle ID", "source_app": "Source App", "sideloaded": "Sideloaded?"}, "record_count": 3},
               {"name": "Screen Time Store - Installed Apps", "tablename": "screentimestoreinstalledapps", "module": "screenTimeStore",
                "column_map": {"bundle_identifier": "Bundle Identifier", "distributor_id": "Distributor ID", "distributor_is_third_party": "Distributor Is Third Party"}, "record_count": 4}]}}
            """);
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_root, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE get_appitunesmeta (bundle_id TEXT, source_app TEXT, sideloaded TEXT);
                INSERT INTO get_appitunesmeta VALUES ('com.store.app','com.apple.AppStore','False'), ('com.tf.app','com.apple.TestFlight','False'),
                                                     ('com.vpp.app','com.apple.AppStore','True');
                CREATE TABLE screentimestoreinstalledapps (bundle_identifier TEXT, distributor_id TEXT, distributor_is_third_party TEXT);
                INSERT INTO screentimestoreinstalledapps VALUES ('com.store.app','com.apple.AppStore','No'), ('com.none.app',NULL,''),
                                                                ('com.alt.app','eu.alt.market','Yes'), ('com.odd.app','','Yes');
                """);
        }
        using var s = CaseSession.Open(_root);
        var hits = SecurityPosture.Check(s);
        Assert.Equal(["com.alt.app · distributor eu.alt.market", "com.odd.app · distributor -", "com.tf.app · Source App com.apple.TestFlight",
                      "com.vpp.app · sideLoadedDeviceBasedVPP True"], hits.Select(h => h.Cell).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("app assigned by device management", hits.Single(h => h.Cell.StartsWith("com.vpp.app", StringComparison.Ordinal)).Indicator.Type);
        Assert.Contains("marked as a third party", hits.Single(h => h.Cell.StartsWith("com.alt.app", StringComparison.Ordinal)).Indicator.Value);
    }

    void Android(string artifacts, string sql)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "_lava_data.lava"), """
            {"parser_info": {"leapp_name": "ALEAPP", "start_timestamp": 1714557600}, "processing_status": "Complete",
             "lava_db_name": "_lava_artifacts.db", "modules": [], "artifacts": {"Device Information": [
            """ + artifacts + "]}}");
        using var con = new SqliteConnection($"Data Source={Path.Combine(_root, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec(sql);
    }

    const string Secure = """
        {"name": "settingsSecure", "tablename": "settingssecure", "module": "settingsSecure",
         "column_map": {"user": "User", "name": "Name", "value": "Value", "package": "Package"}, "record_count": 5}
        """;
    const string SecureRows = """
        CREATE TABLE settingssecure (user TEXT, name TEXT, value TEXT, package TEXT);
        INSERT INTO settingssecure VALUES
          ('0','enabled_accessibility_services','com.example.spy/com.example.spy.Svc:com.android.talkback/.T:com.example.gone/.S',''),
          ('0','default_input_method','com.android.inputmethod.latin/.LatinIME',''),
          ('0','always_on_vpn_app','com.example.vpn',''), ('0','http_proxy',':0',''), ('0','global_http_proxy_host','10.0.0.9','');
        """;

    [Fact]
    public void Privileged_roles_proxies_admins_and_apps_from_outside_a_store_are_read_and_system_apps_left_out()
    {
        Android(Secure + """
            ,{"name": "package_info", "tablename": "get_package_info", "module": "packageInfo",
             "column_map": {"name": "Name", "install_originator": "Install Originator", "installer": "Installer", "code_path": "Code Path", "public_flags": "Public Flags"}, "record_count": 5},
            {"name": "Device Administrators and Profile Owners", "tablename": "deviceadmins", "module": "LEXIS_DeviceAdmins",
             "column_map": {"android_user": "Android User", "role": "Role", "package": "Package", "admin_component": "Admin Component"}, "record_count": 2}
            """, SecureRows + """
            CREATE TABLE get_package_info (name TEXT, install_originator TEXT, installer TEXT, code_path TEXT, public_flags TEXT);
            INSERT INTO get_package_info VALUES
              ('com.android.talkback','','','/product/app/TalkBack','0x0'),
              ('com.android.inputmethod.latin','','com.android.vending','/data/app/~~x/latin','0x38c8be45'),
              ('com.example.spy','com.android.chrome','com.google.android.packageinstaller','/data/app/~~y/spy','0x0'),
              ('com.example.vpn','','com.android.vending','/data/app/~~z/vpn','0x0'),
              ('com.example.mdm','','','/data/app/~~w/mdm','0x0');
            CREATE TABLE deviceadmins (android_user TEXT, role TEXT, package TEXT, admin_component TEXT);
            INSERT INTO deviceadmins VALUES ('0','device admin','com.example.spy','com.example.spy/.Admin'),
                                                     ('0','device owner','com.android.talkback','com.android.talkback/.X');
            """);
        using var s = CaseSession.Open(_root);
        var hits = SecurityPosture.Check(s);
        Assert.Equal([
            "always_on_vpn_app = com.example.vpn", "com.example.mdm · installer -", "com.example.spy · installer com.google.android.packageinstaller",
            "device admin: com.example.spy", "enabled_accessibility_services = com.example.gone/.S",
            "enabled_accessibility_services = com.example.spy/com.example.spy.Svc", "global_http_proxy_host = 10.0.0.9"],
            hits.Select(h => h.Cell).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("accessibility service: it can read the screen and act for the user (installer com.google.android.packageinstaller, originator com.android.chrome)",
                     hits.Single(h => h.Cell.Contains("spy.Svc")).Indicator.Value);
        Assert.EndsWith("(not in package_info)", hits.Single(h => h.Cell.Contains("gone")).Indicator.Value);
        Assert.Equal("not installed by an app store: no installer recorded", hits.Single(h => h.Cell.StartsWith("com.example.mdm")).Indicator.Value);
    }

    [Fact]
    public void Without_package_info_every_role_holder_is_listed_and_no_app_is_judged()
    {
        Android(Secure, SecureRows);
        using var s = CaseSession.Open(_root);
        var hits = SecurityPosture.Check(s);
        Assert.Equal(5, hits.Count(h => h.Indicator.Type == "privileged app role")); // spy, talkback, gone, keyboard, vpn
        Assert.DoesNotContain(hits, h => h.Indicator.Type == "app not from a store");
        Assert.Equal("keyboard in use: it receives what is typed", hits.Single(h => h.Cell.StartsWith("default_input_method")).Indicator.Value);
    }

    [Fact]
    public void On_iOS_the_shutdown_log_processes_iLEAPP_marks_are_read()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "_lava_data.lava"), """
            {"parser_info": {"leapp_name": "iLEAPP", "start_timestamp": 1714557600}, "processing_status": "Complete",
             "lava_db_name": "_lava_artifacts.db", "modules": [],
             "artifacts": {"Sysdiagnose": [
               {"name": "Sysdiagnose - Shutdown Log Processes", "tablename": "sysshutdownprocesses", "module": "sysShutdown",
                "column_map": {"pid": "PID", "path": "Path", "location_indicator": "Location Indicator"}, "record_count": 2}]}}
            """);
        using (var con = new SqliteConnection($"Data Source={Path.Combine(_root, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE sysshutdownprocesses (pid TEXT, path TEXT, location_indicator TEXT);
                INSERT INTO sysshutdownprocesses VALUES ('11','/private/var/db/example','path in /private/var/db/'), ('12','/usr/libexec/x','');
                """);
        }
        using var s = CaseSession.Open(_root);
        var hit = Assert.Single(SecurityPosture.Check(s));
        Assert.Equal(("/private/var/db/example", "shutdown log process"), (hit.Cell, hit.Indicator.Type));
        Assert.StartsWith("path in /private/var/db/ (marked by iLEAPP)", hit.Indicator.Value);
    }

    [Theory]
    [InlineData("18.7", "September 2024")]
    [InlineData("26.1", "September 2025")]
    [InlineData("7.1.2", "September 2013")]
    public void Ios_major_releases_are_dated(string v, string when) => Assert.Contains(when, SecurityPosture.IosAge(v, null));

    [Fact]
    public void Root_traces_follow_the_platform()
    {
        string[] files = ["Dump/data/adb/magisk/busybox", "filesystem1/private/var/jb/usr/bin/x"];
        Assert.Equal(["filesystem1/private/var/jb"], RootTraces.Set(ios: true).ScanFiles(files).Select(h => h.Cell));
        Assert.Equal(["Dump/data/adb/magisk"], RootTraces.Set(ios: false).ScanFiles(files).Select(h => h.Cell));
        Assert.Equal(RootTraces.Set(ios: true).Count + RootTraces.Set(ios: false).Count, RootTraces.Set().Count);
    }
}
