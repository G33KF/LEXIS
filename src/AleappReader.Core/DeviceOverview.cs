using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>An entry of the device profile: its fixed group and label, the value, and the artifact and key it was read from.</summary>
public sealed record ProfileEntry(string Group, string Label, string Value, string Hint);

/// <summary>An Android user or profile (the owner, a Secure Folder, a work profile…), each column as stored.</summary>
public sealed record AndroidUser(string Id, string Name, string Type, string Created, string LastLoggedIn, string LastForeground, string Status);

/// <summary>The parts of the case overview read from the LEAPP's device information and the artifacts: the last SIM card
/// and the dates of the device's wipes, setups, activations and restores, in plain words. Values as stored.</summary>
public static class DeviceOverview
{
    static readonly Regex SimColumn = new(@"number|msisdn|mdn|imsi|icc|subscriber|carrier|operator|display name|iso|slot", RegexOptions.IgnoreCase);
    static readonly Regex LifecycleFact = new(@"wipe|obliterat|bootstrap|setup|factory|restore|activation|first boot|backup", RegexOptions.IgnoreCase);

    /// <summary>
    /// The last SIM card the device recorded. From the device information: of the SIM records ("Slot 1 -> ICCID: … |
    /// MSISDN: … | Last Update: …") the one updated last, then the other SIM facts (last IMSI, phone number…) not already
    /// in it. Without any, the last row of a SIM artifact that has an ICCID column.
    /// </summary>
    public static IReadOnlyList<(string Label, string Value)> LastSim(IReadOnlyList<DeviceFact> facts, SqliteConnection con, IEnumerable<ArtifactInfo> artifacts)
    {
        var sim = facts.Where(f => LeappDeviceInfo.Of(f.Category, f.Label) == LeappDeviceInfo.Section.Sim).ToList();
        var records = sim.Where(f => f.Value.Contains(" | ")).Select(f => f.Value.Split(" | ").Select(p => p.Split(": ", 2)).Where(p => p.Length == 2)
            .SelectMany(p => p[0].Split(" -> ") is [var slot, var key] ? new[] { ("SIM slot", slot.Replace("Slot", "").Trim()), (key, p[1]) } : [(p[0], p[1])]).ToList()).ToList();
        var last = records.OrderBy(r => r.Where(p => p.Item1.Contains("update", StringComparison.OrdinalIgnoreCase))
                .Select(p => DateTimeOffset.TryParse(p.Item2, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : DateTimeOffset.MinValue)
                .DefaultIfEmpty(DateTimeOffset.MinValue).Max())
            .LastOrDefault() ?? [];
        var shown = last.Select(p => (p.Item1, Dated(p.Item2))).ToList();
        foreach (var f in sim.Where(f => !f.Value.Contains(" | ")))
            if (!shown.Any(s => string.Equals(s.Item2, f.Value, StringComparison.OrdinalIgnoreCase) || s.Item2.StartsWith(f.Value + " ", StringComparison.OrdinalIgnoreCase)))
                shown.Add((f.Label, f.Shown));
        if (shown.Count > 0) return shown;

        // any artifact with an ICCID column ("siminfo" is not a word the SIM names match), those named for SIM cards first; else one
        // named for SIM cards with an IMSI or a phone number (Google's Constellation verifications). Its latest row when it has a date, else its last
        foreach (var iccid in new[] { true, false })
            foreach (var a in artifacts.Where(a => a.RecordCount is > 0 and <= 10_000 && (iccid || LeappDeviceInfo.IsSim(a.Name)))
                         .OrderByDescending(a => a.Name.Contains("sim", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
                    if (!cols.Any(c => Regex.IsMatch(c.Display, iccid ? @"\bicc" : @"imsi|msisdn|mdn|number", RegexOptions.IgnoreCase))) continue;
                    var t = cols.FindIndex(c => c.IsDateTime);
                    var rows = ArtifactQuery.All(con, a).ToList();
                    // ponytail: dates compared as stored text, which orders one artifact's dates since they are all written alike
                    if ((t < 0 ? rows.LastOrDefault() : rows.MaxBy(r => Convert.ToString(r.Values[t], CultureInfo.InvariantCulture), StringComparer.Ordinal)) is not { } row) continue;
                    return cols.Select((c, i) => (c.Display, Value: ValueFormatter.Format(row.Values[i], c).Trim(), Keep: i == t || SimColumn.IsMatch(c.Display)))
                        .Where(x => x.Value != "" && x.Keep).Select(x => (x.Display, x.Value)).ToList();
                }
                catch (SqliteException) { } // an unreadable artifact tells nothing
            }
        return [];
    }

    /// <summary>One event of the device's life: its kind (one of <see cref="LifeKinds"/>), when (as shown; "" when the
    /// record has no date), the artifact or the device information group that records it, and what the record says.</summary>
    public sealed record LifeEvent(string Kind, string When, string Source, string Event);

    /// <summary>The kinds of the device's life events, in the order shown.</summary>
    public static readonly string[] LifeKinds = ["Wiped (factory reset)", "Set up", "Backup restored", "Backup made"];

    static readonly Regex WipeArtifact = new(@"factory reset|wipe|obliterat|erase", RegexOptions.IgnoreCase);
    static readonly Regex SetupArtifact = new(@"setup|set up|bootstrap|first boot|provision|activation", RegexOptions.IgnoreCase);
    // "SMS Backup and Restore" is an app, not a restore of the device
    static readonly Regex RestoreArtifact = new(@"(?<!backup and )restore|smart switch - transfer sessions", RegexOptions.IgnoreCase);
    static readonly Regex BackupArtifact = new(@"backup sets|backup state", RegexOptions.IgnoreCase);
    // read only for their rows that say a wipe or a restore, with the other artifacts of the wipe category (Errp, the recovery history)
    static readonly Regex RowsArtifact = new(@"boot reason|persistent properties|migrat", RegexOptions.IgnoreCase);
    static readonly Regex WipeRow = new(@"--wipe_data|\bWipe: Yes\b|factory[ _-]?reset|obliterat", RegexOptions.IgnoreCase);
    static readonly Regex RestoreRow = new(@"\brestor", RegexOptions.IgnoreCase);
    // the columns that say what a record is: the first with a value
    static readonly string[] EventColumns = ["event", "activity", "action", "setting", "kind", "reason", "type", "name", "file name", "result", "status"];
    static readonly Regex TimeColumn = new(@"timestamp|\btime\b|\bdate\b", RegexOptions.IgnoreCase);

    static string? FactKind(string text) =>
        Regex.IsMatch(text, "wipe|obliterat|erase|factory", RegexOptions.IgnoreCase) ? LifeKinds[0]
        : Regex.IsMatch(text, "restore", RegexOptions.IgnoreCase) ? LifeKinds[2]
        : Regex.IsMatch(text, "backup", RegexOptions.IgnoreCase) ? LifeKinds[3]
        : Regex.IsMatch(text, "setup|bootstrap|first boot|activation", RegexOptions.IgnoreCase) ? LifeKinds[1] : null;

    static string KindLabel(string kind) => kind switch
    {
        "Set up" => Loc.T("Set up"), "Backup restored" => Loc.T("Backup restored"), "Backup made" => Loc.T("Backup made"), _ => Loc.T("Wiped (factory reset)"),
    };

    /// <summary>
    /// The device's wipes, setups, restored backups and backups made, one event per record: the device information's facts
    /// about them, every row of the artifacts named for factory resets and wipes, setups and activations, restores, backup
    /// sets or the backup state; of a boot reason history, the persistent properties, a migration and the other artifacts
    /// of the wipe category (Errp, the recovery history) only the rows that say a factory reset, a wipe (--wipe_data) or a
    /// restore: a plain restart, an update or a start of the recovery is none of them.
    /// </summary>
    public static IReadOnlyList<LifeEvent> LifeEvents(IReadOnlyList<DeviceFact> facts, SqliteConnection con, IEnumerable<ArtifactInfo> artifacts)
    {
        var list = facts.Where(f => LifecycleFact.IsMatch(f.Category) || LifecycleFact.IsMatch(f.Label))
            .Select(f => (Kind: FactKind(f.Label) ?? FactKind(f.Category), f)).Where(x => x.Kind is not null)
            .Select(x => new LifeEvent(x.Kind!, Dated(x.f.Value), x.f.Category, x.f.Label.TrimStart('.'))).ToList();
        foreach (var a in artifacts.Where(a => a.RecordCount is > 0 and <= 1_000_000 && !a.Name.Contains("FSEvents", StringComparison.OrdinalIgnoreCase)))
        {
            var kind = BackupArtifact.IsMatch(a.Name) ? LifeKinds[3] : WipeArtifact.IsMatch(a.Name) ? LifeKinds[0]
                : SetupArtifact.IsMatch(a.Name) ? LifeKinds[1] : RestoreArtifact.IsMatch(a.Name) ? LifeKinds[2] : null;
            if (kind is null && !RowsArtifact.IsMatch(a.Name) && !a.Category.Contains("wipe", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
                var t = cols.FindIndex(c => c.IsDateTime);
                if (t < 0) t = cols.FindIndex(c => TimeColumn.IsMatch(c.Display));
                var ev = EventColumns.Select(n => cols.FindIndex(c => string.Equals(c.Display, n, StringComparison.OrdinalIgnoreCase))).Where(i => i >= 0).ToList();
                var value = cols.FindIndex(c => string.Equals(c.Display, "value", StringComparison.OrdinalIgnoreCase));
                foreach (var r in ArtifactQuery.All(con, a).Take(100_000))
                {
                    string V(int i) => i < 0 ? "" : ValueFormatter.Format(r.Values[i], cols[i]).Trim();
                    var k = kind;
                    if (k is null)
                    {
                        var text = RowText(r, cols);
                        k = WipeRow.IsMatch(text) ? LifeKinds[0] : RestoreRow.IsMatch(text) ? LifeKinds[2] : null;
                        if (k is null) continue;
                    }
                    var e = ev.FirstOrDefault(i => V(i) != "", -1);
                    var what = e < 0 ? a.Name : V(e) + (cols[e].Display.Equals("setting", StringComparison.OrdinalIgnoreCase) && V(value) != "" ? " = " + V(value) : "");
                    list.Add(new LifeEvent(k, V(t), a.Name, what.Length > 80 ? what[..80] + "…" : what));
                }
            }
            catch (SqliteException) { }
        }
        return list;
    }

    /// <summary>
    /// <see cref="LifeEvents"/> in short, one entry per kind in the order of <see cref="LifeKinds"/>: a line per event,
    /// "when · where · what", by date (no date last); of a setup only the first of each record, so a setting written again
    /// keeps its first date; the latest five, after how many more there are. A kind with no event is left out.
    /// </summary>
    public static IReadOnlyList<(string Label, string Value)> Lifecycle(IReadOnlyList<DeviceFact> facts, SqliteConnection con, IEnumerable<ArtifactInfo> artifacts)
    {
        var events = LifeEvents(facts, con, artifacts);
        var list = new List<(string, string)>();
        foreach (var kind in LifeKinds)
        {
            var ordered = events.Where(e => e.Kind == kind).OrderBy(e => e.When == "" ? 1 : 0).ThenBy(e => e.When, StringComparer.Ordinal);
            var ev = (kind == LifeKinds[1] ? ordered.DistinctBy(e => (e.Source, e.Event)) : ordered.DistinctBy(e => (e.When, e.Source, e.Event))).ToList();
            if (ev.Count == 0) continue;
            var lines = ev.TakeLast(5).Select(e => $"{(e.When == "" ? Loc.T("no date") : e.When)} · {e.Source} · {e.Event}").ToList();
            if (ev.Count > 5) lines.Insert(0, Loc.T("+{0:N0} more", ev.Count - 5));
            list.Add((KindLabel(kind), string.Join("\n", lines)));
        }
        return list;
    }

    static readonly Regex SourceColumn = new(@"^source( file| path)?$", RegexOptions.IgnoreCase);

    /// <summary>A row in plain text: its dates first, then each other value with its column's name, values as stored; the
    /// source file is left out (the artifact names it).</summary>
    static readonly Regex Negative = new(@"^(?:no|false|0|none)$", RegexOptions.IgnoreCase);
    static string RowText(RecordRow r, IReadOnlyList<ColumnInfo> cols) => string.Join(" · ", cols
        .Select((c, i) => (c, v: ValueFormatter.Format(r.Values[i], c).Trim()))
        .Where(x => x.v != "" && !SourceColumn.IsMatch(x.c.Display) && !Negative.IsMatch(x.v)) // "Factory Reset Reason Present: no" says none
        .OrderBy(x => x.c.IsDateTime ? 0 : 1)
        .Select(x => x.c.IsDateTime ? x.v : $"{x.c.Display}: {x.v}"));

    /// <summary>
    /// The device's Android users and profiles (the owner, a Secure Folder, a work profile…), one entry per user id, from
    /// ALEAPP's "Android Users and Profiles": the name, the type, when it was created, last logged in and last entered the
    /// foreground, as stored, and the record status when it is not a user record.
    /// </summary>
    public static IReadOnlyList<(string Label, string Value)> Users(SqliteConnection con, IEnumerable<ArtifactInfo> artifacts) =>
        UserTable(con, artifacts).Select(u => ($"User {u.Id}", string.Join("\n", new[] { u.Name, u.Type, Prefixed("Created ", u.Created),
            Prefixed("Last logged in ", u.LastLoggedIn), Prefixed("Last entered foreground ", u.LastForeground), u.Status }.Where(x => x != "")))).ToList();

    static string Prefixed(string prefix, string value) => value == "" ? "" : prefix + value;

    /// <summary>The rows of <see cref="Users"/>, one per user id in id order, each column as stored ("User record" left out of the status).</summary>
    public static IReadOnlyList<AndroidUser> UserTable(SqliteConnection con, IEnumerable<ArtifactInfo> artifacts)
    {
        if (artifacts.FirstOrDefault(a => a.Name.Equals("Android Users and Profiles", StringComparison.OrdinalIgnoreCase)) is not { } a) return [];
        try
        {
            var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
            int Col(string header) => cols.FindIndex(c => c.Display.StartsWith(header, StringComparison.OrdinalIgnoreCase));
            var id = Col("User ID");
            if (id < 0) return [];
            var (name, type, created, logged, fore, status) = (Col("User Name"), Col("User Type"), Col("Created"), Col("Last Logged In"), Col("Last Entered Foreground"), Col("Record Status"));
            return ArtifactQuery.All(con, a).Select(r =>
                {
                    string V(int i) => i < 0 ? "" : ValueFormatter.Format(r.Values[i], cols[i]).Trim();
                    return new AndroidUser(V(id), V(name), V(type), V(created), V(logged), V(fore), V(status) is "User record" ? "" : V(status));
                })
                .Where(u => u.Id != "").Distinct()
                .OrderBy(u => int.TryParse(u.Id, out var n) ? n : int.MaxValue).ThenBy(u => u.Id, StringComparer.Ordinal).ToList();
        }
        catch (SqliteException) { return []; }
    }

    /// <summary>The fixed groups of the device profile, in the order shown.</summary>
    public static readonly string[] ProfileGroups = ["Common info", "Device", "Settings"];

    // each entry in the order shown: its group and label, the artifact and the key of the row it is read from (none: only from the
    // device information), and whether 0 and 1 are a switch. Labels equal to the overview's (Model, Serial number…) take its value
    // when no artifact gives one
    static readonly (string Group, string Label, string? Artifact, string? Key, bool Switch)[] Catalog =
    [
        ("Common info", "Operating system", null, null, false),
        ("Common info", "Android version", "Build", "Android Version", false),
        ("Common info", "SDK", "Build", "SDK", false),
        ("Common info", "Build", null, null, false),
        ("Common info", "Security patch", null, null, false),
        ("Common info", "Android ID", "settingsSecure", "android_id", false),
        ("Common info", "Time zone", "Persistent Properties - Store Records", "persist.sys.timezone", false),
        ("Device", "Manufacturer", "Build", "Manufacturer", false),
        ("Device", "Brand", "Build", "Brand", false),
        ("Device", "Model", "Build", "Model", false),
        ("Device", "Codename", "Build", "Device", false),
        ("Device", "Device name", "Settings Global", "device_name", false),
        ("Device", "Serial number", null, null, false),
        ("Device", "IMEI / MEID", null, null, false),
        ("Device", "Bluetooth name", "settingsSecure", "bluetooth_name", false),
        ("Device", "Bluetooth address", "settingsSecure", "bluetooth_address", false),
        ("Settings", "Mock locations", "settingsSecure", "mock_location", true),
        ("Settings", "Automatic date and time", "Settings Global", "auto_time", true),
        ("Settings", "Automatic time zone", "Settings Global", "auto_time_zone", true),
        ("Settings", "Airplane mode", "Settings Global", "airplane_mode_on", true),
        ("Settings", "USB debugging (ADB)", "Settings Global", "adb_enabled", true),
        ("Settings", "Developer options", "Settings Global", "development_settings_enabled", true),
    ];

    /// <summary>
    /// The device profile: the <see cref="ProfileGroups"/> filled from fixed rows of the artifacts (Build, settingsSecure, Settings
    /// Global, Persistent Properties), else from <paramref name="known"/> (the overview's identifiers). An entry without a value
    /// is left out. A value that differs between Android users is given per user; a switch reads "1 (on)" or "0 (off)".
    /// </summary>
    public static IReadOnlyList<ProfileEntry> Profile(SqliteConnection con, IEnumerable<ArtifactInfo> artifacts, IReadOnlyList<(string Label, string Value)> known)
    {
        var rows = new Dictionary<string, List<(string Key, string User, string Value)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Catalog.Select(c => c.Artifact).OfType<string>().Distinct())
        {
            if (artifacts.FirstOrDefault(a => a.RecordCount > 0 && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } a) continue;
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
                int Col(params string[] headers) => cols.FindIndex(c => headers.Contains(c.Display.Trim(), StringComparer.OrdinalIgnoreCase));
                var (k, v, u) = (Col("Key", "Name", "Property", "Label"), Col("Value"), Col("User"));
                if (k < 0 || v < 0) continue;
                string S(RecordRow r, int i) => i < 0 ? "" : ValueFormatter.Format(r.Values[i], cols[i]).Trim();
                rows[name] = ArtifactQuery.All(con, a).Select(r => (S(r, k), S(r, u), S(r, v))).ToList();
            }
            catch (SqliteException) { } // an unreadable artifact gives nothing
        }
        var list = new List<ProfileEntry>();
        foreach (var c in Catalog)
        {
            string Shown(string v) => !c.Switch ? v : v switch { "1" => "1 (on)", "0" => "0 (off)", _ => v };
            var found = c.Artifact is { } art && rows.TryGetValue(art, out var rs)
                ? rs.Where(r => r.Value != "" && r.Key.Equals(c.Key, StringComparison.OrdinalIgnoreCase)).Distinct().ToList() : [];
            if (found.Count > 0)
            {
                var value = found.Select(r => r.Value).Distinct().Count() == 1 ? Shown(found[0].Value)
                    : string.Join("\n", found.Select(r => r.User == "" ? Shown(r.Value) : $"{Shown(r.Value)} (user {r.User})"));
                list.Add(new(c.Group, c.Label, value, $"{c.Artifact} · {c.Key}"));
            }
            else if (known.FirstOrDefault(x => x.Label == c.Label && x.Value != "").Value is { } k)
                list.Add(new(c.Group, c.Label, k, "Device information (.ufd, DeviceInfo.html)"));
        }
        return list;
    }

    /// <summary>A date written as text with its zone also in the display zone; anything else as stored.</summary>
    static string Dated(string value) => ValueFormatter.DateReading(value) is { } d && d.StartsWith("in the display zone") ? $"{value} ({d})" : value;
}
