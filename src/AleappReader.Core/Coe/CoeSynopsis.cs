using System.Globalization;

namespace AleappReader.Core.Coe;

public enum CoeSynopsisRole { Title, Section, Group, Fact, Around, Note, Columns, User, Phone }

/// <summary>A row of the Summary: a heading, a fact (a record, with its time and source), an event tied to the fact above it,
/// or a note. Epoch null: a record with no date. Inferred: the fact belongs to a step of inferred strength. On a moment the
/// records stand in two columns, in one time order: User on the left, Phone on the right, under a Columns heading (Text, Right).</summary>
public sealed record CoeSynopsisRow(CoeSynopsisRole Role, string Text, long? Epoch = null, CoeRef? Ref = null, bool Inferred = false, string Right = "")
{
    /// <summary>A visually similar image (Task 84): shown beside the anchor's.</summary>
    public CoeImage? Image { get; init; }
}

/// <summary>The Summary of a COE (segnalazioni Task 44): what the anchor is, in plain sentences. On a file, an element, a place, an
/// app or a record: each record that names it, in time order, with only the events tied to it under it. On a moment: what the
/// user did, what the phone did and where it was, before, at and after it. Only what the records say: no intent.</summary>
public static class CoeSynopsis
{
    public const int AroundMax = 6, MomentMax = 8;

    public static IReadOnlyList<CoeSynopsisRow> Build(CoeGraph g, CoeStory? story, Func<CoeEvent, bool> shown, TimeZoneInfo zone)
    {
        var rows = new List<CoeSynopsisRow>();
        if (g.Element is not null || g.Events.Any(e => e.IsAnchor)) Story(g, story, rows);
        else if (g.Period is { } p) Moment(g, p, shown, zone, rows);
        rows.InsertRange(Math.Min(1, rows.Count), [.. Use(g, zone), .. Countries(g, zone), .. Subjects(g, zone)]); // the quick answers first, under the title
        return rows;
    }

    /// <summary>"Country indications" (Task 128): per device, every roaming welcome SMS of an operator and, of the country
    /// codes the call log stores with the calls, each run of the same code (its first and last call, how many).</summary>
    static List<CoeSynopsisRow> Countries(CoeGraph g, TimeZoneInfo zone)
    {
        var rows = new List<CoeSynopsisRow>();
        var hints = g.Events.Where(e => e.Country != "").OrderBy(e => e.Epoch).ToList();
        if (hints.Count == 0) return rows;
        rows.Add(new(CoeSynopsisRole.Section, Loc.T("Country indications")));
        string When(long t) => CoeLinker.When(t, zone);
        foreach (var d in hints.GroupBy(e => e.Ref.Device).OrderBy(x => x.Key))
        {
            rows.Add(new(CoeSynopsisRole.Group, g.Names.ElementAtOrDefault(d.Key) is { Length: > 0 } n ? n : g.Devices.Count > 1 ? Loc.T("Device {0}", d.Key + 1) : Loc.T("The device")));
            // runs of the same code, the call log's and the network's (MCC) apart
            List<List<CoeEvent>> Runs(string via)
            {
                var runs = new List<List<CoeEvent>>();
                foreach (var c in d.Where(e => e.CountryVia == via))
                    if (runs.Count > 0 && runs[^1][0].Country == c.Country) runs[^1].Add(c); else runs.Add([c]);
                return runs;
            }
            rows.AddRange(d.Where(e => e.CountryVia == "sms").Select(e => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                Loc.T("{0}: operator SMS of welcome in the country — {1}", e.Country, Sentence(e)), e.Epoch, e.Ref, true))
                .Concat(Runs("call").Select(r => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                    Loc.T("{0}: country code of {1} calls of the call log, from {2} to {3}", r[0].Country, r.Count, When(r[0].Epoch), When(r[^1].Epoch)), r[0].Epoch, r[0].Ref, true)))
                .Concat(Runs("mcc").Select(r => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                    Loc.T("{0}: mobile country code of the network in {1} records (cells, operator of the call), from {2} to {3}", r[0].Country, r.Count, When(r[0].Epoch), When(r[^1].Epoch)), r[0].Epoch, r[0].Ref, true)))
                .OrderBy(x => x.Epoch));
        }
        rows.Add(new(CoeSynopsisRole.Note, Loc.T("A call log's country code, a network's mobile country code and an operator's welcome SMS say which country's network the phone used then, not where its user was: positions and other records confirm it.")));
        return rows;
    }

    /// <summary>"Subjects at a glance" (Task 83): per phase, the records two devices hold of each other, what each device did and
    /// where, the positions near each other; then the contacts two or more devices share.</summary>
    static List<CoeSynopsisRow> Subjects(CoeGraph g, TimeZoneInfo zone)
    {
        var rows = new List<CoeSynopsisRow>();
        if (CoeSubjectsBuilder.Build(g, CoeRuleSet.Default.EpisodeGapSeconds) is not { } s) return rows;
        rows.Add(new(CoeSynopsisRole.Section, Loc.T("Subjects at a glance")));
        string Name(int d) => g.Names.ElementAtOrDefault(d) is { Length: > 0 } n ? n : Loc.T("Device {0}", d + 1);
        string When(long t) => CoeLinker.When(t, zone);
        foreach (var ph in Enum.GetValues<CoePhase>())
        {
            var pairs = s.Pairs.Where(p => p.Phase == ph).ToList();
            var act = s.Activity.Where(a => a.Phase == ph).ToList();
            var near = s.CoPresent.Where(c => c.Phase == ph).ToList();
            if (pairs.Count + act.Count + near.Count == 0) continue;
            rows.Add(new(CoeSynopsisRole.Group, ph switch { CoePhase.Before => Loc.T("Before"), CoePhase.During => Loc.T("At the moment"), _ => Loc.T("After") }));
            rows.AddRange(pairs.Select(p => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                Loc.T("{0} and {1}: {2} records on {0} name {1}, {3} on {1} name {0}; first {4}, last {5}", Name(p.A), Name(p.B), p.AtoB, p.BtoA, When(p.First), When(p.Last)), p.First)));
            rows.AddRange(act.Select(a => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                Loc.T("{0}: {1} communications, {2} media, {3} uses of the device, {4} positions", Name(a.Device), a.Communications, a.Media, a.Uses, a.Positions))));
            rows.AddRange(near.Select(c => new CoeSynopsisRow(CoeSynopsisRole.Fact,
                Loc.T("Positions near each other: {0}, within {1} m, at {2}", string.Join(", ", c.Devices.Select(Name)), (int)Math.Round(c.Meters), When(c.At)), c.At)));
        }
        if (s.Common.Count == 0) return rows;
        rows.Add(new(CoeSynopsisRole.Group, Loc.T("Common contacts (no device of the case owns them)")));
        rows.AddRange(s.Common.Take(CoeSubjectsBuilder.CommonMax).Select(c => new CoeSynopsisRow(CoeSynopsisRole.Fact, c.Shown + ": " + string.Join("; ",
            c.Sides.Select(x => Loc.T("{0} {1} records, {2} - {3}", Name(x.Device), x.Count, When(x.First), When(x.Last)))), c.Sides.Min(x => x.First))));
        if (s.Common.Count > CoeSubjectsBuilder.CommonMax)
            rows.Add(new(CoeSynopsisRole.Note, Loc.T("… and {0} more common contacts.", s.Common.Count - CoeSubjectsBuilder.CommonMax)));
        return rows;
    }

    /// <summary>"Use at the moment" (Task 82): per device its outcome, the records that make it, the nearest activity before
    /// and after, the time zone records and the usage sources.</summary>
    static List<CoeSynopsisRow> Use(CoeGraph g, TimeZoneInfo zone)
    {
        var rows = new List<CoeSynopsisRow>();
        var use = CoeUse.Build(g, CoeRuleSet.Default.EpisodeGapSeconds);
        if (use.Count == 0) return rows;
        var (from, to) = CoeUse.MomentOf(g)!.Value;
        rows.Add(new(CoeSynopsisRole.Section, Loc.T("Use at the moment")));
        if (g.Truncated) rows.Add(new(CoeSynopsisRole.Note, Loc.T("The window held more events than the lanes keep: the answer reads the events kept.")));
        string Time(long t) => CoeLinker.When(t, zone)[11..19];
        foreach (var r in use)
        {
            var name = g.Names.ElementAtOrDefault(r.Device) is { Length: > 0 } n ? n : g.Devices.Count > 1 ? Loc.T("Device {0}", r.Device + 1) : Loc.T("The device");
            rows.Add(new(CoeSynopsisRole.Group, $"{name}: {CoeUse.OutcomeText(r.Outcome)}"));
            rows.AddRange(r.Evidence.Select(e => new CoeSynopsisRow(CoeSynopsisRole.Around,
                Sentence(e) + (e.End is { } end ? " — " + Loc.T("until {0} ({1} s)", Time(end), end - e.Epoch) : ""), e.Epoch, e.Ref)));
            if (r.Outcome is CoeUseOutcome.NoneRecorded or CoeUseOutcome.CannotDetermine)
                rows.Add(new(CoeSynopsisRole.Note, CoeUse.SourcesText(r)));
            if (r.Before is { } b)
                rows.Add(new(CoeSynopsisRole.Around, Loc.T("Nearest activity before, {0} s earlier: {1}", from - (b.End ?? b.Epoch), Sentence(b)), b.Epoch, b.Ref));
            if (r.After is { } a)
                rows.Add(new(CoeSynopsisRole.Around, Loc.T("Nearest activity after, {0} s later: {1}", a.Epoch - to, Sentence(a)), a.Epoch, a.Ref));
            rows.AddRange(r.TimeChanges.Select(t => new CoeSynopsisRow(CoeSynopsisRole.Around, Loc.T("Time zone recorded: {0}", t.Label), t.Epoch, t.Ref)));
        }
        return rows;
    }

    static void Story(CoeGraph g, CoeStory? story, List<CoeSynopsisRow> rows)
    {
        var named = g.Focus.Anchors.Where(a => a.Kind != CoeAnchorKind.Period).Select(a => a.Shown).Where(s => s != "");
        rows.Add(new(CoeSynopsisRole.Title, Loc.T("The story of {0}", string.Join("; ", named))));
        // a file: where it comes from and where it went first, then the records that name it
        foreach (var s in (g.Element?.Origin ?? []).GroupBy(f => f.Section))
        {
            rows.Add(new(CoeSynopsisRole.Section, s.Key));
            rows.AddRange(s.Select(f => new CoeSynopsisRow(f.IsHeading ? CoeSynopsisRole.Group : CoeSynopsisRole.Fact, f.Text, f.Epoch, f.Ref) { Image = f.Image }));
        }
        if (g.Element is { Origin.Count: > 0 }) rows.Add(new(CoeSynopsisRole.Section, Loc.T("Records that name it")));
        if (g.Element is { Unrelated: > 0 } u)
            rows.Add(new(CoeSynopsisRole.Note, Loc.T("{0} other events of the same minutes are tied to nothing of it and are left out.", u.Unrelated)));
        var byRef = new Dictionary<CoeRef, CoeEvent>();
        foreach (var e in g.Events) byRef.TryAdd(e.Ref, e);
        var stepOf = new Dictionary<CoeRef, CoeStep>();
        foreach (var s in story?.Steps ?? []) foreach (var e in s.Events) stepOf.TryAdd(e.Ref, s);
        var anchors = g.Events.Where(e => e.IsAnchor).OrderBy(e => e.Epoch).ThenBy(e => e.Ref.Device).ToList();
        if (anchors.Count == 0) rows.Add(new(CoeSynopsisRole.Note, Loc.T("No record with a date names it.")));
        // an event is tied to a record when the collector tied it to the anchor (gold ring) inside the record's window, or when it is
        // in the record's step: the step's other events, the technical records its checks found
        long before = g.Focus.Before > 0 ? g.Focus.Before : 60, after = g.Focus.After > 0 ? g.Focus.After : 60;
        foreach (var a in anchors)
        {
            var step = stepOf.GetValueOrDefault(a.Ref);
            rows.Add(new(CoeSynopsisRole.Fact, Sentence(a), a.Epoch, a.Ref, step?.Strength == CoeStrength.Inferred));
            var tied = g.Events.Where(e => e.Highlighted && e.Epoch >= a.Epoch - before && e.Epoch <= a.Epoch + after)
                .Concat(step?.Events ?? [])
                .Concat((step?.Supports ?? []).SelectMany(s => s.Records).Select(r => byRef.GetValueOrDefault(r)).OfType<CoeEvent>())
                .Where(e => !e.IsAnchor).DistinctBy(e => e.Ref)
                .OrderBy(e => Math.Abs(e.Epoch - a.Epoch)).Take(AroundMax).OrderBy(e => e.Epoch).ToList();
            if (tied.Count == 0) rows.Add(new(CoeSynopsisRole.Note, Loc.T("Nothing tied to it was recorded at the same moment.")));
            else rows.Add(new(CoeSynopsisRole.Group, Loc.T("At the same moment, tied to it")));
            rows.AddRange(tied.Select(e => new CoeSynopsisRow(CoeSynopsisRole.Around,
                e.Tie == CoeTie.None ? Sentence(e) : Sentence(e) + " — " + TieShown(e), e.Epoch, e.Ref)));
        }
        if (g.Element is { Undated.Count: > 0 } el)
        {
            rows.Add(new(CoeSynopsisRole.Section, Loc.T("Records with no date ({0})", el.Undated.Count + el.UndatedLeft)));
            rows.AddRange(el.Undated.Select(u => new CoeSynopsisRow(CoeSynopsisRole.Fact, u.Label, null, u.Ref)));
            if (el.UndatedLeft > 0) rows.Add(new(CoeSynopsisRole.Note, Loc.T("… and {0} more", el.UndatedLeft)));
        }
    }

    /// <summary>Why the collector tied the event to the anchor, in the user's language (<see cref="CoeEvent.TieFormat"/> in English).</summary>
    public static string TieShown(CoeEvent e) => e.Tie switch
    {
        CoeTie.File => Loc.T("the same file"),
        CoeTie.Identifier => Loc.T("both records cite {0}", e.TieBy),
        CoeTie.Party => Loc.T("the same party {0}", e.TieBy),
        CoeTie.Place => Loc.T("a place within {0} m", e.TieBy),
        CoeTie.App => Loc.T("the same app {0}", e.TieBy),
        _ => "",
    };

    static void Moment(CoeGraph g, CoeSegment p, Func<CoeEvent, bool> shown, TimeZoneInfo zone, List<CoeSynopsisRow> rows)
    {
        // an instant reads the minute around it as "at the moment"
        long from = p.From == p.To ? p.From - 60 : p.From, to = p.From == p.To ? p.To + 60 : p.To;
        rows.Add(new(CoeSynopsisRole.Title, p.From == p.To ? Loc.T("What was happening at {0}", CoeLinker.When(p.From, zone)[..16])
            : Loc.T("What was happening from {0} to {1}", CoeLinker.When(p.From, zone)[..16], CoeLinker.When(p.To, zone)[..16])));
        var events = g.Events.Where(e => e.IsAnchor || e.Highlighted || shown(e)).ToList();
        long Distance(CoeEvent e) => e.Epoch < from ? from - e.Epoch : e.Epoch > to ? e.Epoch - to : 0;
        foreach (var (title, part) in new[]
        {
            (Loc.T("Before"), events.Where(e => e.Epoch < from)),
            (Loc.T("At the moment"), events.Where(e => e.Epoch >= from && e.Epoch <= to)),
            (Loc.T("After"), events.Where(e => e.Epoch > to)),
        })
        {
            rows.Add(new(CoeSynopsisRole.Section, title));
            // the user (what they wrote, called, shot) on the left, the phone (its own events and where it was) on the right, in one time order
            var user = part.Where(IsUser).ToList();
            var phone = part.Where(e => !IsUser(e)).ToList();
            if (user.Count + phone.Count == 0) { rows.Add(new(CoeSynopsisRole.Note, Loc.T("Nothing recorded."))); continue; }
            rows.Add(new(CoeSynopsisRole.Columns, Loc.T("What the user did ({0})", user.Count), Right: Loc.T("What the phone did and where it was ({0})", phone.Count)));
            rows.AddRange(user.OrderBy(Distance).Take(MomentMax).Concat(phone.OrderBy(Distance).Take(MomentMax)).OrderBy(e => e.Epoch)
                .Select(e => new CoeSynopsisRow(IsUser(e) ? CoeSynopsisRole.User : CoeSynopsisRole.Phone, Sentence(e), e.Epoch, e.Ref)));
            if (user.Count > MomentMax || phone.Count > MomentMax)
                rows.Add(new(CoeSynopsisRole.Note, Loc.T("{0} more of the user and {1} more of the phone are in the Lanes.",
                    Math.Max(0, user.Count - MomentMax), Math.Max(0, phone.Count - MomentMax))));
        }
    }

    /// <summary>A record in one plain sentence: what it records, with whom, on which app. The direction only when the record states it.</summary>
    public static string Sentence(CoeEvent e)
    {
        var p = e.PartyShown == "" ? Loc.T("an unknown party") : CoeStoryText.Readable(e.PartyShown);
        var text = e.Lane switch
        {
            CoeLane.Communications when e.Kind == "calls" => e.DirectionUnknown ? Loc.T("Call with {0}", p)
                : e.IsSent ? Loc.T("Outgoing call to {0}", p) : Loc.T("Incoming call from {0}", p),
            CoeLane.Communications when e.MediaKind != "" => e.DirectionUnknown ? Loc.T("{0} exchanged with {1}", CoeStoryText.MediaWord(e.MediaKind), p)
                : e.IsSent ? Loc.T("{0} sent to {1}", CoeStoryText.MediaWord(e.MediaKind), p) : Loc.T("{0} received from {1}", CoeStoryText.MediaWord(e.MediaKind), p),
            CoeLane.Communications => e.DirectionUnknown ? Loc.T("Message with {0}", p)
                : e.IsSent ? Loc.T("Message sent to {0}", p) : Loc.T("Message received from {0}", p),
            CoeLane.Media => (e.MediaKind switch
            {
                "image" => Loc.T("Photo {0}", Name(e)), "video" => Loc.T("Video {0}", Name(e)), "audio" => Loc.T("Audio {0}", Name(e)),
                _ => Loc.T("File {0}", Name(e)),
            }),
            CoeLane.Positions => e.Where is { } w ? Loc.T("Position {0}", string.Create(CultureInfo.InvariantCulture, $"{w.Lat:F5}, {w.Lon:F5}"))
                : Loc.T("Position"),
            _ => CoeKinds.KindText(e.Lane, e.Kind) + (e.App != "" ? ": " + e.App : ""),
        };
        if (e.App != "" && e.Lane == CoeLane.Communications) text = Loc.T("{0} on {1}", text, e.App == "Phone call log" ? Loc.T("Phone call log") : e.App);
        return CoeStoryText.WithWhy(char.ToUpper(text[0]) + text[1..], e);   // "an audio sent to…" opens the line
    }

    static bool IsUser(CoeEvent e) => e.Lane is CoeLane.Communications or CoeLane.Media;

    static string Name(CoeEvent e) => e.Media.FirstOrDefault()?.Name ?? e.Label;
}
