using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>The original HTML body of an email, which ALEAPP reduces to text. Gmail keeps it in the source database
/// (bigTopDataDB item_messages.zipped_message_proto: one byte, then zlib, then protobuf field 6.2[].3.2), read here
/// from the copy ALEAPP kept under data/.</summary>
public static class EmailBody
{
    /// <summary>The most a Gmail message proto may expand to (the view shows 600,000 characters at most).</summary>
    public const int MaxProto = 32 << 20;

    public static string? Html(CaseSession s, ArtifactInfo a, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        // a mail table with its own HTML body column (Gmail IMAP Body(HTML)…)
        var at = a.Email?.Html is { } h ? cols.ToList().FindIndex(c => c.Sql == h) : -1;
        if (at >= 0 && values[at]?.ToString() is { Length: > 0 } stored) return stored;
        // Task 154: a body stored as HTML (tags shown as text), and Apple Mail's message file (.emlx) in the extraction
        var bodyAt = a.Email?.Body is { } b ? cols.ToList().FindIndex(c => c.Sql == b) : -1;
        if (bodyAt >= 0 && values[bodyAt]?.ToString() is { } asHtml && LooksHtml(asHtml)) return asHtml;
        if (FromEmlx(s, cols, values) is { } mail) return mail;
        if (a.Module is not ("gmailEmails" or "LEXIS_Gmail")) return null;   // the LEXIS extension reports under its own name
        string? Col(string name) { var i = cols.ToList().FindIndex(c => c.Display == name); return i < 0 ? null : values[i]?.ToString(); }
        var id = Col("Email ID");
        // ponytail: report copy only; read the store from the extraction too if a report ever lacks data/.
        var db = s.ResolveInCase(Path.Combine("data", (Col("Source File") ?? "").TrimStart('/', '\\')));
        if (string.IsNullOrEmpty(id) || db is null || !File.Exists(db)) return null;
        try
        {
            using var con = CaseSession.OpenReadOnly(db);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT zipped_message_proto FROM item_messages WHERE server_perm_id = @id AND zipped_message_proto IS NOT NULL LIMIT 1";
            cmd.Parameters.AddWithValue("@id", id);
            if (cmd.ExecuteScalar() is not byte[] blob || blob.Length < 2) return null;
            using var z = new ZLibStream(new MemoryStream(blob, 1, blob.Length - 1), CompressionMode.Decompress);
            var proto = new MemoryStream();
            if (!ExtractionFiles.CopyAtMost(z, proto, MaxProto)) return null;   // a zlib bomb in the source store
            var html = new StringBuilder();
            foreach (var body in Sub(proto.ToArray(), 6))
                foreach (var part in Sub(body, 2))
                    foreach (var node in Sub(part, 3))
                        foreach (var text in Sub(node, 2)) html.Append(Encoding.UTF8.GetString(text));
            return html.Length > 0 ? html.ToString() : null;
        }
        catch (Exception e) when (e is SqliteException or InvalidDataException or IOException) { return null; }
    }

    static readonly System.Text.RegularExpressions.Regex HtmlTag =
        new(@"<(html|body|div|p|br|table|span|font|a\s)[\s/>]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static bool LooksHtml(string text) => HtmlTag.IsMatch(text);

    /// <summary>The message of an Apple Mail record from its .emlx: the record's own Source File (iLEAPP mailHeaders), else
    /// the one the report's headers table gives for its Global Message ID (mailprotect); read from the extraction.</summary>
    static string? FromEmlx(CaseSession s, IReadOnlyList<ColumnInfo> cols, object?[] values)
    {
        string? Col(string sql) { var i = cols.ToList().FindIndex(c => c.Sql == sql); return i < 0 ? null : values[i]?.ToString(); }
        var source = Col("source_file");
        if (source is null or "" && Col("global_message_id") is { Length: > 0 } id)
            try
            {
                using var con = s.OpenDb();
                using var cmd = con.CreateCommand();
                cmd.CommandText = "SELECT m.name FROM sqlite_master m WHERE m.type = 'table' AND m.name <> 'mailprotect' " +
                                  "AND EXISTS(SELECT 1 FROM pragma_table_info(m.name) WHERE name = 'global_message_id') " +
                                  "AND EXISTS(SELECT 1 FROM pragma_table_info(m.name) WHERE name = 'source_file')";
                var tables = new List<string>();
                using (var r = cmd.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                cmd.Parameters.AddWithValue("@id", id);
                foreach (var t in tables)
                {
                    cmd.CommandText = $"SELECT source_file FROM \"{t.Replace("\"", "\"\"")}\" WHERE CAST(global_message_id AS TEXT) = @id AND source_file LIKE '%.emlx' LIMIT 1";
                    if ((source = cmd.ExecuteScalar() as string) is not null) break;
                }
            }
            catch (SqliteException) { return null; }
        if (source is null || !source.EndsWith(".emlx", StringComparison.OrdinalIgnoreCase)) return null;
        // the report's copy under data/ (iLEAPP keeps the files it reads), else the extraction's file
        byte[]? bytes = null;
        if (s.ResolveInCase(Path.Combine("data", source.TrimStart('/', '\\'))) is { } copy && File.Exists(copy) && new FileInfo(copy).Length <= 20 << 20)
            try { bytes = File.ReadAllBytes(copy); } catch (IOException) { }
        if (bytes is null && s.Extraction is { } x && x.Locate(source) is { } rel) bytes = x.Read(rel, 20 << 20);
        return bytes is null ? null : Mime.Html(Mime.EmlxMessage(bytes));
    }

    /// <summary>The length-delimited values of one field of a protobuf message (no schema needed).</summary>
    public static List<byte[]> Sub(byte[] msg, int field)
    {
        var found = new List<byte[]>();
        int i = 0;
        while (i < msg.Length)
        {
            var key = Varint(msg, ref i);
            switch (key & 7)
            {
                case 0: Varint(msg, ref i); break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                case 2:
                    var len = (long)Varint(msg, ref i);
                    if (len < 0 || i + len > msg.Length) return found;
                    if ((int)(key >> 3) == field) found.Add(msg[i..(i + (int)len)]);
                    i += (int)len;
                    break;
                default: return found; // not a message (or groups, which Gmail does not use)
            }
        }
        return found;
    }

    static ulong Varint(byte[] b, ref int i)
    {
        ulong v = 0;
        for (int shift = 0; i < b.Length && shift < 64; shift += 7)
        {
            var x = b[i++];
            v |= (ulong)(x & 0x7F) << shift;
            if (x < 0x80) return v;
        }
        i = b.Length; // truncated: stop the walk
        return v;
    }
}
