using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Coe;

/// <summary>Reads the events of a COE from the LAVA: the Timeline in the window, enriched by the conversation views.</summary>
public static partial class CoeCollector
{
    public const int LaneCap = 5000;
    public const long DefaultHalfWindow = 900;
    public const double RelatedMeters = 50;
    const int Page = 5000;

    /// <summary>A column naming the other side of a call or message, by its whole name.</summary>
    [GeneratedRegex(@"^(number|phone[ _]?number|address|partner|party|contact|caller|callee|remote|to|from)$", RegexOptions.IgnoreCase)]
    private static partial Regex PartyColumnRx();

    static long L(string s) => long.Parse(s, CultureInfo.InvariantCulture);

    /// <summary>Where a focus sits in time: the anchor's own span, the windows read around it (disjoint, in time order), the
    /// anchor's records and, for an element or a file, what was found of it: its undated records (device, table, rowid order),
    /// the dated ones kept as anchors and those left out beyond <see cref="CoeAnchorMatch.DatedCap"/>.</summary>
    sealed record Located(CoeSegment Span, IReadOnlyList<CoeSegment> Windows, HashSet<(int Device, string Table, long RowId)> Rows,
        IReadOnlyList<(int Device, string Table, long RowId)> Undated, int Dated, int DatedLeft)
    {
        /// <summary>A file alone: its origin, whose device times are anchor times too.</summary>
        public CoeFileOrigin? Origin { get; init; }
        public int Part { get; init; }
        public int Parts { get; init; } = 1;
        public string PartLabel { get; init; } = "";
    }

    static Located Locate(IReadOnlyList<CaseSession> sessions, CoeFocus focus, CancellationToken ct, TimeZoneInfo? zone = null)
    {
        if (focus.Anchors is [{ Kind: CoeAnchorKind.Period } one])
        {
            var p = new CoeSegment(L(one.Keys[0]), L(one.Keys[1]));
            return new Located(p, [Widen(p, focus)], [], [], 0, 0);
        }
        if (focus.Anchors is [{ Kind: CoeAnchorKind.Record } rec])
        {
            var d = L(rec.Keys[0]);
            if (d < 0 || d >= sessions.Count) throw new InvalidDataException(Loc.T("Device {0} is not open in this case.", rec.Keys[0]));
            var t = RecordEpoch(sessions[(int)d], rec.Keys[1], L(rec.Keys[2]));
            return new Located(new CoeSegment(t, t), [Widen(new CoeSegment(t, t), focus)], [((int)d, rec.Keys[1], L(rec.Keys[2]))], [], 0, 0);
        }
        // anchors together: the elements (a text, a file, a place, an app) and at most one period that limits them
        var elements = focus.Anchors.Where(x => CoeAnchorMatch.IsElement(x.Kind)).ToList();
        var periods = focus.Anchors.Where(x => x.Kind == CoeAnchorKind.Period).ToList();
        if (elements.Count == 0 || periods.Count > 1 || elements.Count + periods.Count != focus.Anchors.Count)
            throw new NotSupportedException(focus.Anchors is [var other] ? Loc.T("Anchor {0} is not supported yet.", other.Kind)
                : Loc.T("A COE takes a period, a record, or elements (a text, a file, a place, an app) with at most one period."));
        return LocateElement(sessions, focus, elements, periods is [var within] ? new CoeSegment(L(within.Keys[0]), L(within.Keys[1])) : null, ct,
            zone ?? ValueFormatter.Zone);
    }

    /// <summary>An element, a file, a place or an app: every record found for it on every device (for several anchors, the
    /// records all of them find). Each time of a dated record is an anchor time with its own window (Before/After around
    /// it), windows that touch merged; with a <paramref name="period"/> only the times inside it; the earliest
    /// <see cref="CoeAnchorMatch.DatedCap"/> records are kept. A COE needs a time: with no dated record it is refused.</summary>
    static Located LocateElement(IReadOnlyList<CaseSession> sessions, CoeFocus focus, IReadOnlyList<CoeAnchor> anchors, CoeSegment? period, CancellationToken ct,
        TimeZoneInfo zone)
    {
        var times = new Dictionary<(int Device, string Table, long RowId), List<long>>();
        var undated = new List<(int Device, string Table, long RowId)>();
        // a file alone: when it was created and modified on the device are anchor times, with no record to stand for them
        var origin = anchors is [{ Kind: CoeAnchorKind.File } file] ? CoeProvenance.Of(sessions, file, ct) : null;
        var own = origin?.Times.Where(t => period is null || t >= period.From && t <= period.To).ToList() ?? [];
        var outside = 0;
        for (var d = 0; d < sessions.Count; d++)
        {
            // several subjects (Task 112, step 5): the records of any of them, then those the other anchors also find
            var subjects = anchors.Where(a => a.Kind == CoeAnchorKind.Subject).ToList();
            var rows = subjects.Count > 1 ? Union(subjects.Select(a => CoeAnchorMatch.Rows(sessions[d], a, d, ct)))
                : CoeAnchorMatch.Rows(sessions[d], anchors[0], d, ct);
            foreach (var a in subjects.Count > 1 ? anchors.Where(a => a.Kind != CoeAnchorKind.Subject) : anchors.Skip(1))
            {
                var more = CoeAnchorMatch.Rows(sessions[d], a, d, ct);
                // into new sets: those Rows returned are kept for the next reload
                rows = rows.Where(x => more.ContainsKey(x.Key)).Select(x => (x.Key, Ids: x.Value.Intersect(more[x.Key]).ToHashSet()))
                    .Where(x => x.Ids.Count > 0).ToDictionary(x => x.Key, x => x.Ids, StringComparer.Ordinal);
            }
            if (rows.Count == 0) continue;
            var dated = new HashSet<(string Table, long RowId)>();
            foreach (var (table, rowId, epoch) in Timeline.TimesOf(sessions[d], rows)) // in time order: a record's first time first
            {
                dated.Add((table, rowId));
                if (period is not null && (epoch < period.From || epoch > period.To)) continue;
                if (times.TryGetValue((d, table, rowId), out var list)) list.Add(epoch);
                else times[(d, table, rowId)] = [epoch];
            }
            outside += dated.Count(x => !times.ContainsKey((d, x.Table, x.RowId)));
            foreach (var (table, ids) in rows.OrderBy(x => x.Key, StringComparer.Ordinal))
                undated.AddRange(ids.Where(id => !dated.Contains((table, id))).Order().Select(id => (d, table, id)));
        }
        if (times.Count == 0 && own.Count == 0)
        {
            var (shown, named) = (string.Join("; ", anchors.Select(a => a.Shown)), CoeAnchorMatch.Named(anchors));
            throw new InvalidDataException(
                outside > 0 ? Loc.T("The records found for {0} have no time in the period: {1} are dated outside it.", shown, outside)
                : undated.Count == 0 ? named ? Loc.T("No record names {0}.", shown) : Loc.T("No record found for {0}.", shown)
                : named ? Loc.T("Records that name {0}: {1}, none with a date. A COE needs a time: find them with the search.", shown, undated.Count)
                : Loc.T("Records found for {0}: {1}, none with a date. A COE needs a time.", shown, undated.Count));
        }
        var ordered = times.OrderBy(x => x.Value[0]).ThenBy(x => x.Key.Device).ThenBy(x => x.Key.Table, StringComparer.Ordinal).ThenBy(x => x.Key.RowId)
            .ToList();
        // with a period, the earliest records in it; in the whole extraction, the part asked for (Task 112)
        var many = period is null;
        var parts = Parts(ordered, x => x.Value[0], many ? focus.PartBy : CoePartBy.Records, zone);
        var part = many ? Math.Clamp(focus.Part, 0, Math.Max(parts.Count - 1, 0)) : 0;
        var kept = parts.Count > 0 ? parts[part] : [];
        many &= parts.Count > 1;
        if (many && kept.Count > 0)   // the file's own times of this part only
            own = [.. own.Where(t => t >= kept[0].Value[0] && t <= kept[^1].Value[0])];
        var epochs = kept.SelectMany(x => x.Value).Concat(own).Order().ToList();
        var windows = new List<CoeSegment>();
        foreach (var t in epochs)
        {
            var w = Widen(new CoeSegment(t, t), focus);
            if (windows.Count == 0 || w.From > windows[^1].To + 1) windows.Add(w);
            else if (w.To > windows[^1].To) windows[^1] = windows[^1] with { To = w.To };
        }
        return new Located(new CoeSegment(epochs[0], epochs[^1]), windows, [.. kept.Select(x => x.Key)], undated, kept.Count, times.Count - kept.Count)
            { Origin = origin, Part = many ? part : 0, Parts = many ? parts.Count : 1, PartLabel = many ? PartLabel(kept, zone) : "" };
    }

    static IReadOnlyDictionary<string, HashSet<long>> Union(IEnumerable<IReadOnlyDictionary<string, HashSet<long>>> all)
    {
        var union = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        foreach (var rows in all)
            foreach (var (table, ids) in rows)
                if (union.TryGetValue(table, out var set)) set.UnionWith(ids);
                else union[table] = [.. ids];   // a new set: those Rows returned are kept for the next reload
        return union;
    }

    /// <summary>Task 112: the dated records (in time order) divided into parts of at most <see cref="CoeAnchorMatch.DatedCap"/>;
    /// by week or month, each calendar week (from Monday) or month in <paramref name="zone"/> is a part, one beyond the cap divided
    /// by records. No record, no part.</summary>
    public static List<List<T>> Parts<T>(IReadOnlyList<T> sorted, Func<T, long> epoch, CoePartBy by, TimeZoneInfo zone)
    {
        string Bucket(long t)
        {
            var d = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(t), zone).Date;
            return by == CoePartBy.Month ? d.ToString("yyyy-MM", CultureInfo.InvariantCulture)
                : d.AddDays(-(((int)d.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        List<List<T>> groups = by == CoePartBy.Records ? [[.. sorted]]
            : [.. sorted.GroupBy(x => Bucket(epoch(x))).Select(g => g.ToList())];   // GroupBy keeps the first-seen order: time order
        return [.. groups.Where(g => g.Count > 0).SelectMany(g => g.Chunk(CoeAnchorMatch.DatedCap).Select(c => c.ToList()))];
    }

    static string PartLabel(List<KeyValuePair<(int Device, string Table, long RowId), List<long>>> kept, TimeZoneInfo zone)
    {
        string Day(long t) => TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(t), zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (from, to) = (Day(kept[0].Value[0]), Day(kept[^1].Value[0]));
        return from == to ? from : from + " → " + to;
    }

    /// <summary>The anchor's own span, without Before/After: a period's two ends, a record's instant, the first and last time
    /// of the records that name an element or a file (which searches every artifact of every device: off the UI thread).</summary>
    public static CoeSegment AnchorSpan(IReadOnlyList<CaseSession> sessions, CoeFocus focus, CancellationToken ct = default) =>
        Locate(sessions, focus, ct).Span;

    /// <summary>From the start of the first window read to the end of the last.</summary>
    public static CoeSegment Window(IReadOnlyList<CaseSession> sessions, CoeFocus focus, CancellationToken ct = default)
    {
        var w = Locate(sessions, focus, ct).Windows;
        return new CoeSegment(w[0].From, w[^1].To);
    }

    static CoeSegment Widen(CoeSegment span, CoeFocus focus)
    {
        long before = focus.Before, after = focus.After;
        if (span.From == span.To && before == 0 && after == 0) before = after = DefaultHalfWindow;
        return new CoeSegment(span.From - before, span.To + after);
    }

    /// <summary>The earliest time among the row's date columns that exist in its table, 0 skipped as the Timeline does and
    /// negative placeholders (-1) too: the record's event (its first time in the window) then sits on the anchor's time.</summary>
    static long RecordEpoch(CaseSession s, string table, long rowId)
    {
        var a = s.Manifest.Artifacts.FirstOrDefault(x => x.TableName == table) ?? throw new InvalidDataException(Loc.T("Table {0} is not in the report.", table));
        using var con = s.OpenDb();
        var cols = ArtifactQuery.ExistingColumns(con, a).Where(c => c.IsDateTime).ToList();
        if (cols.Count == 0) throw new UndatedRecordException(Loc.T("{0} has no time column.", a.Name));
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", cols.Select(c => ArtifactQuery.Q(c.Sql)))} FROM {ArtifactQuery.Q(table)} WHERE rowid = $r";
        cmd.Parameters.AddWithValue("$r", rowId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException(Loc.T("Row {0} of {1} not found.", rowId, table));
        long? first = null;
        for (int i = 0; i < cols.Count; i++)
            if (ValueFormatter.TryEpoch(r.GetValue(i), out var t) && t.ToUnixTimeSeconds() is var v and > 0 && (first is null || v < first)) first = v;
        return first ?? throw new UndatedRecordException(Loc.T("Row {0} of {1} has no time.", rowId, table));
    }

    /// <summary>A record with no time to anchor a COE on (a contact): the COE follows what it names instead
    /// (<see cref="CoeAnchorMatch.IdentifiersOf"/>) in a period the examiner chooses.</summary>
    /// An IOException, as InvalidDataException is sealed: the handlers that catch reading errors still catch it.
    public sealed class UndatedRecordException(string message) : IOException(message);

    /// <summary>One device's connection, media resolver and media uses (built on first use), shared by the whole collection.</summary>
    sealed class Db(CaseSession s, CancellationToken ct) : IDisposable
    {
        HashSet<string>? _sent;
        IReadOnlyDictionary<string, string>? _lids;
        public CaseSession Session => s;
        /// <summary>A WhatsApp LID party as the phone key jid_map links it to (CrossDevice.LidPhones); any other key as it is.</summary>
        public string Party(string key) => (_lids ??= CrossDevice.LidPhones(s, Con)).TryGetValue(key, out var p) ? p : key;
        public SqliteConnection Con { get; } = s.OpenDb();
        public MediaResolver Media { get; } = new(s);
        /// <summary>The file was carried by a sent message: any reference to the same file (each artifact has its own), as GalleryViewModel groups them.</summary>
        public bool InSentMessage(MediaRef m) => (_sent ??= SentFiles()).Contains(m.ExtractionPath ?? m.RefId);
        HashSet<string> SentFiles()
        {
            var uses = MediaUses.Build(Con, s.Manifest, ct);
            return Media.All(Con, int.MaxValue).Where(m => uses.TryGetValue(m.RefId, out var u) && u.Any(x => x.Sent == true))
                .Select(m => m.ExtractionPath ?? m.RefId).ToHashSet(StringComparer.Ordinal);
        }
        public void Dispose() => Con.Dispose();
    }

    /// <param name="zone">The COE's zone, for the times in the labels (LEXIS' zone when null).</param>
    /// <param name="tierOf">The version's tier of a lane's kind (the catalogue's when null): Hidden events stay out of the cap.</param>
    /// <param name="sameAppOtherParties">A subject's COE ties by "the same app" also the messages and calls with other contacts
    /// (<see cref="CoeRuleSet.SameAppOtherParties"/>); off, only the app's use without a contact is tied by it.</param>
    public static CoeGraph Collect(IReadOnlyList<CaseSession> sessions, CoeFocus focus, CancellationToken ct = default, int laneCap = LaneCap,
        TimeZoneInfo? zone = null, Func<CoeLane, string, CoeTier>? tierOf = null, bool sameAppOtherParties = false)
    {
        zone ??= ValueFormatter.Zone;
        var at = Locate(sessions, focus, ct, zone);
        var element = focus.Anchors.Any(a => CoeAnchorMatch.IsElement(a.Kind));
        bool IsAnchor(TimelineEvent e) => at.Rows.Contains((e.Device, e.Artifact.TableName, e.RowId));
        var view = Timeline.Open(sessions, spans: [.. at.Windows.Select(w => (w.From, w.To))]);
        var seen = new HashSet<(int, string, long)>();
        var later = new Dictionary<(int, string, long), List<long>>();
        var raw = new List<TimelineEvent>();
        for (long start = 0; start < view.Count; start += Page)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var e in view.Fetch(start, Page))
            {
                var key = (e.Device, e.Artifact.TableName, e.RowId);
                if (seen.Add(key)) raw.Add(e); // one event per record: its first time in the window; the others go to OtherTimes
                else if (later.TryGetValue(key, out var t)) t.Add(e.Epoch);
                else later[key] = [e.Epoch];
            }
        }
        var dbs = new Dictionary<int, Db>();
        Db DbOf(int device) => dbs.TryGetValue(device, out var d) ? d : dbs[device] = new Db(sessions[device], ct);
        try
        {
            var events = new List<CoeEvent>(raw.Count);
            var perLane = new int[4];
            var truncated = false;
            foreach (var g in raw.Where(e => IsCommunication(e.Artifact)).GroupBy(e => (e.Device, e.Artifact)))
            {
                ct.ThrowIfCancellationRequested();
                events.AddRange(Communications(g.Key.Artifact, [.. g], DbOf(g.Key.Device), IsAnchor, zone));
            }
            // the identifiers of the subject and of each device, keyed as the parties are
            var owners = sessions.Count > 1 || focus.Anchors.Any(a => a.Kind == CoeAnchorKind.Subject)
                ? Enumerable.Range(0, sessions.Count).Select(d => OwnersOf(DbOf(d))).ToList() : [];
            var subjectKeys = focus.Anchors.Where(a => a.Kind == CoeAnchorKind.Subject).SelectMany(a => a.Keys)
                .Select(k => CrossDevice.Identify(k, true, false, null, true)?.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
            // a number written without its country code is the party of the only international number of the window (and of
            // the devices' and the subject's numbers) ending with it, else a party of its own: never by its last digits alone
            var alias = CrossDevice.PhoneAliases(events.SelectMany(e => new[] { e.Party, e.From }).Concat(owners.SelectMany(o => o)).Concat(subjectKeys));
            if (alias.Count > 0)
            {
                string R(string k) => alias.GetValueOrDefault(k, k);
                events = [.. events.Select(e => alias.ContainsKey(e.Party) || alias.ContainsKey(e.From) ? e with { Party = R(e.Party), From = R(e.From) } : e)];
                owners = [.. owners.Select(o => (IReadOnlySet<string>)o.Select(R).ToHashSet(StringComparer.Ordinal))];
                subjectKeys = subjectKeys.Select(R).ToHashSet(StringComparer.Ordinal);
            }
            events = Collapse(events);
            // ponytail: every event of the window is read and classified before the cap (its lane and tier need its media
            // and values); a count query per artifact first if a window ever holds millions of rows
            foreach (var e in raw)
            {
                ct.ThrowIfCancellationRequested();
                if (IsCommunication(e.Artifact)) continue;
                var db = DbOf(e.Device);
                IReadOnlyList<MediaRef> media = e.Columns.Any(c => c.IsMedia) ? MediaOf(db, e) : [];
                if (media.Count == 0) media = PathMedia(e); // a file the record names only by its path (Task 19)
                var lane = MacroCategories.Of(e.Artifact) == MacroCategories.Media || media.Any(m => m.Exists) ? CoeLane.Media
                         : GeoExtractor.GeoPairs(e.Artifact).Count > 0 ? CoeLane.Positions
                         : CoeLane.Device;
                string kind = Kind(e.Artifact), app = "";
                var tier = CoeTier.Primary;
                if (lane == CoeLane.Device)
                {
                    // every cell's value, not Summary: its first five fields with their headers miss Event Type (13th in Usage Stats)
                    var values = e.Columns.Select((c, i) => ValueFormatter.Display(e.Values[i], c)).ToList();
                    var k = CoeKinds.Of(e.Artifact.Name, values);
                    (kind, tier, app) = (k.Kind, k.Tier, CoeKinds.AppOf(values));
                }
                if (tierOf is not null) tier = tierOf(lane, kind);
                // ponytail: Hidden events stay in memory uncounted; a cap for them too if a window ever holds millions
                var isAnchor = IsAnchor(e); // the anchor is never cut
                if (tier != CoeTier.Hidden && !isAnchor && ++perLane[(int)lane] > laneCap) { truncated = true; continue; }
                var t = lane == CoeLane.Media ? TypeOf(e.Columns, e.Values) : default;
                var sent = lane == CoeLane.Media && (media.Any(db.InSentMessage) || Outgoing(e.Columns, e.Values) == true);
                var network = NetworkCountry(e);
                events.Add(new CoeEvent(RefOf(e), e.Epoch, lane, kind, Short("", e.SummaryIn(zone)), "", "", sent, RecoveryKind.None, "",
                    Coord(e), media, app, isAnchor)
                    { Country = network, CountryVia = network == "" ? "" : "mcc", Detail = DetailOf(e, zone), MediaKind = lane == CoeLane.Media ? MediaKindOf(media, t) is { Length: > 0 } mk ? mk : "file" : "", Ephemeral = t.Ephemeral,
                      End = lane == CoeLane.Device ? EndOf(e.Columns, e.Values, e.Epoch) : null });
            }
            bool Counted(CoeEvent x) => x.Lane == CoeLane.Communications && !x.IsAnchor && (tierOf?.Invoke(x.Lane, x.Kind) ?? CoeTier.Primary) != CoeTier.Hidden;
            var comms = events.Where(Counted).ToList();
            if (comms.Count > laneCap) // messages arrive chat by chat: cut after the enrichment, the earliest kept
            {
                truncated = true;
                comms.Sort(ByTime);
                events = [.. events.Where(x => !Counted(x)), .. comms.Take(laneCap)];
            }
            events = [.. events.Select(x => later.TryGetValue((x.Ref.Device, x.Ref.TableName, x.Ref.RowId), out var t) ? x with { OtherTimes = t } : x)];
            events.Sort(ByTime);
            var undated = element ? UndatedOf(at.Undated, DbOf, zone, ct) : [];
            var subject = focus.Anchors.Any(a => a.Kind == CoeAnchorKind.Subject);
            var marked = MarkRelated(events, apps: element ? AppsOf(events, at.Origin) : null, otherParties: !subject || sameAppOtherParties);
            // a file or a text: only what is tied to it (its records, its party, its file, its place, its app); the rest of the windows
            // is what the phone did at the same time for other reasons, counted and left out. A place or an app keeps the windows
            // whole: what the phone did there, or while the app ran, is the question
            // a subject: on a device it owns (one of its identifiers is an account or a SIM line of it) every event is what the subject did
            var own = Enumerable.Range(0, owners.Count).Where(d => owners[d].Overlaps(subjectKeys)).ToList();
            var thing = focus.Anchors.Any(a => a.Kind is CoeAnchorKind.File or CoeAnchorKind.Term or CoeAnchorKind.Subject);
            IReadOnlyList<CoeEvent> kept = thing ? [.. marked.Where(e => e.IsAnchor || e.Highlighted || own.Contains(e.Ref.Device))] : marked;
            return new CoeGraph(focus, Enumerable.Range(0, sessions.Count).ToList(), at.Windows, kept, [], [], [], truncated)
            {
                Period = element ? null : at.Span,
                Element = element ? new CoeElement(at.Dated, at.DatedLeft, undated, at.Undated.Count - undated.Count)
                    { Part = at.Part, Parts = at.Parts, PartLabel = at.PartLabel, Origin = at.Origin?.Facts ?? [], Unrelated = marked.Count - kept.Count, SubjectDevices = own } : null,
                Owners = sessions.Count > 1 ? owners : [],
                UsageSources = [.. sessions.Select(s => (IReadOnlyList<string>)[.. s.Manifest.Artifacts
                    .Where(a => a.RecordCount > 0 && CoeUse.IsUsageSource(a.Name)).Select(a => a.Name).Distinct()])],
            };
        }
        finally
        {
            foreach (var d in dbs.Values) d.Dispose();
        }
    }

    /// <summary>The device's account identifiers as party keys: its phone numbers and e-mail addresses (a username is no key),
    /// and the numbers of its SIM lines, which an iPhone's accounts rarely hold (its calls arrive on them all the same).</summary>
    static IReadOnlySet<string> OwnersOf(Db db) =>
        AccountRoster.Collect(db.Con, db.Session.Manifest.Artifacts).SelectMany(e => e.Ids)
            .Select(i => CrossDevice.Identify(i.Value, i.IsPhone, false, null, true)?.Key)
            .Concat(SimLines(db).Select(v => CrossDevice.Identify(v, true, false, null, true)?.Key))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);

    // the SIM records as the LEAPPs name them (Android "siminfo", iOS "Subscriber Info" and "SIM - UUID") and their number
    // column ("Number", "MDN", "subscriber_mdn"); not an ICCID, an IMSI or a serial number
    static readonly Regex SimArtifact = new(@"\bsim\b|siminfo|subscriber info", RegexOptions.IgnoreCase);
    static readonly Regex SimNumber = new(@"^(number|phone number|msisdn|mdn|subscriber mdn)( as stored)?$");

    static IEnumerable<string> SimLines(Db db)
    {
        foreach (var a in db.Session.Manifest.Artifacts.Where(a => a.RecordCount is > 0 and <= 100 && SimArtifact.IsMatch(a.Name)))
        {
            List<string> found = [];
            try
            {
                var cols = ArtifactQuery.ExistingColumns(db.Con, a);
                var num = cols.Select((c, i) => (c, i)).Where(x => SimNumber.IsMatch(AccountRoster.Norm(x.c))).Select(x => x.i).ToArray();
                if (num.Length == 0) continue;
                foreach (var r in ArtifactQuery.All(db.Con, a))
                    found.AddRange(num.Select(i => ValueFormatter.Format(r.Values[i], cols[i]).Trim()).Where(v => v != ""));
            }
            catch (SqliteException) { continue; } // an unreadable artifact adds nothing
            foreach (var v in found) yield return v;
        }
    }

    /// <summary>The order of the events: time, then device, table, rowid.</summary>
    static int ByTime(CoeEvent a, CoeEvent b) => a.Epoch != b.Epoch ? a.Epoch.CompareTo(b.Epoch)
        : a.Ref.Device != b.Ref.Device ? a.Ref.Device.CompareTo(b.Ref.Device)
        : a.Ref.TableName != b.Ref.TableName ? string.CompareOrdinal(a.Ref.TableName, b.Ref.TableName)
        : a.Ref.RowId.CompareTo(b.Ref.RowId);

    /// <summary>The events tied to the anchor's records (a record, or those naming an element or a file) get Highlighted: same
    /// non-empty party, same media (ref id or file) on the anchor's device (LAVA's ref id hashes the path, so another phone's
    /// file at the same path has it too), a file name or id an anchor's record cites on the same device (<see cref="IdToken"/>),
    /// a place within <paramref name="meters"/> of an anchor's. A period has no anchor record: nothing is highlighted. The
    /// strongest reason is kept in <see cref="CoeEvent.Tie"/>.</summary>
    /// <param name="apps">An element's apps per device (<see cref="AppsOf"/>): an event of one of them on that device is tied too.</param>
    /// <param name="otherParties">False: a message or call with a contact that is not the anchor's is not tied by the app alone.</param>
    public static IReadOnlyList<CoeEvent> MarkRelated(IReadOnlyList<CoeEvent> events, double meters = RelatedMeters,
        IReadOnlyDictionary<int, IReadOnlySet<string>>? apps = null, bool otherParties = true)
    {
        var anchors = events.Where(e => e.IsAnchor).ToList();
        string? SameApp(CoeEvent e) => e.App != "" && apps?.GetValueOrDefault(e.Ref.Device) is { } t
            && t.Any(x => e.App.Contains(x, StringComparison.OrdinalIgnoreCase) || CoeProvenance.Token(e.App).Equals(x, StringComparison.OrdinalIgnoreCase)) ? e.App : null;
        CoeEvent Tied(CoeEvent e, CoeTie tie, string by) => e with { Highlighted = true, Tie = tie, TieBy = by };
        if (anchors.Count == 0) return apps is null ? events : [.. events.Select(e => SameApp(e) is { } app ? Tied(e, CoeTie.App, app) : e)];
        // an element has up to CoeAnchorMatch.DatedCap anchors: each event looks at the few that can tie it, not at all of them
        var parties = anchors.Select(a => a.Party).Where(p => p != "").ToHashSet(StringComparer.Ordinal);
        var withMedia = anchors.Where(a => a.Media.Count > 0).ToList();
        var places = anchors.Select(a => a.Where).OfType<GeoPoint>().ToList();
        // the file names and ids the anchors' records cite, per device: a camera's IMG_0001.jpg is on every phone
        var ids = anchors.SelectMany(a => IdsOf(a).Select(id => (a.Ref.Device, id.ToLowerInvariant()))).ToHashSet();
        bool SameMedia(MediaRef m, MediaRef n) =>
            m.RefId == n.RefId || m.FullPath is not null && string.Equals(m.FullPath, n.FullPath, StringComparison.OrdinalIgnoreCase)
            || CoeLinker.SharedPath(m.SourcePath) is { } s && string.Equals(s, CoeLinker.SharedPath(n.SourcePath), StringComparison.OrdinalIgnoreCase);
        CoeEvent Mark(CoeEvent e)
        {
            if (e.IsAnchor) return e;
            if (e.Media.Count > 0 && withMedia.Any(a => e.Ref.Device == a.Ref.Device && e.Media.Any(m => a.Media.Any(n => SameMedia(m, n)))))
                return Tied(e, CoeTie.File, "");
            if (ids.Count > 0 && IdsOf(e).FirstOrDefault(id => ids.Contains((e.Ref.Device, id.ToLowerInvariant()))) is { } cited) return Tied(e, CoeTie.Identifier, cited);
            if (parties.Contains(e.Party)) return Tied(e, CoeTie.Party, e.PartyShown != "" ? e.PartyShown : e.Party);
            if (e.Where is { } q && places.Select(p => CrossDevice.Meters(p.Lat, p.Lon, q.Lat, q.Lon)).Where(m => m <= meters).DefaultIfEmpty(-1).Min() is var d and >= 0)
                return Tied(e, CoeTie.Place, Math.Round(d).ToString(CultureInfo.InvariantCulture));
            if (!otherParties && e.Lane == CoeLane.Communications && e.Party != "") return e; // another contact: not the subject's
            return SameApp(e) is { } app ? Tied(e, CoeTie.App, app) : e;
        }
        return events.Select(Mark).ToList();
    }

    /// <summary>A file name with a media or document extension, or a UUID: what two records of one phone cite only when they
    /// speak of the same thing (a folder, a number or a time is shared by unrelated records).</summary>
    static readonly Regex IdToken = new(@"[\w\-]{3,}\.(?:jpe?g|png|heic|gif|webp|mp4|mov|3gp|m4a|opus|aac|mp3|wav|pdf|docx?|xlsx?|pptx?|zip|apk|vcf|txt)\b"
        + @"|\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The file names and ids in an event's fields, text and media names.</summary>
    static IEnumerable<string> IdsOf(CoeEvent e) =>
        IdToken.Matches(e.Detail + "\n" + e.Text + "\n" + string.Join("\n", e.Media.Select(m => m.Name))).Select(m => m.Value);

    /// <summary>An element's apps per device: those of the records that name it, and for a file the app of its folder, the
    /// camera or screenshots that made it and the apps that carried it (<see cref="CoeFileOrigin.Apps"/>).</summary>
    static Dictionary<int, IReadOnlySet<string>> AppsOf(IReadOnlyList<CoeEvent> events, CoeFileOrigin? origin)
    {
        var apps = new Dictionary<int, HashSet<string>>();
        HashSet<string> Of(int d) => apps.TryGetValue(d, out var s) ? s : apps[d] = new(StringComparer.OrdinalIgnoreCase);
        foreach (var e in events.Where(e => e.IsAnchor && e.App != "")) Of(e.Ref.Device).Add(CoeProvenance.Token(e.App));
        foreach (var (d, set) in origin?.Apps ?? new Dictionary<int, IReadOnlySet<string>>()) Of(d).UnionWith(set);
        return apps.ToDictionary(x => x.Key, x => (IReadOnlySet<string>)x.Value);
    }

    /// <summary>The first <see cref="CoeAnchorMatch.UndatedCap"/> undated records that name the element, read from their tables:
    /// label and detail as an event's.</summary>
    static List<CoeUndated> UndatedOf(IReadOnlyList<(int Device, string Table, long RowId)> refs, Func<int, Db> dbOf, TimeZoneInfo zone, CancellationToken ct)
    {
        var list = new List<CoeUndated>();
        foreach (var g in refs.Take(CoeAnchorMatch.UndatedCap).GroupBy(r => (r.Device, r.Table)))
        {
            ct.ThrowIfCancellationRequested();
            var db = dbOf(g.Key.Device);
            if (db.Session.Manifest.Artifacts.FirstOrDefault(x => x.TableName == g.Key.Table) is not { } a) continue;
            var cols = ArtifactQuery.ExistingColumns(db.Con, a);
            foreach (var r in ArtifactQuery.All(db.Con, a, rowIds: [.. g.Select(x => x.RowId)]))
            {
                // no time of its own: every filled field is in the label and the detail
                var e = new TimelineEvent(0, a, new ColumnInfo("", "", null), r.RowId, cols, r.Values) { Device = g.Key.Device };
                list.Add(new CoeUndated(new CoeRef(g.Key.Device, g.Key.Table, r.RowId, null), a.Name, Short("", e.SummaryIn(zone)), DetailOf(e, zone)));
            }
        }
        return list;
    }

    /// <summary>One event per message: the same time, kind, app, party, direction, text and end on one device, recorded by
    /// several sources (the live chat, each backup file of a backup artifact, two artifacts of the same database), is one event
    /// whose other records are its Copies. Within one source identical rows are distinct messages ("ok", "ok"): the n-th row of
    /// each source goes with the n-th of the others; except a text of <see cref="RepeatedTextMin"/> characters or more, or a
    /// call with its end, at the same second: no one sends that twice in one second, an import or a migration of the phone wrote
    /// the record again with a new row id and GUID (Task 128). The event is the anchor's record, else one with media, else one
    /// from a live database; every other record stays a Copy.</summary>
    static List<CoeEvent> Collapse(List<CoeEvent> comms) =>
        [.. comms.GroupBy(e => (e.Ref.Device, e.Epoch, e.Kind, e.App, e.Party, e.IsSent, e.Text, e.End))
            .SelectMany(g => g.GroupBy(e => (e.Ref.TableName, e.Backup)).SelectMany(s => s.OrderBy(e => e.Ref.RowId).Select((e, i) => (e, i: Again(e) ? 0 : i)))
                .GroupBy(x => x.i, x => x.e)
                .Select(n =>
                {
                    var first = n.OrderByDescending(e => e.IsAnchor).ThenByDescending(e => e.Media.Count > 0).ThenBy(e => e.Backup != "")
                        .ThenBy(e => e.Ref.TableName, StringComparer.Ordinal).ThenBy(e => e.Backup, StringComparer.Ordinal).First();
                    return n.Count() == 1 ? first : first with { Copies = [.. n.Where(e => e != first).Select(e => e.Ref)] };
                }))];

    /// <summary>The length from which the same text at the same second in one source is one message written twice (Collapse).</summary>
    internal const int RepeatedTextMin = 30;

    static bool Again(CoeEvent e) => e.Text.Length >= RepeatedTextMin || e.Kind == "calls" && e.End is not null;

    /// <summary>The row's Backup column (LEXIS' WhatsApp backups name the backup file there); "" when it has none.</summary>
    static string BackupOf(TimelineEvent e) => Cell(e, "backup");

    /// <summary>The column of LEXIS' WhatsApp messages holding the media hash the app stored ("Media File Hash (as stored)").</summary>
    internal const string AppHashColumn = "media_file_hash_as_stored";

    /// <summary>The row's value in the column <paramref name="sql"/>, "" when it has none.</summary>
    static string Cell(TimelineEvent e, string sql)
    {
        for (var i = 0; i < e.Columns.Count; i++)
            if (e.Columns[i].Sql.Equals(sql, StringComparison.OrdinalIgnoreCase)) return ValueFormatter.Format(e.Values[i], e.Columns[i]).Trim();
        return "";
    }

    /// <summary>The app a communication artifact is of, so that every message and call names it even with no known party
    /// (Task 128): an app CrossDevice knows by name (WhatsApp, Telegram...); else the system store its source is (the
    /// telephony provider's SMS and MMS, the call log, iOS Messages and Phone); else the app LEXIS files it under when that is
    /// not the report's generic category; else the app whose data folder holds the source (its name, else its package); else
    /// the category.</summary>
    public static string AppName(ArtifactInfo a)
    {
        if (CrossDevice.AppOf(a) is { } known) return known;
        var paths = (a.SourcePath ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => "/" + p.Replace('\\', '/').TrimStart('/')).ToList();
        foreach (var (rx, store) in SystemStores)
            if (paths.Any(rx.IsMatch)) return store;
        if (!a.Category.Equals(a.ReportCategory, StringComparison.OrdinalIgnoreCase)) return a.Category;
        return paths.Select(MediaOrigin.Package).OfType<string>().Select(p => MediaOrigin.AppName(p) ?? p).FirstOrDefault() ?? a.Category;
    }

    // the stores of the system, no app's own: their records are written by whichever app sends the SMS or places the call
    static readonly (Regex Path, string App)[] SystemStores =
    [
        (new(@"/com\.android\.providers\.telephony/", RegexOptions.IgnoreCase), "SMS/MMS"),
        (new(@"/Library/SMS/sms\.db", RegexOptions.IgnoreCase), "SMS/iMessage"),
        (new(@"providers\.contacts/databases/calllog\.db|/Library/CallHistoryDB/", RegexOptions.IgnoreCase), "Phone call log"),
    ];

    /// <summary>The country of an operator's roaming welcome SMS ("Welcome to Germany", "Benvenuto in Germania", "Willkommen
    /// in ..."), as the text writes it; "" for any other text. The text has to speak of roaming too: a friend's "welcome to
    /// Rome" is no operator's message.</summary>
    public static string RoamingCountry(string text) =>
        text.Contains("roaming", StringComparison.OrdinalIgnoreCase) && WelcomeRx().Match(text) is { Success: true } m ? m.Groups["c"].Value.Trim() : "";

    [GeneratedRegex(@"\b(?:[Bb]envenut[oa]|[Ww]elcome|[Ww]illkommen|[Bb]ienvenue|[Bb]ienvenid[oa]|[Bb]em-vind[oa]|[Ww]elkom)\s+(?:in der|in|im|to the|to|en|au|aux|à|a|ao|nel|nello|nella|negli|nelle)\s+(?<c>\p{Lu}[\p{L}' -]{1,30}?)\s*[!,.:;]")]
    private static partial Regex WelcomeRx();

    /// <summary>The country code a call log stores with the call (Android calls.countryiso, iOS ZISO_COUNTRY_CODE): two letters,
    /// upper case; "" when the record has none.</summary>
    static string CallCountry(TimelineEvent e)
    {
        for (var i = 0; i < e.Columns.Count; i++)
            if (CountryColumnRx().IsMatch(e.Columns[i].Sql)
                && ValueFormatter.Format(e.Values[i], e.Columns[i]).Trim() is { Length: 2 } v && v.All(char.IsAsciiLetter))
                return v.ToUpperInvariant();
        return "";
    }

    [GeneratedRegex(@"^(country_?iso|iso_country_code|country_iso_code)(_as_stored)?$", RegexOptions.IgnoreCase)]
    private static partial Regex CountryColumnRx();

    /// <summary>The network a record names by its mobile country code (Task 128): an MCC column, or the first three digits of an
    /// operator's MCC+MNC (Scone call data logs, the cells of the iOS location cache), as "IT (MCC 222)", or "MCC 999" when the code
    /// is not in <see cref="MccCountries"/>; "" with none. A SIM's own codes (an artifact or column named for the SIM) are its home
    /// network, not the one used, and are left out.</summary>
    public static string NetworkCountry(TimelineEvent e)
    {
        if (e.Artifact.Name.Contains("sim", StringComparison.OrdinalIgnoreCase)) return "";
        for (var i = 0; i < e.Columns.Count; i++)
            if (MccColumnRx().IsMatch(e.Columns[i].Sql)
                && ValueFormatter.Format(e.Values[i], e.Columns[i]).Trim() is { Length: >= 3 and <= 6 } v && v.All(char.IsAsciiDigit) && v[0] != '0')
                return MccCountries.TryGetValue(v[..3], out var iso) ? $"{iso} (MCC {v[..3]})" : $"MCC {v[..3]}";
        return "";
    }

    [GeneratedRegex(@"^(mcc|network_mcc|serving_mcc|mccmnc|mcc_mnc|network_operator_mccmnc|operator_mccmnc|network_operator_numeric)(_as_stored)?$", RegexOptions.IgnoreCase)]
    private static partial Regex MccColumnRx();

    /// <summary>ITU-T E.212 mobile country codes and their ISO country; a code missing here is shown as the MCC alone.</summary>
    public static readonly IReadOnlyDictionary<string, string> MccCountries = Mccs(
        "202 GR,204 NL,206 BE,208 FR,212 MC,213 AD,214 ES,216 HU,218 BA,219 HR,220 RS,221 XK,222 IT,225 VA,226 RO,228 CH,230 CZ,"
        + "231 SK,232 AT,234 GB,235 GB,238 DK,240 SE,242 NO,244 FI,246 LT,247 LV,248 EE,250 RU,255 UA,257 BY,259 MD,260 PL,262 DE,"
        + "266 GI,268 PT,270 LU,272 IE,274 IS,276 AL,278 MT,280 CY,282 GE,283 AM,284 BG,286 TR,288 FO,290 GL,292 SM,293 SI,294 MK,"
        + "295 LI,297 ME,302 CA,310 US,311 US,312 US,313 US,314 US,315 US,316 US,334 MX,400 AZ,401 KZ,404 IN,405 IN,410 PK,413 LK,"
        + "414 MM,415 LB,416 JO,417 SY,418 IQ,419 KW,420 SA,421 YE,422 OM,424 AE,425 IL,426 BH,427 QA,428 MN,429 NP,432 IR,434 UZ,"
        + "436 TJ,437 KG,438 TM,440 JP,441 JP,450 KR,452 VN,454 HK,455 MO,456 KH,457 LA,460 CN,461 CN,466 TW,470 BD,502 MY,505 AU,"
        + "510 ID,515 PH,520 TH,525 SG,530 NZ,602 EG,603 DZ,604 MA,605 TN,606 LY,608 SN,620 GH,621 NG,639 KE,655 ZA,716 PE,722 AR,"
        + "724 BR,730 CL,732 CO,734 VE,740 EC,748 UY");

    static Dictionary<string, string> Mccs(string list) =>
        list.Split(',').Select(x => x.Split(' ')).ToDictionary(x => x[0], x => x[1], StringComparer.Ordinal);

    static bool IsCommunication(ArtifactInfo a) =>
        a.Conversation is not null || MacroCategories.Of(a) is var m && (m == MacroCategories.Messages || m == MacroCategories.Calls);

    static IEnumerable<CoeEvent> Communications(ArtifactInfo a, List<TimelineEvent> rows, Db db, Func<TimelineEvent, bool> isAnchor, TimeZoneInfo zone)
    {
        var app = AppName(a);
        var package = (a.SourcePath ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(MediaOrigin.Package).OfType<string>().FirstOrDefault() ?? "";
        var kind = Kind(a);
        var byRow = rows.ToDictionary(e => e.RowId);
        var result = new List<CoeEvent>();
        if (a.Conversation is not null)
            foreach (var c in ConversationBuilder.Build(db.Con, db.Session, a, int.MaxValue, byRow.Keys.ToList()).Conversations)
            {
                var party = db.Party(PartyOfChat(a, c));
                string FromOf(MessageItem m) => c.Type == "Private" || m.IsSent ? ""
                    : CrossDevice.Identify(m.Sender, true, false, null, true)?.Key is { } k ? db.Party(k) : "";
                foreach (var m in c.Messages.Where(m => byRow.ContainsKey(m.RowId)))
                {
                    var e = byRow[m.RowId];
                    byRow.Remove(m.RowId);
                    if (m.IsVersion && !isAnchor(e)) continue; // the text before an edit: no event (unless anchored on), nor a row for the loop below
                    var t = TypeOf(e.Columns, e.Values);   // a call among the messages is a call
                    var country = m.IsSent ? "" : RoamingCountry(m.Text);
                    result.Add(new CoeEvent(RefOf(e), e.Epoch, CoeLane.Communications, t.IsCall ? "calls" : kind, Short(m.Text, e.SummaryIn(zone)),
                        party, c.Label, m.IsSent, m.Recovery, m.RecoveredVia, (m.Location is { } named ? named with { Cited = true } : Coord(e)), m.Media, app, isAnchor(e))
                        { Text = m.Text, From = FromOf(m), Package = package, Country = country, CountryVia = country == "" ? "" : "sms", Backup = BackupOf(e), AppHash = Cell(e, AppHashColumn), Detail = DetailOf(e, zone, m.Text), MediaKind = MediaKindOf(m.Media, t), Ephemeral = t.Ephemeral,
                          End = t.IsCall ? EndOf(e.Columns, e.Values, e.Epoch) : null });
                }
            }
        foreach (var e in byRow.Values) // calls, and rows no chat holds
        {
            var shown = PartyIn(e.Columns, e.Values);
            var party = shown == "" ? "" : CrossDevice.Identify(shown, true, false, null, true)?.Key is { } k ? db.Party(k) : $"{a.TableName}|{shown}";
            var outgoing = Outgoing(e.Columns, e.Values);
            var t = TypeOf(e.Columns, e.Values);
            var media = MediaOf(db, e);
            var (country, via) = CallCountry(e) is { Length: > 0 } iso ? (iso, "call") : NetworkCountry(e) is { Length: > 0 } net ? (net, "mcc") : ("", "");
            result.Add(new CoeEvent(RefOf(e), e.Epoch, CoeLane.Communications, t.IsCall ? "calls" : kind, Short("", e.SummaryIn(zone)),
                party, shown, outgoing == true, RecoveryKind.None, "", Coord(e), media, app, isAnchor(e))
                { Package = package, Country = country, CountryVia = via, Backup = BackupOf(e), AppHash = Cell(e, AppHashColumn), Detail = DetailOf(e, zone), DirectionUnknown = outgoing is null, MediaKind = MediaKindOf(media, t), Ephemeral = t.Ephemeral,
                  End = EndOf(e.Columns, e.Values, e.Epoch) });
        }
        return result;
    }

    /// <summary>Kind of the lanes other than Device: the macro category in lower case ("messages", "calls", "media", "location related").</summary>
    static string Kind(ArtifactInfo a) => MacroCategories.Of(a).Name.ToLowerInvariant();

    static CoeRef RefOf(TimelineEvent e) => new(e.Device, e.Artifact.TableName, e.RowId, e.Column.Sql);

    static string Short(string text, string fallback)
    {
        var t = string.IsNullOrWhiteSpace(text) ? fallback : text;
        return t.Length <= 120 ? t : t[..119] + "…";
    }

    /// <summary>The characters <see cref="DetailOf"/> keeps of a record's fields, and of one field: said to the AI with the events.</summary>
    internal const int DetailMax = 1000, FieldMax = 300;

    /// <summary>Every filled field of the record as "Header: value" joined by " · ", times in <paramref name="zone"/>: no media
    /// cell, and not the cell holding <paramref name="text"/> (the message, which the event has whole) or a long piece of it
    /// (a preview, the same text with its markup).</summary>
    // ponytail: kept in memory for every event, Hidden ones too, cut at 1,000 characters; read from the record on demand if a window ever holds millions
    static string DetailOf(TimelineEvent e, TimeZoneInfo zone, string text = "")
    {
        var sb = new StringBuilder();
        var message = text.ReplaceLineEndings(" ").Trim();
        for (var i = 0; i < e.Columns.Count && sb.Length < DetailMax; i++)
        {
            if (e.Columns[i].IsMedia) continue;
            var v = ValueFormatter.Display(e.Values[i], e.Columns[i], zone).ReplaceLineEndings(" ").Trim();
            if (v is "" or "None" || v == message || v.Length >= 20 && message.Contains(v, StringComparison.Ordinal)) continue;
            if (sb.Length > 0) sb.Append(" · ");
            sb.Append(e.Columns[i].Display).Append(": ").Append(v.Length <= FieldMax ? v : v[..(FieldMax - 1)] + "…");   // one long field leaves room for the others
        }
        return sb.Length <= DetailMax ? sb.ToString() : sb.ToString(0, DetailMax - 1) + "…";
    }

    /// <summary>The record's first valid latitude/longitude pair (one event per record; journeys keep their first point).
    /// A position in a chat or a route's point is one the record names, not where the device was: Cited, as the map reads it,
    /// so co-presence (R7) leaves it out.</summary>
    static GeoPoint? Coord(TimelineEvent e)
    {
        var pairs = GeoExtractor.GeoPairs(e.Artifact);
        var valid = pairs.Where(p => IndexOf(e.Columns, p.Lat) is var i and >= 0 && IndexOf(e.Columns, p.Lon) is var j and >= 0
                                     && GeoExtractor.Coord(e.Values[i], e.Values[j]) is not null).ToList();
        if (valid.Count == 0) return null;
        var (lat, lon) = valid[0];
        var c = GeoExtractor.Coord(e.Values[IndexOf(e.Columns, lat)], e.Values[IndexOf(e.Columns, lon)])!.Value;
        return new GeoPoint(c.Lat, c.Lon, e.Artifact.Name, e.Artifact.TableName, e.RowId, e.Timestamp, e.Summary, e.Epoch,
                            Cited: e.Artifact.Conversation is not null || GeoExtractor.IsRoute(pairs, valid));
    }

    static int IndexOf(IReadOnlyList<ColumnInfo> cols, ColumnInfo c)
    {
        for (int i = 0; i < cols.Count; i++) if (cols[i].Sql == c.Sql) return i;
        return -1;
    }

    /// <summary>The other side of a chat: its ID when it names one (JID, LID, WhatsApp group, e-mail, "+" number); a group,
    /// channel or status chat is itself, never one of its members; a private chat then takes the label the artifact gives,
    /// else the first sender of a received message. The bucket of recovered records with no chat, and that of live rows
    /// with no chat key ("(no thread)"), have none: their messages share no known other side.</summary>
    static string PartyOfChat(ArtifactInfo a, ConversationItem c)
    {
        if (c.Unassociated || c.Key == "") return "";
        if (CrossDevice.Identify(c.Key, false, false, null, false) is { } id) return id.Key;
        if (c.Type != "Private") return $"{Scope(a)}|{c.Key}";
        // not the chat ID itself (a numeric thread ID is no phone number), nor ConversationBuilder's "<first sender> (<chat ID>)"
        if (c.Label != c.Key && !c.Label.EndsWith($" ({c.Key})", StringComparison.Ordinal)
            && CrossDevice.Identify(c.Label, true, false, null, true) is { } l) return l.Key;
        return c.Messages.Where(m => !m.IsSent).Select(m => CrossDevice.Identify(m.Sender, true, false, null, true)?.Key).FirstOrDefault(k => k is not null)
            ?? $"{Scope(a)}|{c.Key}";
    }

    /// <summary>What a chat ID with no identifier is unique within: the database the artifact reads (two artifacts of one
    /// database, SMS and SMS + MMS, share its thread IDs, Task 128), else the artifact.</summary>
    static string Scope(ArtifactInfo a) => a.SourcePath is { Length: > 0 } s ? s : a.TableName;

    /// <summary>A column telling whether the row was sent or received.</summary>
    [GeneratedRegex(@"^((call|message)[ _]?)?(direction|type)$|^(folder|mailbox|(is[ _]?)?(from[ _]?me|sent|outgoing))$", RegexOptions.IgnoreCase)]
    private static partial Regex DirectionColumnRx();

    /// <summary>True when the row says it was sent (outgoing, dialed, from me), false when received (incoming, missed, inbox),
    /// null when no column says.</summary>
    public static bool? Outgoing(IReadOnlyList<ColumnInfo> cols, IReadOnlyList<object?> values)
    {
        for (int i = 0; i < cols.Count; i++)
        {
            if (cols[i].IsDateTime || !DirectionColumnRx().IsMatch(cols[i].Sql) && !DirectionColumnRx().IsMatch(cols[i].Display)) continue;
            var v = ValueFormatter.WithoutIcons(Convert.ToString(values[i], CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
            const string Flag = @"^(is[ _]?)?(from[ _]?me|sent|outgoing)$";
            var flag = Regex.IsMatch(cols[i].Sql, Flag, RegexOptions.IgnoreCase) || Regex.IsMatch(cols[i].Display, Flag, RegexOptions.IgnoreCase);
            if (flag && v is "1" or "true" or "yes") return true;
            if (flag && v is "0" or "false" or "no") return false;
            if (Regex.IsMatch(v, @"outgo|outbound|^sent|dialed|dialled|^out$")) return true;
            if (Regex.IsMatch(v, @"incom|inbound|receiv|missed|rejected|inbox|^in$")) return false;
        }
        return null;
    }

    /// <summary>What a record's type column and its flags say: a call recorded among the messages ("Call", "Video call"), the
    /// media it names ("View Once Audio" → audio), whether it is shown once or disappears (a View Once or Ephemeral column
    /// set, or a type that says so).</summary>
    public readonly record struct TypeNote(bool IsCall, string MediaKind, bool Ephemeral);

    [GeneratedRegex(@"(^|[\s_(])(end(ing|ed)?|stop(ped)?|finish(ed)?)([\s_)]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex EndColumnRx();

    /// <summary>The end the record states (Task 81): a date column named for the end after <paramref name="start"/> (End Time,
    /// time_end, ending_timestamp), else the start plus a Duration column (seconds; ms or min when the header says so;
    /// h:mm:ss; a raw "(as stored)" value or a time scale is no duration, and an unlabelled number over a day is no seconds).
    /// Null when it states none: never guessed.</summary>
    public static long? EndOf(IReadOnlyList<ColumnInfo> cols, IReadOnlyList<object?> values, long start)
    {
        for (int i = 0; i < cols.Count; i++)
            if (cols[i].IsDateTime && EndColumnRx().IsMatch(cols[i].Display) && ValueFormatter.TryEpoch(values[i], out var t)
                && t.ToUnixTimeSeconds() > start)
                return t.ToUnixTimeSeconds();
        for (int i = 0; i < cols.Count; i++)
            if (!cols[i].IsDateTime && cols[i].Display.Contains("duration", StringComparison.OrdinalIgnoreCase)
                && !RawDurationRx().IsMatch(cols[i].Display) && Seconds(values[i], cols[i].Display) is > 0 and var s)
                return start + s;
        return null;
    }

    [GeneratedRegex(@"as stored|time ?scale", RegexOptions.IgnoreCase)]
    private static partial Regex RawDurationRx();

    static long? Seconds(object? value, string header)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
        {
            if (Regex.IsMatch(header, @"\bms\b|milli", RegexOptions.IgnoreCase)) n /= 1000;
            else if (Regex.IsMatch(header, @"\bmin", RegexOptions.IgnoreCase)) n *= 60;
            // shortcut: an unlabelled number is read as seconds (the LEAPP convention); over a day its unit is surely another, so no end
            else if (n > 86_400 && !Regex.IsMatch(header, @"\b(s|secs?|seconds?)\b", RegexOptions.IgnoreCase)) return null;
            return (long)Math.Round(n, MidpointRounding.AwayFromZero);
        }
        return TimeSpan.TryParseExact(text, [@"h\:mm\:ss", @"hh\:mm\:ss", @"m\:ss", @"mm\:ss"], CultureInfo.InvariantCulture, out var ts)
            ? (long)ts.TotalSeconds : null;
    }

    [GeneratedRegex(@"^((message|media|call|item|content)[ _]?)?(type|kind)$", RegexOptions.IgnoreCase)]
    private static partial Regex TypeColumnRx();
    [GeneratedRegex(@"view[ _-]?once|ephemeral|disappear|self[ _-]?destruct", RegexOptions.IgnoreCase)]
    private static partial Regex EphemeralRx();

    public static TypeNote TypeOf(IReadOnlyList<ColumnInfo> cols, IReadOnlyList<object?> values)
    {
        bool call = false, ephemeral = false;
        var media = "";
        for (int i = 0; i < cols.Count; i++)
        {
            if (cols[i].IsDateTime || cols[i].IsMedia) continue;
            var v = ValueFormatter.WithoutIcons(Convert.ToString(values[i], CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
            if (v is "" or "0" or "false" or "no" or "none" or "null") continue;
            if (EphemeralRx().IsMatch(cols[i].Sql) || EphemeralRx().IsMatch(cols[i].Display)) ephemeral = true; // a View Once column set
            if (!TypeColumnRx().IsMatch(cols[i].Sql) && !TypeColumnRx().IsMatch(cols[i].Display)) continue;
            if (EphemeralRx().IsMatch(v)) ephemeral = true;
            if (Regex.IsMatch(v, @"\bcalls?\b")) call = true;
            else if (media == "") media = Regex.IsMatch(v, @"audio|voice|ptt|sound") ? "audio" : Regex.IsMatch(v, @"video|gif") ? "video"
                : Regex.IsMatch(v, @"image|photo|picture|sticker") ? "image" : Regex.IsMatch(v, @"document|file|attachment") ? "file" : "";
        }
        return new(call, call ? "" : media, ephemeral);
    }

    /// <summary>The media kind of an event: its copy's, else the one its type names; "file" for a copy of no known kind.</summary>
    static string MediaKindOf(IReadOnlyList<MediaRef> media, TypeNote t) =>
        media.FirstOrDefault()?.Kind is { } k && k != "file" ? k : t.MediaKind != "" ? t.MediaKind : media.Count > 0 ? "file" : "";

    /// <summary>The first value of a column named, as a whole, for the other side ("Phone Account Address", "From Me",
    /// "Total Duration" are not), trimmed; blanks, BLOBs, true/false and numbers of fewer than 5 digits, signed or not (row ids
    /// as in CrossDevice.Identify, Android's -1/-2/-3 for unknown, private and payphone callers), are skipped. A From column is
    /// the owner on a sent row and a To column on a received one, so they are skipped there; with both filled and no column
    /// telling the direction there is no party (either could be the owner).</summary>
    public static string PartyIn(IReadOnlyList<ColumnInfo> cols, IReadOnlyList<object?> values)
    {
        static bool Named(ColumnInfo c, string n) => c.Sql.Equals(n, StringComparison.OrdinalIgnoreCase) || c.Display.Equals(n, StringComparison.OrdinalIgnoreCase);
        string? Value(int i) =>
            (PartyColumnRx().IsMatch(cols[i].Sql) || PartyColumnRx().IsMatch(cols[i].Display)) && values[i] is not byte[]
            && Convert.ToString(values[i], CultureInfo.InvariantCulture)?.Trim() is { Length: > 0 } v
            && !bool.TryParse(v, out _) && v is not ("None" or "null" or "NULL") && v.TrimStart('-') is var d && !(d.Length < 5 && d.All(char.IsAsciiDigit)) ? v : null;
        var found = Enumerable.Range(0, cols.Count).Select(i => (C: cols[i], V: Value(i))).Where(x => x.V is not null).ToList();
        var outgoing = Outgoing(cols, values);
        if (outgoing is null && found.Any(x => Named(x.C, "from")) && found.Any(x => Named(x.C, "to"))) return "";
        return found.FirstOrDefault(x => !(outgoing == true && Named(x.C, "from")) && !(outgoing == false && Named(x.C, "to"))).V ?? "";
    }

    /// <summary>The media files a record names by a path in its cells: a full path, or a relative one under a shared-storage
    /// root in another cell (Files by Google: Root Path, Root Relative Path). A URL, a bare file name or a database is not one.</summary>
    public static IReadOnlyList<string> FilePaths(IReadOnlyList<string> cells)
    {
        var texts = cells.Select(t => t.Trim()).Where(t => t != "" && !t.Contains("://", StringComparison.Ordinal)).ToList();
        var roots = texts.Where(t => CoeLinker.SharedPath(t.TrimEnd('/', '\\') + "/") is { } s && s.IndexOf('/') == s.Length - 1).ToList();
        return [.. texts.Where(t => ExtractionFiles.MediaExtensions.Contains(Path.GetExtension(t)) && (t.Contains('/') || t.Contains('\\')))
            .SelectMany(t => t.StartsWith('/') || CoeLinker.SharedPath(t) is not null || roots.Count == 0 ? new[] { t } : roots.Select(r => r.TrimEnd('/', '\\') + "/" + t))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The files a record that has no media column names by their path: no copy is in the report, so each is its path,
    /// which R5 and the file of an anchor match on the phone's shared storage.</summary>
    static IReadOnlyList<MediaRef> PathMedia(TimelineEvent e) =>
        [.. FilePaths([.. e.Values.OfType<string>()]).Select(p => new MediaRef(CoeLinker.PathRef + (CoeLinker.SharedPath(p) ?? p), Path.GetFileName(p.Replace('\\', '/')),
            null, p, null, null, "", e.Artifact.Name))];

    static IReadOnlyList<MediaRef> MediaOf(Db db, TimelineEvent e)
    {
        var list = new List<MediaRef>();
        for (int i = 0; i < e.Columns.Count; i++)
            if (e.Columns[i].IsMedia && e.Values[i] is { } v) list.AddRange(db.Media.Resolve(db.Con, v));
        return list;
    }
}
