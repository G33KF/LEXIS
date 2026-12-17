using System.Windows;
using AleappReader.App.ViewModels;

namespace AleappReader.App.Views;

/// <summary>"Configure COE…": types and rules of the version shown; Apply makes one version and closes, Cancel changes nothing.</summary>
public partial class CoeConfigWindow : Window
{
    public CoeConfigWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is CoeConfigViewModel vm) vm.RequestClose += () => DialogResult = true;
        };
    }
}
