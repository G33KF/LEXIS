using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AleappReader.App.ViewModels;
using AleappReader.Core;

namespace AleappReader.App;

/// <summary>A list whose columns take a condition each from their header's ▾ menu: an artifact table (in the database)
/// or the chat list (in memory). Raises PropertyChanged("ColumnFilterCount") when they change.</summary>
public interface IColumnFilters : INotifyPropertyChanged
{
    ColumnFilter? FilterOf(string sqlColumn);
    void SetColumnFilter(string sqlColumn, ColumnFilter? f);
}

/// <summary>Builds DataGrid columns from an artifact's manifest columns; sorting goes to the database. On an artifact
/// table each header has a ▾ menu: sort, filter on that column, hide, fit. <see cref="HeaderMenusProperty"/> gives
/// the same menu to a grid's own XAML columns (matched on SortMemberPath).</summary>
public static class DynamicColumns
{
    public static readonly DependencyProperty HeaderMenusProperty = DependencyProperty.RegisterAttached(
        "HeaderMenus", typeof(IReadOnlyList<ColumnInfo>), typeof(DynamicColumns), new PropertyMetadata(null, OnHeaderMenusChanged));
    public static void SetHeaderMenus(DependencyObject d, IReadOnlyList<ColumnInfo>? v) => d.SetValue(HeaderMenusProperty, v);
    public static IReadOnlyList<ColumnInfo>? GetHeaderMenus(DependencyObject d) => (IReadOnlyList<ColumnInfo>?)d.GetValue(HeaderMenusProperty);

    static void OnHeaderMenusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid g || e.NewValue is not IReadOnlyList<ColumnInfo> infos || g.DataContext is not IColumnFilters host) return;
        if (g.Columns.Count == 0) { g.Loaded += Once; return; } // bound before the XAML columns were added
        void Once(object? _, RoutedEventArgs __) { g.Loaded -= Once; OnHeaderMenusChanged(d, e); }
        foreach (var col in g.Columns)
            if (infos.FirstOrDefault(i => i.Sql == col.SortMemberPath) is { } info) col.Header = Header(g, host, col, info);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridColumn, ColumnInfo> Info = new();

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.RegisterAttached(
        "Columns", typeof(IReadOnlyList<ColumnInfo>), typeof(DynamicColumns), new PropertyMetadata(null, OnColumnsChanged));
    public static void SetColumns(DependencyObject d, IReadOnlyList<ColumnInfo>? v) => d.SetValue(ColumnsProperty, v);
    public static IReadOnlyList<ColumnInfo>? GetColumns(DependencyObject d) => (IReadOnlyList<ColumnInfo>?)d.GetValue(ColumnsProperty);

    public static readonly DependencyProperty SortCommandProperty = DependencyProperty.RegisterAttached(
        "SortCommand", typeof(ICommand), typeof(DynamicColumns), new PropertyMetadata(null, OnSortCommandChanged));
    public static void SetSortCommand(DependencyObject d, ICommand? v) => d.SetValue(SortCommandProperty, v);
    public static ICommand? GetSortCommand(DependencyObject d) => (ICommand?)d.GetValue(SortCommandProperty);

    static void OnColumnsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid g) return;
        foreach (var c in g.Columns.Where(c => Info.TryGetValue(c, out _)).ToList()) g.Columns.Remove(c); // XAML columns stay
        if (e.NewValue is not IReadOnlyList<ColumnInfo> cols) return;
        for (int i = 0; i < cols.Count; i++)
        {
            DataGridColumn col = cols[i].IsMedia && g.DataContext is ArtifactViewModel ? MediaColumn(i) : new DataGridTextColumn
            {
                Header = cols[i].Display,
                Binding = new Binding($"Cells[{i}]") { Converter = cols[i].IsDateTime ? ShownDateConverter.Instance : null },
                SortMemberPath = $"Cells[{i}]", // client-side sort for fully loaded grids (chat table)
                MaxWidth = 520,
                Width = DataGridLength.Auto,
                ElementStyle = g.TryFindResource("WrapCell") as Style,
            };
            Info.Add(col, cols[i]);
            if (g.DataContext is ArtifactViewModel vm) col.Header = Header(g, vm, col, cols[i]);
            g.Columns.Add(col);
        }
        // An Auto width grows each time a wider row scrolls in, pushing the table sideways: the widths the first rows shown
        // give are kept, and a longer text wraps onto more lines of its row instead. The room left on the right is
        // shared among the columns by their width, again whenever the table is resized, until a column is resized by hand.
        var added = g.Columns.Where(c => Info.TryGetValue(c, out _)).ToList();
        var natural = new Dictionary<DataGridColumn, double>();
        var set = new Dictionary<DataGridColumn, double>();
        void Fill()
        {
            var spare = g.ActualWidth - g.RowHeaderActualWidth - SystemParameters.VerticalScrollBarWidth - 4
                        - g.Columns.Except(added).Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth)
                        - natural.Where(x => x.Key.Visibility == Visibility.Visible).Sum(x => x.Value);
            var total = natural.Where(x => x.Key.Visibility == Visibility.Visible).Sum(x => x.Value);
            foreach (var (c, w) in natural)
            {
                c.MaxWidth = double.PositiveInfinity;
                c.Width = new DataGridLength(set[c] = spare > 0 && total > 0 ? w + spare * w / total : w);
            }
        }
        void Resized(object? s, SizeChangedEventArgs a)
        {
            if (!added.All(g.Columns.Contains) || natural.Any(x => Math.Abs(x.Key.Width.Value - set[x.Key]) > 0.5 || !x.Key.Width.IsAbsolute))
                g.SizeChanged -= Resized; // another artifact now, or the examiner sized a column
            else if (a.WidthChanged) Fill();
        }
        void Freeze(object? s, EventArgs a)
        {
            if (!added.All(g.Columns.Contains)) { g.LayoutUpdated -= Freeze; return; } // the columns of another artifact now
            if (g.Items.Count == 0 || added.Any(c => c.ActualWidth <= 0)) return;
            g.LayoutUpdated -= Freeze;
            foreach (var c in added) natural[c] = c.ActualWidth;
            Fill();
            g.SizeChanged += Resized;
        }
        g.LayoutUpdated += Freeze;
    }

    /// <summary>A media column: the picture (or a video's frame) of the cell, small, beside its text; a profile picture
    /// sits on its contact's row.</summary>
    static DataGridTemplateColumn MediaColumn(int i)
    {
        var thumb = new MultiBinding { Converter = new CellThumbConverter() };
        thumb.Bindings.Add(new Binding($"Raw[{i}]"));
        thumb.Bindings.Add(new Binding("DataContext") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGrid), 1) });
        // a thumbnail decoded in the background: the cell asks again (Task 176)
        thumb.Bindings.Add(new Binding("DataContext.ThumbsVersion") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGrid), 1) });
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, thumb);
        image.SetValue(FrameworkElement.MaxHeightProperty, 48.0);
        image.SetValue(FrameworkElement.MaxWidthProperty, 64.0);
        image.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 6, 1));
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding($"Cells[{i}]"));
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        panel.AppendChild(image);
        panel.AppendChild(text);
        return new DataGridTemplateColumn
        {
            CellTemplate = new DataTemplate { VisualTree = panel },
            ClipboardContentBinding = new Binding($"Cells[{i}]"),
            SortMemberPath = $"Cells[{i}]",
            MaxWidth = 520,
            Width = DataGridLength.Auto,
        };
    }

    sealed class CellThumbConverter : IMultiValueConverter
    {
        public object? Convert(object?[] values, Type t, object? p, System.Globalization.CultureInfo c) =>
            values is [var raw, ArtifactViewModel vm, ..] ? vm.CellThumb(raw) : null;
        public object[] ConvertBack(object? v, Type[] t, object? p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }

    static FrameworkElement Header(DataGrid g, IColumnFilters vm, DataGridColumn col, ColumnInfo info)
    {
        var funnel = new TextBlock
        {
            Style = (Style)g.FindResource("Icon"), Text = "\uE71C", FontSize = 10, Margin = new Thickness(4, 0, 0, 0),
            Foreground = (Brush)g.FindResource("AccentBrush"), ToolTip = Core.Loc.T("Filtered"),
            Visibility = vm.FilterOf(info.Sql) is null ? Visibility.Collapsed : Visibility.Visible,
        };
        vm.PropertyChanged += (_, e) => // "Clear column filters" in the toolbar
        {
            if (e.PropertyName == "ColumnFilterCount")
                funnel.Visibility = vm.FilterOf(info.Sql) is null ? Visibility.Collapsed : Visibility.Visible;
        };
        var arrow = new Button
        {
            Content = new TextBlock { Style = (Style)g.FindResource("Icon"), Text = "\uE70D", FontSize = 9 },
            Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(4, 0, 0, 0), Focusable = false,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
            ToolTip = Core.Loc.T("Sort, filter, hide this column"),
        };
        arrow.Click += (_, e) =>
        {
            e.Handled = true; // not a header click (that sorts)
            var menu = new ContextMenu { PlacementTarget = arrow };
            void Add(string text, Action act, bool enabled = true)
            {
                var m = new MenuItem { Header = text, IsEnabled = enabled };
                m.Click += (_, _) => act();
                menu.Items.Add(m);
            }
            void SortDir(bool desc)
            {
                foreach (var c in g.Columns) c.SortDirection = null;
                col.SortDirection = desc ? ListSortDirection.Descending : ListSortDirection.Ascending;
                if (vm is ArtifactViewModel a) { a.SortBy(info.Sql, desc); return; }
                g.Items.SortDescriptions.Clear(); // a list held in memory sorts in place
                g.Items.SortDescriptions.Add(new SortDescription(info.Sql, col.SortDirection.Value));
            }
            Add(info.IsDateTime ? Core.Loc.T("Sort oldest first") : info.Type == "number" ? Core.Loc.T("Sort smallest first") : Core.Loc.T("Sort A → Z"), () => SortDir(false));
            Add(info.IsDateTime ? Core.Loc.T("Sort newest first") : info.Type == "number" ? Core.Loc.T("Sort largest first") : Core.Loc.T("Sort Z → A"), () => SortDir(true));
            menu.Items.Add(new Separator());
            Add(Core.Loc.T("Filter…"), () =>
            {
                if (Views.ColumnFilterWindow.Ask(Window.GetWindow(g), info, vm.FilterOf(info.Sql)) is not { } r) return;
                vm.SetColumnFilter(info.Sql, r.Filter);
                funnel.Visibility = r.Filter is null ? Visibility.Collapsed : Visibility.Visible;
            });
            Add(Core.Loc.T("Clear filter"), () => { vm.SetColumnFilter(info.Sql, null); funnel.Visibility = Visibility.Collapsed; }, vm.FilterOf(info.Sql) is not null);
            menu.Items.Add(new Separator());
            Add(Core.Loc.T("Fit width to content"), () => col.Width = new DataGridLength(1, DataGridLengthUnitType.SizeToCells));
            Add(Core.Loc.T("Hide column"), () => col.Visibility = Visibility.Collapsed);
            Add(Core.Loc.T("Show all columns"), () => { foreach (var c in g.Columns) c.Visibility = Visibility.Visible; },
                g.Columns.Any(c => c.Visibility != Visibility.Visible));
            menu.IsOpen = true;
        };
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new TextBlock { Text = info.Display, VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(funnel);
        p.Children.Add(arrow);
        return p;
    }

    static void OnSortCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid g) return;
        g.Sorting -= OnSorting;
        if (e.NewValue is not null) g.Sorting += OnSorting;
    }

    static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true; // client-side sort would only order the current page
        var g = (DataGrid)sender;
        if (string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
        foreach (var c in g.Columns) if (c != e.Column) c.SortDirection = null;
        e.Column.SortDirection = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        if (Info.TryGetValue(e.Column, out var info)) GetSortCommand(g)?.Execute(info.Sql);
    }
}

/// <summary>A date or time LEXIS wrote, as the examiner reads it (<see cref="ValueFormatter.Shown(string?)"/>); the bound
/// value stays yyyy-MM-dd, so sorting and the table's CSV export keep it.</summary>
// ponytail: on a datetime column it also rewrites a value the report holds as yyyy-MM-dd text (not an epoch LEXIS
// converted); LAVA stores datetime columns as epochs, so this is rare. Bind the raw value too if it ever matters.
public sealed class ShownDateConverter : IValueConverter
{
    public static readonly ShownDateConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        DateTime d => ValueFormatter.Shown(d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
        // the AI send log's times (Task 153: its "When" column was empty), shown in UTC
        DateTimeOffset o => ValueFormatter.Shown(o.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
        _ => ValueFormatter.Shown(value as string),
    };
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Full-size image for the details pane, decoded without locking the file.</summary>
public sealed class MediaImageConverter : IValueConverter
{
    public object? Convert(object? value, Type t, object? p, CultureInfo c) =>
        value is MediaRef { IsImage: true, Exists: true } m ? GalleryViewModel.Thumb(m, int.TryParse(p as string, out var w) ? w : 600) : null;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Media height that fits the preview: its visible height less the file-name row, at least 80.</summary>
public sealed class PreviewFitConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is double h ? Math.Max(80, h - 44) : 360.0;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>True when the row id (first value) is in the set (second value).</summary>
public sealed class InSetConverter : IMultiValueConverter
{
    /// <summary>Whether the id (or path) is in the set; with "visibility", shown or collapsed.</summary>
    public object Convert(object?[] values, Type t, object? p, CultureInfo c)
    {
        var on = values switch { [long id, IReadOnlySet<long> set] => set.Contains(id), [string k, IReadOnlySet<string> set] => set.Contains(k), _ => false };
        return p is "visibility" ? on ? Visibility.Visible : Visibility.Collapsed : on;
    }
    public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>A record's translation from (row id, translations by row, mode): its text, or with "translation" whether it
/// shows, or with "original" whether the original text shows (hidden only in Translated mode when a translation exists).</summary>
public sealed class TranslationConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type t, object? p, CultureInfo c)
    {
        var text = values is [long id, IReadOnlyDictionary<long, string> d, ..] ? d.GetValueOrDefault(id) : null;
        var mode = values.Length > 2 ? values[2] as string : null;
        return p switch
        {
            "translation" => text is not null && mode is not (null or TranslationView.Original) ? Visibility.Visible : Visibility.Collapsed,
            "original" => text is not null && mode == TranslationView.Translated ? Visibility.Collapsed : Visibility.Visible,
            _ => text ?? "",
        };
    }
    public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>What the AI read in a file, from [media, TranslationView.ByMedia, Mode]: the text, or with "visibility" shown
/// when there is a note and translations are shown.</summary>
public sealed class MediaNoteConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type t, object? p, CultureInfo c)
    {
        var text = values is [MediaRef m, IReadOnlyDictionary<string, string> d, ..] ? d.GetValueOrDefault(m.RefId) : null;
        var shown = values.Length > 2 && values[2] is string mode && mode != TranslationView.Original;
        return p is "visibility" ? text is { Length: > 0 } && shown ? Visibility.Visible : Visibility.Collapsed : text ?? "";
    }
    public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Carries a DataContext to what is not in the visual tree (a DataGrid column's visibility).</summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));
    public object? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    protected override Freezable CreateInstanceCore() => new BindingProxy();
}

/// <summary>The values as one array, for a command that needs two things from the view.</summary>
public sealed class ToArrayConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type t, object? p, CultureInfo c) => values.ToArray();
    public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>A ListBox that brings its selected item into view when the selection is set from the view model.</summary>
public static class ScrollToSelected
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool),
        typeof(ScrollToSelected), new PropertyMetadata(false, (d, e) =>
        {
            if (d is ListBox l && (bool)e.NewValue) l.SelectionChanged += (_, _) => { if (l.SelectedItem is { } it) l.ScrollIntoView(it); };
        }));
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);
    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
}

/// <summary>A tag's colour: the tags of the settings in order take the palette's colours, any other tag one by its name.</summary>
public sealed class TagColorConverter : IValueConverter
{
    static readonly Brush[] Palette = [.. new[] { "#D93025", "#E8A317", "#8E24AA", "#1A73E8", "#80868B", "#188038", "#00897B", "#D81B60",
        "#795548", "#3949AB" }.Select(h => { var b = (Brush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; })];

    public static Brush? Of(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        var i = Settings.Current.Tags.IndexOf(tag);
        return Palette[(i >= 0 ? i : (int)((uint)StringComparer.OrdinalIgnoreCase.GetHashCode(tag) % 1000)) % Palette.Length];
    }

    public object? Convert(object? value, Type t, object? p, CultureInfo c) => Of(value as string);
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>A message's tag from (row id, tags by row): its colour, or with "text" its name.</summary>
public sealed class TagOfConverter : IMultiValueConverter
{
    public object? Convert(object?[] values, Type t, object? p, CultureInfo c)
    {
        var tag = values switch
        {
            [long id, IReadOnlyDictionary<long, string> d] => d.GetValueOrDefault(id),
            [string key, IReadOnlyDictionary<string, string> d] => d.GetValueOrDefault(key), // a file's AI mark, by path
            _ => null,
        };
        return p is "text" ? tag : p is "visibility" ? tag is null ? Visibility.Collapsed : Visibility.Visible : TagColorConverter.Of(tag);
    }
    public object[] ConvertBack(object? v, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>True when the value equals <see cref="Value"/>.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object? Value { get; set; }
    public object Convert(object? value, Type t, object? p, CultureInfo c) => Equals(value, Value);
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c) =>
        (value is null or "" or false or 0) ^ (p as string == "invert") ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>The width of a card so the cards of a row fill the panel (the value, its width): as many as fit at the
/// minimum width the parameter gives, less the card's right margin.</summary>
public sealed class FillWidthConverter : IValueConverter
{
    public object Convert(object? value, Type t, object? p, CultureInfo c)
    {
        var (width, min) = (value is double w ? w : 0, double.Parse(p as string ?? "400", CultureInfo.InvariantCulture));
        return width < min ? min : width / Math.Floor(width / min) - 10.5;
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>A chat bubble's picture, decoded off the UI thread (two at a time) and kept in a small cache, so scrolling
/// a chat full of photos neither stalls nor decodes a picture again each time it comes back into view. A picture whose
/// bubble left the screen before its turn, or whose view was closed, is not decoded; one that failed is tried again.</summary>
public static class AsyncMediaImage
{
    public static readonly DependencyProperty MediaProperty = DependencyProperty.RegisterAttached(
        "Media", typeof(MediaRef), typeof(AsyncMediaImage), new PropertyMetadata(null, Changed));
    public static MediaRef? GetMedia(DependencyObject o) => (MediaRef?)o.GetValue(MediaProperty);
    public static void SetMedia(DependencyObject o, MediaRef? v) => o.SetValue(MediaProperty, v);

    // 600 px wide and 360,000 px at most (about 1.4 MB): sharp at 200 % in a 300 x 220 bubble; 64 kept, about 90 MB at most
    const int Width = 600, MaxPixels = 360_000, Kept = 64;
    static readonly System.Threading.SemaphoreSlim Gate = new(2);
    static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> Index = new(StringComparer.OrdinalIgnoreCase);
    static readonly LinkedList<(string Key, ImageSource Image)> Order = new(); // most recent first; UI thread only
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Image, Image> Hooked = new();

    static int _gen; // a decode that ends after Clear is not kept

    /// <summary>Drops the pictures kept: called when reports close, so none of them stays in memory.</summary>
    public static void Clear() { Index.Clear(); Order.Clear(); _gen++; }

    static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image img) return;
        if (!Hooked.TryGetValue(img, out _)) { Hooked.Add(img, img); img.Loaded += (_, _) => Show(img); } // back on screen: its picture again
        Show(img);
    }

    static void Show(Image img)
    {
        img.Source = null;
        img.ClearValue(FrameworkElement.WidthProperty);
        img.ClearValue(FrameworkElement.HeightProperty);
        if (GetMedia(img) is not { IsImage: true, FullPath: { } key } m) return;
        if (Index.TryGetValue(key, out var hit)) { Order.Remove(hit); Order.AddFirst(hit); img.Source = hit.Value.Image; return; }
        if (!img.IsLoaded) return; // not on screen yet: Loaded starts it
        Reserve(img, m);
        _ = LoadAsync(img, m, key);
    }

    /// <summary>The bubble keeps the picture's size while it is decoded, read from the file's header only, so a chat
    /// scrolled to a message does not move when the pictures above it arrive.</summary>
    static void Reserve(Image img, MediaRef m)
    {
        try
        {
            if (!m.Exists) return;
            using var s = m.OpenRead();
            var f = System.Windows.Media.Imaging.BitmapDecoder.Create(s, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            double w = f.PixelWidth, h = f.PixelHeight;
            if (w < 1 || h < 1) return;
            // as GalleryViewModel.Thumb decodes it, then as the Image shows it (its DPI, Uniform within the Max sizes)
            var k = Math.Min(1.0, Width / w);
            if (w * k * (h * k) > MaxPixels) k = Math.Sqrt(MaxPixels / (w * h));
            double dw = Math.Max(1, (int)(w * k)) * 96 / (f.DpiX > 0 ? f.DpiX : 96), dh = Math.Max(1, (int)(h * k)) * 96 / (f.DpiY > 0 ? f.DpiY : 96);
            var fit = Math.Min(1.0, Math.Min(img.MaxWidth / dw, img.MaxHeight / dh));
            img.Width = dw * fit;
            img.Height = dh * fit;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
                                      or ArgumentException or FormatException or System.Runtime.InteropServices.COMException) { }
    }

    static async Task LoadAsync(Image img, MediaRef m, string key)
    {
        await Gate.WaitAsync();
        ImageSource? src;
        int gen = -1;
        try
        {
            // scrolled past, or its view closed (the report may be closing), before its turn: not decoded at all
            if (!ReferenceEquals(GetMedia(img), m) || !img.IsLoaded) return;
            gen = _gen;
            src = await Task.Run(() => m.Exists ? GalleryViewModel.Thumb(m, Width, MaxPixels) : null);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or ObjectDisposedException) { src = null; } // shown empty, its reserved size given back
        finally { Gate.Release(); }
        if (src is not null && gen == _gen && !Index.ContainsKey(key)) // a failure is not kept: the next showing tries again
        {
            Index[key] = Order.AddFirst((key, src));
            if (Order.Count > Kept) { Index.Remove(Order.Last!.Value.Key); Order.RemoveLast(); }
        }
        if (!ReferenceEquals(GetMedia(img), m)) return;
        img.Source = src;
        img.ClearValue(FrameworkElement.WidthProperty); // its own size from now on (the same, unless its DPI read otherwise)
        img.ClearValue(FrameworkElement.HeightProperty);
    }
}
