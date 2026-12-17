using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>The emails of one or more mail tables (an app's, or every app's from the E-mail node), newest first, as a mail
/// list: the selected email opens in the details (headers, then the body, the HTML one rendered without scripts or network).</summary>
public partial class EmailViewModel : ObservableObject
{
    const int MaxEmails = 50000; // ponytail: whole-table load, per table; page if a case exceeds this
    const string AllFolders = /*choice*/"All folders";
    readonly MainViewModel _main;
    readonly CaseSession _s;
    readonly IReadOnlyList<ArtifactInfo> _arts;
    readonly string? _account;
    List<EmailItem> _all = [];

    public ObservableCollection<EmailItem> Items { get; } = [];
    public string Title { get; }
    public string Subtitle { get; }
    /// <summary>The list spans several tables: the Source column names each email's.</summary>
    public bool HasSources => _arts.Count > 1;
    [ObservableProperty] private EmailItem? selected;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string info = Core.Loc.T("Loading…");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFolders))] private IReadOnlyList<string> folderChoices = [];
    [ObservableProperty] private string folderChoice = AllFolders;
    public bool HasFolders => FolderChoices.Count > 2;
    public string CountText => Items.Count == _all.Count ? "" : Core.Loc.T("{0:N0} of {1:N0} shown", Items.Count, _all.Count);

    /// <param name="account">only this account's emails (the value of the tables' Account column; "" for none recorded)</param>
    public EmailViewModel(MainViewModel main, CaseSession s, IReadOnlyList<ArtifactInfo> arts, string? account = null)
    {
        (_main, _s, _arts, _account) = (main, s, arts, account);
        var apps = arts.Select(a => a.Category).Distinct().ToList();
        Title = account is { Length: > 0 } ? account : apps.Count == 1 ? apps[0] : Core.Loc.T("E-mail");
        Subtitle = (account is { Length: > 0 } && apps.Count == 1 ? apps[0] + " · " : "") + string.Join(" · ", arts.Select(a => a.Name));
        // a read that fails says so: the view does not stay on "Loading…"
        _ = LoadAsync().ContinueWith(t => Info = Core.Loc.T("Could not read the e-mails: {0}", t.Exception!.GetBaseException().Message),
                                     CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.FromCurrentSynchronizationContext());
    }

    async Task LoadAsync()
    {
        var (items, cut) = await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            return Emails.Load(con, _arts, MaxEmails);
        });
        _all = _account is null ? items : items.Where(e => e.Account == _account).ToList(); // ponytail: filters after the per-table cap
        FolderChoices = [AllFolders, .. _all.Select(e => e.Folder).Where(f => f != "").Distinct().Order(StringComparer.OrdinalIgnoreCase)];
        Info = Core.Loc.T("{0:N0} e-mails", _all.Count) + (cut.Count > 0 ? " " + Core.Loc.T("(first {0:N0})", MaxEmails) : "");
        ApplyFilter();
    }

    partial void OnFilterChanged(string value) => ApplyFilter();
    partial void OnFolderChoiceChanged(string value) => ApplyFilter();

    void ApplyFilter()
    {
        var q = SearchQuery.Parse(Filter);
        Items.Clear();
        foreach (var e in _all.Where(e => (FolderChoice is null or AllFolders || e.Folder == FolderChoice) && (q.IsEmpty || q.Matches(e.Cells))))
            Items.Add(e);
        OnPropertyChanged(nameof(CountText));
    }

    partial void OnSelectedChanged(EmailItem? value)
    {
        if (value is not null) _main.Details.ShowRecord(_s, value.Artifact, value.RowId);
    }
}
