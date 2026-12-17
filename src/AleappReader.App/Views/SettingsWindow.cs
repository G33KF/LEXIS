using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AleappReader.App.Views;

/// <summary>The case tree, tabs, the tags offered in menus with their keyboard shortcuts, and OCR.</summary>
public static class SettingsWindow
{
    /// <summary>The language, the date format or the theme changed in the last save: they apply when LEXIS starts again.</summary>
    public static bool Restart { get; private set; }

    /// <summary>True when the settings were saved.</summary>
    public static bool Show(Window owner)
    {
        Restart = false;
        var rows = new StackPanel();
        void AddRow(string tag, string shortcut)
        {
            var name = new TextBox { Text = tag, Width = 200, Margin = new Thickness(0, 0, 8, 0) };
            var key = new TextBox { Text = shortcut, Width = 140, IsReadOnly = true, Margin = new Thickness(0, 0, 8, 0),
                ToolTip = Core.Loc.T("Press the keys (e.g. Ctrl+1). Backspace clears.") };
            key.PreviewKeyDown += (_, e) =>
            {
                e.Handled = true;
                var k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k is Key.Back or Key.Delete) { key.Text = ""; return; }
                if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.Tab) return;
                try { key.Text = new KeyGesture(k, Keyboard.Modifiers).GetDisplayStringForCulture(System.Globalization.CultureInfo.InvariantCulture); }
                catch (NotSupportedException) { key.Text = ""; } // a letter without Ctrl/Alt is typing, not a shortcut
            };
            var remove = new Button { Content = Core.Loc.T("Remove"), Padding = new Thickness(8, 2, 8, 2) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            remove.Click += (_, _) => rows.Children.Remove(row);
            row.Children.Add(name);
            row.Children.Add(key);
            row.Children.Add(remove);
            rows.Children.Add(row);
        }
        var st = Settings.Current;
        var language = new ComboBox { ItemsSource = Core.Loc.Languages.Select(l => l.Name).ToList(), Width = 140,
            SelectedIndex = Math.Max(0, Core.Loc.Languages.ToList().FindIndex(l => l.Code == st.Language)) };
        string[] dateFormats = ["dd/MM/yyyy", "yyyy-MM-dd"];
        var dateFormat = new ComboBox { ItemsSource = dateFormats.Select(f => new DateTime(2026, 6, 21).ToString(f, System.Globalization.CultureInfo.InvariantCulture)).ToList(),
            Width = 140, SelectedIndex = Math.Max(0, Array.IndexOf(dateFormats, st.DateFormat)) };
        string[] themes = ["classic", "modern"], modes = ["light", "dark"];
        var theme = new ComboBox { ItemsSource = new[] { Core.Loc.T("Classic"), Core.Loc.T("Modern") }, Width = 140,
            SelectedIndex = Themes.Palette(st.Theme, st.ThemeMode) == Themes.Classic ? 0 : 1,
            ToolTip = Core.Loc.T("Classic: LEXIS's own look. Modern: Windows 11's controls, light or dark.") };
        var mode = new ComboBox { ItemsSource = new[] { Core.Loc.T("Light"), Core.Loc.T("Dark") }, Width = 140,
            SelectedIndex = Themes.Palette("modern", st.ThemeMode) == Themes.ModernDark ? 1 : 0, IsEnabled = theme.SelectedIndex == 1 };
        theme.SelectionChanged += (_, _) => mode.IsEnabled = theme.SelectedIndex == 1;
        int[] sizes = [100, 110, 125, 150, 175, 200];
        ComboBox Size(int now, string tip) => new() { ItemsSource = sizes.Select(x => $"{x} %").ToList(), Width = 140, ToolTip = tip,
            SelectedIndex = Math.Max(0, Array.IndexOf(sizes, sizes.LastOrDefault(x => x <= now, 100))) };
        var textSize = Size(st.TextScale, Core.Loc.T("Text, icons and every element of the interface, menus and lists included; drawn at that size, as sharp as at 100 %"));
        var iconSize = Size(st.IconScale, Core.Loc.T("The icons only, larger still than the text size gives them"));
        var byApp = new CheckBox { Content = Core.Loc.T("Show \"Data by application\""), IsChecked = st.ShowApps, Margin = new Thickness(0, 0, 0, 4),
            ToolTip = Core.Loc.T("Each app's artifacts (e.g. WeChat messages, contacts and moments) together under Data by application, above Analyzed Data, in addition to the categories") };
        var leappGroups = new CheckBox { Content = Core.Loc.T("Use LEAPP group logics"), IsChecked = st.LeappGroups, Margin = new Thickness(0, 0, 0, 4),
            ToolTip = Core.Loc.T("Analyzed Data shows the categories of the ALEAPP/iLEAPP report (e.g. Messaging › WhatsApp - Messages) instead of LEXIS's groups; the other views do not change") };
        var single = new CheckBox { Content = Core.Loc.T("Use single navigation tab"), IsChecked = st.SingleNavigationTab, Margin = new Thickness(0, 0, 0, 4),
            ToolTip = Core.Loc.T("Whatever is opened from the tree shows in one tab, which takes the place of the view before") };
        var grouped = new CheckBox { Content = Core.Loc.T("Use navigation group tabs"), IsChecked = st.NavigationGroupTabs, Margin = new Thickness(0, 0, 0, 4),
            ToolTip = Core.Loc.T("One tab for each group of the tree (e.g. Analyzed Data › Calls): what is opened inside a group shows in that group's tab") };
        single.Checked += (_, _) => grouped.IsChecked = false; // one or the other; neither: a tab for each view
        grouped.Checked += (_, _) => single.IsChecked = false;
        foreach (var t in st.Tags) AddRow(t, st.TagShortcuts.GetValueOrDefault(t) ?? "");
        // OCR: the languages Tesseract reads, the one Windows reads, and the limits of a file
        var langs = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var l in Core.TesseractOcr.Languages)
            langs.Children.Add(new CheckBox { Content = l, IsChecked = st.Ocr.Languages.Contains(l), Margin = new Thickness(0, 0, 10, 4) });
        var windowsLangs = OcrJobs.WindowsLanguages;
        var winLang = new ComboBox { ItemsSource = new[] { "" }.Concat(windowsLangs).ToList(), SelectedItem = windowsLangs.Contains(st.Ocr.WindowsLanguage) ? st.Ocr.WindowsLanguage : "",
            Width = 140, ToolTip = Core.Loc.T("Empty: the first of your Windows languages it can read") };
        var maxMb = new TextBox { Text = st.Ocr.MaxMegabytes.ToString(), Width = 60 };
        var maxPages = new TextBox { Text = st.Ocr.MaxPages.ToString(), Width = 60 };
        StackPanel Line(params UIElement[] e)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var x in e) p.Children.Add(x);
            return p;
        }
        TextBlock Label(string t) => new() { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

        var add = new Button { Content = Core.Loc.T("Add tag"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 2, 8, 2) };
        add.Click += (_, _) => AddRow("", "");
        var save = new Button { Content = Core.Loc.T("Save"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Core.Loc.T("Cancel"), IsCancel = true, MinWidth = 80 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Interface"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(Line(Label(Core.Loc.T("Language")), language));
        panel.Children.Add(Line(Label(Core.Loc.T("Dates")), dateFormat));
        panel.Children.Add(Line(Label(Core.Loc.T("Theme")), theme, new TextBlock { Width = 12 }, mode));
        panel.Children.Add(Line(Label(Core.Loc.T("Text size")), textSize, new TextBlock { Width = 12 }, Label(Core.Loc.T("Icon size")), iconSize));
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Language, dates and theme are applied when LEXIS starts again; the sizes at once. The data of the report is always shown as it is."),
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Case tree"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(byApp);
        panel.Children.Add(leappGroups);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("An app is recognised by the data folder on the device its artifacts were read from."),
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Tabs"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(single);
        panel.Children.Add(grouped);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("With neither, each view opens in a tab of its own."),
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 14) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Tags and shortcuts"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("A shortcut tags the selected records of the focused table, or the record in the details pane."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(rows);
        panel.Children.Add(add);
        panel.Children.Add(new TextBlock { Text = "OCR", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Offline, from the right-click of a picture or PDF, or by itself when a case opens. Tesseract (in LEXIS) reads these languages:"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(langs);
        panel.Children.Add(Line(Label(Core.Loc.T("Windows OCR language")), winLang,
            new TextBlock { Text = windowsLangs.Count == 0 ? "  " + Core.Loc.T("none installed in Windows") : "", Foreground = System.Windows.Media.Brushes.Gray, VerticalAlignment = VerticalAlignment.Center }));
        panel.Children.Add(Line(Label(Core.Loc.T("Files up to (MB)")), maxMb, Label("   " + Core.Loc.T("PDF pages up to")), maxPages));
        var (autoOcr, autoAudio) = AutoChoices(st);
        panel.Children.Add(autoOcr);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Audio"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        panel.Children.Add(autoAudio);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Maps"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Backgrounds for the map that work without internet: a region downloaded, or a map file you already have."),
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0, 0, 0, 6) });
        var maps = new Button { Content = Core.Loc.T("Offline maps…"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 2, 8, 2) };
        panel.Children.Add(maps);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Error log"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        var detailedLog = new CheckBox { Content = Core.Loc.T("Write the exception details"), IsChecked = st.DetailedErrorLog, Margin = new Thickness(0, 0, 0, 4) };
        panel.Children.Add(detailedLog);
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("LEXIS-errors.log, beside the exe, keeps what failed and its message; with the details, also where in the code it failed and the processing log."),
            TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Gray });
        // wide and tall enough to read without scrolling much; Save and Cancel stay in sight below the scrolled settings
        panel.Margin = new Thickness(24, 16, 24, 8);
        buttons.Margin = new Thickness(24, 8, 24, 16);
        var body = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var w = new Window
        {
            Title = Core.Loc.T("Settings"), Content = body, FontSize = 13.5,
            Width = 820, MinWidth = 600, MinHeight = 400, SizeToContent = SizeToContent.Height, MaxHeight = SystemParameters.WorkArea.Height * 0.9, Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.CanResize,
        };
        maps.Click += (_, _) => OfflineMapsWindow.Run(w, null);
        save.Click += (_, _) =>
        {
            var pairs = rows.Children.OfType<StackPanel>()
                .Select(r => (Tag: ((TextBox)r.Children[0]).Text.Trim(), Key: ((TextBox)r.Children[1]).Text.Trim()))
                .Where(p => p.Tag != "").DistinctBy(p => p.Tag, StringComparer.OrdinalIgnoreCase).ToList();
            if (pairs.Count == 0) { MessageBox.Show(w, Core.Loc.T("Keep at least one tag."), Core.Loc.T("Settings")); return; }
            var clash = pairs.Where(p => p.Key != "").GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (clash is not null) { MessageBox.Show(w, Core.Loc.T("{0} is used by more than one tag.", clash.Key), Core.Loc.T("Settings")); return; }
            st.Tags = [.. pairs.Select(p => p.Tag)];
            st.TagShortcuts = pairs.Where(p => p.Key != "").ToDictionary(p => p.Tag, p => p.Key);
            if (!int.TryParse(maxMb.Text, out var mb) || mb < 1 || !int.TryParse(maxPages.Text, out var pages) || pages < 1)
            { MessageBox.Show(w, Core.Loc.T("The OCR limits are whole numbers from 1."), Core.Loc.T("Settings")); return; }
            var chosen = langs.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Content).ToList();
            if (chosen.Count == 0) { MessageBox.Show(w, Core.Loc.T("Keep at least one OCR language."), Core.Loc.T("Settings")); return; }
            (st.Ocr.Languages, st.Ocr.WindowsLanguage, st.Ocr.MaxMegabytes, st.Ocr.MaxPages) = (chosen, winLang.SelectedItem as string ?? "", mb, pages);
            st.ShowApps = byApp.IsChecked == true;
            st.LeappGroups = leappGroups.IsChecked == true;
            st.DetailedErrorLog = detailedLog.IsChecked == true;
            // a box disabled because whisper.cpp is missing now keeps the choice made
            (st.Ocr.AutoOcr, st.BackgroundTranscription) = (autoOcr.IsChecked == true, autoAudio.IsEnabled ? autoAudio.IsChecked == true : st.BackgroundTranscription);
            (st.SingleNavigationTab, st.NavigationGroupTabs) = (single.IsChecked == true, grouped.IsChecked == true);
            var (code, format) = (Core.Loc.Languages[Math.Max(0, language.SelectedIndex)].Code, dateFormats[Math.Max(0, dateFormat.SelectedIndex)]);
            var (look, shade) = (themes[Math.Max(0, theme.SelectedIndex)], modes[Math.Max(0, mode.SelectedIndex)]);
            Restart = code != st.Language || format != st.DateFormat
                || Themes.Palette(look, shade) != Themes.Palette(st.Theme, st.ThemeMode);
            (st.Language, st.DateFormat, st.Theme, st.ThemeMode) = (code, format, look, shade);
            (st.TextScale, st.IconScale) = (sizes[Math.Max(0, textSize.SelectedIndex)], sizes[Math.Max(0, iconSize.SelectedIndex)]);
            App.ApplySizes(st); // at once, on what is open
            st.Save();
            w.DialogResult = true;
        };
        return w.ShowDialog() == true;
    }

    /// <summary>The two "by itself when a case opens" boxes (Task 102), also in the processing window: the transcription one
    /// disabled, with the reason, while whisper.cpp is not ready.</summary>
    internal static (CheckBox Ocr, CheckBox Audio) AutoChoices(Settings st)
    {
        var ocr = new CheckBox { Content = Core.Loc.T("Read the pictures and PDFs not yet read when a case opens (Tesseract, in the background)"),
                                 IsChecked = st.Ocr.AutoOcr, Margin = new Thickness(0, 6, 0, 0) };
        var why = AutoJobs.WhisperProblem();
        var audio = new CheckBox { Content = Core.Loc.T("Transcribe the audio not yet transcribed when a case opens (whisper.cpp, in the background)"),
                                   IsChecked = why is null && st.BackgroundTranscription, IsEnabled = why is null,
                                   ToolTip = why ?? Core.Loc.T("On this machine: nothing leaves it. A transcription already there is never redone."), };
        ToolTipService.SetShowOnDisabled(audio, true);
        return (ocr, audio);
    }
}
