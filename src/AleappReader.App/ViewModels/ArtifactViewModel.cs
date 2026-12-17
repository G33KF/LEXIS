using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>One grid row: formatted cells for display, raw values for details and export.</summary>
public partial class GridRow(long rowId, string[] cells, object?[] raw, string? tag, bool isChecked = false,
    Action<GridRow>? onCheck = null, string recovered = "") : ObservableObject
{
    public long RowId { get; } = rowId;
    public string[] Cells { get; } = cells;
    public object?[] Raw { get; } = raw;
    /// <summary>Why the record is a recovered (deleted) one, "" for a live record.</summary>
    public string Recovered { get; } = recovered;
    /// <summary>A row still loading.</summary>
    public bool IsPlaceholder => RowId < 0;
    [ObservableProperty] private string? tag = tag;
    [ObservableProperty] private bool isChecked = isChecked;
    /// <summary>A running AI job is working on the record.</summary>
    [ObservableProperty] private bool aiBusy;
    /// <summary>How the AI analysed the record: AI·1 alone, AI·G in a group, both, or "".</summary>
    [ObservableProperty] private string aiMark = "";

    partial void OnIsCheckedChanged(bool value) => onCheck?.Invoke(this);

    public static GridRow Placeholder(int columns) => new(-1, [.. Enumerable.Repeat("…", columns)], new object?[columns], null);
}

/// <summary>The saved AI translations of one table's records, shown instead of the original text, beside it, or not at all.</summary>
public partial class TranslationView(CaseSession s, ArtifactInfo a) : ObservableObject
{
    public const string Original = /*choice*/"Original", Translated = /*choice*/"Translated", Both = /*choice*/"Both";
    public static string[] Modes { get; } = [Original, Translated, Both];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Shown))] private string mode = Original;
    /// <summary>Translations show (Translated or Both): in a table, as a column beside the record's own.</summary>
    public bool Shown => Mode != Original;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CountText))] private IReadOnlyDictionary<long, string> byRow = new Dictionary<long, string>();
    public string CountText => ByRow.Count == 0 ? Core.Loc.T("no translations yet") : Core.Loc.T("{0:N0} translated", ByRow.Count);
    /// <summary>What the AI read in each file (description, text in it and its translation, transcription), by media ref
    /// id, shown under the file with the translations.</summary>
    [ObservableProperty] private IReadOnlyDictionary<string, string> byMedia = new Dictionary<string, string>();

    partial void OnModeChanged(string value) => _ = LoadAsync(); // translations made since, in the AI window too

    public async Task LoadAsync()
    {
        var prefix = $"[{a.TableName}#";
        try
        {
            var store = AiStore.For(s);
            // excluded or corrected by the examiner (details › AI Analysis): shown as left there
            ByRow = await Task.Run(() => AiText.Translations(AiText.AsRevised(store, store.Results("Translation").ToList()))
                .Select(kv => (kv.Value, Id: kv.Key.StartsWith(prefix, StringComparison.Ordinal) && long.TryParse(kv.Key[prefix.Length..^1], out var id) ? id : -1))
                .Where(x => x.Id >= 0).ToDictionary(x => x.Id, x => x.Value));
            ByMedia = await Task.Run(() => AiText.AsRevised(store, store.MediaResults().ToList()).SelectMany(r => r.Cited.Where(k => k.StartsWith("[media#", StringComparison.Ordinal)).Select(k => (k, r)))
                .GroupBy(x => x.k).ToDictionary(g => g.Key[7..^1], g => string.Join("\n", AiText.Notes(g.Select(x => x.r), g.Key).Select(n => $"{n.Name}: {n.Text}"))));
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { } // AI base unreadable: no translations shown
    }
}

/// <summary>The addresses derived for one table's records ("Get address"), shown as a column when there are any.</summary>
public partial class AddressView(CaseSession s, ArtifactInfo a) : ObservableObject
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Shown))] private IReadOnlyDictionary<long, string> byRow = new Dictionary<long, string>();
    public bool Shown => ByRow.Count > 0;

    /// <summary>A derived address with its source, as a cell or a marker label shows it.</summary>
    public static string Line(ExportAddress x) => x.Text + " " + (x.Online ? Core.Loc.T("(online)") : Core.Loc.T("(offline, indicative)"));

    int _version;

    /// <summary>Reads the addresses again; a read started earlier and ending later never replaces a newer one.</summary>
    public async Task LoadAsync()
    {
        var version = ++_version;
        var byRow = await Task.Run(() => ExportAddress.For(s, a.TableName).ToDictionary(kv => kv.Key, kv => Line(kv.Value)));
        if (version == _version) ByRow = byRow;
    }
}

/// <summary>Table view of any artifact, driven only by its manifest columns. Rows are read as the grid scrolls.</summary>
public partial class ArtifactViewModel : ObservableObject, IRefreshable, IDisposable, IColumnFilters, IAiMarks
{
    readonly MainViewModel _main;
    readonly CaseSession _s;
    long? _selectOnLoad;
    RecordCursor? _cursor;
    int _version;
    readonly List<ColumnFilter> _columnFilters = [];
    // Every record is checked at first (_all); _flip holds the exceptions: checked = _all != _flip.Contains(id).
    // lock _flip: read while pages load on worker threads.
    bool _all = true;
    readonly HashSet<long> _flip = [];
    bool On(long id) => _all != _flip.Contains(id);

    public ArtifactInfo Artifact { get; }
    /// <summary>The artifact's source files on the device: the first in the header, all of them in its tooltip.</summary>
    public string SourceLine => EvidenceOrigin.Sources(Artifact) is { Count: > 0 } s ? s[0] + (s.Count > 1 ? " " + Core.Loc.T("(+{0} more)", s.Count - 1) : "") : "";
    public string SourcesTip => EvidenceOrigin.Join(EvidenceOrigin.Sources(Artifact), 40);
    public bool HasConversation => Artifact.Conversation is not null;
    public bool CanTranslate => MacroCategories.Written(Artifact);
    public bool CanSummarize => MacroCategories.Summarizable([Artifact]);
    public bool HasGeo => GeoExtractor.GeoPairs(Artifact).Count > 0;

    [ObservableProperty] private VirtualRows<GridRow>? rows;
    [ObservableProperty] private IReadOnlyList<ColumnInfo> columns = [];
    [ObservableProperty] private string filter = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CountText), nameof(EmptyText))] private long total;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CheckedText), nameof(HasChecked))] private int checkedCount;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasColumnFilters))] private int columnFilterCount;
    [ObservableProperty] private GridRow? selectedRow;
    [ObservableProperty] private int selectedTab;
    [ObservableProperty] private ConversationViewModel? conversation;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EmptyText))] private bool loading;
    string? _sortColumn;
    bool _desc;

    public string CountText => Total == 0 ? Core.Loc.T("No records") : Core.Loc.T("{0:N0} records", Total);
    public string EmptyText => Loading || Total > 0 ? "" : Filter != "" || HasColumnFilters ? Core.Loc.T("No records match the filters") : Core.Loc.T("No records");
    public string CheckedText => _all && _flip.Count == 0 ? Core.Loc.T("All checked") : Core.Loc.T("{0:N0} checked", CheckedCount);
    public bool HasChecked => CheckedCount > 0;
    public bool HasColumnFilters => ColumnFilterCount > 0;

    public ArtifactViewModel(MainViewModel main, CaseSession s, ArtifactInfo artifact, string? filter = null, long? selectRowId = null,
        ColumnFilter? columnFilter = null)
    {
        _main = main;
        _s = s;
        Artifact = artifact;
        _selectOnLoad = selectRowId;
        if (columnFilter is not null) { _columnFilters.Add(columnFilter); ColumnFilterCount = 1; }
        this.filter = filter ?? "";
        Translation = new TranslationView(s, artifact);
        HasRecovered = ConversationBuilder.RecoveredReader(artifact.Columns) is not null;
        _chats = ConversationBuilder.MessagesOf(s.Manifest.Artifacts, artifact);
        _main.ModuleChanged += OnModuleChanged; // a module run (vault unlock) → reload so the decrypted overlay shows
        _ = LoadAsync();
        _ = Translation.LoadAsync();
        _ = ReachAsync();
        Address = new AddressView(s, artifact);
        _ = Address.LoadAsync();
        AddressCommand.Saved += OnAddressesSaved; // "Get address" from any view: the column shows the new addresses
    }

    public TranslationView Translation { get; }
    /// <summary>The addresses derived for the table's records: a column when there are any.</summary>
    public AddressView Address { get; }
    void OnAddressesSaved() => _ = Address.LoadAsync();
    /// <summary>The table marks recovered (deleted) records: the grid shows a column for the mark.</summary>
    public bool HasRecovered { get; }

    // A chat list (WeChat Conversations…) beside its app's messages: a row opens its chat and shows the chat's picture.
    readonly ArtifactInfo? _chats;
    Task<ConversationSet>? _chatSet;
    public bool CanOpenChat => _chats is not null;

    Task<ConversationSet> ChatSet() => _chatSet ??= Task.Run(() => { using var con = _s.OpenDb(); return ConversationBuilder.Build(con, _s, _chats!, 50000); });

    /// <summary>The chat whose ID is one of the row's values.</summary>
    static ConversationItem? ChatOf(ConversationSet set, GridRow r)
    {
        var values = r.Cells.Select(c => c.Trim()).Where(v => v != "").ToHashSet(StringComparer.Ordinal);
        return set.Conversations.FirstOrDefault(c => values.Contains(c.Key));
    }

    [RelayCommand(CanExecute = nameof(CanOpenChat))]
    async Task OpenChat()
    {
        if (SelectedRow is not { IsPlaceholder: false } r) { _main.Status = Core.Loc.T("Select a chat first."); return; }
        try
        {
            var set = await ChatSet();
            if (ChatOf(set, r) is { } c) _main.OpenChat(new ChatViewModel(_main, _s, _chats!, c, set.Columns, set.Truncated));
            else _main.Status = Core.Loc.T("No chat of {0} has an ID in this row.", _chats!.Name);
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { _main.Status = Core.Loc.T("Could not read {0}: {1}", _chats!.Name, e.Message); }
    }

    async Task ShowChatPictureAsync(GridRow r, int shown)
    {
        MediaRef? pic;
        try
        {
            if (ChatOf(await ChatSet(), r) is not { } c) return;
            pic = await Task.Run(() => { using var con = _s.OpenDb(); return new ContactDirectory(con, _s, _chats!).Find(c.Key)?.Picture; });
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return; } // messages or contacts unreadable: no picture
        if (pic is null || _main.Details.Shown != shown) return; // the details moved on
        var at = _main.Details.Fields.TakeWhile(f => !(f.Header && f.Name == "AI")).Count();
        _main.Details.Fields.Insert(at, new Field(Core.Loc.T("Profile picture"), pic.Name));
        _main.Details.Media.Add(pic);
    }

    public void Refresh() => _ = LoadAsync();

    /// <summary>The derived addresses of the table's records for an export, all of them as the column shows them; null
    /// when none is saved.</summary>
    IReadOnlyDictionary<long, ExportAddress>? Addresses() => ExportAddress.For(_s, Artifact.TableName) is { Count: > 0 } a ? a : null;

    // A module changed this artifact's sidecar (vault unlock): reload to pull in the decrypted overlay.
    void OnModuleChanged(ArtifactInfo a) { if (a.TableName == Artifact.TableName) _ = LoadAsync(); }

    async Task LoadAsync()
    {
        var version = ++_version;
        Loading = true;
        try
        {
            var req = new PageRequest(Filter: Filter, SortColumn: _sortColumn, Descending: _desc, ColumnFilters: [.. _columnFilters]);
            if (CategoryFilter is { } cat)
            {
                var (filter, columnFilters, skip, cats) = (Filter, _columnFilters.ToList(), _s.SearchSkips(Artifact), _categories);
                req = req with { RowIds = await Task.Run(() =>
                {
                    using var con = _s.OpenDb();
                    return MediaOfRows(con, filter, columnFilters, skip).Where(x => cats.GetValueOrDefault(AiText.Key("media", x.M.RefId)) == cat)
                        .Select(x => x.Row).Distinct().ToList();
                }) };
            }
            else if (AiFilter != "")
            {
                var prefix = $"[{Artifact.TableName}#";
                List<long> Ids(AiReach need) => [.. _reach.Where(kv => (kv.Value & need) != 0 && kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(kv => long.TryParse(kv.Key[prefix.Length..^1], out var id) ? id : -1).Where(id => id >= 0)];
                req = AiFilter == AiNone ? req with { NotRowIds = Ids(AiReach.Single | AiReach.Group) }
                    : req with { RowIds = Ids(AiFilter == AiOne ? AiReach.Single : AiFilter == AiGroup ? AiReach.Group : AiReach.Single | AiReach.Group) };
            }
            var cursor = await Task.Run(() => RecordCursor.Open(_s, Artifact, req with { SkipColumns = _s.SearchSkips(Artifact) }));
            if (version != _version) { _ = Task.Run(cursor.Dispose); return; }
            var old = _cursor;
            _cursor = cursor;
            if (old is not null) _ = Task.Run(old.Dispose);
            if (!Columns.SequenceEqual(cursor.Columns)) Columns = cursor.Columns;
            Total = cursor.Count;
            Recount();
            var cols = cursor.Columns;
            Vault = VaultCatalog.ForInventory(Artifact.TableName) is not null ? await Task.Run(() => VaultOverlay.Load(_s)) : null;
            if (version != _version) return; // a newer load owns _cursor now
            ComputeVaultIndices(cols);
            Rows = new VirtualRows<GridRow>(cursor.Count, (start, n) => Read(cursor, cols, start, n), () => GridRow.Placeholder(cols.Count),
                e => { if (version == _version) _main.Status = Core.Loc.T("Could not read {0}: {1}", Artifact.Name, e.Message); }); // an older load's reads fail as its cursor closes: not said
            if (_selectOnLoad is { } id)
            {
                _selectOnLoad = null;
                var pos = await Task.Run(() => cursor.PositionOf(id));
                if (pos >= 0 && version == _version) SelectedRow = await Rows.GetAsync((int)pos);
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { _main.Status = $"{Artifact.Name}: {e.Message}"; }
        finally { if (version == _version) Loading = false; }
    }

    List<GridRow> Read(RecordCursor cursor, IReadOnlyList<ColumnInfo> cols, long start, int n)
    {
        var tags = _s.Tags.ForTable(Artifact.TableName);
        var recovered = ConversationBuilder.RecoveredReader(cols);
        var rows = cursor.Fetch(start, n);
        bool[] isChecked;
        lock (_flip) isChecked = rows.Select(r => On(r.RowId)).ToArray();
        return rows.Select((r, k) =>
        {
            var cells = r.Values.Select((v, i) => ValueFormatter.Display(v, cols[i])).ToArray();
            var raw = Vault is null ? r.Values : (object?[])r.Values.Clone(); // clone before the overlay mutates it
            MergeVault(cols, raw, cells);
            return new GridRow(r.RowId, cells, raw, tags.GetValueOrDefault(r.RowId)?.Tag, isChecked[k], OnCheck, recovered?.Invoke(r.Values) ?? "")
                { AiBusy = AiBusy.Has(AiDb, AiText.Key(Artifact.TableName, r.RowId)), AiMark = MarkOf(AiText.Key(Artifact.TableName, r.RowId)) };
        }).ToList();
    }

    // U7: the decrypted-vault overlay. Display-time only — the read-only LEAPP row is never changed on disk
    // (Directive 3: LEXIS data lives in the sidecar). Loaded once per LoadAsync off the UI thread.
    public VaultOverlay? Vault { get; private set; }
    int _encIdx = -1, _mediaIdx = -1, _statusIdx = -1, _detectedIdx = -1, _decFileIdx = -1;

    static int IndexOf(IReadOnlyList<ColumnInfo> cols, Func<ColumnInfo, bool> p)
    {
        for (int i = 0; i < cols.Count; i++) if (p(cols[i])) return i;
        return -1;
    }

    void ComputeVaultIndices(IReadOnlyList<ColumnInfo> cols)
    {
        _encIdx = -1;
        if (Vault is null) return;
        _encIdx = IndexOf(cols, c => c.Display.Contains("Encrypted", StringComparison.OrdinalIgnoreCase));
        _mediaIdx = IndexOf(cols, c => c.IsMedia);
        _statusIdx = IndexOf(cols, c => c.Display.Contains("Decryption Status", StringComparison.OrdinalIgnoreCase));
        _detectedIdx = IndexOf(cols, c => c.Display.Contains("Detected Type", StringComparison.OrdinalIgnoreCase));
        _decFileIdx = IndexOf(cols, c => c.Display.Contains("Decrypted File", StringComparison.OrdinalIgnoreCase));
    }

    // Rows whose encrypted source has a sidecar entry show the decrypted media in place: the thumbnail in the
    // media cell (synthetic "v-" ref), the flipped status, the detected type and the decrypted file name.
    void MergeVault(IReadOnlyList<ColumnInfo> cols, object?[] raw, string[] cells)
    {
        if (Vault is not { } ov || _encIdx < 0) return;
        if (ValueFormatter.Format(raw[_encIdx], cols[_encIdx]) is not { Length: > 0 } enc || ov.ForEnc(enc) is not { } it) return;
        if (_mediaIdx >= 0) { raw[_mediaIdx] = it.RefId; cells[_mediaIdx] = ""; } // thumbnail only; the file name is its own column
        if (_statusIdx >= 0) { raw[_statusIdx] = it.Status; cells[_statusIdx] = it.Status; }
        if (_detectedIdx >= 0) { raw[_detectedIdx] = it.Mime ?? ""; cells[_detectedIdx] = it.Mime ?? ""; }
        if (_decFileIdx >= 0 && it.File is { } f) { raw[_decFileIdx] = f; cells[_decFileIdx] = f; }
    }

    // What the AI has analysed, by key; read again when a job ends (AiReachChanged).
    volatile Dictionary<string, AiReach> _reach = [];
    volatile Dictionary<string, (ImageOrigin.Grade, ImageOrigin.Grade, bool)> _origins = [];
    string MarkOf(string key) => AiText.ReachLabel(_reach.GetValueOrDefault(key));
    (ImageOrigin.Grade, ImageOrigin.Grade, bool)? OriginOf(MediaRef m) => _origins.TryGetValue(AiText.Key("media", m.RefId), out var o) ? o : null;

    public void AiReachChanged() => _ = ReachAsync();

    async Task ReachAsync()
    {
        var list = Settings.Current.Ai.VisionCategories;
        try { (_reach, _categories, _origins) = await Task.Run(() => { var s = new AiStore(AiDb); return (s.Reach(), s.ImageCategories(list), s.ImageOrigins()); }); }
        catch (Microsoft.Data.Sqlite.SqliteException) { return; } // AI base unreadable: no marks
        foreach (var t in Tiles) t.SetOrigin(OriginOf(t.Media));
        AiCategories = [.. AiText.CategoryList(list)];
        if (AiFilter != "") { _ = LoadAsync(); if (CategoryFilter is not null && SelectedTab == 2) _ = LoadTilesAsync(); return; }
        foreach (var r in Rows?.Loaded ?? []) r.AiMark = MarkOf(AiText.Key(Artifact.TableName, r.RowId));
        foreach (var t in Tiles) t.AiMark = MarkOf(AiText.Key("media", t.Media.RefId));
    }

    public const string AiOne = "AI·1", AiGroup = "AI·G", AiAny = "any", AiNone = "none";
    /// <summary>The records shown by AI analysis: "" all, AI·1, AI·G, any, none.</summary>
    [ObservableProperty] private string aiFilter = "";
    public bool HasAiFilter => AiFilter != "";
    /// <summary>The category the AI gave an image, by media key (AI settings › Vision); AiFilter "cat:&lt;category&gt;" keeps
    /// the records with a picture of that category, and their tiles.</summary>
    volatile Dictionary<string, string> _categories = [];
    [ObservableProperty] private string[] aiCategories = [];
    const string CategoryPrefix = "cat:";
    string? CategoryFilter => AiFilter.StartsWith(CategoryPrefix, StringComparison.Ordinal) ? AiFilter[CategoryPrefix.Length..] : null;

    [RelayCommand]
    void SetAiCategory(string? name) => SetAiFilter(CategoryPrefix + name);

    [RelayCommand]
    void SetAiFilter(string? value)
    {
        AiFilter = value ?? "";
        OnPropertyChanged(nameof(HasAiFilter));
        ColumnFilterCount = _columnFilters.Count + (HasAiFilter ? 1 : 0);
        _ = LoadAsync();
        if (SelectedTab == 2) _ = LoadTilesAsync();
    }

    string? _aiDb;
    string AiDb => _aiDb ??= AiStore.For(_s).Path;

    public void AiBusyChanged(string db, IReadOnlySet<string> keys)
    {
        if (db != AiDb) return;
        foreach (var r in Rows?.Loaded ?? [])
            if (keys.Contains(AiText.Key(Artifact.TableName, r.RowId))) r.AiBusy = AiBusy.Has(db, AiText.Key(Artifact.TableName, r.RowId));
        foreach (var t in Tiles)
            if (keys.Contains(AiText.Key("media", t.Media.RefId))) t.AiBusy = AiBusy.Has(db, AiText.Key("media", t.Media.RefId));
    }

    void OnCheck(GridRow row)
    {
        lock (_flip) { if (row.IsChecked == _all) _flip.Remove(row.RowId); else _flip.Add(row.RowId); }
        Recount();
    }

    // ponytail: with all checked, exceptions outside the current filter still count against Total (an estimate until
    // an action resolves the exact ids).
    void Recount()
    {
        lock (_flip) CheckedCount = (int)Math.Max(0, _all ? Total - _flip.Count : _flip.Count);
        OnPropertyChanged(nameof(CheckedText));
    }

    /// <summary>The checked records of the current view (filters included), read from the database when all are checked.</summary>
    async Task<List<long>> CheckedIds()
    {
        bool all;
        HashSet<long> flip;
        lock (_flip) (all, flip) = (_all, [.. _flip]);
        if (!all) return [.. flip];
        if (_cursor is not { } c) return [];
        return await Task.Run(() => c.RowIds().Where(id => !flip.Contains(id)).ToList());
    }

    /// <summary>The records in view when the AI filter narrows them, which no text or column filter says; null without it.</summary>
    async Task<List<long>?> AiRows() => AiFilter != "" && _cursor is { } c ? await Task.Run(c.RowIds) : null;

    partial void OnSelectedRowChanged(GridRow? value)
    {
        if (value is not { IsPlaceholder: false }) return;
        _main.Details.ShowRecord(_s, Artifact, Columns, value.RowId, value.Raw);
        if (_chats is not null) _ = ShowChatPictureAsync(value, _main.Details.Shown);
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1 && Conversation is null && HasConversation) Conversation = new ConversationViewModel(_main, _s, Artifact);
        if (value == 2) _ = LoadTilesAsync();
    }

    /// <summary>A table whose records carry pictures, videos or audio (not a chat, which has its own view) also shows as
    /// tiles; so does any table of the Media category, whose records name their files by path in the extraction. Not a
    /// list of contacts or accounts: their pictures are their profile pictures, shown on their rows in the table.</summary>
    public bool HasThumbnails => !HasConversation && MacroCategories.Of(Artifact) is var macro && macro != MacroCategories.Contacts && macro != MacroCategories.Accounts
        && !Artifact.Name.Contains("contact", StringComparison.OrdinalIgnoreCase)
        && (Artifact.Columns.Any(c => c.IsMedia) || macro == MacroCategories.Media);
    readonly Dictionary<string, System.Windows.Media.ImageSource?> _cellThumbs = [];
    readonly Stack<(string Key, object Raw)> _thumbsAsked = new();
    readonly HashSet<string> _thumbsWaiting = [];
    List<object>? _thumbsRest;
    bool _decoding, _closed; // the background decoding runs; the table was closed (on the UI thread, as every use of these)
    // shortcut: past this many the rest of the table is not decoded ahead (about 30 KB each), only the rows scrolled to; raise if short
    const int ThumbsAhead = 5000;

    /// <summary>Changes as a thumbnail a row on screen waits for is decoded: the media cells read their pictures again.</summary>
    [ObservableProperty] private int thumbsVersion;

    /// <summary>The first picture (or a video's frame) a media cell refers to, small, for the table's media columns: decoded
    /// once per value, off the UI thread (Task 176). The rows on screen first, then every other row of the table while it is
    /// open, so scrolling finds them ready; closing the table stops it.</summary>
    public System.Windows.Media.ImageSource? CellThumb(object? raw)
    {
        if (raw?.ToString() is not { Length: > 0 } key) return null;
        if (_cellThumbs.TryGetValue(key, out var known)) return known;
        if (_thumbsWaiting.Add(key)) _thumbsAsked.Push((key, raw));
        if (!_decoding && !_closed) { _decoding = true; _ = DecodeThumbsAsync(); }
        return null;
    }

    async Task DecodeThumbsAsync()
    {
        try
        {
            for (var next = 0; !_closed;)
            {
                string key;
                object raw;
                if (_thumbsAsked.TryPop(out var asked)) (key, raw) = asked;
                else
                {
                    if (_cellThumbs.Count >= ThumbsAhead) break;
                    _thumbsRest ??= await Task.Run(MediaValues);
                    if (_closed || next >= _thumbsRest.Count) break;
                    raw = _thumbsRest[next++];
                    key = raw.ToString()!;
                }
                if (_cellThumbs.ContainsKey(key)) continue;
                var thumb = await Task.Run(() => DecodeThumb(key, raw));
                if (_closed) return;
                _cellThumbs[key] = thumb;
                if (_thumbsWaiting.Remove(key)) ThumbsVersion++;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException
                                      or Microsoft.Data.Sqlite.SqliteException)
        {
            _thumbsRest ??= []; // the table's values could not be read: only the rows scrolled to, asked again
            _thumbsWaiting.Clear();
            _thumbsAsked.Clear();
        }
        finally { _decoding = false; } // a row scrolled to later starts it again
    }

    /// <summary>The distinct values of the table's media columns, for the thumbnails decoded ahead.</summary>
    List<object> MediaValues()
    {
        using var con = _s.OpenDb();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<object>();
        foreach (var c in ArtifactQuery.ExistingColumns(con, Artifact).Where(c => c.IsMedia))
        {
            using var q = con.CreateCommand();
            q.CommandText = $"SELECT DISTINCT {ArtifactQuery.Q(c.Sql)} FROM {ArtifactQuery.Q(Artifact.TableName)} WHERE {ArtifactQuery.Q(c.Sql)} IS NOT NULL LIMIT {ThumbsAhead}";
            using var r = q.ExecuteReader();
            while (all.Count < ThumbsAhead && r.Read())
                if (r.GetValue(0) is var v && v.ToString() is { Length: > 0 } k && seen.Add(k)) all.Add(v);
        }
        return all;
    }

    System.Windows.Media.ImageSource? DecodeThumb(string key, object raw)
    {
        System.Windows.Media.ImageSource? thumb = null;
        try
        {
            if (key.StartsWith(VaultStore.RefPrefix, StringComparison.Ordinal)) // a decrypted-vault ref: resolve over the sidecar, never the LEAPP media
            {
                if (Vault?.Resolve(key) is { } vm && (vm.IsImage || vm.Kind == "video"))
                    thumb = vm.IsImage ? GalleryViewModel.Thumb(_s, vm, 64) : GalleryViewModel.VideoThumb(_s, vm, 64);
            }
            else
            {
                using var con = _s.OpenDb();
                if (new MediaResolver(_s).Resolve(con, raw).FirstOrDefault(m => m.IsImage || m.Kind == "video") is { } m)
                    thumb = m.IsImage ? GalleryViewModel.Thumb(_s, m, 64) : GalleryViewModel.VideoThumb(_s, m, 64);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
                                      or Microsoft.Data.Sqlite.SqliteException) { }
        return thumb;
    }

    const int MaxTiles = 500; // ponytail: no paging (the wrap panel does not virtualize); page like the gallery if 500 is short
    public System.Collections.ObjectModel.ObservableCollection<GalleryItem> Tiles { get; } = [];
    [ObservableProperty] private string tilesText = "";
    [ObservableProperty] private GalleryItem? selectedTile;
    int _tiles; // a newer load stops the thumbnails of the tiles it replaced

    /// <summary>The media of the records in view (filters included), one tile per file, checked as their record is.</summary>
    async Task LoadTilesAsync()
    {
        var v = ++_tiles;
        var (filter, columnFilters, skip) = (Filter, _columnFilters.ToList(), _s.SearchSkips(Artifact));
        TilesText = Core.Loc.T("Reading the media…");
        var (cat, cats) = (CategoryFilter, _categories);
        var found = await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            return MediaOfRows(con, filter, columnFilters, skip)
                .Where(x => cat is null || cats.GetValueOrDefault(AiText.Key("media", x.M.RefId)) == cat).Take(MaxTiles).ToList();
        });
        if (v != _tiles) return;
        Tiles.Clear();
        var tags = _s.Tags.ForTable(Artifact.TableName);
        lock (_flip)
            foreach (var (row, m) in found)
            {
                var tile = new GalleryItem(m, [], On(row), OnTileCheck) { RowId = row, Tag = tags.GetValueOrDefault(row)?.Tag,
                                                                          AiBusy = AiBusy.Has(AiDb, AiText.Key("media", m.RefId)), AiMark = MarkOf(AiText.Key("media", m.RefId)) };
                tile.SetOrigin(OriginOf(m));
                Tiles.Add(tile);
            }
        TilesText = found.Count == 0 ? Core.Loc.T("No pictures, videos or audio in the records in view")
            : Core.Loc.T("{0:N0} files of the records in view", found.Count) + (found.Count >= MaxTiles ? " " + Core.Loc.T("(the first {0:N0}: filter the table to see others)", MaxTiles) : "");
        _ = GalleryViewModel.LoadThumbnailsAsync(_s, Tiles.ToList(), () => v != _tiles);
    }

    /// <summary>The media of the records the filters keep, record by record; read as asked, so a caller stops when it has enough.</summary>
    IEnumerable<(long Row, MediaRef M)> MediaOfRows(Microsoft.Data.Sqlite.SqliteConnection con, string filter, List<ColumnFilter> columnFilters,
                                                    IReadOnlyCollection<string>? skip)
    {
        var cols = ArtifactQuery.ExistingColumns(con, Artifact);
        var media = Enumerable.Range(0, cols.Count).Where(i => cols[i].IsMedia).ToList();
        var resolver = new MediaResolver(_s);
        var x = _s.Extraction;
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ArtifactQuery.All(con, Artifact, filter, columnFilters: columnFilters, skip: skip))
        {
            var any = false;
            foreach (var i in media)
                foreach (var m in resolver.Resolve(con, row.Values[i])) { any = true; yield return (row.RowId, m); }
            // none in the report: the files the record names by path, found in the extraction (read when shown, never copied for a tile)
            if (any || x is null) continue;
            var texts = row.Values.OfType<string>().Where(t => ExtractionFiles.MediaExtensions.Contains(Path.GetExtension(t.Trim()))).ToList();
            foreach (var rel in texts.Select(t => x.Find(t, texts)).OfType<string>().Where(named.Add))
                yield return (row.RowId, x.ToMedia(rel));
        }
    }

    void OnTileCheck(GalleryItem t) => Check([t.RowId], t.IsChecked);

    partial void OnSelectedTileChanged(GalleryItem? value)
    {
        if (value is not null) _main.Details.ShowRecord(_s, Artifact, value.RowId);
    }

    [RelayCommand]
    void ApplyFilter() => _ = LoadAsync();

    [RelayCommand]
    void ClearFilter()
    {
        Filter = "";
        ApplyFilter();
    }

    /// <summary>Header click: ascending, then descending on the same column.</summary>
    [RelayCommand]
    void Sort(string sqlColumn) => SortBy(sqlColumn, _sortColumn == sqlColumn && !_desc);

    public void SortBy(string sqlColumn, bool descending)
    {
        (_sortColumn, _desc) = (sqlColumn, descending);
        _ = LoadAsync();
    }

    public ColumnFilter? FilterOf(string sqlColumn) => _columnFilters.FirstOrDefault(f => f.Sql == sqlColumn);

    /// <summary>Sets (or with null clears) the condition on one column.</summary>
    public void SetColumnFilter(string sqlColumn, ColumnFilter? f)
    {
        _columnFilters.RemoveAll(x => x.Sql == sqlColumn);
        if (f is not null) _columnFilters.Add(f);
        ColumnFilterCount = _columnFilters.Count + (HasAiFilter ? 1 : 0);
        _ = LoadAsync();
    }

    [RelayCommand]
    void ClearColumnFilters()
    {
        _columnFilters.Clear();
        AiFilter = "";
        OnPropertyChanged(nameof(HasAiFilter));
        ColumnFilterCount = 0;
        _ = LoadAsync();
    }

    /// <summary>Checks or unchecks records by id (the boxes of rows in memory follow).</summary>
    public void Check(IEnumerable<long> rowIds, bool on)
    {
        lock (_flip)
        {
            foreach (var id in rowIds) if (on == _all) _flip.Remove(id); else _flip.Add(id);
            foreach (var r in Rows?.Loaded ?? []) r.IsChecked = On(r.RowId);
        }
        SyncTiles();
        Recount();
    }

    void SetAll(bool on)
    {
        lock (_flip)
        {
            _all = on;
            _flip.Clear();
            foreach (var r in Rows?.Loaded ?? []) r.IsChecked = on;
        }
        SyncTiles();
        Recount();
    }

    /// <summary>Every tile of a record shows the record's box.</summary>
    void SyncTiles()
    {
        bool[] on;
        lock (_flip) on = Tiles.Select(t => On(t.RowId)).ToArray();
        for (var i = 0; i < on.Length; i++) Tiles[i].IsChecked = on[i]; // unchanged values raise nothing: no loop back
    }

    [RelayCommand] void CheckAll() => SetAll(true);
    [RelayCommand] void ClearChecks() => SetAll(false);

    [RelayCommand]
    async Task ExportChecked()
    {
        var ids = await CheckedIds();
        if (ids.Count > 0) await ExportRows(ids, $"{ids.Count} checked records");
        else _main.Status = Core.Loc.T("Nothing checked");
    }

    public void UpdateTag(IReadOnlyCollection<long> rowIds, string? tag)
    {
        foreach (var row in Rows?.Loaded.Where(r => rowIds.Contains(r.RowId)) ?? []) row.Tag = tag;
        foreach (var t in Tiles.Where(t => rowIds.Contains(t.RowId))) t.Tag = tag;
    }

    [RelayCommand]
    void ShowOnMap() => _main.NavigateToMap(Artifact);

    /// <summary>AI over the checked records, or else every record in view (filters included).</summary>
    [RelayCommand]
    async Task Ai() { if (await Scope() is { } sc) _main.OpenAi(_s, sc); }

    /// <summary>The checked records translated in place (Original / Translated / Both), without the AI window.</summary>
    [RelayCommand]
    async Task Translate() { if (await Scope() is { } sc) await _main.TranslateQuietly(_s, sc, Translation); }

    [RelayCommand]
    async Task Summarize() { if (await Scope() is { } sc) _ = _main.OpenAi(_s, sc)?.SummarizeCommand.ExecuteAsync(null); }

    /// <summary>The checked records in view: with all checked, the view itself (filters included); null, said in the
    /// status bar, when none is checked.</summary>
    async Task<AiScope?> Scope()
    {
        bool whole;
        lock (_flip) whole = _all && _flip.Count == 0;
        if (whole)
            return new AiScope($"the records of {Artifact.Name}" + (Describe() is { } f ? $" ({f})" : ""),
                [new AiSelection(Artifact, await AiRows(), Filter, [.. _columnFilters])], []);
        var ids = await CheckedIds();
        if (ids.Count == 0) { _main.Status = Core.Loc.T("Nothing checked: check the records first"); return null; }
        return new AiScope($"{ids.Count:N0} checked records of {Artifact.Name}", [new AiSelection(Artifact, ids)], []);
    }

    /// <summary>The filters in force, as written in exported reports.</summary>
    string? Describe()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(Filter)) parts.Add($"\"{Filter.Trim()}\"");
        var cols = Columns;
        parts.AddRange(_columnFilters.Select(f => $"{cols.FirstOrDefault(c => c.Sql == f.Sql)?.Display ?? f.Sql} {f.Op} {f.Value}{(f.Value2 is null ? "" : "–" + f.Value2)}".TrimEnd()));
        if (AiFilter != "") parts.Add(CategoryFilter is { } cat ? $"AI category {cat}" : $"AI filter {AiFilter}");
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    [RelayCommand]
    async Task ExportCsv()
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv|JSON (*.json)|*.json", FileName = HtmlReportExporter.SafeName(Artifact.Name) + ".csv" };
        if (dlg.ShowDialog() != true) return;
        await Export(dlg.FileName, (sec, _) => WriteData(dlg.FileName, sec));
    }

    [RelayCommand]
    async Task ExportHtml()
    {
        var dlg = new SaveFileDialog { Filter = Core.Loc.T("HTML report") + " (*.html)|*.html", FileName = HtmlReportExporter.SafeName(Artifact.Name) + ".html" };
        if (dlg.ShowDialog() != true) return;
        await Export(dlg.FileName, (sec, tr) => HtmlReportExporter.Write(dlg.FileName, _s, [sec], Artifact.Name, tr));
    }

    static void WriteData(string path, ExportSection sec)
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) JsonExporter.Write(path, [sec]);
        else CsvExporter.Write(path, sec);
    }

    /// <summary>Asks whether the translations go into a report when <paramref name="count"/> of its records have one:
    /// null when none has.</summary>
    internal static bool? IncludeTranslations(long count) => count == 0 ? null :
        System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, Core.Loc.T("{0:N0} records have a translation. Include the translations in the report?", count),
                        Core.Loc.T("Translations"), System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.Yes;

    async Task Export(string path, Action<ExportSection, bool?> write)
    {
        var (filter, columnFilters, described) = (Filter, _columnFilters.ToList(), Describe());
        var skip = _s.SearchSkips(Artifact);
        var aiRows = await AiRows(); // the export holds what the grid shows, the AI filter included
        var (tr, count) = await Task.Run(() =>
        {
            var tr = ExportTranslation.For(_s, Artifact.TableName);
            if (tr.Count == 0) return (tr, 0L);
            using var con = _s.OpenDb();
            List<long> translated = aiRows is null ? [.. tr.Keys] : [.. aiRows.Where(tr.ContainsKey)];
            return (tr, ArtifactQuery.Query(con, Artifact, new PageRequest(0, 1, filter, RowIds: translated, ColumnFilters: columnFilters, SkipColumns: skip)).Total);
        });
        var include = IncludeTranslations(count);
        await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            var cols = ArtifactQuery.ExistingColumns(con, Artifact);
            write(new ExportSection(Artifact.Name, cols, ArtifactQuery.All(con, Artifact, filter, aiRows, columnFilters, skip),
                _s.Tags.ForTable(Artifact.TableName), Artifact, described, include == true ? tr : null, Addresses()), include);
        });
        _main.Status = Core.Loc.T("Exported {0}", path);
        ExportLog.Add($"{Artifact.Name} ({Path.GetExtension(path).TrimStart('.').ToUpperInvariant()})", path, described ?? "every record in view", _s);
    }

    /// <summary>Exports the given records as an HTML report or CSV (a chat report for conversations).</summary>
    public async Task ExportRows(IReadOnlyList<long> ids, string selection)
    {
        if (HasConversation)
        {
            var chats = await Task.Run(() =>
            {
                using var con = _s.OpenDb();
                return ConversationBuilder.Build(con, _s, Artifact, ids.Count, ids).Conversations;
            });
            if (await ConversationViewModel.ExportChats(_s, chats, selection) is { } status) _main.Status = status;
            return;
        }
        var dlg = new SaveFileDialog { Filter = Core.Loc.T("HTML report") + " (*.html)|*.html|CSV (*.csv)|*.csv|JSON (*.json)|*.json", FileName = HtmlReportExporter.SafeName(Artifact.Name) + " - selection" };
        if (dlg.ShowDialog() != true) return;
        var tr = await Task.Run(() => ExportTranslation.For(_s, Artifact.TableName));
        var include = IncludeTranslations(ids.Count(tr.ContainsKey));
        await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            var sec = new ExportSection(Artifact.Name, ArtifactQuery.ExistingColumns(con, Artifact),
                ArtifactQuery.All(con, Artifact, rowIds: ids), _s.Tags.ForTable(Artifact.TableName), Artifact, selection, include == true ? tr : null, Addresses());
            if (!Path.GetExtension(dlg.FileName).Equals(".html", StringComparison.OrdinalIgnoreCase)) WriteData(dlg.FileName, sec);
            else HtmlReportExporter.Write(dlg.FileName, _s, [sec], Artifact.Name, include);
        });
        _main.Status = Core.Loc.T("Exported {0} records to {1}", ids.Count, dlg.FileName);
        ExportLog.Add($"{Artifact.Name} ({Path.GetExtension(dlg.FileName).TrimStart('.').ToUpperInvariant()})", dlg.FileName, selection, _s);
    }

    public void Dispose()
    {
        _version++;
        _closed = true; // the thumbnails still to decode are not
        _main.ModuleChanged -= OnModuleChanged;
        AddressCommand.Saved -= OnAddressesSaved;
        _cursor?.Dispose(); // now, so closing the case can delete a zip case's temp folder
        _cursor = null;
    }
}
