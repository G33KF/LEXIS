using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using AleappReader.App.Views;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>Export and import of the analysis state (tags and notes) of the selected device, see Core.AnalysisState.
/// The .lexisstate file is case data: it is written only where the examiner saves it, and never sent anywhere.
/// From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS).</summary>
public partial class MainViewModel
{
    static string AppVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
    static string StateTitle => Loc.T("Analysis state");
    static string StateFilter => Loc.T("LEXIS analysis state") + $" (*{AnalysisState.Extension})|*{AnalysisState.Extension}";

    [RelayCommand(CanExecute = nameof(HasCase))]
    async Task ExportAnalysisState()
    {
        if ((SelectedNode?.Session ?? Session) is not { } s) return;
        var dev = DeviceOf(s)?.Label is { Length: > 0 } l ? l : EvidenceOrigin.ExtractionName(s);
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("Export analysis state"),
            Filter = StateFilter,
            FileName = SafeName($"{dev}_{DateTime.Now:yyyyMMdd-HHmm}") + AnalysisState.Extension,
        };
        if (dlg.ShowDialog() != true) return;
        var defs = Settings.Current.Tags.Select(t => new TagDefinition(t,
            (TagColorConverter.Of(t) as SolidColorBrush)?.Color is { } c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null)).ToList();
        Busy = true;
        Status = Loc.T("Exporting the analysis state (hashing)…");
        try
        {
            var state = await Task.Run(() => AnalysisState.Export(s, defs, AppVersion));
            await Task.Run(() => AnalysisState.Save(state, dlg.FileName));
            var files = state.Items.Count(i => i.Kind == "file");
            var unhashed = state.Items.Count(i => i.Kind == "file" && i.File!.Sha256 is null);
            var items = Loc.T("{0:N0} records, {1:N0} files", state.Items.Count - files, files);
            ExportLog.Add(Loc.T("Analysis state (.lexisstate)"), dlg.FileName, items, s);
            Status = Loc.T("Analysis state exported: {0}", items);
            MessageBox.Show(Loc.T("Exported {0} tagged to\n{1}", items, dlg.FileName) +
                (unhashed > 0 ? "\n\n" + Loc.T("{0:N0} files cannot be read now: they will be matched by path and size only.", unhashed) : "") +
                "\n\n" + Loc.T("The file holds tags, notes, metadata and hashes (no evidence content), but it is case data all the same: keep it as such."),
                StateTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Loc.T("Export failed.");
            MessageBox.Show(e.Message, StateTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Busy = false; }
    }

    [RelayCommand(CanExecute = nameof(HasCase))]
    async Task ImportAnalysisState()
    {
        if ((SelectedNode?.Session ?? Session) is not { } s) return;
        var dlg = new OpenFileDialog { Title = Loc.T("Import analysis state"), Filter = StateFilter };
        if (dlg.ShowDialog() != true) return;
        AnalysisStateFile state;
        try { state = AnalysisState.Load(dlg.FileName); }
        catch (Exception e) when (e is AnalysisStateException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(e.Message, StateTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Busy = true;
        Status = Loc.T("Matching the tagged items to this parsing (hashing)…");
        ImportPlan plan;
        try { plan = await Task.Run(() => AnalysisState.Plan(s, state)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Loc.T("Import failed.");
            MessageBox.Show(e.Message, StateTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally { Busy = false; }

        var head = Loc.T("State of LEXIS {0}, {1:yyyy-MM-dd HH:mm} ({2}).", state.AppVersion, state.ExportedUtc.ToLocalTime(), state.Case.ParsedBy) + "\n" +
                   Loc.T("The import adds tags and notes: it never deletes or replaces the tags already there.") + "\n\n";
        var preview = new AnalysisStateWindow(Loc.T("Import analysis state"), head + plan.Summary(), true, () => SaveReport(plan));
        if (preview.ShowDialog() != true || preview.Result != AnalysisStateWindow.Choice.Import) { Status = Loc.T("Import cancelled."); return; }

        try { await Task.Run(() => AnalysisState.Apply(s, plan)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            MessageBox.Show(e.Message, StateTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // Tags of the state the settings do not list yet are added, so menus and shortcuts offer them.
        var added = state.TagDefinitions.Select(d => d.Name).Where(n => n != "" && !Settings.Current.Tags.Contains(n)).Distinct().ToList();
        if (added.Count > 0) { Settings.Current.Tags.AddRange(added); Settings.Current.Save(); }
        ExportLog.Add(Loc.T("Analysis state imported"), dlg.FileName,
            $"{plan.ByHash} hash, {plan.BySecondary} secondary, {plan.ByPath} path, {plan.Ambiguous} ambiguous, {plan.NotFound} not found", s);
        RefreshTagCount();
        foreach (var tab in Tabs) if (tab.Content is TaggedViewModel tv) tv.Refresh();
        // Open views of the records just tagged: the same refresh a tag set from a menu gives, one call per tag.
        foreach (var table in plan.Matches.SelectMany(m => m.Targets).Select(x => x.Table)
                     .Where(x => !x.StartsWith(TagStore.FilePrefix, StringComparison.Ordinal)).Distinct())
        {
            if (s.Manifest.Artifacts.FirstOrDefault(a => a.TableName == table) is not { } art) continue;
            foreach (var g in s.Tags.ForTable(table).Values.GroupBy(e => e.Tag))
                OnTagChanged(art, g.Select(e => e.RowId).ToList(), g.Key == "" ? null : g.Key);
        }
        Status = Loc.T("Analysis state imported: {0:N0} tags written, {1:N0} not found.", plan.Tagged, plan.NotFound);
        new AnalysisStateWindow(Loc.T("Import analysis state"), plan.ToText(), false, () => SaveReport(plan)).ShowDialog();
    }

    /// <summary>The import report for the case file: CSV (one line per item) or text (summary and lists).</summary>
    static void SaveReport(ImportPlan plan)
    {
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("Save the import report"),
            Filter = "CSV (*.csv)|*.csv|" + Loc.T("Text") + " (*.txt)|*.txt",
            FileName = $"lexis-state-import_{DateTime.Now:yyyyMMdd-HHmm}.csv",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var csv = dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(dlg.FileName, csv ? plan.ToCsv() : plan.ToText(), new System.Text.UTF8Encoding(true));
            ExportLog.Add(Loc.T("Analysis state import report"), dlg.FileName, $"{plan.Matches.Count} items");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(e.Message, StateTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
