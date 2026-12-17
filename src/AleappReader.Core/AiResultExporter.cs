using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace AleappReader.Core;

/// <summary>A source of an exported AI result: what its number stands for, as the examiner sees it.
/// <paramref name="Verifiable"/>: false for a citation of a record that was not among those sent to the model.</summary>
public sealed record AiExportSource(int Number, string Key, string Title, IReadOnlyList<(string Name, string Value)> Fields, bool Verifiable);

/// <summary>An AI result ready to write: its header, its text with numbered citations, and its sources.</summary>
public sealed record AiExport(string Title, IReadOnlyList<(string Name, string Value)> Header, string Body, IReadOnlyList<AiExportSource> Sources);

/// <summary>
/// An AI result as a document of its own (HTML, DOCX; PDF is printed from the HTML by the app): every citation becomes a
/// number, and the Sources at the end give each record or file as it is in the case, with its translation and what the AI
/// read in it. Citations of records that were not sent to the model are listed apart, as not verifiable.
/// </summary>
public static class AiResultExporter
{
    public const string Caveat = "AI output · review aid, not a finding";

    public static AiExport Build(CaseSession s, AiResult r)
    {
        var (body, keys) = AiText.Numbered(r);
        var store = AiStore.For(s);
        var translations = ExportTranslation.ByTable(s);
        using var con = s.OpenDb();
        var resolver = new MediaResolver(s);
        var sources = keys.Select((k, i) => Source(s, con, resolver, store, translations, k, i + 1, !r.Unknown.Contains(k))).ToList();
        List<(string, string)> header =
        [
            ("Kind", r.Kind),
            (r.Kind == "Complete analysis" ? "Objective" : "Prompt", r.Prompt),
            ("Scope", r.Scope),
            ("Made by", r.IsManual ? "the examiner" : $"{r.Model} · {r.Provider} ({r.Where})"),
            ("Date", ValueFormatter.FormatTime(r.At)),
            ("Result", $"#{r.Id} of the case's AI base"),
            ("Note", r.IsManual ? "Translation by the examiner" : Caveat),
        ];
        return new($"{r.Kind} · {r.Scope}", header, body, sources);
    }

    static AiExportSource Source(CaseSession s, Microsoft.Data.Sqlite.SqliteConnection con, MediaResolver resolver, AiStore store,
        Dictionary<string, Dictionary<long, ExportTranslation>> translations, string key, int n, bool verifiable)
    {
        var inner = key.Trim('[', ']');
        var hash = inner.LastIndexOf('#');
        var (table, id) = hash > 0 ? (inner[..hash], inner[(hash + 1)..]) : (inner, "");
        var fields = new List<(string, string)>();
        if (table == "media")
        {
            var m = resolver.Get(con, id);
            fields.Add(("File", m?.Name ?? "not in the case's media list"));
            if (m is not null)
            {
                if (m.SourcePath is { Length: > 0 } p) fields.Add(("Path on the device", p));
                string sha;
                try { using var st = m.OpenRead(); sha = Convert.ToHexStringLower(SHA256.HashData(st)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { sha = "file not available"; }
                fields.Add(("SHA-256", sha));
            }
            foreach (var note in AiText.Notes(store.Citing(key), key)) fields.Add(($"AI read: {note.Name}", note.Text));
            return new(n, key, m?.Name ?? key, fields, verifiable);
        }
        var a = s.Manifest.Artifacts.FirstOrDefault(x => x.TableName == table);
        if (a is null || !long.TryParse(id, out var row)) return new(n, key, key, [("Record", "not found in this case")], verifiable);
        try
        {
            var page = ArtifactQuery.Query(con, a, new PageRequest(0, 1, RowIds: [row]));
            if (page.Rows.Count == 0) fields.Add(("Record", "not found in this case"));
            else
                for (var i = 0; i < page.Columns.Count; i++)
                    if (ValueFormatter.ShownValue(page.Rows[0].Values[i], page.Columns[i]) is { Length: > 0 } v) fields.Add((page.Columns[i].Display, v));
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { fields.Add(("Record", "its table cannot be read")); }
        if (translations.GetValueOrDefault(table)?.GetValueOrDefault(row) is { } t) fields.Add(("Translation", $"{t.Text} ({t.By})"));
        return new(n, key, $"{a.Name} · record {row}", fields, verifiable);
    }

    /// <summary>A page with the case's information, the result's header, its text and its sources. Text only, escaped.</summary>
    public static void WriteHtml(string path, CaseSession s, AiExport x)
    {
        static string E(string? v) => HtmlReport.E(v);
        using var r = new HtmlReport(path, s, x.Title, """
            .body{white-space:pre-wrap;word-break:break-word;border:1px solid #c9d3de;padding:8px 10px;background:#fbfcfd}
            .caveat{color:#8a4b00;font-weight:600}
            td.n{width:48px;font-weight:600}
            """);
        r.WriteLine("<table class=\"meta\">");
        foreach (var (k, v) in x.Header) r.WriteLine($"<tr><td>{E(k)}</td><td{(k == "Note" ? " class=\"caveat\"" : "")}>{E(v)}</td></tr>");
        r.WriteLine("</table>");
        r.WriteLine($"<div class=\"body\">{E(x.Body)}</div>");
        foreach (var (title, list) in Groups(x))
        {
            r.WriteLine($"<h2>{E(title)}</h2><table>");
            foreach (var src in list)
                r.WriteLine($"<tr><td class=\"n\">[{src.Number}]</td><td><b>{E(src.Title)}</b> <span class=\"src\">{E(src.Key)}</span>" +
                            string.Concat(src.Fields.Select(f => $"<br>{E(f.Name)}: {E(f.Value)}")) + "</td></tr>");
            r.WriteLine("</table>");
        }
        r.Complete();
    }

    static IEnumerable<(string Title, List<AiExportSource> List)> Groups(AiExport x)
    {
        if (x.Sources.Where(v => v.Verifiable).ToList() is { Count: > 0 } ok) yield return ("Sources", ok);
        if (x.Sources.Where(v => !v.Verifiable).ToList() is { Count: > 0 } no)
            yield return ("Cited but not among the records sent: not verifiable", no);
    }

    /// <summary>A Word document (WordprocessingML written here, no library): header, text, sources.</summary>
    public static void WriteDocx(string path, AiExport x)
    {
        var tmp = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
        {
            void Part(string name, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Part("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            Part("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
            var b = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>""");
            b.Append(P(x.Title, bold: true, size: 32));
            foreach (var (k, v) in x.Header) b.Append(P($"{k}: {v}", bold: k == "Note"));
            b.Append(P(""));
            foreach (var para in x.Body.Split('\n')) b.Append(P(para));
            foreach (var (title, list) in Groups(x))
            {
                b.Append(P(title, bold: true, size: 28));
                foreach (var src in list)
                    b.Append(P($"[{src.Number}] {src.Title} ({src.Key})", bold: true))
                     .Append(P(string.Join("\n", src.Fields.Select(f => $"{f.Name}: {f.Value}"))));
            }
            Part("word/document.xml", b.Append("<w:sectPr/></w:body></w:document>").ToString());
        }
        File.Move(tmp, path, true);
    }

    /// <summary>One paragraph; a line break inside stays a line break. Characters XML cannot hold (control bytes in
    /// device data) are left out.</summary>
    static string P(string text, bool bold = false, int size = 0)
    {
        var props = (bold ? "<w:b/>" : "") + (size > 0 ? $"<w:sz w:val=\"{size}\"/>" : "");
        var runs = text.Split('\n').Select(l => $"<w:t xml:space=\"preserve\">{SecurityElement.Escape(new string([.. l.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))]))}</w:t>");
        return $"<w:p><w:r>{(props != "" ? $"<w:rPr>{props}</w:rPr>" : "")}{string.Join("<w:br/>", runs)}</w:r></w:p>";
    }
}
