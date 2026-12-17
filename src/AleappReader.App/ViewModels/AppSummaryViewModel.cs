using AleappReader.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AleappReader.App.ViewModels;

/// <summary>One section of an app's summary: its title, a note on its sources and its values as recorded.</summary>
public sealed record AppSectionView(string Title, string? Note, IReadOnlyList<AppFact> Facts);

/// <summary>An entry under the app in the tree (an Analyzed Data view, a user or technical data artifact) and its folder.</summary>
public sealed record AppEntryLink(string Folder, NodeViewModel Node);

/// <summary>
/// The summary of an app of Data by application (spec 2026-11-03 app summary panel §3): installation, usage, storage and
/// permissions as each source records them, the chats per App value, the records per kind, and the app's entries of the
/// tree, each opened as a click in the tree.
/// </summary>
public partial class AppSummaryViewModel : ObservableObject
{
    readonly MainViewModel _main;

    public AppSummaryViewModel(MainViewModel main, CaseSession s, NodeViewModel node)
    {
        _main = main;
        var app = node.AppEntry!;
        Title = node.Title;
        Id = app.Id;
        Group = (node.AppGroup ?? "") + (app.Apex is { } apex ? " · " + Loc.T("System: APEX module, recorded path {0}", apex.Path)
            : app.System ? " · " + Loc.T("System: classified by LEXIS from the ID prefix") : "");
        Entries = [.. node.Children.SelectMany(g => g.Children.Select(c => new AppEntryLink(g.Title, c)))];
        var counted = s.Manifest.Artifacts.Any(a => a.RecordCount > 0);
        var artifacts = s.Manifest.Artifacts.Where(a => !counted || a.RecordCount > 0).ToList();
        _ = Task.Run(() =>
        {
            using var con = s.OpenDb();
            return AppSummaries.Read(con, app, artifacts, s.Manifest.IsAndroid);
        }).ContinueWith(Show, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public string Title { get; }
    public string Id { get; }
    public string Group { get; }
    public IReadOnlyList<AppEntryLink> Entries { get; }
    [ObservableProperty] private bool loading = true;
    /// <summary>Uninstalled as an uninstall record states it, else the install lists that lack the app, else nothing.</summary>
    [ObservableProperty] private string? status;
    [ObservableProperty] private IReadOnlyList<AppSectionView> sections = [];
    [ObservableProperty] private IReadOnlyList<AppContent> content = [];
    [ObservableProperty] private IReadOnlyList<AppKindCount> kinds = [];

    void Show(Task<AppSummary> t)
    {
        Loading = false;
        if (!t.IsCompletedSuccessfully)
        {
            Status = Loc.T("The summary could not be read: {0}", t.Exception?.InnerException?.Message ?? "");
            return;
        }
        var r = t.Result;
        var gone = r.Facts.Where(f => f.Label == AppSummaries.Uninstalled).ToList();
        Status = gone.Count > 0 ? Loc.T("Uninstalled: {0}", string.Join("; ", gone.Select(f => $"{f.Value} ({f.Source})")))
            : r.NotListed ? Loc.T("Not present in: {0}", string.Join(", ", r.ListsChecked)) : null;
        bool From(AppFact f, string artifact) => f.Source.StartsWith(artifact + " ·", StringComparison.OrdinalIgnoreCase);
        string? Note(AppSection sec, IReadOnlyList<AppFact> facts) => string.Join(" ", new[]
        {
            sec == AppSection.Usage && facts.Any(f => From(f, "Usage Stats"))
                ? Loc.T("Usage Stats: event-log rows are single events of any type; packages and configurations rows are per-interval aggregates repeated across intervals.") : null,
            sec == AppSection.Permissions && facts.Any(f => From(f, "runtimePerms"))
                ? Loc.T("runtimePerms is matched on its Name column and is not under the app's Technical data.") : null,
        }.OfType<string>()) is { Length: > 0 } n ? n : null;
        Sections = [.. Enum.GetValues<AppSection>().Select(sec =>
            {
                var facts = r.Facts.Where(f => f.Section == sec).ToList();
                return new AppSectionView(sec switch
                {
                    AppSection.Installation => Loc.T("Installation"),
                    AppSection.Usage => Loc.T("Usage"),
                    AppSection.Storage => Loc.T("Storage"),
                    _ => Loc.T("Permissions (as recorded, granted and not granted)"),
                }, Note(sec, facts), facts);
            }).Where(v => v.Facts.Count > 0 || v.Note is not null)];
        Content = r.Content;
        Kinds = r.Kinds;
    }

    [RelayCommand]
    void Open(NodeViewModel? n) { if (n is not null) _main.OpenNode(n); }
}
