using System.IO;
using System.Net;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using AleappReader.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace AleappReader.App.Views;

/// <summary>Leaflet in WebView2. Case data reaches the page only as JSON and is rendered with textContent, never as HTML.</summary>
public partial class MapView : UserControl
{
    // Leaflet, markercluster and protomaps-leaflet are embedded (Map/) and written beside map.html: nothing is loaded from a CDN.
    // Content-Security-Policy from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS), with aleappreader.tiles added to
    // img-src and connect-src for our offline pmtiles/mbtiles backgrounds: the page reaches only its own files, the
    // thumbnails, the offline tiles and, when chosen, the online tiles.
    const string Html = """
        <!doctype html><html><head><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https://aleappreader.thumb https://aleappreader.tiles https://tile.openstreetmap.org; connect-src https://aleappreader.tiles; base-uri 'none'; form-action 'none'">
        <link rel="stylesheet" href="leaflet.css"><link rel="stylesheet" href="MarkerCluster.css"><link rel="stylesheet" href="MarkerCluster.Default.css">
        <style>html,body,#m{height:100%;margin:0;background:#eef1f5;font:12px Segoe UI}.lbl{white-space:pre-wrap;width:max-content;max-width:280px}
        .th{position:relative;width:40px;height:40px;box-sizing:border-box;border:2px solid var(--c);border-radius:4px;background:#fff;overflow:hidden}
        .th img{width:100%;height:100%;object-fit:cover;display:block}
        .th.none{border:none;background:none;overflow:visible}
        .th.none::after{content:'';position:absolute;left:13px;top:13px;width:10px;height:10px;border:2px solid var(--c);border-radius:7px;background:#fff}
        .num{background:none;border:none;box-shadow:none;padding:0;font-weight:600;color:#222}.num::before{display:none}</style>
        <script src="leaflet.js"></script><script src="leaflet.markercluster.js"></script><script src="protomaps-leaflet.js"></script>
        </head><body><div id="m"></div><script>
        const map = L.map('m', {preferCanvas:true, maxZoom:19}).setView([20,0], 2); // markercluster needs a maxZoom also with no background
        map.attributionControl.setPrefix('Leaflet'); // text, no link: a click must not take the page away from the map
        // one background at a time, swapped only when it changes: a re-render of the points keeps the tiles loaded
        let base = null, baseKey = '';
        // activities (shops, businesses, places) from zoom 16 on a pmtiles map: the Overture places when installed, else the
        // map's own pois layer. Pushed last, the rule has the lowest priority, so road and place labels win. A circle and a
        // text, not IconSymbolizer (it draws at the wrong size when devicePixelRatio is not 2). Painted in the tiles, so
        // always under the case markers.
        let poiRule = null, poisOn = true;
        // whole underscore-separated words of the kind, the first group that matches wins: 'barber' is no bar, 'public_*' no
        // pub, 'car_park' is transport, 'beer_garden' food; a fire or police station keeps the colour of the rest; parks last.
        // ponytail: a kind is matched by its words, not by meaning; one these lists miss draws in the colour of the rest
        const poiColors = [['fire_station|police_station', '#6A5B8F'], ['station|bus_stop|aerodrome|airport|ferry|parking|car_park|fuel', '#1A8CBD'],
          ['hospital|clinic|pharmacy|doctor|doctors|dentist|health', '#F2567A'], ['restaurant|cafe|bar|pub|food|bakery|ice_cream|beer_garden', '#CB6704'],
          ['school|university|college|library|museum|theatre|cinema', '#315BCF'], ['shop|shopping|store|supermarket|mall|market|marketplace', '#EF56BA'],
          ['park|garden|forest|nature|playground|zoo|beach', '#20834D']].map(([w, c]) => [new RegExp('(^|_)(' + w + ')(_|$)'), c]);
        const poiColor = kind => poiColors.find(([re]) => re.test(kind ?? ''))?.[1] ?? '#6A5B8F';
        function poiRuleFor(bg) {
          const ov = !!bg.placesUrl, kind = ov ? 'basic_category' : 'kind', fill = (z, f) => poiColor(f.props[kind]);
          return {dataSource: ov ? 'ov' : '', dataLayer: ov ? 'place' : 'pois', minzoom: 16, visible: poisOn,
            filter: ov ? (z, f) => f.props.confidence >= 0.65 : (z, f) => (f.props.min_zoom ?? 16) + 1 <= z,
            symbolizer: new protomapsL.GroupSymbolizer([new protomapsL.CircleSymbolizer({radius: 3, fill, stroke: '#fff', width: 1.5}),
              new protomapsL.OffsetTextSymbolizer({labelProps: ov ? ['@name'] : ['name:' + bg.lang, 'name'], fill, stroke: '#fff', width: 1,
                offsetX: 6, offsetY: 4.5, font: '400 11px sans-serif'})])};
        }
        function setBackground(bg) {
          const key = JSON.stringify(bg);
          if (key === baseKey) return;
          baseKey = key;
          if (base) { map.removeLayer(base); base = null; }
          poiRule = null;
          if (bg.kind === 'online')
            base = L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {maxZoom:19, attribution:'&copy; OpenStreetMap contributors'});
          else if (bg.kind === 'pmtiles') {
            // the Overture places (z14 only) are a second source; the basemap stays under '', the key the flavor's rules read
            const data = bg.placesUrl ? {sources: {'': {url:bg.url, maxDataZoom:bg.maxZoom}, ov: {url:bg.placesUrl, maxDataZoom:14}}}
                                      : {url:bg.url, maxDataZoom:bg.maxZoom};
            base = protomapsL.leafletLayer({...data, flavor:'light', lang:bg.lang, maxZoom:19,
              attribution: bg.overlayAttribution ? bg.attribution + ' &middot; ' + bg.overlayAttribution : bg.attribution});
            poiRule = poiRuleFor(bg);
            base.labelRules.push(poiRule); // the layer's labelers read this same array
          }
          else if (bg.kind === 'mbtiles')
            base = L.tileLayer(bg.url, {maxNativeZoom:bg.maxZoom, maxZoom:19, attribution:bg.attribution});
          if (base) base.addTo(map);
        }
        // the Activities switch: the rule stays and is hidden or shown, and the labels are laid out again
        function setPois(on) {
          if (on === poisOn) return;
          poisOn = on;
          if (!poiRule) return;
          poiRule.visible = on;
          base.clearLayout();
          base.rerenderTiles();
        }
        const T = /*T*/null, fmt = (t, v) => t.replace('{0}', () => v);
        let layer = null;
        const colors = ['#1f7ae0','#e8590c','#2b8a3e','#ae3ec9','#c92a2a','#0c8599','#e67700','#5f3dc4'];
        let focusMk = null;
        let routeLayer = null, tracks = [];
        // a position from a picture or video shows the picture (served from memory by the app); a dot when it has none
        function thumb(src, media, color, at) {
          const box = document.createElement('div'); box.className = 'th'; box.style.setProperty('--c', color);
          const img = document.createElement('img');
          img.onerror = () => { img.remove(); box.className = 'th none'; };
          img.src = 'https://aleappreader.thumb/' + src + '/' + encodeURIComponent(media);
          box.appendChild(img);
          return L.marker(at, {icon: L.divIcon({html: box, className: '', iconSize: [40, 40]})});
        }
        // the route: positions in time order, per device; those closer than ~30 px at this zoom make one stop, so a
        // zoomed-out map shows few stops and a zoomed-in one each position
        function drawRoute() {
          if (routeLayer) { map.removeLayer(routeLayer); routeLayer = null; }
          if (!tracks.length) return;
          routeLayer = L.layerGroup();
          for (const t of tracks) {
            const stops = [];
            for (const [lat, lon, time] of t.pts) {
              const px = map.latLngToLayerPoint([lat, lon]), last = stops[stops.length - 1];
              if (last && last.px.distanceTo(px) < 30) { last.to = time; last.n++; }
              else stops.push({lat, lon, px, from: time, to: time, n: 1});
            }
            L.polyline(stops.map(s => [s.lat, s.lon]), {color: t.color, weight: 3, opacity: 0.75}).addTo(routeLayer);
            stops.forEach((s, i) => {
              const mk = L.circleMarker([s.lat, s.lon], {radius: 9, color: t.color, weight: 2, fillColor: '#fff', fillOpacity: 1});
              const div = document.createElement('div'); div.className = 'lbl';
              div.textContent = (t.name ? t.name + '\n' : '') + fmt(T.stop, i + 1) + (s.n > 1 ? ' (' + fmt(T.positions, s.n) + ')' : '') +
                '\n' + (s.from === s.to ? s.from : fmt(T.since, s.from) + '\n' + fmt(T.until, s.to));
              mk.bindPopup(div);
              if (stops.length <= 400) mk.bindTooltip(String(i + 1), {permanent: true, direction: 'center', className: 'num'});
              mk.addTo(routeLayer);
            });
          }
          routeLayer.addTo(map);
        }
        map.on('zoomend', drawRoute);
        // a record holding a route (From and To, Starting and Final): its positions joined in route order by a dashed line,
        // the straight line between them, not the way travelled. Its popup asks LEXIS for the estimated route along the roads
        // (EstimatedRoutes, offline), drawn by drawEstimated as a solid line and kept while the journey is shown.
        let journeyLayer = null, legs = new Map(), lastPoints = [];
        const estimated = new Map(); // 'source:row' -> the estimated route's line
        function drawJourneys(points) {
          if (journeyLayer) { map.removeLayer(journeyLayer); journeyLayer = null; }
          legs = new Map();
          for (const [lat, lon, src, row, label, col, media, epoch, time, dev, step, app] of points)
            if (step != null) {
              const k = src + ':' + row;
              if (!legs.has(k)) legs.set(k, {src, row, app, color: col || colors[src % colors.length], pts: []});
              legs.get(k).pts.push([step, lat, lon]);
            }
          for (const [k, line] of estimated) if (!legs.has(k)) { map.removeLayer(line); estimated.delete(k); }
          if (!legs.size) return;
          journeyLayer = L.layerGroup();
          for (const j of legs.values()) {
            const line = L.polyline(j.pts.sort((a, b) => a[0] - b[0]).map(p => [p[1], p[2]]), {color: j.color, weight: 3, opacity: 0.8, dashArray: '8 6'});
            const div = document.createElement('div'); div.className = 'lbl'; div.textContent = T.journey;
            const ask = document.createElement('div'); ask.style.marginTop = '6px';
            ask.append(T.estimate + ' ');
            for (const [profile, name] of [['Car', T.car], ['Foot', T.foot], ['Bicycle', T.bicycle]]) {
              const a = document.createElement('a'); a.href = '#'; a.textContent = name; a.style.marginRight = '8px';
              a.onclick = ev => { ev.preventDefault(); ask.textContent = T.computing; window.chrome.webview.postMessage({route: [j.src, j.row], profile}); };
              ask.appendChild(a);
            }
            div.appendChild(ask);
            if (j.app && j.pts.length >= 2) { // the maps app the journey comes from: LEXIS asks and records the send before the browser opens
              const open = document.createElement('div'); open.style.marginTop = '6px';
              open.append((j.app === 'google' ? T.openGoogle : T.openApple) + ' ');
              for (const [profile, name] of [['Car', T.car], ['Foot', T.foot], ['Bicycle', T.bicycle]]) {
                const a = document.createElement('a'); a.href = '#'; a.textContent = name; a.style.marginRight = '8px';
                a.onclick = ev => { ev.preventDefault(); window.chrome.webview.postMessage({open: [j.src, j.row], profile}); };
                open.appendChild(a);
              }
              div.appendChild(open);
            }
            line.bindPopup(div);
            line.addTo(journeyLayer);
          }
          journeyLayer.addTo(map);
        }
        // LEXIS's answer: the estimated route of a journey (null when there is none: the reason is shown by LEXIS)
        function drawEstimated(src, row, shape, label) {
          const k = src + ':' + row;
          map.closePopup();
          if (shape === null) { drawJourneys(lastPoints); return; } // the journey's popup again asks, not "computing"
          if (estimated.has(k)) map.removeLayer(estimated.get(k));
          const line = L.polyline(shape, {color: legs.get(k)?.color || '#c92a2a', weight: 4, opacity: 0.9});
          const div = document.createElement('div'); div.className = 'lbl'; div.textContent = label;
          line.bindPopup(div).addTo(map);
          estimated.set(k, line);
          line.openPopup();
        }
        // right-click: LEXIS opens "Get address" where the mouse is, for a marker, every point of a cluster, or the place
        // clicked. Each handler stops the event, so a marker's right-click does not reach the map's own handler too.
        function askAddress(e, at, points) {
          L.DomEvent.stopPropagation(e);
          const xy = map.mouseEventToContainerPoint(e.originalEvent); // a marker's own containerPoint is its anchor, not the mouse
          window.chrome.webview.postMessage({ctx: {at, xy: [xy.x, xy.y], points}});
        }
        map.on('contextmenu', e => { const p = e.latlng.wrap(); askAddress(e, [p.lat, p.lng], []); });
        // zones of interest: a circle of the radius set, numbered, darker where devices were there together
        let zoneLayer = null, zonesShown = false; // while zones are drawn, a re-render keeps the view where the examiner is
        function drawZones(zones) {
          if (zoneLayer) { map.removeLayer(zoneLayer); zoneLayer = null; }
          if (!zones.length) return;
          zoneLayer = L.layerGroup();
          for (const [lat, lon, radius, n, text, together] of zones) {
            const c = L.circle([lat, lon], {radius, color: together ? '#c92a2a' : '#5f3dc4', weight: 2, fillOpacity: together ? 0.25 : 0.12});
            const div = document.createElement('div'); div.className = 'lbl'; div.textContent = text;
            c.bindPopup(div);
            c.on('click', () => window.chrome.webview.postMessage({zone: n}));
            c.bindTooltip(String(n), {permanent: zones.length <= 300, direction: 'center', className: 'num'});
            c.addTo(zoneLayer);
          }
          zoneLayer.addTo(map);
        }
        function focusZone(lat, lon, radius) { map.fitBounds(L.latLng(lat, lon).toBounds(radius * 3), {maxZoom: 18}); }
        // a click on the map itself (a case marker, zone or stop opens its popup, which stops the click): LEXIS looks for the
        // activity there and answers with showPoi, or not at all when there is none
        map.on('click', e => {
          if (!poiRule || !poisOn || map.getZoom() < 16) return;
          const p = e.latlng.wrap();
          window.chrome.webview.postMessage({poi: [p.lat, p.lng, Math.round(map.getZoom())]});
        });
        // html: built and HTML-encoded by LEXIS (MapView.PoiHtml)
        function showPoi(lat, lon, html) { L.popup({maxWidth: 280}).setLatLng([lat, lon]).setContent(html).openOn(map); }
        // keep: only the labels changed (a new address), the view stays where the examiner is
        function render(points, background, focus, route, zones, keep, journeys) {
          setBackground(background);
          if (layer) map.removeLayer(layer);
          // a group of positions at one spot (or still grouped at the closest zoom) is listed beside the map, with when
          // each was recorded, instead of spreading into dots that look like further places
          layer = L.markerClusterGroup({chunkedLoading:true, zoomToBoundsOnClick:false, spiderfyOnMaxZoom:false});
          layer.on('clustercontextmenu', e => { const c = e.layer.getLatLng(); askAddress(e, [c.lat, c.lng], e.layer.getAllChildMarkers().map(m => m.sr)); });
          layer.on('clusterclick', e => {
            const b = e.layer.getBounds();
            if (b.getNorthEast().distanceTo(b.getSouthWest()) < 5 || map.getZoom() >= 19)
              window.chrome.webview.postMessage({spot: e.layer.getAllChildMarkers().map(m => m.sr), at: [e.layer.getLatLng().lat, e.layer.getLatLng().lng]});
            else e.layer.zoomToBounds({padding:[20,20], maxZoom:19});
          });
          const byDevice = new Map();
          if (route)
            for (const [lat, lon, src, row, label, col, media, epoch, time, dev] of points)
              if (epoch !== null) {
                if (!byDevice.has(dev)) byDevice.set(dev, {name: dev, color: col || '#c92a2a', all: []});
                byDevice.get(dev).all.push([lat, lon, time, epoch]);
              }
          tracks = [...byDevice.values()].map(t => ({name: t.name, color: t.color,
            pts: t.all.sort((a, b) => a[3] - b[3]).filter((p, i, a) => i === 0 || p[0] !== a[i - 1][0] || p[1] !== a[i - 1][1])}));
          for (const [lat, lon, src, row, label, col, media] of points) {
            const color = col || colors[src % colors.length];
            const mk = media ? thumb(src, media, color, [lat, lon])
                             : L.circleMarker([lat, lon], {radius:6, color, weight:2, fillOpacity:0.6});
            const div = document.createElement('div'); div.className = 'lbl'; div.textContent = label;
            mk.bindPopup(div);
            mk.sr = [src, row];
            mk.on('contextmenu', e => askAddress(e, [lat, lon], [[src, row]]));
            mk.on('click', () => window.chrome.webview.postMessage({s:src, r:row, at:[lat, lon]}));
            layer.addLayer(mk);
          }
          map.addLayer(layer);
          if (focusMk) { map.removeLayer(focusMk); focusMk = null; }
          if (focus) { focusMk = L.circleMarker(focus, {radius:12, color:'#c92a2a', weight:3, fill:false}).addTo(map); if (!keep) map.setView(focus, 16); }
          else if (points.length && !zonesShown && !keep) map.fitBounds(layer.getBounds(), {maxZoom:15, padding:[20,20]});
          zonesShown = zones.length > 0;
          drawRoute();
          lastPoints = journeys ? points : []; // the recorded routes only when asked: off, their lines hide the positions
          drawJourneys(lastPoints);
          drawZones(zones);
        }
        window.chrome.webview.postMessage({ready:true});
        </script></body></html>
        """;

    const string Host = "aleappreader.map", ThumbHost = "aleappreader.thumb", TilesHost = Core.OfflineMaps.TilesHost;
    MapViewModel? _vm;
    bool _ready;

    public MapView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) { _vm.PointsChanged -= Render; _vm.LabelsChanged -= Relabel; _vm.ZoneFocused -= FocusZone; _vm.PropertyChanged -= OnVmChanged; }
            _zonesWindow?.Close();
            _vm = e.NewValue as MapViewModel;
            // the tab control keeps this view and swaps its map: a map out of sight missed JourneyRoads.Changed
            if (_vm is not null) { _vm.PointsChanged += Render; _vm.LabelsChanged += Relabel; _vm.ZoneFocused += FocusZone; _vm.PropertyChanged += OnVmChanged; _vm.RefreshRoads(); }
            if (_vm is { IsCoPresence: true }) Dispatcher.BeginInvoke(ShowZones, System.Windows.Threading.DispatcherPriority.Loaded);
            Render();
        };
        // "Get address" from any view: the marker labels show the new addresses (AddressCommand.Refresh, set in MapView.xaml)
        Loaded += async (_, _) => { Core.JourneyRoads.Changed += RoadsChanged; _vm?.RefreshRoads(); await (_init ??= InitAsync()); AskBackground(); };
        Unloaded += (_, _) => { Core.JourneyRoads.Changed -= RoadsChanged; _zonesWindow?.Close(); ClosePois(); };
    }

    // raised on a worker thread: InvokeAsync, never Invoke (JourneyRoads.Forget waits on the UI thread)
    void RoadsChanged() => Dispatcher.InvokeAsync(() => _vm?.RefreshRoads());

    Task? _init; // once: Loaded comes again each time the view is shown
    async Task InitAsync()
    {
        if (Web.CoreWebView2 is not null) return;
        try
        {
            var data = MediaViewer.WebData;
            await Web.EnsureCoreWebView2Async(await MediaViewer.SharedEnvironment());
            var core = Web.CoreWebView2!;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true; // no popups out of the map
            core.WebMessageReceived += OnMessage;
            // marker pictures and offline maps: answered by LEXIS, never fetched from anywhere (these hosts do not exist)
            core.AddWebResourceRequestedFilter($"https://{ThumbHost}/*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter($"https://{TilesHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResource;
            // Served from a virtual https host, not NavigateToString: tile servers refuse requests without a Referer
            // (OpenStreetMap answers "Access blocked"), and a data: page sends none.
            var dir = Path.Combine(data, "..", "map");
            Directory.CreateDirectory(dir);
            var labels = JsonSerializer.Serialize(new { stop = Core.Loc.T("Stop {0}"), positions = Core.Loc.T("{0} positions"), since = Core.Loc.T("From {0}"), until = Core.Loc.T("To {0}"),
                journey = Core.Loc.T("Route recorded in one record: the straight line between its positions, in route order, not the way travelled"),
                estimate = Core.Loc.T("Estimated route:"), car = Core.EstimatedRoutes.Name(Core.RouteProfile.Car), foot = Core.EstimatedRoutes.Name(Core.RouteProfile.Foot),
                bicycle = Core.EstimatedRoutes.Name(Core.RouteProfile.Bicycle), computing = Core.Loc.T("Computing the estimated route: reading the OSM data may take a few minutes…"),
                openGoogle = Core.Loc.T("Open in {0} (its own route today):", Core.MapLinks.Name(Core.MapApp.Google)),
                openApple = Core.Loc.T("Open in {0} (its own route today):", Core.MapLinks.Name(Core.MapApp.Apple)) });
            File.WriteAllText(Path.Combine(dir, "map.html"), Html.Replace("/*T*/null", labels));
            WriteLibraries(dir);
            core.SetVirtualHostNameToFolderMapping(Host, dir, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Navigate($"https://{Host}/map.html");
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            Web.Visibility = Visibility.Collapsed;
            WebError.Visibility = Visibility.Visible;
            WebError.Text = Core.Loc.T("The map needs the Microsoft Edge WebView2 runtime") + ": " + e.Message;
        }
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("ready", out _)) { _ready = true; Render(); return; }
        if (root.TryGetProperty("ctx", out var ctx)) { AddressMenu(ctx); return; }
        if (root.TryGetProperty("spot", out var spot) && spot.ValueKind == JsonValueKind.Array)
        {
            _vm?.ShowSpot([.. spot.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Array && x.GetArrayLength() == 2
                    && x[0].TryGetInt32(out _) && x[1].TryGetInt64(out _)).Select(x => (x[0].GetInt32(), x[1].GetInt64()))], At(root));
            return;
        }
        if (root.TryGetProperty("zone", out var zone) && zone.TryGetInt32(out var n) && _vm?.ZoneRows.FirstOrDefault(z => z.Zone.Number == n) is { } picked)
        {
            ShowZones();
            _vm.SelectedZone = picked;
            return;
        }
        if (root.TryGetProperty("poi", out var poi) && poi.ValueKind == JsonValueKind.Array && poi.GetArrayLength() == 3 && poi[0].TryGetDouble(out var lat)
            && poi[1].TryGetDouble(out var lon) && poi[2].TryGetInt32(out var zoom) && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && zoom is >= 0 and <= 19)
        {
            _ = ShowPoiAsync(lat, lon, zoom);
            return;
        }
        if (root.TryGetProperty("route", out var journey) && journey.ValueKind == JsonValueKind.Array && journey.GetArrayLength() == 2
            && journey[0].TryGetInt32(out var jSrc) && journey[1].TryGetInt64(out var jRow) && root.TryGetProperty("profile", out var pf)
            && Enum.TryParse<Core.RouteProfile>(pf.GetString(), out var profile))
        {
            _ = EstimateAsync(jSrc, jRow, profile);
            return;
        }
        if (root.TryGetProperty("open", out var link) && link.ValueKind == JsonValueKind.Array && link.GetArrayLength() == 2
            && link[0].TryGetInt32(out var lSrc) && link[1].TryGetInt64(out var lRow) && root.TryGetProperty("profile", out var lp)
            && Enum.TryParse<Core.RouteProfile>(lp.GetString(), out var lProfile))
        {
            OpenInMaps(lSrc, lRow, lProfile);
            return;
        }
        if (root.TryGetProperty("s", out var s) && root.TryGetProperty("r", out var r) &&
            s.TryGetInt32(out var src) && r.TryGetInt64(out var row))
        {
            _vm?.ShowSpot([(src, row)], At(root)); // the list beside the map follows the point clicked
            _vm?.SelectPoint(src, row);
        }
    }

    // where the page says the click was: a row with several coordinate pairs (start and end) has a marker at each
    static (double, double)? At(JsonElement root) =>
        root.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Array && at.GetArrayLength() == 2
        && at[0].TryGetDouble(out var lat) && at[1].TryGetDouble(out var lon) ? (lat, lon) : null;

    /// <summary>The map's right-click menu, "Get address", where the page says the mouse is: for the marker or cluster under
    /// it, else for the position clicked.</summary>
    void AddressMenu(JsonElement ctx)
    {
        if (_vm is not { } vm || !ctx.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.Array || at.GetArrayLength() != 2
            || !at[0].TryGetDouble(out var lat) || !at[1].TryGetDouble(out var lon) || Core.GeoExtractor.Coord(lat, lon) is null
            || !ctx.TryGetProperty("xy", out var xy) || xy.ValueKind != JsonValueKind.Array || xy.GetArrayLength() != 2
            || !xy[0].TryGetDouble(out var x) || !xy[1].TryGetDouble(out var y)) return;
        IReadOnlyList<(int Src, long Row)> keys = ctx.TryGetProperty("points", out var pts) && pts.ValueKind == JsonValueKind.Array
            ? [.. pts.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 2 && p[0].TryGetInt32(out _) && p[1].TryGetInt64(out _))
                .Select(p => (p[0].GetInt32(), p[1].GetInt64()))]
            : [];
        var (points, device) = vm.AddressPoints(lat, lon, keys);
        // WPF does not see the mouse over the WebView2 window, so the menu opens at the point the page gave (CSS px = DIP at zoom 1)
        var menu = new ContextMenu { PlacementTarget = Web, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, HorizontalOffset = x, VerticalOffset = y };
        menu.Items.Add(AddressCommand.Item(() => points, () => 0, () => device));
        menu.IsOpen = true;
    }

    async void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var (env, vm) = (Web.CoreWebView2.Environment, _vm);
        var deferral = e.GetDeferral();
        var uri = new Uri(e.Request.Uri);
        e.Response = uri.Host == TilesHost ? await Tile(env, uri, e.Request.Headers) : await Thumbnail(env, uri, vm);
        deferral.Complete();
    }

    static async Task<CoreWebView2WebResourceResponse> Thumbnail(CoreWebView2Environment env, Uri uri, MapViewModel? vm)
    {
        byte[]? png = null;
        try
        {
            var parts = uri.AbsolutePath.Trim('/').Split('/', 2);
            if (vm is not null && parts.Length == 2 && int.TryParse(parts[0], out var src))
                png = await Task.Run(() => vm.Thumbnail(src, Uri.UnescapeDataString(parts[1])));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException
                                      or COMException or Microsoft.Data.Sqlite.SqliteException) { }
        return png is null ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
            : env.CreateWebResourceResponse(new MemoryStream(png), 200, "OK", "Content-Type: image/png");
    }

    // An offline map, by its id in the settings only: a .pmtiles, and the Overture places installed with it (from
    // map.Places.Path only), in single ranges (protomaps-leaflet's reads); an .mbtiles tile by zoom, column and TMS row.
    // Any other id or path gets 404.
    static async Task<CoreWebView2WebResourceResponse> Tile(CoreWebView2Environment env, Uri uri, CoreWebView2HttpRequestHeaders headers)
    {
        const string cors = $"Access-Control-Allow-Origin: https://{Host}";
        CoreWebView2WebResourceResponse Status(int code, string why) => env.CreateWebResourceResponse(null, code, why, cors);
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (Settings.Current.OfflineMaps.FirstOrDefault(m => m.Id == parts[0]) is not { } map) return Status(404, "Not Found");
        try
        {
            if (map.Kind == "pmtiles" && parts is [_, "map.pmtiles" or "places.pmtiles"] && (parts[1] == "map.pmtiles" ? map.Path : map.Places?.Path) is { } file)
            {
                if (!headers.Contains("Range")) return Status(400, "Bad Request");
                var range = headers.GetHeader("Range");
                if (await Task.Run(() => Core.OfflineMaps.ReadRange(file, range)) is not { } p) return Status(416, "Range Not Satisfiable");
                return env.CreateWebResourceResponse(new MemoryStream(p.Data), 206, "Partial Content",
                    $"Content-Type: application/octet-stream\nContent-Range: bytes {p.Start}-{p.End}/{p.Total}\nContent-Length: {p.Data.Length}\nAccept-Ranges: bytes\n{cors}");
            }
            if (map.Kind == "mbtiles" && parts.Length == 4 && int.TryParse(parts[1], out var z) && int.TryParse(parts[2], out var x) && int.TryParse(parts[3], out var y))
                return await Task.Run(() => Core.MbTiles.Tile(map.Path, z, x, y)) is { } tile
                    ? env.CreateWebResourceResponse(new MemoryStream(tile), 200, "OK", $"Content-Type: {Core.MbTiles.ContentType(tile)}\n{cors}")
                    : Status(404, "Not Found");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or Microsoft.Data.Sqlite.SqliteException) { } // Argument: a path an edited settings file left empty
        return Status(404, "Not Found");
    }

    /// <summary>Writes the embedded map libraries (map/… resources) beside map.html, each whole or not at all; one another
    /// LEXIS window has open stays as it is.</summary>
    internal static void WriteLibraries(string dir)
    {
        var asm = typeof(MapView).Assembly;
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("map/", StringComparison.Ordinal)))
        {
            var path = Path.Combine(dir, name[4..].Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
            var part = $"{path}.{Environment.ProcessId}.part";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var s = asm.GetManifestResourceStream(name)!)
                using (var f = File.Create(part)) s.CopyTo(f);
                File.Move(part, path, true); // a write cut short leaves a .part, never half a library
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException && File.Exists(path)) { } // the same file, in use by another window (a Move over it: access denied)
            finally { try { File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
        }
    }

    // once per run, on the first map: no background chosen yet and no offline map, so the map draws none until the examiner
    // installs one or chooses online; closed without a choice, it asks again at the next start
    static bool _askedBackground;

    void AskBackground()
    {
        if (_askedBackground || _vm is null || Web.CoreWebView2 is null || Settings.Current.MapBackground is not null || Settings.Current.OfflineMaps.Count > 0) return;
        _askedBackground = true;
        var a = MessageBox.Show(Window.GetWindow(this),
            Core.Loc.T("No offline map is installed: the map is drawn without a background, and nothing about the places shown leaves this computer.") + "\n\n" +
            Core.Loc.T("Yes: install an offline map.   No: use OpenStreetMap online (its tile servers see the areas viewed).   Cancel: not now (asked again at the next start)."),
            Core.Loc.T("Map background"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (a == MessageBoxResult.Yes) OfflineMaps_Click(this, new RoutedEventArgs());
        else if (a == MessageBoxResult.No) _vm.Background = Core.OfflineMaps.Online;
    }

    // the areas already offered in this run (west, south, east, north): positions all inside them are not offered again,
    // whatever filter or redraw shows them; an answer, or the offline maps window closed, is not asked again for them
    static readonly List<double[]> _askedAreas = [];
    // a MessageBox or the offline maps window pumps messages: a redraw under them does not open a second offer
    static bool _asking;
    bool _askQueued;

    /// <summary>On an offline background, positions shown that no installed map holds: offers a map for their area, once per area per run.</summary>
    void AskUncovered()
    {
        _askQueued = false;
        if (_asking || _vm is null || !IsLoaded || Web.CoreWebView2 is null) return;
        var missing = _vm.Uncovered();
        if (missing.All(q => _askedAreas.Any(b => q.Lon >= b[0] && q.Lat >= b[1] && q.Lon <= b[2] && q.Lat <= b[3]))
            || Core.OfflineMapSetup.PointsArea(missing) is not { } area) return;
        _askedAreas.Add(area);
        _asking = true;
        try { Offer(missing.Count, area); }
        finally { _asking = false; }
    }

    void Offer(int missing, double[] area)
    {
        var a = MessageBox.Show(Window.GetWindow(this),
            Core.Loc.T("Positions outside the installed offline maps: {0}. There the map draws no background.", missing) + "\n\n" +
            Core.Loc.T("Download an offline map for their area?"),
            Core.Loc.T("Map background"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (a != MessageBoxResult.Yes) return;
        ClosePois();
        OfflineMapsWindow.Run(Window.GetWindow(this), area);
        _vm.RefreshBackgrounds();
    }

    Core.EstimatedRoutes? _routes;
    bool _routing;

    /// <summary>The estimated route of the journey a record holds (spec 2026-11-09-estimated-route-design.md, revisions 2 and 3): on
    /// the road data built in the background for the report when they hold it (<see cref="Core.JourneyRoads.Built"/>), at once
    /// and beside a read that may be running; else on the road data of the smallest offline map that holds it
    /// (<see cref="Core.OfflineMaps.RoadsFor"/>), else the OSM file chosen, else, on the examiner's answer, a file chosen now or
    /// the online engine (<see cref="Core.OnlineRoutes"/>, its send logged first with the device's AI sends). Drawn beside the
    /// straight line with its label, or the reason there is none. One read of a file at a time, off the UI thread.</summary>
    async Task EstimateAsync(int src, long row, Core.RouteProfile profile)
    {
        if (_vm is null || Web.CoreWebView2 is null) return;
        var pts = _vm.Journey(src, row);
        string? label = null;
        IReadOnlyList<(double Lat, double Lon)>? shape = null;
        var online = false;
        var file = pts.Count < 2 ? null : Core.OfflineMaps.RoadsFor(Settings.Current.OfflineMaps, pts) ?? (Settings.Current.OsmRoutingFile is { } k && File.Exists(k) ? k : null);
        var built = file is not null && _vm.Sources.ElementAtOrDefault(src)?.Session is { } session ? Core.JourneyRoads.Find(session)?.Built(file, pts) : null;
        var held = built is null; // a read of the file is one at a time; the built file is not
        if (pts.Count >= 2 && (!held || !_routing))
        {
            if (held) _routing = true;
            try
            {
                if (file is null)
                    switch (AskOnline(pts.Count))
                    {
                        case MessageBoxResult.Yes: // nothing is sent when the log fails
                            online = LogSend(src, new Core.AiProvider(Core.OnlineRoutes.Engine, Core.AiKind.OpenAi, "https://" + Core.OnlineRoutes.Host), profile.ToString().ToLowerInvariant(),
                                "Estimated route: online routing", $"{Core.OnlineRoutes.Host}: {pts.Count} positions rounded to 4 decimals\n{Core.OnlineRoutes.Url(pts, profile)}\n" + string.Join("\n", Core.OnlineRoutes.Sent(pts)));
                            break;
                        case MessageBoxResult.No: file = OsmFile(true); break;
                    }
                (Core.EstimatedRoute? Route, string? Why) r = (null, null);
                if (online) r = await Core.OnlineRoutes.Compute(pts, profile, CancellationToken.None);
                else if (file is not null)
                {
                    if (held && _routes?.PbfPath != file) _routes = new Core.EstimatedRoutes(file);
                    var routes = held ? _routes! : new Core.EstimatedRoutes(file); // the area kept for the reads stays
                    r = await Task.Run(() => routes.Compute(pts, profile, built));
                }
                if (r.Route is not null) (shape, label) = (r.Route.Shape, Label(r.Route));
                else if (r.Why is not null) MessageBox.Show(Window.GetWindow(this), r.Why, Core.Loc.T("Estimated route"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception e) // a third-party reader of a file, or a service on the internet: any failure is told, never a crash
            {
                MessageBox.Show(Window.GetWindow(this), online ? Core.Loc.T("The online service could not be reached: {0}", e.Message) : Core.Loc.T("The OSM data could not be read: {0}", e.Message),
                    Core.Loc.T("Estimated route"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { if (held) _routing = false; }
        }
        if (Web.CoreWebView2 is null) return;
        _ = Web.CoreWebView2.ExecuteScriptAsync(FormattableString.Invariant($"drawEstimated({src}, {row}, {(shape is null ? "null" : JsonSerializer.Serialize(shape.Select(p => new[] { p.Lat, p.Lon })))}, {JsonSerializer.Serialize(label)})"));
    }

    /// <summary>No road data on this computer holds the journey: Yes online, No a file chosen now, Cancel none.</summary>
    MessageBoxResult AskOnline(int n) => MessageBox.Show(Window.GetWindow(this),
        Core.Loc.T("No road data on this computer holds this journey.") + "\n\n" +
        Core.Loc.T("Yes: compute it online. Its {0} positions are sent, rounded to 4 decimals, to {1} ({2}), which keeps them in its log; the send is recorded with the AI sends of the device.", n, Core.OnlineRoutes.Host, Core.OnlineRoutes.Engine) + "\n" +
        Core.Loc.T("No: choose an OpenStreetMap file (.osm.pbf) on this computer.") + "\n" +
        Core.Loc.T("Cancel: no estimated route."),
        Core.Loc.T("Estimated route"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);

    /// <summary>Logs a send with the AI sends of the journey's device before it is made (the online engine, the maps links);
    /// false (and told) when it cannot be logged, so nothing is sent.</summary>
    bool LogSend(int src, Core.AiProvider provider, string model, string purpose, string sent)
    {
        try
        {
            var s = _vm?.Sources.ElementAtOrDefault(src)?.Session ?? throw new System.IO.IOException("the journey's device is not on the map");
            Core.AiStore.For(s).LogSend(provider, model, purpose, sent);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            MessageBox.Show(Window.GetWindow(this), Core.Loc.T("The send could not be recorded, so nothing was sent: {0}", e.Message), provider.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Opens the journey a record holds in the maps app it comes from (spec revision 3, part B): asked first (No the
    /// default), the send recorded with the device's AI sends, then the default browser. The page only shows the link: the app
    /// is taken again from the artifact here, never from a URL in the evidence. The map's WebView never navigates.</summary>
    void OpenInMaps(int src, long row, Core.RouteProfile profile)
    {
        if (_vm?.Sources.ElementAtOrDefault(src) is not { } source || Core.MapLinks.AppOf(source.Artifact) is not { } app) return;
        var pts = _vm.Journey(src, row);
        if (pts.Count < 2) return;
        var (url, host, leftOut) = Core.MapLinks.For(app, pts, profile);
        var name = Core.MapLinks.Name(app);
        IReadOnlyList<(double Lat, double Lon)> sent = leftOut == 0 ? pts : [pts[0], pts[^1]];
        var ask = Core.Loc.T("{0} positions of this journey are sent, rounded to 4 decimals, to {1}.", sent.Count, host) + "\n"
            + (leftOut > 0 ? Core.Loc.T("{0} positions between the first and the last are left out: {1} opens a route with two positions only.", leftOut, name) + "\n" : "")
            + Core.Loc.T("{0} computes its own route today between these positions: not the route recorded on the device.", name) + "\n"
            + Core.Loc.T("The default browser keeps the address in its history and in the account it syncs to, and LEXIS cannot remove it.") + "\n\n"
            + Core.Loc.T("Open it?");
        if (MessageBox.Show(Window.GetWindow(this), ask, name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!LogSend(src, new Core.AiProvider(name, Core.AiKind.OpenAi, "https://" + host), profile.ToString().ToLowerInvariant(), "Journey opened in " + name,
                $"{host}: {sent.Count} positions rounded to 4 decimals\n{url}\n" + string.Join("\n", Core.OnlineRoutes.Sent(sent)))) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // e.Message of Process.Start holds the URL, so the positions: only the system's reason, or the type
            var why = e is System.ComponentModel.Win32Exception w ? new System.ComponentModel.Win32Exception(w.NativeErrorCode).Message : e.GetType().Name;
            MessageBox.Show(Window.GetWindow(this), Core.Loc.T("The default browser could not be opened: {0}", why), name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static string Label(Core.EstimatedRoute r)
    {
        var t = TimeSpan.FromSeconds(r.Seconds);
        var online = r.Engine == Core.OnlineRoutes.Engine;
        return (online
                   ? Core.Loc.T("Estimated route {0}: the way {1} chooses on its OpenStreetMap data ({2}) between the positions of the record, rounded to 4 decimals, from the nearest road to each one; not the way travelled.",
                       Core.EstimatedRoutes.Name(r.Profile), r.Engine, r.OsmDate == "" ? Core.Loc.T("date not given by the server") : Core.Loc.T("data of {0}", r.OsmDate))
                   : Core.Loc.T("Estimated route {0}: the way {1} chooses on the OpenStreetMap data {2} ({3}) between the positions of the record, from the nearest road to each one; not the way travelled.",
                       Core.EstimatedRoutes.Name(r.Profile), r.Engine, r.OsmFile, r.OsmDate == "" ? Core.Loc.T("date not recorded in the file") : Core.Loc.T("data of {0}", r.OsmDate)))
               + "\n" + Core.Loc.T("Distance {0:N1} km, time {1} (estimated by the engine)", r.Meters / 1000, $"{(int)t.TotalHours}:{t.Minutes:00}")
               + "\n© OpenStreetMap contributors" + (online ? " · openstreetmap.org/fixthemap" : "");
    }

    /// <summary>The OSM file the estimated routes are computed on: the one chosen, else (or when <paramref name="change"/>)
    /// asked for and kept in the settings. Null when none is chosen.</summary>
    string? OsmFile(bool change)
    {
        if (!change && Settings.Current.OsmRoutingFile is { } kept && File.Exists(kept)) return kept;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Core.Loc.T("OpenStreetMap data for the estimated routes (.osm.pbf, read on this computer)"),
            Filter = "OpenStreetMap (*.osm.pbf)|*.osm.pbf",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return null;
        Settings.Current.OsmRoutingFile = dlg.FileName;
        Settings.Current.Save();
        Core.JourneyRoads.PrepareAll(Settings.Current.OfflineMaps, dlg.FileName);
        return dlg.FileName;
    }

    void OsmData_Click(object sender, RoutedEventArgs e) => OsmFile(true);

    void OfflineMaps_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        ClosePois(); // the window may delete or replace the files read for the activities
        OfflineMapsWindow.Run(Window.GetWindow(this), _vm.PointsArea());
        _vm.RefreshBackgrounds();
    }

    void Render() => Render(false);

    /// <summary>The markers again with their new labels, without moving the map (after "Get address").</summary>
    void Relabel() => Render(true);

    void Render(bool keep)
    {
        if (!_ready || _vm is null || Web.CoreWebView2 is null) return;
        if (!keep && !_askQueued) // after the drawing, not inside it; one pending at a time
        {
            _askQueued = true;
            Dispatcher.BeginInvoke(AskUncovered, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        _ = Web.CoreWebView2.ExecuteScriptAsync( // setPois first: a background made by render takes the switch as it is
            $"setPois({(_vm.Pois ? "true" : "false")}); render({_vm.VisiblePointsJson()}, {_vm.BackgroundJson()}, {_vm.FocusJson()}, {(_vm.Route ? "true" : "false")}, {_vm.ZonesJson()}, {(keep ? "true" : "false")}, {(_vm.Journeys ? "true" : "false")})");
    }

    ZonesWindow? _zonesWindow;

    /// <summary>The zones' window opens when the zones are turned on, and closes with them; the Activities switch shows or
    /// hides the activities without drawing the points again.</summary>
    void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MapViewModel.Pois) && _ready && Web.CoreWebView2 is not null)
            _ = Web.CoreWebView2.ExecuteScriptAsync(_vm!.Pois ? "setPois(true)" : "setPois(false)");
        if (e.PropertyName != nameof(MapViewModel.ShowZones)) return;
        if (_vm!.ShowZones) ShowZones(); else _zonesWindow?.Close();
    }

    void ShowZones()
    {
        if (_vm is null) return;
        if (_zonesWindow is null)
        {
            _zonesWindow = new ZonesWindow(_vm, Window.GetWindow(this));
            _zonesWindow.Closed += (_, _) => _zonesWindow = null;
            _zonesWindow.Show();
        }
        else _zonesWindow.Activate();
    }

    void ZonesList_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is { ShowZones: false }) _vm.ShowZones = true; else ShowZones();
    }

    void Splitter_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) => ZonesPanel.MaxHeight = double.PositiveInfinity;

    void FocusZone(Core.Zone z)
    {
        if (!_ready || _vm is null || Web.CoreWebView2 is null) return;
        _ = Web.CoreWebView2.ExecuteScriptAsync(FormattableString.Invariant($"focusZone({z.Lat}, {z.Lon}, {_vm.ZoneRadius})"));
    }

    // ---- activities: a click on the map itself, at zoom 16 or more, shows the nearest one ----

    // per map id: the reader of its activities and the file it reads, kept while the view is loaded (its directories and
    // decoded tiles stay cached between clicks), let go when the view unloads or the offline maps window opens.
    // ponytail: a map deleted or replaced from Settings > Offline maps while a loaded map tab holds its reader still goes
    // (Pmtiles opens with FileShare.Delete): a replaced places file is read from its new file at the next click, which lets the old
    // one go; a deleted map's reader is let go when the tab unloads or opens the offline maps window (another LEXIS process keeps
    // reading the old file until then); release the readers from that window too if it matters.
    readonly Dictionary<string, (Core.TileReader Reader, bool Overture, string? Release, string File)> _poiReaders = [];
    int _poiAsk; // the latest click: the answer to an older one is dropped

    /// <summary>Opens a popup on the activity nearest the click, within 12 px at that zoom; none found, no popup.</summary>
    async Task ShowPoiAsync(double lat, double lon, int zoom)
    {
        if (_vm is null || Settings.Current.OfflineMaps.FirstOrDefault(m => m.Id == _vm.Background && m.Kind == "pmtiles") is not { } map) return;
        var ask = ++_poiAsk;
        (double Lat, double Lon) at = (lat, lon);
        string html;
        try
        {
            var (reader, overture, release, _) = PoiReader(map);
            if (await Task.Run(() => { lock (reader) return Core.PoiFinder.Nearest(reader, overture, lat, lon, zoom, Core.Loc.Language, release); }) is not { } poi) return;
            at = (poi.Lat, poi.Lon);
            html = PoiHtml(poi);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException)
        {
            // InvalidOperation also covers ObjectDisposed: the file was let go while it was read (and the answer is dropped)
            html = WebUtility.HtmlEncode(Core.Loc.T("The activities could not be read: {0}", x.Message));
        }
        if (ask != _poiAsk || !_ready || Web.CoreWebView2 is null) return;
        _ = Web.CoreWebView2.ExecuteScriptAsync(FormattableString.Invariant($"showPoi({at.Lat}, {at.Lon}, {JsonSerializer.Serialize(html)})"));
    }

    /// <summary>The activities of a map: its Overture places at zoom 14, checked as at install (fail closed), else the map's
    /// own pois layer at its zoom, up to 15. The places are used when their file exists and passes the install check, as
    /// OfflineMaps.Background does for the page. Opened once per map, and again when the file changed.</summary>
    (Core.TileReader Reader, bool Overture, string? Release, string File) PoiReader(Core.OfflineMap map)
    {
        var places = map.Places is { } p && File.Exists(p.Path) && Core.OfflineMaps.PlacesUsable(p.Path) ? p : null;
        var file = places?.Path ?? map.Path;
        if (_poiReaders.TryGetValue(map.Id, out var r) && r.File == file) return r;
        if (_poiReaders.Remove(map.Id, out var old)) old.Reader.Archive.Dispose();
        var archive = Core.Pmtiles.Open(file); // read-only, in this process: a header and a directory, on the UI thread
        try
        {
            if (places is not null) Core.Overture.Check(archive.Header, Core.Overture.Places);
            var zoom = places is null ? Math.Min(15, map.MaxZoom) : Core.OfflineMapSetup.OverlayZoom;
            return _poiReaders[map.Id] = (new Core.TileReader(archive, zoom), places is not null, places?.Release, file);
        }
        catch { archive.Dispose(); throw; }
    }

    /// <summary>Lets go of the map files read for the activities: a file deleted or replaced meanwhile goes once its reader is disposed.</summary>
    void ClosePois()
    {
        _poiAsk++;
        foreach (var r in _poiReaders.Values) r.Reader.Archive.Dispose();
        _poiReaders.Clear();
    }

    /// <summary>The popup of an activity, every text HTML-encoded; a website is plain text, not a link, so a click cannot take
    /// the page away from the map.</summary>
    static string PoiHtml(Core.Poi p)
    {
        static string H(string s) => WebUtility.HtmlEncode(s);
        var source = string.Join(", ", new[] { p.Dataset, p.License }.OfType<string>().Where(s => s != ""));
        string[] lines = [$"<b>{H(p.Name)}</b>", H(p.Category), .. p.Phones.Select(H), .. p.Websites.Select(H), .. p.Emails.Select(H),
            source == "" ? "" : H(Core.Loc.T("Source: {0}", source)), p.Release is null ? "" : H(Core.Loc.T("Overture release {0}", p.Release))];
        return string.Join("<br>", lines.Where(l => l != ""));
    }
}
