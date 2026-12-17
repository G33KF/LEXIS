using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace AleappReader.App.Views;

public partial class RecordDetailsView : UserControl
{
    /// <summary>The field's structured value decoded in its own window.</summary>
    void OpenParsed(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Field { Kind: { } kind } f) ParsedValueWindow.Show(f.Name, f.Raw ?? f.Value, kind);
    }

    static AleappReader.Core.PlistNode? NodeOf(object sender) => (sender as MenuItem)?.DataContext as AleappReader.Core.PlistNode;
    void CopyPath(object sender, RoutedEventArgs e) { if (NodeOf(sender) is { } n) Clipboard.SetText(n.Path); }
    void CopyValue(object sender, RoutedEventArgs e) { if (NodeOf(sender) is { } n) Clipboard.SetText(n.Value); }
    void ExplainField(object sender, RoutedEventArgs e) { if ((sender as MenuItem)?.DataContext is Field f) _vm?.ExplainField(f); }
    void Translation_LostFocus(object sender, RoutedEventArgs e) => _vm?.SaveTranslation();

    /// <summary>False in the media window, whose viewer shows the file: the fields only.</summary>
    public bool Preview { get; init; } = true;

    GridLength _preview = new(320);
    DetailsViewModel? _vm;

    public RecordDetailsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.Media.CollectionChanged -= MediaChanged;
            _vm = DataContext as DetailsViewModel;
            if (_vm is not null) _vm.Media.CollectionChanged += MediaChanged;
            Layout();
        };
    }

    void MediaChanged(object? s, NotifyCollectionChangedEventArgs e) => Layout();

    /// <summary>Shows or hides the email HTML or PDF in the preview (filled by Attach).</summary>
    public void ShowHtml(bool on)
    {
        HtmlBox.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Layout();
    }

    /// <summary>The file URI of the PDF shown in the preview: the one place the browser may load besides data: URIs.</summary>
    string? _pdfUri;

    /// <summary>Fills the preview from <paramref name="vm"/> from now on: called once by the window hosting the pane (main, COE analysis).</summary>
    public void Attach(DetailsViewModel vm)
    {
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DetailsViewModel.Html)) _ = ShowHtmlAsync(vm); };
        vm.Media.CollectionChanged += (_, _) => _ = ShowHtmlAsync(vm);   // a PDF among the media
    }

    /// <summary>Email HTML is evidence, not a web page: scripts off, and every request (remote images, tracking
    /// pixels, links) is answered locally with 403, so viewing a message never contacts its sender. A record without
    /// HTML whose media hold a PDF shows that PDF the same way, from the report's copy.</summary>
    Task? _sandbox;
    async Task ShowHtmlAsync(DetailsViewModel vm)
    {
        var html = vm.Html;
        var pdf = html is null ? vm.Pdf : null;
        string? pdfUri = null;
        try { pdfUri = pdf is null ? null : new Uri(pdf.LocalFile()).AbsoluteUri; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        ShowHtml(html is not null || pdfUri is not null);
        if (html is null && pdfUri is null) { _pdfUri = null; return; }
        if (html is null && pdfUri == _pdfUri && HtmlView.CoreWebView2 is not null) return; // shown already
        try
        {
            // once: a record chosen while the first start is under way waits for it instead of starting it again
            await (_sandbox ??= MediaViewer.Sandbox(HtmlView, u => u.StartsWith("data:", StringComparison.Ordinal) || u == _pdfUri));
            if (html is null) { _pdfUri = pdfUri; HtmlView.CoreWebView2!.Navigate(pdfUri); return; }
            _pdfUri = null;
            // ponytail: NavigateToString caps at 2 MB; the largest real body seen is ~120 KB, so longer ones are cut.
            if (vm.Html == html) HtmlView.NavigateToString(html.Length <= 600_000 ? html : html[..600_000]);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            ShowHtml(false); // no runtime: the text body is still in the fields
        }
    }

    /// <summary>The preview row opens at its last dragged height when there is media or HTML, and closes when there is none.</summary>
    void Layout()
    {
        bool media = Preview && _vm?.Media.Count > 0, html = HtmlBox.Visibility == Visibility.Visible;
        MediaRow.Height = media ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        HtmlRow.Height = html ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        var open = media || html;
        if (PreviewRow.ActualHeight > 0) _preview = new GridLength(PreviewRow.ActualHeight);
        PreviewRow.Height = open ? _preview : new GridLength(0);
        PreviewRow.MinHeight = open ? 80 : 0;
        PreviewSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }
}
