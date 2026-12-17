using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Coe;

/// <summary>The records of a COE anchored on an element (Term: a number, an account, a text) or on a file (File): found with
/// the record search LEXIS already has, on every device, in every artifact; on a place (Place): the positions LEXIS already
/// reads, within a radius; on an app (App): the app's records as Data by application has them. No index of its own.</summary>
public static partial class CoeAnchorMatch
{
    /// <summary>The anchors whose records are the anchors of the COE, each with its own window: an element, a file, a place, an app.</summary>
    public static bool IsElement(CoeAnchorKind k) => k is CoeAnchorKind.Term or CoeAnchorKind.File or CoeAnchorKind.Place or CoeAnchorKind.App or CoeAnchorKind.Subject;

    /// <summary>Whether the records found name the anchors (elements, subjects and files) or match them (a place, an app,
    /// several anchors together): the verb the texts use.</summary>
    public static bool Named(IEnumerable<CoeAnchor> anchors) => anchors.All(a => a.Kind is CoeAnchorKind.Term or CoeAnchorKind.File or CoeAnchorKind.Subject);

    /// <summary>The anchor of a COE on a person: the identifiers the examiner gives (numbers, accounts, e-mail addresses),
    /// separated by commas or semicolons; the records that name any of them on every device are its records.</summary>
    /// <exception cref="ArgumentException">No identifier, or one shorter than <see cref="MinLength"/>.</exception>
    public static CoeAnchor OfSubject(string typed)
    {
        var ids = typed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0 || ids.Any(i => i.Length < MinLength))
            throw new ArgumentException(Loc.T("Write the subject's identifiers after subject:, at least 3 characters each, separated by commas: numbers, accounts, e-mail addresses."));
        return new CoeAnchor(CoeAnchorKind.Subject, ids, string.Join(", ", ids), "user");
    }

    /// <summary>What a Subject anchor searches: each identifier as a value taken from a cell (<see cref="ElementQuery"/>), any of them.</summary>
    public static string SubjectQuery(CoeAnchor a) => string.Join(" | ", a.Keys.Select(k => ElementQuery(k, literal: true)));

    /// <summary>The dated records naming the element a COE takes as anchors (the earliest), and the undated ones it lists.</summary>
    public const int DatedCap = 2000, UndatedCap = 500;
    /// <summary>The fewest characters of an element: a shorter text is in every other record.</summary>
    public const int MinLength = 3;

    /// <summary>The phone numbers and e-mail addresses a record names, as written in its cells (a phone number is searched by
    /// its last nine digits too, <see cref="ElementQuery"/>, another country's number ending alike left out by <see cref="Rows"/>): the identifiers of a Subject anchor for a record with no time,
    /// such as a contact. At most <paramref name="max"/>, in column order; empty when it names none.</summary>
    public static IReadOnlyList<string> IdentifiersOf(CaseSession s, string table, long rowId, int max = 12)
    {
        var a = s.Manifest.Artifacts.FirstOrDefault(x => x.TableName == table) ?? throw new InvalidDataException(Loc.T("Table {0} is not in the report.", table));
        using var con = s.OpenDb();
        var cols = ArtifactQuery.ExistingColumns(con, a).ToList();
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", cols.Select(c => ArtifactQuery.Q(c.Sql)))} FROM {ArtifactQuery.Q(table)} WHERE rowid = $r";
        cmd.Parameters.AddWithValue("$r", rowId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException(Loc.T("Row {0} of {1} not found.", rowId, table));
        var found = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < cols.Count && found.Count < max; i++)
        {
            if (r.IsDBNull(i) || r.GetValue(i) is byte[]) continue;
            var phoneColumn = PhoneColumn().IsMatch(cols[i].Display);
            // a cell may list several (numbers of a contact separated by commas or semicolons)
            foreach (var v in ValueFormatter.Format(r.GetValue(i), cols[i]).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (v.Length >= MinLength && !v.Contains('"') && CrossDevice.Identify(v, phoneColumn, false, null, phoneColumn) is { Kind: "phone" or "e-mail" } id
                    && keys.Add(id.Key) && found.Count < max) found.Add(v);
        }
        return found;
    }

    [GeneratedRegex(@"phone|number|tel|mobile|cell|numero|nummer", RegexOptions.IgnoreCase)] private static partial Regex PhoneColumn();
    /// <summary>What a new COE on an element or a file reads before and after each of its times, in seconds: the records that
    /// name it are the story, the window is their context (the header's Before/After change it).</summary>
    public const long HalfWindow = 300;
    // ponytail: a file's search holds at most these names and, per device, these references (one LIKE per column each);
    // a temp table joined to the cells if a file ever has more copies than that
    const int NamesCap = 20, RefsCap = 40;

    /// <summary>What is searched for an element as the examiner typed it. A text with search operators (a quote, a | b,
    /// /regex/, a word starting with -) is the search itself; a phone number is searched as typed and by its last nine
    /// digits, the form a prefix does not change (a row where they are only inside another country's number is left out
    /// by <see cref="Rows"/>); anything else is one phrase. <paramref name="literal"/>: a value taken
    /// from a cell, never read as operators (-12.5 is a number, not an exclusion); a phrase cannot hold a quote, so one
    /// with a quote is searched by its longest piece without.</summary>
    public static string ElementQuery(string typed, bool literal = false)
    {
        var t = typed.Trim();
        if (literal) t = t.Split('"').MaxBy(p => p.Length)!.Trim();
        else if (t.Contains('"') || t.Contains(" | ", StringComparison.Ordinal) || t.Length > 2 && t[0] == '/' && t[^1] == '/'
            || t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(w => w.Length > 1 && w[0] == '-')) return t;
        var phrase = new SearchAtom(t, false).ToString();
        // a number recorded with spaces, dashes or dots is found by its digits too (SearchAtom.Digits); the tail finds it
        // with or without its country code
        return !DateShaped(t) && CrossDevice.PhoneDigits(t, national: true) is { } d && (d.Length > 9 ? d[^9..] : d) is var tail && tail != t
            ? $"\"{t}\" | {tail}" : phrase;
    }

    /// <summary>A date is phone-shaped too (2026-06-21): its digits alone would name every file stamped with that day.</summary>
    static bool DateShaped(string t) => Regex.IsMatch(t, @"^(\d{4}[-/.]\d{1,2}[-/.]\d{1,2}|\d{1,2}[-/.]\d{1,2}[-/.]\d{4})$");

    /// <summary>A period (Unix seconds, both included): alone it is the COE's span, with elements it keeps their records dated in it.</summary>
    public static CoeAnchor OfPeriod(long from, long to, string shown) =>
        new(CoeAnchorKind.Period, [from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture)], shown, "user");

    /// <summary>The anchor of a COE on an element typed by the examiner, or taken from a cell (<paramref name="literal"/>).</summary>
    /// <exception cref="ArgumentException">Nothing narrows the search: no condition whose terms all have
    /// <see cref="MinLength"/> characters (a | b with a short b is in every other record; exclusions only search nothing).</exception>
    public static CoeAnchor OfElement(string typed, bool literal = false)
    {
        var (t, query) = (typed.Trim(), ElementQuery(typed, literal));
        if (!SearchQuery.Parse(query).Clauses.Any(c => !c.Not && c.AnyOf.All(x => x.Text.Trim().Length >= MinLength)))
            throw new ArgumentException(Loc.T("Write the element to follow, at least 3 characters: a file name, a number, an account or a text."));
        return new CoeAnchor(CoeAnchorKind.Term, [query], t, "user");
    }

    /// <summary>The radius of a place when none is given, and the widest one, in metres.</summary>
    public const double PlaceMeters = 100, PlaceMetersMax = 50_000;

    /// <summary>The anchor of a COE on a place: the records with a position within <paramref name="meters"/> of the point.</summary>
    /// <exception cref="ArgumentException">Not a point on Earth, or a radius outside 1..<see cref="PlaceMetersMax"/>.</exception>
    public static CoeAnchor OfPlace(double lat, double lon, double meters = PlaceMeters)
    {
        if (GeoExtractor.Coord(lat, lon) is null || !(meters >= 1 && meters <= PlaceMetersMax))
            throw new ArgumentException(Loc.T("Write a place as latitude, longitude and, if needed, a radius in metres up to 50000: 45.464, 9.19, 200."));
        static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        return new CoeAnchor(CoeAnchorKind.Place, [N(lat), N(lon), N(meters)],
            string.Create(CultureInfo.InvariantCulture, $"{lat:0.#####}, {lon:0.#####} ±{meters:0} m"), "user");
    }

    /// <summary>The point and the radius in metres of a Place anchor.</summary>
    public static (double Lat, double Lon, double Meters) PlaceOf(CoeAnchor a)
    {
        static double N(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        return (N(a.Keys[0]), N(a.Keys[1]), N(a.Keys[2]));
    }

    // ponytail: a word in the id of more apps than these (google, android) is not an app: the package is asked for
    const int LooseApps = 12;

    /// <summary>The anchor of a COE on an app, by its name or its package (bundle id): on every device the apps the text
    /// names (<see cref="AppCatalog.Names"/>), else those with it as a word of their name or a part of their id. With no app
    /// found the name alone is followed (the artifacts that are the app's by name).</summary>
    /// <exception cref="ArgumentException">Shorter than <see cref="MinLength"/>, or a word too many apps hold.</exception>
    public static CoeAnchor OfApp(IReadOnlyList<CaseSession> sessions, string typed, CancellationToken ct = default)
    {
        var name = typed.Trim();
        if (name.Length < MinLength)
            throw new ArgumentException(Loc.T("Write the app to follow, at least 3 characters: its name or its package (app:WhatsApp, app:com.whatsapp)."));
        var (exact, loose) = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var s in sessions)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var app in AppCatalog.Of(s).Apps)
                if (AppCatalog.Names(app, name)) exact.Add(app.Id);
                else if (Whole(app.Name, name) || app.Id.Split('.').Contains(name, StringComparer.OrdinalIgnoreCase)) loose.Add(app.Id);
        }
        var ids = exact.Count > 0 ? exact : loose;
        if (ids.Count > LooseApps)
            throw new ArgumentException(Loc.T("{0} is in the name of {1} apps: write the package of the one to follow.", name, ids.Count));
        return new CoeAnchor(CoeAnchorKind.App, ["n:" + name, .. ids.Order(StringComparer.OrdinalIgnoreCase).Select(p => "p:" + p)], name, "user");
    }

    /// <summary>The anchor of what the examiner typed in the element field: "app:" and a name or a package is an app; a
    /// latitude and a longitude with decimals (and a radius in metres after them) are a place; anything else an element
    /// (the same pair in quotes is a text to search).</summary>
    public static CoeAnchor OfTyped(IReadOnlyList<CaseSession> sessions, string typed, CancellationToken ct = default)
    {
        var t = typed.Trim();
        if (t.StartsWith("app:", StringComparison.OrdinalIgnoreCase)) return OfApp(sessions, t[4..], ct);
        if (t.StartsWith("subject:", StringComparison.OrdinalIgnoreCase)) return OfSubject(t[8..]);
        if (Regex.Match(t, @"^(-?\d{1,3}\.\d+)\s*[,;]\s*(-?\d{1,3}\.\d+)(?:\s*[,; ]\s*(\d{1,5})\s*m?)?$") is not { Success: true } m) return OfElement(t);
        static double N(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        return OfPlace(N(m.Groups[1]), N(m.Groups[2]), m.Groups[3].Success ? N(m.Groups[3]) : PlaceMeters);
    }

    /// <summary>Task 112, step 5: "subject: a, b; subject: c" is two subjects (two persons), followed together: the records
    /// that name either; anything else is the one anchor of <see cref="OfTyped"/>.</summary>
    public static IReadOnlyList<CoeAnchor> OfTypedAll(IReadOnlyList<CaseSession> sessions, string typed, CancellationToken ct = default)
    {
        var people = Regex.Split(typed.Trim(), @";\s*(?=subject:)", RegexOptions.IgnoreCase);
        return people.Length > 1 && people.All(p => p.StartsWith("subject:", StringComparison.OrdinalIgnoreCase))
            ? [.. people.Select(p => OfSubject(p[8..]))]
            : [OfTyped(sessions, typed, ct)];
    }

    /// <summary>One file of a report, whatever artifact refers to it (each has its own reference), as the gallery groups them.</summary>
    static string FileOf(MediaRef m) => m.ExtractionPath ?? m.RefId;

    /// <summary>The anchor of a COE on a file: its name on the device, the names of the files with the same content on every
    /// device (a copy under another name, the file as another phone holds it), and each device's references to all of them.</summary>
    public static CoeAnchor OfFile(IReadOnlyList<CaseSession> sessions, int device, MediaRef file, CancellationToken ct = default)
    {
        var (names, refs) = (new List<string>(), new List<string>());
        void Add(int d, MediaRef m)
        {
            // a name of one or two characters is in every other record
            if (m.FileName is { Length: >= MinLength } n && names.Count < NamesCap && !names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
            var (prefix, key) = ($"r:{d}:", $"r:{d}:{m.RefId}");
            if (m.RefId != "" && !refs.Contains(key) && refs.Count(r => r.StartsWith(prefix, StringComparison.Ordinal)) < RefsCap) refs.Add(key);
        }
        static long SizeOf(MediaRef m) { try { return m.Size; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } }
        Add(device, file);
        var size = SizeOf(file); // 0 when the file is not in the case: then only its name and its references are followed
        for (var d = 0; d < sessions.Count; d++)
        {
            ct.ThrowIfCancellationRequested();
            using var con = sessions[d].OpenDb();
            var all = new MediaResolver(sessions[d]).All(con, int.MaxValue);
            var dev = d;
            bool Picked(MediaRef m) => dev == device && FileOf(m) == FileOf(file);
            foreach (var m in all.Where(Picked)) Add(d, m);
            if (size <= 0) continue;
            // ponytail: every media file of each device is sized once per COE on a file, then only those of that size are
            // hashed; a size index kept with the session if a case with millions of media makes creating one slow
            var others = all.Where(m => !Picked(m)).GroupBy(FileOf).Select(g => g.First()).Where(m => SizeOf(m) == size).ToList();
            if (others.Count == 0) continue;
            var same = MediaUses.SameContent([file, .. others], SizeOf, m => m.OpenRead(), ct).FirstOrDefault(g => g.Any(m => ReferenceEquals(m, file)));
            if (same is null) continue;
            var copies = same.Where(m => !ReferenceEquals(m, file)).Select(FileOf).ToHashSet(StringComparer.Ordinal);
            foreach (var m in all.Where(m => !Picked(m) && copies.Contains(FileOf(m)))) Add(d, m);
        }
        return new CoeAnchor(CoeAnchorKind.File, [.. names.Select(n => "n:" + n), .. refs], file.FileName, "user");
    }

    /// <summary>The names a File anchor searches.</summary>
    public static IReadOnlyList<string> NamesOf(CoeAnchor a) => [.. a.Keys.Where(k => k.StartsWith("n:", StringComparison.Ordinal)).Select(k => k[2..])];

    // per session: the last searches (signature → table → row ids). A reload of the COE (a window, an exclusion, a type
    // changed) reads them again without searching every artifact; the report does not change while it is open.
    static readonly ConditionalWeakTable<CaseSession, Dictionary<string, IReadOnlyDictionary<string, HashSet<long>>>> Cache = new();
    const int Kept = 4;

    /// <summary>The records of device <paramref name="device"/> that name the anchor's element, as table → row ids, in every
    /// artifact and every column, whatever the search settings of the interface. A Term: the rows its search matches. A File:
    /// the rows holding one of its names not inside a longer name (1.jpg is not in 11.jpg), or one of the device's references
    /// to it in a media cell. A Place: the rows with a position within its radius. An App: <see cref="RowsOfApp"/>.</summary>
    public static IReadOnlyDictionary<string, HashSet<long>> Rows(CaseSession s, CoeAnchor anchor, int device, CancellationToken ct = default)
    {
        string query = "", signature;
        var searched = anchor.Kind is CoeAnchorKind.Term or CoeAnchorKind.File or CoeAnchorKind.Subject;
        Func<IReadOnlyList<ColumnInfo>, object?[], bool>? keep = null;
        if (anchor.Kind is CoeAnchorKind.Place or CoeAnchorKind.App) signature = anchor.Kind + "\n" + string.Join("\n", anchor.Keys);
        else if (anchor.Kind == CoeAnchorKind.Term) (query, signature) = (anchor.Keys[0], "T\n" + anchor.Keys[0]);
        else if (anchor.Kind == CoeAnchorKind.Subject) (query, signature) = (SubjectQuery(anchor), "T\n" + SubjectQuery(anchor)); // the same rows as that search
        else if (anchor.Kind == CoeAnchorKind.File)
        {
            var names = NamesOf(anchor);
            var prefix = string.Create(CultureInfo.InvariantCulture, $"r:{device}:");
            var refs = anchor.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Select(k => k[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
            // a phrase cannot hold a quote: its longest piece is searched, the whole name is checked on the row
            query = string.Join(" | ", names.Concat(refs).Select(t => t.Split('"').MaxBy(p => p.Length)!.Trim()).Where(t => t != "")
                .Select(t => new SearchAtom(t, false).ToString()));
            signature = "F\n" + string.Join("\n", names) + "\n\n" + string.Join("\n", refs.Order(StringComparer.Ordinal));
            keep = (cols, values) => NamesFile(cols, values, names, refs);
        }
        else throw new NotSupportedException(Loc.T("Anchor {0} is not supported yet.", anchor.Kind));
        if (keep is null && anchor.Kind is CoeAnchorKind.Term or CoeAnchorKind.Subject && OtherCountries(query) is { } own) (keep, signature) = (own, "P" + signature);
        if (searched && SearchQuery.Parse(query).Terms.Count == 0) return new Dictionary<string, HashSet<long>>();
        var cache = Cache.GetOrCreateValue(s);
        lock (cache) if (cache.TryGetValue(signature, out var hit)) return hit;
        var found = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        using var con = s.OpenDb();
        if (anchor.Kind == CoeAnchorKind.Place) RowsOfPlace(s, con, anchor, found, ct);
        else if (anchor.Kind == CoeAnchorKind.App) RowsOfApp(s, con, anchor, found, ct);
        else foreach (var a in s.Manifest.Artifacts)
        {
            ct.ThrowIfCancellationRequested();
            if (found.ContainsKey(a.TableName)) continue;
            try
            {
                HashSet<long> ids;
                if (keep is null) ids = ArtifactQuery.MatchingRowIds(con, a, query);
                else
                {
                    var cols = ArtifactQuery.ExistingColumns(con, a);
                    ids = [.. ArtifactQuery.All(con, a, query).Where(r => keep(cols, r.Values)).Select(r => r.RowId)];
                }
                if (ids.Count > 0) found[a.TableName] = ids;
            }
            catch (SqliteException) { } // a table missing from a partial case: nothing to search there
        }
        lock (cache)
        {
            if (cache.Count >= Kept) cache.Clear();
            cache[signature] = found;
        }
        return found;
    }

    // a number typed with its country code is searched by its last nine digits too (ElementQuery), which another country's
    // number may end with: a row holding them only inside an international number with other digits does not name it.
    // ponytail: a cell of free text keeps the row (a number inside a message is not parsed out); a number finder if it misleads
    static Func<IReadOnlyList<ColumnInfo>, object?[], bool>? OtherCountries(string query)
    {
        var typed = query.Split(" | ").Select(p => CrossDevice.PhoneDigits(p.Trim().Trim('"'), national: false)).OfType<string>().Distinct().ToList();
        if (typed.Count == 0) return null;
        return (cols, values) => typed.Any(d => Names(d, cols, values));
        static bool Names(string d, IReadOnlyList<ColumnInfo> cols, object?[] values)
        {
            var tail = d.Length > 9 ? d[^9..] : d;
            for (var i = 0; i < cols.Count; i++)
            {
                if (cols[i].IsMedia || values[i] is null or byte[]) continue;
                foreach (var v in ValueFormatter.Format(values[i], cols[i]).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!string.Concat(v.Where(char.IsAsciiDigit)).Contains(tail, StringComparison.Ordinal)) continue;
                    if (CrossDevice.Identify(v, true, false, null, true) is { Kind: "phone" } id
                        && id.Key.StartsWith("tel:+", StringComparison.Ordinal) && id.Key != "tel:+" + d) continue; // another country's number
                    return true;
                }
            }
            return false;
        }
    }

    static void Union(Dictionary<string, HashSet<long>> found, string table, IEnumerable<long> ids)
    {
        foreach (var id in ids) (found.TryGetValue(table, out var set) ? set : found[table] = []).Add(id);
    }

    /// <summary>The records with a position within the place's radius, in every artifact with coordinates.</summary>
    static void RowsOfPlace(CaseSession s, SqliteConnection con, CoeAnchor anchor, Dictionary<string, HashSet<long>> found, CancellationToken ct)
    {
        var (lat, lon, meters) = PlaceOf(anchor);
        // ponytail: every position of each artifact with coordinates is read (GeoExtractor's cap of rows per artifact) and
        // measured; a bounding box in the query if a COE on a place is ever slow. A position LEXIS reads only from a
        // file's EXIF is not a record's: not found here
        foreach (var a in GeoExtractor.GeoArtifacts(s.Manifest))
        {
            ct.ThrowIfCancellationRequested();
            Union(found, a.TableName, GeoExtractor.Extract(con, a).Where(p => CrossDevice.Meters(lat, lon, p.Lat, p.Lon) <= meters).Select(p => p.RowId));
        }
    }

    /// <summary>The records of an app: those of its own artifacts (its part of a table several apps share), those another
    /// artifact gives it by a package or bundle column (notifications, usage, installation), and every record of the
    /// artifacts no app owns that are the app's by name (<see cref="CrossDevice.AppOf"/>) or by a part of its package.</summary>
    static void RowsOfApp(CaseSession s, SqliteConnection con, CoeAnchor anchor, Dictionary<string, HashSet<long>> found, CancellationToken ct)
    {
        var name = anchor.Keys[0][2..];
        var ids = anchor.Keys.Skip(1).Select(k => k[2..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cat = AppCatalog.Of(s);
        var apps = cat.Apps.Where(a => ids.Contains(a.Id)).ToList();
        void Take(ArtifactInfo a, ColumnFilter? filter)
        {
            ct.ThrowIfCancellationRequested();
            try { Union(found, a.TableName, ArtifactQuery.RowIds(con, a, filter)); }
            catch (SqliteException) { } // a table missing from a partial case: nothing there
        }
        foreach (var app in apps)
        {
            foreach (var a in app.Own)
                if (cat.Part(app, a) is var (filter, count) && (filter is null || count > 0)) Take(a, filter);
            foreach (var r in app.Rows) Take(r.Artifact, r.Filter);
        }
        var owned = cat.Apps.SelectMany(a => a.Own).Select(a => a.TableName).ToHashSet(StringComparer.Ordinal);
        foreach (var a in s.Manifest.Artifacts.Where(a => !owned.Contains(a.TableName)))
            if (CrossDevice.AppOf(a) is { } of && (of.Equals(name, StringComparison.OrdinalIgnoreCase) || apps.Any(app => AppCatalog.Names(app, of))
                || ids.Any(id => id.Split('.').Contains(of, StringComparer.OrdinalIgnoreCase))))
                Take(a, null);
    }

    static bool NamesFile(IReadOnlyList<ColumnInfo> cols, object?[] values, IReadOnlyList<string> names, HashSet<string> refs)
    {
        for (var i = 0; i < cols.Count; i++)
        {
            if (cols[i].IsMedia)
            {
                if (MediaResolver.RefIds(values[i]).Any(refs.Contains)) return true;
                continue;
            }
            var text = values[i] switch
            {
                null => null,
                byte[] b => Encoding.Latin1.GetString(b),
                var v => Convert.ToString(v, CultureInfo.InvariantCulture),
            };
            if (text is not null && names.Any(n => Whole(text, n))) return true;
        }
        return false;
    }

    /// <summary><paramref name="name"/> is in <paramref name="text"/> with no letter or digit right before or after it, any case:
    /// in a path, a URI, a sentence or a list, and after a prefix such as ".trashed-…-", not inside a longer name.</summary>
    public static bool Whole(string text, string name)
    {
        if (name == "") return false;
        for (var at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0 && at < text.Length;
             at = at + 1 < text.Length ? text.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            var end = at + name.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end >= text.Length || !char.IsLetterOrDigit(text[end]))) return true;
        }
        return false;
    }
}
