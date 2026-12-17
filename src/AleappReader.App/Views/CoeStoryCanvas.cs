using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AleappReader.App.ViewModels;
using AleappReader.Core.Coe;

namespace AleappReader.App.Views;

/// <summary>The Story of a COE as a story told in cards (spec 2026-11-10 §11): the people on top, then one card per step in time
/// order with its time, the face of whom the phone dealt with (contact photo or initial, ringed in the phone's colour), the kind
/// as a large icon, a plain sentence, its detail and the outcome of the checks in words. Device use and places are small grey
/// cards, the technical events between steps one muted line, the record the chain starts from a red line. Fixed layout: the
/// same COE is drawn the same way every time. Click a card or the muted line: its events (and a step's checks) open under it,
/// the step's first record in the details; click an event line: its record; click people: only the cards they appear in stay.</summary>
public sealed class CoeStoryCanvas : FrameworkElement
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(nameof(Model), typeof(CoeViewModel), typeof(CoeStoryCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, e) => ((CoeStoryCanvas)d).Hook(e.OldValue as CoeViewModel, e.NewValue as CoeViewModel)));
    public CoeViewModel? Model { get => (CoeViewModel?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    /// <summary>True: only the people (above the scrolling steps, so they stay in view); false: only the steps.</summary>
    public static readonly DependencyProperty PeopleOnlyProperty = DependencyProperty.Register(nameof(PeopleOnly), typeof(bool), typeof(CoeStoryCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public bool PeopleOnly { get => (bool)GetValue(PeopleOnlyProperty); set => SetValue(PeopleOnlyProperty, value); }

    const double Pad = 12, TimeW = 74, ChipH = 40, CardH = 82, SmallH = 46, BandH = 26, Line = 18, Bubble = 42, Face = 22;
    static readonly Brush SentFill = CoeCanvas.Frozen(255, 220, 236, 252), AiInk = CoeCanvas.Frozen(255, 0x6B, 0x3F, 0xA0);   // AiBrush of Theme.xaml
    const int MaxLines = 30;
    static readonly Brush Halo = CoeCanvas.Frozen(40, 255, 200, 0), Card = Brushes.White, Muted = CoeCanvas.Frozen(255, 246, 246, 246),
        Border = CoeCanvas.Frozen(255, 218, 218, 218);
    // the colours of the parties that are no phone of the case: fixed by the key, so a party keeps its colour
    static readonly Brush[] PartyBrush = [Brushes.SteelBlue, Brushes.MediumPurple, Brushes.Teal, Brushes.IndianRed, Brushes.DarkGoldenrod, Brushes.SlateBlue];
    readonly Typeface _font = new("Segoe UI"), _glyphs = new("Segoe MDL2 Assets");
    readonly List<(Rect Hit, object Item)> _hits = [];
    CoeStory? _story;
    IReadOnlySet<string> _focus => Model?.StoryFocus ?? CoeViewModel.NoFocus;   // the people whose chips are on; none = all
    object? _open;                               // the step or band clicked
    IReadOnlyList<CoeEvent> _openEvents = [];
    double _width = 900;

    void Hook(CoeViewModel? old, CoeViewModel? now)
    {
        if (old is not null) old.GraphChanged -= Refresh;
        if (now is not null) now.GraphChanged += Refresh;
        Refresh();
    }

    /// <summary>A new Story (another version, other rules) closes what was open; a click on an event, or photos arriving, keep it.</summary>
    void Refresh()
    {
        if (!ReferenceEquals(Model?.Story, _story)) { _story = Model?.Story; _open = null; _openEvents = []; }
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>The steps shown (on a file or an element, those tied to it unless the examiner asked for all) and the bands between
    /// them. With people chosen, only the steps where one of them appears, and no bands: the Story closes up around them.</summary>
    static IEnumerable<(long At, object Row)> Rows(CoeViewModel m)
    {
        var focus = m.StoryFocus;
        var steps = focus.Count == 0 ? m.StorySteps : m.StorySteps.Where(x => x.People.Any(focus.Contains));
        var bands = focus.Count == 0 ? m.StoryContext : [];
        return steps.Select(x => (x.From, (object)x)).Concat(bands.Select(c => (c.From, (object)c))).OrderBy(r => r.Item1);
    }

    /// <summary>The AI review's description of a step (Task 50), when it cites the step's records; null otherwise.</summary>
    string? AiLine(CoeStep st) => Model?.StepTexts.GetValueOrDefault(st.Number) is { } p && CoeReview.Describes(p, st) ? p.Text : null;

    /// <summary>A step's card, with the AI's line under it when the review describes it.</summary>
    double CardOf(CoeStep st) => (st.IsUser ? CardH : SmallH) + (AiLine(st) is null ? 0 : Line + 2);

    double HeightOf(object row) => (row is CoeStep card ? CardOf(card) : row is CoeContext ? BandH : SmallH)
        + (ReferenceEquals(row, _open) ? _openEvents.Take(MaxLines).Sum(LineOf) + (_openEvents.Count > MaxLines ? Line : 0)
                                         + Line * (row is CoeStep st ? st.Supports.Count : 0) + 6 : 0);

    /// <summary>A message or a call opens as a chat bubble (Task 61), any other record as one line.</summary>
    static double LineOf(CoeEvent e) => e.Lane == CoeLane.Communications ? Bubble : Line;

    /// <summary>The wheel moves the story by about a card a notch: the ScrollViewer's own step (48 px) is a third of one.</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Parent is not ScrollViewer sv) { base.OnMouseWheel(e); return; }
        sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta * 1.5);
        e.Handled = true;
    }

    protected override Size MeasureOverride(Size available)
    {
        _width = double.IsInfinity(available.Width) ? 900 : Math.Max(560, available.Width);
        if (Model is not { Story: not null } m) return new Size(0, 0);
        return new Size(_width, PeopleOnly ? Chips(m).Bottom : Pad + Rows(m).Sum(r => HeightOf(r.Row)) + 20);
    }

    FormattedText Text(string s, double size, Brush b, double maxWidth = 0, bool bold = false, Typeface? face = null)
    {
        var t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            face ?? (bold ? new Typeface(_font.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : _font),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxWidth > 0) { t.MaxTextWidth = Math.Max(1, maxWidth); t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }

    /// <summary>The other records of the same message (its backups), shown after the event's text.</summary>
    internal static string Copies(CoeEvent e) => e.Copies.Count == 0 ? "" : Core.Loc.T(" · also in {0} other copies (backups)", e.Copies.Count);

    static Brush OutcomeBrush(CoeOutcome o) => o switch
    { CoeOutcome.Supported => Brushes.SeaGreen, CoeOutcome.Contradicted => Brushes.Crimson, _ => Brushes.DimGray };
    static Brush OutcomeFill(CoeOutcome o) => o switch
    { CoeOutcome.Supported => CoeCanvas.Frozen(255, 226, 244, 233), CoeOutcome.Contradicted => CoeCanvas.Frozen(255, 252, 228, 232), _ => CoeCanvas.Frozen(255, 238, 238, 238) };
    static string OutcomeText(CoeOutcome o) => o switch
    { CoeOutcome.Supported => Core.Loc.T("confirmed"), CoeOutcome.Contradicted => Core.Loc.T("contradicted"), _ => Core.Loc.T("no confirmation") };
    // the lane colours of CoeCanvas: Device, Positions, Communications, Media
    static Brush KindBrush(CoeStep st) => st.Kind switch
    { CoeStepKind.Conversation => Brushes.SteelBlue, CoeStepKind.File => Brushes.DarkOrange, CoeStepKind.Place => Brushes.SeaGreen, _ => Brushes.SlateGray };

    /// <summary>The large icon of a step: message or call, photo, video, audio or file, phone in use, place.</summary>
    static string Glyph(CoeStep st) => st.Kind switch
    {
        CoeStepKind.Conversation => CoeStoryText.First(st) is var f && f.Kind == "calls" ? "" : CoeKinds.MediaGlyph(f.MediaKind) ?? "",
        CoeStepKind.File => CoeKinds.MediaGlyph(st.Events.Select(e => e.MediaKind).FirstOrDefault(k => k != "") ?? "") ?? "",
        CoeStepKind.DeviceUse => "",
        _ => "",
    };

    Brush ColourOf(CoePerson p) => p.Device >= 0
        ? (Model is { } m && p.Device < m.Devices.Count ? CoeCanvas.BrushOf(m.Devices[p.Device].Color) : Brushes.Gray)
        : PartyBrush[p.Key.Sum(c => c) % PartyBrush.Length];

    /// <summary>A person's face: the contact's photo when the case has one, else the initial (a contact icon for a number) on their colour.</summary>
    void DrawFace(DrawingContext dc, CoePerson? p, Point at, double r, Brush ring)
    {
        if (p is not null && Model?.Photos.GetValueOrDefault(p.Key) is { } photo)
        {
            var brush = new ImageBrush(photo) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            dc.DrawEllipse(brush, new Pen(ring, 2.5), at, r, r);
            return;
        }
        dc.DrawEllipse(p is null ? Brushes.Gray : ColourOf(p), new Pen(ring, 2.5), at, r, r);
        var letter = p?.Shown.FirstOrDefault(char.IsLetter) ?? default;
        var t = letter != default ? Text(char.ToUpper(letter, CultureInfo.CurrentCulture).ToString(), r * 0.95, Brushes.White, bold: true)
            : Text("", r * 0.85, Brushes.White, face: _glyphs);
        dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
    }

    /// <summary>The people as chips on top (phones first), wrapped to the width.</summary>
    Rect Chips(CoeViewModel m)
    {
        double x = Pad, y = Pad;
        foreach (var p in m.StoryPeople)
        {
            var w = 34 + Text(p.Shown, 12, Brushes.Black, 220, bold: p.Device >= 0).Width + 14;
            if (x + w > _width - Pad && x > Pad) { x = Pad; y += ChipH; }
            x += w + 8;
        }
        return new Rect(0, 0, _width, y + ChipH + 6);
    }

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Model is not { Story: { } s } m) return;
        var right = _width - Pad;
        if (PeopleOnly) { DrawPeople(dc, m, right); return; }

        var anchor = m.Graph?.Events.FirstOrDefault(e => e.IsAnchor)?.Epoch;
        var y = Pad;
        foreach (var (at, row) in Rows(m))
        {
            if (anchor is { } a && at > a) { DrawAnchor(dc, y, right); anchor = null; }
            if (ReferenceEquals(row, _open)) dc.DrawRectangle(Halo, null, new Rect(0, y, _width, HeightOf(row)));
            if (row is CoeContext c)
            {
                var t = Text("···  " + Core.Loc.T("{0} technical system events, hidden (click to show them)", c.Events), 11, Brushes.Gray, right - Pad - TimeW);
                dc.DrawText(t, new Point(Pad + TimeW + 8, y + (BandH - t.Height) / 2));
                _hits.Add((new Rect(0, y, _width, BandH), c));
                DrawLines(dc, m, c, y + BandH, right);
            }
            else if (row is CoeStep st)
            {
                DrawStep(dc, m, s, st, y, right);
                _hits.Add((new Rect(0, y, _width, CardOf(st)), st));
                DrawLines(dc, m, st, y + CardOf(st), right);
            }
            y += HeightOf(row);
        }
        if (anchor is not null) DrawAnchor(dc, y, right);
    }

    void DrawPeople(DrawingContext dc, CoeViewModel m, double right)
    {
        double cx = Pad, cy = Pad;
        foreach (var p in m.StoryPeople)
        {
            var name = Text(p.Shown, 12, Brushes.Black, 220, bold: p.Device >= 0);
            var w = 34 + name.Width + 14;
            if (cx + w > right && cx > Pad) { cx = Pad; cy += ChipH; }
            var chip = new Rect(cx, cy, w, ChipH - 8);
            var dim = _focus.Count > 0 && !_focus.Contains(p.Key);
            if (dim) dc.PushOpacity(0.35);
            dc.DrawRoundedRectangle(_focus.Contains(p.Key) ? Halo : Muted, new Pen(Border, 1), chip, 16, 16);
            DrawFace(dc, p, new Point(chip.X + 16, chip.Y + chip.Height / 2), 12, ColourOf(p));
            dc.DrawText(name, new Point(chip.X + 34, chip.Y + (chip.Height - name.Height) / 2));
            if (dim) dc.Pop();
            _hits.Add((chip, p));
            cx += w + 8;
        }
    }

    void DrawAnchor(DrawingContext dc, double y, double right)
    {
        dc.DrawLine(new Pen(Brushes.Crimson, 2), new Point(Pad, y), new Point(right, y));
        var t = Text(Core.Loc.T("the record the chain starts from"), 10, Brushes.Crimson);
        dc.DrawRectangle(Brushes.White, null, new Rect(right - t.Width - 8, y - t.Height / 2, t.Width + 6, t.Height));
        dc.DrawText(t, new Point(right - t.Width - 5, y - t.Height / 2));
    }

    void DrawStep(DrawingContext dc, CoeViewModel m, CoeStory s, CoeStep st, double y, double right)
    {
        var when = CoeLinker.When(st.From, m.Zone);
        var me = CoeStoryText.Me(st, s);
        var ring = me is null ? Brushes.Gray : ColourOf(me);
        var h = st.IsUser ? CardH : SmallH;
        var card = new Rect(Pad + TimeW, y + 4, right - Pad - TimeW, h - 8);
        if (st.IsUser)
        {
            dc.DrawText(Text(when[11..16], 15, Brushes.Black, bold: true), new Point(Pad, y + 12));
            dc.DrawText(Text(when[..10], 10, Brushes.Gray), new Point(Pad, y + 34));
            dc.DrawRoundedRectangle(Card, new Pen(Border, 1), card, 8, 8);
            dc.DrawRoundedRectangle(ring, null, new Rect(card.X, card.Y, 5, card.Height), 2, 2);   // the phone's colour
            var face = new Point(card.X + 36, card.Y + card.Height / 2);
            // a conversation or a file shows whom the phone dealt with; with nobody, the phone itself
            DrawFace(dc, CoeStoryText.Other(st, s) ?? me, face, Face, ring);
            var badge = new Point(face.X + Face - 4, face.Y + Face - 6);
            dc.DrawEllipse(KindBrush(st), new Pen(Brushes.White, 2), badge, 12, 12);
            var g = Text(Glyph(st), 13, Brushes.White, face: _glyphs);
            dc.DrawText(g, new Point(badge.X - g.Width / 2, badge.Y - g.Height / 2));
            CoeCanvas.DrawMarks(dc, st.Events, new Point(badge.X + 20, badge.Y), 12);
            var x = card.X + 76;
            var width = card.Right - x - 10;
            dc.DrawText(Text(CoeStoryText.Sentence(st, s), 14, Brushes.Black, width, bold: true), new Point(x, card.Y + 6));
            dc.DrawText(Text(CoeStoryText.Detail(st, m.Zone).ReplaceLineEndings(" "), 12, Brushes.DimGray, width), new Point(x, card.Y + 27));
            var words = Text(CoeStoryText.Badge(st), 11, OutcomeBrush(st.Outcome), width - 12);
            var pill = new Rect(x, card.Y + 48, words.Width + 14, 19);
            dc.DrawRoundedRectangle(OutcomeFill(st.Outcome), null, pill, 9.5, 9.5);
            dc.DrawText(words, new Point(pill.X + 7, pill.Y + (pill.Height - words.Height) / 2));
        }
        else
        {
            dc.DrawText(Text(when[11..16], 12, Brushes.Gray), new Point(Pad, y + 14));
            dc.DrawRoundedRectangle(Muted, null, card, 6, 6);
            var at = new Point(card.X + 22, card.Y + card.Height / 2);
            dc.DrawEllipse(KindBrush(st), new Pen(ring, 2), at, 14, 14);
            var g = Text(Glyph(st), 14, Brushes.White, face: _glyphs);
            dc.DrawText(g, new Point(at.X - g.Width / 2, at.Y - g.Height / 2));
            CoeCanvas.DrawMarks(dc, st.Events, at, 14);
            var x = card.X + 46;
            var sentence = Text(CoeStoryText.Sentence(st, s), 12, Brushes.DimGray, card.Right - x - 10);
            dc.DrawText(sentence, new Point(x, card.Y + 3));
            dc.DrawText(Text(CoeStoryText.Detail(st, m.Zone), 11, Brushes.Gray, card.Right - x - 10), new Point(x, card.Y + 19));
        }
        // the AI review's description of the step, in the AI colour (the mark of AI text in the app)
        if (AiLine(st) is { } ai)
            dc.DrawText(Text("✦ " + CoeStoryText.PlainSteps(ai), 11, AiInk, card.Width - 8), new Point(card.X + 6, y + h));
    }

    /// <summary>Under the open row: its events (the selected one in red) and a step's checks with their outcome.</summary>
    void DrawLines(DrawingContext dc, CoeViewModel m, object row, double y, double right)
    {
        if (!ReferenceEquals(row, _open)) return;
        var st = row as CoeStep;
        var x = Pad + TimeW + 12;
        foreach (var e in _openEvents.Take(MaxLines))
        {
            if (e.Lane == CoeLane.Communications) { DrawBubble(dc, m, e, x, y, right); y += Bubble; continue; }
            var body = (e.Text != "" ? e.Text : e.Label).ReplaceLineEndings(" ");
            var who = m.IsJoint && e.Ref.Device < m.Devices.Count ? m.Devices[e.Ref.Device].Label + " · " : "";
            var t = Text(CoeLinker.When(e.Epoch, m.Zone)[11..] + "  " + who + CoeKinds.KindText(e.Lane, e.Kind) + (e.PartyShown != "" ? " · " + e.PartyShown : "")
                + (body != "" && body != e.Kind ? " · " + body : "") + Copies(e), 11, ReferenceEquals(e, m.Selected) ? Brushes.Crimson : Brushes.Black, right - x - 8);
            dc.DrawText(t, new Point(x, y + 2));
            _hits.Add((new Rect(x, y, right - x, Line), e));
            y += Line;
        }
        if (_openEvents.Count > MaxLines) // the rest is said, and listed at the side on a click
        {
            dc.DrawText(Text(Core.Loc.T("… {0:N0} more: click to list them all at the side", _openEvents.Count - MaxLines), 11, Brushes.DimGray, right - x - 8), new Point(x, y + 2));
            _hits.Add((new Rect(x, y, right - x, Line), _openEvents));
            y += Line;
        }
        foreach (var sp in st?.Supports ?? [])
        {
            dc.DrawText(Text(OutcomeText(sp.Outcome) + ": " + sp.Explanation, 11, OutcomeBrush(sp.Outcome), right - x - 8), new Point(x, y + 2));
            if (sp.Records.Count > 0 && m.Graph?.Events.FirstOrDefault(e => e.Ref == sp.Records[0]) is { } r) _hits.Add((new Rect(x, y, right - x, Line), r));
            y += Line;
        }
    }

    /// <summary>A message or a call as in the reader's chats: received on the left, sent on the right in blue, a record without
    /// a direction on the left with a border; on top the type icon, who wrote, the time and the app; below the text. The
    /// selected one has a red border; a click shows its record in the details.</summary>
    void DrawBubble(DrawingContext dc, CoeViewModel m, CoeEvent e, double x, double y, double right)
    {
        var sent = e.IsSent && !e.DirectionUnknown;
        var me = e.Ref.Device < m.Devices.Count ? m.Devices[e.Ref.Device].Label : Core.Loc.T("this device");
        var party = e.PartyShown != "" ? e.PartyShown : Core.Loc.T("unknown sender");
        var who = sent ? me : e.DirectionUnknown ? Core.Loc.T("with {0}, direction not recorded", party) : party;
        var head = who + " · " + CoeLinker.When(e.Epoch, m.Zone)[11..] + (e.App != "" ? " · " + e.App : "") + Copies(e);
        var text = (e.Text != "" ? e.Text : e.Kind == "calls" ? CoeKinds.KindText(e.Lane, e.Kind) : e.Label).ReplaceLineEndings(" ");
        var note = e.Ephemeral ? Core.Loc.T("view once or disappearing: the app keeps no copy")
            : e.NoCopy ? Core.Loc.T("named by the record, no copy in the report") : "";
        if (note != "") text = (text != "" && text != e.Kind ? text + " · " : "") + note;
        var max = (right - x) * 0.75 - 34;
        var h = Text(head, 10, Brushes.DimGray, max, bold: true);
        var b = Text(text, 12, Brushes.Black, max);
        var w = Math.Max(h.Width, b.Width) + 34;
        var box = new Rect(sent ? right - 8 - w : x, y + 2, w, Bubble - 5);
        var selected = ReferenceEquals(e, m.Selected);
        dc.DrawRoundedRectangle(sent ? SentFill : Muted,
            selected ? new Pen(Brushes.Crimson, 2) : e.DirectionUnknown ? new Pen(Border, 1) : null, box, 9, 9);
        var g = Text(CoeKinds.GlyphOf(e), 15, e.Kind == "calls" ? Brushes.SeaGreen : Brushes.SteelBlue, face: _glyphs);
        dc.DrawText(g, new Point(box.X + 8, box.Y + (box.Height - g.Height) / 2));
        dc.DrawText(h, new Point(box.X + 28, box.Y + 3));
        dc.DrawText(b, new Point(box.X + 28, box.Y + 17));
        if (m.NotesOf(e).Count > 0)   // an AI note (Task 112): a violet dot, the text in the details on a click
            dc.DrawEllipse(AiInk, new Pen(Brushes.White, 1.2), new Point(box.Right - 6, box.Y + 6), 4.5, 4.5);
        _hits.Add((box, e));
    }

    /// <summary>Task 112: right click on an event of the Story, the questions ready on it (as in the Lanes).</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Model is not { } m || _hits.LastOrDefault(h => h.Hit.Contains(e.GetPosition(this))).Item is not CoeEvent ev) return;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = this };
        menu.Items.Add(CoeCanvas.AskMenu(m, ev));
        menu.IsOpen = true;
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Model is not { } m || _story is not { } s) return;
        switch (_hits.LastOrDefault(h => h.Hit.Contains(e.GetPosition(this))).Item)
        {
            case CoePerson p:
                // each chip on or off by itself: any set of people; all off = all shown. Both parts of the Story redraw
                var on = new HashSet<string>(_focus);
                if (!on.Remove(p.Key)) on.Add(p.Key);
                m.StoryFocus = on;
                e.Handled = true;
                return;
            case IReadOnlyList<CoeEvent> all:
                m.ShowList(all);
                e.Handled = true;
                return;
            case CoeStep st:
                (_open, _openEvents) = ReferenceEquals(_open, st) ? (null, []) : (st, st.Events);
                m.Select(st.Events[0]);
                break;
            case CoeContext c:
                var inStep = s.Steps.SelectMany(x => x.Events).Select(x => x.Ref).ToHashSet();
                (_open, _openEvents) = ReferenceEquals(_open, c) ? (null, [])
                    : (c, m.Graph?.Events.Where(x => x.Epoch >= c.From && x.Epoch <= c.To && !inStep.Contains(x.Ref)).ToList() ?? []);
                break;
            case CoeEvent ev:
                m.Select(ev);
                break;
            default:
                return;
        }
        InvalidateMeasure();
        InvalidateVisual();
        e.Handled = true;
    }
}
