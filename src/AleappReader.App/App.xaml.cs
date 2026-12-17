using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AleappReader.Core;

namespace AleappReader.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--mcp", var root, "--ai-db", var db, "--run", var run, .. var rest] && rest is [] or ["--mask"])
        { Shutdown(RunMcp(root, db, run, rest is ["--mask"] || Settings.Current.Ai.PseudoClaude)); return; }
        if (e.Args is ["--mcp-bridge"]) { Shutdown(RunBridge()); return; }
        DispatcherUnhandledException += OnUnhandled;
        // a background job that failed with nobody waiting for it leaves its trace in the log instead of vanishing
        TaskScheduler.UnobservedTaskException += (_, x) => { ErrorLog.Write("Background job", null, x.Exception); x.SetObserved(); };
        Loc.Init(Settings.Current.Language); // after the MCP modes: what a model reads stays in English
        // WPF's own texts (an empty date's "Select a date") follow the interface language, not the language of Windows
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture =
            System.Globalization.CultureInfo.GetCultureInfo(Loc.Language);
        // numbers and dates in the views (StringFormat=N0, a date field) in the format of Windows' regional settings, as in the
        // texts LEXIS makes: WPF's own default is en-US, so a page showed "970,455" beside "1.144.824"
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));
        if (Settings.Current.DateFormat is "dd/MM/yyyy" or "yyyy-MM-dd") ValueFormatter.DateFormat = Settings.Current.DateFormat;
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(CopyText));
        // a list or table that does not scroll itself (a statistics table shown in full) gives the wheel to the page around it
        foreach (var t in new[] { typeof(DataGrid), typeof(ListBox) })
            EventManager.RegisterClassHandler(t, UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(WheelToPage));
        GridExport.Install();
        PerceptualHash.Decode = ViewModels.GalleryViewModel.Grey32; // the COE compares a file's image with the case's (Task 84)
        // frames, audio, prompts and file copies an earlier run could not delete (copies of evidence), and the engines of
        // other builds; only when no other LEXIS (of any version) or engine is running, since a long job's folder can go hours
        // without a write and another version may be unpacking its engine
        var started = DateTime.UtcNow;
        // the temporary folders of the LEXIS that are gone; a running one's stays (its lock is open), so no Alone() needed
        _ = Task.Run(() => { try { TempWork.SweepSessions(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } });
        var alone = Alone();
        List<FileSystemInfo> leftovers = []; // listed now, before this run makes any copy
        if (alone) try { leftovers = TempWork.Leftovers(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        if (alone) _ = Task.Run(() =>
        {
            // first, and each only while still alone: an older build started meanwhile hands out its copies again from the
            // same folders (named after the input), so they stay
            TempWork.Delete(leftovers.TakeWhile(_ => Alone()));
            try { if (Alone()) TempWork.Sweep(TimeSpan.FromHours(6)); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            // another LEXIS started meanwhile may be unpacking or running its engine: only while still alone
            try { if (Alone()) BundledEngine.Sweep(started); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        });
        try { ValueFormatter.Zone = TimeZoneInfo.FindSystemTimeZoneById(Settings.Current.TimeZoneId); }
        catch (TimeZoneNotFoundException) { }
        ApplySizes(Settings.Current); // before the styles that use its resources
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(Enlarge));
        // a text box's own Cut/Copy/Paste menu is a private ContextMenu subclass the implicit style does not reach
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((o, _) =>
        {
            if (o is ContextMenu m && ReferenceEquals(m.LayoutTransform, Transform.Identity)) m.LayoutTransform = UiSize;
        }));
        ApplyTheme(Settings.Current);
        try { LeLicence.Current = Settings.Current.LeLicenceJson() is { } le ? LeLicence.Parse(le) : null; }
        catch (System.IO.InvalidDataException) { LeLicence.Current = null; } // shown as not valid in Tools › LE plugins

        var window = new MainWindow();
        window.Show();

        // Path arguments open in turn (several investigation cases side by side); a reader shipped beside a portable case
        // zip opens that zip by itself.
        string[] start = e.Args.Length > 0 ? e.Args : PortableCase.FindBeside(AppContext.BaseDirectory) is { } zip ? [zip] : [];
        OpenAll(window.ViewModel, start);
    }

    /// <summary>The look chosen in the settings, read at startup: Classic (LEXIS's own, as it always was) or Modern, light or
    /// dark, on Windows 11's Fluent controls. The palette goes in first: Theme.xaml and the views take its colours.</summary>
    void ApplyTheme(Settings st)
    {
        var palette = Themes.Palette(st.Theme, st.ThemeMode);
#pragma warning disable WPF0001 // Fluent (ThemeMode) is marked for evaluation in this WPF
        if (palette != Themes.Classic) ThemeMode = palette == Themes.ModernDark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        _modern = palette != Themes.Classic;
        foreach (var file in new[] { $"Themes/{palette}.xaml", "Theme.xaml", "Views/ViewTemplates.xaml" })
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/AleappReader;component/" + file) });
    }

    /// <summary>Task 143-144: the sizes chosen in the settings. Every window's content is laid out larger by <see cref="UiSize"/>
    /// (<see cref="Enlarge"/>), and with it its drop-down lists and submenus (their popup takes the scale of the control that
    /// opens it); context menus and tooltips, whose popup has no parent, by the "UiScale" style of Theme.xaml; the icons
    /// (the "Icon" style and the glyphs beside text) by the "IconScale" resource besides. WPF draws text and icons as vectors at the size they end up: nothing is blurred; the thumbnails are pictures,
    /// drawn from their decoded size. Applied at once to what is open.</summary>
    public static readonly ScaleTransform UiSize = new(1, 1);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object> Grown = new();

    public static void ApplySizes(Settings st)
    {
        var (ui, icon) = (Math.Clamp(st.TextScale, 100, 200) / 100.0, Math.Clamp(st.IconScale, 100, 200) / 100.0);
        (UiSize.ScaleX, UiSize.ScaleY) = (ui, ui);
        // the application's resources freeze the transforms they hold, so each change puts new ones there; the views take
        // them through DynamicResource. UiScale: context menus and tooltips (Theme.xaml), whose popup has no visual parent
        Current.Resources["IconScale"] = new ScaleTransform(icon, icon);
        Current.Resources["UiScale"] = new ScaleTransform(ui, ui);
    }

    static void Enlarge(object sender, RoutedEventArgs e)
    {
        if (sender is Window { Content: FrameworkElement c } w)
        {
            if (!ReferenceEquals(c.LayoutTransform, Transform.Identity)) return;
            c.LayoutTransform = UiSize;
            // a dialog of fixed size grows with what it holds, within the screen it opens on; in Modern, whose controls take more
            // room, one taller or wider than that screen fits it at any size (Task 176); the main window is the examiner's to size
            var ui = UiSize.ScaleX;
            if ((ui > 1 || _modern) && w != Current.MainWindow && w.SizeToContent == SizeToContent.Manual && w.WindowState == WindowState.Normal && Grown.TryAdd(w, w))
            {
                var area = WorkArea(w);
                var (width, height) = (Math.Min(w.ActualWidth * ui, area.Width), Math.Min(w.ActualHeight * ui, area.Height));
                w.Left = Math.Clamp(w.Left - (width - w.ActualWidth) / 2, area.Left, area.Right - width);
                w.Top = Math.Clamp(w.Top - (height - w.ActualHeight) / 2, area.Top, area.Bottom - height);
                (w.Width, w.Height) = (width, height);
            }
        }
    }

    static bool _modern;

    /// <summary>The work area of the monitor the window is on, in its units; the primary screen's when Windows does not say.</summary>
    static Rect WorkArea(Window w)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */), ref info)
            || PresentationSource.FromVisual(w)?.CompositionTarget is not { } target)
            return SystemParameters.WorkArea;
        var m = target.TransformFromDevice;
        return new Rect(m.Transform(new Point(info.Work.Left, info.Work.Top)), m.Transform(new Point(info.Work.Right, info.Work.Bottom)));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct Box { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Box Monitor, Work; public uint Flags; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    // no other LEXIS of any version, nor an engine. ponytail: by name, the only mark an older version has; an MCP bridge of
    // LEXIS counts too, so the sweep waits for a start without one
    static bool Alone()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var running = System.Diagnostics.Process.GetProcesses();
        try
        {
            return !running.Any(p => p.Id != self.Id && (p.ProcessName == self.ProcessName
                || p.ProcessName.StartsWith("LEXIS", StringComparison.OrdinalIgnoreCase) || p.ProcessName.StartsWith("AleappReader", StringComparison.OrdinalIgnoreCase)
                || p.ProcessName.Equals("aleapp", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("ileapp", StringComparison.OrdinalIgnoreCase)));
        }
        finally { foreach (var p in running) p.Dispose(); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TempWork.End(); // this LEXIS's whole temporary folder, the copies a window still open kept at the last close included
        base.OnExit(e);
    }

    /// <summary>Starts LEXIS again with these cases, then closes this one (which asks first if a job is running).</summary>
    public static void Restart(IReadOnlyList<string> cases)
    {
        if (Environment.ProcessPath is not { } exe) return;
        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var c in cases) start.ArgumentList.Add(c);
        Current.MainWindow?.Close();
        if (Current.MainWindow is { IsLoaded: true }) return; // closing was cancelled
        System.Diagnostics.Process.Start(start)?.Dispose();
    }

    static async void OpenAll(ViewModels.MainViewModel vm, IEnumerable<string> paths)
    {
        foreach (var p in paths) await vm.OpenCaseAsync(p);
    }

    /// <summary>LEXIS as a read-only MCP server on stdio for the Claude CLI: no window, the case opened read-only, every
    /// tool answer logged in the case's AI base (its _reader_ai.db, or one of LEXIS's own in %LOCALAPPDATA%). Refused
    /// unless the AI settings allow the Claude CLI; other programs go through the server inside the open LEXIS.</summary>
    static int RunMcp(string manifest, string db, string run, bool mask)
    {
        // the client shows stderr in its log: say why the server ends
        if (run.StartsWith(McpServer.ExternalRun, StringComparison.Ordinal))
        {
            Console.Error.WriteLine("LEXIS: this configuration is from an older LEXIS. Add LEXIS again from AI settings › MCP for other programs.");
            return 3;
        }
        if (!Settings.Current.Ai.ClaudeAllowed) { Console.Error.WriteLine("LEXIS: the Claude CLI is not allowed in LEXIS's AI settings."); return 3; }
        try
        {
            using var s = CaseSession.Open(manifest);
            if (!AiStore.Allowed(s, db)) { Console.Error.WriteLine("LEXIS: --ai-db is not this case's AI base: " + db); return 2; }
            using var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
            using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
            var store = new AiStore(db);
            var server = new McpServer(s, store, run) { Masking = mask ? new(() => Pseudonymizer.For(s, store), LazyThreadSafetyMode.PublicationOnly) : null };
            Task.Run(() => server.Run(input, output)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception e) // no window to show it in: the client sees the server end, and why on stderr
        {
            Console.Error.WriteLine($"LEXIS: cannot serve {manifest}: {e.Message}");
            return 1;
        }
    }

    /// <summary>For an MCP client that only starts servers on stdio: no window, no case opened here, every message passed
    /// to the MCP server of the LEXIS that is open.</summary>
    static int RunBridge()
    {
        var ai = Settings.Current.Ai;
        if (ai.McpSecret == "") { Console.Error.WriteLine("LEXIS: the MCP server has never been turned on. Turn it on in LEXIS › AI settings › MCP for other programs."); return 3; }
        using var input = new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false));
        Task.Run(() => McpHttpServer.Bridge(input, output, ai.McpUrl)).GetAwaiter().GetResult();
        return 0;
    }

    /// <summary>Right-click on any text that has no menu of its own (labels, headers, values): "Copy" puts it on the clipboard.
    /// Text boxes keep their own menu, record grids and lists theirs.</summary>
    /// <summary>The wheel over a list that cannot scroll (its height not limited, or everything already shown) scrolls
    /// what holds it instead: WPF's lists take the wheel even when they have nothing to scroll.</summary>
    static void WheelToPage(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ItemsControl c || VisualTreeHelper.GetChildrenCount(c) == 0) return;
        if (Own(c) is { ScrollableHeight: > 0 }) return;
        if (VisualTreeHelper.GetParent(c) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = c });

        static ScrollViewer? Own(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                if (VisualTreeHelper.GetChild(d, i) is var child && (child as ScrollViewer ?? Own(child)) is { } sv) return sv;
            return null;
        }
    }

    static void CopyText(object sender, MouseButtonEventArgs e)
    {
        var o = e.OriginalSource as DependencyObject;
        while (o is TextElement t) o = t.Parent; // a run or a link inside the text
        if (o is not TextBlock tb || string.IsNullOrWhiteSpace(tb.Text)) return;
        for (var p = (DependencyObject?)tb; p is not null; p = p is Visual ? VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p))
            if (p is FrameworkElement { ContextMenu: not null } or ButtonBase or TextBoxBase) return;
        var copy = new MenuItem { Header = Core.Loc.T("Copy") };
        copy.Click += (_, _) => Clipboard.SetText(tb.Text);
        _ = new ContextMenu { Items = { copy }, PlacementTarget = tb, IsOpen = true };
        e.Handled = true;
    }

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // the box shows only the message: the stack goes to LEXIS-errors.log beside the exe, to find where it came from
        ErrorLog.Write("Unexpected error", null, e.Exception);
        MessageBox.Show(e.Exception.Message, "LEXIS", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
