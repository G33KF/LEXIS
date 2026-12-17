using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AleappReader.Core;

namespace AleappReader.App.Views;

/// <summary>Plays an audio or video file: play, pause, stop, a time bar to seek, position and length. Collapsed when
/// the file is not a playable one present on disk. Compact: the controls only (an audio file in a chat bubble).</summary>
public sealed class PlayerView : UserControl
{
    public static readonly DependencyProperty MediaProperty = DependencyProperty.Register(nameof(Media), typeof(MediaRef), typeof(PlayerView),
        new PropertyMetadata(null, (d, _) => ((PlayerView)d).Load()));
    public MediaRef? Media { get => (MediaRef?)GetValue(MediaProperty); set => SetValue(MediaProperty, value); }

    public static readonly DependencyProperty VideoHeightProperty = DependencyProperty.Register(nameof(VideoHeight), typeof(double), typeof(PlayerView),
        new PropertyMetadata(double.PositiveInfinity));
    public double VideoHeight { get => (double)GetValue(VideoHeightProperty); set => SetValue(VideoHeightProperty, value); }

    /// <summary>Plays audio only (a chat bubble: a video there opens in its window instead).</summary>
    public bool AudioOnly { get; set; }

    readonly MediaElement _me = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true };
    readonly Slider _seek = new() { Minimum = 0, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, MinWidth = 80, Margin = new Thickness(6, 0, 6, 0) };
    readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Text = "0:00" };
    readonly TextBlock _note = new() { FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool _moving; // the bar follows the playback: not a seek
    bool _converted; // the video failed once and was converted: a second failure is explained

    public PlayerView()
    {
        _me.SetBinding(MaxHeightProperty, new System.Windows.Data.Binding(nameof(VideoHeight)) { Source = this });
        Button B(string glyph, string tip, Action act)
        {
            var b = new Button { Style = (Style)FindResource("FlatButton"), ToolTip = tip, Focusable = false,
                Content = new TextBlock { Style = (Style)FindResource("Icon"), Text = glyph } };
            b.Click += (_, _) => act();
            return b;
        }
        var bar = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(B("", Core.Loc.T("Play"), async () => { if (await Open()) { _me.Play(); _tick.Start(); } }));
        buttons.Children.Add(B("", Core.Loc.T("Pause"), () => _me.Pause()));
        buttons.Children.Add(B("", Core.Loc.T("Stop"), () => { _me.Stop(); Show(); }));
        DockPanel.SetDock(buttons, Dock.Left);
        DockPanel.SetDock(_time, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_time);
        bar.Children.Add(_seek);
        var root = new StackPanel();
        root.Children.Add(_me);
        root.Children.Add(bar);
        root.Children.Add(_note);
        Content = root;
        _me.MediaOpened += (_, _) =>
        {
            _seek.Maximum = _me.NaturalDuration.HasTimeSpan ? _me.NaturalDuration.TimeSpan.TotalSeconds : 0;
            Show();
        };
        _me.MediaEnded += (_, _) => { _me.Stop(); _tick.Stop(); Show(); };
        _me.MediaFailed += (_, e) => Failed(e.ErrorException);
        _tick.Tick += (_, _) => Show();
        _seek.ValueChanged += (_, e) => { if (!_moving) { _me.Position = TimeSpan.FromSeconds(e.NewValue); Show(); } };
        Unloaded += (_, _) => { _tick.Stop(); _me.Close(); };
        Visibility = Visibility.Collapsed;
    }

    static string T(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    void Show()
    {
        _moving = true;
        _seek.Value = Math.Min(_seek.Maximum, _me.Position.TotalSeconds);
        _moving = false;
        _time.Text = $"{T(_me.Position)} / {(_me.NaturalDuration.HasTimeSpan ? T(_me.NaturalDuration.TimeSpan) : "?")}";
    }

    async void Load()
    {
        _tick.Stop();
        _seek.Maximum = 0;
        _time.Text = "0:00";
        _note.Visibility = Visibility.Collapsed;
        _me.Source = null;
        _converted = false;
        var m = Media;
        var playable = m is { Exists: true } && (m.Kind == "audio" || m.Kind == "video" && !AudioOnly);
        _me.Visibility = m?.Kind == "video" ? Visibility.Visible : Visibility.Collapsed;
        Visibility = playable ? Visibility.Visible : Visibility.Collapsed;
        if (playable && m!.Kind == "video" && await Open()) { _me.Play(); _me.Pause(); } // shows the first frame and the length
    }

    /// <summary>The file opened in the player, on first play for audio: a portable case's is written out of the zip then,
    /// and SILK audio (WeChat voice messages) is decoded into the case's audio cache and its WAV played (<see cref="SilkAudio"/>).</summary>
    async Task<bool> Open()
    {
        if (_me.Source is not null) return true;
        if (Media is not { } m) return false;
        try
        {
            _time.Text = Core.Loc.T("Opening…");
            // a WAV decoded for listening is a utility file: the player says nothing of it, only the original counts (Task 99)
            var (file, _, _) = await Task.Run(() => m.AudioFolders is { Length: > 0 } f ? SilkAudio.Playable(m, f) : (m.PlayableFile(), null, null));
            if (Media != m) return false;
            _me.Source = new Uri(file);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or DllNotFoundException or BadImageFormatException or AiException)
        {
            if (Media == m) _time.Text = (e is System.IO.IOException or UnauthorizedAccessException ? Core.Loc.T("Cannot read the file") : Core.Loc.T("Cannot play")) + ": " + e.Message;
        }
        return _me.Source is not null;
    }

    /// <summary>Windows' player could not open the file: a video (an iPhone's HEVC) is converted once by LEXIS's ffmpeg and
    /// the conversion played (<see cref="SilkAudio.ViewableVideo"/>); otherwise, or when that fails too, <see cref="Explain"/>.</summary>
    async void Failed(Exception error)
    {
        if (!_converted && Media is { Kind: "video", AudioFolders: { Length: > 0 } folders } m && WhisperCpp.BundledFfmpeg is not null)
        {
            _converted = true;
            _time.Text = Core.Loc.T("Opening…");
            try
            {
                var v = await Task.Run(() => SilkAudio.ViewableVideo(m, folders));
                if (Media != m) return;
                if (v is { } ok)
                {
                    _me.Source = new Uri(ok.File); // a utility file for viewing: the player says nothing of it (Task 99)
                    _time.Text = "0:00";
                    _me.Play();
                    _me.Pause(); // the first frame and the length
                    return;
                }
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or AiException or System.ComponentModel.Win32Exception)
            {
                if (Media != m) return;
                error = e;
            }
        }
        _time.Text = Core.Loc.T("Cannot play") + ": " + error.Message;
        Explain();
    }

    /// <summary>Windows' player could not decode the file: says which codecs it holds, read by LEXIS's own ffmpeg, and that
    /// the system's player (with its codec extensions, HEVC for an iPhone video) may play it.</summary>
    async void Explain()
    {
        if (Media is not { } m || _me.Source is not { IsFile: true } src || WhisperCpp.BundledFfmpeg is not { } ff) return;
        string? codecs = null;
        try { codecs = await VideoFrames.CodecsOf(ff, _converted ? await Task.Run(m.LocalFile) : src.LocalPath, CancellationToken.None); } // the original's codecs, never the conversion's
        catch (Exception e) when (e is AiException or System.ComponentModel.Win32Exception or System.IO.IOException) { }
        if (Media != m) return;
        _note.Text = Core.Loc.T("Windows' player cannot decode this file ({0}): “Open with default program” plays it with the system's player, which needs Microsoft's codec extensions (HEVC Video Extensions for an iPhone video).",
            codecs ?? Core.Loc.T("codec not recognised"));
        _note.Visibility = Visibility.Visible;
    }
}
