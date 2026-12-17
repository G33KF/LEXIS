using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>Rows of an artifact that name one app: the filter that shows them, how many, and whether they are
/// technical data (<see cref="AppCatalog.IsTechnical"/>).</summary>
public sealed record AppRows(ArtifactInfo Artifact, ColumnFilter Filter, long Count, bool Technical);

/// <summary>The rows of an artifact that belong to one app (<see cref="AppCatalog.PartsByApp"/>): all when Filter is null.</summary>
public sealed record AppPart(string App, ColumnFilter? Filter, long Count);

/// <summary>Where an app comes from, as the device records it (spec 2026-11-06 §2): installed by the user, preinstalled
/// (Public Flags with SYSTEM, not the system's own), the system's, or only named by traces (in no install list).</summary>
public enum AppOrigin { Installed, Preinstalled, System, NotInstalled }

/// <summary>An app by its bundle ID or package: its recorded name ("" when none), its origin, the root of its recorded
/// Code Path and whether an update replaced the preinstalled copy (FLAG_UPDATED_SYSTEM_APP), the artifacts parsed from
/// its own data, and the rows of the other artifacts that name it. Apex: where a path ending in .apex was recorded for it
/// (an APEX module, which packages.xml does not list).</summary>
public sealed record AppEntry(string Id, string Name, AppOrigin Origin, IReadOnlyList<ArtifactInfo> Own, IReadOnlyList<AppRows> Rows,
                              string Partition = "", bool Updated = false, (string Source, string Path)? Apex = null)
{
    public bool System => Origin == AppOrigin.System;
    /// <summary>"Name (package)", or the package alone without a recorded name or when the name is the package (spec 2026-11-06 §1).</summary>
    public string Title => Name == "" || Name.Equals(Id, StringComparison.OrdinalIgnoreCase) ? Id : $"{Name} ({Id})";
}

/// <summary>
/// The apps of a case: the installed ones, the ones with artifacts of their own, and the ones only named by an
/// artifact's bundle or package column. On iOS a value belongs to the longest app that is the value or that the value
/// extends by "." (net.whatsapp.WhatsApp.Intents is WhatsApp's, net.whatsapp.WhatsAppSMB is not); an app group
/// (group.&lt;bundle&gt;…) is the app's it extends; a container folder is the bundle a table maps its UUID to. On
/// Android a package is its own app: com.whatsapp.w4b is WhatsApp Business, not part of com.whatsapp.
/// </summary>
public sealed class AppCatalog
{
    // ponytail: the install lists known by name; add one when another module lists the apps of the device
    static readonly Dictionary<string, string> Installed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Application State"] = "Bundle ID", ["Apps - Itunes Metadata"] = "Bundle ID", ["Installed Apps (storeUser)"] = "Bundle ID",
        ["Apps - Installed"] = "Bundle ID", ["package_info"] = "Name", ["Package State Per User"] = "Package",
        ["InstalledappsVending"] = "Package Name", ["installedappsGass"] = "Bundle ID",
    };
    // The recorded app names by source, the first wins (spec 2026-11-06 §1); any other install list's name column after them.
    static readonly string[] Labels = ["Play Protect - APK Records", "Play Protect - Installation Attempts", "Package Install Sessions",
        "InstalledappsVending", "Apps - Itunes Metadata", "Installed Apps (storeUser)", "Purchased Apps History (storeUser)"];
    // An artifact's app column by rank: only ranks 0-1 name apps nobody installed; 2-3 only assign rows to known apps.
    static readonly Regex[] IdColumns =
    [
        R(@"bundle ?id(entifier)?|bundle( name)?|package( name)?|app package( name)?|owner package name|uid/package|app(lication)? bundle( id)?"),
        R(@"(client|app identifier)( \(as stored\))?"), R("application"), R("identifier"),
    ];
    static readonly Regex NameColumn = R("app(lication)? name|item name|title|display name|app label");
    static readonly Regex ContainerColumn = R("sandbox path|directory guid|container uuid|application container id");
    static readonly Regex GuidText = new("[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex AppId = new(@"^[a-z][\w-]*(?:\.[\w-]+)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Users = new(@"\busers\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex SystemApp = new(@"^com\.(?:apple|android)\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // a shared user ID (android:sharedUserId: android.uid.system, android.media, com.google.uid.shared) names a UID, not an app
    static readonly Regex SharedUser = new(@"^android\.(?:uid\..+|media)$|\.uid(?:\.shared)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // ALEAPP netstats.py:429 records "{package} ({uid})"
    static readonly Regex UidSuffix = new(@" \(\d+\)$", RegexOptions.CultureInvariant);
    static readonly Regex ApkPath = R("apk path|code path");
    static readonly Regex BackupDomain = new(@"^/?AppDomain(?:Group|Plugin)?-([^/]+)", RegexOptions.CultureInvariant);

    // ponytail: the labels the LEXIS WhatsApp modules give their rows (ALEAPP/iLEAPP LEXIS_WhatsApp.py _APPS); add one when
    // another module reading several apps labels its rows by app
    static readonly Dictionary<string, string[]> ModuleLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WhatsApp"] = ["com.whatsapp", "net.whatsapp.WhatsApp"], ["WhatsApp Business"] = ["com.whatsapp.w4b", "net.whatsapp.WhatsAppSMB"],
    };
    static readonly Regex AndroidUser = new(@" \(Android user \d+\)$", RegexOptions.CultureInvariant);

    static Regex R(string words) => new($"^(?:{words})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _containers = new(StringComparer.OrdinalIgnoreCase);
    bool _android;

    public IReadOnlyList<AppEntry> Apps { get; private set; } = [];
    Dictionary<string, AppEntry> _byId = [];

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseSession, Lazy<AppCatalog>> OfSession = new();

    /// <summary>The device's apps, read once per open device from the artifacts with records (all of them when the manifest
    /// counts none): Data by application, the gallery's app of each file and a COE on an app share it.</summary>
    public static AppCatalog Of(CaseSession s) => OfSession.GetValue(s, x => new Lazy<AppCatalog>(() =>
    {
        using var con = x.OpenDb();
        var counted = x.Manifest.Artifacts.Any(a => a.RecordCount > 0);
        return Read(con, [.. x.Manifest.Artifacts.Where(a => !counted || a.RecordCount > 0)], x.Manifest.IsAndroid);
    })).Value;

    /// <summary>The app with this id, or null.</summary>
    public AppEntry? Find(string? id) => id is not null && _byId.TryGetValue(id, out var a) ? a : null;

    /// <summary>The app whose data a device path is in: the Android package folder (<see cref="MediaOrigin.Package"/>); on
    /// iOS the bundle of an iTunes backup domain (AppDomain-, AppDomainGroup-, AppDomainPlugin-), or the container whose
    /// GUID an artifact maps to a bundle (the last GUID of the path that one maps). An app group or an extension is the
    /// app it extends. Null when the path names none.</summary>
    public string? AppOfPath(string devicePath)
    {
        if (MediaOrigin.Package(devicePath) is { } pkg) return pkg;
        if (BackupDomain.Match(devicePath) is { Success: true } d) return Fold(d.Groups[1].Value) ?? Bare(d.Groups[1].Value);
        var m = GuidText.Matches(devicePath);
        for (var i = m.Count - 1; i >= 0; i--)
            if (_containers.TryGetValue(m[i].Value, out var id)) return Exact(id) ?? Bare(id);
        return null;
    }

    /// <summary>The apps a file belongs to: the one whose data folder holds it, and those whose own artifacts list it; when
    /// several apps own the artifact (WhatsApp and WhatsApp Business), the one of them whose folder holds it alone.</summary>
    IEnumerable<string> Holders(MediaRef m, ILookup<string, string> owners)
    {
        var path = AppOfPath(EvidenceOrigin.DevicePath(m.SourcePath ?? m.ExtractionPath));
        var own = owners[m.Artifact].ToList();
        if (own.Count > 1 && path is not null && own.Contains(path, StringComparer.OrdinalIgnoreCase)) return [path];
        return own.Append(path).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether a value (an App value, a Backup value) names this app: it holds "(package)", is the package or the
    /// app's recorded name (an Android user's copy too: "WhatsApp (Android user 10)"), or the label its module gives it.</summary>
    public static bool Names(AppEntry app, string value) => Names(app.Id, app.Name, value);

    /// <summary><see cref="Names(AppEntry, string)"/> for the app of this package (id) and name.</summary>
    public static bool Names(string id, string name, string value)
    {
        if (value.Contains($"({id})", StringComparison.OrdinalIgnoreCase)) return true;
        var bare = AndroidUser.Replace(value, "");
        return bare.Equals(id, StringComparison.OrdinalIgnoreCase) || name != "" && bare.Equals(name, StringComparison.OrdinalIgnoreCase)
            || ModuleLabels.TryGetValue(bare, out var ids) && ids.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The values this app keeps of a module that several apps own (<paramref name="owners"/>): those naming it and
    /// those naming none of them (an account number). Null for a module of one app: nothing to split.</summary>
    public static Func<string, bool>? Mine(AppEntry app, IReadOnlyList<AppEntry> owners) => owners.Count < 2 ? null : v =>
        owners.Where(o => Names(o, v)).ToList() is var named && (named.Count == 0 || named.Contains(app));

    /// <summary><see cref="Mine(AppEntry, IReadOnlyList{AppEntry})"/> among the apps owning any of these artifacts.</summary>
    public Func<string, bool>? Mine(AppEntry app, IEnumerable<ArtifactInfo> arts) => Mine(app, [.. Apps.Where(o => o.Own.Any(arts.Contains))]);

    /// <summary>The part of a table these values of a column keep: the filter (null when they keep every row) and its rows.</summary>
    public static (ColumnFilter? Filter, long Count) Part(string col, IReadOnlyList<(string Value, long Count)> values, Func<string, bool> mine) =>
        values.Where(v => mine(v.Value)).ToList() is var kept && kept.Count == values.Count ? (null, kept.Sum(v => v.Count))
        : (kept.Count == 1 ? new ColumnFilter(col, "equals", kept[0].Value) : new ColumnFilter(col, "anyof", string.Join("\n", kept.Select(v => v.Value))), kept.Sum(v => v.Count));

    /// <summary>The app a LEXIS module's App or Backup value names ("WhatsApp Business"; "WhatsApp (Android user 10)" is
    /// WhatsApp; "WhatsApp Business (com.whatsapp.w4b) · +39…" is its backup); null for any other value.</summary>
    public static string? LabelOf(string value) =>
        ModuleLabels.FirstOrDefault(l => l.Key.Equals(AndroidUser.Replace(value.Trim(), ""), StringComparison.OrdinalIgnoreCase)
            || l.Value.Any(id => value.Contains($"({id})", StringComparison.OrdinalIgnoreCase))).Key;

    /// <summary>The column naming each row's app: App, or the Backup a WhatsApp backup's rows come from.</summary>
    public static ColumnInfo? RowAppColumn(ArtifactInfo a) =>
        ConversationBuilder.AppColumnOf(a) ?? (ChatTree.IsBackup(a) ? ConversationBuilder.AccountOf(a) : null);

    /// <summary>Whether an artifact of one of those apps names each row's app (<see cref="RowAppColumn"/>), so it can hold
    /// the rows of several: iOS keeps WhatsApp and WhatsApp Business in one WhatsApp - Messages.</summary>
    public static bool SplitsByApp(ArtifactInfo a) => LabelOf(a.Category) is not null && RowAppColumn(a) is not null;

    /// <summary>The artifact by the app of its rows, so WhatsApp and WhatsApp Business stay apart wherever LEXIS groups by app:
    /// one part per app, with the filter of its rows (null when it has them all) and their count; one part, the artifact's
    /// category, for an artifact that does not <see cref="SplitsByApp"/>. A row naming no app stays with the category.</summary>
    public static IReadOnlyList<AppPart> PartsByApp(SqliteConnection con, ArtifactInfo a)
    {
        IReadOnlyList<AppPart> whole = [new(a.Category, null, a.RecordCount)];
        if (!SplitsByApp(a)) return whole;
        var col = RowAppColumn(a)!.Sql;
        IReadOnlyList<(string Value, long Count)> values;
        try { values = ArtifactQuery.ValueCounts(con, a, col, int.MaxValue); }
        catch (SqliteException) { return whole; }
        var apps = values.Select(v => LabelOf(v.Value) ?? a.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (apps.Count == 0) return whole;
        return [.. apps.Select(app =>
        {
            var (filter, count) = Part(col, values, v => (LabelOf(v) ?? a.Category).Equals(app, StringComparison.OrdinalIgnoreCase));
            return new AppPart(app, filter, count);
        })];
    }

    /// <summary>An own artifact as this app shows it: the rows its App column (or Backup value) gives the app when several
    /// apps own it, else the whole table.</summary>
    public (ColumnFilter? Filter, long Count) Part(AppEntry app, ArtifactInfo a) =>
        _split.TryGetValue(a, out var x) && Mine(app, [a]) is { } mine ? Part(x.Col, x.Values, mine) : (null, a.RecordCount);

    // per artifact several apps own: the column that names the app of a row (App, else Backup) and its values
    readonly Dictionary<ArtifactInfo, (string Col, IReadOnlyList<(string Value, long Count)> Values)> _split = [];

    ILookup<string, string> Owners() => Apps.SelectMany(a => a.Own.Select(o => (o.Name, a.Id))).ToLookup(x => x.Name, x => x.Id, StringComparer.Ordinal);

    /// <summary>Whether a file is the app's: in its data folder or container, or listed by one of its own artifacts.</summary>
    public Func<MediaRef, bool> Holds(AppEntry app)
    {
        var owners = Owners();
        return m => Holders(m, owners).Contains(app.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>How many of these files each app holds (<see cref="Holds"/>), one count per file.</summary>
    public Dictionary<string, int> MediaCounts(IEnumerable<MediaRef> media)
    {
        var owners = Owners();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in media)
            foreach (var id in Holders(m, owners)) counts[id] = counts.GetValueOrDefault(id) + 1;
        return counts;
    }

    static string Bare(string id) => id.StartsWith("group.", StringComparison.OrdinalIgnoreCase) ? id[6..] : id;

    static bool IsSystem(string id) => SystemApp.IsMatch(id) || MacroCategories.IsSystemPackage(id);

    /// <summary>Public Flags as recorded: "0x…" hexadecimal or an integer; null when neither.</summary>
    public static long? Flags(string v) => v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? long.TryParse(v[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null
        : long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>A recorded boolean: True, Yes or 1 (iLEAPP writes Python's True/False).</summary>
    public static bool IsTrue(string v) => v.Trim() is var t && (t.Equals("true", StringComparison.OrdinalIgnoreCase) || t.Equals("yes", StringComparison.OrdinalIgnoreCase) || t == "1");

    /// <summary>The first folder of a recorded path: /product/app/X → /product.</summary>
    static string Root(string path) => path.Length > 1 && path[0] == '/' && path.IndexOf('/', 1) is var i and > 0 ? path[..i] : path;

    /// <summary>The longest known app that is the value or that the value extends by ".", or null.</summary>
    string? Fold(string value)
    {
        for (var v = Bare(UidSuffix.Replace(value, "")); ; v = v[..v.LastIndexOf('.')])
        {
            if (_known.TryGetValue(v, out var app)) return app;
            if (_android || !v.Contains('.')) return null;
        }
    }

    /// <summary>A folder's app: an app group is the app it extends, anything else must be a known app itself.</summary>
    string? Exact(string id) =>
        id.StartsWith("group.", StringComparison.OrdinalIgnoreCase) ? Fold(id) : _known.TryGetValue(id, out var app) ? app : null;

    /// <summary>Technical data: what the device or the app records about the app (app lists, install records, usage
    /// traces, settings, permissions, logs), not what its user sees in it (chats, calls, contacts, media, places, pages,
    /// notifications, the people of an app: "Badoo - Users"), whichever module parsed it.</summary>
    public static bool IsTechnical(ArtifactInfo a) => a.Category.Equals("Installed Apps", StringComparison.OrdinalIgnoreCase) ||
        !Users.IsMatch(a.Name) && MacroCategories.Classify(a) is var (macro, type) && type != "Notifications" &&
        (macro == MacroCategories.Application || macro == MacroCategories.DeviceInfo || macro == MacroCategories.System || macro == MacroCategories.Networks);

    /// <param name="android">An Android report: packages are matched whole.</param>
    public static AppCatalog Read(SqliteConnection con, IReadOnlyList<ArtifactInfo> artifacts, bool android = false)
    {
        var cat = new AppCatalog { _android = android };
        var names = new Dictionary<string, (string Name, int Rank)>(StringComparer.OrdinalIgnoreCase);
        var packages = new Dictionary<string, (long? Flags, string Path)>(StringComparer.OrdinalIgnoreCase);
        var found = new List<(ArtifactInfo A, ColumnInfo Col, int Rank, IReadOnlyList<(string Value, long Count)> Values)>();
        var weak = new List<(string Guid, string Id)>();
        var apex = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var factory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in artifacts)
        {
            var have = ArtifactQuery.ExistingColumns(con, a);
            ColumnInfo? Find(Regex rx) => have.FirstOrDefault(c => rx.IsMatch(c.Display.Trim()));
            ColumnInfo? Named(string d) => have.FirstOrDefault(c => c.Display.Trim().Equals(d, StringComparison.OrdinalIgnoreCase));
            var installed = Installed.GetValueOrDefault(a.Name) is { } ic ? have.FirstOrDefault(c => c.Display.Equals(ic, StringComparison.OrdinalIgnoreCase)) : null;
            var (col, rank) = installed is not null ? (installed, 0) : IdColumns.Select((rx, i) => (Find(rx), i)).FirstOrDefault(x => x.Item1 is not null);
            if (col is null) continue;
            var values = ArtifactQuery.ValueCounts(con, a, col.Sql, int.MaxValue).Where(v => v.Value != "").ToList();
            found.Add((a, col, rank, values));
            if (installed is not null)
                foreach (var (v, _) in values) cat._known.Add(v);
            if (Find(ContainerColumn) is { } box)
                foreach (var (id, path) in Pairs(con, a, col, box))
                    if (id != "" && GuidText.Matches(path) is { Count: > 0 } m)
                        if (rank <= 1) cat._containers.TryAdd(m[^1].Value, id); else weak.Add((m[^1].Value, id));
            if (rank <= 1 && Find(ApkPath) is { } apk)
                foreach (var (id, path) in Pairs(con, a, col, apk))
                    if (id != "" && path.EndsWith(".apex", StringComparison.OrdinalIgnoreCase)) apex.TryAdd(id, ($"{a.Name} · {apk.Display}", path));
            if (installed is not null && Named("Public Flags") is { } pf)
            {
                var code = Named("Code Path");
                foreach (var r in Cells(con, a, col, pf, code ?? pf))
                    if (r[0] != "") packages.TryAdd(r[0], (Flags(r[1]), code is null ? "" : r[2]));
            }
            // iOS: iTunesMetadata's isFactoryInstall, stored as True/False
            if (!android && installed is not null && Named("Factory Install") is { } fi)
                foreach (var (id, v) in Pairs(con, a, col, fi))
                    if (id != "" && IsTrue(v)) factory.Add(id);
            var label = Array.FindIndex(Labels, l => l.Equals(a.Name, StringComparison.OrdinalIgnoreCase)) is var li and >= 0 ? li : Labels.Length;
            if ((label < Labels.Length || installed is not null || MacroCategories.Classify(a).Type == "Installed Applications") && Find(NameColumn) is { } name)
                foreach (var (id, n) in Pairs(con, a, col, name))
                    if (id != "" && n != "" && (!names.TryGetValue(id, out var had) || had.Rank > label)) names[id] = (n, label);
        }
        // an Application or Identifier column (Container Manager State names daemons too) maps a container only to an
        // installed app, or to the app its group or extension belongs to; a daemon identity never becomes an app
        foreach (var (guid, id) in weak)
            if (cat.Fold(id) is { } app) cat._containers.TryAdd(guid, app);
        var listed = new HashSet<string>(cat._known, StringComparer.OrdinalIgnoreCase);

        // apps with artifacts of their own; an app group last, so it finds the app it extends
        var own = new Dictionary<string, List<ArtifactInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, folder, list) in MacroCategories.Applications(artifacts)
                     .OrderBy(x => (cat._containers.GetValueOrDefault(x.App) ?? x.App).StartsWith("group.", StringComparison.OrdinalIgnoreCase)))
        {
            var recorded = cat._containers.GetValueOrDefault(folder) ?? folder;
            var id = cat.Exact(recorded) ?? Bare(recorded);
            cat._known.Add(id);
            if (own.TryGetValue(id, out var e)) e.AddRange(list);
            else own[id] = [.. list];
        }
        // an artifact several apps own (WhatsApp and WhatsApp Business): the values of the column naming each row's app
        foreach (var a in own.Values.SelectMany(l => l.Distinct()).GroupBy(a => a).Where(g => g.Count() > 1).Select(g => g.Key))
            if (RowAppColumn(a) is { } col
                && ArtifactQuery.ValueCounts(con, a, col.Sql, int.MaxValue) is { Count: > 0 } values)
                cat._split[a] = (col.Sql, values);

        // apps only named by a bundle, package or client column: the shortest first, so an extension folds into it
        foreach (var v in found.Where(f => f.Rank <= 1).SelectMany(f => f.Values.Select(x => UidSuffix.Replace(x.Value, ""))).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v.Length))
            if (AppId.IsMatch(v) && !v.StartsWith("group.", StringComparison.OrdinalIgnoreCase) && !IsSystem(v) && !SharedUser.IsMatch(v) && cat.Fold(v) is null)
                cat._known.Add(v);

        var rows = new Dictionary<string, List<AppRows>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (a, col, _, values) in found)
        {
            var technical = IsTechnical(a);
            foreach (var g in values.GroupBy(v => cat.Fold(v.Value) ?? "", StringComparer.OrdinalIgnoreCase).Where(g => g.Key != ""))
            {
                if (own.TryGetValue(g.Key, out var o) && o.Contains(a)) continue;
                var filter = g.Count() == 1 ? new ColumnFilter(col.Sql, "equals", g.First().Value)
                                            : new ColumnFilter(col.Sql, "anyof", string.Join("\n", g.Select(v => v.Value)));
                (rows.TryGetValue(g.Key, out var r) ? r : rows[g.Key] = []).Add(new AppRows(a, filter, g.Sum(v => v.Count), technical));
            }
        }

        // origin from the recorded data: the system's by the rule; not installed when package_info (the device's current list,
        // Public Flags recorded) lacks it, or, without it, no install list has it (the Play Store and GMS lists keep apps
        // downloaded in the past); preinstalled with Public Flags SYSTEM (0x1); otherwise installed. An APEX module is the
        // system's: packages.xml never lists one. iOS: preinstalled when iTunesMetadata says isFactoryInstall.
        AppOrigin Origin(string id) => IsSystem(id) || apex.ContainsKey(id) ? AppOrigin.System
            : factory.Contains(id) ? AppOrigin.Preinstalled
            : packages.Count > 0 ? !packages.ContainsKey(id) ? AppOrigin.NotInstalled : (packages[id].Flags & 1) == 1 ? AppOrigin.Preinstalled : AppOrigin.Installed
            : listed.Count > 0 && !listed.Contains(id) ? AppOrigin.NotInstalled
            : AppOrigin.Installed;
        cat.Apps = cat._known.Order(StringComparer.OrdinalIgnoreCase).Select(id =>
        {
            var (flags, path) = packages.TryGetValue(id, out var p) ? p : (null, "");
            return new AppEntry(id, names.TryGetValue(id, out var n) ? n.Name : "", Origin(id), own.TryGetValue(id, out var o) ? o : [],
                rows.TryGetValue(id, out var r) ? [.. r.OrderBy(x => x.Artifact.Name, StringComparer.OrdinalIgnoreCase)] : [],
                Root(path), (flags & 0x80) == 0x80, apex.TryGetValue(id, out var mod) ? mod : null);
        }).ToList();
        cat._byId = cat.Apps.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        return cat;
    }

    static IEnumerable<(string, string)> Pairs(SqliteConnection con, ArtifactInfo a, ColumnInfo x, ColumnInfo y) =>
        Cells(con, a, x, y).Select(r => (r[0], r[1]));

    /// <summary>The distinct rows of these columns as text ("" for NULL).</summary>
    static List<string[]> Cells(SqliteConnection con, ArtifactInfo a, params ColumnInfo[] cols)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"SELECT DISTINCT {string.Join(", ", cols.Select(c => $"COALESCE(CAST({ArtifactQuery.Q(c.Sql)} AS TEXT), '')"))} " +
                          $"FROM {ArtifactQuery.Q(a.TableName)}";
        using var r = cmd.ExecuteReader();
        var list = new List<string[]>();
        while (r.Read()) list.Add([.. Enumerable.Range(0, cols.Length).Select(r.GetString)]);
        return list;
    }
}
