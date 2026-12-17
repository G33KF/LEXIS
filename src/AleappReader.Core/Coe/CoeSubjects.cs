namespace AleappReader.Core.Coe;

public enum CoePhase { Before, During, After }

/// <summary>Two devices in a phase: how many records of A name an owner of B, and of B an owner of A (a message both phones
/// record counts on each side), the first and the last of them.</summary>
public sealed record CoeSubjectPair(int A, int B, CoePhase Phase, int AtoB, int BtoA, long First, long Last);

/// <summary>A device in a phase: its communications, media, uses of the device (unlock … lock, CoeStoryBuilder.Uses) and positions.</summary>
public sealed record CoeSubjectActivity(int Device, CoePhase Phase, int Communications, int Media, int Uses, int Positions);

/// <summary>A device's records with a common contact: how many, the first and the last.</summary>
public sealed record CoeContactSide(int Device, int Count, long First, long Last);

/// <summary>A number or account no device of the COE owns, with communications on two or more devices.</summary>
public sealed record CoeCommonContact(string Party, string Shown, IReadOnlyList<CoeContactSide> Sides);

/// <summary>Devices whose positions are near each other (R7, CrossDevice.CoPresences) in a phase.</summary>
public sealed record CoeCoPresent(CoePhase Phase, IReadOnlyList<int> Devices, long At, double Meters);

public sealed record CoeSubjects(IReadOnlyList<CoeSubjectPair> Pairs, IReadOnlyList<CoeSubjectActivity> Activity,
    IReadOnlyList<CoeCommonContact> Common, IReadOnlyList<CoeCoPresent> CoPresent);

/// <summary>"Subjects at a glance" (Task 83): with two or more devices and a period, who communicated with whom, what each did
/// and where, before, during and after the moment; the contacts two or more devices share. Counts of records only.</summary>
public static class CoeSubjectsBuilder
{
    public const int CommonMax = 10;

    public static CoeSubjects? Build(CoeGraph g, int gap)
    {
        if (g.Devices.Count < 2 || CoeUse.MomentOf(g) is not var (from, to)) return null;
        CoePhase Phase(long t) => t < from ? CoePhase.Before : t > to ? CoePhase.After : CoePhase.During;
        // the owner of a number: the one device that owns it (a SIM moved between two names neither, as R6)
        int? Owner(string party) => g.Owners.Select((o, d) => (o, d)).Where(x => x.o.Contains(party)).Select(x => (int?)x.d).ToList() is [var one] ? one : null;
        var com = g.Events.Where(e => e.Lane == CoeLane.Communications && e.Party != "").ToList();

        var pairs = new List<CoeSubjectPair>();
        var named = com.Select(e => (e, To: Owner(e.Party))).Where(x => x.To is { } t && t != x.e.Ref.Device).ToList();
        foreach (var a in g.Devices) foreach (var b in g.Devices.Where(b => b > a))
            foreach (var ph in named.Where(x => x.e.Ref.Device == a && x.To == b || x.e.Ref.Device == b && x.To == a).GroupBy(x => Phase(x.e.Epoch)).OrderBy(p => p.Key))
                pairs.Add(new(a, b, ph.Key, ph.Count(x => x.e.Ref.Device == a), ph.Count(x => x.e.Ref.Device == b), ph.Min(x => x.e.Epoch), ph.Max(x => x.e.Epoch)));

        var activity = new List<CoeSubjectActivity>();
        foreach (var d in g.Devices)
        {
            var dev = g.Events.Where(e => e.Ref.Device == d).OrderBy(e => e.Epoch).ToList();
            var uses = CoeStoryBuilder.Uses(dev, gap).Select(u => Phase(u[0].Epoch)).ToList();
            foreach (var ph in Enum.GetValues<CoePhase>())
            {
                var at = dev.Where(e => Phase(e.Epoch) == ph).ToList();
                var row = new CoeSubjectActivity(d, ph, at.Count(e => e.Lane == CoeLane.Communications), at.Count(e => e.Lane == CoeLane.Media),
                    uses.Count(u => u == ph), at.Count(e => e.Lane == CoeLane.Positions));
                if (row.Communications + row.Media + row.Uses + row.Positions > 0) activity.Add(row);
            }
        }

        // a party with an identifier ("table|name" has none) that no device owns, on two or more devices (as R9)
        var common = com.Where(e => !e.Party.Contains('|') && !g.Owners.Any(o => o.Contains(e.Party)))
            .GroupBy(e => e.Party, StringComparer.Ordinal)
            .Select(p => new CoeCommonContact(p.Key, p.First().PartyShown != "" ? p.First().PartyShown : p.Key,
                [.. p.GroupBy(e => e.Ref.Device).OrderBy(s => s.Key).Select(s => new CoeContactSide(s.Key, s.Count(), s.Min(e => e.Epoch), s.Max(e => e.Epoch)))]))
            .Where(c => c.Sides.Count > 1)
            .OrderByDescending(c => c.Sides.Count).ThenByDescending(c => c.Sides.Sum(s => s.Count)).ThenBy(c => c.Party, StringComparer.Ordinal)
            .ToList();

        var copresent = g.CoPresences.Where(c => c.Points.Count > 0)
            .Select(c => new CoeCoPresent(Phase(c.Points.Min(p => p.Epoch)), [.. c.Points.Select(p => p.Device).Distinct().Order()], c.Points.Min(p => p.Epoch), c.MaxMeters))
            .Where(c => c.Devices.Count > 1).OrderBy(c => c.At).ToList();
        return new(pairs, activity, common, copresent);
    }
}
