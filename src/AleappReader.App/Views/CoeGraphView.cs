using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;
using AleappReader.Core.Coe;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AleappReader.App.Views;

/// <summary>The COE as a graph of objects (segnalazioni Task 49), drawn by Cytoscape.js in WebView2 like the map: the element at the
/// centre, its phones, per phone a group per kind of event, the people and apps of each group, the file's copies, the links between
/// groups and their ties to the element with how many and why (gold, dotted, as on the lanes). Task 85: a click on a group lists its
/// events at the side, in time order, instead of opening them as branches. "Only proven ties" hides what holds no event of
/// <see cref="CoeNets.ProvenRefs"/>; with none (a COE on a period) it is off.</summary>
public sealed class CoeGraphView : UserControl
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(CoeViewModel), typeof(CoeGraphView),
        new PropertyMetadata(null, (d, e) => ((CoeGraphView)d).Hook(e.OldValue as CoeViewModel, e.NewValue as CoeViewModel)));
    public CoeViewModel? Model { get => (CoeViewModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }

    const string Host = "aleappreader.coegraph";
    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    readonly WebView2 _web = new();
    readonly TextBlock _error = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
    bool _ready;
    Task? _init;
    CoeGraph? _graph;
    IReadOnlyList<CoeLink>? _links;
    object? _review;   // the AI notes the tips were built with (null: notes off)

    static string ProvenTip => Core.Loc.T("The element's records, what is tied to them by the same file, a cited name or id or the same party, and the same file or message reached from these on any phone");
    readonly CheckBox _proven = new() { Content = Core.Loc.T("Only proven ties"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        ToolTip = ProvenTip };

    public CoeGraphView()
    {
        var proven = _proven;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(proven, true);
        proven.Click += (_, _) => Post(new { proven = proven.IsChecked == true });
        var fit = new Button { Content = Core.Loc.T("Fit"), Padding = new Thickness(10, 2, 10, 2) };
        fit.Click += (_, _) => Post(new { cmd = "fit" });
        var hint = new TextBlock { Text = Core.Loc.T("Click a group to list its events at the side"),
            Foreground = System.Windows.Media.Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
        bar.Children.Add(proven); bar.Children.Add(fit); bar.Children.Add(hint);
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar); root.Children.Add(_error); root.Children.Add(_web);
        Content = root;
        Loaded += async (_, _) => await (_init ??= InitAsync()); // once: Loaded comes again each time the tab is shown
    }

    void Hook(CoeViewModel? old, CoeViewModel? now)
    {
        if (old is not null) old.GraphChanged -= Render;
        if (now is not null) now.GraphChanged += Render;
        _graph = null;
        Render();
    }

    async Task InitAsync()
    {
        if (_web.CoreWebView2 is not null) return;
        try
        {
            var data = MediaViewer.WebData;
            await _web.EnsureCoreWebView2Async(await MediaViewer.SharedEnvironment());
            var core = _web.CoreWebView2!;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.WebMessageReceived += OnMessage;
            var dir = Path.Combine(data, "..", "map");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "coegraph.html"), Html);
            MapView.WriteLibraries(dir);
            core.SetVirtualHostNameToFolderMapping(Host, dir, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Navigate($"https://{Host}/coegraph.html");
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            _web.Visibility = Visibility.Collapsed;
            _error.Visibility = Visibility.Visible;
            _error.Text = Core.Loc.T("The graph needs the Microsoft Edge WebView2 runtime") + ": " + e.Message;
        }
    }

    void Post(object message)
    {
        if (_ready) _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }

    /// <summary>A new graph or new links: the whole net again; otherwise (a click elsewhere) only the selected event.</summary>
    void Render()
    {
        if (!_ready || Model is not { Graph: { } g } m) return;
        var notes = m.ShowAiNotes ? m.EventNotes : null;
        if (!ReferenceEquals(g, _graph) || !ReferenceEquals(m.Links, _links) || !ReferenceEquals(notes, _review))
        {
            (_graph, _links, _review) = (g, m.Links, notes);
            var net = CoeNets.Build(g, m.Links, [.. m.Devices.Select(d => d.Shown)], m.Zone, m.Episodes, m.FocusShown);
            // nothing proven (a COE on a period): the filter would leave only the phones, so it is off and says why
            var any = net.Nodes.Any(n => n.Kind == "group" && n.Proven);
            if (!any && _proven.IsChecked == true) { _proven.IsChecked = false; Post(new { proven = false }); }
            _proven.IsEnabled = any;
            _proven.ToolTip = any ? ProvenTip : Core.Loc.T("Nothing in this COE is tied to an element by proof (a COE on a period has no element): there is nothing to filter");
            var byNode = notes is null ? null : g.Events.ToLookup(CoeNets.GroupId);
            // Task 50 and 112: a node's tip adds what the AI answer shown says of its events (its first two points citing them)
            string Tip(CoeNetNode n)
            {
                if (byNode is null) return n.Tip;
                var about = byNode[n.Id].SelectMany(m.NotesOf).Distinct().Take(2).ToList();
                return about.Count == 0 ? n.Tip : n.Tip + "\n" + string.Join("\n", about.Select(a => "✦ " + a));
            }
            Post(new
            {
                nodes = net.Nodes.Select(n => new { id = n.Id, kind = n.Kind, label = n.Label, tip = Tip(n), anchor = n.Anchor, proven = n.Proven,
                    count = n.Count, focus = n.Focus }),
                edges = net.Edges.Select((e, i) => new { id = "x" + i, source = e.From, target = e.To, kind = e.Kind, label = e.Label, proven = e.Proven }),
            });
        }
        if (m.Selected is { } s) Post(new { sel = CoeNets.GroupId(s) });   // the group holding the event chosen elsewhere
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("ready", out _)) { _ready = true; _graph = null; Render(); return; }
        if (root.TryGetProperty("g", out var g) && g.GetString() is { } id && Model?.Graph is { } graph)
            Model.ShowList([.. graph.Events.Where(e => CoeNets.GroupId(e) == id)]);
    }

    const string Html = """
        <!DOCTYPE html><html><head><meta charset="utf-8">
        <style>html,body,#cy{margin:0;height:100%;width:100%;overflow:hidden;font-family:'Segoe UI',sans-serif;background:#fff}
        #tip{position:absolute;display:none;max-width:420px;padding:6px 8px;background:#fffde7;border:1px solid #ccc;font-size:12px;white-space:pre-wrap;pointer-events:none;z-index:9}</style>
        <script src="cytoscape.min.js"></script></head><body><div id="cy"></div><div id="tip"></div><script>
        const post = m => window.chrome.webview.postMessage(m), tip = document.getElementById('tip');
        const cy = cytoscape({ container: document.getElementById('cy'), wheelSensitivity: 0.3, minZoom: 0.05, maxZoom: 3, style: [
          { selector: 'node', style: { 'label': 'data(label)', 'font-size': 11, 'text-wrap': 'wrap', 'text-max-width': 170, 'text-valign': 'bottom',
            'text-margin-y': 4, 'color': '#263238', 'background-color': '#90a4ae', 'width': 22, 'height': 22, 'border-color': '#546e7a', 'border-width': 1 } },
          { selector: 'node[kind="element"]', style: { 'shape': 'star', 'background-color': '#c62828', 'width': 52, 'height': 52, 'font-size': 14, 'font-weight': 'bold' } },
          { selector: 'node[kind="device"]', style: { 'shape': 'round-rectangle', 'background-color': '#37474f', 'width': 44, 'height': 30, 'font-weight': 'bold' } },
          { selector: 'node[kind="group"]', style: { 'shape': 'round-rectangle', 'background-color': '#bbdefb', 'border-color': '#1565c0', 'border-width': 2,
            'width': 'mapData(count, 1, 500, 30, 70)', 'height': 'mapData(count, 1, 500, 24, 50)' } },
          { selector: 'node[kind="group"][?proven]', style: { 'border-color': '#daa520', 'border-width': 4 } },
          { selector: 'node[kind="group"][?anchor]', style: { 'background-color': '#ffcdd2' } },
          { selector: 'node[kind="person"]', style: { 'background-color': '#8e24aa' } },
          { selector: 'node[kind="app"]', style: { 'shape': 'hexagon', 'background-color': '#00897b' } },
          { selector: 'node[kind="file"]', style: { 'shape': 'rectangle', 'background-color': '#6d4c41', 'width': 18, 'height': 24 } },
          { selector: 'node[kind="episode"]', style: { 'shape': 'round-tag', 'background-color': '#7e57c2', 'width': 34, 'height': 26, 'font-weight': 'bold', 'color': '#4527a0' } },
          { selector: 'node[?focus]', style: { 'border-color': '#7e57c2', 'border-width': 5, 'border-style': 'double' } },
          { selector: 'edge', style: { 'width': 1.3, 'curve-style': 'bezier', 'line-color': '#b0bec5', 'target-arrow-shape': 'triangle', 'target-arrow-color': '#b0bec5',
            'arrow-scale': 0.8, 'label': 'data(label)', 'font-size': 9, 'text-rotation': 'autorotate', 'text-opacity': 0, 'color': '#37474f',
            'text-background-color': '#fff', 'text-background-opacity': 0.8 } },
          { selector: 'edge[count > 0]', style: { 'width': 'mapData(count, 1, 50, 1.5, 6)' } },
          { selector: 'edge[kind="episode"]', style: { 'line-color': '#b39ddb', 'line-style': 'dashed', 'target-arrow-shape': 'none' } },
          { selector: 'edge[kind="tie"]', style: { 'line-color': '#daa520', 'target-arrow-color': '#daa520', 'line-style': 'dotted', 'width': 2.2 } },
          { selector: 'edge[kind="AiProposed"]', style: { 'line-style': 'dashed', 'line-color': '#7e57c2', 'target-arrow-color': '#7e57c2' } },
          { selector: '.lit', style: { 'text-opacity': 1, 'width': 3 } },
          { selector: 'node.sel', style: { 'border-color': '#ff6f00', 'border-width': 5 } },
          { selector: '.np', style: { 'display': 'none' } } ] });
        let proven = false, fitted = true;   // fitted: the view not moved by hand since the last fit, so a resize (maximize) fits it again
        cy.on('scrollzoom pinchzoom dragpan', () => fitted = false);
        window.addEventListener('resize', () => { if (fitted) { cy.resize(); cy.fit(cy.elements(':visible'), 30); } });
        function layout(first) {
          if (first) fitted = true;
          cy.elements(':visible').layout({ name: 'cose', animate: !first, randomize: first, fit: first, padding: 30, nodeRepulsion: () => 9000,
            idealEdgeLength: () => 70, componentSpacing: 60, nodeDimensionsIncludeLabels: true }).run();
        }
        function filter() {
          cy.elements().removeClass('np');
          if (proven) cy.elements().filter(x => !x.data('proven') && x.data('kind') !== 'element').addClass('np');
        }
        function select(n) { cy.elements().removeClass('lit sel'); n.addClass('sel'); n.connectedEdges().addClass('lit'); }
        // a group lists its events at the side (Task 85); any node lights its ties
        cy.on('tap', 'node', ev => { const n = ev.target; select(n); if (n.data('kind') === 'group') post({ g: n.id() }); });
        cy.on('tap', ev => { if (ev.target === cy) cy.elements().removeClass('lit sel'); });
        cy.on('mouseover', 'node, edge', ev => {
          const x = ev.target, text = x.isNode() ? [x.data('label'), x.data('tip')].filter(Boolean).join('\n') : x.data('label');
          if (!text) return;
          tip.textContent = text; tip.style.display = 'block';
          tip.style.left = (ev.renderedPosition.x + 14) + 'px'; tip.style.top = (ev.renderedPosition.y + 14) + 'px';
        });
        cy.on('mouseout', 'node, edge', () => tip.style.display = 'none');
        window.chrome.webview.addEventListener('message', e => {
          const m = e.data;
          if (m.nodes) {
            cy.elements().remove();
            cy.add(m.nodes.map(d => ({ group: 'nodes', data: d })).concat(m.edges.map(d => ({ group: 'edges', data: d }))));
            filter(); layout(true);
          }
          if ('proven' in m) { proven = m.proven; filter(); layout(false); }
          if (m.cmd === 'fit') { fitted = true; cy.fit(cy.elements(':visible'), 30); }
          if (m.sel) {
            const n = cy.getElementById(m.sel);
            if (n.empty()) return;
            fitted = false; select(n); cy.animate({ center: { eles: n } }, { duration: 300 });
          }
        });
        post({ ready: true });
        </script></body></html>
        """;
}
