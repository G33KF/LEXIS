using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AleappReader.App.ViewModels;

namespace AleappReader.App.Views;

/// <summary>The analysis of a COE (spec 2026-11-10 §2): the template CoeAnalysis (header, tabs Lanes and Story) with its own details
/// pane on the right. Modeless, one per COE: opening it again brings it to the front.</summary>
public sealed class CoeWindow : Window
{
    static readonly Dictionary<CoeViewModel, CoeWindow> Opened = [];

    CoeWindow(CoeViewModel vm)
    {
        Title = vm.Title + " · " + Core.Loc.T("BETA, in development");
        Width = 1400;
        Height = 900;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        var details = new RecordDetailsView { DataContext = vm.Details };
        details.Attach(vm.Details);
        var analysis = new ContentControl { Content = vm, ContentTemplate = (DataTemplate)Application.Current.FindResource("CoeAnalysis") };
        var splitter = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(details, 2);
        grid.Children.Add(analysis);
        grid.Children.Add(splitter);
        grid.Children.Add(details);
        // the COE's own status bar, as the main window's: its messages (the AI review's above all) would be behind this window
        var text = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD3, 0xE0)), TextTrimming = TextTrimming.CharacterEllipsis };
        text.SetBinding(TextBlock.TextProperty, nameof(CoeViewModel.Status));
        text.SetBinding(ToolTipProperty, nameof(CoeViewModel.Status));
        var working = new ProgressBar { Width = 120, Height = 10, IsIndeterminate = true };
        working.SetBinding(VisibilityProperty, new Binding(nameof(CoeViewModel.Reviewing)) { Converter = new BooleanToVisibilityConverter() });
        var bar = new DockPanel();
        DockPanel.SetDock(working, Dock.Right);
        bar.Children.Add(working);
        bar.Children.Add(text);
        var foot = new Border { Padding = new Thickness(8, 3, 8, 3), Child = bar, DataContext = vm };
        foot.SetResourceReference(Border.BackgroundProperty, "ChromeBrush");
        var root = new DockPanel();
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);
        root.Children.Add(grid);
        Content = root;
        Closed += (_, _) => Opened.Remove(vm);
    }

    /// <summary>Closes the analysis window of a COE, if open (the COE was deleted).</summary>
    public static void CloseFor(CoeViewModel vm) { if (Opened.TryGetValue(vm, out var w)) w.Close(); }

    public static void Show(CoeViewModel vm)
    {
        if (Opened.TryGetValue(vm, out var open)) { open.Activate(); return; }
        var w = new CoeWindow(vm) { Owner = Application.Current.MainWindow };
        Opened[vm] = w;
        w.Show();
    }
}
