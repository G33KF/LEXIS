using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;

namespace AleappReader.App.Views;

public partial class ExtractionWindow : Window
{
    public ExtractionWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is ExtractionViewModel vm) vm.RequestClose += Close; // shown modeless: the case already open stays usable
        };
        Closing += (_, e) =>
        {
            (DataContext as ExtractionViewModel)?.RememberOutput(); // a folder typed and not run is kept too
            if (DataContext is ExtractionViewModel { Running: true } running &&
                MessageBox.Show(this, Core.Loc.T("{0} is still running. Stop it and close?", running.ToolName), Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                e.Cancel = true;
            else if (DataContext is ExtractionViewModel vm) vm.CancelCommand.Execute(null);
        };
    }

    // PasswordBox.Password is not bindable by design.
    void Pw_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is ExtractionViewModel vm) vm.Password = Pw.Password;
    }

    void Log_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();

    void Close_Click(object sender, RoutedEventArgs e) => Close(); // through Closing: asks while a run is in progress
}
