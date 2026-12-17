namespace AleappReader.App.Views;

/// <summary>A modal progress window for one analysis-module run; auto-starts the run on load and stays open on the
/// result (Close is enabled once it is done). Reused by every module via ModuleRunViewModel.</summary>
public partial class ModuleRunWindow : System.Windows.Window
{
    public ModuleRunWindow() => InitializeComponent();

    async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.ModuleRunViewModel vm) await vm.RunAsync();
    }
}
