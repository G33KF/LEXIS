using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>The sections of an app's summary (spec 2026-11-03 app summary panel §2).</summary>
public enum AppSection { Installation, Usage, Storage, Permissions }

/// <summary>One value as its source records it: the column's own header (or the row's label for a list of permissions),
/// the artifact and column it was read from, its scope (Android user, store, interval, process), the date of its row and,
/// when the row names the app by another id (an extension, an app group), that id. <see cref="Rows"/>: the rows of the
/// scope it stands for.</summary>
public sealed record AppFact(AppSection Section, string Label, string Value, string Source, string Scope = "", string When = "", string As = "", long Rows = 1);

/// <summary>An App value of the app's chat artifacts: its chats, messages, messages with a media file in the report, accounts.</summary>
public sealed record AppContent(string App, long Chats, long Messages, long MediaMessages, long Accounts);

/// <summary>Records of one kind (macro category) in the artifacts of the app's user data.</summary>
public sealed record AppKindCount(string Kind, long Records);

/// <summary>An app's summary: whether the install lists of the report lack it (and which were checked), every value as
/// recorded, the records per kind and the chats per App value.</summary>
public sealed record AppSummary(bool NotListed, IReadOnlyList<string> ListsChecked, IReadOnlyList<AppFact> Facts,
    IReadOnlyList<AppKindCount> Kinds, IReadOnlyList<AppContent> Content);

/// <summary>
/// Reads an app's summary from the report (spec 2026-11-03 app summary panel, with Origin and Name of spec 2026-11-06 §5).
/// Sources are never merged, summed or compared across clocks: a dated source gives its latest row per scope by its own
/// date, an undated one or a list of permissions every distinct row.
/// </summary>
public static class AppSummaries
{
    sealed record Field(AppSection Section, string Label, string Column);
    sealed record Src(string Artifact, string Id, string? Date, string[] Scope, Field[] Fields, string? LabelColumn = null);

    /// <summary>The label of an uninstall record (iOS Apps - Uninstalled), the only source called so.</summary>
    public const string Uninstalled = "Uninstalled";

    const AppSection I = AppSection.Installation, U = AppSection.Usage, S = AppSection.Storage, P = AppSection.Permissions;
    static Field[] F(AppSection s, params string[] columns) => [.. columns.Select(c => new Field(s, c, c))];

    static readonly Src[] Sources =
    [
        // iOS (iLEAPP)
        new("Apps - Itunes Metadata", "Bundle ID", "Installed Date", [], F(I, "Item Name", "Installed Date", "App Purchase Date", "Version Number", "Source App", "Sideloaded?", "Factory Install", "Downloaded by")),
        new("Installed Apps (storeUser)", "Bundle ID", "Install Timestamp", [], F(I, "App Name", "Install Timestamp", "App Version", "deletion_date (as stored)")),
        new("Purchased Apps History (storeUser)", "Bundle ID", "Purchased Timestamp", [], F(I, "App Name", "Purchased Timestamp")),
        new("Screen Time Store - Installed Apps", "Bundle Identifier", null, ["Store"], F(I, "Display Name", "Version Identifier", "Installed Locally", "Distributor ID")),
        new("Apps - Installed", "Bundle ID", "Last Installed", [], [new(I, Loc.T("Last Installed (latest install event, local time, no time zone recorded)"), "Last Installed"), new(I, "Source Event", "Source Event")]),
        new("Apps - Uninstalled", "Bundle ID", "Last Uninstalled", [], [new(I, Uninstalled, "Last Uninstalled")]),
        new("Application State", "Bundle ID", null, [], F(S, "Bundle Path", "Sandbox Path")),
        new("Bundle ID by Container", "Bundle ID", null, ["Type"], F(S, "Path")),
        new("Bundle ID by AppGroup & PluginKit IDs", "Bundle ID", null, ["Type"], F(S, "Path")), // its name before iLEAPP 3f3e735e
        new("knowledgeC - App Usage", "Application", "End Time", [], F(U, "End Time")),
        new("Biome - ScreenTime App Usage", "Bundle ID", "Timestamp", ["SEGB State"], F(U, "Timestamp", "Event (as stored)")),
        new("Screen Time Store - Usage", "Bundle Identifier", "Block Start", ["Store", "Kind"], F(U, "Block Start", "Duration (minutes)", "Seconds", "Pickups", "Notifications")),
        new("PowerLog - Application Runtime", "Bundle ID", "Timestamp", [], F(U, "ScreenOnTime (as stored)", "BackgroundTime (as stored)")),
        new("Application Snapshot lastUsedDate", "Bundle ID", "Last Used Date", [], F(U, "Last Used Date")),
        new("Data Usage", "Bundle Name", "Usage Entry Timestamp", ["Process Name"], F(U, "Wifi In (Bytes)", "Wifi Out (Bytes)", "Mobile/WWAN In (Bytes)", "Mobile/WWAN Out (Bytes)")),
        new("App Data", "Bundle Name", "Live Usage Timestamp", ["Process Name"], F(U, "Wifi In (Bytes)", "Wifi Out (Bytes)", "Mobile/WWAN In (Bytes)", "Mobile/WWAN Out (Bytes)", "Wired In (Bytes)", "Wired Out (Bytes)")),
        new("Application Permissions", "Client (as stored)", "Last Modified Timestamp", [], F(P, "Access", "Prompt Count"), "Service"),
        // Android (ALEAPP)
        new("package_info", "Name", null, [], [.. F(I, "Install Time", "Update Time", "Installer", "Install Originator", "Public Flags"), .. F(S, "Code Path")]),
        new("installedappsGass", "Bundle ID", null, ["User"], F(I, "Version Code")),
        new("Package State Per User", "Package", "First Install Time", ["User ID"], F(I, "First Install Time", "Installed", "Enabled (as stored)", "Not Launched", "Stopped", "Install Reason (as stored)")),
        new("Package Install Sessions", "App Package", "Updated", ["User ID"], F(I, "App Label", "Installer Package", "Initiating Package", "Committed")),
        new("Play Protect - APK Records", "Package", "package_installation_state Time", [], F(I, "App Label", "Version Code")),
        new("Play Protect - Installation Attempts", "Package", "Time", [], F(I, "App Label")),
        new("Google Play Store - Install Source", "Package", null, ["Android User"], F(I, "Install Reason")),
        new("InstalledappsVending", "Package Name", "Last Updated", ["User"], F(I, "Title", "First Download", "Last Updated", "Install Reason", "Account")),
        new("Usage Stats", "Package", "Timestamp / Last Time Active", ["User (UID)", "Usage Type", "Interval"], F(U, "Timestamp / Last Time Active", "Event Type", "Last Time Visible", "Total Time Visible (ms)", "App Launch Count")),
        new("App Standby Buckets", "Package Name", null, ["User ID"], F(U, "Standby Bucket", "Last Used By User (device-on ms)", "Last Used Screen On (screen-on ms)")),
        new("Digital Wellbeing - Events", "Package Name", "Timestamp", [], F(U, "Timestamp", "Event Type")),
        new("Google Play Store - App Data Usage", "Package", "Date", ["Android User", "Data Usage Type", "Connection Type"], F(U, "Bytes")),
        new("Permission Grants (Permission Store)", "Package Name", null, ["Android User"], F(P, "Granted", "Permission Flags"), "Permission"),
        new("App Op Modes (Permission Store)", "Package Name", null, ["Android User"], F(P, "Mode", "Mode Stored Against"), "App Op"),
        new("App Ops Recent Accesses", "Package Name", "Access Timestamp", ["UID"], F(P, "Reject Timestamp", "Op Mode", "Access Duration (ms)"), "Permission"),
        new("runtimePerms", "Name", null, ["User"], F(P, "Granted?", "Flag"), "Permission"),
        new("App Ops Permission Modes", "Package Name", null, ["Android User"], F(P, "Mode"), "Permission"),
        new("App Ops Permissions", "Package Name", "Access Timestamp", [], F(P, "Reject Timestamp"), "Permission"),
        new("App Ops Permissions - Legacy", "Package Name", "Last Access Persistent (tp)", [], F(P, "Last Access Cached (tc)", "Last Access Background (tb)",
            "Last Access Foreground (tf)", "Last Access Foreground Service (tfs)", "Last Access Top (tt)", "Duration"), "Permission"),
    ];

    /// <summary>The install lists "not present in" is checked against (spec 2026-11-03 §1, with installedappsGass of spec 2026-11-06 §2).</summary>
    static readonly string[] InstallLists = ["Application State", "Apps - Itunes Metadata", "package_info", "Apps - Installed",
        "Installed Apps (storeUser)", "Screen Time Store - Installed Apps", "Package State Per User", "InstalledappsVending", "installedappsGass"];

    /// <param name="android">An Android report, as given to <see cref="AppCatalog.Read"/>: says why an origin is not recorded.</param>
    public static AppSummary Read(SqliteConnection con, AppEntry app, IReadOnlyList<ArtifactInfo> artifacts, bool android = false)
    {
        var facts = new List<AppFact>();
        var checkedLists = new List<string>();
        var listed = false;
        foreach (var src in Sources)
            foreach (var a in artifacts.Where(a => a.Name.Equals(src.Artifact, StringComparison.OrdinalIgnoreCase)))
            {
                var n = Read(con, app, a, src, facts);
                if (n is null || !InstallLists.Contains(src.Artifact, StringComparer.OrdinalIgnoreCase) || a.RecordCount == 0) continue;
                if (!checkedLists.Contains(a.Name)) checkedLists.Add(a.Name);
                listed |= n > 0;
            }
        facts.Add(Origin(app, facts, artifacts, checkedLists, android));
        return new AppSummary(checkedLists.Count > 0 && !listed, checkedLists,
            [.. facts.OrderBy(f => f.Section).ThenBy(f => f.Label, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Source, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(f => f.Scope, StringComparer.OrdinalIgnoreCase)],
            Kinds(app), Content(con, app));
    }

    /// <summary>One source's facts for the app; the rows read, or null when the artifact lacks the id column.</summary>
    static int? Read(SqliteConnection con, AppEntry app, ArtifactInfo a, Src src, List<AppFact> facts)
    {
        var have = ArtifactQuery.ExistingColumns(con, a).ToList();
        ColumnInfo? Col(string? display) => display is null ? null : have.FirstOrDefault(c => c.Display.Trim().Equals(display, StringComparison.OrdinalIgnoreCase));
        if (Col(src.Id) is not { } id) return null;
        var (date, label) = (Col(src.Date), Col(src.LabelColumn));
        var scope = src.Scope.Select(Col).OfType<ColumnInfo>().ToList();
        var fields = src.Fields.Select(f => (f, Col: Col(f.Column))).Where(x => x.Col is not null).Select(x => (x.f, Col: x.Col!))
            .Where(x => label is null || x.Col != date).ToList();
        // the rows the tree shows under the app (extensions and groups folded in), else the rows naming the app itself
        var filter = app.Rows.FirstOrDefault(r => r.Artifact == a)?.Filter ?? new ColumnFilter(id.Sql, "equals", app.Id);
        int At(ColumnInfo c) => have.IndexOf(c);
        var rows = ArtifactQuery.All(con, a, columnFilters: [filter]).ToList();
        string Text(RecordRow r, ColumnInfo c) => ValueFormatter.Format(r.Values[At(c)], c).Trim();
        string ScopeOf(RecordRow r) => string.Join(" · ", scope.Select(c => (c, v: Text(r, c))).Where(x => x.v != "").Select(x => $"{x.c.Display}: {x.v}"));
        string AsOf(RecordRow r) => Text(r, id) is var v && !v.Equals(app.Id, StringComparison.OrdinalIgnoreCase) ? v : "";
        // no date in the source: said so where the artifact records none at all; its date columns are values otherwise
        var noDate = a.Columns.Any(c => c.IsDateTime) ? "" : Loc.T("no date recorded in this source");
        string WhenOf(RecordRow r) => date is null ? noDate : Text(r, date);

        var made = new Dictionary<(string, string, string, string, string), (AppFact Fact, long Rows)>();
        void Add(AppFact f)
        {
            if (f.Value == "") return;
            var k = (f.Label, f.Value, f.Source, f.Scope, f.As);
            made[k] = made.TryGetValue(k, out var had) ? (had.Fact, had.Rows + 1) : (f, 1);
        }
        if (label is not null)
            // a list of permissions: every row, labelled by its permission, its columns named in the value
            foreach (var r in rows)
                Add(new AppFact(fields.FirstOrDefault().f?.Section ?? P, Text(r, label) is { Length: > 0 } l ? l : label.Display,
                    string.Join(" · ", fields.Select(x => (x.Col, v: Text(r, x.Col))).Where(x => x.v != "").Select(x => $"{x.Col.Display}: {x.v}")),
                    $"{a.Name} · {label.Display}", ScopeOf(r), WhenOf(r), AsOf(r)));
        else
            foreach (var g in rows.GroupBy(ScopeOf))
            {
                // the latest row of the scope by the source's own date; rows without a date are counted, not picked
                List<RecordRow> dated = date is null ? [] : [.. g.Where(r => r.Values[At(date)] is not (null or ""))];
                if (dated.Count > 0)
                {
                    var last = dated.Aggregate((x, y) => Compare(y.Values[At(date!)], x.Values[At(date!)]) > 0 ? y : x);
                    foreach (var (f, c) in fields)
                        if (Text(last, c) is { Length: > 0 } v)
                            made[(f.Label, v, $"{a.Name} · {c.Display}", g.Key, AsOf(last))] =
                                (new AppFact(f.Section, f.Label, v, $"{a.Name} · {c.Display}", g.Key, WhenOf(last), AsOf(last)), g.Count());
                    continue;
                }
                foreach (var r in g)
                    foreach (var (f, c) in fields)
                        Add(new AppFact(f.Section, f.Label, Text(r, c), $"{a.Name} · {c.Display}", g.Key, WhenOf(r), AsOf(r)));
            }
        facts.AddRange(made.Values.Select(x => x.Fact with { Rows = x.Rows }));
        return rows.Count;
    }

    /// <summary>Raw dates compared as numbers when both are, else as text.</summary>
    static int Compare(object? x, object? y) => x is long or double && y is long or double
        ? Convert.ToDouble(x).CompareTo(Convert.ToDouble(y))
        : string.CompareOrdinal(Convert.ToString(x, System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(y, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Apple's App Store as an installer or distributor (iTunesMetadata sourceApp, Screen Time ZDISTRIBUTORID).</summary>
    public static bool IsAppStore(string v) => v.Trim().Equals("com.apple.AppStore", StringComparison.OrdinalIgnoreCase);

    /// <summary>The app's origin group (spec 2026-11-06 §2) and what it was read from.</summary>
    static AppFact Origin(AppEntry app, List<AppFact> facts, IReadOnlyList<ArtifactInfo> artifacts, List<string> checkedLists, bool android)
    {
        var flags = facts.FirstOrDefault(f => f.Source == "package_info · Public Flags")?.Value;
        var packageInfo = artifacts.Any(a => a.Name.Equals("package_info", StringComparison.OrdinalIgnoreCase) && a.RecordCount > 0);
        var label = Loc.T("Origin");
        string? Of(string source) => facts.FirstOrDefault(f => f.Source == source && f.Value != "")?.Value;
        const string Meta = "Apps - Itunes Metadata · ", Distributor = "Screen Time Store - Installed Apps · Distributor ID";
        var (sourceApp, distributor) = (Of(Meta + "Source App"), Of(Distributor));
        return app.Origin switch
        {
            AppOrigin.Preinstalled when !android => new AppFact(I, label, Loc.T("Preinstalled: iTunesMetadata isFactoryInstall {0}", Of(Meta + "Factory Install") ?? ""), Meta + "Factory Install"),
            AppOrigin.System when app.Apex is { } apex => new AppFact(I, label, Loc.T("System: APEX module, recorded path {0}", apex.Path), apex.Source),
            AppOrigin.System => new AppFact(I, label, Loc.T("System: classified by LEXIS from the ID prefix"), "LEXIS"),
            AppOrigin.NotInstalled => new AppFact(I, label, Loc.T("Not installed (traces only): absent from {0}",
                android && packageInfo ? "package_info" : string.Join(", ", checkedLists)), "LEXIS"),
            AppOrigin.Preinstalled => new AppFact(I, label, Loc.T("Preinstalled: Public Flags {0} with SYSTEM (0x1)", flags ?? "")
                + (app.Updated ? Loc.T(", UPDATED_SYSTEM_APP (0x80)") : "") + (app.Partition != "" ? Loc.T("; Code Path under {0}", app.Partition) : ""),
                "package_info · Public Flags"),
            _ when flags is not null => new AppFact(I, label, Loc.T("Installed by the user: Public Flags {0} without SYSTEM (0x1)", flags), "package_info · Public Flags"),
            _ when android => new AppFact(I, label, Loc.T("Installed by the user: origin not recorded, package_info absent"), "LEXIS"),
            // iOS: what iTunesMetadata and Screen Time recorded about where the app came from
            _ when Of(Meta + "Sideloaded?") is { } side && AppCatalog.IsTrue(side) => new AppFact(I, label,
                Loc.T("Installed through device management: iTunesMetadata sideLoadedDeviceBasedVPP {0} (by its name, a volume-purchase app assigned to the device)", side), Meta + "Sideloaded?"),
            _ when sourceApp is not null && !IsAppStore(sourceApp) => new AppFact(I, label,
                Loc.T("Installed by the user, not from the App Store: iTunesMetadata Source App {0}", sourceApp), Meta + "Source App"),
            _ when distributor is not null && !IsAppStore(distributor) => new AppFact(I, label,
                Loc.T("Installed by the user, not from the App Store: Screen Time distributor {0}", distributor), Distributor),
            _ when sourceApp is not null => new AppFact(I, label,
                Loc.T("Installed by the user from the App Store: iTunesMetadata Source App {0}", sourceApp), Meta + "Source App"),
            _ => new AppFact(I, label, Loc.T("Installed by the user: in an install list, not com.apple.*"), "LEXIS"),
        };
    }

    /// <summary>Records per kind in the app's user data: its own artifacts (no backup copy) and the rows of the others
    /// that name it. An artifact may repeat another, so the counts are of records in the report's artifacts.</summary>
    static IReadOnlyList<AppKindCount> Kinds(AppEntry app) =>
        [.. ChatTree.Live([.. app.Own.Where(a => !AppCatalog.IsTechnical(a))]).Select(a => (Kind: MacroCategories.Of(a).Name, Count: a.RecordCount))
            .Concat(app.Rows.Where(r => !r.Technical).Select(r => (Kind: MacroCategories.Of(r.Artifact).Name, r.Count)))
            .GroupBy(x => x.Kind).Select(g => new AppKindCount(g.Key, g.Sum(x => x.Count))).Where(k => k.Records > 0)
            .OrderByDescending(k => k.Records)];

    /// <summary>Chats per App value of the app's live chat artifacts (no backups), so "WhatsApp" and "WhatsApp (Android
    /// user 10)" stay apart; media messages are the rows with a media file named in the report.</summary>
    static IReadOnlyList<AppContent> Content(SqliteConnection con, AppEntry app)
    {
        var by = new Dictionary<string, (long Chats, long Messages, long Media, HashSet<string> Accounts)>(StringComparer.OrdinalIgnoreCase);
        (long, long, long, HashSet<string>) Of(string v) => by.TryGetValue(v == "" ? app.Title : v, out var e) ? e : (0, 0, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var a in ChatTree.Live([.. app.Own.Where(a => a.Conversation is not null)]))
        {
            foreach (var g in ConversationBuilder.Groups(con, a))
            {
                var (c, m, md, acc) = Of(g.App);
                if (g.Account != "") acc.Add(g.Account);
                by[g.App == "" ? app.Title : g.App] = (c + g.Chats, m + g.Messages, md, acc);
            }
            var have = ArtifactQuery.ExistingColumns(con, a);
            if (a.Column(a.Conversation!.Media) is not { } media || !have.Contains(media)) continue;
            var appCol = ConversationBuilder.AppColumnOf(a) is { } ac && have.Contains(ac) ? $"COALESCE(CAST({ArtifactQuery.Q(ac.Sql)} AS TEXT), '')" : "''";
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"SELECT {appCol}, COUNT(*) FROM {ArtifactQuery.Q(a.TableName)} " +
                              $"WHERE COALESCE(CAST({ArtifactQuery.Q(media.Sql)} AS TEXT), '') <> '' GROUP BY 1";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var (c, m, md, acc) = Of(r.GetString(0));
                by[r.GetString(0) == "" ? app.Title : r.GetString(0)] = (c, m, md + r.GetInt64(1), acc);
            }
        }
        return [.. by.Select(x => new AppContent(x.Key, x.Value.Chats, x.Value.Messages, x.Value.Media, x.Value.Accounts.Count)).OrderByDescending(x => x.Messages)];
    }
}
