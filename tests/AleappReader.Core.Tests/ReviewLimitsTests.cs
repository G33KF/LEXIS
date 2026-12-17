namespace AleappReader.Core.Tests;

/// <summary>Second code review [23] and [26]: the Claude CLI reads only LEXIS's working folder, and a Gmail body that
/// expands past its limit is not read. The Gmail store copies the real item_messages structure with one row of
/// invented values.</summary>
public sealed class ReviewLimitsTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    [Theory]
    [InlineData(@"C:\Users\x\AppData\Local\Temp\lexis-claude-ab12", "Read(//c/Users/x/AppData/Local/Temp/lexis-claude-ab12/**)")]
    [InlineData(@"D:\tmp\lexis-claude-1\", "Read(//d/tmp/lexis-claude-1/**)")]
    public void Claude_cli_reads_only_the_working_folder(string work, string rule)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(rule, ClaudeCli.ReadOnly(work));
    }

    [Fact]
    public void Gmail_body_that_expands_past_the_limit_is_not_read()
    {
        static byte[] Len(int field, byte[] v) => [(byte)(field << 3 | 2), (byte)v.Length, .. v];
        var proto = Len(6, Len(2, Len(3, Len(2, System.Text.Encoding.UTF8.GetBytes("<p>Hi</p>")))));
        var zipped = new MemoryStream();
        zipped.WriteByte(1);
        using (var z = new System.IO.Compression.ZLibStream(zipped, System.IO.Compression.CompressionLevel.Optimal, true))
        {
            z.Write(proto);
            z.Write(new byte[EmailBody.MaxProto]);   // zeros: a few KB compressed, past the limit expanded
        }
        var rel = "Dump/data/data/com.google.android.gm/databases/bigTopDataDB.-1";
        var db = Path.Combine(_c.Report, "data", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE item_messages (row_id INTEGER, server_perm_id TEXT, zipped_message_proto BLOB); " +
                              "INSERT INTO item_messages VALUES (1, 'msg-f:1', $b)";
            cmd.Parameters.AddWithValue("$b", zipped.ToArray());
            cmd.ExecuteNonQuery();
        }
        using var s = CaseSession.Open(_c.Report);
        var a = new ArtifactInfo { Category = "Email", Name = "Gmail - App Emails", TableName = "t", Module = "gmailEmails", Columns = [] };
        ColumnInfo[] cols = [new("email_id", "Email ID", null), new("source_file", "Source File", null)];
        Assert.Null(EmailBody.Html(s, a, cols, ["msg-f:1", rel]));
    }
}
