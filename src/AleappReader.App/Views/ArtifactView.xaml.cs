using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AleappReader.App.Views;

public partial class ArtifactView : UserControl
{
    public ArtifactView() => InitializeComponent();

    // The AI column's header: its filter menu opens on a click (a header click would sort, and the column does not sort).
    void AiFilter_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { ContextMenu: { } menu } b) { menu.PlacementTarget = b; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; }
    }
}
