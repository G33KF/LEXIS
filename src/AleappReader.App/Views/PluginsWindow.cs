using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AleappReader.App.Views;

/// <summary>Tools › LE plugins: the reserved (LE) modules and the personal licence that unlocks them.</summary>
public static class PluginsWindow
{
    public static void Show(Window owner)
    {
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        var modules = new ListBox { Height = 120, Margin = new Thickness(0, 0, 0, 10) };
        void Refresh()
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var json = Settings.Current.LeLicenceJson();
            Core.LeLicence? l = null;
            string state;
            try
            {
                l = json is null ? null : Core.LeLicence.Parse(json);
                state = l is null ? Core.Loc.T("No licence") : l.ExpiredOn(today) ? Core.Loc.T("Expired") : Core.Loc.T("Valid");
            }
            catch (InvalidDataException) { state = Core.Loc.T("Not valid"); }
            Core.LeLicence.Current = l is not null && !l.ExpiredOn(today) ? l : null;
            info.Text = l is null ? state
                : $"{Core.Loc.T("Holder")}: {l.Holder}\n{Core.Loc.T("Organization")}: {l.Organization}\n"
                  + $"{Core.Loc.T("Expires")}: {(l.Expires is { } e ? e.ToString("yyyy-MM-dd") : Core.Loc.T("never"))}\n{Core.Loc.T("State")}: {state}";
            modules.ItemsSource = Core.LeLicence.ModuleStates(l, today).Select(m => $"{m.Code}: " + (m.State switch
            {
                "unlocked" => Core.Loc.T("unlocked"),
                "expired" => Core.Loc.T("locked (licence expired)"),
                "other key" => Core.Loc.T("key of another licence"),
                _ => Core.Loc.T("locked"),
            })).ToList();
        }
        var import = new Button { Content = Core.Loc.T("Import licence…"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 8, 0) };
        var remove = new Button { Content = Core.Loc.T("Remove licence"), Padding = new Thickness(8, 2, 8, 2) };
        var w = new Window { Title = Core.Loc.T("LE plugins"), Owner = owner, Width = 520, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        import.Click += (_, _) =>
        {
            var open = new OpenFileDialog { Filter = $"{Core.Loc.T("LEXIS licence")}|*.lexislicense" };
            if (open.ShowDialog(w) != true) return;
            string json;
            try { json = File.ReadAllText(open.FileName); Core.LeLicence.Parse(json); }
            catch (Exception x) when (x is InvalidDataException or IOException or UnauthorizedAccessException)
            { MessageBox.Show(w, $"{Core.Loc.T("The file is not a valid LEXIS licence")}: {x.Message}"); return; }
            Settings.Current.SetLeLicence(json);
            Settings.Current.Save(le: true);
            Refresh();
        };
        remove.Click += (_, _) =>
        {
            if (MessageBox.Show(w, Core.Loc.T("Remove the LE licence from this LEXIS?"), Core.Loc.T("LE plugins"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            Settings.Current.SetLeLicence(null);
            Settings.Current.Save(le: true);
            Refresh();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(import);
        buttons.Children.Add(remove);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Reserved modules (LE)"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("Modules for law enforcement: they are not published with LEXIS, they come inside a personal licence, sealed for it alone and marked with its holder."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = Core.Loc.T("LE licence requests") + ": info@gk-forensics.com · https://gk-forensics.com",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(info);
        panel.Children.Add(modules);
        panel.Children.Add(buttons);
        w.Content = panel;
        Refresh();
        w.ShowDialog();
        (owner.DataContext as ViewModels.MainViewModel)?.LicenceChanged();   // the title names the holder
    }
}
