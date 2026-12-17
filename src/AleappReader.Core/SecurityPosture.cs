using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>
/// Android: settings that weaken the device's defences, and how old its security patch was, read from any name/value
/// artifact of the report (Settings Global, Settings Secure, Settings System, Build Info); the apps the system image did
/// not ship that hold a privileged role (accessibility, notification access, keyboard, always-on VPN, device
/// administration); a global proxy; and the apps no app store installed (package_info). The ideas follow MVT's
/// dangerous-settings check and the stalkerware checks of tools such as PhoneHackScan; the lists and the code are this
/// project's.
/// iOS: the iOS version and how old its major release was (iOS Information, iTunes Backup Information), the passcode
/// changes logged by lockdownd, the shutdown.log processes iLEAPP marks for their location, and the apps iTunesMetadata
/// (Source App, sideLoadedDeviceBasedVPP) or Screen Time (Distributor ID) do not give to the App Store. Each hit is a record the
/// examiner can open; a hit is a lead, and no hit is not a clean device.
/// From the extraction's file list (<see cref="CheckFiles"/>): the certificate authorities a user or an app added
/// (Android), the configuration profiles installed and the apps that carry a provisioning profile (iOS).
/// </summary>
public static partial class SecurityPosture
{
    public const string Collection = "Device security posture";
    const string PatchKey = "ro.build.version.security_patch";
    static readonly string[] IosVersionKeys = ["ProductVersion", "Product Version"];

    static readonly Dictionary<string, (string Value, string Meaning)> Dangerous = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adb_enabled"] = ("1", "USB debugging enabled"),
        ["adb_wifi_enabled"] = ("1", "wireless debugging enabled"),
        ["development_settings_enabled"] = ("1", "developer options enabled"),
        ["install_non_market_apps"] = ("1", "installation from unknown sources allowed"),
        ["package_verifier_enable"] = ("0", "Play Protect app verification disabled"),
        ["package_verifier_user_consent"] = ("-1", "Play Protect scanning declined by the user"),
        ["verifier_verify_adb_installs"] = ("0", "apps installed over USB are not verified"),
        ["upload_apk_enable"] = ("0", "unknown apps are not sent for scanning"),
        ["mock_location"] = ("1", "mock locations allowed"),
        // system properties, when a report lists them
        ["ro.boot.flash.locked"] = ("0", "bootloader unlocked: the system the device starts is not bound to the manufacturer's"),
        ["ro.boot.vbmeta.device_state"] = ("unlocked", "bootloader unlocked: the system the device starts is not bound to the manufacturer's"),
        ["ro.debuggable"] = ("1", "debuggable system build: adb can run as root"),
        ["ro.secure"] = ("0", "insecure system build: adb shell runs as root"),
    };

    /// <summary>ro.boot.verifiedbootstate other than green (Android Verified Boot's own colours).</summary>
    static readonly Dictionary<string, string> BootStates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["orange"] = "bootloader unlocked: the system started is not verified",
        ["yellow"] = "the system started is verified against a key set by the user, not the manufacturer's",
        ["red"] = "the system started failed its verification",
    };

    // settings naming the apps that hold a privileged role: components "pkg/cls:pkg/cls", or one package for the VPN
    static readonly Dictionary<string, string> Roles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enabled_accessibility_services"] = "accessibility service: it can read the screen and act for the user",
        ["enabled_notification_listeners"] = "notification access: it can read the notifications",
        ["default_input_method"] = "keyboard in use: it receives what is typed",
        ["always_on_vpn_app"] = "always-on VPN: the device's traffic goes through it",
    };

    static readonly string[] ProxyKeys = ["http_proxy", "global_http_proxy_host", "global_proxy_pac_url"];

    // installers that are app stores: Google Play (com.google.android.feedback on old Android), Amazon, Samsung, Huawei,
    // Honor, Xiaomi, Oppo/OnePlus/realme, vivo, F-Droid
    static readonly HashSet<string> Stores = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.android.vending", "com.google.android.feedback", "com.amazon.venezia", "com.sec.android.app.samsungapps",
        "com.huawei.appmarket", "com.hihonor.appmarket", "com.xiaomi.market", "com.xiaomi.mipicks", "com.heytap.market",
        "com.oppo.market", "com.bbk.appstore", "org.fdroid.fdroid",
    };

    static readonly string[] SystemPaths = ["/system/", "/product/", "/vendor/", "/system_ext/", "/apex/", "/odm/", "/oem/"];

    /// <summary>ALEAPP deviceAdmins (LEXIS_DeviceAdmins adds the owners of device_owner_2.xml); the second name is the
    /// one reports made before upstream merged it gave it.</summary>
    static readonly string[] DeviceAdmins = ["Device Administrators and Profile Owners", "Device Administrators and Owners"];

    static readonly Dictionary<string, string> AdminRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["device admin"] = "device administrator: it applies the device policies it asked for (such as locking, wiping, password rules) and has to be deactivated before it can be uninstalled",
        ["device owner"] = "device owner: it manages the whole device",
        ["profile owner"] = "profile owner: it manages a work profile or the user",
    };

    /// <summary>An app of package_info: System when bit 0 of its public flags (ApplicationInfo.FLAG_SYSTEM) is set or
    /// its code is on a system partition.</summary>
    sealed record App(ArtifactInfo Artifact, long RowId, string Column, string Name, bool System, string Installer, string Originator);

    [GeneratedRegex(@"/misc/(?:user/\d+|keychain)/cacerts-added/[^/]+$")]
    private static partial Regex UserCa();

    [GeneratedRegex(@"/ConfigurationProfiles/profile-[^/]+\.stub$")]
    private static partial Regex Profile();

    [GeneratedRegex(@"/Bundle/Application/[^/]+/[^/]+\.app/embedded\.mobileprovision$")]
    private static partial Regex Provision();

    /// <summary>
    /// Leads in the extraction's own file list, for what no artifact reports. Android: each certificate authority added
    /// by the user or by an app (cacerts-added), whose certificates the device then trusts. iOS: each configuration
    /// profile installed (its stub in ConfigurationProfiles), and each app that carries a provisioning profile
    /// (embedded.mobileprovision), which an App Store build does not: it came from TestFlight, a developer, an
    /// enterprise or a sideload. A company's device has all of these for ordinary reasons.
    /// </summary>
    public static IReadOnlyList<IocHit> CheckFiles(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var hits = new List<IocHit>();
        void Hit(string path, string type, string meaning) =>
            hits.Add(new IocHit(null, 0, "File path", path, new Indicator(type, meaning, Collection, "built-in")));
        foreach (var rel in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (rel.Length == 0 || !(rel.Contains("cacerts-added", StringComparison.Ordinal) || rel.EndsWith(".stub", StringComparison.Ordinal)
                                     || rel.EndsWith("embedded.mobileprovision", StringComparison.Ordinal))) continue;
            var path = "/" + rel.Replace('\\', '/').TrimStart('/');
            if (UserCa().IsMatch(path))
                Hit(rel, "user CA certificate", "a certificate authority added by the user or an app: the device trusts what it signs, so traffic can be read on the way (a company network or a filter does this too)");
            else if (Profile().IsMatch(path))
                Hit(rel, "configuration profile", "a configuration profile is installed: it can set a VPN, a proxy, certificates, mail accounts or device management (the stub does not say which; a company or a carrier installs them too)");
            else if (Provision().IsMatch(path))
                Hit(rel, "app with a provisioning profile", "not an App Store build: installed through TestFlight, a developer, an enterprise certificate or a sideload");
        }
        return hits;
    }

    /// <summary>Every dangerous setting, and the security patch level with its age at the time the report was made.</summary>
    public static IReadOnlyList<IocHit> Check(CaseSession s, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var hits = new List<IocHit>();
        var reportTime = s.Manifest.ParserInfo.TryGetValue("start_timestamp", out var ts) && long.TryParse(ts, out var t)
            ? DateTimeOffset.FromUnixTimeSeconds(t) : (DateTimeOffset?)null;
        var ios = s.Manifest.IsIos;
        using var con = s.OpenDb();
        var apps = ios ? [] : Apps(con, s);
        foreach (var app in apps.Values.Where(p => !p.System && !Stores.Contains(p.Installer)))
            hits.Add(new IocHit(app.Artifact, app.RowId, app.Column, $"{app.Name} · installer {(app.Installer == "" ? "-" : app.Installer)}",
                new Indicator("app not from a store", "not installed by an app store: " + Installer(app), Collection, "built-in")));
        var done = 0;
        foreach (var a in s.Manifest.Artifacts)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((done++, s.Manifest.Artifacts.Count));
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, a);
                if (ios && Index(cols, "Path") is var path and >= 0 && Index(cols, "Location Indicator") is var mark and >= 0)
                {
                    foreach (var row in ArtifactQuery.All(con, a))
                        if (Text(row.Values[mark]) is { Length: > 0 } where && Text(row.Values[path]) is { Length: > 0 } p)
                            hits.Add(new IocHit(a, row.RowId, cols[path].Display, p, new Indicator("shutdown log process",
                                $"{where} (marked by iLEAPP): a location Kaspersky's research names for spyware processes; legitimate software runs there too", Collection, "built-in")));
                    continue;
                }
                if (!ios && DeviceAdmins.Contains(a.Name) && Index(cols, "Role") is var role and >= 0 && Index(cols, "Package") is var pkg and >= 0)
                {
                    foreach (var row in ArtifactQuery.All(con, a))
                        if (AdminRoles.TryGetValue(Text(row.Values[role]), out var meaning) && Text(row.Values[pkg]) is { Length: > 0 } p && !IsSystem(apps, p))
                            hits.Add(new IocHit(a, row.RowId, cols[pkg].Display, $"{Text(row.Values[role])}: {p}",
                                new Indicator("privileged app role", meaning + Installed(apps, p), Collection, "built-in")));
                    continue;
                }
                if (ios && a.Name == "Apps - Itunes Metadata" && Index(cols, "Bundle ID") is var bid and >= 0)
                {
                    var (src, side) = (Index(cols, "Source App"), Index(cols, "Sideloaded?"));
                    foreach (var row in ArtifactQuery.All(con, a))
                    {
                        var id = Text(row.Values[bid]);
                        if (src >= 0 && Text(row.Values[src]) is { Length: > 0 } from && !AppSummaries.IsAppStore(from))
                            hits.Add(new IocHit(a, row.RowId, cols[src].Display, $"{id} · Source App {from}", new Indicator("app not from the App Store",
                                $"iTunesMetadata names {from} as the app it came from, not the App Store (com.apple.AppStore): TestFlight, another marketplace or a developer", Collection, "built-in")));
                        if (side >= 0 && AppCatalog.IsTrue(Text(row.Values[side])))
                            hits.Add(new IocHit(a, row.RowId, cols[side].Display, $"{id} · sideLoadedDeviceBasedVPP {Text(row.Values[side])}", new Indicator("app assigned by device management",
                                "iTunesMetadata sideLoadedDeviceBasedVPP is set: by its name, a volume-purchase app assigned to the device, as device management (MDM) does; a company does this for ordinary reasons", Collection, "built-in")));
                    }
                    continue;
                }
                if (ios && a.Name == "Screen Time Store - Installed Apps" && Index(cols, "Bundle Identifier") is var bi and >= 0 && Index(cols, "Distributor ID") is var dist and >= 0)
                {
                    var third = Index(cols, "Distributor Is Third Party");
                    foreach (var row in ArtifactQuery.All(con, a))
                    {
                        var d = Text(row.Values[dist]);
                        var marked = third >= 0 && AppCatalog.IsTrue(Text(row.Values[third]));
                        if (d != "" && !AppSummaries.IsAppStore(d) || marked)
                            hits.Add(new IocHit(a, row.RowId, cols[dist].Display, $"{Text(row.Values[bi])} · distributor {(d == "" ? "-" : d)}", new Indicator("app not from the App Store",
                                $"Screen Time lists {(d == "" ? "no distributor" : "distributor " + d)}{(marked ? ", marked as a third party" : "")}, not the App Store (com.apple.AppStore): an alternative marketplace or a web distribution (EU, iOS 17.4 and later), or TestFlight", Collection, "built-in")));
                    }
                    continue;
                }
                if (ios && a.Name == "Lockdownd Events" && Index(cols, "Event") is var ev and >= 0)
                {
                    foreach (var row in ArtifactQuery.All(con, a))
                        if (row.Values[ev] is "Device passcode changed")
                            hits.Add(new IocHit(a, row.RowId, cols[ev].Display, "Device passcode changed",
                                new Indicator("passcode change", "lockdownd logged a passcode change (set, changed or removed: the log does not say which)", Collection, "built-in")));
                    continue;
                }
                var key = Index(cols, "Name", "Key", "Property Key", "Property");
                var value = Index(cols, "Value", "Property Value");
                if (key < 0 || value < 0) continue;
                foreach (var row in ArtifactQuery.All(con, a))
                {
                    if (row.Values[key] is not string k) continue;
                    var v = Convert.ToString(row.Values[value], CultureInfo.InvariantCulture)?.Trim() ?? "";
                    if (ios)
                    {
                        if (IosVersionKeys.Contains(k, StringComparer.OrdinalIgnoreCase) && IosAge(v, reportTime) is { } age)
                            hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {v}", new Indicator("iOS version", age, Collection, "built-in")));
                    }
                    else if (Dangerous.TryGetValue(k, out var d) && v == d.Value)
                        hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {v}", new Indicator("dangerous setting", d.Meaning, Collection, "built-in")));
                    else if (k.Equals("ro.boot.verifiedbootstate", StringComparison.OrdinalIgnoreCase) && BootStates.TryGetValue(v, out var boot))
                        hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {v}", new Indicator("dangerous setting", boot, Collection, "built-in")));
                    else if (Roles.TryGetValue(k, out var meaning))
                    {
                        foreach (var component in v.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            if (component.Split('/')[0] is { Length: > 0 } p && p != "null" && !IsSystem(apps, p))
                                hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {component}",
                                    new Indicator("privileged app role", meaning + Installed(apps, p), Collection, "built-in")));
                    }
                    else if (ProxyKeys.Contains(k, StringComparer.OrdinalIgnoreCase) && v is not ("" or ":0" or "null"))
                        hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {v}",
                            new Indicator("proxy", "a global HTTP proxy is set: web traffic can go through it", Collection, "built-in")));
                    else if (k.Equals(PatchKey, StringComparison.OrdinalIgnoreCase) &&
                             DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var patch))
                        hits.Add(new IocHit(a, row.RowId, cols[value].Display, $"{k} = {v}",
                            new Indicator("security patch level", PatchAge(patch, reportTime), Collection, "built-in")));
                }
            }
            catch (SqliteException) { } // table missing from a partial case
        }
        return hits;
    }

    /// <summary>"iOS 15.4: its major release came out in September 2021, 3 years before the report". Apple ships a major
    /// version each September (iOS 7 in 2013 to iOS 18 in 2024, then iOS 26 in 2025): the age says how many major
    /// versions behind the device was, not which minor updates or patches it lacked.</summary>
    public static string? IosAge(string version, DateTimeOffset? report)
    {
        if (!int.TryParse(version.Split('.')[0], out var major) || major < 3 || major is > 18 and < 26 || major > 40) return null;
        var year = major <= 18 ? 2006 + major : 1999 + major;
        var head = $"iOS {version}: its major release came out in September {year}";
        if (report is not { } r) return head;
        var years = r.Year - year - (r.Month < 9 ? 1 : 0);
        return years <= 0 ? $"{head}, the current major version when the report was made" : $"{head}, {years} year(s) before the report";
    }

    /// <summary>package_info's apps by name; empty without it. When no app reads as a system one the flags were not
    /// recorded (packages.xml before publicFlags): nothing can be told apart, and nothing is returned.</summary>
    static Dictionary<string, App> Apps(SqliteConnection con, CaseSession s)
    {
        foreach (var a in s.Manifest.Artifacts)
        {
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, a);
                int name = Index(cols, "Name"), installer = Index(cols, "Installer"), flags = Index(cols, "Public Flags");
                if (name < 0 || installer < 0 || flags < 0) continue;
                int code = Index(cols, "Code Path"), origin = Index(cols, "Install Originator");
                var apps = new Dictionary<string, App>(StringComparer.Ordinal);
                foreach (var row in ArtifactQuery.All(con, a))
                {
                    if (Text(row.Values[name]) is not { Length: > 0 } n) continue;
                    var f = Text(row.Values[flags]);
                    var system = long.TryParse(f.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? f[2..] : f, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bits) && (bits & 1) != 0
                                 || code >= 0 && SystemPaths.Any(Text(row.Values[code]).StartsWith);
                    apps[n] = new App(a, row.RowId, cols[installer].Display, n, system, Text(row.Values[installer]), origin >= 0 ? Text(row.Values[origin]) : "");
                }
                return apps.Values.Any(p => p.System) ? apps : [];
            }
            catch (SqliteException) { }
        }
        return [];
    }

    static bool IsSystem(Dictionary<string, App> apps, string package) => apps.TryGetValue(package, out var app) && app.System;

    static string Installer(App app) => (app.Installer == "" ? "no installer recorded" : "installer " + app.Installer) +
                                        (app.Originator is { Length: > 0 } o && o != app.Installer ? ", originator " + o : "");

    /// <summary>" (installer com.android.vending)", " (not in package_info)", or nothing without package_info.</summary>
    static string Installed(Dictionary<string, App> apps, string package) =>
        apps.Count == 0 ? "" : apps.TryGetValue(package, out var app) ? $" ({Installer(app)})" : " (not in package_info)";

    static string Text(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "";

    static int Index(IReadOnlyList<ColumnInfo> cols, params string[] names)
    {
        for (int i = 0; i < cols.Count; i++)
            if (names.Contains(cols[i].Display, StringComparer.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>"patch of 2023-05-01, 29 months older than the report": age is against the report run, the nearest date
    /// the case records to the extraction, so it is an upper bound on how far behind the device was.</summary>
    static string PatchAge(DateTime patch, DateTimeOffset? report)
    {
        if (report is not { } r) return $"patch of {patch:yyyy-MM-dd}";
        var months = (r.Year - patch.Year) * 12 + r.Month - patch.Month;
        return $"patch of {patch:yyyy-MM-dd}, {months} months older than the report";
    }
}
