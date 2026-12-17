using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

public sealed record TagEntry(string TableName, long RowId, string Tag, string Note, DateTimeOffset Created);

/// <summary>
/// Examiner tags and notes, kept in _reader_tags.db beside the manifest, never in the evidence database.
/// A read-only case folder falls back to %LOCALAPPDATA%\AleappReader\tags.
/// </summary>
public sealed class TagStore
{
    public const string FileName = "_reader_tags.db";
    public static readonly string[] DefaultTags = ["Evidence", "Important", "Suspicious", "Follow up", "Irrelevant"];
    public string Path { get; private init; }

    public TagStore(string caseRoot)
    {
        var local = System.IO.Path.Combine(caseRoot, FileName);
        if (CanWrite(caseRoot)) { Path = local; return; }
        // a case folder that cannot be written (read-only media): the tags are kept in LEXIS's own data, starting from
        // those the folder already holds, so they can still be read and changed
        Path = FallbackPath(caseRoot);
        if (!File.Exists(local) || File.Exists(Path)) return;
        File.Copy(local, Path);
        File.SetAttributes(Path, FileAttributes.Normal);
    }

    TagStore() => Path = "";

    /// <summary>Tags of a case opened from a zip: kept outside the temp copy (deleted on close), seeded once from the tags
    /// shipped inside the package. Keyed by the package's content (<paramref name="contentRoot"/>, the SHA-256 of its
    /// SHA256SUMS.txt) so a moved or renamed package keeps them; by the zip's path when it has none.</summary>
    public static TagStore ForPackage(string zipPath, string extractedRoot, string? contentRoot = null)
    {
        var byPath = FallbackPath(System.IO.Path.GetFullPath(zipPath));
        var store = new TagStore { Path = contentRoot is null ? byPath : FallbackPath("content:" + contentRoot) };
        var shipped = System.IO.Path.Combine(extractedRoot, FileName);
        if (!File.Exists(store.Path) && (File.Exists(byPath) || (File.Exists(shipped) && IsTagStore(shipped))))
            File.Copy(File.Exists(byPath) ? byPath : shipped, store.Path); // tags kept by path before they were kept by content
        return store;
    }

    /// <summary>A package's tags are seeded only from a database with LEXIS's tags table (read on a copy, read-only):
    /// another file of that name is left out rather than breaking the views that list tags.</summary>
    static bool IsTagStore(string path)
    {
        try
        {
            using var copy = SqliteFile.Open(path);
            using var con = copy.Connect(applyWal: true);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT name FROM pragma_table_info('tags')";
            var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = cmd.ExecuteReader()) while (r.Read()) cols.Add(r.GetString(0));
            return new[] { "table_name", "row_id", "tag", "note", "created" }.All(cols.Contains);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool CanWrite(string dir)
    {
        try
        {
            var probe = System.IO.Path.Combine(dir, ".reader_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static string FallbackPath(string caseRoot) => LocalPath("tags", caseRoot);

    /// <summary>%LOCALAPPDATA%\AleappReader\<paramref name="folder"/>, created when missing.</summary>
    public static string LocalFolder(string folder)
    {
        var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AleappReader", folder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A per-case database under <see cref="LocalFolder"/>, named by a hash of <paramref name="key"/>.</summary>
    internal static string LocalPath(string folder, string key) =>
        System.IO.Path.Combine(LocalFolder(folder), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..16] + ".db");

    SqliteConnection Open()
    {
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS tags(table_name TEXT NOT NULL, row_id INTEGER NOT NULL, tag TEXT NOT NULL,
              note TEXT NOT NULL DEFAULT '', created INTEGER NOT NULL, PRIMARY KEY(table_name, row_id))
            """;
        cmd.ExecuteNonQuery();
        return con;
    }

    /// <summary>Tags a record; a null note keeps the note it already has (tagging from a menu or shortcut).</summary>
    public void Set(string table, long rowId, string tag, string? note = null)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tags(table_name,row_id,tag,note,created) VALUES(@t,@r,@g,COALESCE(@n,''),@c)
            ON CONFLICT(table_name,row_id) DO UPDATE SET tag=excluded.tag, note=COALESCE(@n,note)
            """;
        cmd.Parameters.AddWithValue("@t", table);
        cmd.Parameters.AddWithValue("@r", rowId);
        cmd.Parameters.AddWithValue("@g", tag);
        cmd.Parameters.AddWithValue("@n", (object?)note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@c", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    /// <summary>Tags (or with null untags) many records of one table in one transaction, keeping their notes.</summary>
    public void SetMany(string table, IEnumerable<long> rowIds, string? tag)
    {
        if (tag is null && !File.Exists(Path)) return;
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.CommandText = tag is null ? "DELETE FROM tags WHERE table_name=@t AND row_id=@r" : """
            INSERT INTO tags(table_name,row_id,tag,note,created) VALUES(@t,@r,@g,'',@c)
            ON CONFLICT(table_name,row_id) DO UPDATE SET tag=excluded.tag
            """;
        cmd.Parameters.AddWithValue("@t", table);
        var r = cmd.Parameters.Add("@r", SqliteType.Integer);
        if (tag is not null)
        {
            cmd.Parameters.AddWithValue("@g", tag);
            cmd.Parameters.AddWithValue("@c", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
        foreach (var id in rowIds) { r.Value = id; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }

    /// <summary>Writes the tags and notes of an analysis state import in one transaction (<see cref="AnalysisState.Apply"/>
    /// decides what each target keeps). From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS).</summary>
    public void SetImported(IReadOnlyList<(string Table, long RowId, string Tag, string Note)> rows)
    {
        if (rows.Count == 0) return;
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tags(table_name,row_id,tag,note,created) VALUES(@t,@r,@g,@n,@c)
            ON CONFLICT(table_name,row_id) DO UPDATE SET tag=excluded.tag, note=excluded.note
            """;
        var t = cmd.Parameters.Add("@t", SqliteType.Text);
        var r = cmd.Parameters.Add("@r", SqliteType.Integer);
        var g = cmd.Parameters.Add("@g", SqliteType.Text);
        var n = cmd.Parameters.Add("@n", SqliteType.Text);
        cmd.Parameters.AddWithValue("@c", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach (var x in rows)
        {
            (t.Value, r.Value, g.Value, n.Value) = (x.Table, x.RowId, x.Tag, x.Note);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void Remove(string table, long rowId)
    {
        if (!File.Exists(Path)) return;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "DELETE FROM tags WHERE table_name=@t AND row_id=@r";
        cmd.Parameters.AddWithValue("@t", table);
        cmd.Parameters.AddWithValue("@r", rowId);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<TagEntry> All(string? table = null)
    {
        if (!File.Exists(Path)) return [];
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT table_name,row_id,tag,note,created FROM tags" +
                          (table is null ? "" : " WHERE table_name=@t") + " ORDER BY table_name,row_id";
        if (table is not null) cmd.Parameters.AddWithValue("@t", table);
        var list = new List<TagEntry>();
        using var r = cmd.ExecuteReader();
        // read leniently: a row another program wrote with other types is skipped, an odd time shown as 1970
        while (r.Read())
            if (r.GetValue(0) is string t && r.GetValue(1) is long row && r.GetValue(2) is string tag)
                list.Add(new TagEntry(t, row, tag, r.GetValue(3) as string ?? "",
                    DateTimeOffset.FromUnixTimeSeconds(r.GetValue(4) is long c && c is >= -62135596800 and <= 253402300799 ? c : 0)));
        return list;
    }

    public Dictionary<long, TagEntry> ForTable(string table) => All(table).ToDictionary(t => t.RowId);

    /// <summary>Files are tagged by their path in the device (a gallery file no record names): kept as table
    /// "file:&lt;path&gt;", row 0, so counts, the Tagged view and its export see them with the records.</summary>
    public const string FilePrefix = "file:";

    /// <summary>A file's key: its path in the extraction with forward slashes and no leading one, as Extraction Files
    /// lists it, so the gallery and Extraction Files tag the same file alike.</summary>
    public static string FileKey(string path) => path.Replace('\\', '/').TrimStart('/');

    public void SetFiles(IEnumerable<string> paths, string? tag)
    {
        foreach (var p in paths)
        {
            var key = FileKey(p);
            if (key != p) SetMany(FilePrefix + p, [0], null); // a tag kept under the path as first written
            SetMany(FilePrefix + key, [0], tag);
        }
    }

    public Dictionary<string, string> FileTags()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in All().Where(t => t.TableName.StartsWith(FilePrefix, StringComparison.Ordinal)))
            d[FileKey(t.TableName[FilePrefix.Length..])] = t.Tag;
        return d;
    }
}
