using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

public sealed record TaggedItem(TagEntry Entry, ArtifactInfo? Artifact)
{
    /// <summary>The path of a tagged file (gallery), else null.</summary>
    public string? FilePath => Entry.TableName.StartsWith(TagStore.FilePrefix, StringComparison.Ordinal) ? Entry.TableName[TagStore.FilePrefix.Length..] : null;
    public string ArtifactName => Artifact?.Name ?? FilePath ?? Entry.TableName;
    public string Record => FilePath is null ? Entry.RowId.ToString() : Core.Loc.T("file");
    public string Created => ValueFormatter.FormatTime(Entry.Created);
}

/// <summary>Every tagged record across the case, exportable as one HTML report.</summary>
public partial class TaggedViewModel : ObservableObject, IRefreshable
{
    readonly MainViewModel _main;
    readonly CaseSession _s;

    public ObservableCollection<TaggedItem> Items { get; } = [];
    [ObservableProperty] private TaggedItem? selected;

    public TaggedViewModel(MainViewModel main, CaseSession s)
    {
        _main = main;
        _s = s;
        Refresh();
    }

    public void Refresh()
    {
        var byTable = _s.Manifest.Artifacts.ToDictionary(a => a.TableName);
        Items.Clear();
        foreach (var t in _s.Tags.All()) Items.Add(new TaggedItem(t, byTable.GetValueOrDefault(t.TableName)));
    }

    partial void OnSelectedChanged(TaggedItem? value)
    {
        if (value?.Artifact is { } a) _main.Details.ShowRecord(_s, a, value.Entry.RowId);
    }

    public IReadOnlyList<string> TagChoices => Settings.Current.Tags;

    /// <summary>A record opens in its artifact, a file in Extraction Files, its folder open and the file selected (its viewer,
    /// verified copy and hashes are there).</summary>
    [RelayCommand]
    void GoTo(TaggedItem? item)
    {
        if ((item ?? Selected) is not { } i) return;
        if (i.FilePath is { } p) _main.ShowInFiles(p, _s);
        else if (i.Artifact is { } a) _main.NavigateTo(a, null, i.Entry.RowId);
    }

    // Change and remove the tag of the rows selected (Ctrl or Shift+click), else of the current one. Idea from Alessio
    // Ferrara's fork (github.com/Medvjed80/LEXIS).
    [RelayCommand]
    void Retag(object? parameter)
    {
        if (parameter is not object[] { Length: 2 } p) return;
        Apply((p[1] as System.Collections.IList)?.OfType<TaggedItem>().ToList(), p[0] as string);
    }

    [RelayCommand]
    void Untag(System.Collections.IList? rows) => Apply(rows?.OfType<TaggedItem>().ToList(), null);

    void Apply(List<TaggedItem>? rows, string? tag)
    {
        if (rows is not { Count: > 0 }) rows = Selected is { } one ? [one] : [];
        if (rows.Count == 0 || tag is null && !MainViewModel.DropNotes(rows.Count(r => r.Entry.Note != ""))) return;
        foreach (var g in rows.GroupBy(r => r.Entry.TableName)) // a file's key is its own table, row 0; notes are kept
        {
            var ids = g.Select(r => r.Entry.RowId).Distinct().ToList();
            _s.Tags.SetMany(g.Key, ids, tag);
            if (g.First().Artifact is { } a) _main.OnTagChanged(a, ids, tag);
        }
        _main.RefreshTagCount();
        Refresh();
        _main.Status = tag is null ? Core.Loc.T("Tag removed from {0:N0} items", rows.Count) : Core.Loc.T("{0:N0} items tagged as \"{1}\"", rows.Count, tag);
    }

    [RelayCommand]
    async Task ExportHtml()
    {
        var dlg = new SaveFileDialog { Filter = Core.Loc.T("HTML report") + " (*.html)|*.html|JSON (*.json)|*.json", FileName = "Tagged items.html" };
        if (dlg.ShowDialog() != true) return;
        var items = Items.ToList();
        var tr = await Task.Run(() => ExportTranslation.ByTable(_s));
        var include = ArtifactViewModel.IncludeTranslations(items.Count(i => i.Artifact is { } a && tr.GetValueOrDefault(a.TableName)?.ContainsKey(i.Entry.RowId) == true));
        await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            var sections = items.Where(i => i.Artifact is not null).GroupBy(i => i.Artifact!).Select(g =>
            {
                var page = ArtifactQuery.Query(con, g.Key, new PageRequest(0, int.MaxValue, RowIds: g.Select(i => i.Entry.RowId).ToList()));
                return new ExportSection(g.Key.Name, page.Columns, page.Rows, _s.Tags.ForTable(g.Key.TableName), g.Key, "Tagged rows",
                                         include == true ? tr.GetValueOrDefault(g.Key.TableName) ?? [] : null,
                                         ExportAddress.For(_s, g.Key.TableName) is { Count: > 0 } ad ? ad : null);
            }).ToList();
            var files = items.Where(i => i.FilePath is not null).Select((i, n) => new RecordRow(n, [i.FilePath, i.Entry.Tag, i.Entry.Note, i.Created])).ToList();
            if (files.Count > 0)
                sections.Add(new ExportSection("Tagged files", [new("path", "File", null), new("tag", "Tag", null), new("note", "Note", null), new("created", "Tagged at", null)], files));
            if (System.IO.Path.GetExtension(dlg.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase)) JsonExporter.Write(dlg.FileName, sections);
            else HtmlReportExporter.Write(dlg.FileName, _s, sections, "Tagged items", include);
        });
        _main.Status = Core.Loc.T("Exported {0}", dlg.FileName);
        ExportLog.Add("Tagged items", dlg.FileName, $"{Items.Count:N0} items", _s);
    }

    /// <summary>The tagged files, copied and verified, with their report (index.html, SHA256SUMS, items.csv).</summary>
    [RelayCommand]
    Task ExportFiles()
    {
        var keys = Items.Select(i => i.FilePath).OfType<string>().Select(TagStore.FileKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return FileExportUi.Run(_main, _s, "Tagged files", keys.Count, () => Task.Run(() => FileExport.OfPaths(_s, keys)));
    }
}
