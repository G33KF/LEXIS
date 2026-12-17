using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>One vault file LEXIS decrypted (or tried): the stable encrypted-source path that keys it, its
/// synthetic media ref, the unlock status, the sniffed mime, the decrypted file's name in the media folder.</summary>
public sealed record VaultItem(string EncPath, string RefId, string Status, string? Mime, string? File, long Size, DateTimeOffset At)
{
    public string? FullPath(VaultStore store) => File is null ? null : System.IO.Path.Combine(store.MediaDir, File);
}

/// <summary>The LEXIS vault sidecar of one case: decrypted media and unlock status LEXIS produces, in files
/// the LEAPP elaboration never writes. A database of its own (_reader_vault.db) plus a _reader_vault media
/// folder — beside the case when writable (like the AI base), else under %LOCALAPPDATA%\AleappReader\vault.
/// Never the evidence database, never the report's media/.</summary>
public sealed class VaultStore(string dbPath, string mediaDir)
{
    public const string FileName = "_reader_vault.db", MediaFolderName = "_reader_vault";
    public const string RefPrefix = "v-";                 // NOT "x-" (ExtractionFiles'): would copy out the encrypted source
    public const string Decrypted = "Decrypted", Unrecognized = "Decrypted (unrecognized type)";
    public string Path => dbPath;
    public string MediaDir => mediaDir;
    bool _schema;

    public static VaultStore For(CaseSession s)
    {
        var (db, media) = Modules.ModuleStore.For(s, "vault");
        return new VaultStore(db, media);
    }

    SqliteConnection Open()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dbPath))!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        con.Open();
        if (_schema) return con;
        _schema = true;
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=3000;
            CREATE TABLE IF NOT EXISTS items(enc_path TEXT PRIMARY KEY, ref_id TEXT, status TEXT, mime TEXT, file TEXT, size INTEGER, at INTEGER);
            """;
        cmd.ExecuteNonQuery();
        return con;
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    static string Ext(string? mime) => mime switch
    {
        "image/jpeg" => ".jpg", "image/png" => ".png", "image/gif" => ".gif", "image/webp" => ".webp",
        "video/mp4" => ".mp4", "application/pdf" => ".pdf", _ => ".bin",
    };

    /// <summary>Record (or replace) a decrypted file for <paramref name="encPath"/>: write the bytes into the
    /// media folder named by content hash (dedup) and upsert the row. Returns the item. Off the UI thread.</summary>
    public VaultItem SaveDecrypted(string encPath, byte[] data, string? mime)
    {
        Directory.CreateDirectory(mediaDir);
        var file = Convert.ToHexStringLower(SHA256.HashData(data)) + Ext(mime);
        var full = System.IO.Path.Combine(mediaDir, file);
        if (!System.IO.File.Exists(full)) System.IO.File.WriteAllBytes(full, data);
        var status = mime is null ? Unrecognized : Decrypted;
        var refId = RefPrefix + Hash(encPath);
        var at = Now;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO items(enc_path,ref_id,status,mime,file,size,at) VALUES(@e,@r,@s,@m,@f,@z,@a)";
        cmd.Parameters.AddWithValue("@e", encPath);
        cmd.Parameters.AddWithValue("@r", refId);
        cmd.Parameters.AddWithValue("@s", status);
        cmd.Parameters.AddWithValue("@m", (object?)mime ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@f", file);
        cmd.Parameters.AddWithValue("@z", (long)data.Length);
        cmd.Parameters.AddWithValue("@a", at);
        cmd.ExecuteNonQuery();
        return new VaultItem(encPath, refId, status, mime, file, data.Length, DateTimeOffset.FromUnixTimeMilliseconds(at));
    }

    /// <summary>Every recorded item by its stable encrypted-source path; empty (no DB touched) before any write.</summary>
    public IReadOnlyDictionary<string, VaultItem> Items()
    {
        if (!System.IO.File.Exists(dbPath)) return new Dictionary<string, VaultItem>();
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT enc_path,ref_id,status,mime,file,size,at FROM items";
        using var r = cmd.ExecuteReader();
        var d = new Dictionary<string, VaultItem>(StringComparer.Ordinal);
        while (r.Read())
            d[r.GetString(0)] = new VaultItem(r.GetString(0), r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt64(5),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6)));
        return d;
    }
}
