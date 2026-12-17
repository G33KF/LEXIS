using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>One layer of the map: an artifact's positions, on one device; <see cref="Color"/> is the device's colour
/// on the joint map (null: the page picks one per source).</summary>
public partial class MapSource(ArtifactInfo artifact, int count, CaseSession session, string device = "", string? color = null) : ObservableObject
{
    public ArtifactInfo Artifact { get; } = artifact;
    public int Count { get; } = count;
    public CaseSession Session { get; } = session;
    public string Title => Device == "" ? Artifact.Name : $"{Device} · {Artifact.Name}";
    public string Device { get; } = device;
    public string? Color { get; } = color;
    public string Swatch => Color ?? "Transparent";
    [ObservableProperty] private bool isVisible = true;
}

/// <summary>A position listed for a spot on the map.</summary>
public sealed record SpotRow(int Src, long RowId, string When, string Source, string Label);

/// <summary>Every coordinate pair found in the case, grouped by source artifact (and by device on the joint map). The
/// view renders it with Leaflet.</summary>
public partial class MapViewModel : ObservableObject
{
    readonly MainViewModel _main;
    readonly List<(GeoPoint P, int Src)> _points = [];
    readonly HashSet<(int, string)> _media = [];
    readonly List<int> _deviceOf = []; // per source, its device
    List<Device> _deviceList = [];
    bool _joint;
    int _devices;

    public ObservableCollection<MapSource> Sources { get; } = [];
    /// <summary>A background the map can draw: an offline map by id, OpenStreetMap online, or none.</summary>
    public sealed record BackgroundChoice(string Id, string Name)
    {
        public override string ToString() => Name; // what a screen reader says for the item
    }

    public List<BackgroundChoice> Backgrounds { get; private set; } = Choices();

    static List<BackgroundChoice> Choices() =>
        [.. Settings.Current.OfflineMaps.Select(m => new BackgroundChoice(m.Id, m.Name)),
         new(OfflineMaps.Online, Core.Loc.T("OpenStreetMap (online)")), new(OfflineMaps.None, Core.Loc.T("None"))];

    /// <summary>One background at a time; the choice is saved for every map. Unset, with no offline map, the list shows no
    /// choice and none is drawn: None is then a choice like the others, saved, and the map stops asking.</summary>
    public string? Background
    {
        get => OfflineMaps.Chosen(Settings.Current.MapBackground, Settings.Current.OfflineMaps);
        set
        {
            if (value is null || value == Background) return; // the list being replaced clears the selection: not a choice
            Settings.Current.MapBackground = value;
            Settings.Current.Save();
            OnPropertyChanged();
            PointsChanged?.Invoke();
        }
    }

    /// <summary>The list again, after the offline maps window added or deleted a map.</summary>
    public void RefreshBackgrounds()
    {
        // The choice is selected in the old list first: the new list keeps a selection it has an equal of (records), while a
        // ComboBox whose selected item is gone from its new list stays blank. Then once more, for a map only the new list has.
        OnPropertyChanged(nameof(Background));
        Backgrounds = Choices();
        OnPropertyChanged(nameof(Backgrounds));
        OnPropertyChanged(nameof(Background));
        PointsChanged?.Invoke();
    }

    (string Json, string? Missing) Drawn() => OfflineMaps.Background(Background, Settings.Current.OfflineMaps, Core.Loc.Language);

    /// <summary>What the page draws as background (render's second argument).</summary>
    public string BackgroundJson() => Drawn().Json;

    /// <summary>The box of the points shown, with a margin: the area offered for a download.</summary>
    public double[]? PointsArea() => OfflineMapSetup.PointsArea(OnMap().Select(x => (x.P.Lat, x.P.Lon)));

    /// <summary>With an offline map as background, the positions shown that no offline map holds; none with another background.</summary>
    public List<(double Lat, double Lon)> Uncovered() =>
        Settings.Current.OfflineMaps.Any(m => m.Id == Background)
            ? OfflineMaps.Uncovered(Settings.Current.OfflineMaps, OnMap().Select(x => (x.P.Lat, x.P.Lon))) : [];
    [ObservableProperty] private string info = Core.Loc.T("Loading locations…");
    /// <summary>The state of the road data built for the journeys of the reports on the map (JourneyRoads.Status); "" when none.</summary>
    [ObservableProperty] private string roadsInfo = "";

    // Find, not For: a device closed while this map still shows it is not added again
    public void RefreshRoads() =>
        RoadsInfo = string.Join(" · ", Sources.Select(x => x.Session).Distinct().Select(s => JourneyRoads.Find(s)?.Status).OfType<string>().Distinct());
    public string Title { get; }

    /// <summary>The period shown (calendar days in the display zone): positions without a time are left out while one is set.</summary>
    [ObservableProperty] private DateTime? from;
    [ObservableProperty] private DateTime? to;
    /// <summary>Joins the positions in time order, per device, into a numbered route of stops.</summary>
    [ObservableProperty] private bool route;
    partial void OnFromChanged(DateTime? value) => Changed();
    partial void OnToChanged(DateTime? value) => Changed();
    partial void OnRouteChanged(bool value) => PointsChanged?.Invoke();
    /// <summary>Draws the routes recorded in one record (the dashed lines between its positions); off at first, they hide the map.</summary>
    [ObservableProperty] private bool journeys;
    partial void OnJourneysChanged(bool value) => PointsChanged?.Invoke();
    /// <summary>Draws the activities of the offline map (shops, businesses, places) from zoom 16; the choice is saved for every map.</summary>
    [ObservableProperty] private bool pois = Settings.Current.MapPois;
    partial void OnPoisChanged(bool value)
    {
        Settings.Current.MapPois = value;
        Settings.Current.Save();
    }

    /// <summary>A choice of the accuracy filter: points whose stated accuracy is up to <see cref="Max"/> metres.</summary>
    public sealed record AccuracyChoice(double Max, string Name)
    {
        public override string ToString() => Name; // what a screen reader says for the item
    }

    public List<AccuracyChoice> AccuracyChoices { get; } =
        [new(double.PositiveInfinity, Core.Loc.T("All points")), .. new[] { 10, 50, 100, 500 }.Select(m => new AccuracyChoice(m, Core.Loc.T("Up to {0:N0} m", m))),
         .. new[] { 1, 5 }.Select(k => new AccuracyChoice(k * 1000, Core.Loc.T("Up to {0:N0} km", k)))];
    /// <summary>The points drawn: those whose stated accuracy is up to this many metres; those that state none follow <see cref="NoAccuracy"/>.</summary>
    [ObservableProperty] private double maxAccuracy = double.PositiveInfinity;
    [ObservableProperty] private bool noAccuracy = true;
    partial void OnMaxAccuracyChanged(double value) => PointsChanged?.Invoke();
    partial void OnNoAccuracyChanged(bool value) => PointsChanged?.Invoke();
    bool Precise(GeoPoint p) => p.Accuracy is { } m ? m <= MaxAccuracy : NoAccuracy;
    /// <summary>The positions drawn: those shown that pass the accuracy filter (zones are still found on all those shown).</summary>
    List<(GeoPoint P, int Src)> OnMap() => [.. Shown().Where(x => Precise(x.P))];

    /// <summary>The points shown changed: the page re-renders, and the zones are found again on them.</summary>
    void Changed()
    {
        PointsChanged?.Invoke();
        if (ShowZones) _ = FindZonesAsync();
    }

    // ---- zones of interest: the dated positions shown, in circles of the radius set, drawn on the map ----

    const int MaxZones = 1000;
    CancellationTokenSource _zoneCts = new();
    IReadOnlyList<Zone> _zones = [];
    double _zoneRadius;
    bool _readdressing; // zone rows replaced with their new addresses: a selection set meanwhile does not centre the map
    public double ZoneRadius => _zoneRadius;

    /// <summary>Draws the zones of interest of the positions shown (sources ticked, period): circles of <see cref="Radius"/>
    /// metres, each with its visits and, across devices, the periods in which more than one device was there.</summary>
    [ObservableProperty] private bool showZones;
    [ObservableProperty] private double radius = 200;
    [ObservableProperty] private double gapMinutes = 60;
    [ObservableProperty] private double togetherMinutes = 10;
    [ObservableProperty] private bool onlyShared;
    [ObservableProperty] private string zonesInfo = "";
    [ObservableProperty] private ZoneRow? selectedZone;
    public ObservableCollection<ZoneRow> ZoneRows { get; } = [];
    /// <summary>A zone listed has a derived address: the zones window shows the column.</summary>
    [ObservableProperty] private bool zoneAddresses;

    /// <summary>Lists <paramref name="zones"/>, each with the derived address saved for its centre in the base of the
    /// map's first source, where "Get address" keeps it; false, listing nothing, when <paramref name="ct"/> was cancelled
    /// meanwhile.</summary>
    async Task<bool> ListZonesAsync(IReadOnlyList<Zone> zones, CancellationToken ct)
    {
        var session = Sources.FirstOrDefault()?.Session;
        // ponytail: one read of the address base per zone, off the UI thread; a read of many keys at once in GeoStore if a thousand zones lag
        var addresses = await Task.Run(() => zones.Select(z => AddressAt(session, z)).ToList());
        if (ct.IsCancellationRequested) return false; // the zones were hidden or found again meanwhile
        ZoneRows.Clear();
        foreach (var (z, a) in zones.Zip(addresses)) ZoneRows.Add(ZoneRow.Of(z, _deviceList) with { Address = a });
        ZoneAddresses = addresses.Any(a => a != "");
        return true;
    }

    static string AddressAt(CaseSession? s, Zone z) => s is not null && ExportAddress.At(s, z.Lat, z.Lon) is { } a ? AddressView.Line(a) : "";

    /// <summary>The zones listed with the addresses saved since: a zone whose address changed takes its place again, still
    /// selected if it was; zones listed anew meanwhile are left as they are.</summary>
    async Task ReaddressZonesAsync()
    {
        var session = Sources.FirstOrDefault()?.Session;
        var rows = ZoneRows.ToList();
        if (session is null || rows.Count == 0) return;
        var changed = await Task.Run(() => rows.Select(r => (Old: r, New: r with { Address = AddressAt(session, r.Zone) })).Where(x => x.New.Address != x.Old.Address).ToList());
        _readdressing = true; // the grid's selection moves with a row replaced, then is put back: neither moves the map
        try
        {
            foreach (var (old, row) in changed)
                if (ZoneRows.IndexOf(old) is var i and >= 0)
                {
                    var selected = ReferenceEquals(SelectedZone, old);
                    ZoneRows[i] = row;
                    if (selected) SelectedZone = row;
                }
        }
        finally { _readdressing = false; }
        ZoneAddresses = ZoneRows.Any(r => r.Address != "");
    }

    public bool Joint => _joint;
    /// <summary>Raised to centre the map on a zone.</summary>
    public event Action<Zone>? ZoneFocused;

    partial void OnShowZonesChanged(bool value) { if (value) _ = FindZonesAsync(); else { _zoneCts.Cancel(); _zones = []; ZoneRows.Clear(); ZonesInfo = ""; PointsChanged?.Invoke(); } }
    partial void OnOnlySharedChanged(bool value) { if (ShowZones) _ = FindZonesAsync(); }
    partial void OnSelectedZoneChanged(ZoneRow? value) { if (value is not null && !_readdressing) ZoneFocused?.Invoke(value.Zone); }

    [RelayCommand]
    Task FindZones() => ShowZones ? FindZonesAsync() : Task.CompletedTask;

    async Task FindZonesAsync()
    {
        if (IsCoPresence) return; // the co-presences are the zones, found by their own view
        if (Radius <= 0 || GapMinutes < 0 || TogetherMinutes < 0) { ZonesInfo = Core.Loc.T("The radius must be above 0, the times 0 or more."); return; }
        _zoneCts.Cancel();
        var cts = _zoneCts = new CancellationTokenSource();
        var (r, gap, tog) = (Radius, TimeSpan.FromMinutes(GapMinutes), TimeSpan.FromMinutes(TogetherMinutes));
        var perDevice = Enumerable.Range(0, Math.Max(1, _deviceList.Count)).Select(_ => new List<GeoPoint>()).ToList();
        foreach (var (p, src) in Shown()) if (p.Epoch is not null) perDevice[_deviceOf[src]].Add(p);
        ZonesInfo = Core.Loc.T("Finding the zones…");
        try
        {
            var zones = await Task.Run(() => Zones.Find([.. perDevice], r, gap, tog, ct: cts.Token), cts.Token);
            var shown = zones.Where(z => !OnlyShared || z.Devices.Count > 1).Take(MaxZones).ToList();
            if (!await ListZonesAsync(shown, cts.Token)) return;
            (_zones, _zoneRadius) = (shown, r);
            ZonesInfo = Core.Loc.T("{0:N0} zones of {1:N0} m from {2:N0} dated positions", zones.Count, r, zones.Sum(z => z.Positions)) +
                        (_joint ? "; " + Core.Loc.T("{0:N0} with devices there together", zones.Count(z => z.Overlaps.Any(o => !o.Near))) : "") +
                        (zones.Count > shown.Count ? "; " + Core.Loc.T("{0:N0} shown", shown.Count) : "") +
                        ". " + Core.Loc.T("Numbered by the positions in them, most first.") + " " + Core.Loc.T("Positions near each other are not proof that devices or their users met.");
            PointsChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>JSON for the page: [lat, lon, radius m, number, text, devices together].</summary>
    public string ZonesJson() => JsonSerializer.Serialize(_zones.Select(z => new object[] { z.Lat, z.Lon, _zoneRadius, z.Number,
        (IsCoPresence ? Core.Loc.T("Co-presence {0}", z.Number) : Core.Loc.T("Zone {0}", z.Number)) + "\n" + ZoneRow.Of(z, _deviceList).Summary, z.Overlaps.Any(o => !o.Near) }));

    [RelayCommand]
    void ClearPeriod() => (From, To) = (null, null);

    /// <summary>Raised when the visible point set changes; the view re-renders.</summary>
    public event Action? PointsChanged;

    /// <summary>Raised when only the markers' labels changed (the derived addresses); the view redraws them where it is.</summary>
    public event Action? LabelsChanged;

    /// <summary>The position the map opens on instead of fitting all points (e.g. a location shared in a chat).</summary>
    public GeoPoint? Focus { get; }

    public MapViewModel(MainViewModel main, CaseSession s, ArtifactInfo? only = null, GeoPoint? focus = null)
    {
        _main = main;
        Focus = focus;
        Title = Core.Loc.T("Locations");
        _ = LoadAsync([new Device(s, "", "")], only);
    }

    /// <summary>The joint map: one layer per device and artifact, each device in its colour.</summary>
    public MapViewModel(MainViewModel main, IReadOnlyList<Device> devices, GeoPoint? focus = null)
    {
        _main = main;
        Focus = focus;
        Title = Core.Loc.T("Joint Map");
        _ = LoadAsync([.. devices], null);
    }

    /// <summary>The co-presences on a map: only the positions in them, each co-presence a numbered circle listed as a zone.</summary>
    public MapViewModel(MainViewModel main, IReadOnlyList<Device> devices, IReadOnlyList<CoPresenceGroup> groups, double radius, GeoPoint? focus = null)
    {
        _main = main;
        Focus = focus;
        Title = Core.Loc.T("Co-Presence Map");
        IsCoPresence = true;
        var list = devices.ToList();
        Add(list, [.. groups.SelectMany(g => g.Points).GroupBy(p => (p.Device, p.Point.TableName))
            .Select(g => (D: list[g.Key.Device], A: list[g.Key.Device].Session.Manifest.Artifacts.FirstOrDefault(a => a.TableName == g.Key.TableName),
                          P: (IReadOnlyList<GeoPoint>)[.. g.Select(p => p.Point)]))
            .Where(x => x.A is not null).Select(x => (x.D, x.A!, x.P))]);
        (_zones, _zoneRadius) = ([.. groups.Select(g => g.ToZone())], radius);
        _ = ListZonesAsync(_zones, _zoneCts.Token); // the rows follow, with their addresses; ZoneRows is observed by the zones window
        ZonesInfo = Core.Loc.T("{0:N0} co-presences, circles of {1:N0} m.", _zones.Count, radius) + " " + Core.Loc.T("Positions near each other are not proof that devices or their users met.");
        ShowZones = true;
    }

    /// <summary>The map of the co-presences found by the Co-presence view.</summary>
    public bool IsCoPresence { get; }

    public string FocusJson() => Focus is { } f ? JsonSerializer.Serialize(new[] { f.Lat, f.Lon }) : "null";

    async Task LoadAsync(List<Device> devices, ArtifactInfo? only)
    {
        var groups = await Task.Run(() => devices.SelectMany(d =>
        {
            using var con = d.Session.OpenDb();
            return (only is not null ? [only] : GeoExtractor.GeoArtifacts(d.Session.Manifest).ToList()).Select(a =>
            {
                try { return (d, a, GeoExtractor.Extract(con, a)); }
                catch (Microsoft.Data.Sqlite.SqliteException) { return (d, a, (IReadOnlyList<GeoPoint>)[]); }
            }).ToList();
        }).ToList());
        Add(devices, groups);
    }

    /// <summary>Adds a layer per device and artifact with positions, and shows them.</summary>
    void Add(List<Device> devices, List<(Device, ArtifactInfo, IReadOnlyList<GeoPoint>)> groups)
    {
        var joint = devices.Count > 1;
        _deviceList = devices;
        foreach (var (d, a, pts) in groups.Where(g => g.Item3.Count > 0))
        {
            _deviceOf.Add(devices.IndexOf(d));
            var src = joint ? new MapSource(a, pts.Count, d.Session, d.Label, d.Color) : new MapSource(a, pts.Count, d.Session);
            src.PropertyChanged += (_, _) => Changed();
            _points.AddRange(pts.Select(p => (p, Sources.Count)));
            foreach (var p in pts) if (p.Media is { } m) _media.Add((Sources.Count, m));
            Sources.Add(src);
        }
        (_joint, _devices) = (joint, devices.Count);
        OnPropertyChanged(nameof(Joint));
        Changed();
        _ = LoadAddressesAsync();
        RefreshRoads();
    }

    // the derived address saved for each marker's record ("Get address"), by source and row, added to its label
    Dictionary<(int Src, long Row), ExportAddress> _addresses = [];
    int _addressesVersion;

    /// <summary>Reads the derived addresses of the markers' records, and redraws them where the map is when there are any,
    /// then those of the zones listed: when the map opens, comes back in front, and after each "Get address" run
    /// (<see cref="AddressCommand.RefreshProperty"/>). A read started earlier and ending later never replaces a newer one.</summary>
    internal async Task LoadAddressesAsync()
    {
        var version = ++_addressesVersion;
        var sources = Sources.ToList();
        var addresses = await Task.Run(() => sources.SelectMany((src, i) => ExportAddress.For(src.Session, src.Artifact.TableName).Select(kv => (Key: (i, kv.Key), kv.Value)))
            .ToDictionary(x => x.Key, x => x.Value));
        if (version != _addressesVersion) return;
        // redrawn only when a label changes: the map comes back in front far more often than a run saves an address
        var same = addresses.Count == _addresses.Count && addresses.All(kv => _addresses.GetValueOrDefault(kv.Key) is { } was
            && (was.Text, was.Online, was.Saved[0].Key) == (kv.Value.Text, kv.Value.Online, kv.Value.Saved[0].Key));
        _addresses = addresses;
        if (!same) LabelsChanged?.Invoke();
        await ReaddressZonesAsync();
    }

    /// <summary>A marker's derived address on a line of its own, only when it was saved for that very position (a record
    /// with two positions has it on one of them); "" otherwise.</summary>
    string AddressLine(GeoPoint p, int src) =>
        _addresses.GetValueOrDefault((src, p.RowId)) is { } a && a.Saved[0].Key == GeoKey.Of(p.Lat, p.Lon) ? "\n" + AddressView.Line(a) : "";

    /// <summary>The positions shown: of the sources ticked, in the period (then only those with a time).</summary>
    List<(GeoPoint P, int Src)> Shown()
    {
        var (from, to) = ValueFormatter.Days(From, To);
        var period = from is not null || to is not null;
        return _points.Where(x => Sources[x.Src].IsVisible &&
            (!period || x.P.Epoch is { } e && e >= (from ?? long.MinValue) && e <= (to ?? long.MaxValue))).ToList();
    }

    /// <summary>JSON array for the page script: [lat, lon, sourceIndex, rowId, label, colour or null, media ref or null,
    /// epoch or null, time text, device, route step or null, the maps app of the journey ("google", "apple") or null].</summary>
    public string VisiblePointsJson()
    {
        var period = From is not null || To is not null;
        var all = Shown();
        var shown = all.Where(x => Precise(x.P)).ToList();
        // a record holding a route (GeoExtractor.RouteOrder): its points, joined on the page by a dashed line
        var routes = shown.Where(x => x.P.Step is not null).GroupBy(x => (x.Src, x.P.RowId)).ToDictionary(g => g.Key, g => g.Count());
        Info = Core.Loc.T("{0:N0} of {1:N0} locations from {2} sources", shown.Count, _points.Count, Sources.Count) + (_joint ? " " + Core.Loc.T("on {0} devices", _devices) : "") +
               (period ? " " + Core.Loc.T("in the period (positions without a time are left out)") : "")
               + (all.Count > shown.Count ? " · " + Core.Loc.T("{0:N0} points hidden by the accuracy filter", all.Count - shown.Count) : "")
               + (routes.Count > 0 ? " · " + Core.Loc.T("{0:N0} routes recorded in one record each (dashed lines)", routes.Count) : "")
               + (Drawn().Missing is { } gone ? " · " + Core.Loc.T("Offline map not found: {0}", gone) : "");
        string Step(GeoPoint p, int src) => p.Step is { } n && routes.TryGetValue((src, p.RowId), out var of) ? Core.Loc.T("Route recorded in this record: point {0} of {1}", n, of) + "\n" : "";
        // a cited position goes without its time to the page, whose route joins only dated positions: a marker, not where the device went
        return JsonSerializer.Serialize(shown.Select(x => new object?[] { x.P.Lat, x.P.Lon, x.Src, x.P.RowId,
            $"{(Sources[x.Src].Device is { Length: > 0 } dev ? dev + "\n" : "")}{Step(x.P, x.Src)}{x.P.Artifact}\n{x.P.Time}\n{x.P.Label}".Trim() + AddressLine(x.P, x.Src), Sources[x.Src].Color,
            x.P.Media, x.P.Cited ? null : x.P.Epoch, x.P.Time, Sources[x.Src].Device, x.P.Step, x.P.Step is not null && MapLinks.AppOf(Sources[x.Src].Artifact) is { } app ? app.ToString().ToLowerInvariant() : null }));
    }

    /// <summary>The positions of the route a record holds (GeoPoint.Step), in route order; empty when it holds none.</summary>
    public IReadOnlyList<(double Lat, double Lon)> Journey(int src, long row) =>
        [.. _points.Where(x => x.Src == src && x.P.RowId == row && x.P.Step is not null).OrderBy(x => x.P.Step).Select(x => (x.P.Lat, x.P.Lon))];

    readonly Dictionary<(int, string), byte[]?> _thumbs = [];

    /// <summary>A position's picture as a small PNG for its marker, decoded in memory (nothing is written to disk but a
    /// video's passing temp copy, as in the gallery); only for a media reference of a point on this map. Null: no picture.</summary>
    public byte[]? Thumbnail(int src, string refId)
    {
        lock (_thumbs)
            if (_thumbs.TryGetValue((src, refId), out var known)) return known;
        byte[]? png = null;
        if (src >= 0 && src < Sources.Count && _media.Contains((src, refId)))
        {
            var s = Sources[src].Session;
            using var con = s.OpenDb();
            if (new MediaResolver(s).Get(con, refId) is { } m &&
                (m.IsImage ? GalleryViewModel.Thumb(s, m, 64) : m.Kind == "video" ? GalleryViewModel.VideoThumb(s, m, 64) : null) is BitmapSource bmp)
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                enc.Save(ms);
                png = ms.ToArray();
            }
        }
        lock (_thumbs) _thumbs[(src, refId)] = png;
        return png;
    }

    /// <summary>The positions of a group clicked on the map at one spot, in time order; empty when the list is closed.</summary>
    public ObservableCollection<SpotRow> Spot { get; } = [];
    [ObservableProperty] private string spotTitle = "";
    [ObservableProperty] private SpotRow? selectedSpot;
    partial void OnSelectedSpotChanged(SpotRow? value) { if (value is not null) SelectPoint(value.Src, value.RowId); }

    /// <summary>Lists the positions of a group at one spot: each with when it was recorded, its source and its text. With
    /// <paramref name="at"/>, only the positions there (within about 10 m): a row's other coordinate pairs lie elsewhere.</summary>
    public void ShowSpot(IReadOnlyList<(int Src, long Row)> keys, (double Lat, double Lon)? at = null)
    {
        var wanted = keys.ToHashSet();
        var rows = _points.Where(x => wanted.Contains((x.Src, x.P.RowId))
                                      && (at is not { } a || Math.Abs(x.P.Lat - a.Lat) < 1e-4 && Math.Abs(x.P.Lon - a.Lon) < 1e-4))
            .OrderBy(x => x.P.Epoch ?? long.MaxValue)
            .Select(x => new SpotRow(x.Src, x.P.RowId, x.P.Time is { Length: > 0 } t ? t : Core.Loc.T("(no time)"), Sources[x.Src].Title, x.P.Label))
            .ToList();
        Spot.Clear();
        foreach (var r in rows) Spot.Add(r);
        var first = rows.Count == 0 ? null : _points.First(x => x.Src == rows[0].Src && x.P.RowId == rows[0].RowId
                                                                && (at is not { } a || Math.Abs(x.P.Lat - a.Lat) < 1e-4 && Math.Abs(x.P.Lon - a.Lon) < 1e-4)).P;
        SpotTitle = first is null ? "" : Core.Loc.T("{0} positions at {1}, {2}", rows.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), first.Lat.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture), first.Lon.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture));
    }

    [RelayCommand]
    void CloseSpot() { Spot.Clear(); SpotTitle = ""; }

    /// <summary>What "Get address" takes from a right-click on the map: the markers' positions with their records, on the
    /// device of the first one; with no marker, the position clicked, with no record, on the device of the first source.</summary>
    public (IReadOnlyList<AddressPoint> Points, Device? Device) AddressPoints(double lat, double lon, IReadOnlyList<(int Src, long Row)> keys)
    {
        var wanted = keys.ToHashSet();
        var hits = _points.Where(x => wanted.Contains((x.Src, x.P.RowId))).ToList();
        if (hits.Count == 0) return ([new AddressPoint(lat, lon, null)], _main.DeviceOf(Sources.FirstOrDefault()?.Session));
        var session = Sources[hits[0].Src].Session;
        // a row draws a marker for each of its lat/lon pairs: a marker is the pair at the position the page sent back (its own
        // coordinates), linked to the row only when it is the row's first pair, as RecordGrid.PointOf links it
        if (keys.Count == 1 && hits.FirstOrDefault(x => x.P.Lat == lat && x.P.Lon == lon) is { P: not null } clicked && clicked != hits[0])
            return ([new AddressPoint(lat, lon, null)], _main.DeviceOf(session));
        // a cluster: each row once, at its first pair
        // ponytail: one device per run, like the AI: on the joint map a cluster's markers of other devices are left out
        return ([.. hits.DistinctBy(x => (x.Src, x.P.RowId)).Where(x => Sources[x.Src].Session == session)
                .Select(x => new AddressPoint(x.P.Lat, x.P.Lon, GeoRef.Row(Sources[x.Src].Artifact, x.P.RowId)))],
            _main.DeviceOf(session));
    }

    /// <summary>The devices whose positions a zone's centre is found from.</summary>
    public IEnumerable<Device> DevicesIn(Zone z) => z.Devices.Select(d => _deviceList[d]);

    public void SelectPoint(int sourceIndex, long rowId)
    {
        if (sourceIndex < 0 || sourceIndex >= Sources.Count) return;
        _main.Details.ShowRecord(Sources[sourceIndex].Session, Sources[sourceIndex].Artifact, rowId);
    }
}
