using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using AleappReader.Core.Coe;
using AleappReader.Core.Modules;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

public enum NodeKind { Summary, Timeline, Map, Gallery, Documents, Tagged, Search, Indicators, Files, Group, Category, Artifact, Chats, ChatApp, ChatAccount,
                       Device, CoPresence, CommonContacts, Statistics, Case, ChatType, Emails, EmailApp, EmailAccount, ChatMedia, SearchQuery, App, Coe, Unparsed }

/// <summary>One report open in the reader: the only one, or a device of an investigation case, with the name and colour
/// the case gives it and the path it was opened from.</summary>
public sealed partial class Device(CaseSession session, string label, string color, string path = "") : ObservableObject
{
    public CaseSession Session { get; } = session;
    [ObservableProperty] private string label = label;
    [ObservableProperty] private string color = color;
    public string Path { get; } = path;
    public bool IsIos => Session.Manifest.IsIos;
    public string Platform => IsIos ? "iOS" : "Android";

    string? _identity;
    /// <summary>The phone itself, as its extraction records it: the model (a readable one before a product code) and the name the
    /// owner gave it ("&lt;model&gt; · &lt;device name&gt;"); "" when neither is recorded. Read once: call it off the UI thread first.</summary>
    public string Identity => _identity ??= IdentityOf(Session);
    /// <summary>The phone with the report's label after it, in brackets (the label alone when the phone is not recorded).</summary>
    public string Shown => Identity == "" ? Label : Label == "" ? Identity : $"{Identity} ({Label})";

    static string IdentityOf(CaseSession s)
    {
        try
        {
            var glance = SummaryViewModel.GlanceOf(UfdInfo.ForExtraction(EvidenceOrigin.InputPath(s))?.Summary() ?? [], LeappDeviceInfo.Read(s.RootDir));
            string? Get(string name) => glance.FirstOrDefault(f => f.Name == name)?.Value.Split('\n') is { Length: > 0 } v ? v.FirstOrDefault(x => x.Contains(' ')) ?? v[0] : null;
            return string.Join(" · ", new[] { Get("Model") ?? Get("Manufacturer"), Get("Device name") }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Xml.XmlException
                                      or System.Text.Json.JsonException or ObjectDisposedException)
        {
            return "";
        }
    }
}

/// <summary>An investigation case open in the reader: its file, name and number, and its devices in the examiner's order.
/// The default case, NO CASE, has no file: it holds the reports opened on their own and is never saved.</summary>
public sealed class OpenCase(string file, string name, string number)
{
    public string File { get; } = file;
    public bool IsDefault => File == "";
    public string Name { get; } = name;
    public string Number { get; } = number;
    public List<Device> Devices { get; } = [];
    /// <summary>The file's save time when read or last saved here: a save over a newer one (another LEXIS) is refused.</summary>
    public long? Modified { get; set; } = file == "" ? null : LexisCase.ModifiedOf(file);
    public string Title => string.Join(" ", new[] { Name, Number }.Where(x => x != "")) is { Length: > 0 } t ? t : System.IO.Path.GetFileNameWithoutExtension(File);
    /// <summary>The case's search node, its joint timeline node and its last search (for the search box and its counts).</summary>
    public NodeViewModel? SearchNode { get; set; }
    public NodeViewModel? JointTimeline { get; set; }
    public SearchViewModel? LastSearch { get; set; }

    /// <summary>Asks before a format 1 case file is converted to format 2. True when the file may be written; a file whose format
    /// cannot be read is not written (Save would read it again and could convert it without asking).</summary>
    public static bool ConfirmConversion(string file)
    {
        try { if (!System.IO.File.Exists(file) || LexisCase.FormatOf(file) != 1) return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(e.Message, Core.Loc.T("Save investigation case"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var copy = System.IO.Path.GetFileName(file) + ".v1.json";
        return MessageBox.Show(
            System.IO.File.Exists(file + ".v1.json")   // Save never overwrites an existing copy
                ? Core.Loc.T("This case file is in the old format (1). Saving converts it to format 2 (SQLite); {0} already exists and is kept as it is, so this file in format 1 is not kept.", copy)
                : Core.Loc.T("This case file is in the old format (1). Saving converts it to format 2 (SQLite); the old file is kept as {0}.", copy),
            Core.Loc.T("Convert case file"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
    }

    public bool Save(bool confirmed = false)
    {
        if (IsDefault) return true;
        if (!confirmed && !ConfirmConversion(File)) return false;
        Modified = new LexisCase(Name, Number, [.. Devices.Select(d => new LexisDevice(d.Path, d.Label, d.Color))]).Save(File, expectedModified: Modified);
        return true;
    }
}

public partial class NodeViewModel : ObservableObject
{
    public required string Title { get; init; }
    public required NodeKind Kind { get; init; }
    public string Glyph { get; init; } = "";
    /// <summary>A text shown under the title in the tooltip (the AI's description of an app it read, the path of a store).</summary>
    public string? Description { get; init; }
    public string Tip => string.IsNullOrWhiteSpace(Description) ? Title : Title + "\n\n" + Description;
    public ArtifactInfo? Artifact { get; init; }
    /// <summary>The device the node belongs to; null for the views across every device of an investigation case.</summary>
    public CaseSession? Session { get; set; }
    /// <summary>The device's colour on a device node.</summary>
    public string? Color { get; init; }
    /// <summary>The device a device node stands for (its name, platform and colour).</summary>
    public Device? Device { get; init; }
    /// <summary>The investigation case of a case node and of the views across its devices.</summary>
    public OpenCase? Case { get; init; }
    /// <summary>The local account a ChatAccount node lists the chats of.</summary>
    public string? Account { get; init; }
    /// <summary>The column filter an Artifact node opens its table with (a browser of the Chromium artifacts).</summary>
    public ColumnFilter? Filter { get; init; }
    /// <summary>The Data by application node, whose artifacts are also in their macro categories.</summary>
    public bool Apps { get; init; }
    /// <summary>The app an App node of Data by application stands for, and the origin group it is listed under.</summary>
    public AppEntry? AppEntry { get; init; }
    public string? AppGroup { get; init; }
    /// <summary>The App value (WhatsApp, WhatsApp Business, WhatsApp (Android user 10)…) a node of the Chats tree lists the
    /// chats of; "" for rows that record none, null when not limited.</summary>
    public string? App { get; init; }
    /// <summary>The chat type (Private, Group, Channel, Status) a ChatType node presets in its list.</summary>
    public string? ChatType { get; init; }
    /// <summary>The chat artifacts an app, account or type node of the Chats tree lists together, or the artifacts of a
    /// Stories folder.</summary>
    public IReadOnlyList<ArtifactInfo>? ChatArtifacts { get; init; }
    /// <summary>Under an app of Data by application whose module other apps read too (WhatsApp, WhatsApp Business): the App
    /// and Backup values it keeps (<see cref="AppCatalog.Mine(AppEntry, IEnumerable{ArtifactInfo})"/>); null keeps all.</summary>
    public Func<string, bool>? Mine { get; init; }
    /// <summary>The categories (modules) a Communications app shows (<see cref="ChatTree.ByOrigin"/>); null: its chats' own.</summary>
    public IReadOnlyList<string>? Categories { get; init; }
    /// <summary>The view of a node whose results take a run to make (indicators, co-presence, common contacts, files), kept
    /// so that going to another node and back finds them again.</summary>
    public object? Kept { get; set; }
    public ObservableCollection<NodeViewModel> Children { get; } = [];
    [ObservableProperty] private string countText = "";
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isSelected;
    public bool IsEmpty => Kind == NodeKind.Artifact && Artifact!.RecordCount == 0;

    /// <summary>The artifacts under the node, at any depth.</summary>
    public IEnumerable<ArtifactInfo> Artifacts() => ChatArtifacts ?? Children.SelectMany(c => c.Artifact is { } a ? [a] : c.Artifacts());

    /// <summary>This node is an unlockable vault inventory (gets the padlock).</summary>
    public bool IsVault => Artifact is { } a && AleappReader.Core.VaultCatalog.ForInventory(a.TableName) is not null;

    [ObservableProperty] private bool vaultUnlocked;

    public string? LockGlyph => IsVault ? "" : null;                       // Segoe MDL2 "Lock"
    public System.Windows.Media.Brush LockBrush =>
        VaultUnlocked ? System.Windows.Media.Brushes.SeaGreen : System.Windows.Media.Brushes.Goldenrod;

    partial void OnVaultUnlockedChanged(bool value) => OnPropertyChanged(nameof(LockBrush));

    /// <summary>Recompute the padlock from the sidecar off the UI thread, then set the observable on the awaiting
    /// (UI) context. Reads the lava table read-only; never writes.</summary>
    public async Task RefreshVaultLockAsync()
    {
        if (!IsVault || Session is not { } s || Artifact is not { } a) return;
        var state = await Task.Run(() => AleappReader.Core.VaultLockState.Of(s, a, AleappReader.Core.VaultOverlay.Load(s)));
        VaultUnlocked = state.AllUnlocked;
    }
}

/// <summary>A category of the tree opened: its artifacts, each with its app and records, most records first; one opens
/// its table. User Accounts &amp; Details shows the device's account cards above them.</summary>
public partial class CategoryViewModel : ObservableObject
{
    readonly MainViewModel _main;

    public CategoryViewModel(MainViewModel main, NodeViewModel node, CaseSession s)
    {
        _main = main;
        Title = node.Title;
        Artifacts = [.. node.Artifacts().Distinct().OrderByDescending(a => a.RecordCount)];
        if (Title == MacroCategories.Accounts.Name)
            _ = AccountCardView.LoadAsync(s).ContinueWith(t => AccountCards = t.IsCompletedSuccessfully ? t.Result : [], TaskScheduler.FromCurrentSynchronizationContext());
    }

    public string Title { get; }
    public IReadOnlyList<ArtifactInfo> Artifacts { get; }
    public string Info => (Artifacts.Count == 1 ? Core.Loc.T("{0:N0} artifact · {1:N0} records", 1, Artifacts.Sum(a => a.RecordCount))
        : Core.Loc.T("{0:N0} artifacts · {1:N0} records", Artifacts.Count, Artifacts.Sum(a => a.RecordCount)));
    /// <summary>The account cards, for User Accounts &amp; Details; null for another category or while they are read.</summary>
    [ObservableProperty] private IReadOnlyList<AccountCardView>? accountCards;
    [ObservableProperty] private AccountCardView? selectedAccount;

    partial void OnSelectedAccountChanged(AccountCardView? value) => value?.Show(_main.Details);

    [RelayCommand]
    void Open(ArtifactInfo? a) { if (a is not null) _main.NavigateTo(a); }
}

/// <summary>A tab of the main area: one per opened tree node, chat or map; <see cref="Key"/> finds it again.</summary>
public partial class TabViewModel : ObservableObject
{
    public required string Key { get; init; }
    /// <summary>The navigation tab this one is (the single one or a group's): the next view of it takes its place.</summary>
    public string? Slot { get; init; }
    public required string Header { get; init; }
    public string Glyph { get; init; } = "";
    public bool CanClose { get; init; } = true;
    public NodeViewModel? Node { get; set; }
    /// <summary>The device the tab shows; null for a view across devices.</summary>
    public CaseSession? Session { get; init; }
    /// <summary>In an investigation case, the device the tab shows: its dot, platform and name mark the tab and the view.</summary>
    public Device? Device { get; init; }
    /// <summary>The investigation case of a view across its devices.</summary>
    public OpenCase? Case { get; init; }
    [ObservableProperty] private object? content;

    // a table view holds an open cursor on the case database
    partial void OnContentChanged(object? oldValue, object? newValue) => (oldValue as IDisposable)?.Dispose();
}

/// <summary>Shell: owns the open case, the navigation tree, the current view and the details pane.</summary>
public partial class MainViewModel : ObservableObject
{
    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public DetailsViewModel Details { get; }
    public IReadOnlyList<TimeZoneInfo> Zones { get; } = TimeZoneInfo.GetSystemTimeZones();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCase), nameof(WindowTitle))]
    [NotifyCanExecuteChangedFor(nameof(PortableCaseCommand), nameof(SearchCommand), nameof(CloseCaseCommand), nameof(AnalyzeWithAiCommand), nameof(OpenUnparsedCommand))]
    private CaseSession? session;
    [ObservableProperty] private TabViewModel? selectedTab;
    public ObservableCollection<TabViewModel> Tabs { get; } = [];
    [ObservableProperty] private NodeViewModel? selectedNode;
    [ObservableProperty] private string status = Core.Loc.T("Open an ALEAPP report folder, a _lava_data.lava file or a portable case.");
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool busy;
    /// <summary>Set while an altered portable case is open; shown above everything until the case is closed.</summary>
    [ObservableProperty] private string? packageWarning;
    [ObservableProperty] private TimeZoneInfo zone = ValueFormatter.Zone;

    /// <summary>The reports open, the devices of the cases open. <see cref="Session"/> is the one of the tab in front.</summary>
    public List<Device> Devices { get; } = [];
    /// <summary>The cases open: NO CASE first, then the investigation cases in the order they were opened; none when
    /// nothing is open.</summary>
    public List<OpenCase> Cases { get; } = [];
    OpenCase NoCase()
    {
        if (Cases.FirstOrDefault(c => c.IsDefault) is { } n) return n;
        Cases.Insert(0, n = new OpenCase("", Core.Loc.T("NO CASE"), ""));
        return n;
    }
    internal static bool SamePath(string a, string b) =>
        string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    /// <summary>The files of the open investigation cases: a new case is not saved over one of them.</summary>
    List<string> OpenCaseFiles() => [.. Cases.Where(c => !c.IsDefault).Select(c => c.File)];
    /// <summary>The tree starts from the cases: each case, the views across its devices, then each device.</summary>
    public bool HasCase => Cases.Count > 0;
    /// <summary>What a restart opens again: each investigation case's file, and the reports opened on their own.</summary>
    public List<string> CasePaths() => [.. Cases.Where(c => !c.IsDefault).Select(c => c.File)
        .Concat(Devices.Where(d => !Cases.Any(c => !c.IsDefault && c.Devices.Contains(d))).Select(d => d.Path)).Where(p => p != "")];
    readonly Dictionary<ArtifactInfo, CaseSession> _owner = new(ReferenceEqualityComparer.Instance);

    /// <summary>The device a record of this artifact is on (artifacts are told apart by instance, not by table name,
    /// since every device has its own get_chat).</summary>
    public CaseSession? SessionOf(ArtifactInfo a) => _owner.GetValueOrDefault(a) ?? Session;
    public Device? DeviceOf(CaseSession? s) => Devices.FirstOrDefault(d => d.Session == s);
    public OpenCase? CaseOf(CaseSession? s) => Cases.FirstOrDefault(c => c.Devices.Any(d => d.Session == s));
    /// <summary>A device's key in the tab keys: the same while it is open, whatever its place or case.</summary>
    static int Dev(CaseSession? s) => s is null ? -1 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s);
    static int Id(OpenCase c) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c);

    static string DevicesText(int n) => n == 1 ? Core.Loc.T("{0} device", n) : Core.Loc.T("{0} devices", n);

    public string WindowTitle => !HasCase ? $"{Core.LeLicence.Title} — LEAPP Reader"
        : $"{Core.LeLicence.Title} — {string.Join(" · ", Cases.Where(c => !c.IsDefault || c.Devices.Count > 0).Select(c => c.Title))} (" + DevicesText(Devices.Count) + ")";

    /// <summary>After the LE licence was imported or removed (Tools > LE plugins): the title names its holder.</summary>
    public void LicenceChanged() => OnPropertyChanged(nameof(WindowTitle));

    /// <summary>After the cases open changed: the window title and what can be done with nothing or something open.</summary>
    void CasesChanged()
    {
        OnPropertyChanged(nameof(HasCase));
        OnPropertyChanged(nameof(WindowTitle));
        foreach (var c in new IRelayCommand[] { PortableCaseCommand, SearchCommand, CloseCaseCommand, AnalyzeWithAiCommand, OpenUnparsedCommand,
                     ExportAnalysisStateCommand, ImportAnalysisStateCommand }) c.NotifyCanExecuteChanged();
    }
    public IEnumerable<string> RecentCases => Settings.Current.RecentCases;

    public MainViewModel()
    {
        Details = new DetailsViewModel(this);
        UpdateMcp();
        // the jobs mark and save from any thread: the views hear it on theirs
        AiBusy.Changed += (db, keys) =>
        {
            var set = keys.ToHashSet(StringComparer.Ordinal);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                foreach (var t in Tabs) (t.Content as IAiMarks)?.AiBusyChanged(db, set);
                Details.AiBusyChanged(db, set);
            });
        };
        AiStore.Saved += (db, r) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Details.AiSaved(db, r));
    }

    McpHttpServer? _mcpHttp;
    string? _mcpAsked; // the address the settings gave when it started (it may serve on a later port)
    volatile McpServer? _mcp;
    /// <summary>What the MCP server is doing, for the AI settings.</summary>
    public string McpState { get; private set; } = "";

    // the server follows the device in front; each device's tool answers go to its own AI base
    partial void OnSessionChanged(CaseSession? value)
    {
        if (value is null) { _mcp = null; return; }
        var store = AiStore.For(value);
        _mcp = new McpServer(value, store, McpServer.ExternalRun + DateTime.UtcNow.ToString("yyyyMMddHHmmss"))
        { Masking = Settings.Current.Ai.PseudoMcp ? new(() => Pseudonymizer.For(value, store), LazyThreadSafetyMode.PublicationOnly) : null };
    }

    /// <summary>Starts or stops the MCP server inside LEXIS as the AI settings say.</summary>
    public void UpdateMcp()
    {
        var ai = Settings.Current.Ai;
        if (_mcp is not null && (_mcp.Masking is not null) != ai.PseudoMcp) OnSessionChanged(Session); // pseudonymization turned on or off
        if (ai.McpAllowed && ai.McpSecret == "") { ai.McpSecret = McpHttpServer.NewToken(); Settings.Current.Save(ai: true); }
        else if (ai.McpTokenWasClear) { ai.McpTokenWasClear = false; Settings.Current.Save(ai: true); } // the same token, now saved encrypted
        if (_mcpHttp is not null && (!ai.McpAllowed || _mcpAsked != ai.McpUrl)) { _mcpHttp.Dispose(); _mcpHttp = null; }
        if (ai.McpAllowed && _mcpHttp is null)
        {
            // the port set, or the next free ones: another LEXIS running beside this one already serves on it
            System.Net.HttpListenerException? failed = null;
            for (var port = ai.McpPort; port < ai.McpPort + 10 && _mcpHttp is null && port <= 65535; port++)
                try { _mcpHttp = new McpHttpServer(() => _mcp, port, ai.McpSecret); }
                catch (System.Net.HttpListenerException e) { failed ??= e; }
            if (_mcpHttp is null) { McpState = Core.Loc.T("The MCP server cannot start on port {0}: {1}", ai.McpPort, failed?.Message ?? ""); return; }
            _mcpAsked = ai.McpUrl;
        }
        McpState = _mcpHttp is null ? Core.Loc.T("Off.")
            : _mcpHttp.Url == ai.McpUrl ? Core.Loc.T("On, at {0}, serving the case open in LEXIS (the device in front).", _mcpHttp.Url)
            : Core.Loc.T("On, at {0}, serving the case open in this LEXIS: port {1} is taken (another LEXIS running?), so clients set for it reach that one.", _mcpHttp.Url, ai.McpPort);
    }

    /// <summary>Brings the tab with this key forward, opening it first if needed; <paramref name="replace"/> swaps its view.</summary>
    void Show(string key, string header, string glyph, Func<object> make, NodeViewModel? node = null, bool replace = false, CaseSession? session = null,
              OpenCase? @case = null)
    {
        var tab = Tabs.FirstOrDefault(t => t.Key == key);
        session ??= node?.Session;
        if (tab is null)
        {
            var slot = SlotOf(node);
            tab = new TabViewModel { Key = key, Slot = slot, Header = header, Glyph = glyph, Node = node, Session = session,
                                     Device = HasCase ? DeviceOf(session) : null, Case = @case ?? node?.Case ?? CaseOf(session), Content = make() };
            // the tab of the single navigation tab or of the node's group takes the new view in its place
            if (slot is not null && Tabs.FirstOrDefault(t => t.Slot == slot) is { } held)
            {
                Tabs[Tabs.IndexOf(held)] = tab;
                held.Content = null;
            }
            else Tabs.Add(tab);
        }
        else
        {
            if (replace) tab.Content = make();
            if (node is not null) tab.Node = node; // the same artifact under its category and under its app
        }
        SelectedTab = tab;
    }

    /// <summary>The tab a view goes into as the settings say: the single navigation tab, or the tab of the node's group (its
    /// first ancestor, or itself, that is not a case, a device or a fold such as Analyzed Data); null for a tab of its own.</summary>
    string? SlotOf(NodeViewModel? node)
    {
        if (Settings.Current.SingleNavigationTab) return "single";
        if (!Settings.Current.NavigationGroupTabs || node is null) return null; // ponytail: a chat or a map opened from a view gets its own tab
        var path = Walk(Nodes).FirstOrDefault(x => x.Node == node).Path ?? [];
        // a case's or a device's own view (its summary) belongs to no group: a tab of its own
        return path.Append(node).FirstOrDefault(n => n.Kind is not (NodeKind.Case or NodeKind.Device or NodeKind.Group or NodeKind.App)) is { } g ? "group|" + KeyOf(g) : null;
    }

    const string BrowserColumn = "Browser Name";
    /// <summary>A report or device value in a tab key, its separators escaped, so two different nodes or chats never share a key.</summary>
    static string K(string? v) => (v ?? "").Replace("\\", "\\\\").Replace("|", "\\|").Replace(",", "\\,");

    static string KeyOf(NodeViewModel n) => $"{Dev(n.Session)}|{n.Kind}|{K(n.Artifact?.TableName)}|{K(n.Account)}|{n.Filter?.Op}{K(n.Filter?.Value)}" +
        // a node of the Chats tree: its App value, chat type and artifacts, so two same-ID accounts of two installs never share a tab
        (n.App is null && n.ChatType is null && n.ChatArtifacts is null ? ""
            : $"|{K(n.App)}|{n.ChatType}|" + (n.ChatArtifacts is { } ca ? string.Join(",", ca.Select(a => K(a.TableName))) : "")) +
        (n.Session is null && n.Case is { } c ? "|case" + Id(c) : "") + // the views across the devices of one case
        (n.AppEntry is { } ae ? "|app" + K(ae.Id) : "") + // an app of Data by application: its summary
        (n.Kind == NodeKind.Category ? "|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(n) : ""); // categories may share a name

    /// <summary>Keeps the tree on the node of the front tab, so clicking a node whose tab was closed opens it again.</summary>
    partial void OnSelectedTabChanged(TabViewModel? value)
    {
        if (SelectedNode is { } cur && cur != value?.Node) cur.IsSelected = false;
        if (value?.Node is { } n) n.IsSelected = true;
        if (value?.Session is { } s && s != Session) Session = s; // the current device follows the tab in front
        Details.Clear(); // the details belong to the tab left behind
    }

    public void OpenChat(ChatViewModel chat) =>
        Show($"chat|{Dev(SessionOf(chat.Artifact))}|{K(chat.Artifact.TableName)}|{K(chat.Chat.Account)}|{K(chat.Chat.App)}|{K(chat.Chat.Key)}", chat.Chat.Label, "", () => chat, session: SessionOf(chat.Artifact));

    /// <summary>A saved COE of the device or of the case in its own tab, at its newest version.</summary>
    string CoeKey(CoeScope scope, long coeId) =>
        $"coe|{(scope.Case is { } c ? "case" + Id(c) : Dev(scope.Device!.Session).ToString(CultureInfo.InvariantCulture))}|{coeId}";

    /// <summary>Closes the tab of a COE and its analysis window, if open (the COE was deleted).</summary>
    public void CloseCoe(CoeScope scope, long coeId)
    {
        if (Tabs.FirstOrDefault(t => t.Key == CoeKey(scope, coeId)) is not { } tab) return;
        if (tab.Content is CoeViewModel vm) Views.CoeWindow.CloseFor(vm);
        CloseTab(tab);
    }

    public void ShowCoe(CoeScope scope, long coeId, string title)
    {
        try { Show(CoeKey(scope, coeId), title, "", () => new CoeViewModel(this, scope, coeId), session: scope.Device?.Session, @case: scope.Case); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        { Status = Core.Loc.T("Could not read the COE: {0}", e.Message); }
    }

    /// <summary>"Open COE on this…": a new COE anchored on the record, 15 minutes before and after it. A record with no time
    /// (no date column, or every time cell empty) gets the reason in Status and no COE, so the saved list keeps no COE that never opens.</summary>
    public void OpenCoeOnRecord(CaseSession s, ArtifactInfo a, long rowId) => OpenCoeOnRecord(CoeScope.Of(DeviceOf(s)!), s, a, rowId);

    /// <summary>The same in a scope: a case COE is anchored on the record of its device (the device's place among the case's).</summary>
    public void OpenCoeOnRecord(CoeScope scope, CaseSession s, ArtifactInfo a, long rowId)
    {
        var d = scope.Devices.Select(x => x.Session).ToList().IndexOf(s);
        if (d < 0) { Status = Core.Loc.T("This device is no longer in the case."); return; }
        var focus = new CoeFocus([new CoeAnchor(CoeAnchorKind.Record, [d.ToString(CultureInfo.InvariantCulture), a.TableName, rowId.ToString(CultureInfo.InvariantCulture)],
            $"{a.Name} #{rowId}", "user")], CoeCollector.DefaultHalfWindow, CoeCollector.DefaultHalfWindow);
        try { CoeCollector.AnchorSpan([.. scope.Devices.Select(x => x.Session)], focus); }
        catch (CoeCollector.UndatedRecordException) { AskCoePeriod(scope, s, a, rowId); return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        { Status = e.Message; return; }
        NewCoe(scope, Core.Loc.T("COE on {0} #{1}", a.Name, rowId), focus);
    }

    /// <summary>A record with no time (a contact) is the COE's centre all the same: the New COE form opens on its numbers and
    /// e-mail addresses (a subject), and the examiner chooses the period, or the whole extraction.</summary>
    void AskCoePeriod(CoeScope scope, CaseSession s, ArtifactInfo a, long rowId)
    {
        IReadOnlyList<string> ids;
        try { ids = CoeAnchorMatch.IdentifiersOf(s, a.TableName, rowId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        { Status = e.Message; return; }
        if (ids.Count == 0)
        {
            Status = Core.Loc.T("{0} #{1} has no time and names no phone number or e-mail address: open the COE on one of its values.", a.Name, rowId);
            return;
        }
        var node = Walk(Nodes).Select(x => x.Node).FirstOrDefault(n => n.Kind == NodeKind.Coe
            && (scope.Case is { } c ? n.Case == c && n.Session is null : n.Session == s));
        if (node is null) { Status = Core.Loc.T("This device has no Chain of Events."); return; }
        SelectedNode = node;
        if (Tabs.FirstOrDefault(t => t.Key == KeyOf(node))?.Content is CoeListViewModel list)
            list.Prefill("subject: " + string.Join(", ", ids), Core.Loc.T("{0} #{1} has no time: the COE follows its phone numbers and e-mail addresses. Choose the period, or uncheck Only in a period to follow them in the whole extraction.", a.Name, rowId));
    }

    /// <summary>A new COE on a period (Unix seconds, both included), read with <paramref name="before"/> and
    /// <paramref name="after"/> seconds around it; its times are shown in <paramref name="zone"/> (null: the display zone).</summary>
    public void OpenCoeOnPeriod(CoeScope scope, long from, long to, string shown, long before = 0, long after = 0, string? zone = null) =>
        NewCoe(scope, Core.Loc.T("COE {0}", shown), new CoeFocus([CoeAnchorMatch.OfPeriod(from, to, shown)], before, after), zone);

    /// <summary>"New COE on element", "Open COE on a value" and "Open COE on the app": a new COE on every record that names
    /// what was typed or picked (a file name, a number, an account, a text; <see cref="CoeAnchorMatch.OfTyped"/> reads
    /// app:name as an app and two coordinates as a place) on every device of the scope, each of its times read with
    /// <see cref="CoeAnchorMatch.HalfWindow"/> around it. With <paramref name="period"/>, only its records dated in it.</summary>
    public Task OpenCoeOnElement(CoeScope scope, string typed, bool literal = false, CoeAnchor? period = null, CoePartBy partBy = CoePartBy.Records) =>
        NewCoeOn(scope, typed.Trim(), sessions => literal ? [CoeAnchorMatch.OfElement(typed, true)] : CoeAnchorMatch.OfTypedAll(sessions, typed), period, partBy);

    /// <summary>"Open COE on this place": a new COE on every record with a position within
    /// <see cref="CoeAnchorMatch.PlaceMeters"/> of the point, on every device of the scope.</summary>
    public Task OpenCoeOnPlace(CoeScope scope, double lat, double lon)
    {
        var anchor = CoeAnchorMatch.OfPlace(lat, lon);   // the menus offer it for a valid position only
        return NewCoeOn(scope, anchor.Shown, _ => [anchor]);
    }

    /// <summary>"Open COE on the file…": a new COE on the file's names, on the files with the same content on every device of
    /// the scope and on every reference to them (CoeAnchorMatch.OfFile).</summary>
    public Task OpenCoeOnFile(CoeScope scope, CaseSession s, MediaRef file)
    {
        var d = scope.Devices.Select(x => x.Session).ToList().IndexOf(s);
        if (d < 0) { Status = Core.Loc.T("This device is no longer in the case."); return Task.CompletedTask; }
        return NewCoeOn(scope, file.FileName, sessions => [CoeAnchorMatch.OfFile(sessions, d, file)]);
    }

    /// <summary>The anchor is made and its records are searched off the UI thread (every artifact of every device, a file's
    /// copies hashed, the apps of each device read), which takes seconds on a large phone: a tab opens at once and shows it,
    /// with Cancel. Found, the COE's tab takes its place; with no dated record, or an element that cannot be followed, the
    /// reason stays in that tab and no COE is saved, as for a record with no time.</summary>
    async Task NewCoeOn(CoeScope scope, string shown, Func<IReadOnlyList<CaseSession>, IReadOnlyList<CoeAnchor>> anchor, CoeAnchor? period = null,
        CoePartBy partBy = CoePartBy.Records)
    {
        IReadOnlyList<CaseSession> sessions = [.. scope.Devices.Select(x => x.Session)];
        static string Cut(string v) => v.Length > 60 ? v[..59] + "…" : v;
        using var cts = new CancellationTokenSource();
        var title = Core.Loc.T("COE on {0}", Cut(shown));
        var search = new CoeSearchViewModel(title, cts);
        var key = "coe-search|" + Guid.NewGuid().ToString("N");
        Show(key, title, "", () => search, session: scope.Device?.Session, @case: scope.Case);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // the phones by model and name once read (off this thread), their labels until then
        var on = string.Join(", ", scope.Devices.Select(d => d.Label));
        _ = Task.Run(() => string.Join(", ", scope.Devices.Select(d => d.Shown)))
            .ContinueWith(t => on = t.Result, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());
        void Tick() => search.Text = Core.Loc.T("Searching every record of {0} for {1}… {2} s", on, Cut(shown), (int)clock.Elapsed.TotalSeconds);
        Tick();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
        try
        {
            var ct = cts.Token;
            var focus = await Task.Run(() =>
            {
                var a = anchor(sessions);
                ct.ThrowIfCancellationRequested();
                var f = new CoeFocus(period is null ? a : [.. a, period], CoeAnchorMatch.HalfWindow, CoeAnchorMatch.HalfWindow) { PartBy = partBy };
                CoeCollector.AnchorSpan(sessions, f, ct);
                return f;
            }, ct);
            CloseTab(Tabs.FirstOrDefault(t => t.Key == key));
            NewCoe(scope, Core.Loc.T("COE on {0}", Cut(string.Join(" · ", focus.Anchors.Select(a => a.Shown)))), focus);
        }
        catch (OperationCanceledException) { CloseTab(Tabs.FirstOrDefault(t => t.Key == key)); }
        catch (Exception e) { search.Text = e.Message; }   // not awaited by its callers: the reason stays in the tab
        finally
        {
            timer.Stop();
            search.Busy = false;
        }
    }

    void NewCoe(CoeScope scope, string title, CoeFocus focus, string? zone = null)
    {
        // the examiner's default tiers and rules (Configure COE, "Use as default for new COEs")
        var (tiers, rules) = (Settings.Current.CoeTiers, Settings.Current.CoeRules);
        // the display zone: the one every other view shows and the examiner types a period in (the header changes it)
        CreateCoe(scope, title, scope.Paths, focus, zone ?? ValueFormatter.Zone.Id,
            tiers.Count > 0 || rules is not null ? new CoeLayout(Tiers: tiers.Count > 0 ? tiers : null, Rules: rules).ToJson() : "{}", null);
    }

    /// <summary>"Add the other devices of the case" on a device's COE: a case COE whose version 1 is a copy of the version shown (focus,
    /// layout, zone, exclusions), origin Examiner, its change naming where it comes from. The device is the new COE's device 0,
    /// so the record anchor, the exclusions and the highlights keep their indexes; the device's COE stays as it is.</summary>
    public void PromoteCoe(CoeScope from, CoeDocument doc, string version, string title)
    {
        if (from.Device is not { } d || CaseOf(d.Session) is not { IsDefault: false } c) return;
        var v = doc.Current;
        CreateCoe(CoeScope.Of(c), title, [d.Path, .. c.Devices.Where(x => x != d).Select(x => x.Path)], v.Focus, v.Zone, doc.Layout.ToJson(),
            new CoeOrigin(from.Store.Path, v.Id, Core.Loc.T("Copy of {0} of the COE of {1}, with the case's other devices", version, d.Label), doc.Exclusions));
    }

    void CreateCoe(CoeScope scope, string title, IReadOnlyList<string> devices, CoeFocus focus, string zone, string layout, CoeOrigin? from)
    {
        long coe;
        try
        {
            if (scope.Case is { } c && !scope.Readable && !c.Save()) return;   // a format 1 case file: converted first (Save asks)
            coe = scope.Store.CreateCoe(title, devices, focus, zone, layout, from).CoeId;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        { Status = Core.Loc.T("Could not save the COE: {0}", e.Message); return; }
        RefreshCoeLists();
        Status = "";   // a message of an earlier attempt no longer applies once the COE is made
        ShowCoe(scope, coe, title);
    }

    /// <summary>The open COE lists read their COEs again (a COE or a version was added).</summary>
    public void RefreshCoeLists()
    {
        foreach (var t in Tabs) if (t.Content is CoeListViewModel list) list.Refresh();
    }

    [RelayCommand]
    void CloseTab(TabViewModel? tab)
    {
        if (tab is null || !tab.CanClose) return;
        var i = Tabs.IndexOf(tab);
        if (SelectedTab == tab) SelectedTab = Tabs.Count > 1 ? Tabs[i > 0 ? i - 1 : 1] : null;
        Tabs.Remove(tab);
        tab.Content = null;
    }

    /// <summary>Closes every closable tab but <paramref name="keep"/> (null: all of them); the fixed tabs stay.</summary>
    [RelayCommand]
    void CloseOtherTabs(TabViewModel? keep)
    {
        foreach (var t in Tabs.Where(t => t.CanClose && t != keep).ToList())
        {
            Tabs.Remove(t);
            t.Content = null;
        }
        SelectedTab = keep ?? Tabs.FirstOrDefault();
    }

    partial void OnZoneChanged(TimeZoneInfo value)
    {
        ValueFormatter.Zone = value;
        Settings.Current.TimeZoneId = value.Id;
        Settings.Current.Save();
        RefreshViews();
    }

    partial void OnSelectedNodeChanged(NodeViewModel? value)
    {
        if (value is null || Session is null && value.Kind != NodeKind.Case) return; // a case may have no device
        // a node without a device is a view across every device of its investigation case
        var all = value.Session is null && value.Case is not null;
        var devices = value.Case?.Devices ?? Devices;
        var s = (value.Session ?? Session)!; // null only on a case node, which does not use it
        if (value.Kind == NodeKind.SearchQuery) // a recent search: runs again where it was run
        {
            if (value.Session is { } vs) Session = vs;
            else if (value.Case is { Devices.Count: > 0 } vc && CaseOf(Session) != vc) Session = vc.Devices[0].Session;
            SearchFor(value.Title, value.Session is null ? value.Case?.Devices : [DeviceOf(value.Session)!]);
            return;
        }
        Func<object>? make = value.Kind switch
        {
            NodeKind.Case => () => new CaseOverviewViewModel(this, value.Case!),
            NodeKind.Summary or NodeKind.Device => () => new SummaryViewModel(this, s),
            NodeKind.Statistics => () => new StatisticsViewModel(this, s),
            NodeKind.Timeline => () => new TimelineViewModel(this, all ? devices : [DeviceOf(s)!]),
            NodeKind.Map => () => all ? new MapViewModel(this, devices) : new MapViewModel(this, s),
            NodeKind.CoPresence => () => value.Kept ??= new CoPresenceViewModel(this, devices),
            NodeKind.CommonContacts => () => value.Kept ??= new CommonContactsViewModel(this, devices, value.Case),
            NodeKind.Gallery => () => new GalleryViewModel(this, s, ofApp: value.AppEntry),
            NodeKind.Tagged => () => new TaggedViewModel(this, s),
            NodeKind.Search => () => all ? value.Case?.LastSearch ?? new SearchViewModel(this, devices, "")
                                         : value.Kept ??= new SearchViewModel(this, [DeviceOf(s)!], ""), // this device only
            NodeKind.Indicators => () => value.Kept ??= new IndicatorsViewModel(this, s),
            NodeKind.Files => () => value.Kept ??= new FilesViewModel(this, s, value.AppEntry?.Id),
            NodeKind.Documents => () => new GalleryViewModel(this, s, documents: true),
            NodeKind.Artifact => () => new ArtifactViewModel(this, s, value.Artifact!, columnFilter: value.Filter),
            NodeKind.ChatApp => () => new ConversationViewModel(this, s, value.ChatArtifacts!, mine: value.Mine),
            NodeKind.Emails or NodeKind.EmailApp => () => new EmailViewModel(this, s, value.ChatArtifacts!),
            NodeKind.EmailAccount => () => new EmailViewModel(this, s, value.ChatArtifacts!, value.Account),
            NodeKind.ChatAccount => () => new ConversationViewModel(this, s, value.ChatArtifacts!, value.Account, value.App, accountLabel: value.Title),
            NodeKind.ChatMedia => () => new GalleryViewModel(this, s, value.ChatArtifacts!, value.Account, value.App),
            // the account's (or the app's) list with the type preset; the subtitle names the node above
            // "Deleted and recovered" presets the status instead of a type
            NodeKind.ChatType => () => value.ChatType == ConversationViewModel.DeletedOrRecovered
                ? new ConversationViewModel(this, s, value.ChatArtifacts!, value.Account, value.App, null,
                                            Walk(Nodes).FirstOrDefault(x => x.Node == value).Path?.LastOrDefault()?.Title, ConversationViewModel.DeletedOrRecovered, value.Mine)
                : new ConversationViewModel(this, s, value.ChatArtifacts!, value.Account, value.App, value.ChatType,
                                            Walk(Nodes).FirstOrDefault(x => x.Node == value).Path?.LastOrDefault()?.Title, mine: value.Mine),
            NodeKind.Category => () => new CategoryViewModel(this, value, s),
            NodeKind.App => () => new AppSummaryViewModel(this, s, value),
            NodeKind.Coe => () => new CoeListViewModel(this, all ? CoeScope.Of(value.Case!) : CoeScope.Of(DeviceOf(s)!)),
            _ => null, // groups only fold the tree
        };
        if (make is not null) Show(KeyOf(value), value.Title, value.Glyph, make, value);
    }

    [RelayCommand]
    void OpenCase()
    {
        var dlg = new OpenFolderDialog { Title = Core.Loc.T("Select an ALEAPP report folder") };
        if (dlg.ShowDialog() == true) OpenCase(dlg.FolderName);
    }

    [RelayCommand]
    void OpenCaseFile()
    {
        var dlg = new OpenFileDialog { Filter = Core.Loc.T("LEXIS case, case archive or ALEAPP/iLEAPP report") + " (*.lexiscase;*.zip;*.lava;*.json)|*.lava;*_lava_data.json;*.zip;*.lexiscase|" + Core.Loc.T("All files") + "|*.*" };
        if (dlg.ShowDialog() == true) OpenCase(dlg.FileName);
    }

    [RelayCommand]
    void OpenRecent(string path) => OpenCase(path);

    /// <summary>Opens a report into NO CASE, or an investigation case (.lexiscase) beside the cases open; either open
    /// already is selected.</summary>
    public async void OpenCase(string path) => await OpenCaseAsync(path); // a failure not handled there reaches the crash handler

    public async Task OpenCaseAsync(string path)
    {
        var isCase = path.EndsWith(LexisCase.Extension, StringComparison.OrdinalIgnoreCase);
        if (isCase && Cases.FirstOrDefault(c => !c.IsDefault && SamePath(c.File, path)) is { } open)
        {
            SelectedNode = Nodes.FirstOrDefault(n => n.Case == open);
            return;
        }
        if (!isCase && Devices.FirstOrDefault(d => d.Path != "" && SamePath(d.Path, path)) is { } there)
        {
            SelectDevice(there);
            return;
        }
        Busy = true;
        Status = Core.Loc.T("Opening {0} …", path);
        var opened = new List<Device>();
        try
        {
            var inv = isCase ? LexisCase.Load(path) : null;
            foreach (var d in inv?.Devices ?? [new LexisDevice(System.IO.Path.GetFullPath(path), "", LexisCase.Palette[0])])
            {
                Status = Core.Loc.T("Opening {0} …", (d.Label != "" ? d.Label + ": " : "") + d.Path);
                CaseSession s;
                try { s = await Task.Run(() => CaseSession.Open(d.Path)); }
                catch (Exception e) when (inv is not null && e is IOException or UnauthorizedAccessException or InvalidDataException
                                              or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
                {
                    throw new IOException(Core.Loc.T("Device \"{0}\" ({1}): {2}", d.Label, d.Path, e.Message), e);
                }
                opened.Add(new Device(s, d.Label, d.Color, d.Path));
                if (s.Package is { Intact: false } check &&
                    MessageBox.Show((d.Label != "" ? Core.Loc.T("Device \"{0}\".", d.Label) + "\n\n" : "") + ExaminerKey.Describe(check) +
                                    "\n\n" + Core.Loc.T("Open it anyway? It stays marked as altered while it is open."), Core.Loc.T("Portable case altered"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    Status = Core.Loc.T("Not opened: the portable case is altered.");
                    return;
                }
            }
            var noCase = NoCase(); // always there while anything is open, so devices can be moved out of a case
            OpenCase target;
            if (inv is null)
            {
                target = noCase;
                var d = opened[0];
                d.Label = FreeLabel(target.Devices.Select(x => x.Label), LabelOf(path));
                d.Color = LexisCase.Palette.FirstOrDefault(p => target.Devices.All(x => x.Color != p)) ?? d.Color;
            }
            else
            {
                Cases.Add(target = new OpenCase(System.IO.Path.GetFullPath(path), inv.Name, inv.Number));
                // a report open on its own that the case lists is the case's now
                foreach (var d in noCase.Devices.Where(d => opened.Any(o => SamePath(o.Path, d.Path))).ToList())
                {
                    noCase.Devices.Remove(d);
                    Drop(d);
                }
            }
            target.Devices.AddRange(opened);
            Devices.AddRange(opened);
            foreach (var d in opened) foreach (var a in d.Session.Manifest.Artifacts) _owner[a] = d.Session;
            var first = opened.FirstOrDefault();
            var added = opened.ToArray();
            opened.Clear(); // the case owns them now
            Session = first?.Session ?? Devices.FirstOrDefault()?.Session; // a case may have no device yet
            UpdatePackageWarning();
            Settings.Current.AddRecent(path);
            OnPropertyChanged(nameof(RecentCases));
            RebuildTree();
            if (inv is null) SelectDevice(first!); // a report opens on its overview, a case on its own
            else SelectedNode = Nodes.First(n => n.Case == target);
            var arts = (inv is null ? [first!] : target.Devices).SelectMany(d => d.Session.Manifest.Artifacts).ToList();
            Status = (inv is not null ? target.Title + ": " + DevicesText(target.Devices.Count) + " · " : "") +
                     Core.Loc.T("{0} artifacts in {1} categories · {2:N0} records", arts.Count, arts.Select(a => a.Category).Distinct().Count(), arts.Sum(a => a.RecordCount));
            // the road data of the journeys, built in the background (spec 2026-11-09-estimated-route-design.md, revision 3); last, once
            // the case owns the devices: For makes a folder, and its failure must not close what is open (journeys then read on request)
            foreach (var d in added) JourneyRoads.For(d.Session).Prepare(Settings.Current.OfflineMaps, Settings.Current.OsmRoutingFile);
            foreach (var d in added) AutoJobs.Start(this, d.Session); // transcription and OCR, when chosen (Task 102)
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                      or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Core.Loc.T("Could not open the case.");
            ErrorLog.Write("Open case", path, e);
            MessageBox.Show(e.Message, Core.Loc.T("Open case"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            foreach (var d in opened) d.Session.Dispose(); // not opened after all
            Busy = false;
        }
    }

    /// <summary>Edits an investigation case (by default the one of the device in front), or with NO CASE makes a new case of
    /// its devices (which then leave NO CASE). The case is opened again as saved.</summary>
    [RelayCommand]
    public void InvestigationCase(OpenCase? c = null)
    {
        c ??= SelectedNode?.Case ?? CaseOf(Session);
        var devices = c?.Devices.Select(d => new LexisDevice(d.Path, d.Label, d.Color)).ToList() ?? [];
        var vm = c is { IsDefault: false } ? new InvestigationCaseViewModel(new LexisCase(c.Name, c.Number, devices), c.File) { ExpectedModified = c.Modified }
            : new InvestigationCaseViewModel(new LexisCase("", "", devices), null, OpenCaseFiles());
        new Views.InvestigationCaseWindow { DataContext = vm, Owner = Application.Current.MainWindow }.ShowDialog();
        if (vm.Saved is not { } file) return;
        if (c is { IsDefault: false }) CloseOneCase(c);
        OpenCase(file);
    }

    /// <summary>A new investigation case beside the ones open.</summary>
    [RelayCommand]
    void NewInvestigationCase()
    {
        var vm = new InvestigationCaseViewModel(new LexisCase("", "", []), null, OpenCaseFiles());
        new Views.InvestigationCaseWindow { DataContext = vm, Owner = Application.Current.MainWindow }.ShowDialog();
        if (vm.Saved is { } file) OpenCase(file);
    }

    /// <summary>Closes one investigation case, its devices and their tabs; the other cases stay open. NO CASE closes its
    /// devices and stays.</summary>
    public void CloseOneCase(OpenCase c)
    {
        CloseTabsOf(c);
        foreach (var d in c.Devices) Drop(d);
        c.Devices.Clear();
        if (!c.IsDefault) Cases.Remove(c);
        AfterDevicesChanged();
    }

    /// <summary>Closes the tabs of a case: its devices' and its views across them.</summary>
    void CloseTabsOf(OpenCase c, bool jointOnly = false)
    {
        foreach (var t in Tabs.Where(t => t.Session is null ? t.Case == c : !jointOnly && c.Devices.Any(d => d.Session == t.Session)).ToList())
        {
            if (SelectedTab == t) SelectedTab = null;
            Tabs.Remove(t);
            t.Content = null;
        }
    }

    /// <summary>A device leaves the reader: its tabs closed, its report closed.</summary>
    void Drop(Device d)
    {
        foreach (var t in Tabs.Where(t => t.Session == d.Session).ToList())
        {
            if (SelectedTab == t) SelectedTab = null;
            Tabs.Remove(t);
            t.Content = null;
        }
        foreach (var a in d.Session.Manifest.Artifacts) _owner.Remove(a);
        Devices.Remove(d);
        d.Session.Dispose();
        CommonContactsViewModel.Forget();
        AsyncMediaImage.Clear();
        if (NoOtherWindow()) foreach (var dir in d.Session.CopyDirs().Except(Devices.SelectMany(o => o.Session.CopyDirs()))) TempWork.DeleteTree(dir);
    }

    // the copies of extraction files made to show them go once no other window (AI, SQLite, zones...) may still read one;
    // otherwise when LEXIS closes, or at the next start
    static bool NoOtherWindow() => Application.Current.Windows.OfType<Window>().All(w => w == Application.Current.MainWindow || !w.IsVisible);

    void AfterDevicesChanged()
    {
        if (Cases.All(c => c.IsDefault && c.Devices.Count == 0)) { CloseCase(); return; } // nothing left but an empty NO CASE
        if (!Devices.Any(d => d.Session == Session)) Session = Devices.FirstOrDefault()?.Session;
        SelectedTab ??= Tabs.FirstOrDefault();
        Details.Clear();
        UpdatePackageWarning();
        OnPropertyChanged(nameof(WindowTitle));
        RebuildTree();
    }

    void UpdatePackageWarning()
    {
        var altered = Devices.Where(d => d.Session.Package is { Intact: false }).ToList();
        PackageWarning = altered.Count == 0 ? null
            : Core.Loc.T("ALTERED PORTABLE CASE") + (HasCase ? " (" + string.Join(", ", altered.Select(d => d.Label)) + ")" : "") + ": " +
              Core.Loc.T("{0} problem(s) against SHA256SUMS.txt or its signature. Its content is not what was packaged: see the device's overview.", altered.Sum(d => d.Session.Package!.Problems.Count));
    }

    /// <summary>A name for a device not taken by another device of the case.</summary>
    static string FreeLabel(IEnumerable<string> taken, string label)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(label)) return label;
        for (var i = 2; ; i++) if (!used.Contains($"{label} ({i})")) return $"{label} ({i})";
    }

    /// <summary>A report's name in NO CASE: its folder (the one holding _lava_data.lava for that file), or the file's name.</summary>
    static string LabelOf(string path)
    {
        path = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        var name = System.IO.Path.GetFileName(path);
        return Directory.Exists(path) ? name
            : name.StartsWith("_lava_data", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)) ?? name
            : System.IO.Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Asks the conversion consent for every case, then writes them; false leaves the caller to undo its change.</summary>
    static bool TrySave(params OpenCase[] cases) => cases.All(c => ViewModels.OpenCase.ConfirmConversion(c.File)) && Write(cases);

    static bool Write(params OpenCase[] cases)
    {
        try { foreach (var c in cases) c.Save(confirmed: true); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(e.Message, Core.Loc.T("Save investigation case"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Selects a device's node, which opens its overview.</summary>
    public void SelectDevice(Device d)
    {
        var hit = Walk(Nodes).FirstOrDefault(x => x.Node.Device == d);
        foreach (var p in hit.Path ?? []) p.IsExpanded = true;
        if (hit.Node is { } n) SelectedNode = n;
    }

    /// <summary>Selects a node of the tree, its levels opened.</summary>
    public void OpenNode(NodeViewModel n)
    {
        foreach (var p in Walk(Nodes).FirstOrDefault(x => x.Node == n).Path ?? []) p.IsExpanded = true;
        SelectedNode = n;
    }

    /// <summary>Renames a device within its case, saved in the case file.</summary>
    public void RenameDevice(Device d)
    {
        if (CaseOf(d.Session) is not { } c) return;
        var name = Views.InputWindow.Ask(Core.Loc.T("Rename device"), Core.Loc.T("Name of the device in this case:"), d.Label)?.Trim();
        if (string.IsNullOrEmpty(name) || name == d.Label) return;
        if (c.Devices.Any(x => x != d && string.Equals(x.Label, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(Core.Loc.T("Another device of this case is already called \"{0}\".", name), Core.Loc.T("Rename device"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var old = d.Label;
        d.Label = name;
        if (!TrySave(c)) { d.Label = old; return; }
        RebuildTree();
        // the case overview lists the devices by name: an open one is rebuilt with the new name
        foreach (var t in Tabs) if (t.Content is CaseOverviewViewModel o && o.Case == c) t.Content = new CaseOverviewViewModel(this, c);
    }

    /// <summary>Removes a device from its case, saved in the case file, and closes it; the report itself is not touched.
    /// From NO CASE it only closes.</summary>
    public void RemoveDevice(Device d)
    {
        if (CaseOf(d.Session) is not { } c) return;
        if (!c.IsDefault && MessageBox.Show(Core.Loc.T("Remove \"{0}\" from {1}?\n\nThe case file is saved without it; the report itself is not touched.", d.Label, c.Title),
                Core.Loc.T("Remove device"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var i = c.Devices.IndexOf(d);
        c.Devices.Remove(d);
        if (!TrySave(c)) { c.Devices.Insert(i, d); return; }
        CloseTabsOf(c, jointOnly: true);
        Drop(d);
        AfterDevicesChanged();
        Status = Core.Loc.T("\"{0}\" removed from {1}.", d.Label, c.Title);
    }

    /// <summary>Puts a device before <paramref name="before"/> in its case (null: last), saved in the case file.</summary>
    public void MoveDevice(Device d, Device? before)
    {
        if (CaseOf(d.Session) is not { } c || before == d || before is not null && !c.Devices.Contains(before)) return;
        var order = c.Devices.ToList();
        c.Devices.Remove(d);
        c.Devices.Insert(before is null ? c.Devices.Count : c.Devices.IndexOf(before), d);
        if (!TrySave(c)) { c.Devices.Clear(); c.Devices.AddRange(order); return; }
        RebuildTree();
    }

    /// <summary>Moves a device to another open case: both case files are saved, the views across the devices of both close.</summary>
    public void MoveDeviceToCase(Device d, OpenCase target)
    {
        if (CaseOf(d.Session) is not { } from || from == target) return;
        if (!ViewModels.OpenCase.ConfirmConversion(target.File) || !ViewModels.OpenCase.ConfirmConversion(from.File)) return;
        var (label, color) = (d.Label, d.Color);
        d.Label = FreeLabel(target.Devices.Select(x => x.Label), d.Label);
        if (target.Devices.Any(x => x.Color == d.Color))
            d.Color = LexisCase.Palette.FirstOrDefault(p => target.Devices.All(x => x.Color != p)) ?? d.Color;
        var at = from.Devices.IndexOf(d);
        from.Devices.Remove(d);
        target.Devices.Add(d);
        if (!Write(target, from))
        {
            target.Devices.Remove(d);
            from.Devices.Insert(at, d);   // where it was: the order is saved
            (d.Label, d.Color) = (label, color);
            Write(target, from); // as they were
            return;
        }
        CloseTabsOf(from, jointOnly: true);
        CloseTabsOf(target, jointOnly: true);
        RebuildTree();
        Status = Core.Loc.T("\"{0}\" moved from {1} to {2}.", d.Label, from.Title, target.Title);
    }

    /// <summary>Moves a device to a case file that is not open: added to it and saved, then that case is opened.</summary>
    public void MoveDeviceToCaseFile(Device d)
    {
        if (CaseOf(d.Session) is not { } from) return;
        var dlg = new OpenFileDialog { Title = Core.Loc.T("Investigation case to move the device to"), Filter = Core.Loc.T("Investigation case") + " (*.lexiscase)|*.lexiscase" };
        if (dlg.ShowDialog() != true) return;
        if (Cases.FirstOrDefault(c => !c.IsDefault && SamePath(c.File, dlg.FileName)) is { } open)
        {
            MoveDeviceToCase(d, open);
            return;
        }
        LexisCase to;
        try
        {
            to = LexisCase.Load(dlg.FileName);
            if (to.Devices.Any(x => SamePath(x.Path, d.Path)))
            {
                MessageBox.Show(Core.Loc.T("That case already has this report."), Core.Loc.T("Move device"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var color = to.Devices.Any(x => x.Color == d.Color) ? LexisCase.Palette.FirstOrDefault(p => to.Devices.All(x => x.Color != p)) ?? d.Color : d.Color;
            if (!ViewModels.OpenCase.ConfirmConversion(dlg.FileName) || !ViewModels.OpenCase.ConfirmConversion(from.File)) return;
            new LexisCase(to.Name, to.Number, [.. to.Devices, new LexisDevice(d.Path, FreeLabel(to.Devices.Select(x => x.Label), d.Label), color)]).Save(dlg.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            MessageBox.Show(e.Message, Core.Loc.T("Move device"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var at = from.Devices.IndexOf(d);
        from.Devices.Remove(d);
        if (!Write(from))
        {
            from.Devices.Insert(at, d);
            try { to.Save(dlg.FileName); } // the target as it was: the report stays in one case only
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                MessageBox.Show(Core.Loc.T("{0} still lists the report too: remove it there. {1}", System.IO.Path.GetFileName(dlg.FileName), e.Message),
                    Core.Loc.T("Move device"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }
        CloseTabsOf(from, jointOnly: true);
        Drop(d);
        AfterDevicesChanged();
        OpenCase(dlg.FileName);
    }

    /// <summary>AI settings: model servers, the model for each job, the Claude CLI and the review themes.</summary>
    [RelayCommand]
    void OpenAiSettings()
    {
        new Views.AiSettingsWindow { DataContext = new AiSettingsViewModel(Settings.Current.Ai, this), Owner = Application.Current.MainWindow }.ShowDialog();
        AiState.Changed();
        UpdateMcp();
    }

    /// <summary>AI analysis › Unparsed data analysis: the stores no parser read on the selected device, which were a tree node.</summary>
    [RelayCommand(CanExecute = nameof(HasCase))]
    void OpenUnparsed() { if ((SelectedNode?.Session ?? Session) is { } s) OpenUnparsedOf(s); }

    /// <summary>The Unparsed stores view of a device: from the menu, or from the census line of its overview (Task 144).</summary>
    public void OpenUnparsedOf(CaseSession s)
    {
        var title = Core.Loc.T("Unparsed stores");
        Show(KeyOf(new NodeViewModel { Title = title, Kind = NodeKind.Unparsed, Session = s }), title, "",
             () => new UnparsedViewModel(this, s), session: s);
    }

    /// <summary>The AI window over a scope of one device, left open beside the case so cited records can be opened.
    /// With AI off it offers the settings first.</summary>
    public AiViewModel? OpenAi(CaseSession s, AiScope scope)
    {
        if (!AiOn()) return null;
        var vm = new AiViewModel(this, s, scope);
        new Views.AiWindow { DataContext = vm, Owner = Application.Current.MainWindow }.Show();
        return vm;
    }

    /// <summary>The AI window on one saved result, to read it and open its records; AI may be off.</summary>
    public void OpenAiResult(CaseSession s, long id)
    {
        var vm = new AiViewModel(this, s, new AiScope("the saved AI results", [], []));
        new Views.AiWindow { DataContext = vm, Owner = Application.Current.MainWindow }.Show();
        vm.ShowResult(id);
    }

    /// <summary>The open tables and chats show the translations as now saved.</summary>
    public void RefreshTranslations()
    {
        foreach (var t in Tabs) _ = (t.Content switch { ArtifactViewModel a => a.Translation, ChatViewModel c => c.Translation, _ => null })?.LoadAsync();
    }

    /// <summary>After an AI job: the open tables and chats show the new translations and file notes, the details theirs.</summary>
    public void RefreshAiViews()
    {
        foreach (var t in Tabs)
        {
            _ = (t.Content switch { ArtifactViewModel a => a.Translation, ChatViewModel c => c.Translation, _ => null })?.LoadAsync();
            (t.Content as IAiMarks)?.AiReachChanged();
        }
        Details.RefreshAi();
    }

    bool AiOn()
    {
        if (Settings.Current.Ai.Enabled) return true;
        if (MessageBox.Show(Core.Loc.T("AI is off. Open the AI settings to choose a model server and turn it on?"), Core.Loc.T("AI"),
                            MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return false;
        OpenAiSettings();
        return Settings.Current.Ai.Enabled;
    }

    /// <summary>Translates the records of a scope without the AI window: progress in the status bar, the translation
    /// kept in the case's AI base like any other, then shown beside the original in <paramref name="shown"/>.</summary>
    public async Task TranslateQuietly(CaseSession s, AiScope scope, TranslationView? shown)
    {
        if (!AiOn()) return;
        var vm = new AiViewModel(this, s, scope);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AiViewModel.Status) && vm.Status != "") Status = Core.Loc.T("AI translation") + " · " + vm.Status; };
        Status = Core.Loc.T("AI translation") + $" · {scope.Text}…";
        await vm.TranslateCommand.ExecuteAsync(null);
        if (shown is null) return;
        if (shown.Mode == TranslationView.Original) shown.Mode = TranslationView.Both; // loads them
        else await shown.LoadAsync();
    }

    /// <summary>Task 142-143: right-click › "Check if AI Generated" on images, with no window of its own: the file
    /// indicators of each image are read and saved (no model), then, with AI on and a vision model, the AI's second
    /// opinion on each; the tiles show a badge where the image may be generated by AI, the details and exports the rest.</summary>
    public async Task AssessImageOrigins(CaseSession s, Func<Task<List<MediaRef>>> readable)
    {
        if (_assessing) { Status = Core.Loc.T("Check if AI Generated is already running."); return; }
        _assessing = true;
        try { await AssessImageOriginsOnce(s, readable); }
        catch (OperationCanceledException) when (s.Closing.IsCancellationRequested) { } // the report closed
        catch (Exception x) { Status = Core.Loc.T("Failed: {0}", x.Message); } // started with "_ =": every error ends in the status bar
        finally { _assessing = false; }
    }

    bool _assessing; // one check at a time: the status bar follows one run

    async Task AssessImageOriginsOnce(CaseSession s, Func<Task<List<MediaRef>>> readable)
    {
        List<MediaRef> pics;
        Status = Core.Loc.T("Reading the files…");
        try { pics = [.. (await readable()).Where(m => m.IsImage)]; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException) { Status = Core.Loc.T("Cannot read the files: {0}", x.Message); return; }
        if (pics.Count == 0) { Status = ""; return; }
        var progress = new Progress<int>(n => Status = Core.Loc.T("Check if AI Generated: file indicators, image {0:N0} of {1:N0}", n, pics.Count));
        (int Read, int Generated, List<string> Unread) found;
        try { found = await Task.Run(() => ImageOrigin.Record(AiStore.For(s), pics, progress, s.Closing, m => s.ReadOriginal(m, f => ImageOrigin.Of(f)))); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { Status = Core.Loc.T("Failed: {0}", x.Message); return; }
        RefreshAiViews();
        var files = Core.Loc.T("File indicators: {0:N0} images read, {1:N0} possibly generated by AI.", found.Read, found.Generated) +
                    (found.Unread.Count > 0 ? " " + Core.Loc.T("{0:N0} could not be read as images.", found.Unread.Count) : "");
        if (!AiState.Instance.Enabled || !AiState.Instance.Vision)
        {
            Status = files + " " + Core.Loc.T("No AI second opinion: AI off or no vision model (AI settings).");
            return;
        }
        var vm = new AiViewModel(this, s, new AiScope($"{pics.Count:N0} selected images", [], pics));
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AiViewModel.Status) && vm.Status != "") Status = Core.Loc.T("AI second opinion") + " · " + vm.Status; };
        await vm.ImageOriginsCommand.ExecuteAsync(null);
        Status = files + " " + (vm.Status is { Length: > 0 } st ? Core.Loc.T("AI second opinion") + ": " + st : Core.Loc.T("AI second opinion not run."));
    }

    /// <summary>AI over the current device as a whole: every message of its chats and every media file.</summary>
    [RelayCommand(CanExecute = nameof(HasCase))]
    async Task AnalyzeWithAi()
    {
        if (Session is not { } s) return;
        var media = await Task.Run(() => { using var con = s.OpenDb(); return new MediaResolver(s).All(con, int.MaxValue); });
        var chats = s.Manifest.Artifacts.Where(a => a.Conversation is not null).Select(a => new AiSelection(a)).ToList();
        var label = DeviceOf(s)?.Label is { Length: > 0 } l ? l : Path.GetFileName(s.RootDir);
        var dev = HasCase && DeviceOf(s) is { } d ? d.Label + ": " : "";
        OpenAi(s, new AiScope($"{dev}every message of {chats.Count} chat artifacts and {media.Count:N0} media files", chats, media, Device: label));
    }

    /// <summary>Checks a portable case zip, read-only, without opening it.</summary>
    [RelayCommand]
    async Task VerifyPackage()
    {
        var dlg = new OpenFileDialog { Title = Core.Loc.T("Portable case to verify"), Filter = Core.Loc.T("Portable case") + " (*.zip)|*.zip" };
        if (dlg.ShowDialog() != true) return;
        Busy = true;
        Status = Core.Loc.T("Verifying {0} …", dlg.FileName);
        try
        {
            var check = await Task.Run(() => Core.PortableCase.Check(dlg.FileName));
            Status = check is null ? Core.Loc.T("Not a portable case (no SHA256SUMS.txt).") : check.Intact ? Core.Loc.T("Portable case intact.") : Core.Loc.T("Portable case ALTERED.");
            MessageBox.Show(check is null ? Core.Loc.T("This zip has no SHA256SUMS.txt: it is not a portable case.") : ExaminerKey.Describe(check), Core.Loc.T("Verify package"),
                MessageBoxButton.OK, check is { Intact: true } ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = Core.Loc.T("Could not read the zip.");
            MessageBox.Show(e.Message, Core.Loc.T("Verify package"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Busy = false; }
    }

    [RelayCommand(CanExecute = nameof(HasCase))]
    void CloseCase()
    {
        SelectedTab = null;
        PackageWarning = null;
        foreach (var t in Tabs) t.Content = null;
        Tabs.Clear();
        Nodes.Clear();
        Details.Clear();
        foreach (var d in Devices) d.Session.Dispose();
        CommonContactsViewModel.Forget();
        AsyncMediaImage.Clear();
        Devices.Clear();
        Cases.Clear();
        _owner.Clear();
        Session = null;
        CasesChanged();
        DetailsViewModel.DeleteSourceCopies();
        if (NoOtherWindow()) TempWork.DeleteTree(ExtractionFiles.CopyRoot);
    }

    /// <summary>Rebuilds the case tree after a view setting changed (e.g. grouping by application).</summary>
    public void RebuildTree()
    {
        CasesChanged();
        if (!HasCase) return;
        // the branches open stay open (devices are told by their report, not their name or place)
        // titles need not be unique: two nodes at one place are open when either was
        _open = Walk(Nodes).GroupBy(x => PlaceOf(x.Node, x.Path)).ToDictionary(g => g.Key, g => g.Any(x => x.Node.IsExpanded));
        BuildTree();
        var nodes = new Dictionary<string, NodeViewModel>();
        foreach (var (n, path) in Walk(Nodes))
            if (_open.TryGetValue(PlaceOf(n, path), out var e)) n.IsExpanded = e;
        // a tab goes back to its category, not to its copy under Data by application (filled already when cached)
        foreach (var (n, _) in Walk(Nodes).OrderBy(x => x.Path.Any(p => p.Apps))) nodes.TryAdd(KeyOf(n), n);
        // open tabs follow their node into the new tree, so the tree still shows which tab is in front
        foreach (var t in Tabs) if (t.Node is { } old) t.Node = nodes.GetValueOrDefault(KeyOf(old));
        OnSelectedTabChanged(SelectedTab);
        Details.RefreshTagChoices();
    }

    /// <summary>Where a node is in the tree, the same across rebuilds: its device's report, its case and the titles above it.</summary>
    static string PlaceOf(NodeViewModel n, NodeViewModel[] path) =>
        $"{Dev(n.Session)}|{(n.Case is { } c ? Id(c) : 0)}|" + string.Join("/", path.Where(p => p.Kind is not (NodeKind.Device or NodeKind.Case))
            .Select(p => p.Title).Append(n.Kind is NodeKind.Device or NodeKind.Case ? n.Kind.ToString() : n.Title));

    int _tree; // bumped on each rebuild: counts still loading for an older tree are dropped
    Dictionary<string, bool> _open = []; // by PlaceOf, the branches open before the last rebuild: also for the Chats levels added later
    readonly Dictionary<CaseSession, long> _timelineTotals = []; // per device, summed into its case's joint timeline

    /// <summary>Each case (NO CASE first), holding the views across its devices (search, joint timeline and map, co-presence,
    /// common contacts), then one node per device with its tree.</summary>
    void BuildTree()
    {
        _tree++;
        Nodes.Clear();
        _timelineTotals.Clear();
        foreach (var c in Cases)
        {
            var node = new NodeViewModel { Title = c.Title, Kind = NodeKind.Case, Case = c, Glyph = "", IsExpanded = true,
                                           CountText = DevicesText(c.Devices.Count) };
            Nodes.Add(node);
            if (c.Devices.Count == 0) continue; // nothing to analyze yet
            var shared = new NodeViewModel { Title = Core.Loc.T("Shared analysis"), Kind = NodeKind.Group, Case = c, Glyph = "", IsExpanded = true };
            shared.Children.Add(c.SearchNode = new NodeViewModel { Title = Core.Loc.T("Search (all devices)"), Kind = NodeKind.Search, Case = c, Glyph = "",
                                                                   CountText = c.SearchNode?.CountText ?? "" });
            shared.Children.Add(c.JointTimeline = new NodeViewModel { Title = Core.Loc.T("Joint Timeline"), Kind = NodeKind.Timeline, Case = c, CountText = "…", Glyph = "" });
            shared.Children.Add(new NodeViewModel { Title = Core.Loc.T("Joint Map"), Kind = NodeKind.Map, Case = c, Glyph = "" });
            if (c.Devices.Count > 1)
            {
                shared.Children.Add(new NodeViewModel { Title = Core.Loc.T("Co-presence"), Kind = NodeKind.CoPresence, Case = c, Glyph = "" });
                shared.Children.Add(new NodeViewModel { Title = Core.Loc.T("Common Contacts"), Kind = NodeKind.CommonContacts, Case = c, Glyph = "" });
                // a saved case only: the COEs are kept in its file (NO CASE has none)
                if (!c.IsDefault) shared.Children.Add(new NodeViewModel { Title = Core.Loc.T("Joint Chain of Events"), Kind = NodeKind.Coe, Case = c, Glyph = "" });
            }
            node.Children.Add(shared);
            foreach (var d in c.Devices)
            {
                var dn = new NodeViewModel { Title = d.Label, Kind = NodeKind.Device, Device = d, Case = c, Glyph = "", Color = d.Color,
                                             IsExpanded = d == c.Devices[0], CountText = d.Session.Manifest.Artifacts.Sum(a => a.RecordCount).ToString("N0") };
                BuildDevice(d.Session, dn.Children); // the device node itself opens its overview
                dn.Session = d.Session;
                node.Children.Add(dn);
            }
        }
        RefreshTagCount(); // the device nodes are in the tree only now
        ShowSearchHistory();
    }

    void BuildDevice(CaseSession s, ObservableCollection<NodeViewModel> into)
    {
        var m = s.Manifest;
        if (s.Manifest.Artifacts.Any(a => a.Columns.Any(c => c.IsDateTime))) into.Add(new NodeViewModel { Title = Core.Loc.T("Timeline"), Kind = NodeKind.Timeline, Glyph = "" });
        if (s.Manifest.Artifacts.Any(a => a.Columns.Any(c => c.IsDateTime))) into.Add(new NodeViewModel { Title = Core.Loc.T("Chain of Events"), Kind = NodeKind.Coe, Glyph = "" });
        into.Add(new NodeViewModel { Title = Core.Loc.T("Statistics"), Kind = NodeKind.Statistics, Glyph = "" });
        var geo = GeoExtractor.GeoArtifacts(m).Count();
        if (geo > 0) into.Add(new NodeViewModel { Title = Core.Loc.T("Map"), Kind = NodeKind.Map, Glyph = "", CountText = Core.Loc.T("{0} sources", geo) });
        into.Add(new NodeViewModel { Title = Core.Loc.T("Media Gallery"), Kind = NodeKind.Gallery, Glyph = "" });
        into.Add(new NodeViewModel { Title = Core.Loc.T("Documents"), Kind = NodeKind.Documents, Glyph = "" });
        var tagged = new NodeViewModel { Title = Core.Loc.T("Tagged Items"), Kind = NodeKind.Tagged, Glyph = "" };
        into.Add(tagged);
        into.Add(new NodeViewModel { Title = Core.Loc.T("Search"), Kind = NodeKind.Search, Glyph = "" });
        into.Add(new NodeViewModel { Title = Core.Loc.T("Indicators"), Kind = NodeKind.Indicators, Glyph = "" });
        into.Add(new NodeViewModel { Title = Core.Loc.T("Extraction Files"), Kind = NodeKind.Files, Glyph = "" });

        // Communications: one node per app, over its live chat artifacts, each module's rows under the app they come from
        // (Task 164); ExpandAsync adds the levels ChatTree lays out.
        var chatArtifacts = m.Artifacts.Where(a => a.Conversation is not null && (a.RecordCount > 0 || !m.Artifacts.Any(x => x.RecordCount > 0)))
            .OrderBy(a => a.Category, StringComparer.OrdinalIgnoreCase).ToList();
        if (chatArtifacts.Count > 0)
        {
            var chats = new NodeViewModel { Title = Core.Loc.T("Communications"), Kind = NodeKind.Chats, Glyph = "", IsExpanded = true };
            foreach (var app in ChatTree.ByOrigin(m.Artifacts, [.. chatArtifacts.Select(a => a.Category).Distinct()]))
                chats.Children.Add(ChatAppNode(app.Title, [.. chatArtifacts.Where(a => app.Categories.Contains(a.Category))], app.Mine, app.Categories));
            into.Add(chats);
        }

        // E-mail: the mail tables (subject, date, sender or recipient), all of them on the node, one node per app below
        var mail = m.Artifacts.Where(a => a.Email is not null && (a.RecordCount > 0 || !m.Artifacts.Any(x => x.RecordCount > 0)))
            .OrderBy(a => a.Category, StringComparer.OrdinalIgnoreCase).ToList();
        if (mail.Count > 0)
        {
            var mails = new NodeViewModel { Title = Core.Loc.T("E-mail"), Kind = NodeKind.Emails, Glyph = "", ChatArtifacts = mail,
                                            CountText = mail.Sum(a => a.RecordCount).ToString("N0") };
            foreach (var app in mail.GroupBy(a => a.Category))
                mails.Children.Add(EmailAppNode(app.Key, [.. app]));
            into.Add(mails);
        }

        // Single-artifact apps are flattened
        // and artifacts without records go to one collapsed group at the end, so the tree stays short.
        var analyzed = new NodeViewModel { Title = Core.Loc.T("Analyzed Data"), Kind = NodeKind.Group, Glyph = "", IsExpanded = true,
                                           CountText = m.Artifacts.Sum(a => a.RecordCount).ToString("N0") };
        var order = MacroCategories.All.ToList();
        // A manifest without record_count reads as all zero: then nothing is filed under "No data".
        var counted = m.Artifacts.Any(a => a.RecordCount > 0);
        // the tables read with an AI recipe have their own node (Task 116), not Analyzed Data
        var aiRead = m.Artifacts.Where(a => AiReadTables.Is(a) && !AppAnalysis.Is(a)).ToList();
        var withData = m.Artifacts.Where(a => (!counted || a.RecordCount > 0) && !AiReadTables.Is(a)).ToList();
        // Optionally each app's data in one place (Data by application › WeChat), a top-level item above Analyzed Data, whose macro categories
        // stay complete: Messages keeps WhatsApp next to SMS. Its apps come later, off the UI thread (AddAppsAsync).
        var appsNode = Settings.Current.ShowApps
            ? new NodeViewModel { Title = Core.Loc.T("Data by application"), Kind = NodeKind.Group, Glyph = "", CountText = "…", Apps = true }
            : null;
        // As the setting says, the report's own categories (ALEAPP/iLEAPP's) › artifact,
        if (Settings.Current.LeappGroups)
            foreach (var cat in withData.GroupBy(a => a.ReportCategory).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var node = new NodeViewModel { Title = cat.Key, Kind = NodeKind.Category, Glyph = "",
                                               CountText = cat.Sum(a => a.RecordCount).ToString("N0") };
                foreach (var a in cat.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)) node.Children.Add(ArtifactNode(a, false));
                analyzed.Children.Add(node);
            }
        // or LEXIS's: group › data type (when the group has several) › app › artifact.
        else foreach (var macro in withData.GroupBy(a => MacroCategories.Classify(a)).GroupBy(g => g.Key.Macro)
                     .OrderBy(g => order.IndexOf(g.Key)))
        {
            var node = new NodeViewModel { Title = macro.Key.Name, Kind = NodeKind.Category, Glyph = macro.Key.Glyph,
                                           CountText = macro.Sum(t => t.Sum(a => a.RecordCount)).ToString("N0") };
            foreach (var type in macro.OrderBy(t => t.Key.Type, StringComparer.OrdinalIgnoreCase))
            {
                var parent = node;
                if (macro.Count() > 1)
                {
                    parent = new NodeViewModel { Title = type.Key.Type, Kind = NodeKind.Category, Glyph = macro.Key.Glyph,
                                                 CountText = type.Sum(a => a.RecordCount).ToString("N0") };
                    node.Children.Add(parent);
                }
                // by the app of the rows: WhatsApp Business never under WhatsApp, also when one table holds both (iOS)
                foreach (var app in type.SelectMany(a => s.PartsByApp(a).Select(p => (A: a, P: p))).GroupBy(x => x.P.App, StringComparer.OrdinalIgnoreCase)
                             .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    if (app.Count() == 1) { var x = app.First(); parent.Children.Add(ArtifactNode(x.A, true, x.P.Filter, x.P.Count, x.P.App)); continue; }
                    var appNode = new NodeViewModel { Title = app.Key, Kind = NodeKind.Category, Glyph = "",
                                                      CountText = app.Sum(x => x.P.Count).ToString("N0") };
                    foreach (var x in app.OrderBy(x => x.A.Name, StringComparer.OrdinalIgnoreCase)) appNode.Children.Add(ArtifactNode(x.A, false, x.P.Filter, x.P.Count, x.P.App));
                    parent.Children.Add(appNode);
                }
            }
            analyzed.Children.Add(node);
        }
        var empty = m.Artifacts.Where(a => counted && a.RecordCount == 0 && !AiReadTables.Is(a)).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (empty.Count > 0)
        {
            var node = new NodeViewModel { Title = Core.Loc.T("No data"), Kind = NodeKind.Category, Glyph = "", CountText = Core.Loc.T("{0} artifacts", empty.Count) };
            foreach (var a in empty) node.Children.Add(ArtifactNode(a, true));
            analyzed.Children.Add(node);
        }
        // Data by application above Analyzed Data: the container of each app's data, its AI analyses included (Task 139)
        if (appsNode is not null) into.Add(appsNode);
        into.Add(analyzed);
        if (aiRead.Count > 0)
        {
            var node = new NodeViewModel { Title = Core.Loc.T("New Parsed Apps (AI)"), Kind = NodeKind.Group, Glyph = "",
                                           CountText = aiRead.Sum(a => a.RecordCount).ToString("N0") };
            var kept = AiReadTables.Entries(s.AiDbPath).ToDictionary(e => e.Table, StringComparer.Ordinal);
            string? First(IEnumerable<ArtifactInfo> arts, Func<AiReadTables.Entry, string> f) =>
                arts.Select(a => kept.GetValueOrDefault(a.TableName) is { } e ? f(e) : null).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            foreach (var app in aiRead.GroupBy(a => a.Category).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var appNode = new NodeViewModel { Title = app.Key, Kind = NodeKind.Category, Glyph = "",
                                                  CountText = app.Sum(a => a.RecordCount).ToString("N0"),
                                                  Description = First(app, e => e.Description) is { } d ? Core.Loc.T("AI proposal: {0}", d) : null };
                bool Joined(ArtifactInfo a) => kept.GetValueOrDefault(a.TableName) is { } e && UnparsedJoins.IsJoin(e.Store);
                if (app.Where(Joined).ToList() is { Count: > 0 } joined)
                {
                    // the app's tables joined across its stores (spec task 4): its Analyzed Data
                    var joinNode = new NodeViewModel { Title = Core.Loc.T("Analyzed Data"), Kind = NodeKind.Category, Glyph = "",
                                                       CountText = joined.Sum(a => a.RecordCount).ToString("N0") };
                    foreach (var a in joined.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)) joinNode.Children.Add(ArtifactNode(a, false));
                    appNode.Children.Add(joinNode);
                }
                foreach (var store in app.Where(a => !Joined(a)).GroupBy(a => a.SourcePath).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var storeNode = new NodeViewModel { Title = First(store, e => e.Title) is { } st ? $"{st} ({Path.GetFileName(store.Key)})" : Path.GetFileName(store.Key), Kind = NodeKind.Category, Glyph = "",
                                                        CountText = store.Sum(a => a.RecordCount).ToString("N0"), Description = store.Key };
                    foreach (var a in store.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)) storeNode.Children.Add(ArtifactNode(a, false));
                    appNode.Children.Add(storeNode);
                }
                node.Children.Add(appNode);
            }
            into.Add(node);
        }
        foreach (var (n, _) in Walk(into)) n.Session = s;
        RefreshTagCount();
        _ = UpdateCountsAsync(s, [.. into]);
        if (appsNode is not null) _ = AddAppsAsync(s, into, appsNode);
    }

    // per device, read once: its apps
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseSession, Task<AppCatalog>> AppsOf = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseSession, Task<Dictionary<string, int>>> MediaOf = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseSession, CaseSession> NoAppsSaid = new();

    /// <summary>The device's apps (<see cref="AppCatalog.Of"/>), read off the UI thread: Data by application, and the
    /// gallery's app of each file.</summary>
    internal static Task<AppCatalog> Catalog(CaseSession s) => AppsOf.GetValue(s, x => Task.Run(() => AppCatalog.Of(x)));

    /// <summary>Fills Data by application (spec 2026-11-06): every app once, by its recorded origin: installed by the user,
    /// preinstalled (one level per Code Path root), the system's, only traces. Each app with its Analyzed Data (and then that
    /// folder's icon), user data and technical data. Without apps (or when the report cannot be read) the
    /// node goes, and the status says why, once for the report (Task 144).</summary>
    async Task AddAppsAsync(CaseSession s, ICollection<NodeViewModel> siblings, NodeViewModel node)
    {
        var tree = _tree;
        AppCatalog? cat = null;
        string? unread = null;
        try { cat = await Catalog(s); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            unread = e.Message;
            ErrorLog.Write("Data by application", s.RootDir, e);
        }
        if (tree != _tree) return;
        if (cat is not { Apps.Count: > 0 })
        {
            siblings.Remove(node);
            if (NoAppsSaid.TryAdd(s, s)) // a rebuilt tree does not say it again over the status of what rebuilt it
            {
                var who = Devices.FirstOrDefault(d => d.Session == s)?.Label is { Length: > 0 } l ? l + ": " : "";
                Status = who + (unread is null ? Core.Loc.T("Data by application not shown: no app is recorded in the report.")
                                               : Core.Loc.T("Data by application not shown: the apps could not be read ({0}).", unread));
            }
            return;
        }
        Dictionary<string, int> media = [];
        // the files the report links, one per file as the gallery groups them, counted for each app holding them; read once a report
        try { media = await MediaOf.GetValue(s, x => Task.Run(() => { using var con = x.OpenDb(); return cat.MediaCounts(new MediaResolver(x).All(con, int.MaxValue).DistinctBy(m => m.ExtractionPath ?? m.RefId)); })); }
        catch (Microsoft.Data.Sqlite.SqliteException) { } // no media read: apps without Media
        if (tree != _tree) return;
        // each app's tables read with the AI, kept under its id: its analysis views (spec task 6), its stores read with a
        // recipe and their joins (Task 139), all under its AI Analysis
        var views = s.Manifest.Artifacts.Where(AiReadTables.Is).GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (title, apps, open, byPartition) in new[]
                 {
                     (Core.Loc.T("Installed by the user"), cat.Apps.Where(a => a.Origin == AppOrigin.Installed).ToList(), true, false),
                     (Core.Loc.T("Preinstalled"), cat.Apps.Where(a => a.Origin == AppOrigin.Preinstalled).ToList(), false, true),
                     (Core.Loc.T("System apps"), cat.Apps.Where(a => a.System).ToList(), false, false),
                     (Core.Loc.T("Not installed (traces only)"), cat.Apps.Where(a => a.Origin == AppOrigin.NotInstalled).ToList(), false, false),
                 })
        {
            if (apps.Count == 0) continue;
            var group = new NodeViewModel { Title = title, Kind = NodeKind.Group, Glyph = "\uE71D", IsExpanded = open, CountText = Core.Loc.T("{0} apps", apps.Count) };
            foreach (var part in apps.GroupBy(a => byPartition ? a.Partition : null).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var parent = group;
                if (part.Key is not null)
                    group.Children.Add(parent = new NodeViewModel { Title = part.Key == "" ? Core.Loc.T("(no code path recorded)") : part.Key,
                        Kind = NodeKind.Group, Glyph = "\uE8B7", CountText = Core.Loc.T("{0} apps", part.Count()) });
                foreach (var a in part.OrderBy(a => a.Title, StringComparer.OrdinalIgnoreCase)) parent.Children.Add(AppNode(a, title, cat, media.GetValueOrDefault(a.Id), views.GetValueOrDefault(a.Id) ?? []));
            }
            node.Children.Add(group);
        }
        node.CountText = Core.Loc.T("{0} apps", cat.Apps.Count);
        var added = Walk([node]).ToList();
        foreach (var (n, _) in added) n.Session = s;
        // the levels open again as they were before the rebuild (RebuildTree could not reach them)
        var above = Walk(Nodes).FirstOrDefault(x => x.Node == node).Path ?? [];
        foreach (var (n, path) in Walk(node.Children, [.. above, node]))
            if (_open.TryGetValue(PlaceOf(n, path), out var e)) n.IsExpanded = e;
        Relink([node]);
        await ExpandAsync(s, [node]);
    }

    /// <summary>An app titled "Name (package)" (spec 2026-11-06 §1), with its Analyzed Data (the Communications and E-mail
    /// views of its own chat and mail artifacts), its user data and its technical data (<see cref="AppCatalog.IsTechnical"/>):
    /// its own artifacts whole, the other artifacts filtered to its rows. <paramref name="media"/> report files it holds
    /// (<see cref="AppCatalog.Holds"/>): a Media node, the gallery of those files.</summary>
    static NodeViewModel AppNode(AppEntry a, string group, AppCatalog cat, int media = 0, IReadOnlyList<ArtifactInfo>? analysis = null)
    {
        // a view other apps own too (a module reading apps of one developer, MacroCategories.Applications) names every app
        string Named(string category, List<ArtifactInfo> arts) =>
            cat.Apps.Where(o => o.Own.Any(arts.Contains)).Select(o => o.Id).ToList() is { Count: > 1 } ids ? $"{category} ({string.Join(", ", ids)})" : category;
        // a module other apps read too (WhatsApp, WhatsApp Business) shows this app's accounts, backups and rows only
        var part = a.Own.Distinct().ToDictionary(x => x, x => cat.Part(a, x));
        var views = a.Own.Where(x => x.Conversation is not null && !AiReadTables.Is(x)).GroupBy(x => x.Category)
            .Select(g => cat.Mine(a, g) is { } mine ? ChatAppNode($"{g.Key} ({a.Id})", [.. g], mine) : ChatAppNode(Named(g.Key, [.. g]), [.. g]))
            .Concat(a.Own.Where(x => x.Email is not null && !AiReadTables.Is(x)).GroupBy(x => x.Category).Select(g => EmailAppNode(Named(g.Key, [.. g]), [.. g]))).ToList();
        // an app with Analyzed Data has that folder's icon, the others the plain app icon
        var app = new NodeViewModel { Title = a.Updated ? $"{a.Title} · {Core.Loc.T("updated")}" : a.Title, Kind = NodeKind.App, AppEntry = a, AppGroup = group, Glyph = views.Count > 0 ? "\uE8F1" : "\uE8B7",
                                      CountText = (a.Own.Sum(x => part[x].Count) + a.Rows.Sum(r => r.Count)).ToString("N0") };
        if (views.Count > 0)
        {
            var parsed = new NodeViewModel { Title = Core.Loc.T("Analyzed Data"), Kind = NodeKind.Group, Glyph = "\uE8F1" };
            foreach (var v in views) parsed.Children.Add(v);
            app.Children.Add(parsed);
        }
        if (analysis is { Count: > 0 })
        {
            // the app's tables read with the AI: its analysis views (spec task 6), its stores and their joins (Task 139); a
            // conversation when the table names a chat's roles, else a table
            var n = new NodeViewModel { Title = Core.Loc.T("AI Analysis"), Kind = NodeKind.Group, Glyph = "\uE9D9",
                                        CountText = analysis.Sum(x => x.RecordCount).ToString("N0") };
            foreach (var v in analysis.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                n.Children.Add(v.Conversation is not null ? ChatAppNode(v.Name, [v]) : ArtifactNode(v, false));
            app.Children.Add(n);
        }
        if (media > 0)
            app.Children.Add(new NodeViewModel { Title = Core.Loc.T("Media"), Kind = NodeKind.Gallery, AppEntry = a, Glyph = "", CountText = media.ToString("N0") });
        // the app's own folders of the extraction only (data, app group, external storage), browsed as Extraction Files is
        app.Children.Add(new NodeViewModel { Title = Core.Loc.T("Extraction Files"), Kind = NodeKind.Files, AppEntry = a, Glyph = "" });
        var several = a.Own.Select(x => x.Category).Distinct().Count() > 1;
        foreach (var (t, glyph, technical) in new[] { (Core.Loc.T("User data"), "", false), (Core.Loc.T("Technical data"), "", true) })
        {
            var own = a.Own.Where(x => AppCatalog.IsTechnical(x) == technical && part[x].Count > 0 && !AiReadTables.Is(x))
                .Select(x => (Node: ArtifactNode(x, several, part[x].Filter, part[x].Count), part[x].Count));
            var rows = a.Rows.Where(r => r.Technical == technical && !AiReadTables.Is(r.Artifact)).Select(r => (Node: new NodeViewModel { Title = r.Artifact.Name, Kind = NodeKind.Artifact,
                Artifact = r.Artifact, Filter = r.Filter, Glyph = "", CountText = r.Count.ToString("N0") }, r.Count));
            if (own.Concat(rows).OrderBy(x => x.Node.Title, StringComparer.OrdinalIgnoreCase).ToList() is not { Count: > 0 } all) continue;
            var n = new NodeViewModel { Title = t, Kind = NodeKind.Group, Glyph = glyph, CountText = all.Sum(x => x.Count).ToString("N0") };
            foreach (var x in all) n.Children.Add(x.Node);
            app.Children.Add(n);
        }
        return app;
    }

    /// <summary>The app's data of the report as Data by application shows it (spec task 6, Task 139): its own artifacts (its
    /// rows only, when other apps own them too) and the rows the other artifacts give it, user and technical data. The
    /// tables read with the AI are not data of the report.</summary>
    static List<AppAnalysis.AppPart> Analyzable(AppEntry app, AppCatalog cat) =>
    [
        // a module other apps own too with none of its rows for this app is left out: its filter would keep no value of it
        .. app.Own.Where(x => !AiReadTables.Is(x)).Distinct().Select(x => (Artifact: x, Part: cat.Part(app, x))).Where(x => x.Part.Filter is null || x.Part.Count > 0)
            .Select(x => new AppAnalysis.AppPart(x.Artifact, x.Part.Filter is { } f ? [f] : [], AppCatalog.IsTechnical(x.Artifact))),
        .. app.Rows.Where(r => !AiReadTables.Is(r.Artifact)).GroupBy(r => r.Artifact)
            .Select(g => new AppAnalysis.AppPart(g.Key, [.. g.Select(r => r.Filter)], g.First().Technical)),
    ];

    /// <summary>The stores an app's analysis looks at: the census of the case when it is made (saved, or finished since the
    /// case opened), else only the app's own folders are read, not the whole extraction (Task 150); null without the extraction.</summary>
    static async Task<List<UnparsedStore>?> CensusFor(CaseSession s, AppCatalog cat, string app) =>
        await Task.Run(() => UnparsedStores.Saved(s)) is { Version: >= UnparsedStores.InventoryVersion } saved ? [.. saved.Stores]
        : AutoJobs.CensusOf(s) is { IsCompletedSuccessfully: true } opening && opening.Result is { } found ? found
        : await Task.Run(() => UnparsedStores.CensusOfApp(s, cat, app));

    CancellationTokenSource? _analysis;
    /// <summary>An app's AI analysis or the reading of its view is running: the status bar's Stop ends it (Task 144).</summary>
    [ObservableProperty] private bool analysing;
    [RelayCommand] void StopAnalysis() => _analysis?.Cancel();

    /// <summary>A new analysis is refused while one runs (on any device): it would stop it unasked.</summary>
    bool AnalysisRunning()
    {
        if (Analysing) Status = Core.Loc.T("An AI Analysis is already running: stop it first.");
        return Analysing;
    }

    /// <summary>A new analysis; closing the report stops it too.</summary>
    CancellationToken StartAnalysis(CaseSession s)
    {
        _analysis = CancellationTokenSource.CreateLinkedTokenSource(s.Closing);
        Analysing = true;
        return _analysis.Token;
    }

    void EndAnalysis(CancellationToken ct) { if (_analysis?.Token == ct) Analysing = false; }

    /// <summary>A stopped analysis: what it saved in the case before the stop is shown, and said (Task 144).</summary>
    void AnalysisStopped(CaseSession s)
    {
        if (s.Closing.IsCancellationRequested) return;
        s.RefreshAiTables();
        RebuildTree();
        Status = Core.Loc.T("AI Analysis stopped: {0}", Core.Loc.T("Cancelled.")) + " " +
                 Core.Loc.T("What it had already saved stays in the case, under \"{0}\" in the app.", Core.Loc.T("AI Analysis"));
    }

    /// <summary>Whether the app has an analysis view in the case.</summary>
    internal static bool HasAnalysis(CaseSession s, AppEntry app) =>
        AiReadTables.Entries(s.AiDbPath).Any(e => e.Store == AppAnalysis.StoreOf(app.Id));

    /// <summary>Spec task 6 (Tasks 138-139): the AI analysis of an app over all its data. Its data of the report as Data by
    /// application shows it (user and technical data; of a table other apps share, its rows only): one analysis view the AI
    /// proposes from the facts of their columns and the values they share. Its stores in the extraction no module gave records
    /// (the census): each read with an AI recipe checked with its first rows, then their tables joined, as Enrich with AI does
    /// for one app. LEXIS reads every row; all is kept in the case under the app, the AI's proposal until validated.</summary>
    internal async Task AnalyzeApp(CaseSession s, AppEntry app)
    {
        if (AnalysisRunning()) return;
        var ai = Settings.Current.Ai;
        if (!ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return; }
        var role = ai.AnalysisRole;
        if (ai.ProviderOf(role) is not { } p || role.Model.Trim() == "") { Status = Core.Loc.T("Choose a text model in AI settings."); return; }
        var model = role.Model.Trim();
        var language = ai.AnswerLanguage;
        var x = s.Extraction;
        List<AppAnalysis.AppPart> parts;
        List<UnparsedStore> stores;
        Busy = true;
        Status = Core.Loc.T("Looking for the data of {0}…", app.Title);
        try
        {
            var cat = await Catalog(s);
            parts = Analyzable(app, cat);
            stores = x is null ? [] : UnparsedEnrich.StoresOf(await CensusFor(s, cat, app.Id) ?? [], app.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Core.Loc.T("AI Analysis stopped: {0}", e.Message);
            return;
        }
        finally { Busy = false; }
        var inReport = parts.Count > 0;
        // without the extraction an app known only from the lists of apps would be analyzed over those rows: said first (Task 144)
        if (x is null && inReport && parts.All(q => q.Technical) && MessageBox.Show(
                Core.Loc.T("{0}: without the extraction only its technical data in the report would be analyzed ({1:N0} tables), not its stores in the extraction. Locate the extraction in Extraction Files to read them too.\n\nAnalyze its technical data only?", app.Title, parts.Count),
                Core.Loc.T("AI Analysis"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Status = "";
            return;
        }
        if (!inReport && stores.Count == 0)
        {
            Status = x is null
                ? Core.Loc.T("{0} has no data in the report, and the extraction is not reachable to read its stores: locate it in Extraction Files.", app.Title)
                : Core.Loc.T("{0} has no data in the report and no readable store of its own in the extraction.", app.Title);
            return;
        }
        var sent = new List<string>();
        if (inReport)
            sent.Add(Core.Loc.T("the structure, the facts of the columns and three rows of each of its {0:N0} tables of the report (its rows only, user and technical data), and the values their columns share", parts.Count));
        if (stores.Count > 0)
            sent.Add(Core.Loc.T("the structure and the facts of the columns of its {0:N0} stores in the extraction that no module gave records, the first rows each recipe reads, and how their tables join", stores.Count));
        if (!AiViewModel.Confirm(p.Provider, app.Title + ": " + string.Join("; ", sent))) { Status = ""; return; }
        var recipes = RecipeStore.Shared;
        var plan = UnparsedEnrich.Plan(stores, recipes.Statuses(), AiReadTables.Entries(s.AiDbPath).Select(e => e.Store).ToHashSet(StringComparer.Ordinal));
        var (tables, rows) = (0, 0L);
        var progress = new Progress<(int Done, UnparsedEnrich.Outcome? Last)>(q =>
        {
            if (q.Last is { } o) (tables, rows) = (tables + o.Tables, rows + o.Rows);
            Status = Core.Loc.T("AI Analysis of {0} with {1}: store {2:N0}/{3:N0} · {4:N0} tables, {5:N0} rows read", app.Title, model, q.Done, plan.Count, tables, rows);
        });
        Busy = true;
        Status = Core.Loc.T("AI Analysis of {0} with {1}…", app.Title, model);
        var ct = StartAnalysis(s);
        try
        {
            var problems = new List<string>();
            var (view, joins, kept) = await Task.Run(async () =>
            {
                var store = AiStore.For(s);
                var client = ai.Client(p, s, store);
                AppAnalysis.Outcome? v = null;
                if (inReport)
                    v = await AppAnalysis.Run(s.DbPath, s.AiDbPath, recipes, app.Id, parts, client, store, p.Provider, model, language,
                        UnparsedJoins.Threshold, ct);
                List<UnparsedEnrich.JoinOutcome> made = [];
                if (stores.Count > 0)
                {
                    if (plan.Count > 0)
                        foreach (var o in await UnparsedEnrich.Run(x!, s.AiDbPath, recipes, plan, client, store, p.Provider, model, language, progress, ct))
                            problems.AddRange(o.Problems.Select(e => Path.GetFileName(o.Store.Path) + ": " + e));
                    (made, var more) = await UnparsedEnrich.JoinApp(x!, s.AiDbPath, recipes, app.Id, stores, client, store, p.Provider, model, language,
                        UnparsedJoins.Threshold, ct);
                    problems.AddRange(more);
                }
                // what the case holds of the app's stores, this run's and those read before (a rerun skips them)
                var paths = stores.Select(st => st.Path).ToHashSet(StringComparer.Ordinal);
                return (v, made, AiReadTables.Entries(s.AiDbPath).Where(e => paths.Contains(e.Store)).ToList());
            }, ct);
            await Task.Yield();   // the last progress report lands first
            s.RefreshAiTables();
            RebuildTree();
            var said = new List<string>();
            if (view is { } done) said.Add(ViewLine(app, done));
            if (stores.Count > 0)
                said.Add(Core.Loc.T("From the extraction: {0:N0} stores, {1:N0} tables and {2:N0} rows read, under \"{3}\" in the app, AI proposal to validate in \"{4}\"; {5:N0} stores without a recipe; joins: {6:N0} applied, {7:N0} below the threshold.",
                    stores.Count, kept.Count, kept.Sum(e => e.Rows), Core.Loc.T("AI Analysis"), Core.Loc.T("Unparsed stores"),
                    stores.Count - kept.Select(e => e.Store).Distinct(StringComparer.Ordinal).Count(), joins.Count(j => j.Applied), joins.Count(j => !j.Applied)));
            else if (x is null) said.Add(Core.Loc.T("The extraction is not reachable: the app's stores in it were not read."));
            Status = string.Join(" ", said);
            var lines = (view?.Joins ?? []).Concat(joins).Select(j => j.Join.From + " → " + j.Join.To + ": " + j.Rate.Line())
                .Concat(view?.Problems ?? []).Concat(problems).ToList();
            if (lines.Count > 0) MessageBox.Show(string.Join("\n", lines), Core.Loc.T("AI Analysis"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { AnalysisStopped(s); }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException or System.Net.Http.HttpRequestException)
        {
            Status = Core.Loc.T("AI Analysis stopped: {0}", e.Message);
        }
        finally { Busy = false; EndAnalysis(ct); }
    }

    /// <summary>Spec task 6: the app's analysis view kept as validated (read again from the report) or rejected (removed from the case).</summary>
    internal async Task KeepAnalysis(CaseSession s, AppEntry app, string status)
    {
        if (AnalysisRunning()) return;
        List<AppAnalysis.AppPart> parts;
        var recipes = RecipeStore.Shared;
        try
        {
            parts = Analyzable(app, await Catalog(s));
            // the fingerprint of its tables and columns, read in place: no copy of the app's rows (Task 144)
            var fp = await Task.Run(() => AppAnalysis.Fingerprint(s.DbPath, app.Id, parts));
            var current = await Task.Run(() => recipes.Current(fp));
            if (current is null || Recipe.Parse(current.Json).Recipe is not { } view)
            {
                Status = Core.Loc.T("No analysis view of {0}: create it with AI first.", app.Title);
                return;
            }
            await Task.Run(() => recipes.Add(fp, app.Id, Core.Loc.T("AI Analysis"), current.Model, status, view));
            if (status == RecipeStore.Rejected)
            {
                await Task.Run(() => AiReadTables.Remove(s.AiDbPath, AppAnalysis.StoreOf(app.Id)));
                s.RefreshAiTables();
                RebuildTree();
                Status = Core.Loc.T("Analysis view of {0} rejected: removed from the case.", app.Title);
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Core.Loc.T("AI Analysis stopped: {0}", e.Message);
            return;
        }
        await RunAnalysis(s, app, ct => Task.Run(() => AppAnalysis.Run(s.DbPath, s.AiDbPath, recipes, app.Id, parts, null, null, null, "", "",
            UnparsedJoins.Threshold, ct), ct), Core.Loc.T("Reading the analysis view of {0}…", app.Title));
    }

    /// <summary>What an analysis view of the report did, in one line.</summary>
    static string ViewLine(AppEntry app, AppAnalysis.Outcome o) =>
        Core.Loc.T("AI Analysis of {0}: {1:N0} views, {2:N0} rows, under \"{3}\" in the app ({4}); joins: {5:N0} applied, {6:N0} below the threshold.",
            app.Title, o.Tables, o.Rows, Core.Loc.T("AI Analysis"), o.Status == "" ? Core.Loc.T("nothing kept") : o.Status == RecipeStore.Proposal ? Core.Loc.T("AI proposal, to validate") : Core.Loc.T("validated"),
            o.Joins.Count(j => j.Applied), o.Joins.Count(j => !j.Applied));

    async Task RunAnalysis(CaseSession s, AppEntry app, Func<CancellationToken, Task<AppAnalysis.Outcome>> run, string busy)
    {
        Busy = true;
        Status = busy;
        var ct = StartAnalysis(s);
        try
        {
            var o = await run(ct);
            s.RefreshAiTables();
            RebuildTree();
            Status = ViewLine(app, o);
            var lines = o.Joins.Select(j => j.Join.From + " → " + j.Join.To + ": " + j.Rate.Line()).Concat(o.Problems).ToList();
            if (lines.Count > 0) MessageBox.Show(string.Join("\n", lines), Core.Loc.T("AI Analysis"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { AnalysisStopped(s); }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException or System.Net.Http.HttpRequestException)
        {
            Status = Core.Loc.T("AI Analysis stopped: {0}", e.Message);
        }
        finally { Busy = false; EndAnalysis(ct); }
    }

    /// <summary>A Communications app over these chat artifacts (the live ones when the module splits live and backups);
    /// ExpandAsync adds the levels ChatTree lays out.</summary>
    static NodeViewModel ChatAppNode(string title, List<ArtifactInfo> chats, Func<string, bool>? mine = null, IReadOnlyList<string>? categories = null) => new()
    {
        Title = title, Kind = NodeKind.ChatApp, Mine = mine, Categories = categories, Glyph = "\uE8F2", CountText = "…",
        ChatArtifacts = ChatTree.Live(chats) is { Count: > 0 } live ? live : chats,
    };

    /// <summary>An E-mail app over these mail artifacts; ExpandAsync adds one node per account.</summary>
    static NodeViewModel EmailAppNode(string title, List<ArtifactInfo> mail) => new()
        { Title = title, Kind = NodeKind.EmailApp, Glyph = "\uE715", ChatArtifacts = mail, CountText = mail.Sum(a => a.RecordCount).ToString("N0") };

    /// <param name="filter">The rows it opens with, <paramref name="count"/> of them (<see cref="AppCatalog.Part(AppEntry, ArtifactInfo)"/>); all when null.</param>
    /// <param name="app">The app of its rows when not its category (<see cref="AppCatalog.PartsByApp"/>): named after it,
    /// "WhatsApp - LID Map (WhatsApp Business)".</param>
    static NodeViewModel ArtifactNode(ArtifactInfo a, bool withApp, ColumnFilter? filter = null, long? count = null, string? app = null)
    {
        // ALEAPP names usually start with the app ("WeChat - Messages"); prefix the app only when they do not.
        var title = app is not null && !app.Equals(a.Category, StringComparison.OrdinalIgnoreCase) ? $"{a.Name} ({app})"
            : withApp && !a.Name.StartsWith(a.Category, StringComparison.OrdinalIgnoreCase) ? $"{a.Category} › {a.Name}" : a.Name;
        return new NodeViewModel { Title = title, Kind = NodeKind.Artifact, Artifact = a, Filter = filter,
            Glyph = a.Conversation is not null ? "" : "", CountText = (count ?? a.RecordCount).ToString("N0") };
    }

    /// <summary>A node of the Communications tree as ChatTree lays it out: an account (ChatAccount), its Chats section or a
    /// chat type (ChatType: the Chats section has no type preset), the Backups (ChatApp over the backup artifacts), a table
    /// filtered on its account column or whole (Artifact), Media (ChatMedia: the gallery of the section's chat artifacts), or
    /// a Calls / Contacts / Other Analysis / Stories folder (Category, listing its artifacts). NavigateTo prefers the copy of
    /// a table in Analyzed Data.</summary>
    static NodeViewModel ChatNodeOf(ChatNode c, CaseSession s, Func<string, bool>? mine)
    {
        var filtered = c.Kind == ChatNodeKind.Filtered;
        var n = new NodeViewModel
        {
            Session = s, Account = c.Account, App = c.App, Filter = c.Filter, Mine = mine,
            ChatType = c.Kind == ChatNodeKind.Recovered ? ConversationViewModel.DeletedOrRecovered : c.Type,
            Kind = c.Kind switch
            {
                ChatNodeKind.Account => NodeKind.ChatAccount, ChatNodeKind.Type or ChatNodeKind.Recovered or ChatNodeKind.Chats => NodeKind.ChatType,
                ChatNodeKind.Backup => c.Artifacts.Count > 0 ? NodeKind.ChatAccount : NodeKind.Category, // a backup with no chats opens nothing itself
                ChatNodeKind.Backups or ChatNodeKind.Separate => NodeKind.ChatApp, ChatNodeKind.Media => NodeKind.ChatMedia,
                ChatNodeKind.Filtered => NodeKind.Artifact, _ => NodeKind.Category,
            },
            Title = c.Kind switch
            {
                ChatNodeKind.Type => c.Type switch
                {
                    "Private" => Core.Loc.T("Private chats"), "Group" => Core.Loc.T("Group chats"), "Channel" => Core.Loc.T("Channels"),
                    _ => Core.Loc.Tc("choice", "Status"),
                },
                ChatNodeKind.Stories => Core.Loc.T("Stories"),
                ChatNodeKind.Backups => Core.Loc.T("Local backups"),
                ChatNodeKind.Recovered => Core.Loc.T("Deleted and recovered"),
                ChatNodeKind.Chats => Core.Loc.T("Chats"),
                ChatNodeKind.Calls => Core.Loc.T("Calls"),
                ChatNodeKind.Contacts => Core.Loc.T("Contacts"),
                ChatNodeKind.Media => Core.Loc.T("Media"),
                ChatNodeKind.OtherAnalysis => Core.Loc.T("Other Analysis"),
                _ => c.Title,
            },
            Glyph = c.Kind switch { ChatNodeKind.Account => "\uE77B", ChatNodeKind.Backup => "\uE78C", ChatNodeKind.Type => "\uE8BD", ChatNodeKind.Filtered => "\uE8A5",
                ChatNodeKind.Recovered => "\uE74D", ChatNodeKind.Chats => "\uE8F2", ChatNodeKind.Calls => "\uE717", ChatNodeKind.Contacts => "\uE779",
                ChatNodeKind.Media => "\uEB9F", ChatNodeKind.OtherAnalysis => "\uE9D9", _ => "\uE8B7" },
            Artifact = filtered ? c.Artifacts[0] : null,
            ChatArtifacts = filtered ? null : c.Artifacts,
            CountText = c.Kind switch
            {
                ChatNodeKind.Filtered => c.Messages.ToString("N0"),
                ChatNodeKind.Stories => c.Artifacts.Sum(a => a.RecordCount).ToString("N0"),
                ChatNodeKind.Calls or ChatNodeKind.Contacts or ChatNodeKind.OtherAnalysis => c.Messages > 0 ? c.Messages.ToString("N0") : "",
                ChatNodeKind.Media => "",
                _ => Core.Loc.T("{0:N0} chats · {1:N0}", c.Chats, c.Messages),
            },
        };
        foreach (var child in c.Children) n.Children.Add(ChatNodeOf(child, s, mine));
        return n;
    }

    /// <summary>Every node below these, depth first, with the chain of ancestors that leads to it.</summary>
    static IEnumerable<(NodeViewModel Node, NodeViewModel[] Path)> Walk(IEnumerable<NodeViewModel> nodes, NodeViewModel[]? path = null)
    {
        path ??= [];
        foreach (var n in nodes)
        {
            yield return (n, path);
            foreach (var x in Walk(n.Children, [.. path, n])) yield return x;
        }
    }

    /// <summary>Below each ChatApp node the levels ChatTree lays out, below each EmailApp node one node per account its mail
    /// tables name: in Communications, E-mail and the apps' Analyzed Data. False when the tree was rebuilt meanwhile.</summary>
    async Task<bool> ExpandAsync(CaseSession s, IReadOnlyList<NodeViewModel> roots)
    {
        var tree = _tree;
        var chatNodes = Walk(roots).Select(x => x.Node).Where(n => n.Kind == NodeKind.ChatApp).ToList();
        // taken before any await: an app tree added meanwhile expands its own nodes (taken later, its mail accounts came twice)
        var mailApps = Walk(roots).Select(x => x.Node).Where(n => n.Kind == NodeKind.EmailApp).ToList();
        var shaped = await Task.Run(() =>
        {
            using var con = s.OpenDb();
            // one read per module, however many nodes show it (Communications, the apps' Analyzed Data), then each node's tree
            // a Communications app shows every module its data comes from (Task 164), read together
            static string KeyOf(NodeViewModel n) => string.Join("\n", (n.Categories ?? [n.ChatArtifacts![0].Category]).Order(StringComparer.Ordinal));
            var read = chatNodes.GroupBy(KeyOf).ToDictionary(g => g.Key,
                g => ChatTree.Load(con, s.Manifest.Artifacts.Where(a => g.Key.Split('\n').Contains(a.Category)).ToList()));
            return chatNodes.Select(n => read[KeyOf(n)](n.Mine)).ToList();
        });
        if (tree != _tree) return false;
        foreach (var (n, x) in chatNodes.Zip(shaped))
        {
            // the bucket of rows tied to no chat is not a chat (spec 2026-11-03 §2.4)
            var all = n.ChatArtifacts!.SelectMany(a => x.Groups[a]).Where(g => g.Type != ChatTree.Unassociated).ToList();
            n.CountText = Core.Loc.T("{0:N0} chats · {1:N0}", all.Sum(g => g.Chats), all.Sum(g => g.Messages));
            foreach (var node in x.Nodes) n.Children.Add(ChatNodeOf(node, s, n.Mine));
        }
        // the account, type and Backups levels open again as they were before the rebuild (RebuildTree could not reach them)
        foreach (var (n, path) in Walk(Nodes).Where(x => chatNodes.Contains(x.Node)).SelectMany(x => Walk(x.Node.Children, [.. x.Path, x.Node])))
            if (_open.TryGetValue(PlaceOf(n, path), out var e)) n.IsExpanded = e;
        Relink(chatNodes);
        // E-mail: under each app one node per account its mail tables name, as the chats (spec: per account, its emails)
        try
        {
            var accounts = await Task.Run(() =>
            {
                using var con = s.OpenDb();
                var names = MailAccounts.Names(con);
                // Task 154: a table with no account column (Apple Mail) by the account its folders name, when they do
                IEnumerable<(ArtifactInfo Artifact, string Value, long Count)> Of(ArtifactInfo a) =>
                    a.Email!.Account is { } account ? ArtifactQuery.ValueCounts(con, a, account).Select(v => (a, v.Value, v.Count))
                    : a.Email.Folder is { } folder && ArtifactQuery.ValueCounts(con, a, folder).Select(v => (a, MailAccounts.Of(v.Value, names), v.Count)).ToList()
                        is var byFolder && byFolder.Any(x => x.Item2 != "") ? byFolder : [];
                return mailApps.Select(n => n.ChatArtifacts!.Where(a => a.Email is not null).SelectMany(Of).ToList()).ToList();
            });
            if (tree != _tree) return false;
            foreach (var (n, list) in mailApps.Zip(accounts))
                foreach (var g in list.GroupBy(x => x.Value).OrderBy(g => g.Key == "").ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                    n.Children.Add(new NodeViewModel { Session = s, Kind = NodeKind.EmailAccount, Glyph = "", Account = g.Key,
                        Title = g.Key == "" ? Core.Loc.T("(no account recorded)") : g.Key, ChatArtifacts = [.. g.Select(x => x.Artifact).Distinct()],
                        CountText = g.Sum(x => x.Count).ToString("N0") });
            Relink(mailApps);
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { } // the apps stay without account children
        return tree == _tree;
    }

    async Task UpdateCountsAsync(CaseSession s, IReadOnlyList<NodeViewModel> roots)
    {
        var tree = _tree;
        if (!await ExpandAsync(s, roots)) return;
        // the timeline's count builds its index (a read of every dated column): apart, so the media counts do not wait for it
        var counting = Task.Run(() => Timeline.Count(s));
        var (media, documents) = await Task.Run(() =>
        {
            using var con = s.OpenDb();
            var all = new MediaResolver(s).All(con, int.MaxValue);
            // the files the Documents view lists by default: one per file, as the gallery groups them
            return (all.Count, all.Where(RawFiles.IsDocument).Select(m => m.ExtractionPath ?? m.RefId).Distinct().Count());
        });
        long? timeline;
        try { timeline = await counting; }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or System.IO.IOException or InvalidOperationException)
        { timeline = null; } // the timeline view says why when opened; the other counts still show
        if (tree != _tree) return;
        foreach (var n in roots)
        {
            if (n.Kind == NodeKind.Timeline && timeline is { } t) n.CountText = t.ToString("N0");
            if (n.Kind == NodeKind.Gallery) n.CountText = media.ToString("N0");
            if (n.Kind == NodeKind.Documents) n.CountText = documents.ToString("N0");
        }
        if (timeline is { } total) _timelineTotals[s] = total;
        if (CaseOf(s) is { JointTimeline: { } joint } c && c.Devices.All(d => _timelineTotals.ContainsKey(d.Session)))
            joint.CountText = c.Devices.Sum(d => _timelineTotals[d.Session]).ToString("N0");
        // Chromium artifacts hold every Chromium browser of the device: one child per browser, opening the table filtered.
        var browserNodes = Walk(roots).Select(x => x.Node).Where(n => n.Kind == NodeKind.Artifact && n.Filter is null
            && n.Artifact!.Column(BrowserColumn) is not null).ToList();
        Dictionary<ArtifactInfo, IReadOnlyList<(string Value, long Count)>> browsers;
        try
        {
            browsers = await Task.Run(() =>
            {
                using var con = s.OpenDb();
                return browserNodes.Select(n => n.Artifact!).Distinct()
                    .ToDictionary(a => a, a => ArtifactQuery.ValueCounts(con, a, BrowserColumn));
            });
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return; } // the tree stays without browser children
        if (tree != _tree) return;
        foreach (var n in browserNodes)
        {
            if (browsers[n.Artifact!] is not { Count: > 1 } values) continue; // one browser: the table itself is its list
            var col = n.Artifact!.Column(BrowserColumn)!.Sql;
            foreach (var (value, count) in values)
                n.Children.Add(new NodeViewModel { Session = s, Kind = NodeKind.Artifact, Artifact = n.Artifact, Glyph = "",
                    Title = value == "" ? Core.Loc.T("(no browser recorded)") : MacroCategories.BrowserLabel(value), CountText = count.ToString("N0"),
                    Filter = value == "" ? new ColumnFilter(col, "empty") : new ColumnFilter(col, "equals", value) });
        }
        Relink(browserNodes);
        // Vault inventory nodes: compute the padlock state off-thread (reads lava read-only), paint on the UI thread.
        var vaultNodes = Walk(roots).Select(x => x.Node).Where(n => n.IsVault).ToList();
        if (vaultNodes.Count > 0)
        {
            var unlocked = await Task.Run(() => vaultNodes
                .Select(n => AleappReader.Core.VaultLockState.Of(s, n.Artifact!, AleappReader.Core.VaultOverlay.Load(s)).AllUnlocked).ToList());
            if (tree != _tree) return;
            foreach (var (n, u) in vaultNodes.Zip(unlocked)) n.VaultUnlocked = u;
        }
    }

    /// <summary>Tabs whose node RebuildTree could not find yet (UpdateCountsAsync adds it later) take it back once it is below
    /// these, matched on the key a node's tab carries; the tree marks the tab in front again.</summary>
    void Relink(IEnumerable<NodeViewModel> roots)
    {
        foreach (var t in Tabs.Where(t => t.Node is null))
            // a tab goes back to its category, not to its copy under Data by application
            if (Walk(roots).Where(x => KeyOf(x.Node) == t.Key).OrderBy(x => x.Path.Any(p => p.Apps)).Select(x => x.Node).FirstOrDefault() is { } hit)
            {
                t.Node = hit;
                if (t == SelectedTab) hit.IsSelected = true; // not OnSelectedTabChanged: that would also clear the details
            }
    }

    /// <summary>The Tagged Items node of each device shows that device's tags.</summary>
    public void RefreshTagCount()
    {
        foreach (var (n, _) in Walk(Nodes))
            if (n.Kind == NodeKind.Tagged && n.Session is { } s) n.CountText = s.Tags.All().Count.ToString("N0");
    }

    /// <summary>Tags the records; with <paramref name="toggle"/> (menus, shortcuts) records that all hold that tag lose it.
    /// Returns false when it removed the tag.</summary>
    public bool SetTag(IEnumerable<(ArtifactInfo Artifact, long RowId)> records, string? tag, bool toggle = false)
    {
        var groups = records.GroupBy(r => r.Artifact, ReferenceEqualityComparer.Instance)
            .Select(g => ((ArtifactInfo)g.Key!, g.Select(r => r.RowId).Distinct().ToList())).ToList();
        if (toggle && tag is not null && groups.All(x => SessionOf(x.Item1) is { } s &&
                s.Tags.ForTable(x.Item1.TableName) is var cur && x.Item2.All(id => cur.GetValueOrDefault(id)?.Tag == tag)))
            tag = null;
        if (tag is null && !DropNotes(groups.Sum(x => SessionOf(x.Item1) is { } s && s.Tags.ForTable(x.Item1.TableName) is var cur
                ? x.Item2.Count(id => cur.GetValueOrDefault(id)?.Note is { Length: > 0 }) : 0)))
            return true;
        foreach (var (a, ids) in groups)
        {
            if (SessionOf(a) is not { } s) continue;
            s.Tags.SetMany(a.TableName, ids, tag);
            OnTagChanged(a, ids, tag);
        }
        return tag is not null;
    }

    /// <summary>Removing a tag deletes the examiner's note with it: with notes among the records, asks first (No by default).</summary>
    public static bool DropNotes(int notes) => notes == 0 ||
        MessageBox.Show(Core.Loc.T("{0:N0} of these records have a note: removing the tag deletes the note too. Remove it?", notes), "LEXIS",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Called after any tag change so every view showing that row stays in step.</summary>
    public void OnTagChanged(ArtifactInfo artifact, IReadOnlyCollection<long> rowIds, string? tag)
    {
        var s = SessionOf(artifact);
        RefreshTagCount();
        Details.SyncTag(s, artifact.TableName, rowIds, tag);
        foreach (var t in Tabs)
        {
            if (t.Content is ArtifactViewModel av && av.Artifact.TableName == artifact.TableName && SessionOf(av.Artifact) == s) av.UpdateTag(rowIds, tag);
            if (t.Content is ChatViewModel cv && cv.Artifact.TableName == artifact.TableName && SessionOf(cv.Artifact) == s) cv.UpdateTag(rowIds, tag);
            if (t.Content is TaggedViewModel tv) tv.Refresh();
        }
    }

    public void NavigateTo(ArtifactInfo artifact, string? filter = null, long? selectRowId = null)
    {
        if (SessionOf(artifact) is not { } s) return;
        // the artifact in its macro category rather than under Data by application
        var hit = Walk(Nodes).Where(x => x.Node.Artifact == artifact && x.Node.Kind == NodeKind.Artifact && x.Node.Filter is null)
            .OrderBy(x => x.Path.Any(p => p.Apps || p.Kind == NodeKind.Chats)).FirstOrDefault();
        foreach (var parent in hit.Path ?? []) parent.IsExpanded = true;
        Show(hit.Node is { } n ? KeyOf(n) : $"{Dev(s)}|{NodeKind.Artifact}|{K(artifact.TableName)}||", hit.Node?.Title ?? artifact.Name,
             hit.Node?.Glyph ?? "", () => new ArtifactViewModel(this, s, artifact, filter, selectRowId), hit.Node, replace: true, session: s);
    }

    /// <summary>An artifact's table with a column filter set (e.g. one album of the gallery).</summary>
    public void OpenFiltered(ArtifactInfo artifact, ColumnFilter filter, string title)
    {
        if (SessionOf(artifact) is not { } s) return;
        Show($"{Dev(s)}|filtered|{K(artifact.TableName)}|{K(filter.Sql)}|{K(filter.Value)}", title, "", () => new ArtifactViewModel(this, s, artifact, columnFilter: filter), session: s);
    }

    /// <summary>Opens the Extraction Files view on a recorded source file.</summary>
    public void ShowInFiles(string recorded, CaseSession? session = null)
    {
        if ((session ?? Session) is not { } s) return;
        var node = Walk(Nodes).Select(x => x.Node).FirstOrDefault(n => n.Kind == NodeKind.Files && n.AppEntry is null && n.Session == s);
        Show(node is { } n ? KeyOf(n) : $"files|{Dev(s)}", node?.Title ?? Core.Loc.T("Extraction Files"), node?.Glyph ?? "", () => new FilesViewModel(this, s), node, session: s);
        if (SelectedTab?.Content is FilesViewModel f) f.Reveal(recorded);
    }

    /// <summary>The artifact's positions on the map; with <paramref name="focus"/> centred and zoomed on that one.</summary>
    public void NavigateToMap(ArtifactInfo artifact, GeoPoint? focus = null)
    {
        if (SessionOf(artifact) is not { } s) return;
        Show($"map|{Dev(s)}|{artifact.TableName}", Core.Loc.T("Map") + " · " + artifact.Name, "", () => new MapViewModel(this, s, artifact, focus), replace: true, session: s);
    }

    /// <summary>Opens the Statistics view of a device.</summary>
    public void ShowStatistics(CaseSession s)
    {
        var node = Walk(Nodes).Select(x => x.Node).FirstOrDefault(n => n.Kind == NodeKind.Statistics && (n.Session ?? Session) == s);
        Show(node is { } n ? KeyOf(n) : $"stats|{Dev(s)}", Core.Loc.T("Statistics"), node?.Glyph ?? "", () => new StatisticsViewModel(this, s), node, session: s);
    }

    /// <summary>The timeline of a device on one day (in the display time zone).</summary>
    public void ShowTimelineDay(CaseSession s, DateOnly day)
    {
        var d = day.ToDateTime(TimeOnly.MinValue);
        Show($"timeline-day|{Dev(s)}", Core.Loc.T("Timeline") + " · " + ValueFormatter.Shown(day), "", () => new TimelineViewModel(this, [DeviceOf(s)!]) { From = d, To = d },
             replace: true, session: s);
    }

    /// <summary>A zone of interest on the map of its devices (the joint map for several), centred and zoomed on it.</summary>
    public void ShowZoneOnMap(IReadOnlyList<Device> devices, GeoPoint focus)
    {
        var s = devices[0].Session;
        var c = CaseOf(s);
        Show(devices.Count > 1 ? $"zonemap|case{(c is null ? 0 : Id(c))}" : $"zonemap|{Dev(s)}", Core.Loc.T("Map · Zone"), "", () => devices.Count > 1 ? new MapViewModel(this, devices, focus) : new MapViewModel(this, s, null, focus),
             replace: true, session: devices.Count > 1 ? null : s, @case: c);
    }

    /// <summary>The co-presences found on a map of their own (one per case), opened on <paramref name="focus"/>.</summary>
    public void ShowCoPresenceMap(IReadOnlyList<Device> devices, IReadOnlyList<CoPresenceGroup> groups, double radius, GeoPoint? focus)
    {
        var c = CaseOf(devices[0].Session);
        Show($"copresmap|case{(c is null ? 0 : Id(c))}", Core.Loc.T("Map · Co-Presence"), "", () => new MapViewModel(this, devices, groups, radius, focus),
             replace: true, @case: c);
    }

    [RelayCommand(CanExecute = nameof(HasCase))]
    void Search()
    {
        // a search of one device in front searches that device again
        if (!string.IsNullOrWhiteSpace(SearchText)) SearchFor(SearchText, (SelectedTab?.Content as SearchViewModel)?.Devices);
    }

    /// <summary>Runs a search in a tab of its own (the same query again brings its tab forward and runs it anew).</summary>
    public void SearchFor(string query, IReadOnlyList<Device>? devices = null)
    {
        if (Session is null) return;
        query = query.Trim();
        SearchText = query;
        // across the devices of the case of the device in front, or the one device of a device's Search
        if (CaseOf(Session) is not { } c) return;
        var one = devices is { Count: 1 } && c.Devices.Count > 1 ? devices[0] : null;
        // the categories of the node selected in the tree (a category or a group of them), else all
        var categories = SelectedNode is { Kind: NodeKind.Category or NodeKind.Group or NodeKind.App } n && n.Artifacts().Any()
            ? n.Artifacts().Select(a => a.Category).ToHashSet() : null;
        var search = new SearchViewModel(this, one is null ? c.Devices : [one], query, categories);
        ShowSearchHistory(); // the search just added comes first
        var node = one is null ? c.SearchNode : SearchNodeOf(one.Session);
        if (one is null) c.LastSearch = search;
        else if (node is not null) node.Kept = search;
        if (node is not null) node.CountText = "…";
        var text = query.Length > 30 ? query[..30] + "…" : query;
        Show($"search|{Id(c)}|{(one is null ? "" : Dev(one.Session))}|{query}", Core.Loc.T("Search") + " · " + (one is null ? text : $"{one.Label} · {text}"),
             node?.Glyph ?? "", () => search, replace: true, @case: c);
    }

    /// <summary>The recent searches under each Search node, newest first: a click runs one again. The nodes are moved,
    /// not rebuilt, so the one being clicked stays selected.</summary>
    void ShowSearchHistory()
    {
        foreach (var n in Walk(Nodes).Select(x => x.Node).Where(n => n.Kind == NodeKind.Search).ToList())
        {
            if ((n.Session ?? n.Case?.Devices.FirstOrDefault()?.Session) is not { } s) continue;
            var want = s.SearchHistory;
            var kids = n.Children;
            for (var i = kids.Count - 1; i >= 0; i--) if (!want.Contains(kids[i].Title)) kids.RemoveAt(i);
            for (var i = 0; i < want.Count; i++)
            {
                var at = kids.IndexOf(kids.FirstOrDefault(k => k.Title == want[i])!);
                if (at < 0) kids.Insert(i, new NodeViewModel { Title = want[i], Kind = NodeKind.SearchQuery, Glyph = "", Session = n.Session, Case = n.Case });
                else if (at != i) kids.Move(at, i);
            }
        }
    }

    /// <summary>Forgets one recent search (its node) or all of them (the Search node): of the device, or of every device of the case.</summary>
    public void ForgetSearch(NodeViewModel node)
    {
        IEnumerable<CaseSession> sessions = node.Session is { } one ? [one] : node.Case?.Devices.Select(d => d.Session) ?? [];
        foreach (var s in sessions)
            if (node.Kind == NodeKind.SearchQuery) s.RemoveSearch(node.Title); else s.ClearSearchHistory();
        ShowSearchHistory();
    }

    NodeViewModel? SearchNodeOf(CaseSession s) => Walk(Nodes).Select(x => x.Node).FirstOrDefault(n => n.Kind == NodeKind.Search && n.Session == s);

    /// <summary>Reloads every open view (after a change in what searches look at).</summary>
    public void RefreshViews()
    {
        foreach (var t in Tabs) if (t.Content is IRefreshable r) r.Refresh();
    }

    public void SetSearchCount(SearchViewModel search, int artifacts, long hits)
    {
        if ((Cases.FirstOrDefault(c => c.LastSearch == search)?.SearchNode ??
             Walk(Nodes).Select(x => x.Node).FirstOrDefault(n => n.Kind == NodeKind.Search && n.Kept == search)) is { } node)
            node.CountText = $"{hits:N0}";
        Status = Core.Loc.T("Search: {0:N0} hits in {1} artifacts", hits, artifacts);
    }

    /// <summary>Raised after a module run succeeds, so an open grid/details on that artifact re-reads its overlay.</summary>
    public event Action<ArtifactInfo>? ModuleChanged;

    /// <summary>Run an analysis module on an artifact node (from the tree context menu): a modal progress window, then,
    /// on success, refresh the node's padlock and notify any open view of that artifact. Never touches a LEAPP file.</summary>
    [RelayCommand]
    async Task RunModule((NodeViewModel Node, ILexisModule Module) arg)
    {
        var (node, module) = arg;
        if ((node.Session ?? Session) is not { } session || node.Artifact is not { } artifact) return;
        var vm = new ModuleRunViewModel(module, session, artifact);
        new Views.ModuleRunWindow { DataContext = vm, Owner = Application.Current.MainWindow }.ShowDialog();
        if (vm.Succeeded)
        {
            await node.RefreshVaultLockAsync();        // padlock → green (no-op for a non-vault module)
            ModuleChanged?.Invoke(artifact);           // U7: grid/details refresh
        }
    }

    /// <summary>Runs ALEAPP or iLEAPP and opens the report in the case chosen there: the case in front by default, an
    /// open case, a new one (made with the case number typed for the run), or NO CASE.</summary>
    [RelayCommand]
    async Task NewExtraction()
    {
        var choices = new List<CaseChoice> { new(Core.Loc.T("NO CASE (the report on its own)"), null) };
        choices.AddRange(Cases.Where(c => !c.IsDefault).Select(c => new CaseChoice(c.Title, c)));
        choices.Add(new(Core.Loc.T("New case…"), null, IsNew: true));
        var front = SelectedNode?.Case ?? CaseOf(Session);
        var vm = new ExtractionViewModel { CaseChoices = choices, TargetCase = choices.FirstOrDefault(c => c.Case is not null && c.Case == front) ?? choices[0] };
        // Modeless and not owned: a run can take hours, and what is already open must stay readable meanwhile.
        var win = new Views.ExtractionWindow { DataContext = vm };
        var closed = new TaskCompletionSource();
        win.Closed += (_, _) => closed.TrySetResult();
        win.Show();
        await closed.Task;
        if (vm.ResultManifest is not { } report) return;
        await OpenCaseAsync(report);
        if (Devices.FirstOrDefault(d => d.Path != "" && SamePath(d.Path, report)) is not { } device) return;
        if (vm.TargetCase is { IsNew: true })
        {
            var cvm = new InvestigationCaseViewModel(new LexisCase("", vm.CaseNumber.Trim(), [new LexisDevice(device.Path, device.Label, device.Color)]), null, OpenCaseFiles());
            new Views.InvestigationCaseWindow { DataContext = cvm, Owner = Application.Current.MainWindow }.ShowDialog();
            if (cvm.Saved is { } file) await OpenCaseAsync(file); // the case takes the report out of NO CASE
        }
        else if (vm.TargetCase?.Case is { } target && Cases.Contains(target)) MoveDeviceToCase(device, target);
    }

    [RelayCommand(CanExecute = nameof(HasCase))]
    void PortableCase()
    {
        // The device selected in the tree (its node or anything under it); from a joint view, the one in front.
        if ((SelectedNode?.Session ?? Session) is not { } s) return;
        if (HasCase) Status = Core.Loc.T("Portable case of the selected device: {0}", DeviceOf(s)?.Label);
        var vm = new PortableCaseViewModel(s);
        new Views.PortableCaseWindow { DataContext = vm, Owner = Application.Current.MainWindow }.ShowDialog();
    }

    [RelayCommand]
    static void ShowExports() => ExportLogWindow.ShowLog();

    [RelayCommand]
    void About() => AboutWindow.Show(Core.Loc.T("About LEXIS"),
        "LEXIS — LEAPP Reader\n\n" + Core.Loc.T("A reader for the reports of ALEAPP (Android) and iLEAPP (iOS), which it also carries and runs to analyze new extractions.") + "\n" +
        Core.Loc.T("Evidence databases are opened read-only. Tags and notes are stored in _reader_tags.db beside the case.") + "\n\n" +
        Core.Loc.T("Built on the LEAPP project by Alexis Brignoni and its contributors (MIT license):") + "\n" +
        "ALEAPP: https://github.com/abrignoni/ALEAPP\niLEAPP: https://github.com/abrignoni/iLEAPP\n\n" +
        Core.Loc.T("Projects studied for further features (ideas reimplemented; code is ported only where its license allows, with attribution):") + "\n" +
        Core.Loc.T("MVT, Mobile Verification Toolkit (STIX2 indicator format and matching rules; MVT License 1.1)") + ": https://github.com/mvt-project/mvt\n" +
        Core.Loc.T("Indicator feeds") + ": https://github.com/mvt-project/mvt-indicators\n" +
        "FFS-Explorer: https://github.com/KlasScripts/FFS-Explorer\n" +
        "SignalToALEAPP (MIT): https://github.com/AndroidIosForensik/SignalToALEAPP\n" +
        "ThreemaToALEAPP (MIT): https://github.com/AndroidIosForensik/ThreemaToALEAPP\n" +
        "peach-forensics (Apache-2.0): https://github.com/kalink0/peach-forensics\n" +
        "android-crypto-wallet-forensics: https://github.com/GabrielNeves24/android-crypto-wallet-forensics\n" +
        "verichron-epoch: https://github.com/vermiliontides/verichron-epoch\n\n" +
        Core.Loc.T("Data and formats: BIP-39 English wordlist (embedded for seed-phrase detection)") + ": https://github.com/bitcoin/bips/blob/master/bip-0039/english.txt\n" +
        Core.Loc.T("Android backup (.ab) format, from AOSP platform_frameworks_base (Apache-2.0)") + ": https://android.googlesource.com/platform/frameworks/base\n\n" +
        new System.IO.StreamReader(typeof(MainViewModel).Assembly.GetManifestResourceStream("NOTICE")!).ReadToEnd());
}

public interface IRefreshable { void Refresh(); }

/// <summary>A view that marks the items a running AI job is working on (<see cref="AiBusy"/>).</summary>
public interface IAiMarks
{
    void AiBusyChanged(string db, IReadOnlySet<string> keys);
    /// <summary>A job ended: read again what the AI has analysed (AI·1, AI·G, the star on files).</summary>
    void AiReachChanged() { }
}
