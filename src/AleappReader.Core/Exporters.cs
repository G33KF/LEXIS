using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace AleappReader.Core;

/// <summary>A block of rows to export: one artifact, its columns and the rows chosen.
/// <see cref="Translations"/>: each translated record's newest translation, by row id, written under it (null: not included).
/// <see cref="Addresses"/>: each record's derived address, by row id, written beside or under it (null: not included).</summary>
public sealed record ExportSection(string Title, IReadOnlyList<ColumnInfo> Columns, IEnumerable<RecordRow> Rows,
    IReadOnlyDictionary<long, TagEntry>? Tags = null, ArtifactInfo? Artifact = null, string? Filter = null,
    IReadOnlyDictionary<long, ExportTranslation>? Translations = null, IReadOnlyDictionary<long, ExportAddress>? Addresses = null);

/// <summary>A record's translation in a report: its newest one, as the examiner left it, and who made it
/// ("Italian · AI translation · model", "Italian · translation by the examiner").</summary>
public sealed record ExportTranslation(string Text, string By)
{
    /// <summary>The translations of the case's records, by table and row id. None when the AI base cannot be read.</summary>
    public static Dictionary<string, Dictionary<long, ExportTranslation>> ByTable(CaseSession s)
    {
        var d = new Dictionary<string, Dictionary<long, ExportTranslation>>(StringComparer.Ordinal);
        try
        {
            var store = AiStore.For(s);
            var all = AiText.RecordTranslations(store);
            var edited = store.Revisions([.. all.Values.Select(x => x.Result.Id).Distinct()]);
            foreach (var (key, (text, r, lang)) in all)
            {
                var hash = key.LastIndexOf('#');
                if (!key.StartsWith('[') || hash < 0 || !long.TryParse(key[(hash + 1)..^1], out var id)) continue; // [media#…] has no table
                var by = (lang != "" ? lang + " · " : "") + (r.IsManual ? "translation by the examiner" : $"AI translation · {r.Model}") +
                         (!r.IsManual && edited.GetValueOrDefault(r.Id)?.EditedAt is not null ? ", corrected by the examiner" : "");
                var table = key[1..hash];
                if (table == "media") continue;
                (d.TryGetValue(table, out var t) ? t : d[table] = []).Add(id, new(text, by));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { }
        return d;
    }

    /// <summary>The translations of one table's records, by row id.</summary>
    public static IReadOnlyDictionary<long, ExportTranslation> For(CaseSession s, string table) =>
        ByTable(s).GetValueOrDefault(table) ?? [];
}

/// <summary>The audio's transcriptions in a report, by media key ([media#id]): each one's newest, as the examiner left it,
/// and who made it ("AI transcription · model, corrected by the examiner"). None when the AI base cannot be read.</summary>
public static class ExportTranscript
{
    public static Dictionary<string, ExportTranslation> ByMedia(CaseSession s)
    {
        try
        {
            return AiStore.For(s).Transcripts().ToDictionary(kv => kv.Key, kv => new ExportTranslation(kv.Value.Text,
                $"AI transcription · {kv.Value.Result.Model}" + (kv.Value.Edited ? ", corrected by the examiner" : "")), StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { return []; }
    }
}

/// <summary>A record's derived address in a report: the best saved one (online, else offline) and every lookup saved for
/// its position, whose sources the report credits.</summary>
public sealed record ExportAddress(string Text, bool Online, IReadOnlyList<AddressRecord> Saved)
{
    /// <summary>Where the text comes from, as a report says it.</summary>
    public string Source => Online ? "online" : "offline, indicative";

    /// <summary>The best of the lookups saved for one position; null when none gives an address.</summary>
    public static ExportAddress? Of(IReadOnlyList<AddressRecord> saved) =>
        saved.Select(r => r.AsOnline()).OfType<OnlineAddress>().FirstOrDefault() is { } on ? new(on.Text, true, saved)
        : saved.Select(r => r.AsOffline()).OfType<OfflineAddress>().FirstOrDefault() is { } off ? new(off.Text, false, saved) : null;

    /// <summary>The derived addresses of one table's records ("Get address"), by row id; none when the address base is
    /// missing or cannot be read.</summary>
    public static IReadOnlyDictionary<long, ExportAddress> For(CaseSession s, string table) => Read(s, store =>
    {
        var prefix = table + "#";
        var d = new Dictionary<long, ExportAddress>();
        var byKey = new Dictionary<string, ExportAddress?>(StringComparer.Ordinal);
        // ponytail: one Lookup per distinct position; a bulk read in GeoStore if tables with many thousands of addresses lag
        foreach (var (id, key) in store.Keys("row"))
        {
            if (!id.StartsWith(prefix, StringComparison.Ordinal) || !long.TryParse(id[prefix.Length..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var row)) continue;
            if (!byKey.TryGetValue(key, out var a)) byKey[key] = a = Of(store.Lookup(key));
            if (a is not null) d[row] = a;
        }
        return d;
    }, new Dictionary<long, ExportAddress>());

    /// <summary>The derived address saved for a position (its rounded key), whatever record it was asked for; null when none.</summary>
    public static ExportAddress? At(CaseSession s, double lat, double lon) => Read<ExportAddress?>(s, store => Of(store.Lookup(GeoKey.Of(lat, lon))), null);

    static T Read<T>(CaseSession s, Func<GeoStore, T> read, T none)
    {
        try
        {
            var store = GeoStore.For(s);
            return File.Exists(store.Path) ? read(store) : none; // reading never creates the base
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { return none; }
    }
}

public static class CsvExporter
{
    public static void Write(string path, ExportSection section)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(true)); // BOM: Excel reads UTF-8 correctly
        var tagged = section.Tags is { Count: > 0 };
        var header = section.Columns.Select(c => c.Display).ToList();
        if (tagged) header.AddRange(["Tag", "Note"]);
        if (section.Translations is not null) header.AddRange(["Translation", "Translated by"]);
        if (section.Addresses is not null) header.AddRange(["Address (derived)", "Address source"]);
        w.WriteLine(string.Join(",", header.Select(Cell)));
        foreach (var row in section.Rows)
        {
            var cells = row.Values.Select((v, i) => ValueFormatter.Format(v, section.Columns[i])).ToList();
            if (tagged)
            {
                var t = section.Tags!.GetValueOrDefault(row.RowId);
                cells.Add(t?.Tag ?? "");
                cells.Add(t?.Note ?? "");
            }
            if (section.Translations is not null)
            {
                var t = section.Translations.GetValueOrDefault(row.RowId);
                cells.Add(t?.Text ?? "");
                cells.Add(t?.By ?? "");
            }
            if (section.Addresses is not null)
            {
                var a = section.Addresses.GetValueOrDefault(row.RowId);
                cells.Add(a?.Text ?? "");
                cells.Add(a is null ? "" : a.Source + " · " + string.Join("; ", AddressLookup.Attributions(a.Saved))); // a CSV has no end to credit them at
            }
            w.WriteLine(string.Join(",", cells.Select(Cell)));
        }
    }

    /// <summary>RFC 4180 quoting, plus a leading apostrophe on cells a spreadsheet would run as a formula. A signed
    /// number or a phone number ("+39 333…", "-12.5") calls nothing and stays as recorded.</summary>
    public static string Cell(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]) && !(s[0] is '+' or '-' && s.AsSpan(1).IndexOfAnyExcept("0123456789 .,()") < 0 && s.Length > 1)) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

/// <summary>Sections as JSON for other tools: one object per section, each row an object keyed by column name with
/// the values as displayed, plus the row's tag and note, and its translation and derived address when included (the
/// section then lists the sources of those addresses).</summary>
public static class JsonExporter
{
    public static void Write(string path, IEnumerable<ExportSection> sections)
    {
        using var f = File.Create(path);
        using var w = new System.Text.Json.Utf8JsonWriter(f, new() { Indented = true });
        w.WriteStartArray();
        foreach (var s in sections)
        {
            var used = new List<AddressRecord>();
            w.WriteStartObject();
            w.WriteString("artifact", s.Title);
            if (s.Artifact is { } a) { w.WriteString("category", a.Category); w.WriteString("table", a.TableName); }
            if (s.Filter is not null) w.WriteString("filter", s.Filter);
            w.WriteBoolean("translations", s.Translations is not null);
            w.WriteStartArray("rows");
            foreach (var row in s.Rows)
            {
                w.WriteStartObject();
                w.WriteNumber("rowid", row.RowId);
                for (var i = 0; i < s.Columns.Count; i++) w.WriteString(s.Columns[i].Display, ValueFormatter.Format(row.Values[i], s.Columns[i]));
                if (s.Tags?.GetValueOrDefault(row.RowId) is { } t) { w.WriteString("_tag", t.Tag); w.WriteString("_note", t.Note); }
                if (s.Translations?.GetValueOrDefault(row.RowId) is { } tr) { w.WriteString("_translation", tr.Text); w.WriteString("_translated_by", tr.By); }
                if (s.Addresses?.GetValueOrDefault(row.RowId) is { } ad) { w.WriteString("_address", ad.Text); w.WriteString("_address_source", ad.Source); used.AddRange(ad.Saved); }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (used.Count > 0 && AddressLookup.Attributions(used) is { Count: > 0 } credits)
            {
                w.WriteStartArray("address_sources");
                foreach (var c in credits) w.WriteStringValue(c);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}

/// <summary>
/// Shared plumbing for the HTML reports: page head, case information, the per-artifact origin block,
/// and media copied into a "&lt;report&gt;_files" folder beside the page so the report stays portable.
/// </summary>
sealed class HtmlReport : IDisposable
{
    public static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    readonly StreamWriter _w;
    readonly CaseSession _s;
    readonly string _path, _tmp, _filesDir, _filesName;
    readonly Dictionary<string, (string? Url, string? Error, string? File, string? Sha, string? Md5, long Size)> _copied = [];
    MediaFacts? _facts;
    // the facts of a file shown again (a sticker in a long chat) are read once; by reference, as its provenance is per artifact.
    // ponytail: held for the export, cleared past 20,000 files so a huge chat does not hold them all
    readonly Dictionary<MediaRef, string> _factsHtml = [];
    bool _completed;

    // Written to a .tmp file and renamed by Complete(), so a failed export never leaves a page that looks finished.
    public HtmlReport(string path, CaseSession s, string title, string extraCss = "", bool caseInfo = true, string? translations = null)
    {
        _s = s;
        _path = Path.GetFullPath(path);
        _tmp = _path + ".tmp";
        _filesName = Path.GetFileNameWithoutExtension(path) + "_files";
        _filesDir = Path.Combine(Path.GetDirectoryName(_path)!, _filesName);
        _w = new StreamWriter(_tmp, false, Encoding.UTF8);
        _w.WriteLine($$"""
            <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>{{E(title)}}</title><style>
            body{font:13px Segoe UI,Arial,sans-serif;margin:24px;color:#1b1b1b}
            h1{font-size:20px;border-bottom:3px solid #0b4f8a;padding-bottom:6px}
            h2{font-size:15px;background:#0b4f8a;color:#fff;padding:6px 10px;margin-top:28px}
            table{border-collapse:collapse;width:100%;margin-bottom:8px}
            th,td{border:1px solid #c9d3de;padding:4px 6px;text-align:left;vertical-align:top;word-break:break-word}
            th{background:#e8eef5}
            .meta td:first-child{font-weight:600;width:220px;background:#f5f7fa}
            .origin{background:#f5f7fa;border-left:4px solid #0b4f8a;padding:6px 10px;margin:6px 0 10px;font-size:12px}
            .origin b{display:inline-block;min-width:130px}
            .media{display:flex;flex-wrap:wrap;gap:8px;align-items:flex-start;margin:2px 0 6px;page-break-inside:avoid}
            .media img{max-width:220px;max-height:220px;display:block;margin:2px 0}
            .media video{max-width:320px;display:block}
            table.facts{flex:1 1 260px;width:auto;margin:0;font-size:11px}
            table.facts td{padding:2px 4px;white-space:pre-wrap}
            table.facts td:first-child{font-weight:600;background:#f5f7fa;width:150px}
            .bad{color:#a00000;font-weight:600}
            .src{color:#5b6672;font-size:11px}
            .tr td{background:#f3f8ee;border-top:none;padding-left:18px}
            .tr .by{color:#5b6672;font-size:11px;margin-left:8px}
            @media print{h2,.origin{-webkit-print-color-adjust:exact;print-color-adjust:exact} }
            {{extraCss}}
            </style></head><body>
            <h1>{{E(title)}}</h1>
            """);
        if (!caseInfo) return;
        _w.WriteLine("<table class=\"meta\">");
        WriteProvenance();
        if (LeLicence.ReportLine is { } le) _w.WriteLine($"<tr><td>LEXIS LE licence</td><td>{E(le)}</td></tr>");
        if (translations is not null) _w.WriteLine($"<tr><td>Translations</td><td>{E(translations)}</td></tr>");
        _w.WriteLine($"<tr><td>Report generated</td><td>{E(ValueFormatter.ShowTime(DateTimeOffset.UtcNow))}</td></tr></table>");
    }

    /// <summary>Device, data source and case rows (into an open "meta" table): the evidence, not the examiner's machine.
    /// <paramref name="of"/>: another device of a page on several (a COE of the case); null, the report's own.</summary>
    public void WriteProvenance(CaseSession? of = null)
    {
        var s = of ?? _s;
        foreach (var g in EvidenceOrigin.Provenance(s).GroupBy(x => x.Group))
        {
            _w.WriteLine($"<tr><th colspan=\"2\">{E(g.Key)}</th></tr>");
            foreach (var x in g) _w.WriteLine($"<tr><td>{E(x.Name)}</td><td>{E(x.Value)}</td></tr>");
        }
        if (s.Package is not { } p) return;
        _w.WriteLine("<tr><th colspan=\"2\">Portable case</th></tr>");
        _w.WriteLine($"<tr><td>Integrity</td><td>{(p.Intact ? "intact: every file matches SHA256SUMS.txt" : $"ALTERED: {p.Problems.Count} problem(s)")}</td></tr>");
        _w.WriteLine($"<tr><td>Signed by key</td><td>{E(p.SignatureValid switch { true => p.Fingerprint, false => "signature not valid", null => "not signed" })}</td></tr>");
        _w.WriteLine($"<tr><td>Content root</td><td>{E(p.Root)}</td></tr>");
    }

    static readonly HashSet<string> Reserved = new(["CON", "PRN", "AUX", "NUL",
            .. new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", "¹", "²", "³" }.SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>A file name from device data: no path or control characters, no surrogates (they do not survive URL
    /// escaping, so a split emoji would break links), never a Windows device name, and never "", "." or ".." or a name
    /// Windows trims (trailing dots and spaces), so it names an entry of its own in the folder it goes into.</summary>
    public static string SafeName(string name)
    {
        var s = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || char.IsSurrogate(c) || char.IsControl(c) ? '_' : c)).TrimEnd('.', ' ');
        return s == "" ? "_" : Reserved.Contains(s.Split('.')[0].Trim()) ? "_" + s : s;
    }

    public void Write(string html) => _w.Write(html);
    public void WriteLine(string html) => _w.WriteLine(html);

    /// <summary>Where the rows came from: the LEAPP module, the artifact table and the source files it parsed.</summary>
    public void Origin(ArtifactInfo? a, string? filter)
    {
        if (a is null) return;
        var sb = new StringBuilder("<div class=\"origin\">");
        void Line(string k, string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.Append($"<div><b>{E(k)}</b> {E(v)}</div>"); }
        var (group, type) = MacroCategories.Classify(a);
        Line("Category", $"{group.Name} › {type} › {a.Category}");
        Line("LEAPP module", a.Module);
        Line("Artifact table", a.TableName);
        Line("Source file(s) on the device", EvidenceOrigin.Join(EvidenceOrigin.Sources(a)));
        Line("Filter", filter);
        _w.WriteLine(sb.Append("</div>").ToString());
    }

    /// <summary>Copies a file to <paramref name="target"/> hashing what it reads, then reads the copy again: its SHA-256,
    /// MD5 and size when the two match; else no copy is left and the error says why.</summary>
    internal static (string? Sha, string? Md5, long Size, string? Error) CopyVerified(MediaRef m, string target, CancellationToken ct = default)
    {
        if (!m.Exists) return (null, null, 0, "file not in the case");
        try
        {
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal); // a re-export over a read-only copy
            string read;
            long size;
            using (var src = m.OpenRead()) using (var dst = File.Create(target)) (read, size) = EvidenceOrigin.CopyHashed(src, dst, ct: ct);
            File.SetAttributes(target, FileAttributes.Normal);
            string md5, sha;
            using (var check = File.OpenRead(target)) (md5, _, sha) = RawFiles.Hashes(check);
            if (sha == read) return (sha, md5, size, null);
            File.Delete(target);
            return (null, null, 0, "verification failed: the copy does not match the file read");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            try { File.Delete(target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return (null, null, 0, "copy failed: " + e.Message);
        }
    }

    /// <summary>Copies one media file beside the report (once, verified): its relative URL, its copy, hashes and size, or
    /// why it is not there.</summary>
    (string? Url, string? Error, string? File, string? Sha, string? Md5, long Size) Copy(MediaRef m)
    {
        if (!m.Exists) return (null, "file not in case", null, null, null, 0);
        if (_copied.TryGetValue(m.FullPath!, out var done)) return done;
        var name = $"{_copied.Count:D5}_{SafeName(Path.GetFileName(m.FullPath!))}";
        Directory.CreateDirectory(_filesDir);
        var dest = Path.Combine(_filesDir, name);
        var (sha, md5, size, error) = CopyVerified(m, dest);
        done = sha is null ? (null, error, null, null, null, 0)
            : (Uri.EscapeDataString(_filesName) + "/" + Uri.EscapeDataString(name), null, dest, sha, md5, size);
        _copied[m.FullPath!] = done;
        return done;
    }

    // Opened from file:// these would run script; they are offered as downloads, never rendered or opened.
    internal static readonly string[] Active = [".svg", ".svgz", ".htm", ".html", ".xhtml", ".xml", ".js", ".hta", ".mht", ".mhtml", ".pdf"];

    // An <img>, <video> or <audio> never runs a file's script, whatever its name; a link opening the file does (file://
    // pages are sniffed), so an image is a link only when its extension is one of these, else shown without one.
    static readonly string[] Pictures = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".ico", ".avif", ".heic", ".heif", ".tif", ".tiff"];

    internal static string Image(string url, string name, string file) =>
        Pictures.Contains(Path.GetExtension(file).ToLowerInvariant())
            ? $"<a href=\"{url}\" target=\"_blank\"><img src=\"{url}\" alt=\"{E(name)}\" loading=\"lazy\"></a>"
            : $"<img src=\"{url}\" alt=\"{E(name)}\" loading=\"lazy\">";

    /// <summary>The copied file's relative URL, null when it is not in the case.</summary>
    public string? Url(MediaRef m) => Copy(m).Url;

    /// <summary>Inline image, player or link for each media item and, beside it (under it when narrow), what LEXIS shows
    /// of the file (<see cref="MediaFacts"/>, Task 140): origin, hashes, times, metadata, the messages that sent or received
    /// it, tags, AI analyses, transcription. <paramref name="facts"/> false: the preview and its device path only (a
    /// profile photo).</summary>
    public string Media(IEnumerable<MediaRef> media, bool facts = true)
    {
        var sb = new StringBuilder();
        foreach (var m in media)
        {
            var (url, error, file, sha, md5, size) = Copy(m);
            var u = E(url);
            var active = Active.Contains(Path.GetExtension(m.FullPath ?? m.Name).ToLowerInvariant()) || (m.MimeType ?? "").Contains("svg");
            sb.Append("<div class=\"media\">");
            sb.Append(url is null ? $"<span>&#128206; {E(m.Name)} ({E(error)})</span>" : (active ? "file" : m.Kind) switch
            {
                "image" => Image(u, m.Name, m.FullPath ?? m.Name),
                "video" => $"<video src=\"{u}\" controls preload=\"metadata\"></video>",
                "audio" => $"<audio src=\"{u}\" controls preload=\"none\"></audio>",
                _ => $"<a href=\"{u}\" download>&#128206; {E(m.Name)}</a>",
            });
            if (facts)
            {
                if (!_factsHtml.TryGetValue(m, out var html))
                {
                    if (_factsHtml.Count >= 20_000) _factsHtml.Clear();
                    _factsHtml[m] = html = MediaFacts.Html((_facts ??= new MediaFacts(_s)).For(m, file, sha, md5, size).Rows
                        .Prepend(new MediaFacts.Row("Copy", url is null ? "NOT EXPORTED: " + error : Uri.UnescapeDataString(url), url is null))
                        .Prepend(new MediaFacts.Row("File", m.FileName)));
                }
                sb.Append(html);
            }
            else if (!string.IsNullOrEmpty(m.SourcePath)) sb.Append($"<div class=\"src\">Source on the device: {E(EvidenceOrigin.DevicePath(m.SourcePath))}</div>");
            sb.Append("</div>");
        }
        return sb.ToString();
    }

    /// <summary>The sources of the derived addresses written, as their licences ask; nothing when none was written.</summary>
    public void AddressSources(IReadOnlyList<AddressRecord> used)
    {
        if (used.Count > 0 && AddressLookup.Attributions(used) is { Count: > 0 } lines)
            _w.WriteLine($"<h2>Address sources</h2><div class=\"src\">{string.Join("<br>", lines.Select(E))}</div>");
    }

    public void Complete()
    {
        _w.WriteLine("</body></html>");
        _w.Dispose();
        File.Move(_tmp, _path, true);
        _completed = true;
    }

    public void Dispose()
    {
        if (_completed) return;
        _w.Dispose();
        try { File.Delete(_tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public static class HtmlReportExporter
{
    /// <summary>A file name from device data, safe on Windows.</summary>
    public static string SafeName(string name) => HtmlReport.SafeName(name);

    /// <param name="translations">Whether the translations were included (said in the header); null: none to include.</param>
    public static void Write(string path, CaseSession session, IEnumerable<ExportSection> sections, string title, bool? translations = null)
    {
        static string E(string? s) => HtmlReport.E(s);
        using var report = new HtmlReport(path, session, title, translations: translations switch
        {
            true => "Included: under each translated record, its newest translation as revised, with its language and who made it",
            false => "Not included",
            null => null,
        });
        using var con = session.OpenDb();
        var resolver = new MediaResolver(session);
        var used = new List<AddressRecord>(); // the derived addresses written, credited at the end

        foreach (var sec in sections)
        {
            var tagged = sec.Tags is { Count: > 0 };
            long n = 0; // rows stream from the database: a 20M-row artifact never sits in memory
            report.WriteLine($"<h2>{E(sec.Title)}</h2>");
            report.Origin(sec.Artifact, sec.Filter);
            report.Write("<table><tr>");
            foreach (var c in sec.Columns) report.Write($"<th>{E(c.Display)}</th>");
            if (tagged) report.Write("<th>Tag</th><th>Note</th>");
            report.WriteLine("</tr>");
            foreach (var row in sec.Rows)
            {
                n++;
                report.Write("<tr>");
                for (int i = 0; i < sec.Columns.Count; i++)
                    report.Write(sec.Columns[i].IsMedia
                        ? $"<td>{report.Media(resolver.Resolve(con, row.Values[i]))}</td>"
                        : $"<td>{E(ValueFormatter.ShownValue(row.Values[i], sec.Columns[i]))}</td>");
                if (tagged)
                {
                    var t = sec.Tags!.GetValueOrDefault(row.RowId);
                    report.Write($"<td>{E(t?.Tag)}</td><td>{E(t?.Note)}</td>");
                }
                report.WriteLine("</tr>");
                if (sec.Translations?.GetValueOrDefault(row.RowId) is { } tr)
                    report.WriteLine($"<tr class=\"tr\"><td colspan=\"{sec.Columns.Count + (tagged ? 2 : 0)}\">{E(tr.Text)}<span class=\"by\">{E(tr.By)}</span></td></tr>");
                if (sec.Addresses?.GetValueOrDefault(row.RowId) is { } ad)
                {
                    report.WriteLine($"<tr class=\"tr\"><td colspan=\"{sec.Columns.Count + (tagged ? 2 : 0)}\">Address (derived): {E(ad.Text)}<span class=\"by\">{E(ad.Source)}</span></td></tr>");
                    used.AddRange(ad.Saved);
                }
            }
            report.WriteLine("</table>");
            report.WriteLine($"<div class=\"src\">{n:N0} records exported" +
                             (sec.Artifact is { } a ? $" of {a.RecordCount:N0}" : "") + "</div>");
        }
        report.AddressSources(used);
        report.Complete();
    }
}

