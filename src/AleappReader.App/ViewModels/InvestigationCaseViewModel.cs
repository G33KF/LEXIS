using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

public partial class DeviceRow : ObservableObject
{
    [ObservableProperty] private string path = "";
    [ObservableProperty] private string label = "";
    [ObservableProperty] private string color = LexisCase.Palette[0];
}

/// <summary>Creates or edits an investigation case (.lexiscase): a name, a proceeding number and the reports of its
/// devices, each with a label and a colour. Saving writes the file; the reports themselves are not touched.</summary>
public partial class InvestigationCaseViewModel : ObservableObject
{
    public IReadOnlyList<string> Palette => LexisCase.Palette;
    public ObservableCollection<DeviceRow> Devices { get; } = [];
    [ObservableProperty] private string name;
    [ObservableProperty] private string number;
    [ObservableProperty] private DeviceRow? selected;
    [ObservableProperty] private string message = "";
    /// <summary>The file written, once saved.</summary>
    public string? Saved { get; private set; }
    readonly string? _file;
    /// <summary>The open case's save time: the edit is not written over a save another LEXIS made meanwhile.</summary>
    public long? ExpectedModified { get; init; }
    readonly IReadOnlyList<string> _open;   // files of the open cases: a new case replacing one would be shown and saved over as the old one

    public event Action? Done;

    public InvestigationCaseViewModel(LexisCase c, string? file, IReadOnlyList<string>? openCases = null)
    {
        (name, number, _file, _open) = (c.Name, c.Number, file, openCases ?? []);
        foreach (var d in c.Devices) Devices.Add(new DeviceRow { Path = d.Path, Label = d.Label, Color = d.Color });
    }

    void Add(string path)
    {
        var n = Devices.Count + 1;
        while (Devices.Any(d => d.Label.Equals($"Device {n}", StringComparison.OrdinalIgnoreCase))) n++;
        Devices.Add(new DeviceRow { Path = path, Label = $"Device {n}", Color = LexisCase.Palette[Devices.Count % LexisCase.Palette.Length] });
    }

    [RelayCommand]
    void AddFolder()
    {
        var dlg = new OpenFolderDialog { Title = Core.Loc.T("ALEAPP or iLEAPP report folder of the device") };
        if (dlg.ShowDialog() == true) Add(dlg.FolderName);
    }

    [RelayCommand]
    void AddFile()
    {
        var dlg = new OpenFileDialog { Filter = Core.Loc.T("Report or portable case") + " (*.lava;*.json;*.zip)|*.lava;*_lava_data.json;*.zip|" + Core.Loc.T("All files") + "|*.*" };
        if (dlg.ShowDialog() == true) Add(dlg.FileName);
    }

    [RelayCommand]
    void Remove(DeviceRow? row)
    {
        if ((row ?? Selected) is { } r) Devices.Remove(r);
    }

    [RelayCommand]
    void Save()
    {
        var labels = Devices.Select(d => d.Label.Trim()).ToList();
        if (labels.Any(l => l == "")) { Message = Core.Loc.T("Every device needs a label."); return; }
        if (labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() != labels.Count) { Message = Core.Loc.T("Two devices have the same label."); return; }
        if (Devices.FirstOrDefault(d => !File.Exists(d.Path) && !Directory.Exists(d.Path)) is { } missing) { Message = Core.Loc.T("Not found: {0}", missing.Path); return; }
        var file = _file;
        if (file is null)
        {
            var dlg = new SaveFileDialog { Filter = Core.Loc.T("Investigation case") + " (*.lexiscase)|*.lexiscase", DefaultExt = LexisCase.Extension,
                                           FileName = string.Concat((Name.Trim() is { Length: > 0 } n ? n : "case").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) };
            if (dlg.ShowDialog() != true) return;
            file = dlg.FileName;
            if (_open.Any(o => MainViewModel.SamePath(o, file))) { Message = Core.Loc.T("That file is an open investigation case: close it first, or choose another file."); return; }
        }
        if (_file is not null && !OpenCase.ConfirmConversion(file)) return;
        try
        {
            new LexisCase(Name.Trim(), Number.Trim(), Devices.Select(d => new LexisDevice(d.Path, d.Label.Trim(), d.Color)).ToList())
                .Save(file, replace: _file is null, expectedModified: _file is not null && MainViewModel.SamePath(file, _file) ? ExpectedModified : null);
            Saved = file;
            Done?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { Message = Core.Loc.T("Cannot save: {0}", e.Message); }
    }
}
