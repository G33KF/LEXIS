using System.Text.RegularExpressions;

namespace AleappReader.Core.Coe;

/// <summary>Strongest first (spec 2026-11-20 §1).</summary>
public enum CoeUseOutcome { Active, ScreenOrApp, Passive, NoneRecorded, CannotDetermine }

/// <summary>One device's answer at the moment: the outcome, the records that make it, the nearest activity before and after,
/// the time zone records of the window, and the usage sources its report holds.</summary>
public sealed record CoeUseRow(int Device, CoeUseOutcome Outcome, IReadOnlyList<CoeEvent> Evidence, CoeEvent? Before, CoeEvent? After,
    IReadOnlyList<CoeEvent> TimeChanges, IReadOnlyList<string> Sources);

/// <summary>"Use at the moment" (Task 82): what each device's user was doing at the COE's period, from the records only.
/// "No use recorded" only when the device's report holds a usage source; otherwise "cannot be determined".</summary>
public static partial class CoeUse
{
    public const int EvidenceMax = 3;
    static readonly HashSet<string> UseKinds = ["unlock", "screen-on", "app-foreground"];

    /// <summary>The artifacts that record the screen, the lock or an app's use (iOS Biome and knowledgeC; Android Usage Stats,
    /// Digital Wellbeing, the LEXIS logcat usage, Turbo app usage), by their names in the reports.</summary>
    [GeneratedRegex(@"biome - (screen locked|keybag locked|backlight|in focus|text input)|knowledgec - (device lock status|device screen status|app usage)|^usage stats$|usagestats events|wellbeing - events|device usage|turbo_?app ?usage", RegexOptions.IgnoreCase)]
    private static partial Regex SourceRx();
    public static bool IsUsageSource(string artifactName) => SourceRx().IsMatch(artifactName);

    /// <summary>The moment: the COE's period; an instant reads the minute around it, as the Summary's moment does.</summary>
    public static (long From, long To)? MomentOf(CoeGraph g) =>
        g.Period is { } p ? p.From == p.To ? (p.From - 60, p.To + 60) : (p.From, p.To) : null;

    // ponytail: a span is read only from records collected in the window (their first time in it): a call that started before
    // the window and still went on is not seen; a wider Before covers it
    public static IReadOnlyList<CoeUseRow> Build(CoeGraph g, int gap)
    {
        if (MomentOf(g) is not var (from, to)) return [];
        var rows = new List<CoeUseRow>();
        foreach (var d in g.Devices)
        {
            var dev = g.Events.Where(e => e.Ref.Device == d).OrderBy(e => e.Epoch).ToList();
            bool Covers(CoeEvent e) => e.Epoch <= to && (e.End ?? e.Epoch) >= from;
            long Distance(CoeEvent e) => e.Epoch > to ? e.Epoch - to : (e.End ?? e.Epoch) < from ? from - (e.End ?? e.Epoch) : 0;
            var active = dev.Where(e => Covers(e) && IsUserAction(e)).ToList();
            var uses = CoeStoryBuilder.Uses(dev, gap).Where(u => u[0].Epoch <= to && (u[^1].End ?? u[^1].Epoch) >= from).Select(u => u[0]);
            var screen = dev.Where(e => Covers(e) && UseKinds.Contains(e.Kind)).Concat(uses).DistinctBy(e => e.Ref).ToList();
            var passive = dev.Where(e => Covers(e) && (e.Lane == CoeLane.Communications && !e.IsSent || e.Kind is "notification" or "notification-other")).ToList();
            var sources = g.UsageSources.ElementAtOrDefault(d) ?? [];
            var (outcome, evidence) = active.Count > 0 ? (CoeUseOutcome.Active, active)
                : screen.Count > 0 ? (CoeUseOutcome.ScreenOrApp, screen)
                : passive.Count > 0 ? (CoeUseOutcome.Passive, passive)
                : (sources.Count > 0 ? CoeUseOutcome.NoneRecorded : CoeUseOutcome.CannotDetermine, []);
            rows.Add(new(d, outcome, [.. evidence.OrderBy(Distance).Take(EvidenceMax).OrderBy(e => e.Epoch)],
                dev.LastOrDefault(e => (e.End ?? e.Epoch) < from && IsActivity(e)), dev.FirstOrDefault(e => e.Epoch > to && IsActivity(e)),
                [.. dev.Where(e => e.Kind == "time-zone")], sources));
        }
        return rows;
    }

    /// <summary>Something the user did: a message or call sent, a call that lasted (in progress), text typed, a photo or video
    /// in the camera or screenshot folders. A file received or cached is not.</summary>
    static bool IsUserAction(CoeEvent e) =>
        e.Lane == CoeLane.Communications && (e.IsSent && !e.DirectionUnknown || e.Kind == "calls" && e.End is not null)
        || e.Kind == "typing"
        || e.Lane == CoeLane.Media && e.Media.Any(m => CameraRx().IsMatch(m.SourcePath ?? m.Name));

    [GeneratedRegex(@"[/\\]DCIM[/\\]|screenshot", RegexOptions.IgnoreCase)]
    private static partial Regex CameraRx();

    static bool IsActivity(CoeEvent e) => e.Lane == CoeLane.Communications || IsUserAction(e) || UseKinds.Contains(e.Kind)
        || e.Kind is "notification" or "notification-other" or "lock" or "screen-off";

    public static string OutcomeText(CoeUseOutcome o) => o switch
    {
        CoeUseOutcome.Active => Loc.T("Active interaction"),
        CoeUseOutcome.ScreenOrApp => Loc.T("Screen on or an app in the foreground, no user action recorded"),
        CoeUseOutcome.Passive => Loc.T("Passive only: received, nothing the user did"),
        CoeUseOutcome.NoneRecorded => Loc.T("No use recorded"),
        _ => Loc.T("Cannot be determined"),
    };

    /// <summary>The usage sources named: read ones for "no use recorded", the missing ones for "cannot be determined".</summary>
    public static string SourcesText(CoeUseRow r) => r.Sources.Count > 0
        ? Loc.T("Usage sources read: {0}", string.Join(", ", r.Sources))
        : Loc.T("The extraction holds no record of screen, lock or app use (iOS: knowledgeC, Biome; Android: Usage Stats, Digital Wellbeing, logcat)");
}
