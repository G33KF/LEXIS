using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>What a node of an app's Chats tree stands for (<see cref="ChatTree.Shape"/>).</summary>
/// Recovered: the account's (or app's) "Deleted and recovered" node; Separate: a recovered-records artifact kept apart from the live list.
/// Chats, Calls, Contacts, Media, OtherAnalysis: the sections of an account (or of the app) in the Communications tree.
/// Backups: the app's local backups folder; Backup: one backup in it, titled with its Backup value, shaped like an account.
public enum ChatNodeKind { Account, Type, Stories, Backups, Backup, Filtered, Recovered, Separate, Chats, Calls, Contacts, Media, OtherAnalysis }

/// <summary>A node below an app in the Chats tree: the artifacts it opens (Filtered: the one table it filters), the local
/// account, App value and chat type its list is limited to, and its chats and messages (Filtered: the account's rows).</summary>
public sealed record ChatNode(ChatNodeKind Kind, string Title, IReadOnlyList<ArtifactInfo> Artifacts, IReadOnlyList<ChatNode> Children,
    string? Account = null, string? App = null, string? Type = null, ColumnFilter? Filter = null, long Chats = 0, long Messages = 0);

/// <summary>The Communications tree of one app (an ALEAPP/iLEAPP category), spec 2026-11-06 §1: account (· App value) ›
/// Chats (chat types, Deleted and recovered) / Calls / Contacts / Media / Other Analysis, each with the account's rows of the
/// app's other artifacts; what no account holds (whole tables, Stories) in the app's own sections; the local backups in a
/// folder of their own beside the accounts, one node per backup (spec 2026-11-09).</summary>
public static class ChatTree
{
    // ponytail: one known combined artifact; add an entry when another module repeats its own chat artifacts in one
    static readonly Dictionary<string, string[]> Combined = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SMS and MMS Messages"] = ["SMS Messages", "MMS Messages"], // ALEAPP smsmms.py:126-127
    };
    // Recovered records kept apart from the live list (decision 2), only once the host carries Record Status: an older report
    // has no other place for them, so its SMS list keeps them.
    static readonly Dictionary<string, string[]> Separate = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SMS and MMS Messages"] = ["SMS Messages - Recovered Records"],
        ["WeChat - Messages"] = ["WeChat - Recovered Messages"],
    };
    /// <summary>The artifacts the "Deleted and recovered" node opens as grids: an app's recovered chats and its unattributed carved records ("&lt;category&gt; - Unattributed Carved Records", one per category: artifact names are unique).</summary>
    static readonly Regex RecoveredGridName = new(@"recovered chats$|unattributed carved records$", RegexOptions.IgnoreCase);
    public const string Unassociated = "Unassociated";
    static readonly Regex StoriesName = new(@"\bstor(y|ies)\b|\bmoments\b", RegexOptions.IgnoreCase);
    static readonly string[] Types = ["Private", "Group", "Channel", "Status"];
    /// <summary>The list of an app's backup files (LEXIS "WhatsApp Backups"): it goes in the Backups folder, not under the account.</summary>
    static readonly Regex BackupListName = new(@"\bbackups?$",RegexOptions.IgnoreCase);

    /// <summary>A Communications app: its title, the categories (modules) whose chats it shows, and the App and Backup
    /// values it keeps of their rows (null: all of them).</summary>
    public sealed record AppView(string Title, IReadOnlyList<string> Categories, Func<string, bool>? Mine);

    /// <summary>Communications by the app the data comes from (Task 164). A module that reads the folder of another listed
    /// app gives that app its rows: ALEAPP's whatsApp.py names its artifacts "WhatsApp - …" for com.whatsapp.w4b too, so
    /// WhatsApp Business shows them, and WhatsApp keeps only its own; a module that reads no folder but those other apps'
    /// has no node of its own. The folders are those the artifacts' sources name (<see cref="MacroCategories.AppOf"/>), an
    /// app named as <see cref="MediaOrigin.AppName"/> names it.</summary>
    public static IReadOnlyList<AppView> ByOrigin(IReadOnlyList<ArtifactInfo> artifacts, IReadOnlyList<string> categories)
    {
        var listed = categories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reads = categories.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(c => c, c => artifacts
            .Where(a => a.Category.Equals(c, StringComparison.OrdinalIgnoreCase) && a.RecordCount > 0)
            .SelectMany(EvidenceOrigin.Sources).Select(MacroCategories.AppOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (Pkg: p, Name: MediaOrigin.AppName(p) ?? p)).ToList(), StringComparer.OrdinalIgnoreCase);
        // the other listed apps whose folders a category reads
        List<(string Pkg, string Name)> Guests(string c) =>
            [.. reads[c].Where(x => !x.Name.Equals(c, StringComparison.OrdinalIgnoreCase) && listed.Contains(x.Name))];
        var views = new List<AppView>();
        foreach (var c in reads.Keys)
        {
            var guests = Guests(c);
            var hosts = reads.Keys.Where(o => o != c && Guests(o).Any(g => g.Name.Equals(c, StringComparison.OrdinalIgnoreCase))).ToList();
            var alone = guests.Count > 0 && reads[c].All(guests.Contains);
            if (alone && hosts.Count == 0) continue; // every row is another app's: shown there
            var cats = alone ? hosts : [c, .. hosts];
            if (guests.Count == 0 && hosts.Count == 0) { views.Add(new AppView(c, cats, null)); continue; }
            // the values naming one of these apps keep the rows of this one; a value naming none (an account number) stays
            var apps = cats.Append(c).SelectMany(x => reads[x]).Distinct().ToList();
            views.Add(new AppView(c, cats, v => apps.Where(a => AppCatalog.Names(a.Pkg, a.Name, v)).ToList() is var named
                && (named.Count == 0 || named.Any(a => a.Name.Equals(c, StringComparison.OrdinalIgnoreCase)))));
        }
        return views;
    }

    /// <summary>An artifact split per backup file (its account column is "Backup"): it repeats what the backup holds.</summary>
    public static bool IsBackup(ArtifactInfo a) => ConversationBuilder.AccountOf(a)?.Display.Equals("Backup", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The chat artifacts an app's list unites: no backup, and none that a combined artifact of the list holds.</summary>
    public static IReadOnlyList<ArtifactInfo> Live(IReadOnlyList<ArtifactInfo> chats)
    {
        var held = chats.Where(a => Combined.ContainsKey(a.Name)).SelectMany(a => Combined[a.Name]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apart = SeparateOf(chats).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. chats.Where(a => !IsBackup(a) && !held.Contains(a.Name) && !apart.Contains(a.Name))];
    }

    /// <summary>The recovered-records artifacts of the list whose host artifact carries a Record Status column.</summary>
    public static IReadOnlyList<ArtifactInfo> SeparateOf(IReadOnlyList<ArtifactInfo> chats)
    {
        var names = chats.Where(a => Separate.ContainsKey(a.Name) && a.Columns.Any(c => c.Display.Equals("Record Status", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(a => Separate[a.Name]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. chats.Where(a => names.Contains(a.Name))];
    }

    /// <summary>The app's artifacts that are not chats and have records (stories, calls, contacts…).</summary>
    public static IReadOnlyList<ArtifactInfo> Others(IEnumerable<ArtifactInfo> category) => [.. category.Where(a => a.Conversation is null && a.RecordCount > 0)];

    /// <summary>The nodes below an app node. <paramref name="groups"/>: <see cref="ConversationBuilder.Groups"/> of the category's
    /// chat artifacts (one with none is no chat); <paramref name="accounts"/>: the rows per account value of each other artifact
    /// with an account column (<see cref="ArtifactQuery.ValueCounts"/>);
    /// <paramref name="nameOf"/>: the name of a local account whose chat tables record none (from the app's profile);
    /// <paramref name="identity"/>: per account and App value, the push name and the reason its number was not found
    /// (<see cref="Identities"/>); <paramref name="media"/>: the names of the artifacts the case holds media for
    /// (<see cref="MediaArtifacts"/>), null when not known: a media column is then enough for the Media section.</summary>
    /// <remarks><paramref name="mine"/>: under one of the apps a module reads (WhatsApp, WhatsApp Business: <see cref="AppCatalog.Mine(AppEntry, IReadOnlyList{AppEntry})"/>)
    /// the App and Backup values that app keeps, null for all; <paramref name="apps"/>: the rows per App value of each other
    /// artifact with an App column, so a table listed whole keeps that app's rows. ponytail: Stories and the account's other
    /// tables are split by account only, a table with neither App nor account column (User Profile, Log Files) stays whole.</remarks>
    public static IReadOnlyList<ChatNode> Shape(IReadOnlyList<ArtifactInfo> category, IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> groups,
        IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>> accounts, Func<string, string>? nameOf = null,
        IReadOnlyDictionary<(string Account, string App), (string Push, string Reason)>? identity = null, IReadOnlySet<string>? media = null,
        Func<string, bool>? mine = null, IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>>? apps = null)
    {
        nameOf ??= _ => "";
        bool HasMedia(ArtifactInfo a) => a.Columns.Any(c => c.IsMedia) && (media?.Contains(a.Name) ?? true);
        // the tree's structure from every row, its nodes from the app's
        var every = groups;
        groups = Mine(every, mine);
        ChatNode? Whole(ArtifactInfo a)
        {
            var (filter, n) = mine is not null && apps?.TryGetValue(a, out var v) == true ? AppCatalog.Part(ConversationBuilder.AppColumnOf(a)!.Sql, v, mine) : (null, a.RecordCount);
            return n == 0 ? null : new ChatNode(ChatNodeKind.Filtered, a.Name, [a], [], Filter: filter, Messages: n);
        }
        var chats = category.Where(a => every.TryGetValue(a, out var g) && g.Count > 0).ToList();
        var live = Live(chats);
        var others = Others(category);
        var perAccount = live.Any(a => ConversationBuilder.AccountOf(a) is not null);
        // ponytail: stories and other data are filtered by account only; an account under two App values shows them under both
        var recoveredGrids = others.Where(a => RecoveredGridName.IsMatch(a.Name)).ToList();
        var backups = chats.Where(IsBackup).ToList();
        var backupOthers = others.Where(a => IsBackup(a) && accounts.ContainsKey(a)).ToList();
        var backupList = backups.Count + backupOthers.Count > 0 ? others.Where(a => BackupListName.IsMatch(a.Name)).ToList() : [];
        var filtered = perAccount
            ? others.Where(a => ConversationBuilder.AccountOf(a) is not null && accounts.ContainsKey(a) && !recoveredGrids.Contains(a) && !backupList.Contains(a) && !IsBackup(a))
                .OrderBy(a => StoriesName.IsMatch(a.Name) ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<ArtifactInfo>();
        var rows = Rows(live, groups);
        // an artifact no account node lists in full (no account column, or rows of an account that has no chats) is also listed
        // whole in the app's sections, so no record drops out of the tree; another app's account is no orphan
        var owners = Rows(live, every).Select(r => r.G.Account).ToHashSet(StringComparer.Ordinal);
        var appLevel = others.Where(a => !recoveredGrids.Contains(a) && !backupList.Contains(a) && !IsBackup(a)
            && (!filtered.Contains(a) || accounts[a].Any(x => x.Count > 0 && !owners.Contains(x.Value)))).ToList();
        var stories = appLevel.Where(a => StoriesName.IsMatch(a.Name)).ToList();
        var whole = appLevel.Except(stories).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(Whole).OfType<ChatNode>().ToList();
        var grids = recoveredGrids.Select(Whole).OfType<ChatNode>().ToList();
        var extra = new List<ChatNode>();
        if (stories.Count > 0) extra.Add(new ChatNode(ChatNodeKind.Stories, "", stories, [], Messages: stories.Sum(a => a.RecordCount)));
        // spec 2026-11-09: the local backups at the app level, one node per Backup value (it names app, account, file and date),
        // shaped like an account; a backup with rows only in the non-chat artifacts still gets its node
        var b = Rows(backups, groups);
        var perBackup = AccountNodes(b, _ => "", null, (own, backup, app) => Sections(own, [.. TypeNodes(own, backup, app)],
                [.. Filtered(backupOthers, accounts, backup, app)], [], backup, app, HasMedia))
            .Select(n => n with { Kind = ChatNodeKind.Backup, Title = n.Account! }).ToList();
        perBackup.AddRange(backupOthers.SelectMany(a => accounts[a]).Where(x => x.Count > 0 && (mine?.Invoke(x.Value) ?? true)).Select(x => x.Value).Distinct()
            .Except(perBackup.Select(n => n.Account!)).Order(StringComparer.Ordinal)
            .Select(v => new ChatNode(ChatNodeKind.Backup, v, [], [.. Sections([], [], [.. Filtered(backupOthers, accounts, v, "")], [], v, "", HasMedia)], v, "")));
        var lists = backupList.Select(Whole).OfType<ChatNode>().ToList();
        List<ChatNode> folder = perBackup.Count + lists.Count == 0 ? [] : [new ChatNode(ChatNodeKind.Backups, "", backups, [.. lists, .. perBackup],
            Chats: b.Sum(x => x.G.Chats), Messages: b.Sum(x => x.G.Messages))];
        var separate = SeparateOf(chats).Select(a => new ChatNode(ChatNodeKind.Separate, a.Name, [a], [],
            Chats: groups[a].Sum(g => g.Chats), Messages: groups[a].Sum(g => g.Messages))).ToList();
        if (!perAccount)
            return [.. Sections(rows, [.. TypeNodes(rows, null, null), .. RecoveredNode(rows, grids, null, null), .. separate], whole, extra, null, null, HasMedia), .. folder];
        return [.. AccountNodes(rows, nameOf, identity, (own, account, app) => Sections(own,
                    [.. TypeNodes(own, account, app), .. RecoveredNode(own, grids, account, app)], [.. Filtered(filtered, accounts, account, app)], [], account, app, HasMedia)),
                .. folder, .. separate, .. Sections([], [], whole, extra, null, null, HasMedia)];
    }

    /// <summary>The chat groups an app keeps (<paramref name="mine"/> of their App and account values; a Backup value is the
    /// account of a backup's rows), all when null.</summary>
    public static IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> Mine(IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> groups,
        Func<string, bool>? mine) =>
        mine is null ? groups : groups.ToDictionary(x => x.Key, x => (IReadOnlyList<ChatGroup>)[.. x.Value.Where(g => mine(g.App) && mine(g.Account))]);

    /// <summary>The sections of an account (or of the app): Chats (its chat nodes), Calls and Contacts (the tables
    /// <see cref="MacroCategories.Classify"/> sorts there), Media (the chat artifacts with media, opened as a gallery)
    /// and Other Analysis (every other table, then Stories). A section with nothing in it is left out.</summary>
    static IEnumerable<ChatNode> Sections(IReadOnlyList<(ArtifactInfo A, ChatGroup G)> rows, IReadOnlyList<ChatNode> chats, IReadOnlyList<ChatNode> tables,
        IReadOnlyList<ChatNode> extra, string? account, string? app, Func<ArtifactInfo, bool> hasMedia)
    {
        static List<ArtifactInfo> Of(IEnumerable<ChatNode> ns) => ns.SelectMany(n => n.Artifacts).Distinct().ToList();
        if (chats.Count > 0)
            yield return new ChatNode(ChatNodeKind.Chats, "", Arts(rows) is { Count: > 0 } live ? live : Of(chats), chats, account, app,
                Chats: Count(rows, g => g.Chats), Messages: Count(rows, g => g.Messages));
        var macro = tables.ToLookup(n => MacroCategories.Of(n.Artifacts[0]));
        foreach (var (kind, m) in new[] { (ChatNodeKind.Calls, MacroCategories.Calls), (ChatNodeKind.Contacts, MacroCategories.Contacts) })
            if (macro[m].ToList() is { Count: > 0 } ns)
                yield return new ChatNode(kind, "", Of(ns), ns, account, app, Messages: ns.Sum(n => n.Messages));
        if (Arts(rows).Where(hasMedia).ToList() is { Count: > 0 } media)
            yield return new ChatNode(ChatNodeKind.Media, "", media, [], account, app);
        var rest = tables.Where(n => !macro[MacroCategories.Calls].Contains(n) && !macro[MacroCategories.Contacts].Contains(n)).ToList();
        if (rest.Count + extra.Count > 0)
            yield return new ChatNode(ChatNodeKind.OtherAnalysis, "", Of(rest.Concat(extra)), [.. rest, .. extra], account, app, Messages: rest.Sum(n => n.Messages));
    }

    // the bucket of keyless recovered records is no chat: the counts leave it out
    static long Count(IEnumerable<(ArtifactInfo A, ChatGroup G)> rs, Func<ChatGroup, long> f) => rs.Where(r => r.G.Type != Unassociated).Sum(r => f(r.G));

    /// <summary>The tree of one app read from the case: <see cref="ConversationBuilder.Groups"/> of each chat artifact of
    /// <paramref name="category"/> (returned too, for the app node's own count) and the rows per account of each other
    /// artifact with an account column, laid out by <see cref="Shape"/>.</summary>
    public static (IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> Groups, IReadOnlyList<ChatNode> Nodes) Read(SqliteConnection con,
        IReadOnlyList<ArtifactInfo> category, Func<string, bool>? mine = null) => Load(con, category)(mine);

    /// <summary><see cref="Read"/> in two steps: the case read once, then the tree of each app reading the module
    /// (<see cref="Shape"/>'s <c>mine</c>), its groups limited to that app's.</summary>
    public static Func<Func<string, bool>?, (IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> Groups, IReadOnlyList<ChatNode> Nodes)> Load(
        SqliteConnection con, IReadOnlyList<ArtifactInfo> category)
    {
        var groups = category.Where(a => a.Conversation is not null).ToDictionary(a => a, a => ConversationBuilder.Groups(con, a));
        var accounts = Others(category).Where(a => ConversationBuilder.AccountOf(a) is not null)
            .ToDictionary(a => a, a => ArtifactQuery.ValueCounts(con, a, ConversationBuilder.AccountOf(a)!.Sql));
        var apps = Others(category).Where(a => ConversationBuilder.AppColumnOf(a) is not null)
            .Select(a => (A: a, V: ArtifactQuery.ValueCounts(con, a, ConversationBuilder.AppColumnOf(a)!.Sql, int.MaxValue))).Where(x => x.V.Count > 0)
            .ToDictionary(x => x.A, x => x.V);
        var (names, identity, media) = (OwnerNames(AccountRoster.Collect(con, category)), Identities(con, category), MediaArtifacts(con));
        return mine => (Mine(groups, mine), Shape(category, groups, accounts, names, identity, media, mine, apps));
    }

    /// <summary>The names of the artifacts the report registered media for (_lava_media_references): an artifact with a media
    /// column and none of them has no Media section. Empty for a case without media tables.</summary>
    public static IReadOnlySet<string> MediaArtifacts(SqliteConnection con)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT artifact_name FROM _lava_media_references WHERE artifact_name IS NOT NULL";
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var r = cmd.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(0));
        }
        catch (SqliteException) { } // case without media tables
        return names;
    }

    /// <summary>Per Account ID and App value of the category's "… Account Identification" artifacts (LEXIS WhatsApp): the
    /// Push Name and the Reason Number Not Found ("" when not recorded).</summary>
    public static IReadOnlyDictionary<(string Account, string App), (string Push, string Reason)> Identities(SqliteConnection con, IEnumerable<ArtifactInfo> category)
    {
        var map = new Dictionary<(string, string), (string, string)>();
        foreach (var a in category.Where(a => a.Name.EndsWith("Account Identification", StringComparison.OrdinalIgnoreCase)))
        {
            var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
            int Ix(string d) => cols.FindIndex(c => c.Display == d);
            int acc = Ix("Account ID"), app = Ix("App"), push = Ix("Push Name"), why = Ix("Reason Number Not Found");
            if (acc < 0) continue;
            string V(object?[] r, int i) => i < 0 ? "" : ValueFormatter.Format(r[i], cols[i]);
            foreach (var r in ArtifactQuery.All(con, a)) map.TryAdd((V(r.Values, acc), V(r.Values, app)), (V(r.Values, push), V(r.Values, why)));
        }
        return map;
    }

    /// <summary>The name the app's own profile gives an account (WhatsApp - User Profile: Name beside Mobile Number): the
    /// roster entry with that id, or, for a number, the same number (CrossDevice.SamePhone: the profile keeps the
    /// number without its country code, the chat tables with it). "" when none.</summary>
    public static Func<string, string> OwnerNames(IReadOnlyList<AccountEntry> roster)
    {
        // with the country code every digit equal; a number without it, only when no other international number of the roster
        // ends alike; an account of bare digits (a WhatsApp JID's user part) is also its number with "+"
        var phones = roster.SelectMany(e => e.Ids.Where(i => i.IsPhone).Select(i => CrossDevice.PhoneKey(i.Value, true))).OfType<string>().ToList();
        return account =>
        {
            static string Digits(string v) => new(v.Where(char.IsDigit).ToArray());
            var d = account.TrimStart('+').All(c => char.IsDigit(c) || c == ' ') ? Digits(account) : "";
            var mine = d.Length >= 7 ? new[] { CrossDevice.PhoneKey(account, true), account.TrimStart().StartsWith('+') ? null : CrossDevice.PhoneKey("+" + d, true) }
                .OfType<string>().ToList() : [];
            var alias = mine.Count == 0 ? [] : CrossDevice.PhoneAliases(phones.Concat(mine));
            string R(string k) => alias.GetValueOrDefault(k, k);
            return roster.FirstOrDefault(e => e.Names != "" && e.Ids.Any(i => i.Value.Equals(account, StringComparison.OrdinalIgnoreCase)
                       || d.Length >= 7 && i.IsPhone && Digits(i.Value) is { Length: >= 7 } x
                          && (x == d || CrossDevice.PhoneKey(i.Value, true) is { } k && mine.Any(m => R(m) == R(k)))))
                   ?.Names.Split('\n')[0] ?? "";
        };
    }

    static List<(ArtifactInfo A, ChatGroup G)> Rows(IEnumerable<ArtifactInfo> arts, IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<ChatGroup>> groups) =>
        arts.SelectMany(a => groups[a].Select(g => (A: a, G: g))).ToList();

    static List<ArtifactInfo> Arts(IEnumerable<(ArtifactInfo A, ChatGroup G)> rows) => rows.Select(r => r.A).Distinct().ToList();

    /// <summary>One node per chat type that has chats (Private, Group, Channel, Status); each opens the list of all the rows'
    /// artifacts (the account's, or the app's) with its type preset.</summary>
    static IEnumerable<ChatNode> TypeNodes(IReadOnlyList<(ArtifactInfo A, ChatGroup G)> rows, string? account, string? app) =>
        Types.Select(t => (Type: t, Rows: rows.Where(r => r.G.Type == t).ToList())).Where(x => x.Rows.Count > 0)
            .Select(x => new ChatNode(ChatNodeKind.Type, x.Type, Arts(rows), [], account, app, x.Type,
                Chats: x.Rows.Sum(r => r.G.Chats), Messages: x.Rows.Sum(r => r.G.Messages)));

    /// <summary>"Deleted and recovered" (decision 1): the chats whose status is not Live and the recovered messages, with the
    /// app's recovered-chat and unattributed-record artifacts as grids; none when there is nothing of the kind. Deleted and partly
    /// recovered chats also stay in their type nodes; the bucket of keyless records is only here.</summary>
    static IEnumerable<ChatNode> RecoveredNode(IReadOnlyList<(ArtifactInfo A, ChatGroup G)> rows, IReadOnlyList<ChatNode> grids, string? account, string? app)
    {
        var flagged = rows.Sum(r => r.G.Flagged);
        if (flagged == 0 && grids.Count == 0) yield break;
        yield return new ChatNode(ChatNodeKind.Recovered, "", Arts(rows), [.. grids.Select(n => n with { Account = account, App = app })],
            account, app, Chats: flagged, Messages: rows.Sum(r => r.G.Recovered));
    }

    /// <summary>One node per (account, App value), most messages first. The App value joins the title by the chat list's rule
    /// (<see cref="ConversationItem.AccountDisplay"/>: not "" and not the app's own name), and also when the same account has
    /// rows with App "", which would read alike. Of one account's App values at most one goes without the suffix, so no two
    /// siblings share a title.</summary>
    static IEnumerable<ChatNode> AccountNodes(IReadOnlyList<(ArtifactInfo A, ChatGroup G)> rows, Func<string, string> nameOf,
        IReadOnlyDictionary<(string Account, string App), (string Push, string Reason)>? identity,
        Func<IReadOnlyList<(ArtifactInfo A, ChatGroup G)>, string, string, IEnumerable<ChatNode>> children)
    {
        var unrecorded = rows.Where(r => r.G.App == "").Select(r => r.G.Account).ToHashSet(StringComparer.Ordinal);
        // a user ID two account folders share would title both alike: those keep their folder number
        var shared = rows.Where(r => r.G.Id != "").GroupBy(r => r.G.Id).Where(g => g.Select(r => r.G.Account).Distinct().Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return rows.GroupBy(r => (r.G.Account, r.G.App)).OrderByDescending(g => Count(g, x => x.Messages)).Select(g =>
        {
            var mine = g.ToList();
            var app = g.Key.App;
            // the app's own user ID when the artifact gives one (Telegram's, beside the number of its account folder)
            var id = mine.Select(r => r.G.Id).Max(StringComparer.Ordinal) is { Length: > 0 } uid && !shared.Contains(uid) ? uid : g.Key.Account;
            var (push, reason) = identity is not null && identity.TryGetValue((g.Key.Account, app), out var known) ? known : ("", "");
            var name = mine.Select(r => r.G.Name).Max(StringComparer.Ordinal) is { Length: > 0 } n ? n : nameOf(g.Key.Account) is { Length: > 0 } o ? o : push;
            // spec 2026-11-06 §4: an account the app's number was not found for says why ("com.whatsapp (number not found: …)")
            var title = (reason != "" ? (name != "" ? name + " · " : "") + Loc.T("{0} (number not found: {1})", id, reason) : ConversationBuilder.AccountTitle(id, name))
                        + (app != "" && (app != mine[0].A.Category || unrecorded.Contains(g.Key.Account)) ? " · " + app : "");
            return new ChatNode(ChatNodeKind.Account, title, Arts(mine), children(mine, g.Key.Account, g.Key.App).ToList(), g.Key.Account, g.Key.App,
                Chats: Count(mine, x => x.Chats), Messages: Count(mine, x => x.Messages));
        });
    }

    /// <summary>One node per other artifact holding rows of this account: its table filtered on its account column. Titled
    /// with the artifact's full name, so it never takes a type node's title.</summary>
    static IEnumerable<ChatNode> Filtered(IReadOnlyList<ArtifactInfo> arts, IReadOnlyDictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>> accounts,
        string account, string app) =>
        arts.Select(a => (A: a, N: accounts[a].Where(x => x.Value == account).Sum(x => x.Count))).Where(x => x.N > 0).Select(x =>
        {
            var col = ConversationBuilder.AccountOf(x.A)!.Sql;
            return new ChatNode(ChatNodeKind.Filtered, x.A.Name, [x.A], [], account, app,
                Filter: account == "" ? new ColumnFilter(col, "empty") : new ColumnFilter(col, "equals", account), Messages: x.N);
        });
}
