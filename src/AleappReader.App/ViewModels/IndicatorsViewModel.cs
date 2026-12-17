using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>One analysis of the Indicators view: its runs (the newest first), the one shown, and what its matches mean.</summary>
public sealed partial class IndicatorFunction(string kind, string name, string does, string action) : ObservableObject
{
    public string Kind => kind;
    public string Name => name;
    /// <summary>What the function looks for, in a line of its row.</summary>
    public string Does => does;
    /// <summary>The text of the button of its row that runs it.</summary>
    public string Action => action;
    public ObservableCollection<IndicatorRun> Runs { get; } = [];
    [ObservableProperty] private IndicatorRun? shown;
    /// <summary>What the matches of the run shown say and do not say; null when none is shown.</summary>
    [ObservableProperty] private string? meaning;
    /// <summary>What the AI found out of the ordinary in the records the run shown read (Anomalies (AI)); null when not asked.</summary>
    [ObservableProperty] private string? anomalies;
    internal int Reads; // counts the reads of its runs, so a slower read of an earlier choice is dropped

    public string Last => Runs.FirstOrDefault() is { } r ? r.When : Core.Loc.T("not run");

    internal void Add(IndicatorRun run)
    {
        Runs.Insert(0, run);
        OnPropertyChanged(nameof(Last));
    }
}

/// <summary>
/// The indicator analyses of a case: STIX2 indicators of compromise (e.g. the MVT feeds) and hash sets, root and jailbreak
/// traces, security settings, cryptocurrency addresses and wallets, and tagging rules. Every finished run is kept
/// (<see cref="IndicatorStore"/>). Each function shows its last run, or an earlier one chosen in its row; the matches of
/// all of them are listed together, and a new run replaces only those of its own function.
/// </summary>
public partial class IndicatorsViewModel : ObservableObject
{
    readonly MainViewModel _main;
    readonly CaseSession _s;
    readonly IndicatorStore _store;
    readonly AiStore _ai;
    readonly string _reportKey;
    readonly Dictionary<string, IReadOnlyList<IocHit>> _hits = [];
    CancellationTokenSource? _cts;

    public ObservableCollection<IndicatorFunction> Functions { get; } = [];
    public ObservableCollection<IocHit> Hits { get; } = [];
    /// <summary>"All", then the name of each function: what the list of matches is filtered by.</summary>
    public IReadOnlyList<string> Filters { get; }
    [ObservableProperty] private string filter = Core.Loc.T("All");
    [ObservableProperty] private IocHit? selected;
    [ObservableProperty] private string info = Core.Loc.T("Load STIX2 indicator files (.stix2), such as the feeds listed by the MVT project, or hash sets (MD5, SHA-1, SHA-256), or use a built-in list, or tag records by your own keyword and /regex/ rules. Every text cell of the case is searched, and the extraction's file list when it is reachable. Nothing is downloaded.")
                                                   + " " + Core.Loc.T("Every finished run is kept in the history of the case and shown again without a new scan.");
    [ObservableProperty] private double progress;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CancelCommand), nameof(LoadCommand), nameof(FindCryptoCommand), nameof(FindRootCommand), nameof(CheckSettingsCommand), nameof(TagByRulesCommand), nameof(TagAllCommand), nameof(AnomaliesCommand), nameof(RunFunctionCommand))]
    private bool running;

    public IndicatorsViewModel(MainViewModel main, CaseSession s)
    {
        _main = main;
        _s = s;
        _store = IndicatorStore.For(s);
        _ai = AiStore.For(s);
        _reportKey = IndicatorStore.ReportKey(s);
        var run = Core.Loc.T("Run");
        foreach (var (kind, name, does, action) in new[]
                 {
                     (IndicatorStore.Ioc, Core.Loc.T("Indicators and hash sets"),
                      Core.Loc.T("Looks for the values of indicator files (STIX2, e.g. the MVT feeds) or hash sets you choose, in every cell, the file list and the media files"),
                      Core.Loc.T("Choose files and run…")),
                     (IndicatorStore.Root, RootName, Core.Loc.T("Looks for the apps, files and settings that rooting or a jailbreak leaves, from a built-in list"), run),
                     (IndicatorStore.Posture, Core.Loc.T("Security settings"),
                      Core.Loc.T("Reads the settings that weaken the device's defences: boot state, patch level, apps with privileged roles, proxy, apps from no store"), run),
                     (IndicatorStore.Crypto, Core.Loc.T("Crypto addresses and wallets"),
                      Core.Loc.T("Looks for cryptocurrency addresses (their checksum verified), seed phrases and wallet apps"), run),
                     (IndicatorStore.Rules, Core.Loc.T("Tagging rules"),
                      Core.Loc.T("Your own search: a text file, one rule per line, «Tag: word» or «Tag: /regex/»; finds the records holding them, and Tag all matches gives each its rule's tag"),
                      Core.Loc.T("Choose rules and run…")),
                 })
        {
            var f = new IndicatorFunction(kind, name, does, action);
            f.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IndicatorFunction.Shown)) _ = Show(f); };
            Functions.Add(f);
        }
        Filters = [Filter, .. Functions.Select(f => f.Name)];
        try
        {
            foreach (var r in _store.Runs()) Of(r.Kind)?.Runs.Add(r); // newest first
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or JsonException)
        {
            Info = Core.Loc.T("The history of the earlier runs could not be read: {0}", e.Message); // the analyses still run
        }
        foreach (var f in Functions) f.Shown = f.Runs.FirstOrDefault();
    }

    IndicatorFunction? Of(string kind) => Functions.FirstOrDefault(f => f.Kind == kind);

    bool Idle => !Running;
    bool CanTag => !Running && Hits.Any(Taggable);

    /// <summary>A hit that names a record of the report open now.</summary>
    static bool Taggable(IocHit h) => h.Artifact is not null;

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task Load()
    {
        var dlg = new OpenFileDialog { Title = Core.Loc.T("Indicator files or hash sets"), Multiselect = true,
                                       Filter = Core.Loc.T("Indicators and hash sets") + "|*.stix2;*.json;*.txt;*.csv;*.md5;*.sha1;*.sha256;*.hash|" +
                                                Core.Loc.T("STIX2 indicators") + " (*.stix2;*.json)|*.stix2;*.json|" + Core.Loc.T("All files (read as hash sets)") + "|*.*" };
        if (dlg.ShowDialog() != true) return;
        await Run(IndicatorStore.Ioc, dlg.FileNames, (p, ct) =>
        {
            var set = IndicatorSet.Load(dlg.FileNames);
            return (WithFiles(set, p, ct), Core.Loc.T("{0:N0} indicators from {1} file(s)", set.Count, set.Files.Count) +
                    (set.Skipped > 0 ? " " + Core.Loc.T("({0:N0} STIX2 patterns not understood and not checked)", set.Skipped) : ""));
        });
    }

    /// <summary>The button of a function's row: runs it (indicators and rules first ask for their files).</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    Task RunFunction(IndicatorFunction? f) => f?.Kind switch
    {
        IndicatorStore.Ioc => Load(), IndicatorStore.Root => FindRoot(), IndicatorStore.Posture => CheckSettings(),
        IndicatorStore.Crypto => FindCrypto(), IndicatorStore.Rules => TagByRules(), _ => Task.CompletedTask,
    };

    [RelayCommand(CanExecute = nameof(Idle))]
    Task FindRoot() => Run(IndicatorStore.Root, [], (p, ct) => (WithFiles(RootTraces.Set(Platform), p, ct), RootWhat));

    [RelayCommand(CanExecute = nameof(Idle))]
    Task CheckSettings() => Run(IndicatorStore.Posture, [], (p, ct) =>
    {
        var hits = SecurityPosture.Check(_s, p, ct);
        return (_s.Extraction is { } x ? [.. hits, .. SecurityPosture.CheckFiles(x.AllPaths(), ct)] : hits, Core.Loc.T("{0} security settings", PlatformName));
    });

    /// <summary>iOS (true), Android (false) or not known (null), from the LEAPP that made the report.</summary>
    bool? Platform => _s.Manifest.IsIos ? true : _s.Manifest.IsAndroid ? false : null;
    public string PlatformName => Platform switch { true => "iOS", false => "Android", null => Core.Loc.T("Device") };
    string RootWhat => Platform switch { true => Core.Loc.T("Jailbreak traces (built-in list)"), false => Core.Loc.T("Root traces (built-in list)"), null => Core.Loc.T("Root and jailbreak traces (built-in list)") };
    string RootName => Platform switch { true => Core.Loc.T("Jailbreak traces"), false => Core.Loc.T("Root traces"), null => Core.Loc.T("Root and jailbreak traces") };

    /// <summary>A share of the bar for one step of a run: a step reports its own progress, from 0 to its total.</summary>
    sealed class Part(IProgress<(int, int)> bar, double from, double to) : IProgress<(int Done, int Total)>
    {
        public void Report((int Done, int Total) v) => bar.Report(((int)(1000 * (from + (to - from) * v.Done / Math.Max(1, v.Total))), 1000));
    }

    /// <summary>The set matched against every text cell, then against the extraction's file list when it is reachable,
    /// and against its media files when the set holds hashes.</summary>
    IReadOnlyList<IocHit> WithFiles(IndicatorSet set, IProgress<(int, int)> p, CancellationToken ct)
    {
        var x = _s.Extraction;
        var hits = set.Scan(_s, new Part(p, 0, x is not null && set.HasHashes ? 0.5 : 1), ct, _notScanned);
        return x is null ? hits : [.. hits, .. set.ScanFiles(x.AllPaths(), ct), .. set.ScanMediaHashes(x, new Part(p, 0.5, 1), ct, _notScanned)];
    }

    /// <summary>Addresses, seed phrases and wallet apps in one reading of the cells, then the wallets in the file list.</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    Task FindCrypto() => Run(IndicatorStore.Crypto, [], (p, ct) =>
    {
        var wallets = CryptoAddresses.WalletApps();
        var hits = IndicatorSet.Scan(_s, (cell, name) => CryptoAddresses.Match(cell, name).Concat(wallets.Match(cell)), p, ct, _notScanned);
        return (_s.Extraction is { } x ? [.. hits, .. wallets.ScanFiles(x.AllPaths(), ct)] : hits, Core.Loc.T("Cryptocurrency addresses, seed phrases and wallet apps"));
    });

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task TagByRules()
    {
        var dlg = new OpenFileDialog { Title = Core.Loc.T("Tagging rules (one per line: Tag: keyword or Tag: /regex/)"), Filter = Core.Loc.T("Rules") + " (*.txt)|*.txt|" + Core.Loc.T("All files") + "|*.*" };
        if (dlg.ShowDialog() != true) return;
        await Run(IndicatorStore.Rules, [dlg.FileName], (p, ct) =>
        {
            var rules = TagRules.Load(dlg.FileName);
            return (IndicatorSet.Scan(_s, TagRules.Matcher(rules), p, ct, _notScanned), Core.Loc.T("{0} rules", rules.Count));
        });
    }

    /// <summary>The tag Tag all matches gives the hits of a kind; null for rules, whose hits take their rule's tag.</summary>
    static string? Tag(string kind) => kind switch
    {
        IndicatorStore.Ioc => "IOC match", IndicatorStore.Root => "Root/jailbreak trace", IndicatorStore.Posture => "Security setting",
        IndicatorStore.Crypto => "Crypto address", _ => null,
    };

    /// <summary>What a match of a kind does and does not say. From the kind, so a run read from the history carries it too.</summary>
    string Caveat(string kind) => kind switch
    {
        IndicatorStore.Ioc => Core.Loc.T("A match says a cell or file holds an indicator value, not that the device was compromised. Hash sets are matched against hash cells and against the extraction's media files, hashed on the fly."),
        IndicatorStore.Root => Core.Loc.T("A trace is not proof the device is rooted or jailbroken now: a package name can come from a web page, a su binary can outlive its root."),
        IndicatorStore.Posture => Platform == true
            ? Core.Loc.T("The iOS version with the age of its major release, passcode changes logged by lockdownd, and the shutdown.log processes iLEAPP marks for their location; age is counted to the report run. With the extraction reachable, its file list gives the configuration profiles installed and the apps that carry a provisioning profile (not App Store builds). iLEAPP does not report whether a passcode is set.")
            : Core.Loc.T("Settings that weaken the device's defences (an unlocked bootloader and the verified boot state among them), the security patch level, apps the system image did not ship that hold a privileged role (accessibility, notification access, keyboard, always-on VPN, device administration), a global proxy, and apps no app store installed; age is counted to the report run. With the extraction reachable, its file list gives the certificate authorities added by the user. Roles and device administrators need a report made by LEXIS, with its ALEAPP modules."),
        IndicatorStore.Crypto => Core.Loc.T("Addresses are reported only when their checksum holds and they stand on their own, not inside a token or a value named as a secret; an Ethereum address written in one case has no checksum, nor has a Solana address, reported only where a word names it. A seed phrase of fewer than 24 words must be the whole value or be named (seed, mnemonic, recovery…). A wallet app found is installed or was, not used."),
        _ => Core.Loc.T("Tag all matches gives each record the tag of its rule; a record matched by several rules keeps the last."),
    };

    /// <summary>Runs an analysis and keeps it in the history; its function then shows it. What is on screen stays until the
    /// run has finished, so a cancelled or failed run changes nothing, and the other functions keep their results.</summary>
    readonly List<string> _notScanned = []; // the artifacts the run in course could not read: said in what the run scanned

    async Task Run(string kind, IEnumerable<string> inputs, Func<IProgress<(int, int)>, CancellationToken, (IReadOnlyList<IocHit> Hits, string What)> work)
    {
        _notScanned.Clear();
        var f = Of(kind)!;
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var prog = new Progress<(int Done, int Total)>(p => Progress = 100.0 * p.Done / Math.Max(1, p.Total));
        try
        {
            var (hits, what, run, error) = await Task.Run(() =>
            {
                var (h, w) = work(prog, _cts.Token);
                if (_notScanned.Count > 0) w += " · " + Core.Loc.T("{0} artifacts or files NOT scanned (read error): {1}", _notScanned.Count, string.Join("; ", _notScanned.Take(5)));
                try { return (h, w, (IndicatorRun?)_store.Save(kind, w, inputs, _reportKey, h), ""); }
                catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return (h, w, (IndicatorRun?)null, e.Message); }
            });
            if (run is not null)
            {
                f.Add(run);
                f.Shown = run; // shows it, read back from the history like any other run
            }
            else
            {
                f.Shown = null;
                Present(f, new IndicatorRun(0, DateTimeOffset.UtcNow, kind, what, IndicatorStore.Version, _reportKey, [], hits.Count, 0, 0), hits,
                        Core.Loc.T("This run could not be kept in the history: {0}", error));
            }
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Scan cancelled."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or SqliteException)
        {
            Info = Core.Loc.T("Could not read the indicators.");
            MessageBox.Show(e.Message, Core.Loc.T("Indicators"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Running = false; TagAllCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>Lists the matches of the run a function shows, read from the history, in place of its earlier ones.</summary>
    async Task Show(IndicatorFunction f)
    {
        var n = ++f.Reads;
        if (f.Shown is not { } run)
        {
            _hits.Remove(f.Kind);
            f.Meaning = f.Anomalies = null;
            Refresh();
            return;
        }
        try
        {
            var (hits, said) = await Task.Run(() => (_store.Hits(run.Id, _s), Said(run)));
            if (n != f.Reads) return;
            Present(f, run, hits);
            f.Anomalies = said;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            if (n == f.Reads) Info = Core.Loc.T("Could not read the run from the history: {0}", e.Message);
        }
    }

    /// <summary>Puts the hits of a run among the matches listed, as its function's, and says in words what they are: the
    /// counts, what a match means, and what makes the run differ from one made now.</summary>
    void Present(IndicatorFunction f, IndicatorRun run, IReadOnlyList<IocHit> hits, string note = "")
    {
        _hits[f.Kind] = [.. hits.Select(h => h with { Function = f.Name })];
        // a record is counted for the hits found in a table; those of the file list are counted apart
        var inTables = hits.Where(h => (h.Artifact?.TableName ?? h.MissingTable) is not null).ToList();
        var parts = new List<string>
        {
            Core.Loc.T("{0} · {1}: {2:N0} matches ({3:N0} distinct values), {4:N0} in {5:N0} records of {6:N0} artifacts and {7:N0} in the extraction's file list.",
                run.When, run.What, hits.Count, hits.Select(h => h.Indicator.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count(), inTables.Count,
                inTables.Select(h => (h.Artifact?.TableName ?? h.MissingTable, h.RowId)).Distinct().Count(),
                inTables.Select(h => h.Artifact?.TableName ?? h.MissingTable).Distinct().Count(), hits.Count - inTables.Count),
            Caveat(run.Kind),
        };
        if (hits.Count == 0) parts.Add(Core.Loc.T("No match is not a clean device: only what the report and the extraction hold was checked."));
        if (run.ReportKey != _reportKey)
            parts.Add(Core.Loc.T("This run was made on an earlier report of the case: its matches are listed, but they open no record of the report open now. Run the analysis again to check this report."));
        if (run.Version != IndicatorStore.Version)
            parts.Add(Core.Loc.T("It was made by LEXIS {0}, whose lists and rules may differ from those of this version.", run.Version));
        if (run.Inputs.Count > 0)
            parts.Add(Core.Loc.T("Input files: {0}.", string.Join("; ", run.Inputs.Select(i => i.Sha256 == "" ? Path.GetFileName(i.File) : $"{Path.GetFileName(i.File)} (SHA-256 {i.Sha256})"))));
        if (note != "") parts.Add(note);
        f.Meaning = string.Join(" ", parts);
        Refresh();
    }

    /// <summary>The newest Anomalies (AI) of a run, with who made it and when; null when none (or the AI base cannot be read).</summary>
    string? Said(IndicatorRun run)
    {
        try { return IndicatorAnomalies.Of(_ai.Results(IndicatorAnomalies.Kind), run) is { } r ? r.Label + "\n" + r.Output : null; }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Anomalies (AI) of the run a function shows: the AI reads the records it read (the records with matches; for
    /// settings and root traces every record of their tables) and its matches in the file list, in parts by the model's
    /// context, and lists what stands out, cited. A line with no record sent is NO SOURCE; one quoting a value its record
    /// does not hold, VALUE NOT FOUND. Kept with the case's AI results, every request logged, as any AI job.</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    async Task Anomalies(IndicatorFunction? f)
    {
        var ai = Settings.Current.Ai;
        if (f?.Shown is not { } run || !_hits.TryGetValue(f.Kind, out var hits)) { Info = Core.Loc.T("Run the analysis first."); return; }
        if (!ai.Enabled) { Info = Core.Loc.T("AI is off in AI settings."); return; }
        var role = ai.AnalysisRole;   // Task 115: the AI analysis's own model, else the text model
        if (ai.ProviderOf(role) is not { } p || role.Model.Trim() == "") { Info = Core.Loc.T("Choose a {0} model in AI settings.", Core.Loc.T("text")); return; }
        var records = IndicatorAnomalies.Records(hits, f.Kind is IndicatorStore.Root or IndicatorStore.Posture);
        var files = IndicatorAnomalies.Files(hits);
        if (records.Count == 0 && files.Count == 0) { Info = Core.Loc.T("No match to read: the run found nothing, or it was made on an earlier report."); return; }
        if (!AiViewModel.Confirm(p.Provider, Core.Loc.T("The records read by {0}", f.Name))) return;
        var model = role.Model;
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var client = await Task.Run(() => ai.Client(p, _s, _ai), ct);
            var context = await client.ContextOf(model, ct);
            var system = AiText.SystemIn(ai.AnswerLanguage);
            // ponytail: the file-list matches go whole with every part; Chat reloads the model larger when they do not fit
            var fileText = string.Concat(files.Select(x => $"{x.Key} {x.Value}\n"));
            string Prompt(string r) => AiText.Anomalies(f.Name, f.Meaning ?? "", fileText, r, ai.AnswerLanguage);
            long Log(string purpose, string text) => _ai.LogSend(p.Provider, model, IndicatorAnomalies.Kind + purpose, text, client.Mask);
            AiStepped x;
            if (records.Count > 0)
                x = await Task.Run(() => AiSteps.Run(_s, client, model, system, records, Prompt, rolling: true, Math.Max(1, ai.MaxRecordsPerRequest), context,
                    Log, st => Application.Current.Dispatcher.Invoke(() => Info = st), ct, alsoSent: files.Keys), ct);
            else
            {
                // only file-list matches (root traces on iOS, wallet apps): one request, asked again once for lines with no key
                var keys = files.Keys.ToHashSet(StringComparer.Ordinal);
                var user = Prompt("");
                var id = Log("", user);
                Info = Core.Loc.T("Waiting for {0}…", model);
                var said = await client.Chat(model, system, user, null, ct, context);
                if (AiText.Uncited(said, keys) is { Count: > 0 } free)
                {
                    var again = AiText.CiteAgain(user, said, free);
                    id = Log(" (sources asked again)", again);
                    said = await client.Chat(model, system, again, null, ct, context);
                }
                var (known, unknown) = AiText.Check(said, keys);
                x = new AiStepped(AiText.MarkUncited(said, keys), known, unknown, AiText.Uncited(said, keys).Count, 1, keys, 0, user, id);
            }
            if (x.Steps == 0) { Info = Core.Loc.T("No record fits one request of this model."); return; }
            var tables = records.ToDictionary(r => r.Artifact.TableName, r => r.Artifact, StringComparer.Ordinal);
            string? Record(string key) =>
                files.TryGetValue(key, out var line) ? line
                : x.Sent.Contains(key) && key[1..^1].Split('#') is [var t, var n] && tables.TryGetValue(t, out var a) && long.TryParse(n, out var row)
                  && AiText.Records(_s, [new AiSelection(a, [row])], int.MaxValue).Text.Trim() is { Length: > 0 } json ? IndicatorAnomalies.ValuesOf(json) : null;
            var output = await Task.Run(() => IndicatorAnomalies.MarkUnquoted(x.Output, Record), ct);
            var notFound = output.Split('\n').Count(l => l.StartsWith(IndicatorAnomalies.NotFound, StringComparison.Ordinal));
            var res = _ai.Save(p.Provider, model, IndicatorAnomalies.Kind, AiText.PromptOf(x.LastUser), IndicatorAnomalies.Scope(f.Name, run), output,
                               x.Known, x.Unknown, x.Steps == 1 ? x.SendId : 0, x.Sent);
            f.Anomalies = res.Label + "\n" + res.Output;
            Info = (x.Uncited > 0 ? Core.Loc.T("{0:N0} lines have no source and are marked NO SOURCE.", x.Uncited) + " " : "") +
                   (notFound > 0 ? Core.Loc.T("{0:N0} lines quote a value their record does not hold: marked VALUE NOT FOUND.", notFound) + " " : "") +
                   (x.TooLong > 0 ? Core.Loc.T("{0:N0} records too long for the model were not sent.", x.TooLong) + " " : "") +
                   Core.Loc.T("Done. Review aid, not a finding.") + " " + Core.Loc.T("See What it means.");
            _main.RefreshAiViews();
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Stopped."); }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException or SqliteException)
        {
            Info = Core.Loc.T("Failed: {0}", e.Message);
        }
        finally { Running = false; }
    }

    partial void OnFilterChanged(string value) => Refresh();

    /// <summary>The matches of every function, in the order of the functions, or of the one the filter names.</summary>
    void Refresh()
    {
        Hits.Clear();
        foreach (var f in Functions)
            if ((Filter == Filters[0] || Filter == f.Name) && _hits.TryGetValue(f.Kind, out var hits))
                foreach (var h in hits) Hits.Add(h);
        TagAllCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(Running))]
    void Cancel() => _cts?.Cancel();

    /// <summary>Tags the records listed, each by the kind of the function that found it (a rule's own tag for rules).</summary>
    [RelayCommand(CanExecute = nameof(CanTag))]
    void TagAll()
    {
        foreach (var g in Hits.Where(Taggable).GroupBy(h => Tag(Functions.First(f => f.Name == h.Function).Kind) ?? h.Indicator.Collection))
            _main.SetTag(g.Select(h => (h.Artifact!, h.RowId)), g.Key);
    }

    partial void OnSelectedChanged(IocHit? value)
    {
        if (value?.Artifact is { } a) _main.Details.ShowRecord(_s, a, value.RowId);
        else if (value is not null) _main.Details.ShowFields(value.Where, value.Indicator.Collection,
            value.MissingTable is null
                ? [new(Core.Loc.T("Path"), value.Cell), new(Core.Loc.T("Indicator"), value.Indicator.Value), new(Core.Loc.T("Indicator type"), value.Indicator.Type)]
                : [new(Core.Loc.T("Value"), value.Cell), new(Core.Loc.T("Column"), value.Column), new(Core.Loc.T("Record"), value.RowId.ToString()),
                   new(Core.Loc.T("Indicator"), value.Indicator.Value), new(Core.Loc.T("Indicator type"), value.Indicator.Type)]);
    }

    [RelayCommand]
    void GoTo()
    {
        if (Selected is { Artifact: { } a } h) _main.NavigateTo(a, null, h.RowId);
    }
}
