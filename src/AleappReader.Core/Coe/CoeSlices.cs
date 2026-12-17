using System.Globalization;

namespace AleappReader.Core.Coe;

/// <summary>How the AI reads a COE too large for one request (Task 181): Quick (condensed data, time slices), Thorough
/// (every event, time slices), Continuous (every event, one answer updated part after part, as before).</summary>
public enum CoeAiMode { Quick, Thorough, Continuous }

/// <summary>A slice's answer, with the events sent for it.</summary>
public sealed record CoeSliceAnswer(CoeSegment Window, CoeSent Sent, string Answer);

/// <summary>The answers of every slice, in time order, and the short synthesis over them (null with one slice, or cut).
/// <paramref name="Failed"/>: why the slices after the last answered were not read (the model failed on one), else null.</summary>
public sealed record CoeSliced(IReadOnlyList<CoeSliceAnswer> Slices, string? Synthesis, bool SynthesisCut, string? Failed = null, int Left = 0);

/// <summary>A COE in time slices (Task 181, spec §3): each slice read by the model alone, so no answer is rewritten as it
/// grows; then one short synthesis of the slice answers.</summary>
public static class CoeSlices
{
    /// <summary>Within this many seconds of an anchor the slices are minutes.</summary>
    public const int AnchorSeconds = 900;

    /// <summary>The slices of <paramref name="events"/>: an hour of the COE's zone each, a minute each within
    /// <see cref="AnchorSeconds"/> of an anchor; none without events; each from its first to its last event, so that slices
    /// never overlap. Neighbouring slices are joined while <paramref name="sizeOf"/> of the join fits <paramref name="room"/>,
    /// never with the minute of an anchor, which stays alone; one too large is halved in time until it fits or lasts less
    /// than a minute.</summary>
    public static IReadOnlyList<CoeSegment> Plan(IReadOnlyList<CoeEvent> events, IReadOnlyList<long> anchorEpochs, TimeZoneInfo zone,
                                                 Func<CoeSegment, int> sizeOf, int room)
    {
        var zones = anchorEpochs.Order().Select(a => (From: a - AnchorSeconds, To: a + AnchorSeconds)).ToList();
        int Side(long t) => zones.Count(z => z.To < t);   // the anchor zones before t: an hour is cut where one lies inside it
        bool Near(long t) => zones.Any(z => t >= z.From && t <= z.To);
        var buckets = events.Select(e => e.Epoch).Order()
            .GroupBy(t => Near(t) ? (Minute: true, Start: t - CoeCondense.Mod(t + CoeCondense.Offset(t, zone), 60), Side: 0)
                                  : (Minute: false, Start: t - CoeCondense.Mod(t + CoeCondense.Offset(t, zone), 3600), Side: Side(t)))
            .Select(b => (Anchor: b.Key.Minute && anchorEpochs.Any(a => a >= b.Key.Start && a < b.Key.Start + 60), Seg: new CoeSegment(b.Min(), b.Max())))
            .OrderBy(b => b.Seg.From).ToList();
        var joined = new List<(bool Anchor, CoeSegment Seg)>();
        foreach (var b in buckets)
            if (joined.Count > 0 && !b.Anchor && !joined[^1].Anchor && sizeOf(new CoeSegment(joined[^1].Seg.From, b.Seg.To)) <= room)
                joined[^1] = (false, new CoeSegment(joined[^1].Seg.From, b.Seg.To));
            else joined.Add(b);
        var times = events.Select(e => e.Epoch).Order().ToList();
        var plan = new List<CoeSegment>();
        foreach (var (_, seg) in joined) Fit(seg);
        return plan;

        void Fit(CoeSegment s)
        {
            if (s.To - s.From < 60 || sizeOf(s) <= room) { plan.Add(s); return; }
            foreach (var half in Halves(s, times)) Fit(half);
        }
    }

    /// <summary>The two halves in time of <paramref name="s"/>, each from its first to its last event (an empty half left out).</summary>
    static IEnumerable<CoeSegment> Halves(CoeSegment s, IReadOnlyList<long> times)
    {
        var mid = s.From + (s.To - s.From) / 2;
        foreach (var (from, to) in new[] { (s.From, mid), (mid + 1, s.To) })
            if (times.Where(t => t >= from && t <= to).ToList() is { Count: > 0 } inside) yield return new CoeSegment(inside[0], inside[^1]);
    }

    /// <summary>Each slice of <paramref name="plan"/> (over the events at <paramref name="epochs"/>) sent alone, in turn (spec §3): its text <paramref name="serialize"/>d, under
    /// the line "Slice i of n, from … to … (zone)" and <paramref name="limit"/>, inside the job's prompt
    /// (<paramref name="promptOf"/>). An answer cut off halves its slice and sends both halves; a slice of less than a minute
    /// keeps its cut answer (as does a slice whose events cannot be halved), and one too large for <paramref name="room"/> goes in parts by lines, each sent alone. More
    /// than one slice and a <paramref name="synthesisOf"/>: one more request, the synthesis of the slice answers.
    /// <paramref name="chat"/> gets the prompt, the slice's number (0: the synthesis) and how many slices there are.</summary>
    public static async Task<CoeSliced> Ask(IReadOnlyList<CoeSegment> plan, IReadOnlyList<long> epochs, Func<CoeSegment, CoeSent> serialize, Func<string, string> promptOf,
        int room, string limit, TimeZoneInfo zone, Func<string, int, int, Task<string>> chat, Func<IReadOnlyList<string>, string>? synthesisOf)
    {
        var todo = new List<CoeSegment>(plan);
        var done = new List<CoeSliceAnswer>();
        var times = epochs.Order().ToList();
        for (var i = 0; i < todo.Count; i++)
        {
            var s = todo[i];
            var sent = serialize(s);
            string Head(int part, int parts) => string.Create(CultureInfo.InvariantCulture,
                $"Slice {i + 1} of {todo.Count}, from {CoeLinker.When(s.From, zone)} to {CoeLinker.When(s.To, zone)} ({zone.Id}){(parts > 1 ? $", part {part} of {parts}" : "")}. {limit}\n");
            var whole = promptOf(Head(1, 1) + sent.Text);
            if (whole.Length > room && s.To - s.From >= 60 && Halves(s, times).ToList() is { Count: 2 } halves)
            { todo.RemoveAt(i); todo.InsertRange(i, halves); i--; continue; }
            var texts = whole.Length <= room ? [sent.Text] : CoeReview.Parts(sent.Text, Math.Max(2_000, room - promptOf("").Length - 256));
            var answers = new List<string>();
            try
            {
                for (var k = 0; k < texts.Count; k++) answers.Add(await chat(promptOf(Head(k + 1, texts.Count) + texts[k]), i + 1, todo.Count));
            }
            catch (AiException e)   // the slices answered are kept: they were paid for, and the examiner sees which were not read
            {
                return new CoeSliced(done, null, false, e.Message, todo.Count - i);
            }
            if (answers.Any(AiText.IsCut) && s.To - s.From >= 60 && Halves(s, times).ToList() is { Count: 2 } again)
            { todo.RemoveAt(i); todo.InsertRange(i, again); i--; continue; }
            done.Add(new CoeSliceAnswer(s, sent, string.Join("\n\n", answers)));
        }
        if (done.Count < 2 || synthesisOf is null) return new CoeSliced(done, null, false);
        var asked = synthesisOf([.. done.Select(d => d.Answer)]);
        if (asked.Length > room) return new CoeSliced(done, null, true);   // the slice answers together do not fit: they stand alone
        string synthesis;
        try { synthesis = await chat(asked, 0, done.Count); }
        catch (AiException) { return new CoeSliced(done, null, true); }
        return AiText.IsCut(synthesis) ? new CoeSliced(done, null, true) : new CoeSliced(done, synthesis, false);
    }


    /// <summary>One sent COE over every slice: their keys, times, kinds, anchors and parties, for the checks of the
    /// whole answer (citations, times, the merged reorganization).</summary>
    public static CoeSent Union(IReadOnlyList<CoeSent> sents)
    {
        var keys = new Dictionary<string, CoeRef>(StringComparer.Ordinal);
        var when = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var parties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in sents)
        {
            foreach (var (k, v) in s.Keys) keys[k] = v;
            foreach (var (k, v) in s.Times) when[k] = v;
            foreach (var (k, v) in s.Parties) parties[k] = v;
        }
        return new CoeSent(string.Join("\n", sents.Select(s => s.Text)), keys, sents.SelectMany(s => s.Kinds).ToHashSet(), sents.SelectMany(s => s.Anchors).ToHashSet(), 0)
        { Times = when, Parties = parties };
    }
}
