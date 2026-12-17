namespace AleappReader.Core.Coe;

/// <summary>The reorganizations of several answers (the slices of a COE, or the separate answers of a continuous reading)
/// made one, without the AI (Task 181, spec §5): one entry per record (or pair of records, or set of records), the first
/// reason kept.</summary>
public static class CoeMerge
{
    /// <summary>The union of <paramref name="parts"/>, each with the kinds its answer was sent: highlight, hide, links, focus
    /// and checks once per record; episodes with the same records once; the focus in time order (<paramref name="epochOf"/>);
    /// a kind hidden only when every part that had it hides it; the lane order given most often (a tie: the first given).</summary>
    public static CoeProposal Proposals(IReadOnlyList<(CoeProposal Proposal, IReadOnlySet<(CoeLane Lane, string Kind)> Kinds)> parts,
                                        Func<CoeRef, long> epochOf)
    {
        static string Id(CoeRef r) => CoeReview.KeyOf(r);
        static string Ids(IEnumerable<CoeRef> refs) => string.Join(" ", refs.Select(Id).Order(StringComparer.Ordinal));
        List<T>? Union<T>(Func<CoeProposal, IReadOnlyList<T>?> of, Func<T, string> key) =>
            parts.All(p => of(p.Proposal) is null) ? null
            : [.. parts.SelectMany(p => of(p.Proposal) ?? []).DistinctBy(key, StringComparer.Ordinal)];
        var hideKinds = Union(p => p.HideKinds, k => k.Lane + "/" + k.Kind)?
            .Where(k => parts.Where(p => p.Kinds.Contains((k.Lane, k.Kind)))
                             .All(p => p.Proposal.HideKinds?.Any(h => h.Lane == k.Lane && h.Kind == k.Kind) == true)).ToList();
        var orders = parts.Select(p => p.Proposal.LaneOrder).OfType<CoeProposedLanes>().ToList();
        var order = orders.Count == 0 ? null
            : orders.GroupBy(o => string.Join(",", o.Lanes)).OrderByDescending(g => g.Count())
                    .ThenBy(g => orders.FindIndex(o => string.Join(",", o.Lanes) == g.Key)).First().First();
        return new CoeProposal(
            Union(p => p.Highlight, h => Id(h.Ref)),
            hideKinds,
            Union(p => p.Hide, h => Id(h.Ref)),
            Union(p => p.Links, l => Id(l.From) + ">" + Id(l.To)),
            Union(p => p.Episodes, e => Ids(e.Refs)),
            Union(p => p.Focus, f => Id(f.Ref))?.OrderBy(f => epochOf(f.Ref)).ToList(),
            Union(p => p.Checks, c => c.Kind + ":" + Ids(c.Refs)),
            order)
        { Dropped = [.. parts.SelectMany(p => p.Proposal.Dropped)] };
    }
}
