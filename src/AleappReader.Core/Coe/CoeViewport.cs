namespace AleappReader.Core.Coe;

/// <summary>The visible part [From, To] of a COE's time axis (Unix seconds). The axis is the COE's segments laid end to end
/// (disjoint, in time order), a short break between two of them: the time nobody read takes no room, so a COE on an element
/// seen on distant days shows each of its moments at the same scale. With one segment the axis is [Min, Max] itself.
/// Zoom and pan only move the view: navigation, never a version. InView reads a lane sorted by time from the first visible
/// event on, so a lane at the cap costs only what is on screen.</summary>
public sealed class CoeViewport
{
    public const long MinSpan = 10;
    readonly CoeSegment[] _segs;
    readonly long[] _start;     // where each segment starts on the axis
    readonly long _gap, _total; // the break between two segments and the whole axis, in axis units (seconds inside a segment)
    long _from, _span;          // the view, in axis units

    public CoeViewport(long min, long max) : this([new CoeSegment(min, max)]) { }

    public CoeViewport(IReadOnlyList<CoeSegment> segments)
    {
        if (segments.Count == 0) throw new ArgumentException("A viewport needs a segment.", nameof(segments));
        _segs = [.. segments];
        _start = new long[_segs.Length];
        // a break is a tenth of the average segment: seen, and never the larger part of the axis
        _gap = _segs.Length == 1 ? 0 : Math.Max(1, _segs.Sum(s => Len(s)) / (10L * _segs.Length));
        for (var i = 1; i < _segs.Length; i++) _start[i] = _start[i - 1] + Len(_segs[i - 1]) + _gap;
        _span = _total = _start[^1] + Len(_segs[^1]);
    }

    static long Len(CoeSegment s) => s.To - s.From;

    public IReadOnlyList<CoeSegment> Segments => _segs;
    public long Min => _segs[0].From;
    public long Max => _segs[^1].To;
    /// <summary>The first and last time in view; a view that starts or ends in a break takes the segment inside it.</summary>
    public long From => At(_from, up: true);
    public long To => At(_from + _span, up: false);
    /// <summary>The view on the axis, for a drag: where it starts and how long it is.</summary>
    public long Start => _from;
    public long Span => _span;

    public double X(long epoch, double left, double width) => left + (_span == 0 ? 0.5 : (double)(Pos(epoch) - _from) / _span) * width;
    public long Time(double x, double left, double width) => At(_from + (long)Math.Round((x - left) / width * _span), up: false);

    public void Zoom(double factor, long at)
    {
        var span = Math.Clamp((long)Math.Round(_span * factor), Math.Min(MinSpan, _total), _total);
        var p = Pos(at);
        var share = _span == 0 ? 0.5 : (double)(p - _from) / _span;
        Set(p - (long)Math.Round(share * span), span);
    }

    /// <summary>Moves the view along the axis (seconds inside a segment).</summary>
    public void Pan(long seconds) => Set(_from + seconds, _span);

    void Set(long from, long span)
    {
        _from = Math.Clamp(from, 0, _total - span);
        _span = span;
    }

    /// <summary>Where each break between two segments is drawn (its middle), for those in view.</summary>
    public IEnumerable<double> Breaks(double left, double width)
    {
        for (var i = 0; i + 1 < _segs.Length; i++)
        {
            var p = _start[i] + Len(_segs[i]) + _gap / 2.0;
            if (p < _from) continue;
            if (p > _from + _span) yield break;
            yield return left + (_span == 0 ? 0.5 : (p - _from) / _span) * width;
        }
    }

    /// <summary>A time on the axis: inside its segment; a time nobody read (between two segments, before the first, after the
    /// last) sits on the edge of the segment before it.</summary>
    long Pos(long t)
    {
        int lo = 0, hi = _segs.Length - 1; // the last segment that starts at or before t
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_segs[mid].From <= t) lo = mid; else hi = mid - 1;
        }
        return _start[lo] + Math.Clamp(t - _segs[lo].From, 0, Len(_segs[lo]));
    }

    /// <summary>The time at a place of the axis; in a break, the start of the next segment (<paramref name="up"/>) or the end
    /// of the one before.</summary>
    long At(long p, bool up)
    {
        int lo = 0, hi = _segs.Length - 1; // the last segment that starts at or before p on the axis
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_start[mid] <= p) lo = mid; else hi = mid - 1;
        }
        var (s, off) = (_segs[lo], p - _start[lo]);
        return off <= Len(s) ? s.From + Math.Max(0, off) : up && lo + 1 < _segs.Length ? _segs[lo + 1].From : s.To;
    }

    public IEnumerable<CoeEvent> InView(IReadOnlyList<CoeEvent> lane)
    {
        long from = From, to = To;
        int lo = 0, hi = lane.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (lane[mid].Epoch < from) lo = mid + 1; else hi = mid;
        }
        for (var i = lo; i < lane.Count && lane[i].Epoch <= to; i++) yield return lane[i];
    }
}
