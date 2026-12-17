using System.Windows;
using AleappReader.App.ViewModels;

namespace AleappReader.App.Views;

public partial class AiWindow : Window
{
    public AiWindow()
    {
        InitializeComponent();
        // Nothing keeps sending once the window is gone (closed, or with the main window on exit).
        Closed += (_, _) => (DataContext as AiViewModel)?.CancelCommand.Execute(null);
        // the send log follows the sends while the window is open (Task 153)
        Loaded += (_, _) => (DataContext as AiViewModel)?.WatchSends(true);
        Closed += (_, _) => (DataContext as AiViewModel)?.WatchSends(false);
        // An owned window shown with Show(): on closing, Windows may activate another program, leaving LEXIS behind.
        Closing += (_, _) => Owner?.Activate();
    }

    // IsCancel closes only a window shown with ShowDialog(); this one is not.
    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
