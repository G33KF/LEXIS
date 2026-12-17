using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;
using AleappReader.Core;

namespace AleappReader.App;

/// <summary>"Get address" for positions from any view: the offline data first, then Nominatim for what is still missing, if the examiner agrees.</summary>
public static class AddressCommand
{
    /// <summary>Raised on the UI thread at the end of each run past the offline pass, for the views that show the saved addresses.</summary>
    public static event Action? Saved;

    /// <summary>Set on a view that shows saved addresses: while it is loaded, each run refreshes them; they are read again
    /// when it comes back in front or shows another view model, as a run from another tab does not reach an unloaded view.
    /// Held by the view, not the view model, so no view model outlives its tab.</summary>
    public static readonly DependencyProperty RefreshProperty = DependencyProperty.RegisterAttached("Refresh", typeof(bool), typeof(AddressCommand),
        new PropertyMetadata(false, (o, e) =>
        {
            if (o is not FrameworkElement f || e.NewValue is not true) return;
            void Refresh() => _ = f.DataContext switch
            {
                MapViewModel m => m.LoadAddressesAsync(), // redraws the marker labels without moving the map
                ChatViewModel c => c.Address.LoadAsync(),
                StatisticsViewModel s => s.ReaddressAsync(),
                CoPresenceViewModel p => p.ReaddressAsync(),
                _ => Task.CompletedTask,
            };
            f.Loaded += (_, _) => { Saved -= Refresh; Saved += Refresh; Refresh(); };
            f.Unloaded += (_, _) => Saved -= Refresh;
            f.DataContextChanged += (_, _) => { if (f.IsLoaded) Refresh(); };
        }));
    public static bool GetRefresh(DependencyObject o) => (bool)o.GetValue(RefreshProperty);
    public static void SetRefresh(DependencyObject o, bool value) => o.SetValue(RefreshProperty, value);

    // UI thread only: one run at a time, so two runs never send the same keys to Nominatim at once
    static bool _busy;

    // Nominatim asks for a User-Agent that names the application; an answer over 1 MB is not an address
    static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1 << 20,
        DefaultRequestHeaders = { { "User-Agent", Nominatim.UserAgent(typeof(AddressCommand).Assembly.GetName().Version?.ToString(3) ?? "0") } },
    };

    /// <summary>"Get address (N)" for a menu: the points are read off the UI thread when the menu opens. The item stays
    /// disabled while they are read, when none has coordinates, and when no device can keep the addresses.
    /// <paramref name="others"/>: the other devices whose positions are sent (a co-presence's or a zone's centre is found
    /// from theirs too), whose cases log the online send as well.</summary>
    public static MenuItem Item(Func<IReadOnlyList<AddressPoint>> points, Func<int> withoutCoordinates, Func<Device?> device, IReadOnlyList<Device>? others = null)
    {
        var item = new MenuItem { Header = Core.Loc.T("Get address"), IsEnabled = false };
        _ = Fill();
        return item;

        async Task Fill()
        {
            IReadOnlyList<AddressPoint> ps;
            int without;
            try { (ps, without) = await Task.Run(() => (points(), withoutCoordinates())); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                item.Header = Core.Loc.T("Cannot read: {0}", e.Message);
                return;
            }
            item.Header = Core.Loc.T("Get address ({0})", ps.Count);
            if (ps.Count == 0 || _busy || device() is not { } dev) return;
            item.Click += (_, _) => _ = Run(ps, without, dev, Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow, others);
            item.IsEnabled = true;
        }
    }

    /// <summary>Finds the addresses of <paramref name="points"/>, keeps them in the device's address base, and says what was found.</summary>
    public static async Task Run(IReadOnlyList<AddressPoint> points, int withoutCoordinates, Device device, Window owner, IReadOnlyList<Device>? others = null)
    {
        if (_busy) return;
        _busy = true;
        try { await RunOnce(points, withoutCoordinates, device, owner, others ?? []); }
        finally { _busy = false; }
    }

    static async Task RunOnce(IReadOnlyList<AddressPoint> points, int withoutCoordinates, Device device, Window owner, IReadOnlyList<Device> others)
    {
        var caption = Core.Loc.T("Get address");
        if (points.Count == 0)
        {
            MessageBox.Show(owner, Core.Loc.T("None of the {0} items selected has coordinates.", withoutCoordinates), caption, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var notes = new List<string>();
        var maps = Settings.Current.OfflineMaps;
        var chosen = OfflineMaps.Chosen(Settings.Current.MapBackground, maps);
        // ponytail: the house numbers of one map per run (on disk first, then the one shown, else the first that has them); a geocoder per map, by bounds, if cases span several areas
        var map = maps.Where(m => m.Addresses is not null).OrderBy(m => !System.IO.File.Exists(m.Addresses!.Path)).ThenBy(m => m.Id != chosen).FirstOrDefault();
        ReverseGeocoder? geocoder = null;
        if (map is null) notes.Add(Core.Loc.T("No house numbers are installed: they can be added to an offline map in Offline maps…"));
        else
        {
            try
            {
                // null: the file the settings name is gone (moved or deleted outside LEXIS)
                if ((geocoder = OfflineMaps.Geocoder(map)) is null)
                    notes.Add(Core.Loc.T("The house numbers of {0} cannot be read ({1}): offline addresses are left out.", map.Name, map.Addresses!.Path));
            }
            catch (Exception e) when (e is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException)
            {
                notes.Add(Core.Loc.T("The house numbers of {0} cannot be read ({1}): offline addresses are left out.", map.Name, e.Message));
            }
        }

        GeoStore store;
        IReadOnlyList<AddressAnswer> answers;
        IReadOnlyList<string> send;
        int left;
        try
        {
            store = GeoStore.For(device.Session);
            (answers, send, left) = await Task.Run(() =>
            {
                var found = AddressLookup.Offline(points, geocoder, store, DateTimeOffset.UtcNow);
                var (next, rest) = AddressLookup.Pending(found, store);
                return (found, next, rest);
            });
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            MessageBox.Show(Live(owner), Core.Loc.T("The addresses could not be looked up: {0}", e.Message), caption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally { geocoder?.Dispose(); }

        NominatimOutcome? online = null;
        string? failed = null;
        var declined = false;
        if (send.Count > 0)
        {
            var ask = new List<string>
            {
                Core.Loc.T("{0} positions still miss the street, the number or the CAP.", send.Count + left),
                Core.Loc.T("Complete {0} of them online with {1} (OpenStreetMap Foundation)?", send.Count, Nominatim.Host),
                Core.Loc.T("Only coordinates are sent, rounded to 4 decimals (about 11 m), one per second: about {0} seconds. Nothing else about the case leaves this computer, and the requests are logged with the AI sends.", send.Count),
            };
            if (left > 0) ask.Add(Core.Loc.T("{0} more stay for a later run (at most {1} per run).", left, Nominatim.MaxPerRun));
            ask.Add(Core.Loc.T("No: keep the device and offline addresses only."));
            declined = MessageBox.Show(Live(owner), string.Join("\n\n", ask), caption, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
            if (!declined) (online, failed) = await Online(send, store, [device, .. others], owner);
        }

        var lines = new List<string>
        {
            Core.Loc.T("{0} positions: {1} with an offline address, {2} with an address recorded on the device, {3} with one found online before.", points.Count,
                answers.Count(a => a.Offline?.Address is not null), answers.Count(a => a.Point.Device is not null), answers.Count(a => a.Online is not null)),
        };
        if (online is { } o)
        {
            lines.Add(Core.Loc.T("Online (Nominatim): {0} positions sent, {1} addresses found.", o.Sent, o.Found));
            if (o.StoppedBy is "429" or "403") lines.Add(Core.Loc.T("Nominatim refused the requests (HTTP {0}): the run stopped and was not retried.", o.StoppedBy));
            else if (o.StoppedBy == "network") lines.Add(Core.Loc.T("Nominatim could not be reached: the offline results are kept."));
            else if (o.StoppedBy == "cancelled") lines.Add(Core.Loc.T("Stopped: the addresses found so far are kept."));
        }
        if (failed is not null) lines.Add(Core.Loc.T("The online lookup stopped: {0}. The addresses found so far are kept.", failed));
        if (declined) lines.Add(Core.Loc.T("{0} positions still miss the street, the number or the CAP.", send.Count + left));
        else if (left > 0) lines.Add(Core.Loc.T("{0} positions are left for a later run: Get address again sends the next ones.", left));
        if (withoutCoordinates > 0) lines.Add(Core.Loc.T("{0} items have no coordinates and were left out.", withoutCoordinates));
        lines.AddRange(notes);
        Saved?.Invoke();
        MessageBox.Show(Live(owner), string.Join("\n\n", lines), caption, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>The window to show over: the one active at the click (a zones window…), else the main window once that one
    /// is closed, as a closed window can own nothing.</summary>
    static Window Live(Window owner) => owner.IsLoaded ? owner : Application.Current.MainWindow;

    /// <summary>The Nominatim run behind a progress window with Cancel. It is logged with the AI sends of every device whose
    /// positions are sent before the first request, and nothing is sent when a log cannot be written.</summary>
    static async Task<(NominatimOutcome? Outcome, string? Error)> Online(IReadOnlyList<string> send, GeoStore store, IReadOnlyList<Device> devices, Window owner)
    {
        using var cts = new CancellationTokenSource();
        var status = new TextBlock { Text = Core.Loc.T("{0} of {1}", 0, send.Count), Margin = new Thickness(0, 0, 0, 8) };
        var bar = new ProgressBar { Maximum = send.Count, Height = 14 };
        var cancel = new Button { Content = Core.Loc.T("Cancel"), MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        panel.Children.Add(cancel);
        var w = new Window
        {
            Title = Nominatim.Provider, Owner = Live(owner), Content = panel, Width = 360, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        w.SetResourceReference(Control.BackgroundProperty, "PanelBrush");
        try // once the window is made, so a window that cannot be made leaves no send logged
        {
            // ponytail: logged once before sending, like WebReference; a run stopped early lists positions that were not sent.
            // Each case logs the whole run, as a centre is not one device's; a log written before the next one fails logs a run never sent
            foreach (var d in devices.DistinctBy(d => d.Session))
                AiStore.For(d.Session).LogSend(new AiProvider(Nominatim.Provider, AiKind.OpenAi, "https://" + Nominatim.Host), "reverse",
                    "Get address: reverse geocoding", $"{Nominatim.Host}: {send.Count} positions rounded to 4 decimals\n" + string.Join("\n", send));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            w.Close(); // never shown
            return (null, e.Message);
        }
        var running = true;
        cancel.Click += (_, _) => cts.Cancel();
        w.Closing += (_, a) => { if (running) { a.Cancel = true; cts.Cancel(); } }; // closing is Cancel; the window closes when the run returns
        var progress = new Progress<(int Done, int Total)>(p => { status.Text = Core.Loc.T("{0} of {1}", p.Done, p.Total); bar.Value = p.Done; });
        NominatimOutcome? outcome = null;
        string? error = null;
        w.Loaded += async (_, _) =>
        {
            try
            {
                // asked in Italian whatever the interface language: the offline data and the CAP rule are Italian, so the names
                // stay comparable (no "Rome", "Mailand", "Florence") and the record keeps the official names
                outcome = await Task.Run(() => NominatimRun.Run(send, "it", Get, Task.Delay, () => DateTimeOffset.UtcNow,
                    (key, found) => store.Save(found is not null ? AddressRecord.Of(found)
                        : new AddressRecord(key, AddressRecord.NoOnline, "null", null, "nominatim", null, DateTimeOffset.UtcNow)), progress, cts.Token));
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                error = e.Message; // the address base could not be written; what was saved stays
            }
            finally
            {
                running = false;
                w.Close();
            }
        };
        w.ShowDialog();
        return (outcome, error);
    }

    // a timeout, no connection or a refused TLS handshake throws; NominatimRun reports those as "network"
    static async Task<(int Status, string Body)> Get(Uri uri, CancellationToken ct)
    {
        using var r = await Http.GetAsync(uri, ct);
        return ((int)r.StatusCode, await r.Content.ReadAsStringAsync(ct));
    }
}
