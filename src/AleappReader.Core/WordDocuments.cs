using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace AleappReader.Core;

/// <summary>A document as a page LEXIS wrote: escaped HTML, no scripts, no links, the pictures as files beside it.</summary>
public sealed record DocumentPage(string Html, IReadOnlyList<(string Name, byte[] Bytes)> Pictures);

/// <summary>
/// Word (.doc, .docx) and OpenDocument text (.odt) files read by LEXIS itself, with no Office and no new package: their
/// text (the content index, the AI), their properties (the document's own claims) and a page for the viewer. Not the
/// document's page layout: "Open with default program" shows it as its program does.
/// </summary>
public static partial class WordDocuments
{
    public const long MaxBytes = 256L << 20;
    static readonly Encoding Ansi;

    static WordDocuments()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Ansi = Encoding.GetEncoding(1252);
    }

    public static bool IsDocument(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".doc" or ".dot" or ".docx" or ".docm" or ".dotx" or ".dotm" or ".odt" or ".ott";

    /// <summary>The file's bytes, up to <see cref="MaxBytes"/>.</summary>
    public static byte[] ReadAll(Stream s) => EvidenceOrigin.ReadCapped(s, MaxBytes, "too large");

    static InvalidDataException Damaged() => new("damaged file");
    static int I32(byte[] b, long at) => at >= 0 && at + 4 <= b.Length ? BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan((int)at)) : throw Damaged();
    static uint U32(byte[] b, long at) => (uint)I32(b, at);
    static ushort U16(byte[] b, long at) => at >= 0 && at + 2 <= b.Length ? BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan((int)at)) : throw Damaged();
    static long I64(byte[] b, long at) => at >= 0 && at + 8 <= b.Length ? BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan((int)at)) : throw Damaged();
    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    static ZipArchive? Zip(byte[] b) => b is [0x50, 0x4B, 0x03, 0x04, ..] ? new ZipArchive(new MemoryStream(b), ZipArchiveMode.Read) : null;

    /// <summary>An XML part of the package. No DTDs or external entities: the file is untrusted.</summary>
    static XDocument? Xml(ZipArchive z, string name)
    {
        if (z.GetEntry(name) is not { } e) return null;
        using (var d = e.Open())
        using (var dr = XmlReader.Create(d, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            StructuredValue.CheckDepth(dr); // a part nested past any document's depth would overflow the stack of whoever walks it
        using var s = e.Open();
        using var r = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }

    // ---------------------------------------------------------------- Word 97-2003 (.doc): compound file, piece table

    /// <summary>The text of a Word 97-2003 document, read from its piece table: paragraphs a line each, a table's cells
    /// separated by tabs and its rows a line each, a field's result without its code. Null for a compound file that is not
    /// a Word document (Excel, PowerPoint…). Encrypted or damaged documents throw, saying so.</summary>
    public static string? DocText(byte[] bytes)
    {
        var c = new Cfb(bytes);
        if (c.Stream("WordDocument") is not { } wd) return null;
        if (U16(wd, 0) != 0xA5EC) throw new InvalidDataException("a Word document older than Word 97, not read");
        var flags = U16(wd, 0x0A);
        if ((flags & 0x0100) != 0) throw new InvalidDataException("encrypted document");
        var table = c.Stream((flags & 0x0200) != 0 ? "1Table" : "0Table") ?? throw Damaged();
        return PieceText(wd, table);
    }

    static string PieceText(byte[] wd, byte[] table)
    {
        long clx = I32(wd, 0x1A2), end = clx + I32(wd, 0x1A6);
        if (end <= clx || end > table.Length) throw Damaged();
        var i = clx;
        while (i < end && table[i] == 0x01) i += 3 + U16(table, i + 1); // property modifiers before the pieces
        if (i >= end || table[i] != 0x02) throw Damaged();
        var lcb = I32(table, i + 1);
        var plc = i + 5;
        if (lcb < 4 || plc + lcb > table.Length) throw Damaged();
        var n = (lcb - 4) / 12;
        var sb = new StringBuilder();
        for (var k = 0; k < n; k++)
        {
            long len = I32(table, plc + (k + 1) * 4) - I32(table, plc + k * 4);
            var fc = U32(table, plc + (n + 1) * 4 + k * 8 + 2);
            if (len <= 0) continue;
            if ((fc & 0x40000000) != 0) // 8-bit text
            {
                long at = (fc & 0x3FFFFFFF) / 2;
                if (at + len > wd.Length) throw Damaged();
                sb.Append(Ansi.GetString(wd, (int)at, (int)len));
            }
            else
            {
                if (fc + 2 * len > wd.Length) throw Damaged();
                sb.Append(Encoding.Unicode.GetString(wd, (int)fc, (int)(2 * len)));
            }
        }
        return Clean(sb.ToString());
    }

    static string Clean(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        var fields = new Stack<bool>(); // per open field: true in its code, false in its result
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '\x13') { fields.Push(true); continue; }
            if (ch == '\x14') { if (fields.Count > 0) { fields.Pop(); fields.Push(false); } continue; }
            if (ch == '\x15') { if (fields.Count > 0) fields.Pop(); continue; }
            if (fields.Contains(true)) continue;
            // ponytail: a cell mark followed by the row mark ends the row; an empty last cell reads as the row's end
            if (ch == '\x07') { if (i + 1 < raw.Length && raw[i + 1] == '\x07') { sb.Append('\n'); i++; } else sb.Append('\t'); continue; }
            if (ch is '\r' or '\v' or '\f') { sb.Append('\n'); continue; }
            if (ch == '\x1E') { sb.Append('-'); continue; }
            if (ch < ' ' && ch != '\t') continue; // anchors of pictures and objects, optional hyphens, note marks
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    /// <summary>A compound file (OLE): the streams of its directory, read through its FAT and mini FAT.</summary>
    sealed class Cfb
    {
        static readonly byte[] Magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        readonly byte[] _b;
        readonly int _shift, _miniShift;
        readonly uint _cutoff;
        readonly int[] _fat, _miniFat;
        readonly byte[] _mini;
        readonly List<(string Name, int Type, int Start, long Size)> _dir = [];

        public static bool Is(byte[] b) => b.Length >= 512 && b.AsSpan(0, 8).SequenceEqual(Magic);

        public Cfb(byte[] b)
        {
            if (!Is(b)) throw new InvalidDataException("not a compound file");
            _b = b;
            _shift = U16(b, 0x1E);
            _miniShift = U16(b, 0x20);
            if (_shift is not (9 or 12) || _miniShift != 6) throw Damaged();
            var size = 1 << _shift;
            var fatSectors = new List<int>();
            for (var i = 0; i < 109; i++) if (I32(b, 0x4C + i * 4) is var s and >= 0) fatSectors.Add(s);
            for (int d = I32(b, 0x44), n = 0; d >= 0; n++) // the DIFAT chain, for files over ~7 MB
            {
                if (n > b.Length >> _shift) throw Damaged();
                var at = ((long)d + 1) << _shift;
                for (var i = 0; i < size / 4 - 1; i++) if (I32(b, at + i * 4) is var s and >= 0) fatSectors.Add(s);
                d = I32(b, at + size - 4);
            }
            _fat = new int[fatSectors.Count * size / 4];
            for (var k = 0; k < fatSectors.Count; k++)
            {
                var at = ((long)fatSectors[k] + 1) << _shift;
                if (at + size > b.Length) throw Damaged();
                Buffer.BlockCopy(b, (int)at, _fat, k * size, size);
            }
            _cutoff = U32(b, 0x38);
            var dir = Read(I32(b, 0x30), long.MaxValue);
            for (var k = 0; k + 128 <= dir.Length; k += 128)
            {
                var len = U16(dir, k + 64);
                var name = len is >= 2 and <= 64 ? Encoding.Unicode.GetString(dir, k, len - 2) : "";
                var big = I64(dir, k + 120);
                _dir.Add((name, dir[k + 66], I32(dir, k + 116), _shift == 9 ? big & 0xFFFFFFFF : big));
            }
            if (_dir.Count == 0 || _dir[0].Type != 5) throw Damaged();
            _mini = _dir[0].Size > 0 ? Read(_dir[0].Start, _dir[0].Size) : [];
            var miniFat = Read(I32(b, 0x3C), (long)U32(b, 0x40) << _shift);
            _miniFat = new int[miniFat.Length / 4];
            Buffer.BlockCopy(miniFat, 0, _miniFat, 0, _miniFat.Length * 4);
        }

        /// <summary>A stream by name, null when the file has none.</summary>
        public byte[]? Stream(string name)
        {
            var e = _dir.FirstOrDefault(x => x.Type == 2 && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (e.Name is null) return null;
            if (e.Size > _b.Length) throw Damaged();
            return e.Size < _cutoff ? Chain(_mini, _miniFat, _miniShift, e.Start, e.Size, 0) : Read(e.Start, e.Size);
        }

        byte[] Read(int start, long size) => Chain(_b, _fat, _shift, start, size, 1);

        /// <summary>The sectors of a chain, in order, cut to its size. <paramref name="skip"/>: sectors before the first
        /// (the header of the file).</summary>
        static byte[] Chain(byte[] from, int[] fat, int shift, int start, long size, int skip)
        {
            var o = new MemoryStream();
            for (int s = start, n = 0; s >= 0 && o.Length < size; n++)
            {
                if (n > fat.Length || s >= fat.Length) throw Damaged(); // a loop, or a sector past the table
                var at = ((long)s + skip) << shift;
                if (at >= from.Length) throw Damaged();
                o.Write(from, (int)at, (int)Math.Min(1 << shift, from.Length - at));
                s = fat[s];
            }
            if (size != long.MaxValue && o.Length < size) throw Damaged();
            if (size != long.MaxValue) o.SetLength(size);
            return o.ToArray();
        }
    }

    // ---------------------------------------------------------------- properties

    /// <summary>The properties in the order shown, each with its name in the examiner's language.</summary>
    static (string Key, string Shown)[] Names() =>
    [
        ("Title", Loc.T("Title")), ("Subject", Loc.T("Subject")), ("Author", Loc.T("Author")), ("Last modified by", Loc.T("Last modified by")),
        ("Created", Loc.T("Created")), ("Modified", Loc.T("Modified")), ("Last printed", Loc.T("Last printed")), ("Revision", Loc.T("Revision")),
        ("Application", Loc.T("Application")), ("Company", Loc.T("Company")), ("Template", Loc.T("Template")), ("Pages", Loc.T("Pages")),
        ("Words", Loc.T("Words")), ("Characters", Loc.T("Characters")), ("Total editing time", Loc.T("Total editing time")),
    ];

    /// <summary>The document's properties: title, author, dates… What the document says of itself, written by the
    /// program that saved it or by anyone who edited the file: claims, not findings. Dates as written beside them.</summary>
    public static IReadOnlyList<MediaMetadata.Tag> Metadata(Stream s)
    {
        var bytes = ReadAll(s);
        var d = new Dictionary<string, string>();
        if (Cfb.Is(bytes)) OleProperties(new Cfb(bytes), d);
        else if (Zip(bytes) is { } z)
            using (z)
            {
                if (Xml(z, "docProps/core.xml") is { } core) DocxProperties(core, Xml(z, "docProps/app.xml"), d);
                else if (Xml(z, "meta.xml") is { } meta) OdtProperties(meta, d);
            }
        var group = Loc.T("Document properties (the document's own claims)");
        return [.. Names().Where(n => d.GetValueOrDefault(n.Key) is { Length: > 0 }).Select(n => new MediaMetadata.Tag(group, n.Shown, d[n.Key]))];
    }

    static string Date(DateTimeOffset utc, string raw) => $"{ValueFormatter.ShowTime(utc)} ({Loc.T("as written")}: {raw})";

    /// <summary>An ISO date of a document's XML; one with no time zone is left as written, said so.</summary>
    static string XmlDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        raw = raw.Trim();
        if (!ZoneSuffix().IsMatch(raw)) return $"{raw} ({Loc.T("no time zone in the document")})";
        return DateTimeOffset.TryParse(Fraction().Replace(raw, "$1"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var t)
            ? Date(t, raw) : raw;
    }

    [GeneratedRegex(@"(Z|[+-]\d\d:?\d\d)$")]
    private static partial Regex ZoneSuffix();
    [GeneratedRegex(@"(\.\d{1,7})\d*")]
    private static partial Regex Fraction();

    static string Duration(TimeSpan t) => $"{(long)t.TotalHours}:{t:mm\\:ss}";

    static void DocxProperties(XDocument core, XDocument? app, Dictionary<string, string> d)
    {
        string V(XDocument? x, string name) => x?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        d["Title"] = V(core, "title");
        d["Subject"] = V(core, "subject");
        d["Author"] = V(core, "creator");
        d["Last modified by"] = V(core, "lastModifiedBy");
        d["Created"] = XmlDate(V(core, "created"));
        d["Modified"] = XmlDate(V(core, "modified"));
        d["Last printed"] = XmlDate(V(core, "lastPrinted"));
        d["Revision"] = V(core, "revision");
        d["Application"] = string.Join(" ", new[] { V(app, "Application"), V(app, "AppVersion") }.Where(x => x != ""));
        d["Company"] = V(app, "Company");
        d["Template"] = V(app, "Template");
        d["Pages"] = V(app, "Pages");
        d["Words"] = V(app, "Words");
        d["Characters"] = V(app, "Characters");
        if (int.TryParse(V(app, "TotalTime"), out var min)) d["Total editing time"] = Duration(TimeSpan.FromMinutes(min));
    }

    static void OdtProperties(XDocument meta, Dictionary<string, string> d)
    {
        var m = meta.Root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta");
        string V(string name) => m?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        d["Title"] = V("title");
        d["Subject"] = V("subject");
        d["Author"] = V("initial-creator");
        d["Last modified by"] = V("creator");
        d["Created"] = XmlDate(V("creation-date"));
        d["Modified"] = XmlDate(V("date"));
        d["Last printed"] = XmlDate(V("print-date"));
        d["Revision"] = V("editing-cycles");
        d["Application"] = V("generator");
        d["Template"] = (string?)m?.Elements().FirstOrDefault(e => e.Name.LocalName == "template")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "title") ?? "";
        var stats = m?.Elements().FirstOrDefault(e => e.Name.LocalName == "document-statistic");
        string S(string name) => (string?)stats?.Attributes().FirstOrDefault(a => a.Name.LocalName == name) ?? "";
        d["Pages"] = S("page-count");
        d["Words"] = S("word-count");
        d["Characters"] = S("character-count");
        try { if (V("editing-duration") is { Length: > 0 } t) d["Total editing time"] = Duration(XmlConvert.ToTimeSpan(t)); }
        catch (FormatException) { d["Total editing time"] = V("editing-duration"); }
    }

    readonly record struct FileTime(long Value);

    static void OleProperties(Cfb c, Dictionary<string, string> d)
    {
        string Str(object v) => v switch
        {
            string s => s,
            FileTime t when t.Value > 0 => Ole(t),
            FileTime => "",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
        };
        if (c.Stream("\u0005SummaryInformation") is { } si)
            foreach (var (pid, v) in PropertySet(si))
                switch (pid)
                {
                    case 2: d["Title"] = Str(v); break;
                    case 3: d["Subject"] = Str(v); break;
                    case 4: d["Author"] = Str(v); break;
                    case 7: d["Template"] = Str(v); break;
                    case 8: d["Last modified by"] = Str(v); break;
                    case 9: d["Revision"] = Str(v); break;
                    case 10 when v is FileTime t: d["Total editing time"] = Duration(TimeSpan.FromTicks(t.Value)); break;
                    case 11: d["Last printed"] = Str(v); break;
                    case 12: d["Created"] = Str(v); break;
                    case 13: d["Modified"] = Str(v); break;
                    case 14: d["Pages"] = Str(v); break;
                    case 15: d["Words"] = Str(v); break;
                    case 16: d["Characters"] = Str(v); break;
                    case 18: d["Application"] = Str(v); break;
                }
        if (c.Stream("\u0005DocumentSummaryInformation") is { } dsi)
            foreach (var (pid, v) in PropertySet(dsi))
                if (pid == 15) d["Company"] = Str(v);
    }

    static string Ole(FileTime t)
    {
        try { return Date(new DateTimeOffset(DateTime.FromFileTimeUtc(t.Value)), $"FILETIME {t.Value}"); }
        catch (ArgumentOutOfRangeException) { return $"FILETIME {t.Value}"; }
    }

    /// <summary>The properties of the first section of an OLE property set: strings, numbers and FILETIMEs.</summary>
    static List<(uint Pid, object Value)> PropertySet(byte[] s)
    {
        List<(uint, object)> list = [];
        if (s.Length < 48 || U16(s, 0) != 0xFFFE) return list;
        long off = U32(s, 44);
        var count = Math.Min(U32(s, off + 4), 1024u);
        var cp = Ansi;
        var props = Enumerable.Range(0, (int)count).Select(i => (Pid: U32(s, off + 8 + i * 8), At: off + U32(s, off + 12 + i * 8))).ToList();
        foreach (var (pid, at) in props) // the code page first: the strings are written in it
            if (pid == 1 && U16(s, at) == 2)
                try { var n = U16(s, at + 4); cp = n == 1200 ? Encoding.Unicode : Encoding.GetEncoding(n); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException) { }
        foreach (var (pid, at) in props)
        {
            object? v = U16(s, at) switch
            {
                2 => (short)U16(s, at + 4),
                3 => I32(s, at + 4),
                0x13 => U32(s, at + 4),
                0x1E => Text(s, at + 8, U32(s, at + 4), cp),
                0x1F => Text(s, at + 8, U32(s, at + 4) * 2L, Encoding.Unicode),
                0x40 => new FileTime(I64(s, at + 4)),
                _ => null,
            };
            if (v is not null && pid != 1) list.Add((pid, v));
        }
        return list;
    }

    static string Text(byte[] s, long at, long len, Encoding enc) =>
        at + len <= s.Length ? enc.GetString(s, (int)at, (int)len).TrimEnd('\0').Trim() : throw Damaged();

    // ---------------------------------------------------------------- the page for the viewer

    /// <summary>The document as a page: headings, paragraphs, bold/italic/underline, tables, line breaks and pictures,
    /// then headers, footers, notes and comments. A .doc shows its text, a paragraph a line.</summary>
    public static DocumentPage Page(Stream s)
    {
        var bytes = ReadAll(s);
        var p = new Writer();
        if (Cfb.Is(bytes))
        {
            var text = DocText(bytes) ?? throw new InvalidDataException(Loc.T("not a Word document"));
            foreach (var line in text.Split('\n')) p.H.Append("<p>").Append(E(line)).Append("</p>\n");
        }
        else
        {
            using var z = Zip(bytes) ?? throw new InvalidDataException(Loc.T("not a Word or OpenDocument text document"));
            if (z.GetEntry("word/document.xml") is not null) new Docx(z, p).Write();
            else if (z.GetEntry("content.xml") is not null) new Odt(z, p).Write();
            else throw new InvalidDataException(Loc.T("not a Word or OpenDocument text document"));
        }
        return new($$"""
            <!doctype html><html><head><meta charset="utf-8"><style>
            body{font-family:"Segoe UI",Arial,sans-serif;font-size:14px;margin:12px 24px;line-height:1.45;color:#111;background:#fff}
            p,li,td{white-space:pre-wrap} p{margin:0 0 .45em;min-height:1em}
            table{border-collapse:collapse;margin:.5em 0} td{border:1px solid #bbb;padding:3px 6px;vertical-align:top}
            img{max-width:100%} del{color:#a00} .pic{color:#777}
            .lexis{background:#fff4d6;border:1px solid #e0c070;padding:6px 10px;margin-bottom:14px;font-size:12px}
            h2.part{border-top:1px solid #ccc;padding-top:8px;margin-top:24px;font-size:14px;color:#555} .note{margin:.3em 0}
            </style></head><body><div class="lexis">{{E(Loc.T("Shown by LEXIS from the document's own content: not its page layout. “Open with default program” shows it as its program does."))}}</div>
            {{p.H}}</body></html>
            """, p.Pictures);
    }

    sealed class Writer
    {
        public readonly StringBuilder H = new();
        public readonly List<(string, byte[])> Pictures = [];
        readonly Dictionary<string, string> _named = new(StringComparer.Ordinal);

        public void Part(string title) => H.Append("<h2 class=\"part\">").Append(E(title)).Append("</h2>\n");

        /// <summary>A picture of the package, as a file beside the page; one the browser cannot show (EMF, WMF…) by name.</summary>
        public void Picture(ZipArchive z, string entry)
        {
            if (!_named.TryGetValue(entry, out var name))
            {
                name = "";
                var ext = Path.GetExtension(entry).ToLowerInvariant();
                if (z.GetEntry(entry) is { Length: <= 32 << 20 } e && ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp")
                {
                    using var s = e.Open();
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    name = $"p{Pictures.Count + 1}{ext}";
                    Pictures.Add((name, ms.ToArray()));
                }
                _named[entry] = name;
            }
            if (name == "") H.Append("<span class=\"pic\">[").Append(E(Loc.T("picture"))).Append(": ").Append(E(Path.GetFileName(entry))).Append("]</span>");
            else H.Append("<img src=\"").Append(name).Append("\" alt=\"\">");
        }
    }

    /// <summary>A path of the package from a part's folder and a relationship's target.</summary>
    static string Resolve(string dir, string target)
    {
        if (target.StartsWith('/')) return target[1..];
        var parts = dir.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var s in target.Split('/'))
            if (s == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (s is not ("." or "")) parts.Add(s);
        return string.Join('/', parts);
    }

    static bool On(XElement? x, XName val) => x is not null && (string?)x.Attribute(val) is null or not ("0" or "false" or "off" or "none");

    sealed class Docx(ZipArchive z, Writer p)
    {
        static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main",
            R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
            A = "http://schemas.openxmlformats.org/drawingml/2006/main", V = "urn:schemas-microsoft-com:vml",
            Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        Dictionary<string, string> _rels = [];

        XElement? Open(string part)
        {
            var dir = part[..(part.LastIndexOf('/') + 1)];
            _rels = [];
            foreach (var r in Xml(z, dir + "_rels/" + part[dir.Length..] + ".rels")?.Root?.Elements(Rel + "Relationship") ?? [])
                if ((string?)r.Attribute("Id") is { } id && (string?)r.Attribute("Target") is { } t && (string?)r.Attribute("TargetMode") != "External")
                    _rels[id] = Resolve(dir, t);
            return Xml(z, part)?.Root;
        }

        public void Write()
        {
            Blocks(Open("word/document.xml")?.Element(W + "body"));
            var parts = z.Entries.Select(e => e.FullName).Where(n => Regex.IsMatch(n, @"^word/(header|footer)\d*\.xml$")).Order(StringComparer.Ordinal).ToList();
            foreach (var part in parts)
            {
                p.Part($"{(part.Contains("header") ? Loc.T("Header") : Loc.T("Footer"))} ({Path.GetFileNameWithoutExtension(part)})");
                Blocks(Open(part));
            }
            foreach (var (part, el, title) in new[] { ("word/footnotes.xml", "footnote", Loc.T("Footnotes")), ("word/endnotes.xml", "endnote", Loc.T("Endnotes")) })
                if (Open(part)?.Elements(W + el).Where(n => n.Attribute(W + "type") is null).ToList() is { Count: > 0 } notes)
                {
                    p.Part(title);
                    foreach (var n in notes)
                    {
                        p.H.Append("<div class=\"note\"><sup>[").Append(E((string?)n.Attribute(W + "id"))).Append("]</sup>");
                        Blocks(n);
                        p.H.Append("</div>\n");
                    }
                }
            if (Open("word/comments.xml")?.Elements(W + "comment").ToList() is { Count: > 0 } comments)
            {
                p.Part(Loc.T("Comments"));
                foreach (var c in comments)
                {
                    p.H.Append("<div class=\"note\"><b>[c").Append(E((string?)c.Attribute(W + "id"))).Append("] ").Append(E((string?)c.Attribute(W + "author")))
                     .Append(" · ").Append(E(XmlDate((string?)c.Attribute(W + "date")))).Append("</b>");
                    Blocks(c);
                    p.H.Append("</div>\n");
                }
            }
        }

        void Blocks(XElement? e)
        {
            foreach (var x in e?.Elements() ?? [])
                if (x.Name == W + "p") Para(x);
                else if (x.Name == W + "tbl") Table(x);
                else if (x.Name == W + "sdt") Blocks(x.Element(W + "sdtContent"));
                else if (x.Name == W + "customXml" || x.Name == W + "ins") Blocks(x);
        }

        void Para(XElement x)
        {
            var style = (string?)x.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val") ?? "";
            var h = Regex.Match(style, @"^[Hh]eading([1-6])$");
            var tag = style == "Title" ? "h1" : h.Success ? "h" + h.Groups[1].Value : "p";
            p.H.Append('<').Append(tag).Append('>');
            if (x.Element(W + "pPr")?.Element(W + "numPr") is not null) p.H.Append("• ");
            Inline(x, false);
            p.H.Append("</").Append(tag).Append(">\n");
        }

        void Inline(XElement e, bool deleted)
        {
            foreach (var x in e.Elements())
                if (x.Name == W + "r") Run(x, deleted);
                else if (x.Name == W + "del") Inline(x, true);
                else if (x.Name == W + "sdt") Inline(x.Element(W + "sdtContent") ?? x, deleted);
                else if (x.Name.Namespace == W && x.Name.LocalName is "hyperlink" or "ins" or "smartTag" or "fldSimple" or "customXml" or "sdtContent") Inline(x, deleted);
        }

        void Run(XElement r, bool deleted)
        {
            var pr = r.Element(W + "rPr");
            string[] tags = [.. new[] { (On(pr?.Element(W + "b"), W + "val"), "b"), (On(pr?.Element(W + "i"), W + "val"), "i"),
                                        (On(pr?.Element(W + "u"), W + "val"), "u"), (On(pr?.Element(W + "strike"), W + "val"), "s"), (deleted, "del") }
                                .Where(t => t.Item1).Select(t => t.Item2)];
            foreach (var t in tags) p.H.Append('<').Append(t).Append('>');
            foreach (var x in r.Elements())
                switch (x.Name.LocalName)
                {
                    case "t" or "delText": p.H.Append(E(x.Value)); break;
                    case "tab": p.H.Append('\t'); break;
                    case "br" or "cr": p.H.Append("<br>"); break;
                    case "noBreakHyphen": p.H.Append('-'); break;
                    case "footnoteReference" or "endnoteReference": p.H.Append("<sup>[").Append(E((string?)x.Attribute(W + "id"))).Append("]</sup>"); break;
                    case "commentReference": p.H.Append("<sup>[c").Append(E((string?)x.Attribute(W + "id"))).Append("]</sup>"); break;
                    case "drawing" or "pict" or "object": Pictures(x); break;
                    case "AlternateContent": Pictures(x.Elements().FirstOrDefault()); break; // the first choice; the others are its fallbacks
                }
            foreach (var t in tags.AsEnumerable().Reverse()) p.H.Append("</").Append(t).Append('>');
        }

        void Pictures(XElement? x)
        {
            foreach (var id in x?.Descendants(A + "blip").Select(b => (string?)b.Attribute(R + "embed"))
                         .Concat(x.Descendants(V + "imagedata").Select(b => (string?)b.Attribute(R + "id"))) ?? [])
                if (id is not null && _rels.TryGetValue(id, out var target)) p.Picture(z, target);
        }

        void Table(XElement t)
        {
            p.H.Append("<table>\n");
            foreach (var tr in t.Elements(W + "tr"))
            {
                p.H.Append("<tr>");
                foreach (var tc in tr.Elements(W + "tc"))
                {
                    var span = (string?)tc.Element(W + "tcPr")?.Element(W + "gridSpan")?.Attribute(W + "val");
                    p.H.Append(span is { } s && int.TryParse(s, out var n) && n > 1 ? $"<td colspan=\"{n}\">" : "<td>");
                    Blocks(tc);
                    p.H.Append("</td>");
                }
                p.H.Append("</tr>\n");
            }
            p.H.Append("</table>\n");
        }
    }

    sealed class Odt(ZipArchive z, Writer p)
    {
        static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0", Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0",
            Tbl = "urn:oasis:names:tc:opendocument:xmlns:table:1.0", Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0",
            Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0", Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0",
            XLink = "http://www.w3.org/1999/xlink", Dc = "http://purl.org/dc/elements/1.1/";
        readonly Dictionary<string, string[]> _styles = [];
        readonly List<(string Mark, XElement Body)> _notes = [];
        readonly List<XElement> _comments = [];

        void Styles(XElement? root)
        {
            foreach (var s in root?.Descendants(Style + "style") ?? [])
                if ((string?)s.Attribute(Style + "name") is { } name && s.Element(Style + "text-properties") is { } tp)
                    _styles[name] = [.. new[] { ((string?)tp.Attribute(Fo + "font-weight") == "bold", "b"), ((string?)tp.Attribute(Fo + "font-style") == "italic", "i"),
                                                ((string?)tp.Attribute(Style + "text-underline-style") is { } u && u != "none", "u") }
                                       .Where(t => t.Item1).Select(t => t.Item2)];
        }

        public void Write()
        {
            var styles = Xml(z, "styles.xml")?.Root;
            var content = Xml(z, "content.xml")?.Root;
            Styles(styles);
            Styles(content?.Element(Office + "automatic-styles"));
            Blocks(content?.Element(Office + "body")?.Element(Office + "text"));
            foreach (var mp in styles?.Descendants(Style + "master-page") ?? [])
                foreach (var hf in mp.Elements().Where(e => e.Name.LocalName is "header" or "footer" or "header-first" or "footer-first" or "header-left" or "footer-left"))
                    if (hf.Descendants(Text + "p").Any(x => x.Value.Trim() != "") || hf.Descendants(Text + "h").Any())
                    {
                        p.Part($"{(hf.Name.LocalName.StartsWith("header") ? Loc.T("Header") : Loc.T("Footer"))} ({(string?)mp.Attribute(Style + "name")})");
                        Blocks(hf);
                    }
            if (_notes.Count > 0)
            {
                p.Part(Loc.T("Footnotes"));
                for (var i = 0; i < _notes.Count; i++) // a note can hold notes: the list grows as it is written
                {
                    p.H.Append("<div class=\"note\"><sup>[").Append(E(_notes[i].Mark)).Append("]</sup>");
                    Blocks(_notes[i].Body);
                    p.H.Append("</div>\n");
                }
            }
            if (_comments.Count > 0)
            {
                p.Part(Loc.T("Comments"));
                for (var i = 0; i < _comments.Count; i++)
                {
                    var c = _comments[i];
                    p.H.Append("<div class=\"note\"><b>[c").Append(i + 1).Append("] ").Append(E(c.Element(Dc + "creator")?.Value))
                     .Append(" · ").Append(E(XmlDate(c.Element(Dc + "date")?.Value))).Append("</b>");
                    Blocks(c);
                    p.H.Append("</div>\n");
                }
            }
        }

        void Blocks(XElement? e)
        {
            foreach (var x in e?.Elements() ?? [])
            {
                if (x.Name == Text + "h")
                {
                    var n = Math.Clamp((int?)x.Attribute(Text + "outline-level") ?? 1, 1, 6);
                    Para(x, "h" + n);
                }
                else if (x.Name == Text + "p") Para(x, "p");
                else if (x.Name == Text + "list")
                {
                    p.H.Append("<ul>\n");
                    foreach (var li in x.Elements().Where(i => i.Name == Text + "list-item" || i.Name == Text + "list-header"))
                    {
                        p.H.Append("<li>");
                        Blocks(li);
                        p.H.Append("</li>\n");
                    }
                    p.H.Append("</ul>\n");
                }
                else if (x.Name == Tbl + "table") Table(x);
                else if (x.Name == Text + "tracked-changes" || x.Name.LocalName is "sequence-decls" or "variable-decls" or "user-field-decls" or "forms") { }
                else Blocks(x); // sections, indexes, frames' text boxes
            }
        }

        void Para(XElement x, string tag)
        {
            p.H.Append('<').Append(tag).Append('>');
            Styled(x);
            p.H.Append("</").Append(tag).Append(">\n");
        }

        void Styled(XElement x)
        {
            var tags = (string?)x.Attribute(Text + "style-name") is { } s && _styles.TryGetValue(s, out var t) ? t : [];
            foreach (var tag in tags) p.H.Append('<').Append(tag).Append('>');
            Inline(x);
            foreach (var tag in tags.AsEnumerable().Reverse()) p.H.Append("</").Append(tag).Append('>');
        }

        void Inline(XElement e)
        {
            foreach (var node in e.Nodes())
                if (node is XText t) p.H.Append(E(t.Value));
                else if (node is XElement x)
                    switch (x.Name.LocalName)
                    {
                        case "span" when x.Name == Text + "span": Styled(x); break;
                        case "s": p.H.Append(' ', Math.Clamp((int?)x.Attribute(Text + "c") ?? 1, 1, 1000)); break;
                        case "tab": p.H.Append('\t'); break;
                        case "line-break": p.H.Append("<br>"); break;
                        case "note" when x.Name == Text + "note":
                            var mark = x.Element(Text + "note-citation")?.Value ?? "";
                            p.H.Append("<sup>[").Append(E(mark)).Append("]</sup>");
                            if (x.Element(Text + "note-body") is { } body) _notes.Add((mark, body));
                            break;
                        case "annotation" when x.Name == Office + "annotation":
                            _comments.Add(x);
                            p.H.Append("<sup>[c").Append(_comments.Count).Append("]</sup>");
                            break;
                        case "frame" when x.Name == Draw + "frame":
                            foreach (var img in x.Elements(Draw + "image"))
                                if ((string?)img.Attribute(XLink + "href") is { } href && !href.Contains(':')) p.Picture(z, Resolve("", href));
                            foreach (var box in x.Elements(Draw + "text-box")) Blocks(box);
                            break;
                        case "annotation-end" or "soft-page-break" or "bookmark" or "bookmark-start" or "bookmark-end" or "tracked-changes" or "change" or "change-start" or "change-end": break;
                        default: Inline(x); break; // links (text only), fields, metadata wrappers
                    }
        }

        IEnumerable<XElement> Rows(XElement e) =>
            e.Elements().SelectMany(x => x.Name == Tbl + "table-row" ? [x]
                : x.Name.LocalName is "table-header-rows" or "table-rows" or "table-row-group" ? Rows(x) : []);

        void Table(XElement t)
        {
            p.H.Append("<table>\n");
            foreach (var tr in Rows(t))
            {
                p.H.Append("<tr>");
                foreach (var tc in tr.Elements(Tbl + "table-cell"))
                {
                    var n = (int?)tc.Attribute(Tbl + "number-columns-spanned") ?? 1;
                    p.H.Append(n > 1 ? $"<td colspan=\"{n}\">" : "<td>");
                    Blocks(tc);
                    p.H.Append("</td>");
                }
                p.H.Append("</tr>\n");
            }
            p.H.Append("</table>\n");
        }
    }
}
