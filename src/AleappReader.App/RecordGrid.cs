using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AleappReader.App.ViewModels;
using AleappReader.App.Views;
using AleappReader.Core;

namespace AleappReader.App;

/// <summary>A record shown in a grid: an artifact row or a timeline event.</summary>
public sealed record RecordItem(ArtifactInfo Artifact, long RowId, IReadOnlyList<ColumnInfo> Columns, object?[] Values, string Text);

/// <summary>
/// Right-click menu (Tags ▸, check, details, copy, export), double-click for the full record, and the target of the tag
/// shortcuts, for any grid of records (artifact tables, timeline).
/// </summary>
public static class RecordGrid
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(RecordGrid), new PropertyMetadata(false, OnEnabled));
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);
    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

    static MainViewModel Main => ((MainWindow)Application.Current.MainWindow).ViewModel;

    static void OnEnabled(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ListBox l && e.NewValue is true) // chat bubbles, gallery tiles
        {
            l.ContextMenu = new ContextMenu();
            l.ContextMenu.Opened += (_, _) => BuildList(l);
            l.PreviewMouseRightButtonDown += (_, a) =>
            {
                if (a.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(l, o) is ListBoxItem { IsSelected: false } item)
                    l.SelectedItem = item.DataContext;
            };
            l.PreviewKeyDown += (_, a) => a.Handled |= a.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && ToggleChecks(l.DataContext, l.SelectedItems);
            l.MouseDoubleClick += (_, a) =>
            {
                if (l.DataContext is GalleryViewModel gv && a.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(l, o) is ListBoxItem { DataContext: GalleryItem g })
                    gv.Open(g);
            };
            return;
        }
        if (d is not DataGrid g || e.NewValue is not true) return;
        g.ContextMenu = new ContextMenu();
        g.ContextMenu.Opened += (_, _) => Build(g);
        // right-click acts on the row under the mouse unless it is already part of the selection
        g.PreviewMouseRightButtonDown += (_, a) =>
        {
            if (a.OriginalSource is DependencyObject o && ItemsControl.ContainerFromElement(g, o) is DataGridRow { IsSelected: false } row)
                g.SelectedItem = row.Item;
        };
        g.MouseDoubleClick += (_, a) =>
        {
            if (a.OriginalSource is not DependencyObject o || ItemsControl.ContainerFromElement(g, o) is not DataGridRow row) return;
            if (g.DataContext is ViewModels.ArtifactViewModel { CanOpenChat: true } chats) chats.OpenChatCommand.Execute(null); // a chat list opens the chat
            else if (Of(g, row.Item) is { } r) RecordWindow.Show(Main, r);
        };
        // Ctrl+A would read every row of the view to select it; "Check all" marks a whole view instead.
        g.PreviewKeyDown += (_, a) => a.Handled |= a.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control ||
            a.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && a.OriginalSource is not TextBox && ToggleChecks(g.DataContext, g.SelectedItems);
        g.SelectionChanged += (_, _) => { if (g.SelectedItem is { } it && g.SelectedItems.Count == 1) g.ScrollIntoView(it); };
    }

    /// <summary>Space: the selected items' boxes are checked, or unchecked when all of them already are.</summary>
    static bool ToggleChecks(object? context, System.Collections.IList selected)
    {
        var items = selected.Cast<object>().ToList();
        switch (context)
        {
            case ArtifactViewModel vm when items.OfType<GridRow>().Where(r => !r.IsPlaceholder).ToList() is { Count: > 0 } rows:
                vm.Check(rows.Select(r => r.RowId), !rows.All(r => r.IsChecked));
                return true;
            case ChatViewModel c when items.OfType<MessageItem>().Select(m => m.RowId).Concat(items.OfType<GridRow>().Select(r => r.RowId)).ToList() is { Count: > 0 } ids:
                c.Check(ids, !ids.All(c.CheckedIds.Contains));
                return true;
            case ArtifactViewModel vm when items.OfType<GalleryItem>().ToList() is { Count: > 0 } tiles:
                vm.Check(tiles.Select(t => t.RowId), !tiles.All(t => t.IsChecked));
                return true;
            case GalleryViewModel when items.OfType<GalleryItem>().ToList() is { Count: > 0 } tiles:
                var on = !tiles.All(t => t.IsChecked);
                tiles.ForEach(t => t.IsChecked = on);
                return true;
            default:
                return false;
        }
    }

    static RecordItem? Of(DataGrid g, object? item) => item switch
    {
        GridRow { IsPlaceholder: false } r when g.DataContext is ArtifactViewModel vm =>
            new(vm.Artifact, r.RowId, vm.Columns, r.Raw, string.Join("\t", r.Cells)),
        GridRow r when g.DataContext is ChatViewModel c =>
            new(c.Artifact, r.RowId, c.Columns, r.Raw, string.Join("\t", r.Cells)),
        TimelineEvent { IsPlaceholder: false } e =>
            new(e.Artifact, e.RowId, e.Columns, e.Values, $"{(e.DeviceLabel != "" ? e.DeviceLabel + "\t" : "")}{e.Timestamp}\t{e.Activity}\t{e.EventType}\t{e.Summary}"),
        _ => null,
    };

    /// <summary>The selected records; a selected chat of a chat list stands for all its messages.</summary>
    public static List<RecordItem> Selected(DataGrid g) => g.DataContext is ConversationViewModel
        ? [.. g.SelectedItems.OfType<ConversationItem>().SelectMany(c => Messages(c.Artifact!, c.Columns, c.Messages))]
        : g.SelectedItems.Cast<object>().Select(i => Of(g, i)).OfType<RecordItem>().ToList();

    static IEnumerable<RecordItem> Messages(ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, IEnumerable<MessageItem> msgs) =>
        msgs.Select(m => new RecordItem(a, m.RowId, cols, m.Raw, $"{m.Time}\t{m.Sender}\t{m.Text}"));

    /// <summary>The records selected where the keyboard focus is: a record grid, a chat list, or chat bubbles.</summary>
    public static List<RecordItem> FocusedRecords()
    {
        for (var o = Keyboard.FocusedElement as DependencyObject; o is not null; o = o is Visual ? VisualTreeHelper.GetParent(o) : null)
        {
            if (o is DataGrid g && GetEnabled(g)) return Selected(g);
            if (o is ListBox { DataContext: ChatViewModel c } l && GetEnabled(l))
                return [.. Messages(c.Artifact, c.Columns, c.Chat.Messages.Where(l.SelectedItems.OfType<MessageItem>().ToHashSet().Contains))];
            // media tiles: an artifact's stand for their records (the gallery's tag the files: FocusedGallery)
            if (o is ListBox { DataContext: ArtifactViewModel av } t && GetEnabled(t))
                return [.. t.SelectedItems.OfType<GalleryItem>().Where(i => i.RowId >= 0).Select(i => i.RowId).Distinct()
                    .Select(id => new RecordItem(av.Artifact, id, av.Columns, [], ""))];
        }
        return [];
    }

    /// <summary>The gallery tiles selected where the keyboard focus is, when it is in the gallery.</summary>
    public static (GalleryViewModel View, List<GalleryItem> Items)? FocusedGallery()
    {
        for (var o = Keyboard.FocusedElement as DependencyObject; o is not null; o = o is Visual ? VisualTreeHelper.GetParent(o) : null)
            if (o is ListBox { DataContext: GalleryViewModel gv } l && GetEnabled(l)) return (gv, l.SelectedItems.OfType<GalleryItem>().ToList());
        return null;
    }

    static void Build(DataGrid g)
    {
        var menu = g.ContextMenu!;
        menu.Items.Clear();
        if (Derived(g) is { } derived) { menu.Items.Add(derived); return; } // derived positions are not records: "Get address" only
        var recs = Selected(g);
        if (recs.Count == 0) { menu.Items.Add(new MenuItem { Header = Core.Loc.T("Select records first"), IsEnabled = false }); return; }
        var n = recs.Count;
        var main = Main;
        menu.Items.Add(TagsMenu(tag => main.SetTag(recs.Select(r => (r.Artifact, r.RowId)), tag, true)));
        if (g.DataContext is ArtifactViewModel vm)
        {
            Add(menu, Core.Loc.T("Check {0} record(s)", n), () => vm.Check(recs.Select(r => r.RowId), true));
            Add(menu, Core.Loc.T("Uncheck {0} record(s)", n), () => vm.Check(recs.Select(r => r.RowId), false));
        }
        if (g.DataContext is ChatViewModel cv)
        {
            Add(menu, Core.Loc.T("Check {0} message(s)", n), () => cv.Check(recs.Select(r => r.RowId), true));
            Add(menu, Core.Loc.T("Uncheck {0} message(s)", n), () => cv.Check(recs.Select(r => r.RowId), false));
        }
        if (g.DataContext is ConversationViewModel one && g.SelectedItems.OfType<ConversationItem>().ToList() is [var chat])
            menu.Items.Add(AiLater(main, one.Session, Core.Loc.T("Reading the whole chat…"), () => one.WholeChat(chat)));
        else if (main.SessionOf(recs[0].Artifact) is { } s)
        {
            var mine = recs.Where(r => main.SessionOf(r.Artifact) == s).ToList(); // one device per AI run
            var tr = g.DataContext switch { ArtifactViewModel a => a.Translation, ChatViewModel c => c.Translation, _ => null };
            menu.Items.Add(AiMenu(main, s, new AiScope($"{mine.Count:N0} selected records" + (mine.All(r => r.Artifact == mine[0].Artifact) ? $" of {mine[0].Artifact.Name}" : ""),
                [.. mine.GroupBy(r => r.Artifact).Select(x => new AiSelection(x.Key, x.Select(r => r.RowId).ToList()))], []), tr));
        }
        if (main.SessionOf(recs[0].Artifact) is { } own) // one device per run, like the AI
        {
            var mine = recs.Where(r => main.SessionOf(r.Artifact) == own).ToList();
            // a chat list: the positions its messages share (MessageItem.Location, also when joined from another artifact)
            var messages = g.DataContext is ConversationViewModel
                ? g.SelectedItems.OfType<ConversationItem>().SelectMany(c => c.Messages.Select(m => (A: c.Artifact!, M: m))).ToList() : null;
            menu.Items.Add(AddressItem(main, own, () => messages is null ? mine.Select(PointOf) : messages.Select(x => Shared(x.A, x.M))));
        }
        menu.Items.Add(new Separator());
        if (g.DataContext is ConversationViewModel chats)
        {
            Add(menu, Core.Loc.T("Open chat"), () => chats.OpenChatCommand.Execute(null), Core.Loc.T("Double-click"));
            Add(menu, Core.Loc.T("Export chat as HTML…"), () => chats.ExportChatCommand.Execute(null));
            Add(menu, Core.Loc.T("Copy {0} message(s)", n), () => Clipboard.SetText(string.Join(Environment.NewLine, recs.Select(r => r.Text))));
            return;
        }
        Add(menu, Core.Loc.T("Show all details…"), () => RecordWindow.Show(main, recs[0]), Core.Loc.T("Double-click"));
        if (n == 1 && main.SessionOf(recs[0].Artifact) is { } coeOn)
        {
            Add(menu, Core.Loc.T("Open COE on this…"), () => main.OpenCoeOnRecord(coeOn, recs[0].Artifact, recs[0].RowId));
            CoeOnFiles(menu, main, coeOn, recs[0].Columns, recs[0].Values);
            CoeOnPlaceAndApp(menu, main, coeOn, recs[0].Artifact, recs[0].Columns, recs[0].Values);
            CoeOnValue(menu, main, coeOn, recs[0].Columns, recs[0].Values);
        }
        if (g.DataContext is TimelineViewModel) Add(menu, Core.Loc.T("Open in its artifact"), () => main.NavigateTo(recs[0].Artifact, null, recs[0].RowId));
        Add(menu, Core.Loc.T("Copy {0} record(s)", n), () => Clipboard.SetText(string.Join(Environment.NewLine, recs.Select(r => r.Text))), "Ctrl+C");
        if (EvidenceOrigin.RecordedSources(recs[0].Artifact) is { Length: > 0 } sources && recs.All(r => r.Artifact == recs[0].Artifact))
            Add(menu, Core.Loc.T("Export data source…"), () => _ = main.Details.ExportSourceFiles(main.SessionOf(recs[0].Artifact), recs[0].Artifact.Name, sources));
        if (g.DataContext is ArtifactViewModel av)
            Add(menu, av.HasConversation ? Core.Loc.T("Export {0} message(s) as HTML chat…", n) : Core.Loc.T("Export {0} record(s)…", n),
                () => _ = av.ExportRows(recs.Select(r => r.RowId).ToList(), $"{n} selected records"));
    }

    /// <summary>Right-click on chat bubbles (tags, check, OCR, AI, copy) or gallery tiles (check, OCR, AI, copy the names).</summary>
    static void BuildList(ListBox l)
    {
        var menu = l.ContextMenu!;
        menu.Items.Clear();
        var main = Main;
        if (l.DataContext is ChatViewModel c && l.SelectedItems.OfType<MessageItem>().ToHashSet() is var sel && c.Chat.Messages.Where(sel.Contains).ToList() is { Count: > 0 } msgs)
        {
            var ids = msgs.Select(m => m.RowId).ToList();
            var n = ids.Count;
            menu.Items.Add(TagsMenu(tag => main.SetTag(ids.Select(id => (c.Artifact, id)), tag, true)));
            Add(menu, Core.Loc.T("Check {0} message(s)", n), () => c.Check(ids, true));
            Add(menu, Core.Loc.T("Uncheck {0} message(s)", n), () => c.Check(ids, false));
            // offline OCR whatever the AI state: the AI's own OCR is only one more way, in its submenu
            if (msgs.SelectMany(m => m.Media).Where(m => m.IsImage && m.Exists).DistinctBy(m => m.RefId).ToList() is { Count: > 0 } pics)
            {
                menu.Items.Add(OcrJobs.Menu(e => _ = Ocr(main, c.Session, () => Task.FromResult(pics), e)));
                Origin(menu, main, c.Session, pics.Count, () => Task.FromResult(pics));
            }
            menu.Items.Add(AiMenu(main, c.Session, c.ScopeOf(msgs, "selected "), c.Translation));
            menu.Items.Add(AddressItem(main, c.Session, () => msgs.Select(m => Shared(c.Artifact, m))));
            if (msgs is [var picked])
            {
                Add(menu, Core.Loc.T("Open COE on this…"), () => main.OpenCoeOnRecord(c.Session, c.Artifact, picked.RowId));
                foreach (var file in picked.Media.DistinctBy(x => x.RefId).Take(3)) CoeOnFile(menu, main, c.Session, file);
                CoeOnPlaceAndApp(menu, main, c.Session, c.Artifact, c.Columns, picked.Raw);
                CoeOnValue(menu, main, c.Session, c.Columns, picked.Raw);
            }
            menu.Items.Add(new Separator());
            Add(menu, Core.Loc.T("Copy {0} message(s)", n), () => Clipboard.SetText(string.Join(Environment.NewLine, msgs.Select(m => $"{m.Time}\t{m.Sender}\t{m.Text}"))));
        }
        else if (l.DataContext is GalleryViewModel gv && l.SelectedItems.OfType<GalleryItem>().ToList() is { Count: > 0 } items)
        {
            var n = items.Count;
            menu.Items.Add(TagsMenu(tag => gv.TagFiles(items, tag)));
            // one entry (Task 152): it checks the files selected, or unchecks them when every one is checked already
            var allOn = items.All(i => i.IsChecked);
            Add(menu, (allOn, n) switch
            {
                (true, 1) => Core.Loc.T("Uncheck the file"),
                (false, 1) => Core.Loc.T("Check the file"),
                (true, _) => Core.Loc.T("Uncheck {0} file(s)", n),
                _ => Core.Loc.T("Check {0} file(s)", n),
            }, () => items.ForEach(i => i.IsChecked = !allOn));
            if (items.Where(i => i.Media.IsImage).Select(i => i.Media).ToList() is { Count: > 0 } pics)
            {
                menu.Items.Add(OcrJobs.Menu(e => _ = Ocr(main, gv.Session, () => gv.Readable(pics), e)));
                Origin(menu, main, gv.Session, pics.Count, () => gv.Readable(pics));
            }
            // files only in the extraction are copied out first, for the AI to read them
            menu.Items.Add(AiLater(main, gv.Session, Core.Loc.T("Reading the files…"),
                async () => new AiScope($"{n:N0} selected media files of the gallery", [], await gv.Readable(items.Select(i => i.Media)))));
            menu.Items.Add(AddressItem(main, gv.Session, () => items.Select(i => Exif(gv.Session, i.Media))));
            if (items is [var one]) CoeOnFile(menu, main, gv.Session, one.Media);
            menu.Items.Add(new Separator());
            Add(menu, Core.Loc.T("Copy {0} file name(s)", n), () => Clipboard.SetText(string.Join(Environment.NewLine, items.Select(i => i.Media.SourcePath ?? i.Media.Name))));
        }
        else if (l.DataContext is ArtifactViewModel av && l.SelectedItems.OfType<GalleryItem>().ToList() is { Count: > 0 } tiles)
        {
            var ids = tiles.Select(t => t.RowId).Distinct().ToList();
            var n = ids.Count;
            var s = main.SessionOf(av.Artifact);
            menu.Items.Add(TagsMenu(tag => main.SetTag(ids.Select(id => (av.Artifact, id)), tag, true)));
            Add(menu, Core.Loc.T("Check {0} record(s)", n), () => av.Check(ids, true));
            Add(menu, Core.Loc.T("Uncheck {0} record(s)", n), () => av.Check(ids, false));
            if (s is not null && tiles.Where(t => t.Media.IsImage && t.Media.Exists).Select(t => t.Media).DistinctBy(m => m.RefId).ToList() is { Count: > 0 } pics)
            {
                menu.Items.Add(OcrJobs.Menu(e => _ = Ocr(main, s, () => Task.FromResult(pics), e)));
                Origin(menu, main, s, pics.Count, () => Task.FromResult(pics));
            }
            if (s is not null)
                menu.Items.Add(AiMenu(main, s, new AiScope($"{tiles.Count:N0} selected media files of {av.Artifact.Name}", [], [.. tiles.Select(t => t.Media)]), null));
            if (s is not null) menu.Items.Add(AddressItem(main, s, () => Rows(s, av.Artifact, ids).Select(PointOf)));
            if (s is not null && tiles is [var tile]) CoeOnFile(menu, main, s, tile.Media);
            menu.Items.Add(new Separator());
            Add(menu, Core.Loc.T("Export {0} record(s)…", n), () => _ = av.ExportRows(ids, $"{n} selected records"));
            Add(menu, Core.Loc.T("Copy {0} file name(s)", tiles.Count), () => Clipboard.SetText(string.Join(Environment.NewLine, tiles.Select(i => i.Media.SourcePath ?? i.Media.Name))));
        }
        else menu.Items.Add(new MenuItem { Header = Core.Loc.T("Select items first"), IsEnabled = false });
    }

    /// <summary>"AI ▸" for what was right-clicked: records are translated (shown in place) or summarized; images described
    /// with their text read (OCR) or classified; audio transcribed; or the AI window opened on them for anything else.</summary>
    static MenuItem Off(MenuItem ai)
    {
        ai.Items.Clear();
        ai.IsEnabled = false;
        ai.Header = Core.Loc.T("AI (off: turn it on in AI settings)");
        return ai;
    }

    static MenuItem AiMenu(MainViewModel main, CaseSession s, AiScope scope, TranslationView? shown)
    {
        var ai = new MenuItem { Header = Core.Loc.T("AI") };
        if (!AiState.Instance.Enabled) return Off(ai);
        var st = AiState.Instance;
        // a job without a model is listed, disabled, so the examiner sees what AI settings would add
        void Job(bool ready, string header, Action act)
        {
            if (ready) Add(ai, header, act);
            else ai.Items.Add(new MenuItem { Header = header + " " + Core.Loc.T("(no model: AI settings)"), IsEnabled = false });
        }
        void Run(bool ready, string header, Func<AiViewModel, Task> job) => Job(ready, header, () => { if (main.OpenAi(s, scope) is { } vm) _ = job(vm); });
        if (scope.Records.Count > 0)
        {
            // what the artifact holds decides: a cookie is not translated, a single setting not summarized
            List<ArtifactInfo> arts = [.. scope.Records.Select(r => r.Artifact)];
            if (arts.Any(MacroCategories.Written))
                Job(st.Text, Core.Loc.T("Translate into {0}", Settings.Current.Ai.TranslateTo), () => _ = main.TranslateQuietly(s, scope, shown));
            if (MacroCategories.Summarizable(arts))
                Run(st.Text, Core.Loc.T("Summarize"), vm => vm.SummarizeCommand.ExecuteAsync(null));
            Run(st.Text, Core.Loc.T("Explain (every technical value)"), vm => vm.ExplainCommand.ExecuteAsync(null));
        }
        if (scope.Media.Count(m => m.IsImage) is > 0 and var images)
        {
            Run(st.Vision, Core.Loc.T("Describe and read the text (OCR) of {0} image(s)", images), vm => vm.DescribeImagesCommand.ExecuteAsync(null));
            Run(st.Vision, Core.Loc.T("Classify {0} image(s)", images), vm => vm.ClassifyImagesCommand.ExecuteAsync(null));
        }
        if (scope.Media.Count(m => m.Kind == "audio") is > 0 and var audio)
            Run(st.Audio, Core.Loc.T("Transcribe {0} audio file(s)", audio), vm => vm.TranscribeCommand.ExecuteAsync(null));
        if (scope.Media.Count(m => m.Kind == "video") is > 0 and var videos)
            Run(st.Video, videos == 1 ? Core.Loc.T("Analyze {0} video: frames and audio", videos) : Core.Loc.T("Analyze {0} videos: frames and audio", videos), vm => vm.AnalyseVideosCommand.ExecuteAsync(null));
        if (ai.Items.Count > 0) ai.Items.Add(new Separator());
        Add(ai, Core.Loc.T("Open the AI window on them (questions, thematic review)…"), () => main.OpenAi(s, scope));
        return ai;
    }

    /// <summary>Task 142-143: "Check if AI Generated" on images: their file indicators, then the AI's second opinion when a
    /// vision model is set; no window, the tiles take a badge.</summary>
    static void Origin(ItemsControl menu, MainViewModel main, CaseSession s, int images, Func<Task<List<MediaRef>>> readable)
    {
        var withAi = AiState.Instance.Enabled && AiState.Instance.Vision;
        Add(menu, Core.Loc.T("Check if AI Generated ({0:N0} images)", images) + (withAi ? "" : " " + Core.Loc.T("(file indicators only)")),
            () => _ = main.AssessImageOrigins(s, readable));
    }

    /// <summary>OCR of pictures, each kept under its path in the extraction (else its path on the device), from a readable copy.</summary>
    static async Task Ocr(MainViewModel main, CaseSession s, Func<Task<List<MediaRef>>> readable, OcrJobs.Engine e)
    {
        List<MediaRef> media;
        try { media = await readable(); }
        catch (Exception x) when (x is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException) { main.Status = Core.Loc.T("Cannot read the files: {0}", x.Message); return; }
        // a portable case's file is written out of the zip; a missing one is left out, not the end of the batch
        await OcrJobs.Run(main, s, [.. media.Select(m => (m.ExtractionPath ?? m.SourcePath ?? m.Name, (Func<string?>)(() => m.Exists ? m.LocalFile() : null)))], e);
    }

    /// <summary>"AI ▸" whose scope takes reading first (files copied out of the extraction, a whole chat): filled when it is ready.</summary>
    static MenuItem AiLater(MainViewModel main, CaseSession s, string reading, Func<Task<AiScope>> scope)
    {
        var ai = new MenuItem { Header = Core.Loc.T("AI") };
        if (!AiState.Instance.Enabled) return Off(ai);
        ai.Items.Add(new MenuItem { Header = reading, IsEnabled = false });
        _ = Fill();
        return ai;
        async Task Fill()
        {
            MenuItem built;
            try { built = AiMenu(main, s, await scope(), null); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
            {
                ai.Items.Clear();
                ai.Items.Add(new MenuItem { Header = Core.Loc.T("Cannot read: {0}", e.Message), IsEnabled = false });
                return;
            }
            ai.Items.Clear();
            foreach (var x in built.Items.Cast<object>().ToList()) { built.Items.Remove(x); ai.Items.Add(x); }
        }
    }

    /// <summary>"Get address" over points read when the menu opens, off the UI thread; a null point is an item without coordinates.</summary>
    static MenuItem AddressItem(MainViewModel main, CaseSession s, Func<IEnumerable<AddressPoint?>> read)
    {
        var all = new Lazy<List<AddressPoint?>>(() => [.. read()]);
        return AddressCommand.Item(() => [.. all.Value.OfType<AddressPoint>()], () => all.Value.Count(p => p is null), () => main.DeviceOf(s));
    }

    /// <summary>"Get address" alone, for a grid of derived positions (statistics places, co-presences, zones). Their rows
    /// are not records, so the positions are kept without one, in the address base of the analysis's first device; the
    /// online send is logged in the case of every device whose positions are in the selection.</summary>
    static MenuItem? Derived(DataGrid g)
    {
        var main = Main;
        var sel = g.SelectedItems.Cast<object>().ToList();
        (IEnumerable<(double Lat, double Lon)> At, Device? Device, IEnumerable<Device> Of)? found = g.DataContext switch
        {
            StatisticsViewModel st => (sel.OfType<PlaceRow>().Select(p => (p.Lat, p.Lon)),
                main.DeviceOf(main.Tabs.FirstOrDefault(t => t.Content == st)?.Session ?? main.Session), []),
            CoPresenceViewModel cp => (sel.OfType<CoPresenceGroupRow>().Select(r => (r.Group.Lat, r.Group.Lon))
                .Concat(sel.OfType<PointEnd>().Select(p => (p.Point.Lat, p.Point.Lon))), cp.DeviceChoices.FirstOrDefault()?.Device,
                sel.OfType<CoPresenceGroupRow>().SelectMany(r => r.Points).Concat(sel.OfType<PointEnd>()).Select(p => p.Device)),
            MapViewModel m => (sel.OfType<ZoneRow>().Select(z => (z.Zone.Lat, z.Zone.Lon)), main.DeviceOf(m.Sources.FirstOrDefault()?.Session),
                sel.OfType<ZoneRow>().SelectMany(z => m.DevicesIn(z.Zone))),
            _ => null,
        };
        if (found is not { } f) return null;
        List<AddressPoint> points = [.. f.At.Select(p => new AddressPoint(p.Lat, p.Lon, null))];
        return AddressCommand.Item(() => points, () => 0, () => f.Device, [.. f.Of.Distinct()]);
    }

    /// <summary>A record's position, from its first valid latitude/longitude pair, with the address the record carries
    /// when that pair is the artifact's first (the address belongs to it, not to a later passive or trigger position).</summary>
    static AddressPoint? PointOf(RecordItem r)
    {
        object? Value(ColumnInfo col)
        {
            for (var i = 0; i < r.Columns.Count && i < r.Values.Length; i++) if (r.Columns[i] == col) return r.Values[i];
            return null;
        }
        var pairs = GeoExtractor.GeoPairs(r.Artifact);
        for (var p = 0; p < pairs.Count; p++)
            if (GeoExtractor.Coord(Value(pairs[p].Lat), Value(pairs[p].Lon)) is { } c)
                return new(c.Lat, c.Lon, GeoRef.Row(r.Artifact, r.RowId), p == 0 ? GeoAddressColumns.Device(r.Artifact, r.Columns, r.Values) : null);
        return null;
    }

    /// <summary>The position a message shares, kept under the message's record.</summary>
    static AddressPoint? Shared(ArtifactInfo chat, MessageItem m) =>
        m.Location is { } p ? new(p.Lat, p.Lon, GeoRef.Row(chat, m.RowId)) : null;

    /// <summary>The EXIF GPS position of a picture, read where it is: on disk or in the portable case, else inside the
    /// extraction. It is kept under its path in the extraction, else on the device, like OCR.</summary>
    static AddressPoint? Exif(CaseSession s, MediaRef m)
    {
        if (!m.IsImage) return null;
        (double Lat, double Lon)? at = null;
        try
        {
            if (m.Exists) { using var f = m.OpenRead(); at = MediaMetadata.Gps(f); }
            else if (s.Extraction is { } x && ExtractionFiles.IsExtraction(m) && m.SourcePath is { } p) at = x.Read(p, st => MediaMetadata.Gps(st));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { } // unreadable: counted without coordinates
        return at is { } c ? new(c.Lat, c.Lon, GeoRef.Media(m.ExtractionPath ?? m.SourcePath ?? m.Name)) : null;
    }

    /// <summary>The records of media tiles, read again: a tile carries only its row id.</summary>
    static List<RecordItem> Rows(CaseSession s, ArtifactInfo a, IReadOnlyCollection<long> ids)
    {
        using var con = s.OpenDb();
        var page = ArtifactQuery.Query(con, a, new PageRequest(Limit: ids.Count, RowIds: ids));
        return [.. page.Rows.Select(r => new RecordItem(a, r.RowId, page.Columns, r.Values, ""))];
    }

    static void Add(ItemsControl menu, string header, Action act, string gesture = "")
    {
        var m = new MenuItem { Header = header, InputGestureText = gesture };
        m.Click += (_, _) => act();
        menu.Items.Add(m);
    }

    /// <summary>A value or a file name in a menu header: cut to one line, its underscores doubled (WPF reads a single one as
    /// the mark of an access key).</summary>
    static string InMenu(string v) => (v.Length > 60 ? v[..59] + "…" : v).Replace("_", "__");

    /// <summary>"Open COE on the file …": the story of the file on its device and, in a saved case with several devices, on
    /// all of them (a file with the same content on another phone is the same file).</summary>
    static void CoeOnFile(ItemsControl menu, MainViewModel main, CaseSession s, MediaRef file)
    {
        if (main.DeviceOf(s) is not { } d) return;
        var name = InMenu(file.FileName);
        Add(menu, Core.Loc.T("Open COE on the file {0}", name), () => _ = main.OpenCoeOnFile(CoeScope.Of(d), s, file));
        if (main.CaseOf(s) is { IsDefault: false, Devices.Count: > 1 } c)
            Add(menu, Core.Loc.T("Open COE on the file {0}, every device of the case", name), () => _ = main.OpenCoeOnFile(CoeScope.Of(c), s, file));
    }

    /// <summary>The same for the files a record holds in its media cells, the first three.</summary>
    static void CoeOnFiles(ItemsControl menu, MainViewModel main, CaseSession s, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        var ids = Enumerable.Range(0, Math.Min(cols.Count, values.Length)).Where(i => cols[i].IsMedia)
            .SelectMany(i => MediaResolver.RefIds(values[i])).Distinct().Take(3).ToList();
        if (ids.Count == 0) return;
        using var con = s.OpenDb();
        var media = new MediaResolver(s);
        foreach (var id in ids)
            if (media.Get(con, id) is { } file) CoeOnFile(menu, main, s, file);
    }

    /// <summary>"Open COE on this place" (the record's first position, <see cref="Core.Coe.CoeAnchorMatch.PlaceMeters"/> metres
    /// around it) and "Open COE on the app …" (the package the record names in a cell of its own, else the app of its
    /// artifact): on the device and, in a saved case with several devices, on all of them (who else was there, who else used it).</summary>
    static void CoeOnPlaceAndApp(ItemsControl menu, MainViewModel main, CaseSession s, ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        if (main.DeviceOf(s) is not { } d) return;
        var n = Math.Min(cols.Count, values.Length);
        void Both(string header, Func<CoeScope, Task> open)
        {
            Add(menu, header, () => _ = open(CoeScope.Of(d)));
            if (main.CaseOf(s) is { IsDefault: false, Devices.Count: > 1 } c)
                Add(menu, Core.Loc.T("{0}, every device of the case", header), () => _ = open(CoeScope.Of(c)));
        }
        object? Cell(ColumnInfo c) => Enumerable.Range(0, n).Where(i => cols[i].Sql == c.Sql).Select(i => values[i]).FirstOrDefault();
        if (GeoExtractor.GeoPairs(a).Select(p => GeoExtractor.Coord(Cell(p.Lat), Cell(p.Lon))).FirstOrDefault(p => p is not null) is { } at)
            Both(Core.Loc.T("Open COE on this place"), scope => main.OpenCoeOnPlace(scope, at.Lat, at.Lon));
        var app = Core.Coe.CoeKinds.AppOf([.. Enumerable.Range(0, n).Select(i => values[i] is null or byte[] ? "" : ValueFormatter.Format(values[i], cols[i]).Trim())]);
        if (app == "") app = CrossDevice.AppOf(a) ?? "";
        if (app != "") Both(Core.Loc.T("Open COE on the app {0}", InMenu(app)), scope => main.OpenCoeOnElement(scope, "app:" + app));
    }

    /// <summary>"Open COE on a value ▸": each text, number or account of the record (not its times, not its media) as the
    /// element of a new COE on its device, searched as it is.</summary>
    static void CoeOnValue(ItemsControl menu, MainViewModel main, CaseSession s, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        if (main.DeviceOf(s) is not { } d) return;
        var sub = new MenuItem { Header = Core.Loc.T("Open COE on a value") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < cols.Count && i < values.Length && sub.Items.Count < 20; i++)
        {
            if (cols[i].IsDateTime || cols[i].IsMedia || values[i] is null or byte[]) continue;
            var v = ValueFormatter.Format(values[i], cols[i]).Trim();
            // a quote cannot be in a searched phrase, a text of several lines is not an element: both stay for the element box
            if (v.Length < Core.Coe.CoeAnchorMatch.MinLength || v.Length > 200 || v.Contains('\n') || v.Contains('"') || !seen.Add(v)) continue;
            Add(sub, InMenu($"{cols[i].Display}: {v}"), () => _ = main.OpenCoeOnElement(CoeScope.Of(d), v, literal: true));
        }
        if (sub.Items.Count > 0) menu.Items.Add(sub);
    }

    /// <summary>"Tags ▸" with every tag (and its shortcut) and "Remove tag".</summary>
    public static MenuItem TagsMenu(Action<string?> apply)
    {
        var tags = new MenuItem { Header = Core.Loc.T("Tags") };
        foreach (var t in Settings.Current.Tags) Add(tags, t.Replace("_", "__"), () => apply(t), Settings.Current.TagShortcuts.GetValueOrDefault(t) ?? "");
        tags.Items.Add(new Separator());
        Add(tags, Core.Loc.T("Remove tag"), () => apply(null));
        return tags;
    }

    /// <summary>The gesture a shortcut string stands for ("Ctrl+1"), or null when it is not a valid gesture.</summary>
    public static KeyGesture? Gesture(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return new KeyGestureConverter().ConvertFromString(null, CultureInfo.InvariantCulture, text) as KeyGesture; }
        catch (Exception e) when (e is NotSupportedException or ArgumentException) { return null; }
    }
}
