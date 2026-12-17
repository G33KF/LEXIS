using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using AleappReader.Core;

namespace AleappReader.App.Views;

/// <summary>
/// Offline maps: those installed (downloaded here, or added from a file used where it is), a region downloaded with
/// go-pmtiles from the newest Protomaps build (a country, or the area of the points shown), and a file added. Nothing about
/// the area is sent before a confirmation that says what build.protomaps.com learns; the download then starts only after a
/// second one that gives its size. install.log in the maps folder records each map. Overture's house numbers and places for
/// the area of a pmtiles map are offered the same way, after its download and from its row, and deleted with it. A downloaded
/// map comes with Geofabrik's road data of its country or area (spec 2026-11-09-estimated-route-design.md, revision 2),
/// listed in the same confirmations; "Road data…" adds it to a map without it. Built in code like the whisper.cpp window.
/// </summary>
public sealed class OfflineMapsWindow : Window
{
    sealed record Item(string Name, Countries.Country Country)
    {
        public override string ToString() => Name; // what a screen reader says for the item
    }

    readonly double[]? _area;
    readonly StackPanel _installed = new();
    readonly RadioButton _byCountry = new() { Content = Loc.T("A country"), GroupName = "region", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
    readonly RadioButton _byArea = new() { GroupName = "region", Margin = new(0, 6, 0, 0) };
    readonly ComboBox _country = new() { MinWidth = 260, DisplayMemberPath = "Name", IsTextSearchEnabled = true };
    readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4) };
    readonly ProgressBar _bar = new() { Height = 6, Maximum = 100, Visibility = Visibility.Collapsed };
    readonly Button _download = new() { Content = Loc.T("Download…"), Padding = new(12, 4, 12, 4), Margin = new(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button _add = new() { Content = Loc.T("Add a file…"), Padding = new(12, 4, 12, 4), Margin = new(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    readonly Button _close = new() { Content = Loc.T("Close"), Padding = new(12, 4, 12, 4) };
    CancellationTokenSource? _run;

    /// <summary>An Overture file measured for a map: its theme, the S3 copy go-pmtiles reads, the file and its .part, the size and the HEAD's validators.</summary>
    sealed record Overlay(string Theme, string Url, string File, string Part, long Size, string? ETag, string? Modified);

    /// <summary>LEXIS's own client for the Overture catalogs and the HEAD of a file, with its User-Agent (tiles.overturemaps.org refuses a request without one).</summary>
    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1 << 20,
        DefaultRequestHeaders = { { "User-Agent", $"LEXIS/{typeof(App).Assembly.GetName().Version?.ToString(3)} (forensic reader)" } },
    };

    OfflineMapsWindow(double[]? area)
    {
        _area = area;
        Title = Loc.T("Offline maps");
        Width = 660;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PanelBrush");

        var byName = StringComparer.Create(new CultureInfo(Loc.Language), false);
        _country.ItemsSource = Countries.All.Select(c => new Item(c.Name(Loc.Language), c)).OrderBy(i => i.Name, byName).ToList();
        _country.SelectionChanged += (_, _) => _byCountry.IsChecked = true;
        _byArea.IsEnabled = area is not null;
        _byArea.Content = area is null ? Loc.T("Area of the points shown (open this window from a map with points)") : Loc.T("Area of the points shown: {0}", Box(area));
        if (area is not null) _byArea.IsChecked = true; else _byCountry.IsChecked = true;
        _download.Click += async (_, _) => await Download();
        _add.Click += async (_, _) => await AddFile();
        _close.Click += (_, _) => { if (_run is { } r) r.Cancel(); else Close(); };

        var countryRow = new DockPanel { Margin = new(0, 4, 0, 0) };
        countryRow.Children.Add(_byCountry);
        countryRow.Children.Add(_country);

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = Loc.T("🗺 Offline maps"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        body.Children.Add(Muted(Loc.T("Offline maps are drawn without an internet connection. LEXIS includes none: a region is cut out of the newest Protomaps build of OpenStreetMap (build.protomaps.com) by go-pmtiles, or a map file you already have is used where it is. install.log in {0} lists each map, where it came from and its SHA-256.", OfflineMaps.Folder)));
        body.Children.Add(Header(Loc.T("Installed")));
        body.Children.Add(_installed);
        body.Children.Add(Header(Loc.T("Download a region")));
        body.Children.Add(Muted(Loc.T("The newest Protomaps build, at full detail (zoom 15: streets, buildings, house numbers). A country takes from a few MB to several GB; the size is shown before the download starts.")));
        body.Children.Add(countryRow);
        body.Children.Add(_byArea);
        body.Children.Add(_download);
        body.Children.Add(Header(Loc.T("Add a file")));
        body.Children.Add(Muted(Loc.T("A .pmtiles of the Protomaps basemap or an .mbtiles of pictures (png, jpg, webp), made elsewhere: used where it is, never copied or changed.")));
        body.Children.Add(_add);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        buttons.Children.Add(_close);
        var foot = new StackPanel();
        foot.Children.Add(_status);
        foot.Children.Add(_bar);
        foot.Children.Add(buttons);
        var root = new DockPanel { Margin = new(14) };
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Closing += (_, e) => e.Cancel = _run is not null;
        Settings.Current.ReloadMaps();
        ShowInstalled();
    }

    internal static TextBlock Header(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 2) };

    internal static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    static string Box(double[] b) => string.Join(", ", b.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture)));

    void ShowInstalled()
    {
        _installed.Children.Clear();
        if (Settings.Current.OfflineMaps.Count == 0) _installed.Children.Add(Muted(Loc.T("None yet.")));
        foreach (var m in Settings.Current.OfflineMaps)
        {
            var owned = OfflineMaps.OwnsFile(m);
            var row = new DockPanel { Margin = new(0, 1, 0, 1) };
            var del = new Button { Content = owned ? Loc.T("Delete") : Loc.T("Remove"), Padding = new(8, 0, 8, 0), Margin = new(6, 0, 0, 0), ToolTip = m.Path };
            del.Click += (_, _) => Delete(m);
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            if (m is { Kind: "pmtiles", Bounds: [var w, var s, var e, var n] } && e > w && n > s) // Overture's files are cut to the map's box
            {
                var more = new Button { Content = Loc.T("Add house numbers and places…"), Padding = new(8, 0, 8, 0), Margin = new(6, 0, 0, 0),
                    ToolTip = Loc.T("House numbers and places of Overture Maps for the area of this map, or their newest release when they are already there.") };
                more.Click += async (_, _) => await OfferOverlays(m);
                DockPanel.SetDock(more, Dock.Right);
                row.Children.Add(more);
            }
            if (m is { Roads: null, Bounds: [var rw, var rs, var re, var rn] } && re > rw && rn > rs)
            {
                var roads = new Button { Content = Loc.T("Road data…"), Padding = new(8, 0, 8, 0), Margin = new(6, 0, 0, 0),
                    ToolTip = Loc.T("OpenStreetMap road data of Geofabrik for the region of this map, used on this computer by the estimated routes of journeys.") };
                roads.Click += async (_, _) => await OfferRoads(m);
                DockPanel.SetDock(roads, Dock.Right);
                row.Children.Add(roads);
            }
            var size = File.Exists(m.Path) ? WhisperSetupWindow.Size(new FileInfo(m.Path).Length) : Loc.T("file not found");
            var text = Loc.T("{0} · {1} · {2} · zoom 0-{3} · {4} · {5}", m.Name, m.Kind, Box(m.Bounds), m.MaxZoom, size, owned ? Loc.T("downloaded") : Loc.T("added"));
            if (m.Addresses is { } a) text += " · " + Loc.T("house numbers {0}", a.Release);
            if (m.Places is { } p) text += " · " + Loc.T("places {0}", p.Release);
            if (m.Roads is { } rd) text += " · " + Loc.T("road data {0}", rd.Release == "" ? Loc.T("date not recorded in the file") : rd.Release);
            row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, ToolTip = m.Path });
            _installed.Children.Add(row);
        }
    }

    void Busy(bool on)
    {
        _run = on ? new CancellationTokenSource() : null;
        _download.IsEnabled = _add.IsEnabled = _installed.IsEnabled = !on; // the rows' buttons too: one run at a time, and no map deleted under it
        _close.Content = on ? Loc.T("Stop") : Loc.T("Close");
        _bar.Value = 0;
        _bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

    /// <summary>go-pmtiles in the maps folder's bin, installed after a confirmation when it is not there yet; null when declined.</summary>
    async Task<string?> Tool(CancellationToken ct)
    {
        var bin = Path.Combine(OfflineMaps.Folder, "bin");
        if (File.Exists(Path.Combine(bin, "pmtiles.exe")) && File.Exists(Path.Combine(bin, OfflineMapSetup.Marker))) return Path.Combine(bin, "pmtiles.exe");
        _status.Text = Loc.T("Reading the go-pmtiles release (GitHub)…");
        var zip = OfflineMapSetup.ParseTool(await WhisperSetup.List(OfflineMapSetup.ToolRelease, ct))
                  ?? throw new InvalidDataException("the latest go-pmtiles release has no Windows x86_64 zip with a SHA-256");
        if (MessageBox.Show(this,
                Loc.T("Offline maps are cut out of the Protomaps build by go-pmtiles (BSD-3 licence, github.com/protomaps/go-pmtiles), installed once:") + "\n\n" +
                $"  • {zip.Name} · {WhisperSetupWindow.Size(zip.Size)}\n\n" + Loc.T("It is checked against the published SHA-256 and put in {0}.", bin) + "\n\n" + Loc.T("Continue?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) return null;
        var step = Cap(Loc.T("downloading {0}", zip.Name));
        var path = await WhisperSetup.Fetch(zip, OfflineMaps.Folder, new Progress<long>(n =>
        {
            _bar.Value = n * 100.0 / Math.Max(1, zip.Size);
            _status.Text = Loc.T("{0}: {1} of {2}", step, WhisperSetupWindow.Size(n), WhisperSetupWindow.Size(zip.Size));
        }), ct);
        var exe = await Task.Run(() => WhisperSetup.Unpack(path, OfflineMaps.Folder, "pmtiles.exe", OfflineMapSetup.Marker), ct);
        WhisperSetup.Log(OfflineMaps.Folder, zip, exe);
        File.Delete(path);
        return exe;
    }

    /// <summary>A new map file in the maps folder, with its .part made empty to reserve the name: one no file and no map in
    /// the list has (a stale entry would delete it along with its own), and no other window is making.</summary>
    static (string File, string Part) NewFile(string stem, string ext = ".pmtiles")
    {
        for (var i = 1; ; i++)
        {
            var f = Path.Combine(OfflineMaps.Folder, (i == 1 ? stem : $"{stem}-{i}") + ext);
            var part = f[..^ext.Length] + ".part" + ext; // keeps the extension go-pmtiles may look at
            if (File.Exists(f) || Settings.Current.OfflineMaps.Any(m => new[] { m.Path, m.Addresses?.Path, m.Places?.Path, m.Roads?.Path }.Any(p => string.Equals(p, f, StringComparison.OrdinalIgnoreCase)))) continue;
            try { File.Open(part, FileMode.CreateNew).Dispose(); return (f, part); }
            catch (IOException) when (File.Exists(part)) { } // another window is making it
        }
    }

    async Task Download()
    {
        var country = _byCountry.IsChecked == true ? (_country.SelectedItem as Item)?.Country : null;
        var bbox = country?.Bbox ?? (_byArea.IsChecked == true ? _area : null);
        if (bbox is null) { MessageBox.Show(this, Loc.T("Choose a country or the area of the points."), Title); return; }
        var area = country?.Name(Loc.Language) ?? Loc.T("Area of the points shown");
        if (MessageBox.Show(this,
                Loc.T("Download an offline map of {0}?", area) + "\n\n" +
                Loc.T("Area: {0}, zoom 0-{1}.", Box(bbox), OfflineMapSetup.MaxZoom) + "\n\n" +
                Loc.T("build.protomaps.com receives the requests for the parts of the file that cover this area: it can tell which area is being downloaded.") + "\n" +
                Loc.T("The size is measured first and shown before the download starts: measuring already asks build.protomaps.com for the parts of this area.") + "\n" +
                Geofabrik + "\n\n" +
                Loc.T("Continue?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Busy(true);
        var ct = _run!.Token;
        var step = "";
        string? part = null;
        OfflineMap? kept = null;
        var installed = false;
        try
        {
            Directory.CreateDirectory(OfflineMaps.Folder);
            step = Loc.T("installing go-pmtiles");
            if (await Tool(ct) is not { } exe) return;
            step = Loc.T("reading the Protomaps builds");
            _status.Text = Loc.T("Reading the list of Protomaps builds…");
            var build = OfflineMapSetup.ParseBuilds(await WhisperSetup.List(OfflineMapSetup.BuildList, ct))
                        ?? throw new InvalidDataException("builds.json has no build of basemap version 4");
            (var file, part) = NewFile($"{country?.Iso ?? "area"}-{build.Key[..8]}"); // the empty .part stays: go-pmtiles writes over it

            step = Loc.T("measuring the download");
            _status.Text = Loc.T("Measuring the download…");
            var (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.ExtractArgs(build.Url, part, bbox, dryRun: true), OfflineMaps.Folder, null, ct);
            if (code != 0 || OfflineMapSetup.ParseDryRunSize(tail) is not { } size) throw new IOException($"go-pmtiles ended with code {code}: {tail}");
            step = Loc.T("reading the Geofabrik index");
            var roads = await MeasureRoads(country?.Iso, bbox, ct);
            var free = new DriveInfo(Path.GetPathRoot(OfflineMaps.Folder)!).AvailableFreeSpace;
            if (MessageBox.Show(this,
                    Loc.T("Offline map of {0}:", area) + "\n\n" +
                    Loc.T("Size: about {0}; free on the drive: {1}.", WhisperSetupWindow.Size(size + (roads?.Size ?? 0)), WhisperSetupWindow.Size(free)) + "\n" +
                    Loc.T("Source: Protomaps build {0} (basemap {1}), OpenStreetMap data under the ODbL licence.", build.Key, build.Version) + "\n" +
                    (roads is null ? Loc.T("No Geofabrik extract holds this area: the map is installed without road data.") : RoadsText(roads)) + "\n\n" +
                    Loc.T("Continue?"),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            step = Loc.T("downloading {0}", Path.GetFileName(file));
            (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.ExtractArgs(build.Url, part, bbox, dryRun: false), OfflineMaps.Folder, line =>
            {
                if (OfflineMapSetup.ParsePercent(line) is { } pc) Dispatcher.BeginInvoke(() => { _bar.Value = pc; _status.Text = Loc.T("Downloading {0}: {1} %", area, pc); });
            }, ct);
            if (code != 0) throw new IOException($"go-pmtiles ended with code {code}: {tail}");

            step = Loc.T("checking {0}", Path.GetFileName(file));
            _status.Text = Loc.T("Checking the map…");
            (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.VerifyArgs(part), OfflineMaps.Folder, null, ct);
            if (code != 0) throw new InvalidDataException($"pmtiles verify ended with code {code}: {tail}");
            var map = OfflineMapSetup.Inspect(part, downloaded: true);
            var sha = await Hash(part, ct);
            File.Move(part, file);
            part = file; // still deleted on a failure, until Keep records it
            map = map with { Path = file, Name = $"{area} · {build.Key[..4]}-{build.Key[4..6]}-{build.Key[6..8]}", Sha256 = sha, Country = country?.Iso };
            var tool = File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!, OfflineMapSetup.Marker)).Trim();
            File.AppendAllText(Path.Combine(OfflineMaps.Folder, WhisperSetup.LogName),
                OfflineMapSetup.ExtractedLine(DateTimeOffset.UtcNow, file, new FileInfo(file).Length, sha, build, bbox, tool));
            Keep(map);
            part = null;
            installed = true;
            if (roads is not null)
            {
                step = Loc.T("downloading {0}", roads.X.FileName);
                await FetchRoads(map, roads, ct);
            }
            kept = map;
        }
        catch (OperationCanceledException) { _status.Text = Loc.T("Stopped."); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException
                                      or AiException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            _status.Text = Loc.T("Stopped at {0}: {1}", step, e.Message);
            MessageBox.Show(this, Loc.T("The download stopped at {0}:", step) + "\n" + e.Message + "\n\n" +
                (installed ? Loc.T("The map stays installed, with what was completed before this step.")
                    : Loc.T("Without access to GitHub, build-metadata.protomaps.dev or build.protomaps.com, a map made elsewhere can be added with \"Add a file…\".")),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (part is not null) try { File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            Busy(false);
        }
        if (kept is not null) await OfferOverlays(kept);
    }

    /// <summary>The road data measured for a map: the Geofabrik extract, the size and validators its server gives, its published MD5.</summary>
    sealed record RoadFile(OsmExtract X, long? Size, string? ETag, string? Modified, string Md5);

    const string Roads = "roads";

    static string Geofabrik => Loc.T("download.geofabrik.de receives the requests for its index and for the road data (for the estimated routes of journeys) of the region that holds this area: it can tell which region, not the area.");

    static string RoadsText(RoadFile r) =>
        Loc.T("Road data: {0}, about {1}, from download.geofabrik.de (OpenStreetMap data under the ODbL licence), kept as published and checked against its MD5.",
            r.X.FileName, r.Size is { } s ? WhisperSetupWindow.Size(s) : "?");

    /// <summary>The Geofabrik extract of a country (by its ISO code), else of the area; null when none holds it.</summary>
    async Task<RoadFile?> MeasureRoads(string? iso, double[] bbox, CancellationToken ct)
    {
        _status.Text = Loc.T("Reading the Geofabrik index (download.geofabrik.de)…");
        var index = await OsmExtracts.Index(ct);
        if (((iso is null ? null : OsmExtracts.ForCountry(index, iso)) ?? OsmExtracts.ForArea(index, bbox)) is not { } x) return null;
        var (size, etag, modified) = await OsmExtracts.Head(x.Url, ct);
        return new(x, size, etag, modified, await OsmExtracts.Md5Of(x, ct));
    }

    /// <summary>Downloads the road data measured for <paramref name="map"/> beside it, checks it against Geofabrik's MD5, logs
    /// it and records it with the map; its .part is deleted on any failure.</summary>
    async Task FetchRoads(OfflineMap map, RoadFile r, CancellationToken ct)
    {
        var (file, part) = NewFile(Path.GetFileNameWithoutExtension(map.Path), ".osm.pbf");
        string? left = part;
        try
        {
            var step = Cap(Loc.T("downloading {0}", r.X.FileName));
            var got = await OsmExtracts.Fetch(r.X.Url, part, r.Size, new Progress<long>(n =>
            {
                _bar.Value = n * 100.0 / Math.Max(1, r.Size ?? n);
                _status.Text = Loc.T("{0}: {1} of {2}", step, WhisperSetupWindow.Size(n), r.Size is { } s ? WhisperSetupWindow.Size(s) : "?");
            }), ct);
            if (got.Md5 != r.Md5) throw new InvalidDataException($"{r.X.FileName}: its MD5 {got.Md5} is not the published {r.Md5}.");
            var date = await Task.Run(() => EstimatedRoutes.OsmDate(part), ct);
            File.Move(part, file);
            left = file; // still deleted on a failure, until its map records it
            Attach(map.Id, Roads, new OfflineData(file, got.Sha256, date, got.Size),
                OsmExtracts.RoadsLine(DateTimeOffset.UtcNow, file, got.Size, got.Sha256, got.Md5, r.X.Url, r.ETag, r.Modified, date));
            left = null;
            _status.Text = Loc.T("{0} is ready.", Path.GetFileName(file));
        }
        finally
        {
            if (left is not null) try { File.Delete(left); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The road data for a map installed without it: a confirmation that says what Geofabrik learns, then the extract
    /// and its size; declining either leaves the map as it is.</summary>
    async Task OfferRoads(OfflineMap map)
    {
        if (MessageBox.Show(this,
                Loc.T("Add road data to {0}?", map.Name) + "\n\n" +
                Loc.T("The estimated routes of journeys are computed on this computer from OpenStreetMap road data, which Geofabrik publishes by region.") + "\n\n" +
                Loc.T("Area: {0}.", Box(map.Bounds)) + "\n\n" + Geofabrik + "\n\n" + Loc.T("Continue?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Busy(true);
        var ct = _run!.Token;
        var step = Loc.T("reading the Geofabrik index");
        try
        {
            Directory.CreateDirectory(OfflineMaps.Folder);
            if (await MeasureRoads(OfflineMaps.CountryOf(map), map.Bounds, ct) is not { } r)
            {
                _status.Text = "";
                MessageBox.Show(this, Loc.T("No Geofabrik extract holds the area of {0}.", map.Name), Title);
                return;
            }
            var free = new DriveInfo(Path.GetPathRoot(OfflineMaps.Folder)!).AvailableFreeSpace;
            if (MessageBox.Show(this, RoadsText(r) + "\n\n" + Loc.T("Free on the drive: {0}.", WhisperSetupWindow.Size(free)) + "\n\n" + Loc.T("Continue?"),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { _status.Text = ""; return; }
            step = Loc.T("downloading {0}", r.X.FileName);
            await FetchRoads(map, r, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { _status.Text = Loc.T("Stopped."); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException // a timeout
                                      or System.Text.Json.JsonException)
        {
            _status.Text = Loc.T("Stopped at {0}: {1}", step, e.Message);
            MessageBox.Show(this, Loc.T("The download stopped at {0}:", step) + "\n" + e.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { Busy(false); }
    }

    /// <summary>Offers Overture's house numbers and places for the area of <paramref name="map"/>: a confirmation that says
    /// what each host learns, then the sizes measured with a box for each file; each file chosen is cut, verified, checked,
    /// hashed, logged and recorded with the map. Declining either dialog leaves the map as it is.</summary>
    async Task OfferOverlays(OfflineMap map)
    {
        if (MessageBox.Show(this,
                Loc.T("Add house numbers and places to {0}?", map.Name) + "\n\n" +
                Loc.T("Overture Maps (overturemaps.org) publishes house numbers (in Italy from ANNCSU, by Istat and Agenzia delle Entrate) and places (shops, businesses, services). With them LEXIS gives the address of a position without internet and shows the places on the map.") + "\n\n" +
                Loc.T("Area: {0}.", Box(map.Bounds)) + "\n\n" +
                Loc.T("stac.overturemaps.org is asked which release is the newest: nothing about the area is sent to it.") + "\n" +
                Loc.T("overturemaps-extras-us-west-2.s3.us-west-2.amazonaws.com (Overture's public copy of its files, on Amazon S3) receives the requests for the parts of the files that cover this area: it can tell which area is being downloaded.") + "\n" +
                Loc.T("The sizes are measured first and shown before the download starts: measuring already asks for the parts of this area.") + "\n\n" +
                Loc.T("Continue?"),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Busy(true);
        var ct = _run!.Token;
        var step = "";
        List<string> parts = [];
        try
        {
            Directory.CreateDirectory(OfflineMaps.Folder);
            step = Loc.T("installing go-pmtiles");
            if (await Tool(ct) is not { } exe) return;
            step = Loc.T("reading the Overture release");
            _status.Text = Loc.T("Reading the Overture release (stac.overturemaps.org)…");
            var release = Overture.ParseLatest(await Http.GetStringAsync(Overture.CatalogUrl, ct));
            var stem = Path.GetFileNameWithoutExtension(map.Path);
            List<Overlay> measured = [];
            foreach (var theme in new[] { Overture.Addresses, Overture.Places })
            {
                step = Loc.T("reading the Overture release");
                _ = Overture.ParsePmtilesLink(await Http.GetStringAsync(Overture.ThemeCatalogUrl(release, theme), ct), release, theme); // the release publishes this theme
                var url = Overture.Mirror(release, theme);
                using var head = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), ct);
                head.EnsureSuccessStatusCode();
                var (file, part) = NewFile($"{stem}.{theme}"); // the empty .part stays: go-pmtiles writes over it
                parts.Add(part);
                step = Loc.T("measuring the download");
                _status.Text = Loc.T("Measuring the download…");
                var (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.ExtractArgs(url, part, map.Bounds, dryRun: true, maxZoom: OfflineMapSetup.OverlayZoom), OfflineMaps.Folder, null, ct);
                if (code != 0 || OfflineMapSetup.ParseDryRunSize(tail) is not { } size) throw new IOException($"go-pmtiles ended with code {code}: {tail}");
                measured.Add(new(theme, url, file, part, size, head.Headers.ETag?.Tag, head.Content.Headers.LastModified?.ToString("r", CultureInfo.InvariantCulture)));
            }
            var chosen = Choose(map, release, measured);
            if (chosen.Count == 0) return;
            var tool = File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!, OfflineMapSetup.Marker)).Trim();
            foreach (var o in chosen)
            {
                var name = Path.GetFileName(o.File);
                step = Loc.T("downloading {0}", name);
                var (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.ExtractArgs(o.Url, o.Part, map.Bounds, dryRun: false, maxZoom: OfflineMapSetup.OverlayZoom), OfflineMaps.Folder, line =>
                {
                    if (OfflineMapSetup.ParsePercent(line) is { } pc) Dispatcher.BeginInvoke(() => { _bar.Value = pc; _status.Text = Loc.T("Downloading {0}: {1} %", name, pc); });
                }, ct);
                if (code != 0) throw new IOException($"go-pmtiles ended with code {code}: {tail}");
                step = Loc.T("checking {0}", name);
                _status.Text = Cap(step) + "…";
                (code, tail) = await OfflineMapSetup.Run(exe, OfflineMapSetup.VerifyArgs(o.Part), OfflineMaps.Folder, null, ct);
                if (code != 0) throw new InvalidDataException($"pmtiles verify ended with code {code}: {tail}");
                var h = OfflineMapSetup.InspectOverlay(o.Part, o.Theme);
                var sha = await Hash(o.Part, ct);
                File.Move(o.Part, o.File);
                parts[parts.IndexOf(o.Part)] = o.File; // still deleted on a failure, until its map records it
                var length = new FileInfo(o.File).Length;
                Attach(map.Id, o.Theme, new OfflineData(o.File, sha, release, length),
                    OfflineMapSetup.OverlayLine(DateTimeOffset.UtcNow, o.Theme, o.File, length, sha, o.Url, release, o.ETag, o.Modified, map.Bounds, Overture.TilesVersion(h), tool));
                parts.Remove(o.File);
                _status.Text = Loc.T("{0} is ready.", name);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { _status.Text = Loc.T("Stopped."); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException // a 30 s timeout
                                      or AiException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            Settings.Current.ReloadMaps(); // as saved: another window may have removed the map meanwhile
            _status.Text = Loc.T("Stopped at {0}: {1}", step, e.Message);
            MessageBox.Show(this, Loc.T("The download stopped at {0}:", step) + "\n" + e.Message
                    + (Settings.Current.OfflineMaps.Exists(m => m.Id == map.Id) ? "\n\n" + Loc.T("The map stays installed, with what was completed before this step.") : ""), // not for a map removed meanwhile
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            foreach (var p in parts) try { File.Delete(p); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            Busy(false);
        }
    }

    /// <summary>The second dialog: each file measured, with its size and a box (both ticked), the free space and where the
    /// files go; returns the files ticked, none when cancelled.</summary>
    List<Overlay> Choose(OfflineMap map, string release, List<Overlay> measured)
    {
        var free = new DriveInfo(Path.GetPathRoot(OfflineMaps.Folder)!).AvailableFreeSpace;
        var boxes = measured.Select(o => new CheckBox
        {
            IsChecked = true, Margin = new(0, 0, 0, 6),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = o.Theme == Overture.Addresses
                    ? Loc.T("House numbers: about {0}", WhisperSetupWindow.Size(o.Size))
                    : Loc.T("Places: about {0}. They include business phones, websites and emails from Overture's sources.", WhisperSetupWindow.Size(o.Size)),
            },
        }).ToList();
        var ok = new Button { Content = Loc.T("Download"), MinWidth = 80, Margin = new(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.T("Cancel"), IsCancel = true, IsDefault = true, MinWidth = 80 }; // Enter declines, like the No by default of the other dialogs
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("House numbers and places for {0}, Overture release {1}:", map.Name, release), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) });
        foreach (var b in boxes) panel.Children.Add(b);
        panel.Children.Add(Muted(Loc.T("Free on the drive: {0}.", WhisperSetupWindow.Size(free))));
        panel.Children.Add(Muted(Loc.T("Each file is put in {0} and deleted with the map.", OfflineMaps.Folder)));
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Title, Content = panel, Width = 480, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        w.SetResourceReference(BackgroundProperty, "PanelBrush");
        ok.Click += (_, _) => w.DialogResult = true;
        return w.ShowDialog() == true ? [.. measured.Where((_, i) => boxes[i].IsChecked == true)] : [];
    }

    /// <summary>Logs an overlay in install.log and records it in its map's entry (as saved, so another window's maps stay),
    /// then deletes the file it replaces when that file is in the maps folder. A map removed meanwhile gets neither: the
    /// caller deletes the file.</summary>
    void Attach(string id, string theme, OfflineData data, string logLine)
    {
        Settings.Current.ReloadMaps();
        var i = Settings.Current.OfflineMaps.FindIndex(m => m.Id == id);
        if (i < 0) throw new IOException("the map was removed from the list meanwhile");
        File.AppendAllText(Path.Combine(OfflineMaps.Folder, WhisperSetup.LogName), logLine);
        var map = Settings.Current.OfflineMaps[i];
        var old = theme switch { Overture.Addresses => map.Addresses, Overture.Places => map.Places, _ => map.Roads };
        Settings.Current.OfflineMaps[i] = theme switch { Overture.Addresses => map with { Addresses = data }, Overture.Places => map with { Places = data }, _ => map with { Roads = data } };
        Settings.Current.Save(maps: true);
        ShowInstalled();
        if (old is not null && !string.Equals(old.Path, data.Path, StringComparison.OrdinalIgnoreCase) && OfflineMaps.OwnsFile(old.Path))
            try { File.Delete(old.Path); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // ponytail: a file being read at that moment (a tile served, a header or hash read) stays in the maps folder, listed by no map; delete it by hand
    }

    Task<string> Hash(string path, CancellationToken ct)
    {
        var total = Math.Max(1, new FileInfo(path).Length);
        var name = Path.GetFileName(path);
        return OfflineMapSetup.Sha256(path, new Progress<long>(n =>
        {
            _bar.Value = n * 100.0 / total;
            _status.Text = Loc.T("Computing the SHA-256 of {0}: {1} %", name, n * 100 / total);
        }), ct);
    }

    async Task AddFile()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Add an offline map"), Filter = Loc.T("Offline maps") + " (*.pmtiles, *.mbtiles)|*.pmtiles;*.mbtiles" };
        if (d.ShowDialog(this) != true) return;
        if (Settings.Current.OfflineMaps.Any(m => string.Equals(m.Path, d.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, Loc.T("{0} is already in the list.", d.FileName), Title);
            return;
        }
        Busy(true);
        try
        {
            var map = await Task.Run(() => OfflineMapSetup.Inspect(d.FileName, downloaded: false));
            map = map with { Sha256 = await Hash(d.FileName, _run!.Token) };
            Directory.CreateDirectory(OfflineMaps.Folder);
            File.AppendAllText(Path.Combine(OfflineMaps.Folder, WhisperSetup.LogName),
                OfflineMapSetup.AddedLine(DateTimeOffset.UtcNow, d.FileName, new FileInfo(d.FileName).Length, map.Sha256));
            Keep(map);
        }
        catch (OperationCanceledException) { _status.Text = Loc.T("Stopped."); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _status.Text = "";
            MessageBox.Show(this, Loc.T("Not added: {0}", e.Message), Title);
        }
        finally { Busy(false); }
    }

    /// <summary>Adds the map to the list (as saved, so another window's maps stay) and makes it the map's background.</summary>
    void Keep(OfflineMap map)
    {
        Settings.Current.ReloadMaps();
        Settings.Current.OfflineMaps.Add(map);
        Settings.Current.MapBackground = map.Id;
        Settings.Current.Save(maps: true);
        _status.Text = Loc.T("{0} is ready: it is now the map's background.", map.Name);
        ShowInstalled();
    }

    void Delete(OfflineMap map)
    {
        Settings.Current.ReloadMaps();
        map = Settings.Current.OfflineMaps.FirstOrDefault(m => m.Id == map.Id) ?? map; // as saved: overlays another window added go too
        var owned = OfflineMaps.OwnsFile(map);
        List<string> overlays = [.. new[] { map.Addresses?.Path, map.Places?.Path }.OfType<string>().Where(p => OfflineMaps.OwnsFile(p))]; // only inside the maps folder
        var roads = map.Roads?.Path is { } rp && OfflineMaps.OwnsFile(rp) ? rp : null;
        var question = (owned ? Loc.T("Delete the offline map {0}? Its file is deleted:", map.Name) : Loc.T("Remove {0} from LEXIS's list? The file stays where it is:", map.Name)) + "\n\n" + map.Path;
        if (overlays.Count > 0) question += "\n\n" + Loc.T("The house numbers and places added to it are deleted:") + "\n" + string.Join("\n", overlays);
        if (roads is not null) question += "\n\n" + Loc.T("Its road data is deleted:") + "\n" + roads;
        if (MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var p in overlays.Append(roads).OfType<string>()) File.Delete(p); // first: an overlay held open stops the delete with the map still whole
            if (owned) File.Delete(map.Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(this, Loc.T("Not deleted: {0}", e.Message), Title); return; }
        Settings.Current.ReloadMaps();
        Settings.Current.OfflineMaps.RemoveAll(m => m.Id == map.Id);
        if (Settings.Current.MapBackground == map.Id) Settings.Current.MapBackground = null; // back to offline by default: the next map, or none; never online by itself
        Settings.Current.Save(maps: true);
        ShowInstalled();
    }

    /// <summary>Shows the window; <paramref name="area"/> is the box of the points of the map it was opened from.</summary>
    public static void Run(Window owner, double[]? area)
    {
        new OfflineMapsWindow(area) { Owner = owner }.ShowDialog();
        JourneyRoads.PrepareAll(Settings.Current.OfflineMaps, Settings.Current.OsmRoutingFile); // maps or road data added or removed
    }
}
