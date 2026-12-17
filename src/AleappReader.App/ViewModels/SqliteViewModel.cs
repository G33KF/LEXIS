using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace AleappReader.App.ViewModels;

/// <summary>A grid row of the SQLite reader: display text, raw values for the cell inspector, the carved record if any.</summary>
public sealed record SqlRow(string[] Cells, object?[] Raw, CarvedRecord? Carved = null);

/// <summary>
/// A SQLite file of the evidence, read from a temporary copy: tables, views and indexes with row counts and schema, a
/// table paged with the artifact filter syntax and sort, the read with or without the write-ahead log and what the log
/// changes, typed SELECT/WITH/PRAGMA, the records carved from free space, older page versions and the journal, a cell
/// decoded (timestamps, hex, plist or blind protobuf, image), CSV of what is shown.
/// </summary>
public sealed partial class SqliteViewModel : ObservableObject, IDisposable
{
    const int PageSize = 500;
    readonly SqliteFile _f;
    ArtifactInfo? _table;
    int _offset;
    long _total;
    string? _sort;
    bool _desc;
    CarveResult? _carved;

    public string Title => _f.Name;
    public string Origin { get; }
    public string FileInfo => Core.Loc.T("Read from a temporary copy: the evidence file is not opened.") + " " + Core.Loc.T("Write-ahead log: {0}.", _f.HasWal ? Core.Loc.T("present") : Core.Loc.T("none")) + " " +
                              Core.Loc.T("Rollback journal: {0}.", _f.Journal is null ? Core.Loc.T("none") : Core.Loc.T("present, read only by the carver (never rolled back)"));
    public bool HasWal => _f.HasWal;

    [ObservableProperty] private IReadOnlyList<SqliteObject> objects = [];
    [ObservableProperty] private SqliteObject? selected;
    [ObservableProperty] private bool applyWal = true;
    [ObservableProperty] private string walText = "";
    [ObservableProperty] private string schema = "";
    [ObservableProperty] private IReadOnlyList<string> columns = [];
    [ObservableProperty] private IReadOnlyList<SqlRow> rows = [];
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string sql = "";
    [ObservableProperty] private string notes = "";
    [ObservableProperty] private string cell = "";
    [ObservableProperty] private ImageSource? cellImage;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))] private bool paged;
    [ObservableProperty] private bool busy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSavedQueries))] private IReadOnlyList<SavedQuery> savedQueries = [];
    public bool HasSavedQueries => SavedQueries.Count > 0;
    [ObservableProperty] private SavedQuery? selectedQuery;
    /// <summary>Where the examiner's own saved queries are read from, shown in the list's tooltip.</summary>
    public static string UserQueriesFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AleappReader", "sqlite_queries.json");

    public SqliteViewModel(SqliteFile f, string origin)
    {
        _f = f;
        Origin = origin;
        Load();
    }

    void Load()
    {
        var name = Selected?.Name;
        try
        {
            Objects = _f.Objects(ApplyWal);
            SavedQueries = SqliteQueryLibrary.For(SqliteQueryLibrary.Load(UserQueriesFile, out var problem), Objects.Where(o => o.Type == "table").Select(o => o.Name));
            if (problem != "") Status = problem;
            WalText = !_f.HasWal ? "" : _f.WalDifference() is { Count: > 0 } d
                ? Core.Loc.T("The write-ahead log changes") + ": " + string.Join(", ", d.Select(x => Core.Loc.T("{0} ({1} rows in the main file alone, {2} with the log)", x.Table, N(x.MainOnly), N(x.WithWal))))
                : Core.Loc.T("The write-ahead log changes no table's row count (rows can still differ: carve to see older versions).");
            Selected = Objects.FirstOrDefault(o => o.Name == name) ?? Objects.FirstOrDefault(o => o.Type == "table");
        }
        catch (SqliteException e) { Status = Core.Loc.T("Cannot read the database: {0}", e.Message); }
    }

    static string N(long? n) => n is { } v ? v.ToString("N0", CultureInfo.CurrentCulture) : Core.Loc.T("no table");

    partial void OnApplyWalChanged(bool value) => Load();

    partial void OnSelectedQueryChanged(SavedQuery? value)
    {
        if (value is null) return;
        Sql = value.Sql;
        RunSql();
    }

    partial void OnSelectedChanged(SqliteObject? value)
    {
        Schema = value?.Sql ?? "";
        (_offset, _sort, _desc, Filter) = (0, null, false, "");
        if (value is null) return;
        if (value.Type == "table" && value.HasRowId) ShowTable();
        else if (value.Type is "table" or "view")
        {
            Sql = $"SELECT * FROM {ArtifactQuery.Q(value.Name)}";
            RunSql();
        }
        else { (Columns, Rows, Paged) = ([], [], false); Status = Core.Loc.T("{0} on {1}: see its schema", value.Type, value.Table); }
    }

    [RelayCommand]
    void ShowTable()
    {
        if (Selected is not { Type: "table", HasRowId: true } t) return;
        try
        {
            using var con = _f.Connect(ApplyWal);
            _table = _f.AsArtifact(con, t.Name);
            var p = ArtifactQuery.Query(con, _table, new PageRequest(_offset, PageSize, Filter.Trim() is { Length: > 0 } q ? q : null, _sort, _desc));
            _total = p.Total;
            Columns = ["rowid", .. p.Columns.Select(c => c.Display)];
            Rows = p.Rows.Select(r => new SqlRow([r.RowId.ToString(CultureInfo.InvariantCulture), .. r.Values.Select(Text)], [r.RowId, .. r.Values])).ToList();
            Paged = true;
            Status = _total == 0 ? Core.Loc.T("No rows") : Filter.Trim() == "" ? Core.Loc.T("Rows {0:N0}–{1:N0} of {2:N0}", _offset + 1, _offset + Rows.Count, _total) : Core.Loc.T("Rows {0:N0}–{1:N0} of {2:N0} matching the filter", _offset + 1, _offset + Rows.Count, _total);
        }
        catch (SqliteException e) { Status = e.Message; }
    }

    bool CanNext => Paged && _offset + PageSize < _total;
    bool CanPrevious => Paged && _offset > 0;
    [RelayCommand(CanExecute = nameof(CanNext))] void Next() { _offset += PageSize; ShowTable(); PreviousCommand.NotifyCanExecuteChanged(); NextCommand.NotifyCanExecuteChanged(); }
    [RelayCommand(CanExecute = nameof(CanPrevious))] void Previous() { _offset = Math.Max(0, _offset - PageSize); ShowTable(); PreviousCommand.NotifyCanExecuteChanged(); NextCommand.NotifyCanExecuteChanged(); }

    /// <summary>Sorts the shown table by a column (0 is the rowid); a second click on it reverses the order.</summary>
    public void SortBy(int column)
    {
        if (!Paged || _table is null) return;
        var sql = column == 0 ? null : _table.Columns[column - 1].Sql;
        _desc = sql == _sort && !_desc;
        (_sort, _offset) = (sql, 0);
        ShowTable();
    }

    [RelayCommand]
    void RunSql()
    {
        Paged = false;
        try
        {
            var r = _f.Run(Sql, ApplyWal);
            Columns = r.Columns;
            Rows = r.Rows.Select(v => new SqlRow(v.Select(Text).ToArray(), v)).ToList();
            Status = Core.Loc.T("{0:N0} rows", Rows.Count) + (r.Cut ? " " + Core.Loc.T("(the first ones only)") : "");
        }
        catch (Exception e) when (e is SqliteException or InvalidOperationException) { (Columns, Rows, Status) = ([], [], e.Message); }
    }

    /// <summary>Records recovered by carving: of the selected table, or of every table.</summary>
    [RelayCommand]
    async Task Carve(string? scope)
    {
        Busy = true;
        Status = Core.Loc.T("Carving free space, older page versions and the journal…");
        try { _carved ??= await Task.Run(() => _f.Carve()); }
        catch (Exception e) when (e is IOException or SqliteException) { Status = Core.Loc.T("Carving failed: {0}", e.Message); return; }
        finally { Busy = false; }
        Paged = false;
        var one = scope != "all" && Selected is { Type: "table" } t ? t.Name : null;
        var recs = _carved.Records.Where(r => one is null || r.Table == one).ToList();
        string[] head = ["Kind", "Confidence", "Origin", "Page", "Offset", "rowid"];
        if (one is not null)
        {
            Columns = [.. head, .. recs.FirstOrDefault()?.Columns ?? []];
            Rows = recs.Select(r => new SqlRow([.. Meta(r), .. r.Values.Select(Text)], [r.Kind, r.Confidence, r.Origin, r.Page, r.Offset, r.RowId, .. r.Values], r)).ToList();
        }
        else
        {
            Columns = ["Table", .. head, "Values"];
            Rows = recs.Select(r => (r, values: string.Join("; ", r.Columns.Zip(r.Values, (c, v) => $"{c}={Text(v)}"))))
                .Select(x => new SqlRow([x.r.Table, .. Meta(x.r), x.values], [x.r.Table, x.r.Kind, x.r.Confidence, x.r.Origin, x.r.Page, x.r.Offset, x.r.RowId, x.values], x.r)).ToList();
        }
        var kinds = string.Join(", ", recs.GroupBy(r => r.Kind).Select(g => $"{g.Count():N0} {g.Key}"));
        Status = (one is null ? Core.Loc.T("{0:N0} records recovered from every table", recs.Count) : Core.Loc.T("{0:N0} records recovered of {1}", recs.Count, one)) + (kinds == "" ? "" : ": " + kinds) + ". " + Core.Loc.T("Live rows are never repeated.");
        Notes = string.Join("\n", _carved.Notes);
    }

    static string[] Meta(CarvedRecord r) =>
        [r.Kind, r.Confidence, r.Origin, r.Page.ToString(CultureInfo.InvariantCulture), r.Offset.ToString(CultureInfo.InvariantCulture), r.RowId?.ToString(CultureInfo.InvariantCulture) ?? ""];

    static string Text(object? v) => v switch
    {
        null => "",
        byte[] b => $"<{b.Length} bytes>",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>The selected row, every column as shown, then its selected cell decoded: text, the epochs a number reads as,
    /// a BLOB as binary plist, image and hex.</summary>
    public void Inspect(SqlRow? row, int column)
    {
        CellImage = null;
        if (row is null || column < 0 || column >= row.Raw.Length) { Cell = ""; return; }
        var v = row.Raw[column];
        var name = column < Columns.Count ? Columns[column] : "";
        switch (v)
        {
            case null: Cell = $"{name}: NULL"; break;
            case byte[] b:
                var type = RawFiles.Sniff(b);
                var parts = new List<string> { Core.Loc.T("{0}: {1:N0} bytes", name, b.Length) + (type == "" ? "" : ", " + type) };
                if (PlistTree.Blob(b) is { } tree) parts.Add(PlistTree.ToText(tree));
                if (type.EndsWith("image", StringComparison.Ordinal)) CellImage = Image(b);
                parts.Add(RawFiles.HexDump(b.AsSpan(0, Math.Min(b.Length, 64 << 10)), 0));
                Cell = string.Join("\n\n", parts);
                break;
            default:
                var s = Text(v);
                Cell = $"{name}: {s}" + (ValueFormatter.TimestampCandidates(s) is { } t ? "\n\n" + t : "");
                break;
        }
        var all = Columns.Take(row.Cells.Length).Select((c, i) => $"{c}: {row.Cells[i]}");
        Cell = string.Join("\n", all) + "\n\n── " + Core.Loc.T("Selected cell") + " ──\n" + Cell;
    }

    // a blob that declares a huge picture is decoded at most 2048 wide, never in full
    internal static ImageSource? Image(byte[] b) => GalleryViewModel.Thumb(new MemoryStream(b), 2048);

    /// <summary>CSV of what the grid shows: a table's every row matching the filter, a query's or carve's rows.</summary>
    [RelayCommand]
    void ExportCsv()
    {
        var dlg = new SaveFileDialog { Title = Core.Loc.T("Export CSV"), Filter = "CSV (*.csv)|*.csv", FileName = $"{Path.GetFileNameWithoutExtension(_f.Name)}-{Selected?.Name ?? "query"}.csv" };
        if (dlg.ShowDialog() != true) return;
        using var w = new StreamWriter(dlg.FileName, false, new System.Text.UTF8Encoding(true));
        w.WriteLine($"# {Origin} · {(ApplyWal ? "write-ahead log applied" : "main file alone")} · exported {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC by LEXIS");
        w.WriteLine(string.Join(",", Columns.Select(CsvExporter.Cell)));
        if (Paged && _table is not null)
        {
            using var con = _f.Connect(ApplyWal);
            foreach (var r in ArtifactQuery.All(con, _table, Filter.Trim() is { Length: > 0 } q ? q : null))
                w.WriteLine(string.Join(",", new[] { r.RowId.ToString(CultureInfo.InvariantCulture) }.Concat(r.Values.Select(Text)).Select(CsvExporter.Cell)));
        }
        else foreach (var r in Rows) w.WriteLine(string.Join(",", r.Cells.Select(CsvExporter.Cell)));
        Status = Core.Loc.T("Exported to {0}", dlg.FileName);
        ExportLog.Add($"SQLite {_f.Name}: {Selected?.Name ?? "query"} (CSV)", dlg.FileName);
    }

    public void Dispose() => _f.Dispose();
}
