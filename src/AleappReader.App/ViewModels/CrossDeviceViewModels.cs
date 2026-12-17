using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>A position of a device in a co-presence: its record, time and place.</summary>
public sealed record PointEnd(Device Device, ArtifactInfo? Artifact, GeoPoint Point)
{
    public string Label => Device.Label;
    public string Color => Device.Color;
    public string Time => Point.Time;
    public string Source => Point.Artifact;
    public string Position => FormattableString.Invariant($"{Point.Lat:0.000000}, {Point.Lon:0.000000}");
    /// <summary>The derived address saved for the position ("Get address"); else empty.</summary>
    public string Address { get; init; } = "";
}

/// <summary>A co-presence: devices whose positions are close in space and time, with every position of the group.</summary>
public sealed record CoPresenceGroupRow(CoPresenceGroup Group, IReadOnlyList<PointEnd> Points, string Devices)
{
    public int Number => Group.Number;
    public int Positions => Points.Count;
    public long FromEpoch => Group.From;
    public string From => Time(Group.From);
    public string To => Time(Group.To);
    public string Span => Group.To - Group.From is var s && s >= 3600 ? $"{s / 3600} h {s % 3600 / 60} min" : s >= 60 ? $"{s / 60} min {s % 60} s" : $"{s} s";
    public string Distance => Group.MaxMeters < 1000 ? $"{Group.MaxMeters:N0} m" : $"{Group.MaxMeters / 1000:N2} km";
    public string Centre => FormattableString.Invariant($"{Group.Lat:0.000000}, {Group.Lon:0.000000}");
    /// <summary>The derived address saved for the centre ("Get address"); else empty.</summary>
    public string Address { get; init; } = "";

    static string Time(long epoch) => ValueFormatter.FormatTime(DateTimeOffset.FromUnixTimeSeconds(epoch));

}

/// <summary>
/// Positions of two or more devices close in space (within a radius) and in time (within a window), both set by the
/// examiner, joined into groups: devices near each other at the same time make one group of all of them. The devices and
/// the position artifacts used can be chosen. It shows where the records of the devices are near each other; it does
/// not say the devices, or the people using them, met: each position has its own source and accuracy.
/// </summary>
public partial class CoPresenceViewModel : ObservableObject
{
    readonly MainViewModel _main;
    readonly IReadOnlyList<Device> _devices;
    List<IReadOnlyList<GeoPoint>>? _points;
    CancellationTokenSource _cts = new();
    bool _ran, _bulk;
    double _radiusRun;

    public ObservableCollection<CoPresenceGroupRow> Rows { get; } = [];
    public IReadOnlyList<DeviceChoice> DeviceChoices { get; }
    /// <summary>The artifacts with dated positions, each used or not, with their number of positions.</summary>
    public ObservableCollection<ActivityChoice> Sources { get; } = [];
    public System.ComponentModel.ICollectionView SourcesView { get; }
    public IReadOnlyList<int> MinChoices { get; }
    [ObservableProperty] private int minDevices = 2;
    [ObservableProperty] private string sourceFilter = "";
    [ObservableProperty] private double radius = 100;
    [ObservableProperty] private double minutes = 10;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand))] private bool running;
    [ObservableProperty] private string info = Core.Loc.T("Set the radius and the time window, then Run. Only positions with a time are compared.");
    [ObservableProperty] private CoPresenceGroupRow? selected;
    [ObservableProperty] private PointEnd? selectedPoint;
    /// <summary>A co-presence or one of its positions has a derived address: both grids show the column.</summary>
    [ObservableProperty] private bool hasAddresses;

    public string SourcesText => Sources.Count == 0 ? Core.Loc.T("All sources") : Sources.Count(s => s.IsChecked) is var n && n == Sources.Count ? Core.Loc.T("All sources") : Core.Loc.T("{0} of {1} sources", n, Sources.Count);

    public CoPresenceViewModel(MainViewModel main, IReadOnlyList<Device> devices)
    {
        _main = main;
        _devices = [.. devices];
        DeviceChoices = [.. _devices.Select(d => new DeviceChoice(d, Rerun))];
        MinChoices = [.. Enumerable.Range(2, Math.Max(1, _devices.Count - 1))];
        SourcesView = System.Windows.Data.CollectionViewSource.GetDefaultView(Sources);
        SourcesView.Filter = o => SourceFilter == "" || ((ActivityChoice)o).Name.Contains(SourceFilter, StringComparison.OrdinalIgnoreCase);
        _ = LoadAsync();
    }

    /// <summary>Reads the positions of every device once, and lists the artifacts they come from.</summary>
    async Task LoadAsync()
    {
        _points ??= await Task.Run(() => Positions(_devices));
        if (Sources.Count > 0) return;
        foreach (var g in _points.SelectMany(p => p).Where(p => p.Epoch is not null).GroupBy(p => p.Artifact).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            Sources.Add(new ActivityChoice(g.Key, g.Count(), SourceToggled));
        OnPropertyChanged(nameof(SourcesText));
    }

    bool CanRun() => !Running;

    [RelayCommand(CanExecute = nameof(CanRun))]
    async Task Run()
    {
        if (Radius <= 0 || Minutes < 0) { Info = Core.Loc.T("The radius must be above 0 and the window 0 or more."); return; }
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        var (r, w, min, ct) = (Radius, TimeSpan.FromMinutes(Minutes), MinDevices, _cts.Token);
        Running = true;
        Rows.Clear();
        try
        {
            Info = Core.Loc.T("Reading the positions of every device…");
            await LoadAsync();
            var used = Sources.Where(s => s.IsChecked).Select(s => s.Name).ToHashSet();
            var perDevice = _points!.Select((pts, d) => DeviceChoices[d].IsChecked ? (IReadOnlyList<GeoPoint>)[.. pts.Where(p => used.Contains(p.Artifact))] : []).ToList();
            var ((hits, truncated), groups, rows) = await Task.Run(() =>
            {
                var h = CrossDevice.CoPresences(perDevice, r, w, ct: ct);
                var gs = CrossDevice.Groups(h.Hits, min);
                return (h, gs, gs.Select(g => new CoPresenceGroupRow(g, [.. g.Points.Select(End)], string.Join(" + ", g.Devices.Select(d => _devices[d].Label)))
                    { Address = AddressAt(g.Lat, g.Lon) }).ToList());
            }, ct);
            foreach (var row in rows) Rows.Add(row);
            HasAddresses = rows.Any(x => x.Address != "" || x.Points.Any(p => p.Address != ""));
            (_ran, _radiusRun) = (true, r);
            var timed = perDevice.Sum(p => p.Count(x => x.Epoch is not null));
            Info = Core.Loc.T("{0:N0} co-presences of {1} devices within {2:N0} m and {3:N0} min", groups.Count, min == 2 ? Core.Loc.T("two or more") : Core.Loc.T("{0} or more", min), r, Minutes) + ", " +
                   Core.Loc.T("from {0:N0} pairs of positions out of {1:N0} dated positions", hits.Count, timed) +
                   (truncated ? " — " + Core.Loc.T("only the first {0:N0} pairs are used: narrow the radius or the window", hits.Count) : "") +
                   ". " + Core.Loc.T("Close records are not a meeting: check each position's source and accuracy.");
        }
        catch (OperationCanceledException) { Info = Core.Loc.T("Cancelled."); }
        finally { Running = false; }
    }

    PointEnd End(DevicePoint p) => new(_devices[p.Device], _devices[p.Device].Session.Manifest.Artifacts.FirstOrDefault(a => a.TableName == p.Point.TableName), p.Point)
        { Address = AddressAt(p.Point.Lat, p.Point.Lon) };

    /// <summary>The derived address saved for a position of the analysis, in the base of its first device, where "Get
    /// address" keeps it; "" when none.</summary>
    // ponytail: one read of the address base per position; a read of many keys at once in GeoStore if large co-presences lag
    string AddressAt(double lat, double lon) => ExportAddress.At(_devices[0].Session, lat, lon) is { } a ? AddressView.Line(a) : "";

    /// <summary>The co-presences listed with the addresses saved since ("Get address"): one whose addresses changed takes its
    /// place again, still selected with its position if they were; a run meanwhile lists its own.</summary>
    public async Task ReaddressAsync()
    {
        var rows = Rows.ToList();
        if (rows.Count == 0) return;
        var changed = await Task.Run(() => rows.Select(r => (Old: r, New: r with
            {
                Address = AddressAt(r.Group.Lat, r.Group.Lon),
                Points = [.. r.Points.Select(p => p with { Address = AddressAt(p.Point.Lat, p.Point.Lon) })],
            })).Where(x => x.New.Address != x.Old.Address || !x.New.Points.Select(p => p.Address).SequenceEqual(x.Old.Points.Select(p => p.Address))).ToList());
        foreach (var (old, row) in changed)
            if (Rows.IndexOf(old) is var i and >= 0)
            {
                var selected = ReferenceEquals(Selected, old);
                var point = selected && SelectedPoint is { } sp ? old.Points.ToList().IndexOf(sp) : -1;
                Rows[i] = row;
                if (selected) Selected = row;
                if (point >= 0) SelectedPoint = row.Points[point];
            }
        HasAddresses = Rows.Any(x => x.Address != "" || x.Points.Any(p => p.Address != ""));
    }

    /// <summary>Every position of every device, one list per device.</summary>
    internal static List<IReadOnlyList<GeoPoint>> Positions(IReadOnlyList<Device> devices) => [.. devices.Select(d =>
    {
        using var con = d.Session.OpenDb();
        return (IReadOnlyList<GeoPoint>)GeoExtractor.GeoArtifacts(d.Session.Manifest).SelectMany(a =>
        {
            try { return GeoExtractor.Extract(con, a); }
            catch (Microsoft.Data.Sqlite.SqliteException) { return (IReadOnlyList<GeoPoint>)[]; }
        }).ToList();
    })];

    /// <summary>A device, a source or the minimum changed: the analysis runs again once it has run.</summary>
    void Rerun()
    {
        if (_ran && !_bulk) _ = Run();
    }

    void SourceToggled()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(SourcesText));
        Rerun();
    }

    /// <summary>Checks or clears every source the picker lists (all of them when its search is empty).</summary>
    [RelayCommand]
    void CheckSources(string? on)
    {
        _bulk = true;
        foreach (ActivityChoice x in SourcesView) x.IsChecked = on == "True";
        _bulk = false;
        SourceToggled();
    }

    partial void OnMinDevicesChanged(int value) => Rerun();
    partial void OnSourceFilterChanged(string value) => SourcesView.Refresh();

    [RelayCommand]
    void Cancel() => _cts.Cancel();

    /// <summary>Every co-presence on the map of the devices, each a numbered circle listed in a window of its own; the map
    /// opens on the one selected.</summary>
    [RelayCommand]
    void ShowOnMap()
    {
        if (Rows.Count == 0) { Info = Core.Loc.T("Run first: the map shows the co-presences found."); return; }
        _main.ShowCoPresenceMap(_devices, [.. Rows.Select(r => r.Group)], _radiusRun, Selected?.Points[0].Point);
    }

    partial void OnSelectedChanged(CoPresenceGroupRow? value)
    {
        if (value is null) return;
        _main.Details.ShowFields(Core.Loc.T("Co-presence {0}", value.Number), $"{value.Devices} · {value.From} → {value.To}",
            [new(Core.Loc.T("Devices"), value.Devices), new(Core.Loc.T("From"), value.From), new(Core.Loc.T("To"), value.To), new(Core.Loc.T("Positions"), value.Positions.ToString("N0")),
             new(Core.Loc.T("Largest distance between close positions"), value.Distance), new(Core.Loc.T("Centre"), value.Centre),
             .. value.Points.Select(p => new KeyValuePair<string, string>($"{p.Label} · {p.Time}", Core.Loc.T("{0} · {1}, record #{2}", p.Position, p.Source, p.Point.RowId))),
             new(Core.Loc.T("Note"), Core.Loc.T("Records near each other. It does not show that the devices or their users met."))]);
    }

    partial void OnSelectedPointChanged(PointEnd? value)
    {
        if (value?.Artifact is { } a) _main.Details.ShowRecord(value.Device.Session, a, value.Point.RowId);
    }

    [RelayCommand]
    void Open(PointEnd? e)
    {
        if ((e ?? SelectedPoint)?.Artifact is { } a) _main.NavigateTo(a, null, (e ?? SelectedPoint)!.Point.RowId);
    }
}

public sealed record ContactSourceRow(string Device, string Color, ContactSource Source)
{
    public string Artifact => Source.Artifact.Name;
}

public sealed record CommonContactRow(CommonContact Contact, IReadOnlyList<ContactSourceRow> Sources)
{
    public string Key => Contact.Key;
    public string Kind => Contact.Kind;
    public int Devices => Contact.Devices;
    public string Names => string.Join(" / ", Contact.Sources.Select(s => s.Name).Where(n => n != "").Distinct(StringComparer.OrdinalIgnoreCase));
    public string On => string.Join(", ", Sources.Select(s => s.Device).Distinct());
}

/// <summary>Identifiers found on more than one device (phone numbers, e-mail addresses, WhatsApp JIDs/LIDs/groups, app
/// account IDs and usernames), with every record each was found in. Phone numbers are compared with or without their
/// country code. The devices, the artifacts the identifiers come from, their type and a text filter narrow the list.</summary>
public partial class CommonContactsViewModel : ObservableObject
{
    static readonly string AllKinds = Core.Loc.T("All types");
    readonly MainViewModel _main;
    readonly IReadOnlyList<Device> _devices;
    IReadOnlyList<CommonContact> _all = [];

    public ObservableCollection<CommonContactRow> Rows { get; } = [];
    public IReadOnlyList<DeviceChoice> DeviceChoices { get; }
    /// <summary>The artifacts the identifiers were found in, each used or not, with the number of records.</summary>
    public ObservableCollection<ActivityChoice> Sources { get; } = [];
    public System.ComponentModel.ICollectionView SourcesView { get; }
    public ObservableCollection<string> Kinds { get; } = [AllKinds];
    [ObservableProperty] private string kind = AllKinds;
    [ObservableProperty] private string filter = "";
    [ObservableProperty] private string sourceFilter = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunCommand))] private bool running;
    [ObservableProperty] private string info = Core.Loc.T("Run compares the contacts, calls, messages and app accounts of every device.");
    [ObservableProperty] private CommonContactRow? selected;
    [ObservableProperty] private ContactSourceRow? selectedSource;

    public string SourcesText => Sources.Count == 0 ? Core.Loc.T("All sources") : Sources.Count(s => s.IsChecked) is var n && n == Sources.Count ? Core.Loc.T("All sources") : Core.Loc.T("{0} of {1} sources", n, Sources.Count);

    /// <summary>The investigation case file the comparison is kept in, null for the reports opened by themselves.</summary>
    readonly string? _caseFile;

    public CommonContactsViewModel(MainViewModel main, IReadOnlyList<Device> devices, OpenCase? @case = null)
    {
        _main = main;
        _devices = [.. devices];
        _caseFile = @case is { IsDefault: false } c ? c.File : null;
        DeviceChoices = [.. _devices.Select(d => new DeviceChoice(d, Apply))];
        SourcesView = System.Windows.Data.CollectionViewSource.GetDefaultView(Sources);
        SourcesView.Filter = o => SourceFilter == "" || ((ActivityChoice)o).Name.Contains(SourceFilter, StringComparison.OrdinalIgnoreCase);
        _ = Compare(again: false);   // the comparison runs by itself on opening; a set of devices compared before is shown at once
    }

    /// <summary>The comparisons made in this LEXIS run, per set of open reports: reopening the window does not compare again.</summary>
    // ponytail: in memory, the last 4 sets of devices; an investigation case also keeps its last one on disk (CommonContactStore)
    static readonly List<(CaseSession[] Sessions, IReadOnlyList<CommonContact> All)> Done = [];

    /// <summary>Drops the comparisons of closed reports at once: kept, they would keep each report alive with all its caches.</summary>
    public static void Forget() => Done.RemoveAll(d => d.Sessions.Any(x => x.Closing.IsCancellationRequested));

    /// <summary>The comparison the case keeps for these reports, null when there is none or it cannot be read (then it is made again).</summary>
    static IReadOnlyList<CommonContact>? Kept(string caseFile, IReadOnlyList<CaseSession> sessions)
    {
        try { return CommonContactStore.Load(caseFile, sessions); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    bool CanRun() => !Running;

    /// <summary>Compares again (the reports may have changed since).</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    Task Run() => Compare(again: true);

    async Task Compare(bool again)
    {
        Running = true;
        Rows.Clear();
        Info = Core.Loc.T("Comparing the contacts, calls, messages and app accounts of every device…");
        try
        {
            var sessions = _devices.Select(d => d.Session).ToArray();
            Forget();
            var done = again ? null : Done.FirstOrDefault(d => d.Sessions.SequenceEqual(sessions)).All;
            if (done is null && !again && _caseFile is { } kept) done = await Task.Run(() => Kept(kept, sessions));
            if (done is not null) _all = done;
            else
            {
                _all = await Task.Run(() => CrossDevice.CommonContacts(sessions));
                if (_caseFile is { } file)
                    try { await Task.Run(() => CommonContactStore.Save(file, sessions, _all)); }
                    catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidDataException)
                    { _main.Status = Core.Loc.T("The comparison is not kept in the investigation case: {0}", e.Message); }
            }
            Done.RemoveAll(d => d.Sessions.SequenceEqual(sessions));
            if (!sessions.Any(x => x.Closing.IsCancellationRequested)) // a report closed while this one ran is not kept alive
            {
                Done.Add((sessions, _all));
                if (Done.Count > 4) Done.RemoveAt(0);
            }
            _bulk = true;
            Sources.Clear();
            foreach (var g in _all.SelectMany(c => c.Sources).GroupBy(s => s.Artifact.Name).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                Sources.Add(new ActivityChoice(g.Key, g.Count(), SourceToggled));
            Kinds.Clear();
            foreach (var k in (string[])[AllKinds, .. _all.Select(c => c.Kind).Distinct().Order()]) Kinds.Add(k);
            Kind = AllKinds;
            _bulk = false;
            OnPropertyChanged(nameof(SourcesText));
            Apply();
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { Info = Core.Loc.T("Cannot compare: {0}", e.Message); }
        finally { Running = false; }
    }

    /// <summary>The identifiers still on more than one device once the unchecked devices and sources, the type and the
    /// text filter are applied; each keeps only the records that pass.</summary>
    void Apply()
    {
        if (_bulk) return;
        Rows.Clear();
        var devs = Enumerable.Range(0, _devices.Count).Where(i => DeviceChoices[i].IsChecked).ToHashSet();
        var arts = Sources.Where(s => s.IsChecked).Select(s => s.Name).ToHashSet();
        var text = Filter.Trim();
        bool Has(string v) => v.Contains(text, StringComparison.OrdinalIgnoreCase);
        var shown = new List<CommonContact>();
        foreach (var c in _all)
        {
            if (Kind != AllKinds && c.Kind != Kind) continue;
            var kept = c with { Sources = [.. c.Sources.Where(s => devs.Contains(s.Device) && arts.Contains(s.Artifact.Name))] };
            if (kept.Devices < 2) continue;
            if (text != "" && !Has(kept.Key) && !Has(kept.Kind) && !kept.Sources.Any(s => Has(s.Value) || Has(s.Name) || Has(s.Artifact.Name))) continue;
            shown.Add(kept);
            Rows.Add(new CommonContactRow(kept, kept.Sources.Select(s => new ContactSourceRow(_devices[s.Device].Label, _devices[s.Device].Color, s)).ToList()));
        }
        Info = _all.Count == 0 ? Core.Loc.T("No identifier is on more than one device.")
            : Core.Loc.T("{0:N0} of {1:N0} identifiers on more than one device", shown.Count, _all.Count) +
              (shown.Count == 0 ? "" : ": " + string.Join(", ", shown.GroupBy(c => c.Kind).Select(g => $"{g.Count():N0} {g.Key}"))) +
              ". " + Core.Loc.T("Phone numbers with a country code match only when every digit is equal; a number without one joins the only international number it ends with, otherwise it stays apart; WhatsApp JIDs count as their number; app IDs and usernames are compared only within the same app.");
    }

    bool _bulk;
    void SourceToggled()
    {
        if (_bulk) return;
        OnPropertyChanged(nameof(SourcesText));
        Apply();
    }

    /// <summary>Checks or clears every source the picker lists (all of them when its search is empty).</summary>
    [RelayCommand]
    void CheckSources(string? on)
    {
        _bulk = true;
        foreach (ActivityChoice x in SourcesView) x.IsChecked = on == "True";
        _bulk = false;
        SourceToggled();
    }

    partial void OnKindChanged(string value) => Apply();
    partial void OnFilterChanged(string value) => Apply();
    partial void OnSourceFilterChanged(string value) => SourcesView.Refresh();

    partial void OnSelectedSourceChanged(ContactSourceRow? value)
    {
        if (value is not null && _main.SessionOf(value.Source.Artifact) is { } s) _main.Details.ShowRecord(s, value.Source.Artifact, value.Source.RowId);
    }

    [RelayCommand]
    void Open(ContactSourceRow? row)
    {
        if ((row ?? SelectedSource) is { } r) _main.NavigateTo(r.Source.Artifact, null, r.Source.RowId);
    }
}

/// <summary>A row under a zone: a visit of a device, or a period of devices there together (Label empty: one device).
/// Near: visits that only came within the tolerance, From..To the gap in which none was recorded there (no duration).</summary>
public sealed record ZoneLine(string Label, string Color, long From, long To, int Positions, bool Together = false, bool Near = false)
{
    public string What => Near ? Core.Loc.T("Near in time ({0:N0} s apart)", To - From) : Together ? Core.Loc.T("Together") : Core.Loc.T("Visit");
    public string Start => ZoneRow.Time(From);
    public string End => ZoneRow.Time(To);
    public long Seconds => Near ? 0 : To - From;
    public string Duration => Near ? "" : TimeSpan.FromSeconds(Seconds) is var t && t.TotalDays >= 1 ? t.ToString(@"d\.hh\:mm\:ss") : t.ToString(@"hh\:mm\:ss");
    public string PositionsText => Together ? "" : Positions.ToString("N0");
    /// <summary>The words a search looks in.</summary>
    public string Text => $"{Label} {What} {Start} {End}";
}

/// <summary>A zone of interest on the map: its visits, one line each, and the periods in which more than one device was
/// recorded there. Records near each other in a zone are not proof the devices or their users met.</summary>
public sealed record ZoneRow(Zone Zone, string Summary, IReadOnlyList<ZoneLine> Lines)
{
    public string Title => Core.Loc.T("Zone {0}", Zone.Number);
    public string Position => FormattableString.Invariant($"{Zone.Lat:0.000000}, {Zone.Lon:0.000000}");
    public long First => Zone.Visits.Min(v => v.From);
    public long Last => Zone.Visits.Max(v => v.To);
    public string FirstSeen => Time(First);
    public string LastSeen => Time(Last);
    public int Visits => Zone.Visits.Count;
    public int Positions => Zone.Positions;
    public int Together => Zone.Overlaps.Count(o => !o.Near);
    /// <summary>The devices recorded in the zone, on the joint map; else empty.</summary>
    public string Devices { get; init; } = "";
    /// <summary>The derived address saved for the zone's centre ("Get address"); else empty.</summary>
    public string Address { get; init; } = "";

    internal static string Time(long epoch) => ValueFormatter.ShowTime(DateTimeOffset.FromUnixTimeSeconds(epoch));

    public static ZoneRow Of(Zone z, IReadOnlyList<Device> devices)
    {
        var joint = devices.Count > 1;
        // the periods together first, then every visit; in time order within each
        var lines = new List<ZoneLine>();
        foreach (var o in z.Overlaps.OrderBy(o => o.From))
            lines.Add(new ZoneLine(string.Join(" + ", o.Devices.Select(d => devices[d].Label)), "#444", o.From, o.To, 0, true, o.Near));
        foreach (var v in z.Visits.OrderBy(v => v.From))
            lines.Add(new ZoneLine(joint ? devices[v.Device].Label : "", joint ? devices[v.Device].Color : "Transparent", v.From, v.To, v.Positions));
        var summary = Core.Loc.T("First {0} · last {1}", Time(z.Visits.Min(v => v.From)), Time(z.Visits.Max(v => v.To))) + "\n" +
                      (z.Visits.Count == 1 ? Core.Loc.T("{0:N0} visit", z.Visits.Count) : Core.Loc.T("{0:N0} visits", z.Visits.Count)) + " · " + Core.Loc.T("{0:N0} positions", z.Positions) +
                      (joint ? $" · {string.Join(", ", z.Devices.Select(d => devices[d].Label))}" : "") +
                      (z.Overlaps.Count(o => !o.Near) is var n and > 0 ? " · " + Core.Loc.T("together {0:N0}×", n) : "");
        return new ZoneRow(z, summary, lines) { Devices = joint ? string.Join(", ", z.Devices.Select(d => devices[d].Label)) : "" };
    }
}
