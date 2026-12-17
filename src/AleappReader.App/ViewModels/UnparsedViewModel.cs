using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>A store of the census, as a row of the list.</summary>
public sealed partial class UnparsedRow(UnparsedStore store, string status) : ObservableObject
{
    public UnparsedStore Store { get; } = store;
    public string Type => Core.Loc.Tc("choice", Store.Type);
    /// <summary>How the report's modules cover it.</summary>
    public string Coverage => !Store.NotRead ? Core.Loc.Tc("choice", Store.Coverage)
        : Store.Matched ? Core.Loc.T("Not read by any module (matched by a module's pattern)") : Core.Loc.T("Not read by any module");
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RecipeText))] private string status = status;
    public string RecipeText => Status == "" ? "" : Core.Loc.Tc("choice", Status);
    /// <summary>How many of its tables are kept in the case, read with a recipe ("" when none).</summary>
    [ObservableProperty] private string inCase = "";
}

/// <summary>An app of the census (Task 101): its stores, checked when it is analyzed with every store of its data.</summary>
public sealed partial class AppRow(UnparsedEnrich.AppStores app) : ObservableObject
{
    public UnparsedEnrich.AppStores App { get; } = app;
    public string Name => App.App == "" ? Core.Loc.T("(no app)") : App.App;
    public string Types => string.Join(", ", App.Types.Select(t => Core.Loc.Tc("choice", t)));
    /// <summary>Analyzed with every store of its data: databases, preferences, property lists, JSON and XML (Task 165: a
    /// second box for its databases only confused more than it chose).</summary>
    [ObservableProperty] private bool chosen;
    public bool Analyzed => Chosen;
    /// <summary>The recipes of its stores ("2 Validated, 1 AI proposal"), "" when none.</summary>
    [ObservableProperty] private string recipes = "";
    /// <summary>The artifacts of the report parsed from its data; null until the apps of the case are read.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Coverage))] private int? artifacts;
    /// <summary>How the modules cover the app: its artifacts of the report, its stores no module reads.</summary>
    public string Coverage => (Artifacts is { } n ? Core.Loc.T("{0:N0} artifacts of the report", n) + " · " : "") +
                              Core.Loc.T("{0:N0} stores not read by any module", App.NotRead);
}

/// <summary>A table of the selected store, checked when it goes to the AI.</summary>
public sealed partial class TableChoice(UnparsedTable table) : ObservableObject
{
    public UnparsedTable Table { get; } = table;
    public string Text => $"{Table.Name} · " + Core.Loc.T("{0:N0} rows", Table.Rows) + " · " + Core.Loc.T("{0:N0} fields", Table.Columns.Count);
    [ObservableProperty] private bool send = table.Rows > 0;
}

/// <summary>What goes to the AI, as a choice of the list.</summary>
public sealed record SendChoice(StoreSend Mode, string Text);

/// <summary>A row of a table read with a recipe.</summary>
public sealed record ExtractedRow(string[] Cells);

/// <summary>
/// The stores of the extraction no result of the report names (backlog Task 5): listed by content with their schema; the
/// AI proposes a recipe (which tables and columns, their labels, which columns are times) from the schema and three
/// sample rows a table; LEXIS checks it against the schema and reads every value itself; the examiner validates, edits
/// or rejects it. Recipes are kept on this computer by the schema's fingerprint, so the same store in another case is
/// read again without asking. The AI never writes a value of the result. The tables read are kept in the case
/// (<see cref="AiReadTables"/>) and listed in the tree with the report's, so search, timeline and COE read them too.
/// </summary>
public sealed partial class UnparsedViewModel : ObservableObject, IDisposable
{
    readonly MainViewModel _main;
    readonly CaseSession _s;
    readonly List<UnparsedRow> _all = [];
    readonly List<AppRow> _apps = [];
    readonly Dictionary<string, (ExtractedTable Shown, (long Rows, long Flagged)? Kept, RecipeTable From)> _results = new(StringComparer.Ordinal);
    CancellationTokenSource? _cts;
    OpenedStore? _opened;
    int _shown; // counts selections, so a slower open of an earlier one is dropped

    public ObservableCollection<UnparsedRow> Rows { get; } = [];
    /// <summary>The apps of the census; the selected one limits the stores listed.</summary>
    public ObservableCollection<AppRow> Apps { get; } = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AnalyzeAppCommand))] private AppRow? selectedApp;
    /// <summary>Spec task 4: the share of the values of a join's column found among the keys of the other table, at least, for LEXIS to apply it.</summary>
    [ObservableProperty] private int joinPercent = 50;
    public ObservableCollection<SavedRecipe> History { get; } = [];
    public ObservableCollection<string> ResultTables { get; } = [];
    public ObservableCollection<ExtractedRow> ResultRows { get; } = [];
    /// <summary>The tables of the selected store, to choose which go to the AI.</summary>
    public ObservableCollection<TableChoice> Choices { get; } = [];
    public IReadOnlyList<SendChoice> SendModes { get; } =
    [
        new(StoreSend.Structure, Core.Loc.T("Structure only: tables, columns and declared types")),
        new(StoreSend.Facts, Core.Loc.T("Structure and the facts of every column: rows filled, stored type, an example, smallest and largest")),
        new(StoreSend.FactsAndRows, Core.Loc.T("Structure, facts and three rows a table")),
        new(StoreSend.WholeFile, Core.Loc.T("The whole file (JSON or XML that fits the model), with the facts")),
    ];
    [ObservableProperty] private SendChoice sendMode;
    readonly Dictionary<string, IReadOnlyList<ColumnFacts>> _facts = new(StringComparer.Ordinal);
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AskAiCommand), nameof(ValidateCommand), nameof(RejectCommand), nameof(ExtractCommand), nameof(OpenInFilesCommand), nameof(CheckWithRowsCommand))]
    [NotifyPropertyChangedFor(nameof(AskText))]
    private UnparsedRow? selected;
    [ObservableProperty] private string filter = "";
    /// <summary>Every store and app, the ones the modules read too; else only the stores no module reads and their apps.</summary>
    [ObservableProperty] private bool showAll;
    [ObservableProperty] private string info = Core.Loc.T("Scan the extraction for databases, property lists, preferences and JSON files, and how the modules of the report read each one. The AI proposes how to read a store; LEXIS reads every value itself, and you validate the recipe.");
    [ObservableProperty] private double progress;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(EnrichAllCommand), nameof(AnalyzeChosenCommand), nameof(AnalyzeAppCommand), nameof(CancelCommand), nameof(AskAiCommand), nameof(ValidateCommand), nameof(RejectCommand), nameof(ExtractCommand), nameof(CheckWithRowsCommand), nameof(ValidateJoinsCommand), nameof(RejectJoinsCommand), nameof(GenerateModuleCommand), nameof(ImportModuleCommand), nameof(ExportCsvCommand), nameof(ExportListCommand))]
    private bool running;
    [ObservableProperty] private string schema = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ValidateCommand), nameof(RejectCommand), nameof(ExtractCommand), nameof(CheckWithRowsCommand))]
    private string recipeJson = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RecipeStatusText))] [NotifyCanExecuteChangedFor(nameof(ExtractCommand))]
    private string recipeStatus = "";
    [ObservableProperty] private string problems = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ExportCsvCommand))] private string? selectedResult;
    [ObservableProperty] private IReadOnlyList<ColumnInfo>? resultColumns;
    [ObservableProperty] private string resultInfo = "";

    public string RecipeStatusText => RecipeStatus == "" ? Core.Loc.T("No recipe yet") : Core.Loc.Tc("choice", RecipeStatus);

    public UnparsedViewModel(MainViewModel main, CaseSession s)
    {
        _main = main;
        _s = s;
        sendMode = SendModes[1];
        // ponytail: the saved census read on the UI thread, as before; off it if a census of many thousands of stores is slow to show
        var saved = UnparsedStores.Saved(s);
        if (saved is not null)
        {
            Fill(saved.Stores);
            Info = saved.Version < UnparsedStores.InventoryVersion
                ? Core.Loc.T("Older census, without the stores the modules parse: scan again to see them.")
                : Core.Loc.T("Scanned on {0}.", ValueFormatter.FormatTime(saved.At)) + " " + Summary();
        }
        // no census of this version: the one started when the case opened, shown when it ends
        if (saved is not { Version: >= UnparsedStores.InventoryVersion } && AutoJobs.CensusOf(s) is { } census) _ = WaitFor(census);
    }

    /// <summary>The census started when the case opened, shown when it ends; meanwhile nothing else runs here (no second
    /// census) and it cannot be cancelled from here.</summary>
    async Task WaitFor(Task<List<UnparsedStore>?> census)
    {
        var before = Info;
        Info = Core.Loc.T("Census running…");
        _waiting = true;
        Running = true;
        var found = await census;   // never throws: AutoJobs says and logs its failure
        _waiting = false;
        Running = false;
        if (found is null) { Info = before; return; }
        Fill(found);
        Info = Summary();
    }

    /// <summary>False while a scan, a request or a read runs: the list is locked then, as they use the store opened for the selection.</summary>
    public bool Idle => !Running;
    /// <summary>A store a module reads gets a deeper look: only what the module's artifacts leave out is asked.</summary>
    bool Deepen => Selected?.Store.Coverage == UnparsedStores.Parsed;
    public string AskText => Deepen ? Core.Loc.T("Deepen with AI") : Core.Loc.T("Ask the AI for a recipe");
    /// <summary>True while the view waits for the census of the opening: Running, yet nothing here to cancel.</summary>
    bool _waiting;

    /// <summary>The key of a store's recipes here: a store a module parses keeps its deeper look apart ("deep:"), so it never
    /// applies to the same schema no module reads elsewhere nor replaces its full recipe (the batch and modules use the plain one).</summary>
    static string RecipeKey(UnparsedStore st) => st.Coverage == UnparsedStores.Parsed ? "deep:" + st.Fingerprint : st.Fingerprint;
    bool CanAsk => !Running && Selected?.Store.Readable == true;
    bool HasRecipe => !Running && Selected?.Store.Readable == true && RecipeJson.Trim() != "";
    bool CanExtract => HasRecipe && RecipeStatus != RecipeStore.Rejected;
    bool HasSelection => Selected is not null;

    void Fill(IReadOnlyList<UnparsedStore> stores)
    {
        IReadOnlyDictionary<string, string> statuses;
        try { statuses = RecipeStore.Shared.Statuses(); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { statuses = new Dictionary<string, string>(); }
        _all.Clear();
        _all.AddRange(stores.Select(st => new UnparsedRow(st, st.Fingerprint == "" ? "" : statuses.GetValueOrDefault(RecipeKey(st), ""))));
        // a recipe validated or rejected changes whether the selected app has a module to generate (Task 150)
        foreach (var r in _all) r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UnparsedRow.Status)) GenerateModuleCommand.NotifyCanExecuteChanged(); };
        _apps.Clear();
        _apps.AddRange(UnparsedEnrich.Apps(stores).Select(a => new AppRow(a)));
        // analyzing the checked apps needs one checked (Task 150)
        foreach (var a in _apps) a.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AppRow.Chosen)) AnalyzeChosenCommand.NotifyCanExecuteChanged(); };
        ExportListCommand.NotifyCanExecuteChanged();
        ShowApps();
        SelectedApp = null;
        MarkInCase();
        ApplyFilter();
        _ = MarkArtifacts();
    }

    /// <summary>The apps listed: those with stores no module reads, or every one with <see cref="ShowAll"/>.</summary>
    void ShowApps()
    {
        var keep = SelectedApp;
        foreach (var a in _apps) a.App.All = ShowAll;   // the counts follow the list; the rows added again show them
        Apps.Clear();
        foreach (var a in _apps.Where(a => ShowAll || a.App.NotRead > 0)) Apps.Add(a);
        SelectedApp = keep is not null && Apps.Contains(keep) ? keep : null;
        AnalyzeChosenCommand.NotifyCanExecuteChanged();   // only the apps listed are analyzed
    }

    partial void OnShowAllChanged(bool value)
    {
        ShowApps();
        ApplyFilter();
    }

    /// <summary>Each app's artifacts of the report, read off the UI thread (the apps of the case are read once per device).</summary>
    async Task MarkArtifacts()
    {
        AppCatalog catalog;
        try { catalog = await Task.Run(() => AppCatalog.Of(_s)); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException) { return; }
        foreach (var a in _apps) a.Artifacts = catalog.Find(a.App.App)?.Own.Count ?? 0;
    }

    /// <summary>The recipes of each app's stores, counted by status.</summary>
    void MarkRecipes()
    {
        var by = _all.ToLookup(r => r.Store.App, StringComparer.OrdinalIgnoreCase);
        foreach (var a in _apps)
            a.Recipes = string.Join(", ", by[a.App.App].Where(r => r.Status != "").GroupBy(r => r.Status)
                .Select(g => $"{g.Count():N0} {Core.Loc.Tc("choice", g.Key)}"));
    }

    partial void OnSelectedAppChanged(AppRow? value)
    {
        ApplyFilter();
        JoinsChanged();
    }

    /// <summary>Whether the selected app has joins the AI proposed: Validate and Reject joins act only on those (Task 150).</summary>
    bool _hasJoins;

    void JoinsChanged()
    {
        try
        {
            _hasJoins = SelectedApp is { } a &&
                        RecipeStore.Shared.Current(UnparsedJoins.Fingerprint(UnparsedEnrich.Joinable(_s.AiDbPath, a.App.Stores))) is not null;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { _hasJoins = false; }
        ValidateJoinsCommand.NotifyCanExecuteChanged();
        RejectJoinsCommand.NotifyCanExecuteChanged();
        GenerateModuleCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Marks the stores whose tables are kept in the case.</summary>
    void MarkInCase()
    {
        var kept = AiReadTables.Entries(_s.AiDbPath).GroupBy(e => e.Store).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var r in _all)
            r.InCase = kept.GetValueOrDefault(r.Store.Path) is > 0 and var n ? Core.Loc.T("{0:N0} tables", n) : "";
        MarkRecipes();
    }

    /// <summary>Lists the kept tables in the tree again (search, timeline and COE read the case's artifacts).</summary>
    void CaseChanged()
    {
        _s.RefreshAiTables();
        MarkInCase();
        _main.RebuildTree();
        JoinsChanged();
    }

    string Summary() => UnparsedStores.Summary([.. _all.Select(r => r.Store)]);

    partial void OnFilterChanged(string value) => ApplyFilter();

    /// <summary>The stores listed: of the selected app, no module reads them (every one with <see cref="ShowAll"/>), and the
    /// filter is in their app, path, type, note or coverage.</summary>
    void ApplyFilter()
    {
        var q = Filter.Trim();
        bool Has(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
        Rows.Clear();
        foreach (var r in _all.Where(r => (ShowAll || r.Store.NotRead) &&
                                          (SelectedApp is null || string.Equals(r.Store.App, SelectedApp.App.App, StringComparison.OrdinalIgnoreCase)))
                              .Where(r => q == "" || Has(r.Store.App) || Has(r.Store.Device) || Has(r.Store.Path) || Has(r.Type) ||
                                          Has(r.Store.Note) || Has(r.Coverage)))
            Rows.Add(r);
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    async Task Scan()
    {
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var prog = new Progress<(int Done, int Total)>(p => Progress = 100.0 * p.Done / Math.Max(1, p.Total));
        try
        {
            // the census of the opening, when it still runs, rather than a second one
            var stores = AutoJobs.CensusOf(_s) is { IsCompleted: false } census ? await census : null;
            stores ??= await Task.Run(() => UnparsedStores.Census(_s, prog, ct), ct);
            if (stores is null)
            {
                Info = Core.Loc.T("The extraction this report was made from is not reachable: locate it in Extraction Files, then scan again.");
                return;
            }
            Fill(stores);
            Info = Summary();
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Scan cancelled."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            Info = Core.Loc.T("Scan failed: {0}", e.Message);
        }
        finally { Running = false; }
    }

    bool CanCancel => Running && !_waiting;

    /// <summary>Task 116: every readable store enriched with the AI in one run (<see cref="UnparsedEnrich"/>), after a warning that
    /// it can take hours; read into the case marked as the AI's proposal until validated, the tree and the views refreshed app by
    /// app. Cancelled, it stops; run again, it resumes where it was.</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    Task EnrichAll() => Enrich(null);

    /// <summary>Task 101: the checked apps analyzed with the AI, each with every store of its data.</summary>
    bool CanAnalyzeChosen => Idle && Apps.Any(a => a.Analyzed);

    [RelayCommand(CanExecute = nameof(CanAnalyzeChosen))]
    Task AnalyzeChosen()
    {
        var chosen = Apps.Where(a => a.Analyzed).ToList();
        if (chosen.Count == 0) { Info = Core.Loc.T("Check the apps to analyze in the list of apps."); return Task.CompletedTask; }
        return Enrich([.. chosen.SelectMany(a => a.App.Scope)]);
    }

    bool CanAnalyzeApp => Idle && SelectedApp is not null;

    /// <summary>Task 165: the view of the whole selected app, as the app's analysis view in the tree makes it (its data of the
    /// report and every store of its data, read with recipes and joined): a recipe of one store is only a piece of the app.
    /// An app the case does not know is enriched store by store, then its tables joined.</summary>
    [RelayCommand(CanExecute = nameof(CanAnalyzeApp))]
    async Task AnalyzeApp()
    {
        if (SelectedApp is not { } a) return;
        AppEntry? entry = null;
        try { entry = (await Task.Run(() => AppCatalog.Of(_s))).Find(a.App.App); }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        if (entry is null) { await Enrich([.. a.App.Scope]); return; }
        Running = true;
        try { await _main.AnalyzeApp(_s, entry); }
        finally { Running = false; }
        MarkInCase();
        Info = _main.Status;
    }

    async Task Enrich(IReadOnlyList<UnparsedStore>? only)
    {
        var ai = Settings.Current.Ai;
        if (!ai.Enabled) { Info = Core.Loc.T("AI is off in AI settings."); return; }
        var role = ai.AnalysisRole;
        if (ai.ProviderOf(role) is not { } p || role.Model.Trim() == "") { Info = Core.Loc.T("Choose a text model in AI settings."); return; }
        if (_s.Extraction is not { } x)
        {
            Info = Core.Loc.T("The extraction this report was made from is not reachable: locate it in Extraction Files, then scan again.");
            return;
        }
        Running = true;
        Progress = 0;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var model = role.Model.Trim();
        try
        {
            if (only is null && _all.Count == 0 && AutoJobs.CensusOf(_s) is { IsCompleted: false } census && await census is { } opening) Fill(opening);
            var found = only ?? (_all.Count > 0 ? [.. _all.Select(r => r.Store)]
                : await Task.Run(() => UnparsedStores.Census(_s, new Progress<(int Done, int Total)>(q => Progress = 100.0 * q.Done / Math.Max(1, q.Total)), ct), ct));
            if (found is null) { Info = Core.Loc.T("The extraction this report was made from is not reachable: locate it in Extraction Files, then scan again."); return; }
            if (_all.Count == 0) Fill(found);
            // only what the list shows goes to the AI: the stores no module reads, with Show all those read without records too
            var stores = found.Where(s => UnparsedEnrich.AppStores.Listed(s, ShowAll)).ToList();
            MarkRecipes();
            var recipes = RecipeStore.Shared;
            var plan = UnparsedEnrich.Plan(stores, recipes.Statuses(), AiReadTables.Entries(_s.AiDbPath).Select(e => e.Store).ToHashSet(StringComparer.Ordinal));
            var asks = plan.Count(q => q.Step == UnparsedEnrich.Step.Ask);
            var apps = plan.Select(q => q.Store.App).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            // every store read already: only the joins of the apps' tables are proposed, measured and applied
            if (plan.Count == 0)
            {
                if (!AiViewModel.Confirm(p.Provider, Core.Loc.T("The structure and the facts of the columns of the tables read, to propose how they join"))) return;
            }
            else if (System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, Core.Loc.T("Enrich with AI {0:N0} stores of {1:N0} apps with {2}: {3:N0} are asked to the AI (at least two requests each: the recipe, then its check with the first rows), {4:N0} are read with a recipe kept already.\n\nThis can take a long time: hours on a local model. The views are updated app by app; the tables read stay marked as the AI's proposal until you validate them. You can cancel at any moment and run it again to resume.\n\nStart?",
                    plan.Count, apps, model, asks, plan.Count - asks), Core.Loc.T("Enrich all with AI"),
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes) return;
            if (asks > 0 && !AiViewModel.Confirm(p.Provider, Core.Loc.T("The structure and the facts of the columns of {0:N0} stores, and the first rows each recipe reads", asks))) return;
            var threshold = Math.Clamp(JoinPercent, 0, 100) / 100.0;
            var joins = new List<UnparsedEnrich.JoinOutcome>();
            var language = ai.AnswerLanguage;
            var (tables, rows, errors) = (0, 0L, 0);
            var app = "";
            var progress = new Progress<(int Done, UnparsedEnrich.Outcome? Last)>(q =>
            {
                Progress = 100.0 * q.Done / Math.Max(1, plan.Count);
                if (q.Last is not { } o) return;
                (tables, rows, errors) = (tables + o.Tables, rows + o.Rows, errors + (o.Tables == 0 && o.Problems.Count > 0 ? 1 : 0));
                // the batch keeps the plain fingerprint: a row a module parses shows its deeper look's status, not this one
                if (_all.FirstOrDefault(r => r.Store.Path == o.Store.Path) is { Store.Coverage: not UnparsedStores.Parsed } row && o.Status != "") row.Status = o.Status;
                // the views of an app refreshed once its stores are done
                var next = q.Done < plan.Count ? plan[q.Done].Store.App : "";
                if (o.Tables > 0 && !string.Equals(next, o.Store.App, StringComparison.OrdinalIgnoreCase)) CaseChanged();
                app = o.Store.App;
                Info = Core.Loc.T("Enriching with AI: store {0:N0}/{1:N0} ({2}) · {3:N0} tables, {4:N0} rows read · {5:N0} stores without a recipe",
                    q.Done, plan.Count, app, tables, rows, errors);
            });
            await Task.Run(async () =>
            {
                var store = AiStore.For(_s);
                var client = ai.Client(p, _s, store);
                if (plan.Count > 0) await UnparsedEnrich.Run(x, _s.AiDbPath, recipes, plan, client, store, p.Provider, model, language, progress, ct);
                foreach (var g in stores.GroupBy(s => s.App, StringComparer.OrdinalIgnoreCase))
                    joins.AddRange((await UnparsedEnrich.JoinApp(x, _s.AiDbPath, recipes, g.Key, g, client, store, p.Provider, model, language, threshold, ct)).Joins);
            }, ct);
            await Task.Yield();   // the last progress report lands first
            CaseChanged();
            Info = (plan.Count == 0 ? "" : Core.Loc.T("Enriched with AI: {0:N0} stores, {1:N0} tables and {2:N0} rows read into the case, under \"{3}\" in the tree, to validate store by store; {4:N0} stores without a recipe (see AI history).",
                plan.Count, tables, rows, Core.Loc.T("New Parsed Apps (AI)"), errors) + " ") + JoinsLine(joins);
            // Task 153: nothing asked and nothing joined left the button looking dead
            if (plan.Count == 0 && joins.Count == 0)
                Tell(Info = Core.Loc.T("Nothing to analyze in the checked apps: their stores are read into the case already, their recipe was rejected, or they cannot be read."),
                     System.Windows.MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            CaseChanged();
            Info = Core.Loc.T("Cancelled: run Enrich all with AI again to resume.");
        }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException
                                       or System.Net.Http.HttpRequestException)
        {
            Tell(Info = Core.Loc.T("Enrichment stopped: {0}", e.Message), System.Windows.MessageBoxImage.Warning);
        }
        finally { Running = false; }
    }

    /// <summary>The outcome said in a message too: the line under the title went unseen (Task 153).</summary>
    static void Tell(string text, System.Windows.MessageBoxImage icon) =>
        System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, text, Core.Loc.T("Unparsed stores"), System.Windows.MessageBoxButton.OK, icon);

    static string JoinsLine(IReadOnlyCollection<UnparsedEnrich.JoinOutcome> joins) =>
        Core.Loc.T("Joins: {0:N0} applied, {1:N0} rows, under \"{2}\" in the tree; {3:N0} below the threshold.",
            joins.Count(j => j.Applied), joins.Sum(j => j.Rows), Core.Loc.T("Analyzed Data"), joins.Count(j => !j.Applied));

    bool CanJoins => !Running && SelectedApp is not null && _hasJoins;

    /// <summary>A module needs a validated (or edited) recipe of a store of the selected app no module parses: what
    /// <see cref="GenerateModule"/> takes (Task 150).</summary>
    bool CanGenerate => !Running && SelectedApp is { } a && _all.Any(r =>
        string.Equals(r.Store.App, a.App.App, StringComparison.OrdinalIgnoreCase) && r.Store.Coverage != UnparsedStores.Parsed &&
        r.Store.Fingerprint != "" && r.Status is RecipeStore.Validated or RecipeStore.Edited);

    /// <summary>Spec task 4: the joins of the selected app kept as validated, and applied again with the threshold.</summary>
    [RelayCommand(CanExecute = nameof(CanJoins))]
    Task ValidateJoins() => KeepJoins(RecipeStore.Validated);

    /// <summary>Spec task 4: the joins of the selected app kept as rejected, and their tables removed from the case.</summary>
    [RelayCommand(CanExecute = nameof(CanJoins))]
    Task RejectJoins() => KeepJoins(RecipeStore.Rejected);

    async Task KeepJoins(string status)
    {
        if (SelectedApp is not { } a) return;
        var app = a.App.App;
        var recipes = RecipeStore.Shared;
        var fp = UnparsedJoins.Fingerprint(UnparsedEnrich.Joinable(_s.AiDbPath, a.App.Stores));
        if (recipes.Current(fp) is not { } current || Recipe.Parse(current.Json).Recipe is not { } joins)
        {
            Info = Core.Loc.T("No joins proposed for {0}: analyze the app with AI first.", app);
            return;
        }
        try
        {
            recipes.Add(fp, app, Core.Loc.T("Joins"), current.Model, status, joins);
            if (status == RecipeStore.Rejected)
            {
                AiReadTables.Remove(_s.AiDbPath, UnparsedJoins.StoreOf(app));
                CaseChanged();
                Info = Core.Loc.T("Joins of {0} rejected: their tables were removed from the case.", app);
                return;
            }
            if (_s.Extraction is not { } x) { Info = Core.Loc.T("The extraction this report was made from is not reachable: locate it in Extraction Files, then scan again."); return; }
            var threshold = Math.Clamp(JoinPercent, 0, 100) / 100.0;
            var (outcomes, problems) = await Task.Run(() => UnparsedEnrich.JoinApp(x, _s.AiDbPath, recipes, app, a.App.Stores, null, null, null, "", "", threshold, CancellationToken.None));
            CaseChanged();
            Info = JoinsLine(outcomes) + string.Concat(outcomes.Select(o => "\n" + o.Join.From + " → " + o.Join.To + ": " + o.Rate.Line()));
            Problems = string.Join("\n", problems);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { Problems = Core.Loc.T("Not kept: {0}", e.Message); }
    }

    /// <summary>Spec task 5: a LEAPP module from the validated recipes of the selected app's databases, run with LEAPP
    /// (only that module) on the same extraction and compared row by row with what LEXIS reads; saved with its test and
    /// the comparison, and installed into this LEXIS only when every row is the same.</summary>
    [RelayCommand(CanExecute = nameof(CanGenerate))]
    async Task GenerateModule()
    {
        if (SelectedApp is not { } a) return;
        var tool = _s.Manifest.IsIos ? "ileapp" : "aleapp";
        var recipes = RecipeStore.Shared;
        var chosen = new List<(UnparsedStore, Recipe)>();
        foreach (var st in a.App.Stores.Where(s => s.Coverage != UnparsedStores.Parsed)) // LEAPP reads those already
            if (st.Fingerprint != "" && recipes.Current(st.Fingerprint) is { Status: RecipeStore.Validated or RecipeStore.Edited } r
                && Recipe.Parse(r.Json).Recipe is { } recipe) chosen.Add((st, recipe));
        if (chosen.Count == 0) { Info = Core.Loc.T("No validated recipe for {0}: validate the recipes of its stores first.", a.Name); return; }
        if (_s.Extraction is not { } x) { Info = Core.Loc.T("The extraction this report was made from is not reachable: locate it in Extraction Files, then scan again."); return; }
        var input = EvidenceOrigin.InputPath(_s);
        var type = input.Contains(" › ", StringComparison.Ordinal) ? null : ModuleGenerator.InputType(input);
        if (type == "fs" && tool == "ileapp" && File.Exists(Path.Combine(input, "Manifest.db"))) type = "itunes";
        if (type is null) { Info = Core.Loc.T("{0} cannot read the extraction again from {1}: the module is checked on a folder, zip or tar extraction.", tool, input == "" ? "?" : input); return; }
        var m = ModuleGenerator.Generate(tool, a.App.App, chosen, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (m.Artifacts.Count == 0) { Info = Core.Loc.T("No database of {0} has a validated recipe: a module reads SQLite databases.", a.Name); return; }
        var work = Path.Combine(Core.TempWork.Root, "AleappReader", Guid.NewGuid().ToString("N")); // deleted with the session after a crash
        Running = true;
        Problems = "";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var mods = Path.Combine(work, "modules");
            Directory.CreateDirectory(mods);
            await File.WriteAllTextAsync(Path.Combine(mods, m.FileName), m.Code, ct);
            var engine = await Task.Run(() => BundledEngine.Engine(tool), ct)
                         ?? throw new InvalidOperationException(Core.Loc.T("This build carries no {0}: build the program with build.ps1.", tool));
            var busy = Core.Loc.T("Running {0} with the module of {1} only…", tool, a.Name);
            Info = busy;
            var log = new Progress<string>(l => Info = busy + "\n" + l);
            var manifest = await ExtractionRunner.RunAsync(engine, new ExtractionOptions(type, input, Path.Combine(work, "out"),
                [.. m.Artifacts.Select(t => t.Key)], null, null, CustomArtifacts: mods), log, null, ct);
            var lava = Path.Combine(Path.GetDirectoryName(manifest)!, "_lava_artifacts.db");
            var checks = await Task.Run(() => m.Artifacts.Select(t =>
            {
                using var o = OpenedStore.Open(x, t.Store.Path, t.Store.Type);
                return o is null ? null : ModuleGenerator.Compare(lava, t, o);
            }).ToList(), ct);
            var verified = checks.All(c => c is { Verified: true });
            var report = new StringBuilder()
                .AppendLine(verified ? Core.Loc.T("Module {0} verified: every row {1} read with it is the one LEXIS reads with the recipes.", m.FileName, tool)
                                     : Core.Loc.T("Module {0} not verified: some rows differ from what LEXIS reads with the recipes.", m.FileName));
            for (var i = 0; i < checks.Count; i++)
                report.AppendLine(checks[i]?.Line() ?? Core.Loc.T("{0}: the store could not be opened again.", m.Artifacts[i].Name));
            foreach (var c in checks.OfType<ModuleCheck>())
            {
                if (c.NotCompared.Count > 0) report.AppendLine(Core.Loc.T("{0}: compared only as empty or not: {1}", c.Artifact.Name, string.Join(", ", c.NotCompared)));
                foreach (var d in c.Differences) report.AppendLine("  " + d);
            }
            foreach (var l in m.Left) report.AppendLine(l);
            Info = report.ToString().TrimEnd();
            var f = new SaveFileDialog { Title = Core.Loc.T("Save the module, its test and the comparison"), FileName = m.FileName, Filter = "Python|*.py" };
            if (f.ShowDialog() != true) return;
            var dir = Path.GetDirectoryName(f.FileName)!;
            await File.WriteAllTextAsync(f.FileName, m.Code, ct);
            await File.WriteAllTextAsync(Path.Combine(dir, m.TestFileName), m.Test, ct);
            await File.WriteAllTextAsync(Path.ChangeExtension(f.FileName, ".check.txt"), Info, ct);
            if (verified) Install(f.FileName, tool, a.Name);
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Cancelled."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException or System.ComponentModel.Win32Exception)
        {
            Problems = Core.Loc.T("Module not checked: {0}", e.Message);
        }
        finally
        {
            Running = false;
            try { await Core.TempWork.Delete(new DirectoryInfo(work)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Task 101: the installed LEXIS, whose installer writes LEXIS.installed beside the exe; the portable exe has
    /// none, and there a module is only saved, never installed among LEXIS's modules.</summary>
    static bool InstalledEdition => File.Exists(Path.Combine(AppContext.BaseDirectory, "LEXIS.installed"));

    /// <summary>Installs the module at <paramref name="path"/> among this LEXIS's modules of <paramref name="tool"/>, asked
    /// first; in the portable LEXIS it says the module stays where it was saved.</summary>
    void Install(string path, string tool, string what)
    {
        var name = Path.GetFileName(path);
        if (!InstalledEdition) { Info += "\n" + Core.Loc.T("{0} is saved; a module is installed among LEXIS's modules only in the installed LEXIS, not in the portable one.", name); return; }
        if (System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow,
                Core.Loc.T("Install {0} into this LEXIS? {1} then reads {2} with it on every processing.", name, tool, what),
                "LEXIS", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
        var into = ModuleGenerator.InstalledFolder(tool);
        Directory.CreateDirectory(into);
        File.Copy(path, Path.Combine(into, name), true);
        Info += "\n" + Core.Loc.T("Installed in {0}.", into);
    }

    /// <summary>Task 101: a LEAPP module from elsewhere (one LEXIS wrote, or the examiner's own). Its requirements are shown
    /// (what it imports and declares), then LEAPP loads it alone on an empty folder with the Python that will run it: an
    /// import it lacks or a syntax error stops it there; installed only when it loads, and only in the installed LEXIS.</summary>
    [RelayCommand(CanExecute = nameof(Idle))]
    async Task ImportModule()
    {
        var tool = _s.Manifest.IsIos ? "ileapp" : "aleapp";
        var f = new OpenFileDialog { Title = Core.Loc.T("Import a {0} module", tool), Filter = "Python|*.py" };
        if (f.ShowDialog() != true) return;
        var name = Path.GetFileName(f.FileName);
        var work = Path.Combine(Core.TempWork.Root, "AleappReader", Guid.NewGuid().ToString("N")); // deleted with the session after a crash
        Running = true;
        Problems = "";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            var needs = ModuleGenerator.Needs(await File.ReadAllTextAsync(f.FileName, ct));
            if (needs.Keys.Count == 0) { Problems = Core.Loc.T("{0} is not a LEAPP module: it has no __artifacts_v2__ with artifacts.", name); return; }
            var mods = Path.Combine(work, "modules");
            var empty = Path.Combine(work, "empty");
            Directory.CreateDirectory(mods);
            Directory.CreateDirectory(empty);
            File.Copy(f.FileName, Path.Combine(mods, name));
            var engine = await Task.Run(() => BundledEngine.Engine(tool), ct)
                         ?? throw new InvalidOperationException(Core.Loc.T("This build carries no {0}: build the program with build.ps1.", tool));
            var requirements = needs.Line(tool);
            Info = requirements + "\n" + Core.Loc.T("Loading {0} with {1}…", name, tool);
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            string? failed = null;
            try
            {
                await ExtractionRunner.RunAsync(engine, new ExtractionOptions("fs", empty, Path.Combine(work, "out"), [.. needs.Keys], null, null,
                    CustomArtifacts: mods), new Collect(lines), null, ct);
            }
            catch (InvalidOperationException e) { failed = e.Message; }
            failed = ModuleGenerator.NotLoaded(name, lines) ?? failed;
            if (failed is not null) { Info = requirements; Problems = Core.Loc.T("{0} does not run with {1}: {2}", name, tool, failed); return; }
            Info = requirements + "\n" + Core.Loc.T("{0} loads with {1}: {2} artifacts.", name, tool, needs.Keys.Count);
            Install(f.FileName, tool, string.Join(", ", needs.Keys));
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Cancelled."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Problems = Core.Loc.T("Module not checked: {0}", e.Message);
        }
        finally
        {
            Running = false;
            try { await Core.TempWork.Delete(new DirectoryInfo(work)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Every line of a LEAPP run, kept as it arrives (stdout and stderr come on two threads).</summary>
    sealed class Collect(System.Collections.Concurrent.ConcurrentQueue<string> lines) : IProgress<string>
    {
        public void Report(string value) => lines.Enqueue(value);
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    void Cancel() => _cts?.Cancel();

    partial void OnSelectedChanged(UnparsedRow? value) => _ = Show(value);

    async Task Show(UnparsedRow? row)
    {
        var shown = ++_shown;
        _opened?.Dispose();
        _opened = null;
        History.Clear();
        ClearResult();
        Choices.Clear();
        _facts.Clear();
        RecipeJson = "";
        RecipeStatus = "";
        Problems = "";
        if (row is null) { Schema = ""; return; }
        var st = row.Store;
        if (!st.Readable) { Schema = st.Note == "" ? Core.Loc.T("No table to read.") : st.Note; return; }
        Schema = Core.Loc.T("Opening…");
        try
        {
            var (opened, history, facts) = await Task.Run(() =>
            {
                var o = _s.Extraction is { } x ? OpenedStore.Open(x, st.Path, st.Type) : null;
                // the facts of every column, read once: shown to the examiner and sent to the AI
                var f = o?.Tables.ToDictionary(t => t.Name, o.Facts, StringComparer.Ordinal);
                return (o, RecipeStore.Shared.History(RecipeKey(st)), f);
            });
            if (shown != _shown) { opened?.Dispose(); return; }
            _opened = opened;
            if (opened is null || facts is null) { Schema = Core.Loc.T("The store could not be read from the extraction."); return; }
            foreach (var (k, v) in facts) _facts[k] = v;
            foreach (var t in opened.Tables) Choices.Add(new TableChoice(t));
            Schema = string.Join("\n\n", opened.Tables.Select(t => $"{t.Name} ({Core.Loc.T("{0:N0} rows", t.Rows)})\n" +
                string.Join("\n", facts[t.Name].Select(c => c.Line(t.Rows))))) + (st.Note == "" ? "" : "\n\n" + st.Note);
            foreach (var h in history) History.Add(h);
            if (history.FirstOrDefault() is { } current) { RecipeJson = Pretty(current.Json); RecipeStatus = current.Status; }
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (shown == _shown) Schema = Core.Loc.T("The store could not be read: {0}", e.Message);
        }
    }

    static string Pretty(string json) => Recipe.Parse(json).Recipe?.ToJson() ?? json;

    /// <summary>Asks the text model for a recipe of the checked tables, with what the examiner chose to send: the structure,
    /// the facts of every column read from every row, three rows a table, or the whole file; pseudonymized when that is
    /// on, in as many requests as the model's context needs. The answer is checked against the schema and kept.</summary>
    [RelayCommand(CanExecute = nameof(CanAsk))]
    async Task AskAi()
    {
        if (Selected is not { } row || _opened is not { } opened) return;
        var tables = Choices.Where(c => c.Send).Select(c => c.Table).ToList();
        if (tables.Count == 0) { Problems = Core.Loc.T("Check at least one table to send."); return; }
        var mode = SendMode.Mode;
        var st = row.Store;
        if (mode == StoreSend.WholeFile && st.Type is not (UnparsedStores.Json or UnparsedStores.Preferences or UnparsedStores.Xml))
        {
            Problems = Core.Loc.T("Only a JSON or XML file can be sent whole: choose another option.");
            return;
        }
        var language = Settings.Current.Ai.AnswerLanguage;
        string? file = null;
        // a store a module reads: the artifacts of the report made from it go too, and only what they leave out is asked; their
        // rows only when the mode sends rows (the whole file may fall back to rows: said as sample rows)
        var deep = st.Coverage == UnparsedStores.Parsed;
        var withRows = mode is StoreSend.FactsAndRows or StoreSend.WholeFile;
        await Propose(row, !deep ? Core.Loc.T("{0}: {1:N0} tables of {2}", SendMode.Text, tables.Count, st.Device)
                : withRows ? Core.Loc.T("{0}: {1:N0} tables of {2}, with the columns and sample rows of each artifact of the report that reads it", SendMode.Text, tables.Count, st.Device)
                : Core.Loc.T("{0}: {1:N0} tables of {2}, with the columns of each artifact of the report that reads it", SendMode.Text, tables.Count, st.Device),
            deep ? "Store deeper look" : "Store recipe", budget =>
        {
            // read here, sent below only as the mode allows
            var parsed = deep ? UnparsedStores.ParsedOf(_s, st.Path, 3) : null;
            if (parsed is { Count: 0 }) throw new AiException(Core.Loc.T("No artifact of the report names this store by its exact path: ask for a recipe of the whole store instead."));
            if (mode == StoreSend.WholeFile && _s.Extraction is { } x)
            {
                file = UnparsedStores.FileText(x, st, budget / 2);
                // the artifacts go with the file: when both do not fit, the facts and rows go instead of the file
                if (file is not null && parsed is not null && file.Length + AiText.ParsedBlock(parsed, 0).Length > budget / 2) file = null;
            }
            var rows = mode == StoreSend.FactsAndRows || (mode == StoreSend.WholeFile && file is null);
            return AiText.StoreRecipePrompts(st, tables, t => AiText.TableBlock(t,
                mode == StoreSend.Structure ? null : _facts.GetValueOrDefault(t.Name), rows ? opened.Samples(t, 3) : []), language, budget, file,
                parsed is { } read ? n => AiText.ParsedBlock(read, rows ? n : 0) : null);
        }, () => mode == StoreSend.WholeFile && file is null
            ? Core.Loc.T("The file is longer than the model can read: its facts and three rows a table were sent instead.") : "",
            deep ? AiText.StoreDeepSystem : null);
    }

    /// <summary>Reads up to 200 rows a table with the recipe in the box and sends the AI the recipe, how many rows gave no
    /// plausible time, the range of the decoded times and the first rows, asking it to confirm or correct the recipe; the
    /// answer is kept as a new proposal, and the rows read are shown.</summary>
    [RelayCommand(CanExecute = nameof(HasRecipe))]
    async Task CheckWithRows()
    {
        if (Selected is not { } row || _opened is not { } opened || Checked() is not { } recipe) return;
        if (recipe.Tables.Count == 0) { Problems = Core.Loc.T("The recipe names no table."); return; }
        var st = row.Store;
        var language = Settings.Current.Ai.AnswerLanguage;
        IReadOnlyList<ExtractedTable> trial = [];
        await Propose(row, Core.Loc.T("The recipe and the first rows LEXIS read with it from {0}", st.Device), "Store recipe check", budget =>
        {
            trial = [.. recipe.Tables.Select(t => Recipe.Extract(opened, t, 200))];
            return [AiText.StoreReviewPrompt(st, recipe, opened.Tables, trial, language, budget)];
        }, () =>
        {
            ShowResults(recipe, trial);
            ResultInfo = Core.Loc.T("Test rows sent to the AI: not kept in the case until you read the store.") + " " + ResultInfo;
            return "";
        });
    }

    /// <summary>Sends the prompts made for the model's context to the text model, merges the recipes of the answers, checks
    /// them against the schema and keeps the result as the AI's proposal. <paramref name="system"/>: the system text, when
    /// not the one of a store no parser reads.</summary>
    async Task Propose(UnparsedRow row, string what, string kind, Func<int, IReadOnlyList<string>> prompts, Func<string> after, string? system = null)
    {
        if (_opened is not { } opened) return;
        var ai = Settings.Current.Ai;
        if (!ai.Enabled) { Problems = Core.Loc.T("AI is off in AI settings."); return; }
        var role = ai.AnalysisRole;   // Task 115: the AI analysis's own model, else the text model
        if (ai.ProviderOf(role) is not { } p || role.Model == "") { Problems = Core.Loc.T("Choose a text model in AI settings."); return; }
        var st = row.Store;
        if (!AiViewModel.Confirm(p.Provider, what)) return;
        Running = true;
        Problems = Core.Loc.T("Asking {0}…", role.Model);
        try
        {
            var model = role.Model;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var (recipe, errors) = await Task.Run(async () =>
            {
                var store = AiStore.For(_s);
                var client = ai.Client(p, _s, store);
                var context = await client.ContextOf(model, ct);
                return await UnparsedEnrich.Ask(client, store, p.Provider, model, context, st.Device, kind, prompts(AiText.CharsFor(context ?? 32_768)), ct, system);
            }, ct);
            var note = after();
            if (recipe is null) { Problems = string.Join("\n", errors.Append(note).Where(e => e != "")); return; }
            var (checkedRecipe, found) = recipe.Check(opened.Tables);
            var saved = RecipeStore.Shared.Add(RecipeKey(st), st.App, Path.GetFileName(st.Path), model, RecipeStore.Proposal, checkedRecipe);
            if (Selected != row) return;
            History.Insert(0, saved);
            RecipeJson = checkedRecipe.ToJson();
            RecipeStatus = RecipeStore.Proposal;
            row.Status = RecipeStore.Proposal;
            Problems = string.Join("\n", errors.Concat(found).Append(note).Where(e => e != "")) is { Length: > 0 } text ? text
                : checkedRecipe.Tables.Count == 0 ? Core.Loc.T("The AI found no table worth reading: see its notes.") : "";
        }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or SqliteException
                                       or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            Problems = Core.Loc.T("No recipe: {0}", e.Message);
        }
        finally { Running = false; }
    }

    /// <summary>The recipe as written in the box, checked against the schema; null with the reason shown when it is not one.</summary>
    Recipe? Checked()
    {
        if (_opened is not { } opened) return null;
        var (parsed, error) = Recipe.Parse(RecipeJson);
        if (parsed is null) { Problems = error; return null; }
        var (ok, found) = parsed.Check(opened.Tables);
        Problems = string.Join("\n", found);
        return ok;
    }

    /// <summary>Keeps the recipe as validated when it is the AI's latest proposal unchanged; otherwise as edited by the examiner.</summary>
    [RelayCommand(CanExecute = nameof(HasRecipe))]
    void Validate() => Keep(Checked() is { } r && History.FirstOrDefault(h => h.Status == RecipeStore.Proposal) is { } proposed &&
                            Recipe.Parse(proposed.Json).Recipe?.WithoutNotes().ToJson() == r.WithoutNotes().ToJson()
        ? RecipeStore.Validated : RecipeStore.Edited);

    [RelayCommand(CanExecute = nameof(HasRecipe))]
    void Reject() => Keep(RecipeStore.Rejected);

    void Keep(string status)
    {
        if (Selected is not { } row || Checked() is not { } recipe) return;
        try
        {
            var saved = RecipeStore.Shared.Add(RecipeKey(row.Store), row.Store.App, Path.GetFileName(row.Store.Path), "", status, recipe);
            History.Insert(0, saved);
            RecipeStatus = status;
            row.Status = status;
            if (status == RecipeStore.Rejected && AiReadTables.Remove(_s.AiDbPath, row.Store.Path) > 0)
            {
                ClearResult();
                CaseChanged();
                Info = Core.Loc.T("Recipe rejected: its tables were removed from the case.");
            }
            // validated or edited, a store the enrichment read as a proposal is read again with it: no longer marked to validate
            else if (status != RecipeStore.Rejected && AiReadTables.Entries(_s.AiDbPath).Any(e => e.Store == row.Store.Path)) _ = Extract();
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { Problems = Core.Loc.T("Not kept: {0}", e.Message); }
    }

    /// <summary>Reads the store with the recipe in the box: every value from the store, times decoded where plausible.</summary>
    [RelayCommand(CanExecute = nameof(CanExtract))]
    async Task Extract()
    {
        if (Selected is not { } row || _opened is not { } opened || Checked() is not { } recipe) return;
        Running = true;
        try
        {
            var status = RecipeStatus == "" ? RecipeStore.Edited : RecipeStatus;
            var model = History.FirstOrDefault(h => h.Model != "")?.Model ?? "";
            var st = row.Store;
            var (tables, kept) = await Task.Run(() =>
            {
                // every row kept in the case, so the tables are in the tree, search, timeline and COE, and again when the case is reopened
                var kept = AiReadTables.Save(_s.AiDbPath, st.Path, st.Device, st.App, status, recipe.ToJson(), model, recipe.Tables.Select(t => Recipe.Read(opened, t)));
                // the first rows shown here; the whole table is in the case
                return (recipe.Tables.Select(t => Recipe.Extract(opened, t, PreviewRows)).ToList(), kept);
            });
            CaseChanged();
            Info = Core.Loc.T("{0:N0} tables read from {1} are kept in the case: in the tree under \"{2}\", in search, timeline and COE, and again when the case is reopened.",
                tables.Count, st.Device, Core.Loc.T("New Parsed Apps (AI)"));
            ShowResults(recipe, tables, kept);
        }
        catch (Exception e) when (e is SqliteException or IOException or InvalidOperationException or UnauthorizedAccessException) { Problems = Core.Loc.T("Not read: {0}", e.Message); }
        finally { Running = false; }
    }

    const int PreviewRows = 1000;

    /// <summary>The tables read; <paramref name="kept"/>, when they were kept in the case, the rows kept of each.</summary>
    void ShowResults(Recipe recipe, IReadOnlyList<ExtractedTable> tables, IReadOnlyList<(long Rows, long Flagged)>? kept = null)
    {
        ClearResult();
        for (var i = 0; i < tables.Count; i++)
        {
            var t = tables[i];
            var name = $"{t.Artifact} ({t.Table})";
            _results[name] = (t, kept?[i], recipe.Tables[i]);
            ResultTables.Add(name);
        }
        SelectedResult = ResultTables.FirstOrDefault();
        if (tables.Count == 0) ResultInfo = Core.Loc.T("The recipe names no table.");
    }

    void ClearResult()
    {
        _results.Clear();
        ResultTables.Clear();
        ResultRows.Clear();
        ResultColumns = null;
        ResultInfo = "";
    }

    partial void OnSelectedResultChanged(string? value)
    {
        ResultRows.Clear();
        if (value is null || !_results.TryGetValue(value, out var res)) { ResultColumns = null; return; }
        var t = res.Shown;
        ResultColumns = [.. t.Headers.Select(h => new ColumnInfo(h, h, null))];
        foreach (var r in t.Rows) ResultRows.Add(new ExtractedRow(r));
        var (rows, flagged) = res.Kept ?? (t.Rows.Count, t.Flagged);
        ResultInfo = (res.Kept is null
                         ? Core.Loc.T("{0:N0} rows read by LEXIS from the store", rows) + (t.Cut ? " " + Core.Loc.T("(the first ones, for the check)") : "")
                         : Core.Loc.T("{0:N0} rows read by LEXIS from the store and kept in the case", rows) +
                           (t.Cut ? "; " + Core.Loc.T("the first {0:N0} shown here, every row in the tree and in Export CSV", t.Rows.Count) : "")) +
                     (flagged > 0 ? "; " + Core.Loc.T("{0:N0} with a time that is not plausible, left as stored", flagged) : "") + ". " +
                     Core.Loc.T("Labels and time formats come from the recipe ({0}).", RecipeStatusText);
    }

    /// <summary>The table shown as CSV, headed by its store, its recipe and how it was made; the recipe beside it.</summary>
    bool CanExportCsv => !Running && SelectedResult is not null;

    [RelayCommand(CanExecute = nameof(CanExportCsv))]
    async Task ExportCsv()
    {
        if (Selected is not { } row || SelectedResult is not { } name || !_results.TryGetValue(name, out var res) || _opened is not { } opened) return;
        var t = Recipe.Read(opened, res.From); // every row of the table with the recipe it was read with, not only those shown
        var dlg = new SaveFileDialog { Title = Core.Loc.T("Export CSV"), Filter = "CSV (*.csv)|*.csv",
                                       FileName = $"{Path.GetFileName(row.Store.Path)}-{t.Table}.csv" };
        if (dlg.ShowDialog() != true) return;
        var (file, status) = (dlg.FileName, RecipeStatus);
        Running = true;
        try
        {
            await Task.Run(() =>
            {
                using var w = new StreamWriter(file, false, new UTF8Encoding(true));
                w.WriteLine($"# {row.Store.Device} · {row.Store.App} · table {t.Table} · exported {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC by LEXIS");
                w.WriteLine($"# recipe: {status} · labels and time formats proposed with the help of AI; every value read by LEXIS from the store");
                w.WriteLine(string.Join(",", t.Headers.Select(CsvExporter.Cell)));
                foreach (var r in t.Rows) w.WriteLine(string.Join(",", r.Cells.Select(CsvExporter.Cell)));
            });
            File.WriteAllText(Path.ChangeExtension(dlg.FileName, ".recipe.json"), RecipeJson);
            ResultInfo = Core.Loc.T("Exported to {0}", dlg.FileName);
            ExportLog.Add($"Unparsed store {row.Store.Device}: {t.Table} (CSV)", dlg.FileName, "", _s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException) { ResultInfo = Core.Loc.T("Not exported: {0}", e.Message); }
        finally { Running = false; }
    }

    /// <summary>The list of stores as CSV: the study list of what no module reads.</summary>
    bool CanExportList => !Running && _all.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExportList))]
    void ExportList()
    {
        var dlg = new SaveFileDialog { Title = Core.Loc.T("Export CSV"), Filter = "CSV (*.csv)|*.csv", FileName = "unparsed-stores.csv" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            using (var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(true)))
            {
                w.WriteLine($"# stores of the extraction and how the report's modules cover them · exported {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC by LEXIS");
                w.WriteLine("App,Path on the device,Type,Size,Tables,Rows,Fields,Coverage,Recipe,Fingerprint,Note");
                foreach (var r in _all)
                    w.WriteLine(string.Join(",", new[] { r.Store.App, r.Store.Device, r.Store.Type, r.Store.Size.ToString(CultureInfo.InvariantCulture),
                        r.Store.Tables.ToString(CultureInfo.InvariantCulture), r.Store.Rows.ToString(CultureInfo.InvariantCulture),
                        r.Store.Fields.ToString(CultureInfo.InvariantCulture), !r.Store.NotRead ? r.Store.Coverage : r.Store.Matched ? "Not read by any module (matched by a module's pattern)" : "Not read by any module", r.Status, r.Store.Fingerprint, r.Store.Note }
                        .Select(CsvExporter.Cell)));
            }
            Info = Core.Loc.T("Exported to {0}", dlg.FileName);
            ExportLog.Add("Unparsed stores (CSV)", dlg.FileName, _all.Count.ToString(CultureInfo.InvariantCulture), _s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Info = Core.Loc.T("Not exported: {0}", e.Message); }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    void OpenInFiles()
    {
        if (Selected is { } row) _main.ShowInFiles(row.Store.Path, _s);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _opened?.Dispose();
    }
}
