using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Calendar = System.Windows.Controls.Calendar;

namespace AleappReader.App.Views;

/// <summary>A date and time in one field (segnalazioni Task 52): typed as dd/MM/yyyy HH:mm:ss, or picked with 📅, which opens the
/// calendar with the time under it. A day picked keeps the time already written, or takes <see cref="DayTime"/>: 00:00:00 where a
/// period starts, 23:59:59 where it ends, so a day alone is the whole day.</summary>
public sealed class DateTimeBox : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(DateTimeBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((DateTimeBox)d).Shown((string?)e.NewValue ?? "")));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>The time a day picked alone takes.</summary>
    public string DayTime { get; set; } = "00:00:00";

    const string Day = "dd/MM/yyyy";
    readonly TextBox _box = new() { Width = 140, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Calendar _calendar = new();
    readonly ComboBox _time = new() { IsEditable = true, Width = 90, MaxDropDownHeight = 300, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Popup _popup;
    bool _quiet; // the calendar and the time box set from the text, not by the examiner

    public DateTimeBox()
    {
        _box.ToolTip = Core.Loc.T("21/06/2026 09:02:30; a day alone is the whole day");
        _box.TextChanged += (_, _) => { if (Text != _box.Text) Text = _box.Text; };
        foreach (var t in Enumerable.Range(0, 96).Select(i => $"{i / 4:00}:{i % 4 * 15:00}:00").Append("23:59:59")) _time.Items.Add(t);
        _calendar.SelectedDatesChanged += (_, _) => { if (!_quiet && _calendar.SelectedDate is { } d) Text = $"{d.ToString(Day, CultureInfo.InvariantCulture)} {TimeOf(Text) ?? DayTime}"; };
        // a Calendar in a popup keeps the mouse after a click, so the next click (on the time) would not reach anything
        _calendar.PreviewMouseUp += (_, _) => { if (Mouse.Captured is CalendarItem) Mouse.Capture(null); };
        _time.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Timed())); // also an item picked
        var ok = new Button { Content = Core.Loc.T("OK"), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
        timeRow.Children.Add(new TextBlock { Text = "🕒", VerticalAlignment = VerticalAlignment.Center });
        timeRow.Children.Add(_time);
        timeRow.Children.Add(ok);
        var panel = new StackPanel();
        panel.Children.Add(_calendar);
        panel.Children.Add(timeRow);
        var pick = new ToggleButton { Content = "📅", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(2, 0, 0, 0), ToolTip = Core.Loc.T("Pick the day and the time") };
        _popup = new Popup { Child = new Border { Child = panel, Background = SystemColors.WindowBrush, BorderBrush = SystemColors.ActiveBorderBrush, BorderThickness = new Thickness(1),
                                                  LayoutTransform = App.UiSize }, // a popup with no parent: Settings › Text size (Task 144)
                             PlacementTarget = _box, StaysOpen = false };
        pick.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(Popup.IsOpen)) { Source = _popup, Mode = System.Windows.Data.BindingMode.TwoWay });
        _popup.Opened += (_, _) =>
        {
            _quiet = true;
            var d = DayOf(Text);
            _calendar.SelectedDate = d;
            _calendar.DisplayDate = d ?? DateTime.Today;
            _time.Text = TimeOf(Text) ?? DayTime;
            _quiet = false;
        };
        ok.Click += (_, _) => _popup.IsOpen = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_box);
        row.Children.Add(pick);
        Content = row;
    }

    void Shown(string text) { if (_box.Text != text) _box.Text = text; }

    /// <summary>A time chosen or typed under the calendar goes after the day written (or the day picked).</summary>
    void Timed()
    {
        if (_quiet || _time.Text.Trim() == "") return;
        var day = DayOf(Text) ?? _calendar.SelectedDate;
        if (day is { } d) Text = $"{d.ToString(Day, CultureInfo.InvariantCulture)} {_time.Text.Trim()}";
    }

    static DateTime? DayOf(string text) =>
        DateTime.TryParseExact(text.Trim().Split(' ')[0], Day, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static string? TimeOf(string text) => text.Trim().Split(' ', 2) is [_, var t] && t.Trim() != "" ? t.Trim() : null;
}
