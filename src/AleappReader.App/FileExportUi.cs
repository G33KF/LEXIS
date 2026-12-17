using System.IO;
using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App;

/// <summary>"Export with report…" of the gallery, Extraction Files and Tagged: asks what goes in and where (a new
/// subfolder, never beside the evidence), writes the files with their report (<see cref="FileExport"/>) and logs it.</summary>
static class FileExportUi
{
    public static async Task Run(MainViewModel main, CaseSession s, string what, int count, Func<Task<List<MediaRef>>> files)
    {
        if (count == 0) { main.Status = Core.Loc.T("Nothing to export"); return; }
        if (Ask(count) is not { } o) return;
        var folder = new OpenFolderDialog { Title = Core.Loc.T("Folder for the exported files (a new subfolder is created)") };
        if (folder.ShowDialog() != true) return;
        if (DetailsViewModel.Inside(folder.FolderName, EvidenceOrigin.InputPath(s)) || DetailsViewModel.Inside(folder.FolderName, s.RootDir))
        {
            main.Status = Core.Loc.T("Choose a folder outside the extraction and the case: nothing is written beside the evidence");
            return;
        }
        var dir = Path.Combine(folder.FolderName, HtmlReportExporter.SafeName(what) + $" {DateTime.Now:yyyy-MM-dd HHmmss}");
        main.Status = Core.Loc.T("Exporting the files…");
        try
        {
            var media = await files();
            var progress = new Progress<int>(n => main.Status = Core.Loc.T("Exporting the files… {0:N0} of {1:N0}", n, media.Count));
            var r = await Task.Run(() => FileExport.Write(dir, s, media, o, progress));
            ExportLog.Add($"{what}: files with report", dir, $"{r.Copied:N0} files" + (r.Missing.Count > 0 ? $", {r.Missing.Count:N0} not exported" : "") +
                          (r.Zip is null ? "" : $"; zip SHA-256 {r.ZipSha256}"), s);
            main.Status = Core.Loc.T("Exported {0:N0} file(s), each verified by SHA-256, with their report, to {1}", r.Copied, dir) +
                          (r.Missing.Count > 0 ? " — " + Core.Loc.T("{0} not exported (see index.html)", r.Missing.Count) : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            main.Status = Core.Loc.T("Export failed: {0}", e.Message);
        }
    }

    /// <summary>What the report carries besides the copies; null when cancelled.</summary>
    static FileExportOptions? Ask(int count)
    {
        CheckBox Box(string text, bool on) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(0, 0, 0, 6) };
        var analyses = Box(Core.Loc.T("The AI analyses citing each file, with their model and date (nothing is analyzed anew)"), true);
        var records = Box(Core.Loc.T("The records naming each file, with their tags"), true);
        var zip = Box(Core.Loc.T("A zip of the export too, checked against the hashes"), false);
        var ok = new Button { Content = Core.Loc.T("OK"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Core.Loc.T("Cancel"), IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = Core.Loc.T("{0:N0} files: each copied and verified by SHA-256, with index.html (a card per file: preview, path, hashes, times, metadata, tags), SHA256SUMS and items.csv.", count),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        });
        foreach (var b in new[] { analyses, records, zip }) panel.Children.Add(b);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Core.Loc.T("Export with report"), Content = panel, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = Application.Current.MainWindow, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        return w.ShowDialog() == true ? new FileExportOptions(analyses.IsChecked == true, records.IsChecked == true, zip.IsChecked == true) : null;
    }
}
