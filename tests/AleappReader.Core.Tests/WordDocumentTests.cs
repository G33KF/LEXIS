using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AleappReader.Core.Tests;

public class WordDocumentTests
{
    static readonly string Claims = "Document properties (the document's own claims)";

    static MemoryStream Package(params (string Name, string Text)[] parts)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, text) in parts)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }
        ms.Position = 0;
        return ms;
    }

    const string Wns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";

    static MemoryStream Docx() => Package(
        ("word/document.xml", $"""
            <w:document {Wns}><w:body>
            <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Plan</w:t></w:r></w:p>
            <w:p><w:r><w:rPr><w:b/></w:rPr><w:t>bold</w:t></w:r><w:r><w:rPr><w:b w:val="0"/></w:rPr><w:t xml:space="preserve"> &lt;script&gt;x&lt;/script&gt;</w:t></w:r>
              <w:hyperlink r:id="rLink"><w:r><w:t>link</w:t></w:r></w:hyperlink><w:r><w:footnoteReference w:id="1"/></w:r>
              <w:del><w:r><w:delText>gone</w:delText></w:r></w:del><w:r><w:br/><w:t>next</w:t></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>b</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            <w:p><w:r><w:drawing><a:blip r:embed="rPic"/></w:drawing></w:r><w:r><w:drawing><a:blip r:embed="rEmf"/></w:drawing></w:r></w:p>
            </w:body></w:document>
            """),
        ("word/_rels/document.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
            <Relationship Id="rPic" Target="media/image1.png"/><Relationship Id="rEmf" Target="media/image2.emf"/>
            <Relationship Id="rLink" Target="http://example.invalid/" TargetMode="External"/></Relationships>
            """),
        ("word/media/image1.png", "PNG"), ("word/media/image2.emf", "EMF"),
        ("word/header1.xml", $"<w:hdr {Wns}><w:p><w:r><w:t>Top of page</w:t></w:r></w:p></w:hdr>"),
        ("word/footnotes.xml", $"""<w:footnotes {Wns}><w:footnote w:type="separator" w:id="-1"><w:p><w:r><w:t>sep</w:t></w:r></w:p></w:footnote><w:footnote w:id="1"><w:p><w:r><w:t>A note</w:t></w:r></w:p></w:footnote></w:footnotes>"""),
        ("word/comments.xml", $"""<w:comments {Wns}><w:comment w:id="0" w:author="Reviewer" w:date="2024-05-06T07:08:09Z"><w:p><w:r><w:t>Check this</w:t></w:r></w:p></w:comment></w:comments>"""),
        ("docProps/core.xml", """
            <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/">
            <dc:title>Plan</dc:title><dc:creator>Author A</dc:creator><cp:lastModifiedBy>Editor B</cp:lastModifiedBy>
            <dcterms:created>2024-01-02T03:04:05Z</dcterms:created><cp:revision>7</cp:revision></cp:coreProperties>
            """),
        ("docProps/app.xml", """<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>Microsoft Office Word</Application><AppVersion>16.0000</AppVersion><Company>Acme</Company><Pages>2</Pages><TotalTime>75</TotalTime></Properties>"""));

    [Fact]
    public void A_docx_is_shown_as_escaped_html_with_its_pictures_notes_and_comments_and_no_links()
    {
        var page = WordDocuments.Page(Docx());
        Assert.Contains("<h1>Plan</h1>", page.Html);
        Assert.Contains("<b>bold</b>", page.Html);
        Assert.Contains("&lt;script&gt;", page.Html);
        Assert.DoesNotContain("<script", page.Html);
        Assert.DoesNotContain("<a ", page.Html);
        Assert.Contains("link<sup>[1]</sup>", page.Html);
        Assert.Contains("<del>gone</del><br>next", page.Html);
        Assert.Contains("<td>", page.Html);
        Assert.Contains("<img src=\"p1.png\"", page.Html);
        Assert.Contains("[picture: image2.emf]", page.Html); // a picture the browser cannot show, by name
        Assert.Equal(["p1.png"], page.Pictures.Select(p => p.Name));
        Assert.Contains("Top of page", page.Html);
        Assert.Contains("A note", page.Html);
        Assert.DoesNotContain("sep", page.Html);
        Assert.Contains("Check this", page.Html);
        Assert.Contains("Reviewer", page.Html);
        Assert.Contains("not its page layout", page.Html);
    }

    [Fact]
    public void A_docx_says_what_it_claims_of_itself_with_the_dates_as_written()
    {
        var tags = WordDocuments.Metadata(Docx());
        Assert.All(tags, t => Assert.Equal(Claims, t.Group));
        var d = tags.ToDictionary(t => t.Name, t => t.Value);
        Assert.Equal("Plan", d["Title"]);
        Assert.Equal("Author A", d["Author"]);
        Assert.Equal("Editor B", d["Last modified by"]);
        Assert.Equal("7", d["Revision"]);
        Assert.Equal("Microsoft Office Word 16.0000", d["Application"]);
        Assert.Equal("Acme", d["Company"]);
        Assert.Equal("1:15:00", d["Total editing time"]);
        Assert.Contains("(as written: 2024-01-02T03:04:05Z)", d["Created"]);
        Assert.Equal(["Title", "Author", "Last modified by", "Created", "Revision", "Application", "Company", "Pages", "Total editing time"], tags.Select(t => t.Name));
    }

    [Fact]
    public void An_odt_is_shown_with_its_styles_tables_notes_and_its_zoneless_dates_left_as_written()
    {
        const string ns = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\"";
        MemoryStream Odt() => Package(
            ("mimetype", "application/vnd.oasis.opendocument.text"),
            ("content.xml", $"""
                <office:document-content {ns}><office:automatic-styles><style:style style:name="T1" style:family="text"><style:text-properties fo:font-weight="bold"/></style:style></office:automatic-styles>
                <office:body><office:text><text:tracked-changes><text:changed-region><text:deletion><text:p>removed</text:p></text:deletion></text:changed-region></text:tracked-changes>
                <text:h text:outline-level="2">Title</text:h>
                <text:p>a<text:s text:c="2"/><text:span text:style-name="T1">strong</text:span><text:tab/>&lt;b&gt;<text:note><text:note-citation>1</text:note-citation><text:note-body><text:p>Note text</text:p></text:note-body></text:note><text:line-break/>end</text:p>
                <table:table><table:table-row><table:table-cell><text:p>c1</text:p></table:table-cell><table:table-cell><text:p>c2</text:p></table:table-cell></table:table-row></table:table>
                <text:p><draw:frame><draw:image xlink:href="Pictures/x.jpg"/></draw:frame><draw:frame><draw:image xlink:href="http://example.invalid/y.png"/></draw:frame></text:p>
                </office:text></office:body></office:document-content>
                """),
            ("Pictures/x.jpg", "JPG"),
            ("meta.xml", $"""<office:document-meta {ns}><office:meta><meta:initial-creator>Author A</meta:initial-creator><dc:creator>Editor B</dc:creator><meta:creation-date>2024-01-02T03:04:05.123456789</meta:creation-date><dc:date>2024-02-03T04:05:06Z</dc:date><meta:editing-duration>PT1H2M3S</meta:editing-duration><meta:document-statistic meta:page-count="3" meta:word-count="40"/></office:meta></office:document-meta>"""));

        var page = WordDocuments.Page(Odt());
        Assert.Contains("<h2>Title</h2>", page.Html);
        Assert.Contains("a  <b>strong</b>\t&lt;b&gt;<sup>[1]</sup><br>end", page.Html);
        Assert.Contains("<td><p>c1</p>\n</td>", page.Html);
        Assert.Contains("Note text", page.Html);
        Assert.DoesNotContain("removed", page.Html);
        Assert.Equal(["p1.jpg"], page.Pictures.Select(p => p.Name));
        Assert.DoesNotContain("example.invalid", page.Html);

        var d = WordDocuments.Metadata(Odt()).ToDictionary(t => t.Name, t => t.Value);
        Assert.Equal("Author A", d["Author"]);
        Assert.Equal("Editor B", d["Last modified by"]);
        Assert.Equal("2024-01-02T03:04:05.123456789 (no time zone in the document)", d["Created"]);
        Assert.Contains("(as written: 2024-02-03T04:05:06Z)", d["Modified"]);
        Assert.Equal("1:02:03", d["Total editing time"]);
        Assert.Equal("3", d["Pages"]);
    }

    // ---------------------------------------------------------------- Word 97-2003

    /// <summary>A compound file of 512-byte sectors: the streams under 4096 bytes in the mini stream, the others in sectors.</summary>
    static byte[] Cfb(params (string Name, byte[] Data)[] streams)
    {
        const int S = 512;
        static void I(byte[] b, int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);
        var mini = new MemoryStream();
        var miniFat = new List<int>();
        var fat = new List<int> { -3, -2, -2 }; // sector 0 the FAT, 1 the directory, 2 the mini FAT
        var sectors = new List<byte[]>();
        int Chain(List<int> table, int count)
        {
            var start = table.Count;
            for (var j = 0; j < count; j++) table.Add(j == count - 1 ? -2 : start + j + 1);
            return start;
        }
        int Add(byte[] d)
        {
            var count = Math.Max(1, (d.Length + S - 1) / S);
            var start = Chain(fat, count);
            for (var j = 0; j < count; j++) { var s = new byte[S]; d.AsSpan(j * S, Math.Min(S, d.Length - j * S)).CopyTo(s); sectors.Add(s); }
            return start;
        }
        var starts = new Dictionary<string, int>();
        foreach (var (name, d) in streams.Where(x => x.Data.Length < 4096))
        {
            var count = Math.Max(1, (d.Length + 63) / 64);
            starts[name] = Chain(miniFat, count);
            mini.Write(d);
            mini.Write(new byte[count * 64 - d.Length]);
        }
        var miniStart = Add(mini.ToArray());
        foreach (var (name, d) in streams.Where(x => x.Data.Length >= 4096)) starts[name] = Add(d);

        byte[] Ints(List<int> v) { var b = new byte[S]; for (var i = 0; i < S / 4; i++) I(b, i * 4, i < v.Count ? v[i] : -1); return b; }
        var dir = new byte[S];
        void Entry(int k, string name, int type, int start, int size)
        {
            var n = Encoding.Unicode.GetBytes(name + "\0");
            n.CopyTo(dir, k * 128);
            BinaryPrimitives.WriteUInt16LittleEndian(dir.AsSpan(k * 128 + 64), (ushort)n.Length);
            dir[k * 128 + 66] = (byte)type;
            I(dir, k * 128 + 68, -1); I(dir, k * 128 + 72, -1); I(dir, k * 128 + 76, -1);
            I(dir, k * 128 + 116, start);
            I(dir, k * 128 + 120, size);
        }
        Entry(0, "Root Entry", 5, miniStart, (int)mini.Length);
        for (var k = 0; k < streams.Length; k++) Entry(k + 1, streams[k].Name, 2, starts[streams[k].Name], streams[k].Data.Length);

        var h = new byte[S];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(h, 0);
        h[0x18] = 0x3E; h[0x1A] = 3; h[0x1C] = 0xFE; h[0x1D] = 0xFF; h[0x1E] = 9; h[0x20] = 6;
        I(h, 0x2C, 1); I(h, 0x30, 1); I(h, 0x38, 4096); I(h, 0x3C, 2); I(h, 0x40, 1); I(h, 0x44, -2);
        for (var i = 0; i < 109; i++) I(h, 0x4C + i * 4, i == 0 ? 0 : -1);
        return [.. h, .. Ints(fat), .. dir, .. Ints(miniFat), .. sectors.SelectMany(s => s)];
    }

    static byte[] Doc(bool encrypted = false)
    {
        var wd = new byte[4096];
        BinaryPrimitives.WriteUInt16LittleEndian(wd, 0xA5EC);
        BinaryPrimitives.WriteUInt16LittleEndian(wd.AsSpan(0x0A), (ushort)(0x0200 | (encrypted ? 0x0100 : 0))); // the 1Table, encrypted or not
        var unicode = "Title\r\x13 HYPERLINK \"http://x\" \x14link\x15 end\ra\u0007b\u0007\u0007x\u0001y\r";
        Encoding.Unicode.GetBytes(unicode).CopyTo(wd, 0x800);
        var ansi = Encoding.Latin1.GetBytes("caf\xe9\r");
        ansi.CopyTo(wd, 0xA00);
        var clx = new byte[1 + 4 + 3 * 4 + 2 * 8];
        clx[0] = 0x02;
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(1), 3 * 4 + 2 * 8);
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(5), 0);
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(9), unicode.Length);
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(13), unicode.Length + ansi.Length);
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(17 + 2), 0x800);
        BinaryPrimitives.WriteInt32LittleEndian(clx.AsSpan(25 + 2), 0x40000000 | (0xA00 * 2)); // 8-bit text
        var table = new byte[200];
        clx.CopyTo(table, 0);
        BinaryPrimitives.WriteInt32LittleEndian(wd.AsSpan(0x1A2), 0);
        BinaryPrimitives.WriteInt32LittleEndian(wd.AsSpan(0x1A6), clx.Length);

        // SummaryInformation: code page, title, author, created, pages
        var si = new byte[300];
        BinaryPrimitives.WriteUInt16LittleEndian(si, 0xFFFE);
        BinaryPrimitives.WriteInt32LittleEndian(si.AsSpan(24), 1);
        BinaryPrimitives.WriteInt32LittleEndian(si.AsSpan(44), 48);
        var props = new (int Pid, byte[] Value)[]
        {
            (1, [2, 0, 0, 0, 0xE4, 0x04, 0, 0]),
            (2, [0x1E, 0, 0, 0, 7, 0, 0, 0, .. "Report\0"u8, 0]),
            (4, [0x1E, 0, 0, 0, 11, 0, 0, 0, .. "Examiner A\0"u8, 0]),
            (12, [0x40, 0, 0, 0, .. BitConverter.GetBytes(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToFileTimeUtc())]),
            (14, [3, 0, 0, 0, 3, 0, 0, 0]),
        };
        BinaryPrimitives.WriteInt32LittleEndian(si.AsSpan(52), props.Length);
        var at = 8 + props.Length * 8;
        for (var i = 0; i < props.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(si.AsSpan(56 + i * 8), props[i].Pid);
            BinaryPrimitives.WriteInt32LittleEndian(si.AsSpan(60 + i * 8), at);
            props[i].Value.CopyTo(si, 48 + at);
            at += (props[i].Value.Length + 3) / 4 * 4;
        }
        return Cfb(("WordDocument", wd), ("1Table", table), ("\u0005SummaryInformation", si));
    }

    [Fact]
    public void A_doc_is_read_from_its_piece_table_the_same_text_for_the_index_the_ai_and_the_viewer()
    {
        var bytes = Doc();
        const string text = "Title\nlink end\na\tb\nxy\ncafé";
        Assert.Equal(text, WordDocuments.DocText(bytes));
        var type = RawFiles.Sniff(bytes);
        Assert.Equal("OLE compound file (also DOC, XLS, PPT)", type);
        var (status, _, _, parts) = ContentIndex.Read("a.doc", type, RawFiles.Category("a.doc", type), bytes);
        Assert.Equal(TextStore.HasText, status);
        Assert.Equal(text, parts.Single().Text);
        Assert.Contains("<p>a\tb</p>", WordDocuments.Page(new MemoryStream(bytes)).Html);

        var d = WordDocuments.Metadata(new MemoryStream(bytes)).ToDictionary(t => t.Name, t => t.Value);
        Assert.Equal("Report", d["Title"]);
        Assert.Equal("Examiner A", d["Author"]);
        Assert.Equal("3", d["Pages"]);
        Assert.Contains("2024", d["Created"]);
        Assert.Contains("(as written: FILETIME ", d["Created"]);
    }

    [Fact]
    public void An_encrypted_or_damaged_doc_says_so_in_the_index()
    {
        var type = RawFiles.Sniff(Doc());
        var (status, _, _, _) = ContentIndex.Read("a.doc", type, RawFiles.Documents, Doc(encrypted: true));
        Assert.Equal(TextStore.Unreadable + ": encrypted document", status);
        var damaged = Doc()[..1200];
        Assert.StartsWith(TextStore.Unreadable, ContentIndex.Read("a.doc", type, RawFiles.Documents, damaged).Status);
        Assert.Throws<InvalidDataException>(() => WordDocuments.Page(new MemoryStream(damaged)));
    }
}
