using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>The chat list of one or more artifacts that declare data_views.conversation (an app's chat artifacts, from the
/// Chats tree), optionally one local account's and App value's only, with a chat type preset. Each chat carries its own
/// artifact and columns. Double-click opens a chat in its own tab.</summary>
public partial class ConversationViewModel : ObservableObject, IColumnFilters
{
    /// <summary>The chat list's columns that take a condition from their header (Sql = the column's SortMemberPath).</summary>
    public IReadOnlyList<ColumnInfo> ListColumns { get; } =
    [
        new("Label", Core.Loc.T("Chat"), null), new("Type", Core.Loc.T("Type"), null), new("Key", Core.Loc.T("Chat ID"), null), new("ParticipantNames", Core.Loc.T("Participants"), null),
        new("MessageCount", Core.Loc.T("Messages"), "number"), new("AttachmentCount", Core.Loc.T("Attachments"), "number"), new("StatusText", Core.Loc.T("Status"), null),
        new("RecoveredCount", Core.Loc.T("Recovered"), "number"), new("FirstTime", Core.Loc.T("First message"), "datetime"),
        new("LastTime", Core.Loc.T("Last message"), "datetime"), new("Preview", Core.Loc.T("Last text"), null), new("Owner", Core.Loc.T("Account"), null),
    ];
    const string AllAccounts = /*choice*/"All accounts";
    public static IReadOnlyList<string> TypeChoices { get; } = [Core.Loc.T("All chats"), /*choice*/"Private", /*choice*/"Group", /*choice*/"Channel", /*choice*/"Status"];
    public const string DeletedOrRecovered = /*choice*/"Deleted, recovered or not active", NotAssociated = /*choice*/"Not associated with a chat";
    /// <summary>All chats (never the bucket of keyless recovered records), the chats whose status is not Live, or that bucket alone.</summary>
    public static IReadOnlyList<string> StatusChoices { get; } = [Core.Loc.T("All chats"), DeletedOrRecovered, NotAssociated];
    readonly List<ColumnFilter> _columnFilters = [];

    const int MaxMessages = 50000; // ponytail: whole-artifact load, per artifact; page by conversation if a case exceeds this
    readonly MainViewModel _main;
    readonly CaseSession _s;
    readonly IReadOnlyList<ArtifactInfo> _arts;
    readonly string? _account;
    readonly string? _app;
    readonly Func<string, bool>? _mine;
    List<ConversationItem> _all = [];
    /// <summary>The artifacts of which the list holds only the first MaxMessages messages.</summary>
    readonly HashSet<ArtifactInfo> _truncated = new();

    public ObservableCollection<ConversationItem> Conversations { get; } = [];
    public CaseSession Session => _s;
    public string Title => _arts.Count == 1 ? _arts[0].Name : _arts[0].Category;
    public string Subtitle { get; }
    [ObservableProperty] private ConversationItem? selected;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string info = Core.Loc.T("Loading…");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasColumnFilters))] private int columnFilterCount;
    public bool HasColumnFilters => ColumnFilterCount > 0;
    public string CountText => Conversations.Count == _all.Count ? "" : Core.Loc.T("{0:N0} of {1:N0} chats shown", Conversations.Count, _all.Count);
    /// <summary>The local accounts (SIM, number, backup…) the chats belong to, when the list is not already one account's:
    /// the list splits by them as the Chats tree does.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasAccounts))] private IReadOnlyList<string> accountChoices = [];
    [ObservableProperty] private string accountChoice = AllAccounts;
    public bool HasAccounts => AccountChoices.Count > 0;
    [ObservableProperty] private string typeChoice = TypeChoices[0];
    [ObservableProperty] private string statusChoice = StatusChoices[0];
    /// <summary>Some chat names the user's side (the local account or the sender of the sent messages).</summary>
    [ObservableProperty] private bool hasOwner;

    public ConversationViewModel(MainViewModel main, CaseSession s, ArtifactInfo a) : this(main, s, [a]) { }

    /// <summary>The chats of <paramref name="arts"/>; with <paramref name="account"/> and <paramref name="app"/> only that local
    /// account's and App value's, with <paramref name="type"/> (Private, Group, Channel, Status) preset in the Type picker;
    /// with <paramref name="mine"/> only the chats whose App and account values one app keeps (AppCatalog.Mine).</summary>
    public ConversationViewModel(MainViewModel main, CaseSession s, IReadOnlyList<ArtifactInfo> arts, string? account = null, string? app = null,
        string? type = null, string? accountLabel = null, string? status = null, Func<string, bool>? mine = null)
    {
        _main = main;
        _s = s;
        _arts = arts;
        _account = account;
        _app = app;
        _mine = mine;
        var category = arts[0].Category;
        Subtitle = account is null ? $"{category} · " + Core.Loc.T("all accounts") : $"{category} · " + Core.Loc.T("account {0}", accountLabel ?? account);
        if (type is not null) TypeChoice = type;
        if (status is not null) StatusChoice = status;
        // a read that fails says so: the view does not stay on "Loading…"
        _ = LoadAsync().ContinueWith(t => Info = Core.Loc.T("Could not read the chats: {0}", t.Exception!.GetBaseException().Message),
                                     CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.FromCurrentSynchronizationContext());
    }

    async Task LoadAsync()
    {
        var sets = await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            var built = _arts.Select(a => (A: a, Set: ConversationBuilder.Build(con, _s, a, MaxMessages, account: _account, app: _app))).ToList();
            ConversationBuilder.SetPhotos(con, _s, built.SelectMany(x => x.Set.Conversations)); // ponytail: before the list shows; load after if it gets slow
            return built;
        });
        _all = [.. sets.SelectMany(x => x.Set.Conversations).Where(c => _mine is null || _mine(c.App) && _mine(c.Account)).OrderByDescending(c => c.LastTime)];
        foreach (var x in sets.Where(x => x.Set.Truncated)) _truncated.Add(x.A);
        if (_account is null && _all.Any(c => c.Account != ""))
            AccountChoices = [AllAccounts, .. _all.Select(c => c.AccountDisplay).Distinct().Order(StringComparer.OrdinalIgnoreCase)];
        HasOwner = _all.Any(c => c.Owner != "");
        var chats = _all.Where(c => !c.Unassociated).ToList();
        var (deleted, recovered, edited) = (chats.Count(c => c.Status == ChatStatus.Deleted), _all.Sum(c => c.RecoveredCount), _all.Sum(c => c.EditedCount));
        Info = Core.Loc.T("{0:N0} chats", chats.Count) + " · " + Core.Loc.T("{0:N0} messages", chats.Sum(c => c.MessageCount)) + (_truncated.Count > 0 ? " " + Core.Loc.T("(first {0:N0})", MaxMessages) : "") +
               (deleted > 0 ? " · " + Core.Loc.T("{0:N0} deleted chats", deleted) : "") + (recovered > 0 ? " · " + Core.Loc.T("{0:N0} recovered messages", recovered) : "") +
               (edited > 0 ? " · " + Core.Loc.T("{0:N0} edited messages", edited) : "") + " — " + Core.Loc.T("double-click a chat to open it");
        ApplyFilter();
    }

    partial void OnFilterChanged(string value) => ApplyFilter();
    partial void OnAccountChoiceChanged(string value) => ApplyFilter();
    partial void OnTypeChoiceChanged(string value) => ApplyFilter();
    partial void OnStatusChoiceChanged(string value) => ApplyFilter();

    bool StatusMatches(ConversationItem c) => StatusChoice switch
    {
        DeletedOrRecovered => c.Status != ChatStatus.Live,
        NotAssociated => c.Unassociated,
        _ => !c.Unassociated,
    };

    static bool Matches(ConversationItem c, string filter) => filter == "" || c.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                                              c.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                                                              c.Messages.Any(m => m.Text.Contains(filter, StringComparison.OrdinalIgnoreCase));

    static string ValueOf(ConversationItem c, string sql) => sql switch
    {
        "Label" => c.Label, "Key" => c.Key, "ParticipantNames" => c.ParticipantNames,
        "AttachmentCount" => c.AttachmentCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "MessageCount" => c.MessageCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "RecoveredCount" => c.RecoveredCount.ToString(System.Globalization.CultureInfo.InvariantCulture), "StatusText" => c.StatusText,
        "FirstTime" => c.FirstTime, "LastTime" => c.LastTime, "Preview" => c.Preview, "Owner" => c.Owner, "Type" => c.Type, _ => "",
    };

    void ApplyFilter()
    {
        Conversations.Clear();
        foreach (var c in _all.Where(c => Matches(c, Filter) && (AccountChoice is null or AllAccounts || c.AccountDisplay == AccountChoice) && (TypeChoice == TypeChoices[0] || c.Type == TypeChoice) && StatusMatches(c) && _columnFilters.All(f => f.Matches(ValueOf(c, f.Sql), f.Sql.EndsWith("Time")))))
            Conversations.Add(c);
        OnPropertyChanged(nameof(CountText));
    }

    public ColumnFilter? FilterOf(string sqlColumn) => _columnFilters.FirstOrDefault(f => f.Sql == sqlColumn);

    public void SetColumnFilter(string sqlColumn, ColumnFilter? f)
    {
        _columnFilters.RemoveAll(x => x.Sql == sqlColumn);
        if (f is not null) _columnFilters.Add(f);
        ColumnFilterCount = _columnFilters.Count;
        ApplyFilter();
    }

    /// <summary>"Participants between 3 and 10", in words for the export's selection line.</summary>
    string Describe(ColumnFilter f)
    {
        var col = ListColumns.First(c => c.Sql == f.Sql);
        string V(string? v) => col.IsDateTime && long.TryParse(v, out var e) ? ValueFormatter.ShowTime(DateTimeOffset.FromUnixTimeSeconds(e)) : v ?? "";
        return f.Op switch
        {
            "between" => $"{col.Display} between {(f.Value is null ? "…" : V(f.Value))} and {(f.Value2 is null ? "…" : V(f.Value2))}",
            "empty" or "notempty" => $"{col.Display} {(f.Op == "empty" ? "is empty" : "is not empty")}",
            "anyof" => $"{col.Display} is one of {(f.Value ?? "").Replace("\n", ", ")}",
            _ => $"{col.Display} {f.Op switch { "notcontains" => "does not contain", "equals" => "is", _ => "contains" }} {f.Value}",
        };
    }

    [RelayCommand]
    void ClearColumnFilters()
    {
        _columnFilters.Clear();
        ColumnFilterCount = 0;
        ApplyFilter();
    }

    partial void OnSelectedChanged(ConversationItem? value)
    {
        if (value is null) return;
        var sent = value.Messages.Count(m => m.IsSent && !m.IsVersion);
        _main.Details.ShowFields(value.Label, Core.Loc.T("{0} chat", value.Artifact!.Category), [
            new(Core.Loc.T("Conversation ID"), value.Key),
            new(Core.Loc.T("Type"), value.Type),
            new(Core.Loc.T("Local account"), value.Participants.FirstOrDefault(p => p.IsOwner)?.Display ?? ""),
            new(Core.Loc.T("Participants"), string.Join("\n", value.Participants.Select(p => $"{p.Display} — {Core.Loc.T("{0:N0} messages", p.Messages)}{(p.IsOwner ? " " + Core.Loc.T("(local account)") : "")}"))),
            // no direction column: nothing is known to be sent or received
            new(Core.Loc.T("Messages"), value.Artifact!.Conversation?.Direction is null
                ? Core.Loc.T("{0:N0} (direction not recorded) · {1:N0} media", value.MessageCount, value.Messages.Sum(m => m.Media.Count))
                : Core.Loc.T("{0:N0} ({1:N0} sent, {2:N0} received) · {3:N0} media", value.MessageCount, sent, value.MessageCount - sent, value.Messages.Sum(m => m.Media.Count))),
            new(Core.Loc.T("Status"), value.StatusText),
            new(Core.Loc.T("Recovered messages"), string.Join(" · ", value.Messages.Where(m => m.IsRecovered).GroupBy(m => m.RecoveredLabel).Select(g => $"{g.Key}: {g.Count():N0}"))),
            new(Core.Loc.T("Edited messages"), value.EditedCount > 0 ? value.EditedCount.ToString("N0") : ""),
            new(Core.Loc.T("First message"), value.FirstTime),
            new(Core.Loc.T("Last message"), value.LastTime),
            new(Core.Loc.T("Source file(s) on the device"), EvidenceOrigin.Join(EvidenceOrigin.Sources(value.Artifact!))),
        ], Summaries(value));
        _main.Details.ShowAvatar(value.Label, value.Photo);   // the chat's picture or initials, as in the list
        _ = ShowPicturesAsync(value, _main.Details.Shown);
    }

    /// <summary>The profile pictures of the chat itself and of its participants, as the chat list finds them: the
    /// "… Profile Photos" record of the identifier and App value (named with its artifact, row, JID, App and file), else the
    /// picture of the contact record the identifier matches; added to the details once found.</summary>
    async Task ShowPicturesAsync(ConversationItem c, int shown)
    {
        List<(string Line, MediaRef Pic)> found;
        try
        {
            found = await Task.Run(() =>
            {
                using var con = _s.OpenDb();
                var photos = new ProfilePhotos(con, _s, c.Artifact!.Category);
                var dir = new ContactDirectory(con, _s, c.Artifact!); // ponytail: rebuilt per chat clicked; keep one if contact tables get big
                var ids = c.Participants.Where(p => p.LookupId is not null).Select(p => (Who: p.Display, Id: p.LookupId!)).ToList();
                if (!ids.Any(p => p.Id == c.Key)) ids.Insert(0, (Core.Loc.T("The chat itself"), c.Key));
                var list = new List<(string, MediaRef)>();
                foreach (var (who, id) in ids)
                    if (photos.Find(c.App, id) is { } ph)
                        list.Add(($"{who} — {ph.Artifact.Name} · " + Core.Loc.T("row {0}", ph.RowId) + $" · JID {ph.Jid}" + (ph.App != "" ? $" · App {ph.App}" : "") +
                                  " · " + (ph.Picture.SourcePath ?? ph.Picture.FileName), ph.Picture));
                    else if (dir.Find(id)?.Picture is { } pic)
                        list.Add(($"{who} — " + Core.Loc.T("contact record") + $" · {pic.FileName}", pic));
                return list;
            });
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return; } // tables unreadable: no pictures
        if (found.Count == 0 || _main.Details.Shown != shown) return; // the details moved on
        var at = _main.Details.Fields.TakeWhile(f => !(f.Header && f.Name == "AI")).Count();
        _main.Details.Fields.Insert(at, new Field(Core.Loc.T("Profile pictures"), string.Join("\n", found.Select(f => f.Line))));
        foreach (var f in found) _main.Details.Media.Add(f.Pic);
    }

    /// <summary>The summaries made of this chat, newest first, each with the messages it covers.</summary>
    List<AiNote> Summaries(ConversationItem c)
    {
        var tag = ChatViewModel.ScopeTag(c, c.Artifact!);
        try
        {
            return [.. AiStore.For(_s).Results("Summary").Select(r => (r, i: r.Scope.IndexOf(tag, StringComparison.Ordinal))).Where(x => x.i >= 0)
                .Select(x => (x.r, Span: string.Join(" · ", new[] { x.r.Scope[..x.i].Trim(), x.r.Scope[(x.i + tag.Length)..].Trim(' ', '·') }.Where(p => p != "")))) // "120 messages · 1/3 – 5/3"
                .Select(x => new AiNote(Core.Loc.T("Summary") + $" · {x.Span}", x.r.Output, x.r.Label))];
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return []; } // AI base unreadable: no summaries shown
    }

    [RelayCommand]
    void OpenChat(ConversationItem? c)
    {
        c ??= Selected;
        // from the "Deleted, recovered or not active" list the chat opens on its recovered messages
        if (c is not null) _main.OpenChat(new ChatViewModel(_main, _s, c.Artifact!, c, c.Columns, _truncated.Contains(c.Artifact!),
            kind: StatusChoice == DeletedOrRecovered ? ChatViewModel.KindRecovered : null));
    }

    /// <summary>A view holds at most MaxMessages per artifact; an export must carry whole chats, so the chats of a truncated
    /// artifact are re-read in full (matched by artifact, account, App value and chat ID), in the order shown.</summary>
    public static async Task<IReadOnlyList<ConversationItem>> Complete(MainViewModel main, CaseSession s, IReadOnlyCollection<ArtifactInfo> truncated,
        IReadOnlyList<ConversationItem> shown)
    {
        var redo = shown.Select(c => c.Artifact!).Where(truncated.Contains).Distinct().ToList();
        if (redo.Count == 0) return shown;
        main.Status = Core.Loc.T("Reading the complete conversations…");
        var full = await Task.Run(() =>
        {
            using var con = s.OpenDb();
            return redo.SelectMany(a => ConversationBuilder.Build(con, s, a, int.MaxValue).Conversations)
                .ToDictionary(c => (Artifact: c.Artifact!, c.Account, c.App, c.Key, c.Unassociated));
        });
        return shown.Select(c => full.GetValueOrDefault((c.Artifact!, c.Account, c.App, c.Key, c.Unassociated)) ?? c).ToList();
    }

    /// <summary>The whole chat for the AI (read in full when the list holds only part of it): every message, its media, the chat's data.</summary>
    public async Task<AiScope> WholeChat(ConversationItem c)
    {
        var full = (await Complete(_main, _s, _truncated, [c])).FirstOrDefault() ?? c;
        return ChatViewModel.ScopeOf(full, c.Artifact!, full.Messages, "");
    }

    [RelayCommand]
    async Task ExportChat()
    {
        if (Selected is not { } sel) return;
        _main.Status = await ExportChats(_s, await Complete(_main, _s, _truncated, [sel]), null) ?? Core.Loc.T("Export cancelled");
    }

    [RelayCommand]
    async Task ExportShown()
    {
        var filters = string.Join("; ", new[] { Filter == "" ? "" : $"text {Filter}", TypeChoice == TypeChoices[0] ? "" : $"{TypeChoice.ToLowerInvariant()} chats",
            AccountChoice is null || AccountChoice == AllAccounts ? "" : $"account {AccountChoice}", StatusChoice == StatusChoices[0] ? "" : StatusChoice }.Concat(_columnFilters.Select(Describe)).Where(x => x != ""));
        var chats = await Complete(_main, _s, _truncated, Conversations.ToList());
        _main.Status = await ExportChats(_s, chats, filters == "" ? null : $"Chat list filter: {filters} (all messages of each listed chat)")
                       ?? Core.Loc.T("Export cancelled");
    }

    /// <summary>One chat: a Save dialog. Several: a new subfolder of the chosen folder, one HTML page per chat, and one more
    /// numbered subfolder per artifact when they come from several. One options dialog for all. Returns the status line, or null if cancelled.</summary>
    public static async Task<string?> ExportChats(CaseSession s, IReadOnlyList<ConversationItem> chats, string? selection)
    {
        if (chats.Count == 0 || Views.ChatExportWindow.Ask(chats[0].Artifact!, chats.Count) is not { } o) return null;
        var byArtifact = chats.GroupBy(c => c.Artifact!).ToList();
        var translated = await Task.Run(() => byArtifact.Sum(g =>
        {
            var tr = ExportTranslation.For(s, g.Key.TableName);
            return g.Sum(c => c.Messages.Count(m => tr.ContainsKey(m.RowId)));
        }));
        o = o with { Translations = ArtifactViewModel.IncludeTranslations(translated) };
        if (chats.Count == 1)
        {
            var a = chats[0].Artifact!;
            var save = new SaveFileDialog { Filter = Core.Loc.T("HTML chat report") + " (*.html)|*.html", FileName = ChatHtmlExporter.FileName(chats[0].Label) + ".html" };
            if (save.ShowDialog() != true) return null;
            await Task.Run(() => ChatHtmlExporter.Write(save.FileName, s, a, chats[0], selection, o));
            ExportLog.Add($"{a.Name}: chat {chats[0].Label} (HTML)", save.FileName, selection ?? "the whole chat", s);
            return Core.Loc.T("Exported chat to {0}", save.FileName);
        }
        var folder = new OpenFolderDialog { Title = Core.Loc.T("Folder for {0:N0} chat reports (a new subfolder is created)", chats.Count) };
        if (folder.ShowDialog() != true) return null;
        var name = byArtifact.Count == 1 ? byArtifact[0].Key.Name : byArtifact[0].Key.Category;
        var dir = System.IO.Path.Combine(folder.FolderName, HtmlReportExporter.SafeName(name) + $" chats {DateTime.Now:yyyy-MM-dd HHmmss}");
        System.IO.Directory.CreateDirectory(dir);
        var (written, failed) = (new List<string>(), new List<string>());
        for (var i = 0; i < byArtifact.Count; i++)
        {
            var g = byArtifact[i];
            // numbered: two artifacts whose names read alike once made safe, or differ only in case, never share a folder
            var into = byArtifact.Count == 1 ? dir : System.IO.Path.Combine(dir, $"{i + 1:D2} {HtmlReportExporter.SafeName(g.Key.Name)}");
            System.IO.Directory.CreateDirectory(into);
            var (w, f) = await Task.Run(() => ChatHtmlExporter.WriteEach(into, s, g.Key, g.ToList(), selection, o));
            ExportLog.Add($"{g.Key.Name}: chats (HTML)", into, $"{w.Count:N0} chats" + (f.Count > 0 ? $", {f.Count} failed" : ""), s);
            written.AddRange(w);
            failed.AddRange(f);
        }
        return Core.Loc.T("Exported {0:N0} chats to {1}", written.Count, dir) + (failed.Count > 0 ? " — " + Core.Loc.T("{0} failed: {1}", failed.Count, string.Join("; ", failed)) : "");
    }
}
