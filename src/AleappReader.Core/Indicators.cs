using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>One indicator of a STIX2 file: its type as the pattern names it (domain-name:value, process:name, app:id, ...).</summary>
public sealed record Indicator(string Type, string Value, string Collection, string File);

/// <summary>A match in an artifact cell, or (Artifact null) in the extraction's own file list.</summary>
public sealed record IocHit(ArtifactInfo? Artifact, long RowId, string Column, string Cell, Indicator Indicator)
{
    /// <summary>A hit read from the history (<see cref="IndicatorStore"/>) of a run made on an earlier report of the case:
    /// the table it was found in. Its record number is that report's, so it opens no record of the report open now.</summary>
    public string? MissingTable { get; init; }

    /// <summary>The analysis that found it, as the Indicators view names it: the results of all of them are listed together.</summary>
    public string Function { get; init; } = "";

    public string Where => Artifact?.Name ?? (MissingTable is { } t ? Loc.T("{0} (earlier report)", t) : Loc.T("Extraction file list"));
}

/// <summary>
/// Indicators of compromise from STIX2 files (the format of the MVT indicator feeds), matched against every text cell of a
/// case. Clean-room: the pattern keys and matching rules follow MVT's published behaviour, no MVT code is used.
/// Domains (and IPv4) match any host-like token of a cell, or a parent domain of it; URLs match when their host does and
/// the cell contains the URL; every other type (process and file names, file paths, app ids, emails, hashes, properties,
/// profile ids) matches only a whole cell, its last path component, or for file paths a cell holding the path as whole segments.
/// </summary>
public sealed partial class IndicatorSet
{
    readonly Dictionary<string, List<Indicator>> _domains = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Indicator>> _urls = new(StringComparer.OrdinalIgnoreCase); // keyed by host
    readonly Dictionary<string, List<Indicator>> _exact = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<(Indicator, string[])>> _pathsByLeaf = new(StringComparer.OrdinalIgnoreCase);
    bool _appIds, _emails; // whether _exact holds app ids, e-mail addresses: only then are a cell's hosts, addresses read for them

    public int Count { get; private set; }
    public IReadOnlyList<string> Files { get; private set; } = [];

    /// <summary>STIX2 indicators whose pattern gave no term: only key = 'value' comparisons are read, so a pattern made
    /// of IN, LIKE or MATCHES alone is not checked. Counted so the examiner knows part of a feed was left out.</summary>
    public int Skipped { get; private set; }

    /// <summary>True when the set holds file hashes: only then are the extraction's media files hashed.</summary>
    public bool HasHashes => _exact.Values.Any(l => l.Any(i => i.Type.StartsWith("file:hashes.", StringComparison.Ordinal)));

    [GeneratedRegex(@"([a-z0-9-]+:[a-z0-9_.'\- ]+?)\s*=\s*'((?:[^'\\]|\\.)*)'", RegexOptions.IgnoreCase)]
    private static partial Regex PatternTerm();

    [GeneratedRegex(@"(?<![\w.@-])(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9][a-z0-9-]{0,62}(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex HostToken();

    /// <summary>An app id with an underscore in it (Android package names may have them), which no host name has.</summary>
    [GeneratedRegex(@"(?<![\w.@-])[a-z][a-z0-9_-]*(?:\.[a-z0-9_-]+)+(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex AppIdToken();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex EmailToken();

    /// <summary>A set from indicators already in hand (the built-in lists).</summary>
    public static IndicatorSet From(IEnumerable<Indicator> indicators)
    {
        var set = new IndicatorSet();
        foreach (var i in indicators) set.Add(i);
        return set;
    }

    [GeneratedRegex(@"(?<![0-9a-f])(?:[0-9a-f]{64}|[0-9a-f]{40}|[0-9a-f]{32})(?![0-9a-f])", RegexOptions.IgnoreCase)]
    private static partial Regex HexHash();

    /// <summary>
    /// STIX2 bundles (.stix2, .json), or hash sets: any other file is read as text and every MD5, SHA-1 or SHA-256 in it
    /// becomes a hash indicator (one per line as md5sum writes them, or several per line as in NSRL-style CSV).
    /// </summary>
    public static IndicatorSet Load(IEnumerable<string> files)
    {
        var set = new IndicatorSet();
        var loaded = new List<string>();
        foreach (var file in files)
        {
            if (Path.GetExtension(file).ToLowerInvariant() is not (".json" or ".stix2"))
            {
                foreach (var line in File.ReadLines(file))
                    foreach (Match m in HexHash().Matches(line))
                        set.Add(new Indicator(m.Length switch { 32 => "file:hashes.md5", 40 => "file:hashes.sha1", _ => "file:hashes.sha256" },
                                              m.Value, Path.GetFileNameWithoutExtension(file), file));
                loaded.Add(file);
                continue;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{Path.GetFileName(file)} is not a STIX2 bundle (no objects).");
            // An indicator's collection is the malware a relationship object links it to (a feed of many families, such
            // as a stalkerware list, names each one that way); without one, the bundle's malware when it has a single
            // one, else the file's name.
            var malware = objects.EnumerateArray().Where(o => Str(o, "type") == "malware" && Str(o, "name") != "").ToList();
            var names = new Dictionary<string, string>();
            foreach (var o in malware)
                if (Str(o, "id") is { Length: > 0 } id) names.TryAdd(id, Str(o, "name"));
            var linked = new Dictionary<string, string>();
            foreach (var o in objects.EnumerateArray().Where(o => Str(o, "type") == "relationship"))
                if (names.TryGetValue(Str(o, "target_ref"), out var n)) linked.TryAdd(Str(o, "source_ref"), n);
                else if (names.TryGetValue(Str(o, "source_ref"), out n)) linked.TryAdd(Str(o, "target_ref"), n);
            var fallback = malware.Count == 1 ? Str(malware[0], "name") : Path.GetFileNameWithoutExtension(file);
            foreach (var o in objects.EnumerateArray().Where(o => Str(o, "type") == "indicator"))
            {
                var terms = PatternTerm().Matches(Str(o, "pattern"));
                if (terms.Count == 0) set.Skipped++;
                var collection = linked.TryGetValue(Str(o, "id"), out var family) ? family : fallback;
                foreach (Match m in terms)
                    set.Add(new Indicator(Key(m.Groups[1].Value), m.Groups[2].Value.Replace("\\'", "'").Trim(), collection, file));
            }
            loaded.Add(file);
        }
        set.Files = loaded;
        return set;
    }

    static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>file:hashes.'SHA-256' and file:hashes.sha256 are one key.</summary>
    static string Key(string key)
    {
        key = key.Trim().ToLowerInvariant().Replace("'", "");
        var dot = key.IndexOf('.');
        return dot < 0 ? key : key[..dot] + key[dot..].Replace("-", "");
    }

    void Add(Indicator i)
    {
        if (i.Value == "") return;
        Count++;
        switch (i.Type)
        {
            case "domain-name:value" or "ipv4-addr:value":
                Bucket(_domains, i.Value.TrimEnd('.')).Add(i);
                break;
            case "url:value":
                if (Uri.TryCreate(i.Value.Contains("://") ? i.Value : "http://" + i.Value, UriKind.Absolute, out var u)) Bucket(_urls, u.Host).Add(i);
                else Bucket(_exact, i.Value).Add(i);
                break;
            case "file:path":
                var want = Segments(i.Value);
                if (want is ["private", "var", ..]) want = want[1..];
                if (want.Length > 0) (_pathsByLeaf.TryGetValue(want[^1], out var l) ? l : _pathsByLeaf[want[^1]] = []).Add((i, want));
                break;
            default:
                Bucket(_exact, i.Value).Add(i);
                _appIds |= i.Type == "app:id";
                _emails |= i.Type == "email-addr:value";
                break;
        }
    }

    static List<Indicator> Bucket(Dictionary<string, List<Indicator>> d, string key) =>
        d.TryGetValue(key, out var l) ? l : d[key] = [];

    /// <summary>The indicators one cell matches (each once). Every cell of a case passes here: a part that cannot match
    /// (a host without a dot, a path none of whose folders ends an indicator) is not read.</summary>
    public IEnumerable<Indicator> Match(string cell)
    {
        HashSet<Indicator>? found = null;
        void Add(IEnumerable<Indicator> xs) => (found ??= []).UnionWith(xs);
        var text = cell.Trim();
        if (text == "") return [];
        if (_exact.TryGetValue(text, out var exact)) Add(exact);
        var cut = text.LastIndexOfAny(['/', '\\']);
        if (cut >= 0 && _exact.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text.AsSpan(cut + 1), out var named))
            Add(named.Where(i => i.Type is "process:name" or "file:name"));
        if (_pathsByLeaf.Count > 0 && text.Contains('/') && AnyLeaf(text)) Add(MatchPath(Segments(text)).Select(m => m.I));
        if (_domains.Count + _urls.Count + _exact.Count == 0) return found ?? [];
        if (_appIds && text.Contains('_') && text.Contains('.')) // the host token stops at an underscore: "com.x.y_z" would be read as "com.x"
            foreach (Match t in AppIdToken().Matches(text))
                if (t.Value.Contains('_') && _exact.TryGetValue(t.Value, out var ids)) Add(ids.Where(i => i.Type == "app:id"));
        if ((_domains.Count + _urls.Count > 0 || _appIds) && text.Contains('.'))
            foreach (Match t in HostToken().Matches(text))
            {
                var host = t.Value.TrimEnd('.');
                if (_appIds && _exact.TryGetValue(host, out var ids)) Add(ids.Where(i => i.Type == "app:id"));
                if (_urls.TryGetValue(host, out var urls)) Add(urls.Where(i => text.Contains(i.Value, StringComparison.OrdinalIgnoreCase)));
                if (_domains.Count > 0)
                    for (var d = host; d.Contains('.'); d = d[(d.IndexOf('.') + 1)..])
                        if (_domains.TryGetValue(d, out var doms)) Add(doms);
            }
        if (_emails && text.Contains('@'))
            foreach (Match e in EmailToken().Matches(text))
                if (_exact.TryGetValue(e.Value, out var mails)) Add(mails.Where(i => i.Type == "email-addr:value"));
        return found ?? [];
    }

    /// <summary>Whether a folder or file name of the path ends a file-path indicator: else <see cref="MatchPath"/> finds none.</summary>
    bool AnyLeaf(string path)
    {
        var leaves = _pathsByLeaf.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var r in path.AsSpan().SplitAny('/', '\\'))
            if (r.End.Value > r.Start.Value && leaves.ContainsKey(path.AsSpan()[r])) return true;
        return false;
    }

    /// <summary>
    /// File-path indicators the path holds as whole trailing segments of some prefix: "/system/xbin/su" matches
    /// "Dump/system/xbin/su" and "Dump/system/xbin/su/x", never ".../xbin/sudo". A leading "/private" of an indicator is
    /// dropped, so "/private/var/db/x" also matches "var/db/x". Yields each indicator with the segment its match ends at.
    /// </summary>
    IEnumerable<(Indicator I, int End)> MatchPath(string[] segs)
    {
        for (int k = 0; k < segs.Length; k++)
            if (_pathsByLeaf.TryGetValue(segs[k], out var candidates))
                foreach (var (i, want) in candidates)
                    if (k + 1 >= want.Length && want.Select((w, j) => string.Equals(w, segs[k + 1 - want.Length + j], StringComparison.OrdinalIgnoreCase)).All(b => b))
                        yield return (i, k);
    }

    static string[] Segments(string path) => path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Matches in the extraction's own file list, for what no artifact reports: file paths, app ids naming a folder, and
    /// file or process names equal to a file's name. MVT's file-listing check, over the extraction of the report. One hit
    /// per indicator and location: the matching folder is reported once, not once per file inside it.
    /// </summary>
    public IReadOnlyList<IocHit> ScanFiles(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var hits = new List<IocHit>();
        var seen = new HashSet<(Indicator, string)>();
        void Hit(Indicator i, string[] segs, int end)
        {
            var at = string.Join('/', segs[..(end + 1)]);
            if (seen.Add((i, at.ToLowerInvariant()))) hits.Add(new IocHit(null, 0, "File path", at, i));
        }
        foreach (var rel in paths)
        {
            ct.ThrowIfCancellationRequested();
            var segs = Segments(rel);
            foreach (var (i, end) in MatchPath(segs)) Hit(i, segs, end);
            for (int k = 0; k < segs.Length; k++)
                if (_exact.TryGetValue(segs[k], out var named))
                    foreach (var i in named.Where(i => i.Type == "app:id" || (k == segs.Length - 1 && i.Type is "process:name" or "file:name")))
                        Hit(i, segs, k);
        }
        return hits;
    }

    /// <summary>
    /// Media files of the extraction whose MD5, SHA-1 or SHA-256 is a hash indicator. Only the hashes the set holds are
    /// computed, in one read of each file. Media only (images, video, audio): what hash sets are made of.
    /// </summary>
    public IReadOnlyList<IocHit> ScanMediaHashes(ExtractionFiles x, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default,
                                                 ICollection<string>? notScanned = null)
    {
        var algos = new[] { ("file:hashes.md5", HashAlgorithmName.MD5), ("file:hashes.sha1", HashAlgorithmName.SHA1), ("file:hashes.sha256", HashAlgorithmName.SHA256) }
            .Where(a => _exact.Values.Any(l => l.Any(i => i.Type == a.Item1))).ToList();
        var hits = new List<IocHit>();
        if (algos.Count == 0) return hits;
        var f = 0;
        x.Each(x.Media, (rel, stream) => // one pass over a tar.gz, not one per file
        {
            var hashers = algos.Select(a => IncrementalHash.CreateHash(a.Item2)).ToList();
            var buf = new byte[1 << 16];
            for (int n; (n = stream.Read(buf)) > 0;) { ct.ThrowIfCancellationRequested(); foreach (var h in hashers) h.AppendData(buf, 0, n); }
            for (int a = 0; a < algos.Count; a++)
                if (_exact.TryGetValue(Convert.ToHexStringLower(hashers[a].GetHashAndReset()), out var l))
                    foreach (var i in l.Where(i => i.Type == algos[a].Item1)) hits.Add(new IocHit(null, 0, "File hash", rel, i));
            if (++f % 50 == 0) progress?.Report((f, x.Media.Count));
        }, ct, rel => notScanned?.Add(Loc.T("{0}: the file could not be read, its hash not compared", rel)));
        return hits;
    }

    /// <summary>Every match in every text cell of the case.</summary>
    public IReadOnlyList<IocHit> Scan(CaseSession s, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default,
                                      ICollection<string>? notScanned = null) =>
        Scan(s, Match, progress, ct, notScanned);

    /// <summary>Every match of <paramref name="match"/> in every text cell of the case.</summary>
    public static IReadOnlyList<IocHit> Scan(CaseSession s, Func<string, IEnumerable<Indicator>> match,
                                             IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default,
                                             ICollection<string>? notScanned = null) =>
        Scan(s, (cell, _) => match(cell), progress, ct, notScanned);

    const int Block = 5000;        // rows read at a time
    const int Remembered = 20_000; // values of a column remembered per worker, and their length at most
    const int RememberedLength = 512;

    /// <summary>Every match of <paramref name="match"/>, told what each value is called (its column, its JSON path); in
    /// the order of the artifacts, their rows and columns. The tables are read in blocks of rows on every core (iOS FSEvents
    /// alone are 40 million rows), and a value a column repeats (a path, a flag) is matched once: <paramref name="match"/>
    /// must give the same answer for the same value and name, and may be called from several threads. An artifact that
    /// cannot be read goes, with the error, to <paramref name="notScanned"/>: it never passes for one without matches.</summary>
    public static IReadOnlyList<IocHit> Scan(CaseSession s, Func<string, string, IEnumerable<Indicator>> match,
                                             IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default,
                                             ICollection<string>? notScanned = null)
    {
        var arts = s.Manifest.Artifacts;
        var failed = new System.Collections.Concurrent.ConcurrentDictionary<int, string>();
        var blocks = new List<(int A, long From, long To)>();
        using (var con = s.OpenDb())
            for (int a = 0; a < arts.Count; a++)
            {
                try
                {
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = $"SELECT MIN(rowid), MAX(rowid) FROM {ArtifactQuery.Q(arts[a].TableName)}";
                    using var r = cmd.ExecuteReader();
                    if (!r.Read() || r.IsDBNull(0)) continue;
                    var (min, max) = (r.GetInt64(0), r.GetInt64(1));
                    // rowids as LEAPP writes them, one after the other: blocks of them; spread out (a table keyed by its own
                    // ids): the whole table as one block, read a page at a time
                    if ((double)max - min > 4.0 * Math.Max(arts[a].RecordCount, Block)) { blocks.Add((a, min, max)); continue; }
                    for (var from = min; from <= max; from += Block) blocks.Add((a, from, Math.Min(max, from + Block - 1)));
                }
                catch (SqliteException e) when (GlobalSearch.IsMissingTable(e)) { } // table missing from a partial case
                catch (SqliteException e) { failed[a] = e.Message; }
            }
        var found = new List<IocHit>?[blocks.Count];
        var done = 0;
        Parallel.For(0, blocks.Count, new ParallelOptions { CancellationToken = ct }, () => new Worker(s.OpenDb()), (b, state, w) =>
        {
            if (ct.IsCancellationRequested) { state.Stop(); return w; }
            found[b] = w.Read(arts[blocks[b].A], blocks[b].A, blocks[b].From, blocks[b].To, match, ct, failed);
            progress?.Report((Interlocked.Increment(ref done), blocks.Count));
            return w;
        }, w => w.Con.Dispose());
        ct.ThrowIfCancellationRequested();
        foreach (var (a, error) in failed.OrderBy(f => f.Key)) notScanned?.Add($"{arts[a].Name}: {error}");
        return [.. found.SelectMany(f => f ?? [])];
    }

    /// <summary>A thread of <see cref="Scan(CaseSession, Func{string, string, IEnumerable{Indicator}}, IProgress{ValueTuple{int, int}}?, CancellationToken)"/>:
    /// its connection, and the matches of the values it read last in one artifact.</summary>
    sealed class Worker(SqliteConnection con)
    {
        public SqliteConnection Con { get; } = con;
        readonly Dictionary<(int Col, string Cell), (string? Path, string Text, Indicator Hit)[]> _seen = [];
        int _artifact = -1;

        public List<IocHit> Read(ArtifactInfo a, int index, long from, long to, Func<string, string, IEnumerable<Indicator>> match, CancellationToken ct,
                                 System.Collections.Concurrent.ConcurrentDictionary<int, string> failed)
        {
            var hits = new List<IocHit>();
            if (index != _artifact) { _artifact = index; _seen.Clear(); }
            try
            {
                var cols = ArtifactQuery.ExistingColumns(Con, a).Where(c => !c.IsDateTime).ToList();
                if (cols.Count == 0) return hits;
                for (var last = from - 1; !ct.IsCancellationRequested;)
                {
                    using var cmd = Con.CreateCommand();
                    cmd.CommandText = $"SELECT rowid, {ArtifactQuery.Select(cols)} FROM {ArtifactQuery.Q(a.TableName)} WHERE rowid > @last AND rowid <= @to ORDER BY rowid LIMIT {Block}";
                    cmd.Parameters.AddWithValue("@last", last);
                    cmd.Parameters.AddWithValue("@to", to);
                    var rows = ArtifactQuery.Read(cmd, cols.Count);
                    foreach (var row in rows)
                        for (int c = 0; c < cols.Count; c++)
                            if (row.Values[c] is string cell)
                                foreach (var (path, text, i) in Matched(c, cell, cols[c].Display, match))
                                    hits.Add(new IocHit(a, row.RowId, path is null ? cols[c].Display : $"{cols[c].Display} › {path}", text, i));
                    if (rows.Count < Block) break;
                    last = rows[^1].RowId;
                }
            }
            catch (SqliteException e) when (GlobalSearch.IsMissingTable(e)) { } // table missing from a partial case
            catch (SqliteException e) { failed[index] = e.Message; }
            return hits;
        }

        (string? Path, string Text, Indicator Hit)[] Matched(int col, string cell, string column, Func<string, string, IEnumerable<Indicator>> match)
        {
            if (cell.Length > RememberedLength) return [.. Matches(cell, column, match)];
            if (_seen.TryGetValue((col, cell), out var known)) return known;
            if (_seen.Count >= Remembered) _seen.Clear();
            return _seen[(col, cell)] = [.. Matches(cell, column, match)];
        }
    }

    /// <summary>The matches in a cell. In a JSON cell, those in each of its values with the value's path, so an escaped
    /// character reads as written and the match is shown in the value that holds it; then those in each array of 12 or more
    /// values read joined by spaces (a seed phrase kept as a list of words).</summary>
    static IEnumerable<(string? Path, string Text, Indicator Hit)> Matches(string cell, string column, Func<string, string, IEnumerable<Indicator>> match)
    {
        if (StructuredValue.Kind(cell) != StructuredValue.Json || StructuredValue.Parse(cell, StructuredValue.Json) is not { } root)
        {
            foreach (var i in match(cell, column)) yield return (null, cell, i);
            yield break;
        }
        var nodes = new List<PlistNode>();
        for (var stack = new Stack<PlistNode>([root]); stack.Count > 0;)
        {
            var n = stack.Pop();
            nodes.Add(n);
            foreach (var k in n.Children) stack.Push(k);
        }
        var seen = new HashSet<Indicator>();
        foreach (var n in nodes.Where(n => n.Children.Count == 0))
            foreach (var i in match(n.Value, $"{column} {n.Path}"))
                if (seen.Add(i)) yield return (n.Path == "" ? "value" : n.Path, n.Value, i);
        foreach (var n in nodes.Where(n => n.Type == "array" && n.Children.Count(k => k.Children.Count == 0) >= 12))
        {
            var text = string.Join(' ', n.Children.Where(k => k.Children.Count == 0).Select(k => k.Value));
            foreach (var i in match(text, $"{column} {n.Path}"))
                if (seen.Add(i)) yield return (n.Path == "" ? "list" : n.Path, text, i);
        }
    }
}

/// <summary>Tagging rules from a text file, one per line: "Tag: keyword" or "Tag: /regex/" ('#' starts a comment).
/// A rule matches a cell the way the search box would (<see cref="ArtifactQuery.TextMatches"/>).</summary>
public static class TagRules
{
    public static IReadOnlyList<Indicator> Load(string path) =>
        File.ReadLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l =>
        {
            var i = l.IndexOf(':');
            if (i <= 0 || l[(i + 1)..].Trim().Length == 0) throw new InvalidDataException($"Not a rule (\"Tag: pattern\"): {l}");
            return new Indicator("rule", l[(i + 1)..].Trim(), l[..i].Trim(), Path.GetFileName(path));
        }).ToList();

    public static Func<string, IEnumerable<Indicator>> Matcher(IReadOnlyList<Indicator> rules) =>
        cell => rules.Where(r => ArtifactQuery.TextMatches(r.Value, cell));
}

/// <summary>"Anomalies (AI)" of an indicator analysis (Task 53): the records the AI reads, the file-list matches it is told,
/// and the check of the values it quotes. The answer is an AI result of the case, of <see cref="Kind"/>, one per run.</summary>
public static partial class IndicatorAnomalies
{
    public const string Kind = "Indicator anomalies";
    public const string NotFound = "⚠ VALUE NOT FOUND · ";

    /// <summary>The scope of the result: the function, the run, and its id, by which <see cref="Of"/> finds it again.</summary>
    public static string Scope(string function, IndicatorRun run) => $"{function} · {run.When} · run {run.Id}";

    public static AiResult? Of(IEnumerable<AiResult> newestFirst, IndicatorRun run) =>
        newestFirst.FirstOrDefault(r => r.Scope.EndsWith($" · run {run.Id}", StringComparison.Ordinal));

    /// <summary>The records with matches; with <paramref name="wholeTables"/> (settings and root traces, read in their
    /// context) every record of the tables with matches.</summary>
    public static List<AiSelection> Records(IEnumerable<IocHit> hits, bool wholeTables) =>
        [.. hits.Where(h => h.Artifact is not null).GroupBy(h => h.Artifact!.TableName)
                .Select(g => new AiSelection(g.First().Artifact!, wholeTables ? null : [.. g.Select(h => h.RowId).Distinct()]))];

    /// <summary>The matches in the extraction's file list, one line each with its key [files#n].</summary>
    public static Dictionary<string, string> Files(IEnumerable<IocHit> hits) =>
        hits.Where(h => h.Artifact is null && h.MissingTable is null).Select((h, i) => (Key: AiText.Key("files", i + 1), Line: $"{h.Cell} — {h.Indicator.Type}: {h.Indicator.Value}"))
            .ToDictionary(x => x.Key, x => x.Line, StringComparer.Ordinal);

    [GeneratedRegex(@"([\w.\-]+)#(\d+)")]
    private static partial Regex KeyIn();
    [GeneratedRegex("[\"“”«»„]([^\"“”«»„\n]{3,}?)[\"“”«»]")]
    private static partial Regex Quoted();

    /// <summary>The answer with each line marked whose words in quotes none of the records it cites holds: the record exists
    /// (uncited lines are NO SOURCE already) but the value the AI gives is not in it. <paramref name="record"/>: the text of a
    /// record by its key, null when it was not sent.</summary>
    public static string MarkUnquoted(string output, Func<string, string?> record) =>
        string.Join("\n", output.Split('\n').Select(l =>
        {
            var quotes = Quoted().Matches(l).Select(m => m.Groups[1].Value.Trim()).Where(q => q.Length >= 3).ToList();
            if (quotes.Count == 0 || l.StartsWith("⚠", StringComparison.Ordinal)) return l;
            var text = string.Join("\n", KeyIn().Matches(l).Select(m => record(AiText.Key(m.Groups[1].Value, m.Groups[2].Value))).OfType<string>());
            return text == "" || quotes.All(q => text.Contains(q, StringComparison.OrdinalIgnoreCase)) ? l : NotFound + l;
        }));

    /// <summary>The fields of a record as sent (each name and value of its JSON line), to look a quote up in: a model quotes
    /// the column's name too.</summary>
    public static string ValuesOf(string jsonLine) =>
        System.Text.Json.Nodes.JsonNode.Parse(jsonLine) is System.Text.Json.Nodes.JsonObject o
            ? string.Join("\n", o.Select(p => p.Key + "\n" + (p.Value?.ToString() ?? ""))) : jsonLine;
}
