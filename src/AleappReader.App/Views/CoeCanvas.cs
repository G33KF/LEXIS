using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AleappReader.App.ViewModels;
using AleappReader.Core;
using AleappReader.Core.Coe;

namespace AleappReader.App.Views;

/// <summary>The COE drawing: four lanes, time left to right (only the visible part: CoeViewport), one MDL2 glyph per event, closed groups
/// as a circle with the count, arcs coloured by link kind. Wheel = zoom, drag = pan, click = details, double-click = open.</summary>
public sealed class CoeCanvas : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(CoeViewModel), typeof(CoeCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((CoeCanvas)d).Hook(e.OldValue as CoeViewModel, e.NewValue as CoeViewModel)));
    public CoeViewModel? Model { get => (CoeViewModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }

    const double LaneH = 110, Left = 120, Right = 20, Top = 30;
    static readonly Brush[] LaneBrush = [Brushes.SlateGray, Brushes.SeaGreen, Brushes.SteelBlue, Brushes.DarkOrange];
    static readonly Brush Shade = Frozen(28, 0, 0, 0), Band = Frozen(70, 220, 20, 60), Halo = Frozen(60, 255, 200, 0);
    static readonly Brush EpisodeFill = Frozen(22, 0x6B, 0x3F, 0xA0), EpisodeInk = Frozen(255, 0x6B, 0x3F, 0xA0);
    readonly Typeface _font = new("Segoe UI"), _glyphs = new("Segoe MDL2 Assets"), _bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    readonly List<(Rect Hit, object Item)> _hits = [];
    sealed record PartyHit(CoeEvent Ev);
    sealed record BadgeHit;
    sealed record TieHit(CoeEvent Ev);
    static readonly Pen BreakPen = Dashed();
    static readonly Pen TiePen = TieDashed();
    static Pen TieDashed()
    {
        var p = new Pen(Brushes.Goldenrod, 1.6) { DashStyle = DashStyles.Dot };
        p.Freeze();
        return p;
    }

    /// <summary>A bowed line from <paramref name="a"/> to <paramref name="b"/> with an arrowhead at the edge of b's icon
    /// (<paramref name="endR"/>): above the lanes, or to the side for the same instant on two rows. Returns its top, where the
    /// dot that carries the explanation goes.</summary>
    static Point Arrow(DrawingContext dc, Point a, Point b, Brush brush, Pen pen, double endR)
    {
        // the same instant on two devices' rows: bowed to the side, wider for rows further apart (A–C clears B's glyph)
        var mid = Math.Abs(a.X - b.X) < 1 ? new Point(a.X + 30 + Math.Abs(a.Y - b.Y), (a.Y + b.Y) / 2)
            : new Point((a.X + b.X) / 2, Math.Min(a.Y, b.Y) - 28);
        var d = b - mid;
        d.Normalize();
        var tip = b - d * (endR + 2);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open()) { ctx.BeginFigure(a, false, false); ctx.QuadraticBezierTo(mid, tip, true, false); }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
        var side = new Vector(-d.Y, d.X);
        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(tip, true, true);
            ctx.LineTo(tip - d * 9 + side * 4.5, true, false);
            ctx.LineTo(tip - d * 9 - side * 4.5, true, false);
        }
        head.Freeze();
        dc.DrawGeometry(brush, null, head);
        return new Point((a.X + 2 * mid.X + tip.X) / 4, (a.Y + 2 * mid.Y + tip.Y) / 4);
    }
    static Pen Dashed()
    {
        var p = new Pen(Brushes.DarkGray, 1) { DashStyle = DashStyles.Dash };
        p.Freeze();
        return p;
    }
    Point? _drag;
    long _dragFrom;   // where the view started on the axis when the drag began: each move pans from there, so no rounding is lost

    readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    readonly Func<string, bool> _save;

    public CoeCanvas()
    {
        ClipToBounds = true;
        _tip.PlacementTarget = this;
        _save = SavePng;
    }

    internal static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var x = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        x.Freeze();
        return x;
    }

    static Brush LinkBrush(CoeLinkKind k) => k switch
    {
        CoeLinkKind.SameParty => Brushes.SteelBlue,
        CoeLinkKind.DeletedButLogged => Brushes.IndianRed,
        CoeLinkKind.SamePlace => Brushes.SeaGreen,
        CoeLinkKind.SameMedia => Brushes.DarkOrange,
        CoeLinkKind.CausedBy => Brushes.MediumPurple,
        CoeLinkKind.AiProposed => Brushes.DarkCyan,
        CoeLinkKind.CommonParty => Brushes.Teal,
        _ => Brushes.Gray,
    };

    void Hook(CoeViewModel? old, CoeViewModel? now)
    {
        if (old is not null)
        {
            old.GraphChanged -= InvalidateVisual;
            if (old.SavePicture == _save) old.SavePicture = null;
        }
        if (now is not null)
        {
            now.GraphChanged += InvalidateVisual;
            now.SavePicture = _save;
        }
        InvalidateVisual();
    }

    /// <summary>The drawing as it is on screen (the part of the axis in view, the groups as left) saved as a PNG for the export;
    /// false: not laid out yet.</summary>
    bool SavePng(string path)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return false;
        var dpi = VisualTreeHelper.GetDpi(this);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) OnRender(dc);   // the same drawing, off screen
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path);
        enc.Save(f);
        return true;
    }

    double W => Math.Max(1, ActualWidth - Left - Right);
    /// <summary>P6: the lanes from the top, as the version orders them (or the proposal shown, a preview), set at each render.</summary>
    CoeLane[] _order = [.. CoeLayout.DefaultLanes];
    double Y(CoeLane lane) => Top + LaneH * (Array.IndexOf(_order, lane) + 0.5);

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 1200 : available.Width, Top + LaneH * 4 + 30);

    /// <summary>Why a record cannot be seen, as badges on the upper left of its icon (the sentence and the details say it in words):
    /// a red X deleted and recovered, an hourglass view once or disappearing, a barred circle no copy of its file in the report.</summary>
    public static void DrawMarks(DrawingContext dc, IReadOnlyList<CoeEvent> events, Point at, double r)
    {
        var marks = new List<int>();
        if (events.Any(e => ConversationBuilder.IsRecoveredKind(e.Recovery))) marks.Add(0);
        if (events.Any(e => e.Ephemeral)) marks.Add(1);
        else if (events.Any(e => e.NoCopy)) marks.Add(2);
        var white = new Pen(Brushes.White, 1.6);
        for (var i = 0; i < marks.Count; i++)
        {
            var c = new Point(at.X - r * 0.75 - i * 14, at.Y - r * 0.75);
            dc.DrawEllipse(marks[i] switch { 0 => Brushes.Crimson, 1 => Brushes.DarkOrange, _ => Brushes.DimGray }, new Pen(Brushes.White, 1.2), c, 7, 7);
            switch (marks[i])
            {
                case 0:
                    dc.DrawLine(white, new Point(c.X - 3, c.Y - 3), new Point(c.X + 3, c.Y + 3));
                    dc.DrawLine(white, new Point(c.X + 3, c.Y - 3), new Point(c.X - 3, c.Y + 3));
                    break;
                case 1:   // two triangles meeting at the waist
                    var g = new StreamGeometry();
                    using (var s = g.Open())
                    {
                        s.BeginFigure(new Point(c.X - 3, c.Y - 4), true, true);
                        s.PolyLineTo([new Point(c.X + 3, c.Y - 4), new Point(c.X - 3, c.Y + 4), new Point(c.X + 3, c.Y + 4)], true, false);
                    }
                    g.Freeze();
                    dc.DrawGeometry(Brushes.White, null, g);
                    break;
                default:
                    dc.DrawEllipse(null, white, c, 3.5, 3.5);
                    dc.DrawLine(white, new Point(c.X - 2.5, c.Y + 2.5), new Point(c.X + 2.5, c.Y - 2.5));
                    break;
            }
        }
    }

    FormattedText Text(string s, double size, Brush b, Typeface? face = null) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? _font, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        _order = [.. Model?.LanesShown ?? CoeLayout.DefaultLanes];
        var w = ActualWidth;
        var bottom = Top + LaneH * 4;
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, ActualHeight));
        for (var i = 0; i < 4; i++)
        {
            dc.DrawRectangle(i % 2 == 0 ? Brushes.WhiteSmoke : Brushes.White, null, new Rect(0, Top + LaneH * i, w, LaneH));
            dc.DrawText(Text(CoeViewModel.LaneText(_order[i]), 12, LaneBrush[(int)_order[i]]), new Point(8, Top + LaneH * i + 6));
        }
        if (Model is not { Graph: { } g, Viewport: { } vp } m) return;
        double X(long t) => vp.X(t, Left, W);

        // several devices: each lane split into one band per device, tinted in its colour, with its name and a stripe at the left
        // edge, so two devices' records (of the same second too, R7) stay apart and it is clear whose each one is
        const double head = 22, foot = 4;
        var rows = m.IsJoint ? m.Devices.Count : 1;
        var band = (LaneH - head - foot) / rows;
        double Row(CoeEvent e) => rows == 1 ? 0 : head + band * (e.Ref.Device + 0.5) - LaneH / 2;
        if (rows > 1)
            for (var i = 0; i < 4; i++)
                for (var d = 0; d < rows; d++)
                {
                    var y = Top + LaneH * i + head + band * d;
                    var b = BrushOf(m.Devices[d].Color);
                    var tint = b is SolidColorBrush sb ? new SolidColorBrush(sb.Color) { Opacity = 0.12 } : Shade;
                    dc.DrawRectangle(tint, null, new Rect(Left - 8, y + 1, w - Left + 8, band - 2));
                    dc.DrawRectangle(b, null, new Rect(Left - 8, y + 1, 4, band - 2));
                    var label = m.Devices[d].Label;
                    var name = Text(label.Length > 17 ? label[..16] + "…" : label, 10.5, b, _bold);
                    dc.DrawText(name, new Point(Math.Max(4, Left - 14 - name.Width), y + (band - name.Height) / 2));
                }

        // the anchor's period (a line for an instant), the Before/After tails shaded
        if (g.Period is { } period)
        {
            double a = Math.Clamp(X(period.From), Left, Left + W), b = Math.Clamp(X(period.To), Left, Left + W);
            dc.DrawRectangle(Shade, null, new Rect(Left, Top, a - Left, LaneH * 4));
            dc.DrawRectangle(Shade, null, new Rect(b, Top, Left + W - b, LaneH * 4));
            if (period.From == period.To) dc.DrawLine(new Pen(Brushes.Crimson, 1.5), new Point(a, Top), new Point(a, bottom));
            else dc.DrawRectangle(Band, null, new Rect(a, Top, b - a, 3));
        }

        // Task 50 B: the episodes approved (and those of a proposal shown), a band over the time of their records with its title
        foreach (var ep in m.Episodes)
        {
            var times = g.Events.Where(e => ep.Refs.Any(r => CoeLayout.Same(r, e.Ref))).Select(e => e.Epoch).ToList();
            if (times.Count == 0) continue;
            double a = Math.Clamp(X(times.Min()), Left, Left + W), b = Math.Max(Math.Clamp(X(times.Max()), Left, Left + W), a + 4);
            dc.DrawRectangle(EpisodeFill, new Pen(EpisodeInk, 0.8), new Rect(a, Top, b - a, LaneH * 4));
            var title = Text(Cut(ep.Title, 40), 11, EpisodeInk, _bold);
            var at = new Point(Math.Clamp(a + 3, 0, Math.Max(0, w - title.Width)), bottom - title.Height - 3);
            dc.DrawRectangle(Brushes.White, null, new Rect(at.X - 2, at.Y, title.Width + 4, title.Height));
            dc.DrawText(title, at);
        }

        // Task 50: the AI review's description of each lane, in the AI colour on the lane's top strip, when it cites the lane's events
        for (var i = 0; i < 4; i++)
            if (m.LaneTexts.GetValueOrDefault(_order[i]) is { } lt && CoeReview.Describes(lt, _order[i], g.Events))
            {
                var t = Text("✦ " + CoeStoryText.PlainSteps(lt.Text), 11, EpisodeInk);
                (t.MaxTextWidth, t.MaxLineCount, t.Trimming) = (Math.Max(40, W - 170), 1, TextTrimming.CharacterEllipsis);
                dc.DrawText(t, new Point(Left + 4, Top + LaneH * i + 4));
            }

        // time axis: five labels across the visible part, in the version's zone
        for (var i = 0; i <= 4; i++)
        {
            var x = Left + W * i / 4;
            dc.DrawLine(new Pen(Brushes.Gainsboro, 1), new Point(x, Top), new Point(x, bottom));
            var label = Text(CoeLinker.When(vp.Time(x, Left, W), m.Zone), 10, Brushes.Gray);
            dc.DrawText(label, new Point(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, w - label.Width)), bottom + 4));
        }

        // a COE on an element or a file: a dashed line where two of its moments meet (the time between them was not read)
        var lastBreak = double.MinValue;
        foreach (var x in vp.Breaks(Left, W))
        {
            if (x - lastBreak < 3) continue;   // thousands of moments on one screen: no wall of lines
            dc.DrawLine(BreakPen, new Point(x, Top), new Point(x, bottom));
            lastBreak = x;
        }

        var warnings = new List<string>();
        if (g.Truncated) warnings.Add(Core.Loc.T("A lane was cut at {0} events: narrow the period or Before/After.", CoeCollector.LaneCap));
        if (g.Element is { Parts: > 1 } part)
            warnings.Add(Core.Loc.T("Part {0} of {1} ({2}): the other parts hold {3} more records; Previous and Next in the header.", part.Part + 1, part.Parts, part.PartLabel, part.DatedLeft));
        else if (g.Element is { DatedLeft: > 0 } el)
            warnings.Add(Core.Loc.T("{0} more records are found for the anchor: the COE follows the earliest {1}. Limit it to a period to follow the others.", el.DatedLeft, el.Dated));
        if (warnings.Count > 0) // one line ending with an ellipsis inside the canvas, not cut at its edge
        {
            var warn = Text(string.Join("  ", warnings), 12, Brushes.Crimson);
            (warn.MaxTextWidth, warn.MaxLineCount, warn.Trimming) = (Math.Max(50, ActualWidth - Left - 8), 1, TextTrimming.CharacterEllipsis);
            dc.DrawText(warn, new Point(Left, 6));
        }

        // "+n technical events" of the segments in view, at the end of the last one: a click shows or hides them
        var technical = m.Technical.Where(t => t.Segment.To >= vp.From && t.Segment.From <= vp.To).ToList();
        if (technical.Count > 0)
        {
            var badge = Text(Core.Loc.T("+{0} technical events", technical.Sum(t => t.Count)), 11, Brushes.DimGray);
            var at = new Point(Math.Max(Left, Math.Min(X(technical[^1].Segment.To), Left + W) - badge.Width - 6), Top + 4);
            var r = new Rect(at.X - 3, at.Y - 1, badge.Width + 6, badge.Height + 2);
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.Silver, 1), r, 3, 3);
            dc.DrawText(badge, at);
            _hits.Add((r, new BadgeHit()));
        }

        // what is drawn: the visible events of each lane; a closed group once, at its first visible event. An arc ends at its
        // event's own time on the lane, inside a closed group too (a group spans hours when its events are each ≤60 s apart).
        var pos = new Dictionary<CoeRef, Point>();
        var groupOf = new Dictionary<CoeRef, IReadOnlyList<CoeEvent>>();
        var circles = new HashSet<IReadOnlyList<CoeEvent>>();
        var drawn = new List<(CoeEvent Ev, Point At, IReadOnlyList<CoeEvent>? Group)>();
        // the icons: large enough to read the kind at a glance, smaller when the devices share a lane in bands
        var scale = rows > 1 ? Math.Min(0.75, (band - 4) / 40) : 1.0;
        double groupR = 20 * scale;
        double RadiusOf(CoeEvent e) => (m.TierOf(e) == CoeTier.Primary ? 20 : 15) * scale;
        var size = new Dictionary<CoeRef, double>();
        foreach (var lane in Enum.GetValues<CoeLane>())
            foreach (var e in vp.InView(m.LaneEvents(lane)))
            {
                var c = m.ClusterOf(e);
                var at = new Point(X(e.Epoch), Y(lane) + Row(e));
                pos[e.Ref] = at;
                size[e.Ref] = c is not null ? groupR : RadiusOf(e);
                if (c is not null) groupOf[e.Ref] = c;
                if (c is null || circles.Add(c)) drawn.Add((e, at, c));
            }

        // Task 81: an event the record gives a span (a call's duration, an app's time in use): a bar on its lane from its start to
        // its end, under the arcs and the icons; hovering it tells the span. Never guessed: no end in the record, no bar.
        // ponytail: drawn from a start in view; a span begun before the view starts is not drawn until its start is in view
        foreach (var (e, at, c) in drawn)
            if (c is null && e.End is { } end && end > e.Epoch && Math.Min(X(end), Left + W) - at.X >= 2)
            {
                var bar = new Rect(at.X, at.Y - 5, Math.Min(X(end), Left + W) - at.X, 10);
                dc.DrawRoundedRectangle(new SolidColorBrush(((SolidColorBrush)LaneBrush[(int)e.Lane]).Color) { Opacity = 0.4 },
                    new Pen(LaneBrush[(int)e.Lane], 1), bar, 5, 5);
                _hits.Add((bar, e));
            }

        // arcs between visible ends, coloured by kind, with an arrow at the later end; the dot at the top carries rule and explanation
        foreach (var l in m.Links)
        {
            if (!pos.TryGetValue(l.From, out var a) || !pos.TryGetValue(l.To, out var b)) continue;
            if (l.From != l.To && groupOf.TryGetValue(l.From, out var ga) && groupOf.TryGetValue(l.To, out var gb) && ga == gb) continue; // inside one closed group
            var brush = LinkBrush(l.Kind);
            if (l.From == l.To)   // R2: logged with no communication, a dashed ring
            {
                dc.DrawEllipse(null, new Pen(brush, 1) { DashStyle = DashStyles.Dash }, a, 14, 14);
                _hits.Add((new Rect(a.X - 14, a.Y - 14, 28, 6), l));
                continue;
            }
            if (a == b) continue;   // same instant on the same lane: no arc to draw
            var top = Arrow(dc, a, b, brush, new Pen(brush, 1.4) { DashStyle = l.Kind == CoeLinkKind.AiProposed ? DashStyles.Dash : DashStyles.Solid }, size[l.To]);   // AI: dashed
            dc.DrawEllipse(brush, null, top, 3, 3);
            _hits.Add((new Rect(top.X - 6, top.Y - 6, 12, 12), l));
        }

        // the ties the collector found (CoeEvent.Tie): a gold arrow from the nearest anchor in view to the event, for the same
        // file or a cited name or id, and for the selected event whatever its reason; the dot says the reason
        var anchorsAt = drawn.Where(d => d.Ev.IsAnchor && d.Group is null).Select(d => d.At).ToList();
        if (anchorsAt.Count > 0)
            foreach (var (e, at, c) in drawn)
            {
                if (c is not null || e.Tie == CoeTie.None || e.Tie is not (CoeTie.File or CoeTie.Identifier) && m.Selected?.Ref != e.Ref) continue;
                var from = anchorsAt.MinBy(p => Math.Abs(p.X - at.X) + Math.Abs(p.Y - at.Y) / 4);
                if (from == at) continue;
                var top = Arrow(dc, from, at, Brushes.Goldenrod, TiePen, size[e.Ref]);
                dc.DrawEllipse(Brushes.Goldenrod, null, top, 3, 3);
                _hits.Add((new Rect(top.X - 6, top.Y - 6, 12, 12), new TieHit(e)));
            }

        // several devices: each event ringed in its device's colour (the header lists them)
        var device = m.IsJoint ? m.Devices.Select(d => BrushOf(d.Color)).ToList() : null;
        var lastStar = double.MinValue;
        static string Cut(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
        foreach (var (e, at, c) in drawn)
        {
            var brush = e.IsAnchor ? Brushes.Crimson : LaneBrush[(int)e.Lane];
            if (c is not null)
            {
                // a closed group: the count in a ring, a "+" chip that says a click opens it
                dc.DrawEllipse(Brushes.White, new Pen(brush, 3), at, groupR, groupR);
                var count = Text(c.Count.ToString("N0", CultureInfo.CurrentCulture), 14, brush, _bold);
                dc.DrawText(count, new Point(at.X - count.Width / 2, at.Y - count.Height / 2));
                var plus = new Point(at.X + groupR * 0.75, at.Y - groupR * 0.75);
                dc.DrawEllipse(brush, new Pen(Brushes.White, 1.5), plus, 8, 8);
                var sign = Text("+", 13, Brushes.White, _bold);
                dc.DrawText(sign, new Point(plus.X - sign.Width / 2, plus.Y - sign.Height / 2));
                if (device is not null)   // a closed group of a joint COE: one dot per device it holds, in that device's colour
                {
                    var devs = c.Select(x => x.Ref.Device).Distinct().Order().ToList();
                    for (var k = 0; k < devs.Count; k++)
                        dc.DrawEllipse(devs[k] < device.Count ? device[devs[k]] : Brushes.Gray, null, new Point(at.X + (k - (devs.Count - 1) / 2.0) * 10, at.Y + groupR + 5), 4, 4);
                }
                _hits.Add((new Rect(at.X - groupR, at.Y - groupR - 8, 2 * groupR + 8, 2 * groupR + 8), c));
                continue;
            }
            var tier = m.TierOf(e);
            // a filled disc in the lane's colour with the kind's icon in white; a communication with a contact photo shows the photo
            var r = RadiusOf(e);
            var faded = m.IsProposedHidden(e);   // the AI proposal shown would hide it
            if (faded) dc.PushOpacity(0.3);
            if (tier == CoeTier.Primary && m.InPeriod(e)) dc.DrawEllipse(Halo, null, at, r + 7, r + 7);
            if (m.IsHighlighted(e)) dc.DrawEllipse(null, new Pen(Brushes.Gold, 3), at, r + 5, r + 5);
            if (ConversationBuilder.IsRecoveredKind(e.Recovery)) dc.DrawEllipse(null, new Pen(brush, 1.5) { DashStyle = DashStyles.Dash }, at, r + 3, r + 3);
            var ring = device is not null && e.Ref.Device < device.Count ? new Pen(device[e.Ref.Device], 3) : new Pen(Brushes.White, 1.5);
            if (e.Lane == CoeLane.Communications && m.Photos.GetValueOrDefault(e.Party) is { } photo)
            {
                var face = new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
                face.Freeze();
                dc.DrawEllipse(face, ring, at, r, r);
                var badge = new Point(at.X + r * 0.75, at.Y + r * 0.75);
                dc.DrawEllipse(brush, new Pen(Brushes.White, 1.5), badge, 7, 7);
                var small = Text(CoeKinds.GlyphOf(e), 8, Brushes.White, _glyphs);
                dc.DrawText(small, new Point(badge.X - small.Width / 2, badge.Y - small.Height / 2));
            }
            else
            {
                dc.DrawEllipse(brush, ring, at, r, r);
                var glyph = Text(CoeKinds.GlyphOf(e), r * 1.05, Brushes.White, _glyphs);
                dc.DrawText(glyph, new Point(at.X - glyph.Width / 2, at.Y - glyph.Height / 2));
            }
            DrawMarks(dc, [e], at, r);
            if (m.NotesOf(e).Count > 0)   // an AI note (Task 112): a violet dot at the top left, the text in the tooltip
                dc.DrawEllipse(EpisodeInk, new Pen(Brushes.White, 1.2), new Point(at.X - r * 0.75, at.Y - r * 0.75), 4.5, 4.5);
            if (e.IsAnchor)   // the COE's element: a double red ring and a star with its name above, the name only where it does not cover the last one
            {
                dc.DrawEllipse(null, new Pen(Brushes.Crimson, 3), at, r + 9, r + 9);
                var named = Text("★ " + Cut(m.AnchorText, 28), 11, Brushes.Crimson, _bold);
                var star = at.X - named.Width / 2 >= lastStar + 6 ? named : Text("★", 11, Brushes.Crimson, _bold);
                dc.DrawText(star, new Point(at.X - star.Width / 2, at.Y - r - 12 - star.Height));
                if (ReferenceEquals(star, named)) lastStar = at.X + named.Width / 2;
            }
            if (m.Selected?.Ref == e.Ref) dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 3), new Rect(at.X - r - 12, at.Y - r - 12, 2 * r + 24, 2 * r + 24));
            if (faded) dc.Pop();
            _hits.Add((new Rect(at.X - r, at.Y - r, 2 * r, 2 * r), e));
        }

        // the other party of the communications, a label only where it does not cover the last one: a click opens that chat
        var lastX = double.MinValue;
        foreach (var (e, at, c) in drawn)
            if (e.Lane == CoeLane.Communications && c is null && e.PartyShown != "" &&
                Text(e.PartyShown.Length > 18 ? e.PartyShown[..17] + "…" : e.PartyShown, 10, Brushes.SteelBlue) is var party && at.X - party.Width / 2 >= lastX + 6)
            {
                var lp = new Point(at.X - party.Width / 2, at.Y + size[e.Ref] + 4);
                dc.DrawText(party, lp);
                _hits.Add((new Rect(lp, new Size(party.Width, party.Height)), new PartyHit(e)));
                lastX = at.X + party.Width / 2;
            }
    }

    object? HitAt(Point p) => _hits.LastOrDefault(h => h.Hit.Contains(p)).Item;

    /// <summary>A device's colour as the case keeps it (a name or #RRGGBB); gray if it cannot be read.</summary>
    internal static Brush BrushOf(string color)
    {
        try { return new BrushConverter().ConvertFromString(color) as Brush ?? Brushes.Gray; }
        catch (FormatException) { return Brushes.Gray; }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Model?.Viewport is not { } vp) return;
        vp.Zoom(e.Delta > 0 ? 0.8 : 1.25, vp.Time(e.GetPosition(this).X, Left, W));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Model is not { } m) return;
        var p = e.GetPosition(this);
        switch (HitAt(p))
        {
            case CoeEvent ev when e.ClickCount == 2: m.Open(ev); break;
            case CoeEvent ev: m.Select(ev); break;
            case IReadOnlyList<CoeEvent> group: m.ShowList(group); break;   // Task 85: listed at the side, not opened on the lane
            case PartyHit party: _ = m.OpenChat(party.Ev); break;
            case BadgeHit: m.ShowTechnical = !m.ShowTechnical; break;
            case TieHit tie: m.Select(tie.Ev); break;
            default:
                if (e.ClickCount == 2 && p.Y >= Top + LaneH * 4) { m.OpenCoeOnView(); break; }
                _drag = p;
                _dragFrom = m.Viewport?.Start ?? 0;
                CaptureMouse();
                break;
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_drag is { } from && Model?.Viewport is { } vp && e.LeftButton == MouseButtonState.Pressed)
        {
            vp.Pan(_dragFrom + (long)Math.Round((from.X - p.X) / W * vp.Span) - vp.Start);   // along the axis: its breaks are not time
            InvalidateVisual();
            _tip.IsOpen = false;   // the item under the mouse moves away
            return;
        }
        var text = HitAt(p) switch
        {
            CoeEvent ev => (Model!.IsJoint && ev.Ref.Device < Model.Devices.Count ? Model.Devices[ev.Ref.Device].Label + "  " : "")
                + $"{CoeLinker.When(ev.Epoch, Model.Zone)}  {CoeViewModel.KindText(ev.Lane, ev.Kind)}\n{ev.Label}" + (ev.PartyShown != "" ? "\n" + ev.PartyShown : "") + CoeStoryCanvas.Copies(ev)
                + (ev.Tie != CoeTie.None ? "\n" + Core.Loc.T("Tied to the anchor by {0}", CoeSynopsis.TieShown(ev)) : "")
                + (ev.End is { } end ? "\n" + CoeSynopsis.Sentence(ev) + " — " + Core.Loc.T("until {0} ({1} s)", CoeLinker.When(end, Model.Zone), end - ev.Epoch) : "") + Model.NotesText(ev),
            IReadOnlyList<CoeEvent> group => Core.Loc.T("{0} grouped events: click to list them at the side", group.Count),
            CoeLink l => $"{l.Rule}: {l.Explanation}",
            TieHit t => Core.Loc.T("Tied to the anchor by {0}", CoeSynopsis.TieShown(t.Ev)),
            PartyHit h => Core.Loc.T("Open the chat with {0}", h.Ev.PartyShown),
            BadgeHit => Core.Loc.T("Click to show or hide them"),
            _ => null,
        };
        // opened by hand: the ToolTip property, set here, opened only on entering the canvas and then showed the item hovered before
        if (text is null) _tip.IsOpen = false;
        else if (!_tip.IsOpen || (string?)_tip.Content != text)
        {
            _tip.IsOpen = false;
            _tip.Content = text;
            _tip.IsOpen = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e) => _tip.IsOpen = false;

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = null;
        ReleaseMouseCapture();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Model is not { } m || HitAt(e.GetPosition(this)) is not CoeEvent ev) return;
        var menu = new ContextMenu();
        Item(menu, Core.Loc.T("Exclude…"), () =>
        {
            if (InputWindow.Ask(Core.Loc.T("Exclude"), Core.Loc.T("Why is this record excluded from the COE? (required, saved with the new version)"), "") is { } why)
                m.Exclude(ev, why);
        });
        Item(menu, m.IsMarked(ev) ? Core.Loc.T("Remove highlight") : Core.Loc.T("Highlight"), () => m.Highlight(ev));
        Item(menu, Core.Loc.T("Open COE on this…"), () => m.OpenCoeOn(ev));
        if (ev.Where is { } at) Item(menu, Core.Loc.T("Open COE on this place"), () => m.OpenCoeOnPlace(at));
        if (m.AppOf(ev) is { Length: > 0 } app)   // an underscore doubled: WPF reads a single one as the mark of an access key
            Item(menu, Core.Loc.T("Open COE on the app {0}", app.Replace("_", "__")), () => m.OpenCoeOnApp(app));
        menu.Items.Add(AskMenu(m, ev));
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>Task 112: "Ask the AI about this event", the questions ready on one event (shared with the Story).</summary>
    internal static MenuItem AskMenu(CoeViewModel m, CoeEvent ev)
    {
        var ask = new MenuItem { Header = Core.Loc.T("Ask the AI about this event") };
        void Add(string header, Func<CoeEvent, System.Threading.Tasks.Task> act)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => _ = act(ev);
            ask.Items.Add(item);
        }
        Add(Core.Loc.T("Before and after…"), m.AskAround);
        Add(Core.Loc.T("Where it comes from"), m.AskOrigin);
        Add(Core.Loc.T("How it is tied to the anchor"), m.AskTies);
        Add(Core.Loc.T("Explain in the context of the COE"), m.AskExplain);
        return ask;
    }

    static void Item(ContextMenu menu, string header, Action act)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => act();
        menu.Items.Add(item);
    }
}
