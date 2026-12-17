using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AleappReader.App.ViewModels;

namespace AleappReader.App.Views;

/// <summary>
/// The zones of interest of a map in a window of their own: one row each with its first and last time, searchable and
/// sortable; the zone picked is centred on the map, and its visits are listed underneath.
/// </summary>
public sealed class ZonesWindow : Window
{
    public ZonesWindow(MapViewModel vm, Window owner)
    {
        Title = vm.IsCoPresence ? Core.Loc.T("Co-presences") : Core.Loc.T("Zones of interest");
        (Owner, Width, Height, ShowInTaskbar, DataContext) = (owner, 900, 560, false, vm);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var view = new CollectionViewSource { Source = vm.ZoneRows }.View;
        var search = new TextBox { Margin = new Thickness(0, 0, 8, 0), MinWidth = 260,
            ToolTip = Core.Loc.T("Zone number, coordinates, date or device; every word must match") };
        if (TryFindResource("SearchBox") is Style st) search.Style = st;
        search.TextChanged += (_, _) =>
        {
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            view.Filter = words.Length == 0 ? null : o => o is ZoneRow z && words.All(w =>
                $"{z.Zone.Number} {z.Position} {z.FirstSeen} {z.LastSeen} {z.Devices} {string.Join(" ", z.Lines.Select(l => l.Text))}"
                    .Contains(w, StringComparison.OrdinalIgnoreCase));
        };
        var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        info.SetBinding(TextBlock.TextProperty, nameof(MapViewModel.ZonesInfo));
        if (TryFindResource("MutedBrush") is System.Windows.Media.Brush muted) info.Foreground = muted;
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(search, Dock.Left);
        top.Children.Add(search);
        top.Children.Add(info);

        var grid = new DataGrid
        {
            ItemsSource = view, AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            CanUserAddRows = false,
        };
        RecordGrid.SetEnabled(grid, true); // right-click: "Get address" for the zones selected
        void Col(string header, string path, string? sortBy = null, bool fill = false)
        {
            var c = new DataGridTextColumn { Header = header, Binding = new Binding(path), SortMemberPath = sortBy ?? path };
            if (fill) c.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            grid.Columns.Add(c);
        }
        Col(vm.IsCoPresence ? Core.Loc.T("Co-presence") : Core.Loc.T("Zone"), "Zone.Number");
        Col(Core.Loc.T("First seen"), nameof(ZoneRow.FirstSeen), nameof(ZoneRow.First));
        Col(Core.Loc.T("Last seen"), nameof(ZoneRow.LastSeen), nameof(ZoneRow.Last));
        Col(Core.Loc.T("Visits"), nameof(ZoneRow.Visits));
        Col(Core.Loc.T("Positions"), nameof(ZoneRow.Positions));
        if (vm.Joint)
        {
            Col(Core.Loc.T("Devices"), nameof(ZoneRow.Devices));
            Col(Core.Loc.T("Together"), nameof(ZoneRow.Together));
        }
        Col(Core.Loc.T("Centre"), nameof(ZoneRow.Position), fill: true);
        Col(Core.Loc.T("Address (derived)"), nameof(ZoneRow.Address), fill: true);
        BindingOperations.SetBinding(grid.Columns[^1], DataGridColumn.VisibilityProperty, // only when a zone listed has one
            new Binding(nameof(MapViewModel.ZoneAddresses)) { Source = vm, Converter = new BooleanToVisibilityConverter() });
        grid.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
            new Binding(nameof(MapViewModel.SelectedZone)) { Mode = BindingMode.TwoWay });
        grid.SelectionChanged += (_, _) => { if (grid.SelectedItem is { } s) grid.ScrollIntoView(s); };

        // the visits of the zone picked, and the periods in which devices were there together: a table to sort, search and copy
        var lines = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader,
        };
        var linesSearch = new TextBox { Margin = new Thickness(0, 0, 0, 4), MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = Core.Loc.T("Device, visit or together, date; every word must match") };
        if (TryFindResource("SearchBox") is Style st2) linesSearch.Style = st2;
        void ShowLines()
        {
            var words = linesSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var view = CollectionViewSource.GetDefaultView(vm.SelectedZone?.Lines ?? Array.Empty<ZoneLine>());
            view.Filter = words.Length == 0 ? null : o => o is ZoneLine l && words.All(w => l.Text.Contains(w, StringComparison.OrdinalIgnoreCase));
            lines.ItemsSource = view;
        }
        linesSearch.TextChanged += (_, _) => ShowLines();
        void Picked(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(MapViewModel.SelectedZone)) ShowLines(); }
        vm.PropertyChanged += Picked;
        Closed += (_, _) => vm.PropertyChanged -= Picked;
        ShowLines();
        void LineCol(string header, string path, string? sortBy = null, bool fill = false)
        {
            var c = new DataGridTextColumn { Header = header, Binding = new Binding(path), SortMemberPath = sortBy ?? path };
            if (fill) c.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
            lines.Columns.Add(c);
        }
        if (vm.Joint)
        {
            // the device's colour beside its name, as on the map
            var cell = new FrameworkElementFactory(typeof(StackPanel));
            cell.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var swatch = new FrameworkElementFactory(typeof(Border));
            swatch.SetValue(WidthProperty, 10.0);
            swatch.SetValue(HeightProperty, 10.0);
            swatch.SetValue(MarginProperty, new Thickness(2, 0, 6, 0));
            swatch.SetBinding(Border.BackgroundProperty, new Binding(nameof(ZoneLine.Color)));
            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty, new Binding(nameof(ZoneLine.Label)));
            cell.AppendChild(swatch);
            cell.AppendChild(name);
            lines.Columns.Add(new DataGridTemplateColumn
            {
                Header = Core.Loc.T("Device"), SortMemberPath = nameof(ZoneLine.Label), ClipboardContentBinding = new Binding(nameof(ZoneLine.Label)),
                CellTemplate = new DataTemplate { VisualTree = cell },
            });
            LineCol(Core.Loc.T("Type"), nameof(ZoneLine.What));
        }
        LineCol(Core.Loc.T("Start"), nameof(ZoneLine.Start), nameof(ZoneLine.From));
        LineCol(Core.Loc.T("End"), nameof(ZoneLine.End), nameof(ZoneLine.To));
        LineCol(Core.Loc.T("Duration"), nameof(ZoneLine.Duration), nameof(ZoneLine.Seconds));
        LineCol(Core.Loc.T("Positions"), nameof(ZoneLine.PositionsText), nameof(ZoneLine.Positions), fill: true);
        var title = new TextBox { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        title.SetBinding(TextBox.TextProperty, new Binding($"{nameof(MapViewModel.SelectedZone)}.{nameof(ZoneRow.Summary)}") { Mode = BindingMode.OneWay });
        var details = new DockPanel();
        DockPanel.SetDock(title, Dock.Top);
        DockPanel.SetDock(linesSearch, Dock.Top);
        details.Children.Add(title);
        details.Children.Add(linesSearch);
        details.Children.Add(lines);

        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 80 });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 40 });
        var splitter = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, Margin = new Thickness(0, 4, 0, 4) };
        if (TryFindResource("BorderBrush") is System.Windows.Media.Brush border) splitter.Background = border;
        Grid.SetRow(grid, 1);
        Grid.SetRow(splitter, 2);
        Grid.SetRow(details, 3);
        foreach (var e in new UIElement[] { top, grid, splitter, details }) root.Children.Add(e);
        Content = root;

        Loaded += (_, _) => search.Focus();
    }
}
