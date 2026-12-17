using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

public partial class PluginItem(PluginInfo info) : ObservableObject
{
    public PluginInfo Info { get; } = info;
    [ObservableProperty] private bool isChecked = true;
}

/// <summary>Where the report goes when the run ends: an open investigation case, a new one, or NO CASE (Case null).</summary>
public sealed record CaseChoice(string Title, OpenCase? Case, bool IsNew = false);

/// <summary>Runs ALEAPP (Android) or iLEAPP (iOS) on an extraction and hands the produced manifest back to the reader.</summary>
public partial class ExtractionViewModel : ObservableObject
{
    public IReadOnlyList<CaseChoice> CaseChoices { get; init; } = [];
    [ObservableProperty] private CaseChoice? targetCase;
    CancellationTokenSource? _cts;

    public static string[] ToolChoices { get; } = ["ALEAPP — Android", "iLEAPP — iPhone / iPad"];
    [ObservableProperty] private string toolChoice = ToolChoices[0];
    public string Tool => ToolChoice == ToolChoices[1] ? "ileapp" : "aleapp";
    public string ToolName => Tool == "ileapp" ? "iLEAPP" : "ALEAPP";
    public string[] InputTypes => ExtractionRunner.InputTypes(Tool);
    public ObservableCollection<PluginItem> Plugins { get; } = [];
    public ICollectionView PluginsView { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsPassword))] private string inputType = "zip";
    [ObservableProperty] private string inputPath = "";
    [ObservableProperty] private string outputDir = Settings.LastOutputDirSaved() ?? "";
    [ObservableProperty] private bool hashFiles = Settings.Current.HashFiles;
    [ObservableProperty] private string hashAlgorithm = Settings.Current.HashAlgorithm;
    /// <summary>The report's folder (and archive) name, proposed from the exhibit, the device or the input's name.</summary>
    [ObservableProperty] private string reportName = "";
    [ObservableProperty] private bool createArchive = Settings.Current.CreateArchive;
    [ObservableProperty] private bool censusAfterParsing = Settings.Current.CensusAfterParsing;
    /// <summary>OCR and transcription by themselves when the report opens (Task 102); the latter only while whisper.cpp is ready.</summary>
    [ObservableProperty] private bool autoOcr = Settings.Current.Ocr.AutoOcr;
    [ObservableProperty] private bool backgroundTranscription = Settings.Current.BackgroundTranscription && AutoJobs.WhisperProblem() is null;
    public string? WhisperProblem { get; } = AutoJobs.WhisperProblem();
    public bool CanTranscribe => WhisperProblem is null;
    public string TranscriptionTip => WhisperProblem ?? Core.Loc.T("On this machine: nothing leaves it. A transcription already there is never redone.");
    string? _proposedName;
    public string[] HashAlgorithms { get; } = ["MD5", "SHA-1", "SHA-256"];
    [ObservableProperty] private string caseNumber = "";
    [ObservableProperty] private string agency = "";
    [ObservableProperty] private string examiner = "";
    [ObservableProperty] private string password = "";
    [ObservableProperty] private string keychain = "";
    public bool IsIos => Tool == "ileapp";
    [ObservableProperty] private string pluginFilter = "";
    [ObservableProperty] private string log = "";
    [ObservableProperty] private double progress;
    [ObservableProperty] private string progressText = "";
    [ObservableProperty] private string currentArtifact = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(CancelCommand), nameof(LoadPluginsCommand))]
    [NotifyPropertyChangedFor(nameof(NotRunning))]
    private bool running;

    /// <summary>A zip read by iLEAPP may keep an encrypted backup inside it (segnalazioni Task 32).</summary>
    public bool NeedsPassword => InputType is "raw" or "itunes" or "ab" || (InputType == "zip" && IsIos);
    /// <summary>The engine runs from inside this program; null until it is ready.</summary>
    AleappInstall? _engine;
    [ObservableProperty] private string engineStatus = "";
    public string? ResultManifest { get; private set; }
    public event Action? RequestClose;

    public ExtractionViewModel()
    {
        InitEngine();
        PluginsView = CollectionViewSource.GetDefaultView(Plugins);
        PluginsView.Filter = o => PluginFilter == "" || o is PluginItem p &&
            $"{p.Info.Category} {p.Info.Artifact} {p.Info.Name}".Contains(PluginFilter, StringComparison.OrdinalIgnoreCase);
        PluginsView.GroupDescriptions.Add(new PropertyGroupDescription("Info.Category"));
    }

    /// <summary>The chosen tool's engine embedded in this exe; a development build without it uses the repo's checkout.</summary>
    void InitEngine()
    {
        Plugins.Clear();
        _engine = null;
        if (BundledEngine.Available(Tool))
        {
            _ = PrepareEngineAsync();
            return;
        }
        var dev = AleappInstall.Detect(AppContext.BaseDirectory, Tool);
        _engine = dev.IsValid ? dev : null;
        EngineStatus = _engine is null ? Core.Loc.T("This build carries no {0}: build the program with build.ps1.", ToolName) : Core.Loc.T("{0} from the source checkout (development build).", ToolName);
        if (_engine is not null) _ = LoadPlugins();
    }

    partial void OnToolChoiceChanged(string value)
    {
        OnPropertyChanged(nameof(Tool)); OnPropertyChanged(nameof(ToolName)); OnPropertyChanged(nameof(InputTypes)); OnPropertyChanged(nameof(IsIos));
        OnPropertyChanged(nameof(NeedsPassword));
        if (!InputTypes.Contains(InputType)) InputType = "zip";
        InitEngine();
        OnPropertyChanged(nameof(KeyFileLabel)); OnPropertyChanged(nameof(KeyFileShort));
        Keychain = ""; // a keychain is no keystore, and the other way round
        _ = FindKeychain(InputPath);
    }

    /// <summary>The key file's field label; <see cref="KeyFileLabel"/> is its tooltip.</summary>
    public string KeyFileShort => IsIos ? Core.Loc.T("Keychain") : Core.Loc.T("Keystore");
    public string KeyFileLabel => IsIos
        ? Core.Loc.T("Keychain (optional): a keychain plist captured with the extraction (a *keychain*.plist file). Without one, iLEAPP uses a keychain the extraction carries.")
        : Core.Loc.T("Keystore (optional): an Android keystore export captured with the extraction (a *keystore*.zip or .json file). ALEAPP decrypts the apps' encrypted preferences with it.");

    string? _proposedKeychain;

    /// <summary>Proposes the keys captured beside the extraction (an iOS keychain, an Android keystore export), or notes
    /// the keychain an iOS zip carries.</summary>
    async Task FindKeychain(string input)
    {
        if (Keychain != "" || input == "" || !(File.Exists(input) || Directory.Exists(input))) return;
        var ios = IsIos;
        var (beside, inside) = await Task.Run(() => (
            ios ? ExtractionRunner.KeychainBeside(input) : ExtractionRunner.KeychainBeside(input, ExtractionRunner.KeystorePatterns),
            ios && input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ExtractionRunner.KeychainInside(input) : null));
        if (input != InputPath || Keychain != "" || ios != IsIos) return; // changed meanwhile
        if (beside is not null) { Keychain = _proposedKeychain = beside; Append(ios ? Core.Loc.T("Keychain found beside the extraction: {0}", beside) : Core.Loc.T("Keystore found beside the extraction: {0}", beside)); }
        else if (inside is not null) Append(Core.Loc.T("The extraction carries a keychain ({0}): iLEAPP reads it when no other is chosen.", inside));
    }

    [RelayCommand]
    void BrowseKeychain()
    {
        var f = IsIos
            ? new OpenFileDialog { Title = Core.Loc.T("Keychain captured with the extraction"), Filter = Core.Loc.T("Keychain plist") + "|*.plist|" + Core.Loc.T("All files") + "|*.*" }
            : new OpenFileDialog { Title = Core.Loc.T("Android keystore captured with the extraction"), Filter = Core.Loc.T("Keystore export") + "|*.zip;*.json|" + Core.Loc.T("All files") + "|*.*" };
        if (f.ShowDialog() == true) Keychain = f.FileName;
    }

    /// <summary>Unpacks the embedded engine (first use of this version only), then lists its modules.</summary>
    async Task PrepareEngineAsync()
    {
        var tool = Tool;
        EngineStatus = BundledEngine.Ready(tool) is null ? Core.Loc.T("Preparing the built-in {0} (first use of this version only)…", ToolName) : "";
        Running = true;
        try
        {
            var exe = await Task.Run(() => BundledEngine.Ensure(tool));
            if (tool != Tool) return; // switched device meanwhile
            _engine = new AleappInstall(null, null, exe, tool);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            EngineStatus = Core.Loc.T("Could not prepare the built-in {0}: {1}", ToolName, e.Message);
            return;
        }
        finally { Running = false; }
        EngineStatus = Core.Loc.T("Built in: {0} runs inside this program, nothing to configure.", ToolName);
        await LoadPlugins();
    }

    static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    partial void OnPluginFilterChanged(string value) => PluginsView.Refresh();

    /// <summary>A .ufd file (picked, or beside the picked extraction) gives the extraction file and the case
    /// details the examiner already typed at acquisition; fields already filled in here are kept.</summary>
    partial void OnInputPathChanged(string value)
    {
        if (Keychain != "" && Keychain == _proposedKeychain) Keychain = ""; // proposed for the previous extraction
        _ = FindKeychain(value);
        ProposeName(Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(value)));
        UfdInfo? ufd;
        try
        {
            ufd = value.EndsWith(".ufd", StringComparison.OrdinalIgnoreCase) && File.Exists(value) ? UfdInfo.Parse(value) : UfdInfo.ForExtraction(value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        if (ufd is null) return;
        if (!value.EndsWith(".ufd", StringComparison.OrdinalIgnoreCase))
            ProposeName(ufd.Get("Crime Case", "Device Name/Evidence Number"), ufd.Get("Crime Case", "Evidence Number"),
                ufd.Get("General", "FullName"), Path.GetFileNameWithoutExtension(value));
        if (value.EndsWith(".ufd", StringComparison.OrdinalIgnoreCase))
        {
            if (ufd.Extraction is not { } x) { Append(Core.Loc.T("The UFD names no extraction file found beside it.")); return; }
            if (x.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) InputType = "zip";
            InputPath = x; // re-enters with the zip, which finds this UFD again
            return;
        }
        var device = ufd.Get("General", "Vendor") + " " + ufd.Get("General", "FullName");
        if (Tool == "aleapp" && new[] { "Apple", "iPhone", "iPad" }.Any(x => device.Contains(x, StringComparison.OrdinalIgnoreCase)))
        {
            ToolChoice = ToolChoices[1];
            Append(Core.Loc.T("Apple device: switched to iLEAPP."));
        }
        if (CaseNumber == "") CaseNumber = ufd.Get("Crime Case", "Case Identifier");
        if (Agency == "") Agency = ufd.Get("Crime Case", "Department");
        if (Examiner == "") Examiner = ufd.Get("Crime Case", "Examiner Name");
        Append(Core.Loc.T(".ufd file found: {0} — device {1}, {2} extraction.", ufd.Path, ufd.Get("General", "FullName"), ufd.Get("General", "ExtractionType")));
        // A UFED/UFADE advanced logical zip: the password the acquisition tool set is in the UFD, so it is not asked for.
        // From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS).
        if (UfedLogical.Choose(value) is { } ufed)
        {
            if (Tool != "ileapp") ToolChoice = ToolChoices[1];
            if (Password == "" && ufed.Password is { Length: > 0 } pw) Password = pw;
            Append(ufed.Password is null
                ? Core.Loc.T("UFED advanced logical extraction: iLEAPP reads the iTunes backup inside this zip. The UFD records no backup password: type it if the backup is encrypted.")
                : Core.Loc.T("UFED advanced logical extraction: iLEAPP reads the iTunes backup inside this zip, with the backup password the UFD records (not written here)."));
        }
    }

    /// <summary>Proposes the report's name, made safe and free in the output folder; a name the examiner typed is kept.</summary>
    void ProposeName(params string?[] candidates)
    {
        if (ReportName != "" && ReportName != _proposedName) return;
        ReportName = _proposedName = ExtractionRunner.ReportName(Directory.Exists(OutputDir) ? OutputDir : "", candidates);
    }

    [RelayCommand]
    void BrowseInput()
    {
        if (InputType is "fs" or "itunes")
        {
            var d = new OpenFolderDialog { Title = InputType == "itunes" ? Core.Loc.T("iTunes backup folder") : Core.Loc.T("Extraction folder") };
            if (d.ShowDialog() == true) InputPath = d.FolderName;
            return;
        }
        var f = new OpenFileDialog { Filter = Core.Loc.T("Extractions or .ufd files") + "|*.zip;*.tar;*.gz;*.tgz;*.bin;*.img;*.dd;*.raw;*.ufd;*.ab|" + Core.Loc.T("All files") + "|*.*" };
        if (f.ShowDialog() != true) return;
        if (Tool == "aleapp" && f.FileName.EndsWith(".ab", StringComparison.OrdinalIgnoreCase)) InputType = "ab";
        InputPath = f.FileName;
    }

    [RelayCommand]
    void BrowseOutput()
    {
        var d = new OpenFolderDialog { Title = Core.Loc.T("Report output folder") };
        if (d.ShowDialog() != true) return;
        OutputDir = d.FolderName;
        RememberOutput();
    }

    /// <summary>The output folder shown is the one chosen last: kept when chosen, when a run starts and when the window closes.</summary>
    public void RememberOutput()
    {
        if (string.IsNullOrWhiteSpace(OutputDir) || OutputDir == Settings.Current.LastOutputDir) return;
        Settings.Current.LastOutputDir = OutputDir;
        Settings.Current.Save(output: true);
    }

    public bool NotRunning => !Running;

    [RelayCommand(CanExecute = nameof(NotRunning))]
    async Task LoadPlugins()
    {
        Running = true;
        try
        {
            Plugins.Clear();
            if (_engine is null) return;
            foreach (var p in await ExtractionRunner.ListPluginsAsync(_engine)) Plugins.Add(new PluginItem(p));
            Append(Plugins.Count > 0 ? Core.Loc.T("{0}: {1} modules available.", ToolName, Plugins.Count) : Core.Loc.T("This {0} cannot list its modules: all modules will run.", ToolName));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            Append(Core.Loc.T("Could not list modules: {0}", e.Message));
        }
        finally { Running = false; }
    }

    [RelayCommand]
    void CheckAll(string state)
    {
        foreach (var p in PluginsView.Cast<PluginItem>()) p.IsChecked = state == "true";
    }

    [RelayCommand(CanExecute = nameof(NotRunning))]
    async Task Run()
    {
        if (_engine is not { } engine) { Append(EngineStatus); return; }
        if (string.IsNullOrWhiteSpace(OutputDir)) { Append(Core.Loc.T("Choose an output folder.")); return; }
        RememberOutput(); // also when the input is refused below
        if (!File.Exists(InputPath) && !Directory.Exists(InputPath)) { Append(Core.Loc.T("Input not found.")); return; }
        if (Directory.Exists(InputPath)
            && Path.TrimEndingDirectorySeparator(Path.GetFullPath(OutputDir)) is var o && Path.TrimEndingDirectorySeparator(Path.GetFullPath(InputPath)) is var i
            && (o.Equals(i, StringComparison.OrdinalIgnoreCase) || o.StartsWith(i + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        { Append(Core.Loc.T("The output folder is inside the input folder: the report would be written into the evidence. Choose another output folder.")); return; }

        var s = Settings.Current;
        s.HashFiles = HashFiles;
        s.HashAlgorithm = HashAlgorithm;
        s.CreateArchive = CreateArchive;
        s.CensusAfterParsing = CensusAfterParsing;
        s.Ocr.AutoOcr = AutoOcr;
        if (CanTranscribe) s.BackgroundTranscription = BackgroundTranscription;
        s.Save();
        // made safe and free here too: the folder may have been taken since it was proposed, and LEAPP refuses one taken
        var name = ExtractionRunner.ReportName(OutputDir, ReportName);
        if (name != ReportName.Trim()) Append(Core.Loc.T("Report name: {0}", name));

        var selected = Plugins.Count == 0 || Plugins.All(p => p.IsChecked) ? null : Plugins.Where(p => p.IsChecked).Select(p => p.Info.Name).ToList();
        if (selected is { Count: 0 }) { Append(Core.Loc.T("No module selected.")); return; }
        var caseData = new Dictionary<string, string> { ["Case Number"] = CaseNumber, ["Agency"] = Agency, ["Examiner"] = Examiner }
            .Where(kv => kv.Value != "").ToDictionary();
        var opts = new ExtractionOptions(InputType, InputPath, OutputDir, selected, caseData, NeedsPassword ? NullIfEmpty(Password) : null,
            NullIfEmpty(Keychain), HashFiles ? HashAlgorithm.Replace("-", "").ToLowerInvariant() : null, name, // SHA-1 -> sha1
            ModuleGenerator.Installed(Tool)); // the modules LEXIS wrote and the examiner installed (Task 108)
        string? evidenceZip = null;

        Running = true;
        Progress = 0;
        CurrentArtifact = "";
        _cts = new CancellationTokenSource();
        // LEAPP's lines are queued from its threads and written a few times a second: one post per line kept the UI thread
        // busy above input priority, so Cancel run was not served while the log ran
        var log = new Lines(_lines);
        var flush = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        flush.Tick += (_, _) => Flush();
        flush.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        RunProgress? last = null;
        TimeSpan? firstArtifact = null;
        void Show()
        {
            var el = clock.Elapsed;
            if (last is not { } p) { ProgressText = Core.Loc.T("Reading the input") + $" · {el:hh\\:mm\\:ss}"; return; }
            firstArtifact ??= el;
            Progress = 100.0 * p.Done / Math.Max(1, p.Total);
            // ponytail: linear estimate over artifacts, which vary a lot in cost; shown only once a share has run
            var left = p.Done >= 20 && p.Done < p.Total ? (el - firstArtifact.Value) * ((double)(p.Total - p.Done) / p.Done) : (TimeSpan?)null;
            CurrentArtifact = p.Current == "" ? p.Phase : $"{p.Phase}: {p.Current}";
            ProgressText = Core.Loc.T("{0} / {1} · no files {2} · failed {3}", p.Done, p.Total, p.NoFiles, p.Failed) + $" · {el:hh\\:mm\\:ss}" +
                           (left is { } l ? " · " + Core.Loc.T("~{0:hh\\:mm\\:ss} left", l) : "");
        }
        var prog = new Progress<RunProgress>(p => { last = p; Show(); });
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Show();
        timer.Start();
        try
        {
            // A UFED/UFADE advanced logical zip: its Snapshot is staged read-only beside the report and read as an iTunes
            // backup; the report records the zip as its input. From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS).
            if (Tool == "ileapp" && InputType is "zip" or "itunes" && UfedLogical.Choose(InputPath) is { } ufed)
            {
                Append(Core.Loc.T("UFED advanced logical: staging the iTunes backup. The zip and the .ufd stay the evidence."));
                var staged = await UfedLogical.Stage(InputPath, OutputDir, UfdInfo.ForExtraction(InputPath), log, _cts.Token);
                evidenceZip = Path.GetFullPath(InputPath);
                opts = opts with { InputType = "itunes", InputPath = staged.Folder, ImagePassword = opts.ImagePassword ?? ufed.Password };
            }
            var manifest = await ExtractionRunner.RunAsync(engine, opts, log, prog, _cts.Token);
            if (evidenceZip is not null)
                try { UfedLogical.RememberEvidence(manifest, evidenceZip); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
                { Append(Core.Loc.T("Report written; its recorded input could not be set back to the zip: {0}", ex.Message)); }
            // the census of the stores no module reads, made now when chosen and kept beside the report (so also in its archive):
            // what the modules do not cover is known from the start, in AI analysis › Unparsed stores. Not chosen: AutoJobs makes
            // it in the background when the case first opens
            timer.Stop();
            if (!CensusAfterParsing) Append(Core.Loc.T("Census of the stores no module reads: made in the background when the case first opens."));
            else
            {
                CurrentArtifact = Core.Loc.T("Census of the stores no module reads");
                ProgressText = "";
                Progress = 0;
                var census = new Progress<(int Done, int Total)>(p => Progress = 100.0 * p.Done / Math.Max(1, p.Total));
                var censusToken = _cts.Token;
                try
                {
                    var found = await Task.Run(() =>
                    {
                        using var cs = CaseSession.Open(manifest, censusToken);
                        return UnparsedStores.Census(cs, census, censusToken);
                    }, censusToken);
                    Append(found is null ? Core.Loc.T("Census of the stores no module reads: the extraction is not reachable.")
                        : UnparsedStores.Summary(found));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                               or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                { Append(Core.Loc.T("Census of the stores no module reads not made: {0}", ex.Message)); }
            }
            if (CreateArchive)
            {
                var dir = Path.Combine(OutputDir, name);
                CurrentArtifact = Core.Loc.T("Packing the case archive");
                Append(Core.Loc.T("Packing the case archive: {0}", dir + ".zip"));
                var token = _cts.Token;
                await Task.Run(() => PortableCase.Archive(dir, dir + ".zip", log, token, CaseNumber.Trim()));
                manifest = dir + ".zip";
            }
            ResultManifest = manifest;
            Append(Core.Loc.T("Done: {0}", ResultManifest));
            Running = false; // before closing, or the window's Closing handler sees a run still in progress
            RequestClose?.Invoke();
        }
        catch (OperationCanceledException) { Append(Core.Loc.T("Cancelled.")); }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException or System.ComponentModel.Win32Exception
                                       or InvalidDataException or UnauthorizedAccessException)
        {
            Append(Core.Loc.T("Failed: {0}", e.Message));
            ErrorLog.Write("Processing", $"{InputType} · {InputPath} -> {OutputDir}", e, $"--- log ---{Environment.NewLine}{Log}");
        }
        finally { timer.Stop(); flush.Stop(); Flush(); Running = false; Password = ""; }
    }

    [RelayCommand(CanExecute = nameof(Running))]
    void Cancel() => _cts?.Cancel();

    readonly ConcurrentQueue<string> _lines = new();

    /// <summary>The engine's lines, from any thread: only queued, <see cref="Flush"/> writes them.</summary>
    sealed class Lines(ConcurrentQueue<string> q) : IProgress<string> { public void Report(string value) => q.Enqueue(value); }

    /// <summary>A line of LEXIS's own, on the UI thread: after the engine's lines already queued, at once.</summary>
    void Append(string line)
    {
        _lines.Enqueue(line);
        Flush();
    }

    void Flush()
    {
        if (_lines.IsEmpty) return;
        var sb = new System.Text.StringBuilder(Log);
        while (_lines.TryDequeue(out var l)) sb.Append(l).Append(Environment.NewLine);
        // ponytail: whole-string log, capped; a line list control if logs ever need search
        Log = sb.Length > 200_000 ? sb.ToString(sb.Length - 150_000, 150_000) : sb.ToString();
    }
}
