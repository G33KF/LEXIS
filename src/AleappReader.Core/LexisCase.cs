using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>One device of an investigation case: its report (folder, manifest or portable case zip), how it is called
/// in the case and the colour it is drawn in.</summary>
public sealed record LexisDevice(string Path, string Label, string Color);

/// <summary>
/// An investigation case (.lexiscase): a name, a proceeding number and the reports of several devices opened together.
/// Format 2 is a SQLite file (tables lexis_case and devices; later phases add their own tables); format 1, JSON, is still read.
/// Report paths are kept relative to the .lexiscase file when they sit below its folder, so the case moves with them.
/// </summary>
public sealed record LexisCase(string Name, string Number, IReadOnlyList<LexisDevice> Devices)
{
    public const string Extension = ".lexiscase";
    public const int FormatVersion = 2;
    public static readonly string[] Palette = ["#1F77B4", "#D62728", "#2CA02C", "#9467BD", "#FF7F0E", "#17BECF", "#8C564B", "#E377C2"];
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    const string SameLabel = "Two devices of the investigation case have the same label.";
    const string NotV2 = "Not a LEXIS investigation case (format 2).";

    sealed record Dto(int FormatVersion, string Name, string Number, List<LexisDevice> Devices)
    {
        [JsonPropertyName("lexis")] public string Kind { get; init; } = "investigation case";
    }

    /// <summary>1 = JSON (format 1), 2 = SQLite (format 2), read from the first 16 bytes.</summary>
    public static int FormatOf(string file)
    {
        var head = new byte[16];
        int n;
        // ReadWrite | Delete: a pooled SQLite connection or a SQLite browser may hold the case open
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var h = head.AsSpan(0, n);
        if (h.StartsWith("SQLite format 3\0"u8)) return 2;
        foreach (var b in h)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF) continue; // spaces, UTF-8 BOM
            if (b == (byte)'{') return 1;
            break;
        }
        throw new InvalidDataException("Not a LEXIS investigation case (format 1 or 2).");
    }

    /// <summary>When the case file was last saved (lexis_case.modified, ms); null for format 1 or a file that cannot be read.
    /// A LEXIS that opened the case saves only over this same value: another LEXIS saving it meanwhile is not overwritten.</summary>
    public static long? ModifiedOf(string file)
    {
        try
        {
            if (!File.Exists(file) || FormatOf(file) != 2) return null;
            using var con = Open(file, readOnly: true);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT modified FROM lexis_case LIMIT 1";
            return cmd.ExecuteScalar() is long m ? m : null;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>Reads a .lexiscase of either format, with every device path made absolute.</summary>
    public static LexisCase Load(string file)
    {
        var c = FormatOf(file) == 2 ? LoadV2(file) : LoadV1(file);
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        var devices = c.Devices.Select(d => d with { Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, d.Path)) }).ToList();
        if (devices.Select(d => d.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count() != devices.Count)
            throw new InvalidDataException(SameLabel);
        return c with { Devices = devices };
    }

    /// <summary>Where LEXIS keeps the case's own data: the .lexiscase itself when its folder is writable,
    /// else %LOCALAPPDATA%\AleappReader\case\&lt;hash&gt;.db (the rule of Modules.ModuleStore.Locate).</summary>
    public static string StorePath(string file)
    {
        var full = System.IO.Path.GetFullPath(file);
        return TagStore.CanWrite(System.IO.Path.GetDirectoryName(full)!) ? full : TagStore.LocalPath("case", full);
    }

    static LexisCase LoadV1(string file)
    {
        var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(file), Json)!; // FormatOf saw a '{': never null
        if (dto.Kind != "investigation case" || dto.FormatVersion != 1) throw new InvalidDataException("Not a LEXIS investigation case (format 1).");
        return new LexisCase(dto.Name ?? "", dto.Number ?? "", dto.Devices ?? []);
    }

    static LexisCase LoadV2(string file)
    {
        try
        {
            // a save interrupted between BEGIN and COMMIT leaves a hot journal: read-only, SQLite refuses the file until a
            // read-write connection rolls it back, which the first read on one does
            if (File.Exists(file + "-journal"))
                using (var w = Open(file, readOnly: false))
                using (var c = w.CreateCommand()) { c.CommandText = "SELECT count(*) FROM sqlite_master"; c.ExecuteScalar(); }
            using var con = Open(file, readOnly: true);
            using var cmd = con.CreateCommand();
            if (!IsCase(cmd)) throw new InvalidDataException(NotV2);
            cmd.CommandText = "SELECT format_version, name, number FROM lexis_case LIMIT 1";
            string name, number;
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read() || r.IsDBNull(0) || r.GetInt64(0) != FormatVersion) throw new InvalidDataException(NotV2);
                name = r.IsDBNull(1) ? "" : r.GetString(1);
                number = r.IsDBNull(2) ? "" : r.GetString(2);
            }
            cmd.CommandText = "SELECT path, label, color FROM devices ORDER BY ord";
            var devices = new List<LexisDevice>();
            using (var r = cmd.ExecuteReader())
                while (r.Read()) devices.Add(new LexisDevice(r.GetString(0), r.GetString(1), r.GetString(2)));
            return new LexisCase(name, number, devices);
        }
        // a locked, unreadable or damaged file says so; only a file that is no SQLite database is "not a case"
        catch (SqliteException e) when (e.SqliteErrorCode != 26) { throw new IOException(e.Message, e); } // 26 SQLITE_NOTADB
        catch (Exception e) when (e is SqliteException or InvalidOperationException) { throw new InvalidDataException(NotV2, e); } // NULL in devices
    }

    static SqliteConnection Open(string file, bool readOnly)
    {
        var con = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 2, // a case locked by another program fails in 2 s, not 30 with the window frozen (saves run on the UI thread)
        }.ToString());
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "PRAGMA trusted_schema = OFF";   // a hostile file's schema calls no function or virtual table not marked innocuous
        cmd.ExecuteNonQuery();
        return con;
    }

    /// <summary>lexis_case and devices are tables, and no trigger is there: a view of a hostile file can run without end on
    /// reading, a trigger fires on the save in place. LEXIS writes neither.</summary>
    static bool IsCase(SqliteCommand cmd)
    {
        cmd.CommandText = """
            SELECT (SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('lexis_case', 'devices')) = 2
               AND NOT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'trigger')
            """;
        return (long)cmd.ExecuteScalar()! == 1;
    }

    /// <summary>Writes format 2. An existing format 2 file is updated in place, in one transaction, keeping its other tables
    /// and its creation time; a new file, or a format 1 file, is written beside it and moved over it, the format 1 file
    /// being copied first to &lt;file&gt;.v1.json unless that copy already exists. <paramref name="replace"/>: a new case
    /// takes the place of whatever the file was (the save dialog asked), keeping nothing of it.</summary>
    /// <returns>The saved file's <see cref="ModifiedOf"/>.</returns>
    /// <exception cref="ChangedElsewhereException">With <paramref name="expectedModified"/>, the file was saved by someone else since.</exception>
    public long Save(string file, bool replace = false, long? expectedModified = null)
    {
        var modified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var full = System.IO.Path.GetFullPath(file);
        var dir = System.IO.Path.GetDirectoryName(full)!;
        var inPlace = !replace && File.Exists(full) && FormatOf(full) == 2;
        if (!replace && File.Exists(full) && !inPlace && !File.Exists(full + ".v1.json")) File.Copy(full, full + ".v1.json");
        var target = inPlace ? full : full + ".tmp";
        if (!inPlace) File.Delete(target);
        string Rel(string p)
        {
            var r = System.IO.Path.GetRelativePath(dir, p);
            return r.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(r) ? System.IO.Path.GetFullPath(p) : r;
        }
        try
        {
            using (var con = Open(target, readOnly: false))
            {
                using var tx = con.BeginTransaction();
                using var cmd = con.CreateCommand();
                cmd.Transaction = tx;
                if (inPlace && !IsCase(cmd)) throw new InvalidDataException(NotV2); // a foreign or hostile SQLite file
                if (inPlace && expectedModified is { } expected)
                {
                    cmd.CommandText = "SELECT modified FROM lexis_case LIMIT 1";
                    if (cmd.ExecuteScalar() is long now && now != expected) throw new ChangedElsewhereException(full);
                    if (modified <= expected) modified = expected + 1; // a clock set back still moves it on
                }
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS lexis_case(format_version INTEGER NOT NULL, name TEXT NOT NULL, number TEXT NOT NULL,
                                                          created INTEGER NOT NULL, modified INTEGER NOT NULL);
                    CREATE TABLE IF NOT EXISTS devices(ord INTEGER PRIMARY KEY, path TEXT NOT NULL,
                                                       label TEXT NOT NULL UNIQUE COLLATE NOCASE, color TEXT NOT NULL);
                    UPDATE lexis_case SET format_version = 2, name = $n, number = $u, modified = $m;
                    INSERT INTO lexis_case SELECT 2, $n, $u, $m, $m WHERE NOT EXISTS (SELECT 1 FROM lexis_case);
                    DELETE FROM devices;
                    """;
                cmd.Parameters.AddWithValue("$n", Name);
                cmd.Parameters.AddWithValue("$u", Number);
                cmd.Parameters.AddWithValue("$m", modified);
                cmd.ExecuteNonQuery();
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO devices(ord, path, label, color) VALUES($o, $p, $l, $k)";
                var (o, p, l, k) = (cmd.Parameters.Add("$o", SqliteType.Integer), cmd.Parameters.Add("$p", SqliteType.Text),
                                    cmd.Parameters.Add("$l", SqliteType.Text), cmd.Parameters.Add("$k", SqliteType.Text));
                for (int i = 0; i < Devices.Count; i++)
                {
                    (o.Value, p.Value, l.Value, k.Value) = (i, Rel(Devices[i].Path), Devices[i].Label, Devices[i].Color);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            if (!inPlace)
            {
                File.Delete(full + "-journal"); // the replaced file's journal would roll its pages back onto the new one
                File.Move(target, full, overwrite: true);
            }
        }
        catch (SqliteException e)
        {
            if (!inPlace) File.Delete(target);
            if (e.SqliteExtendedErrorCode == 2067) throw new InvalidDataException(SameLabel, e); // SQLITE_CONSTRAINT_UNIQUE
            throw new IOException(e.Message, e);
        }
        catch when (!inPlace) { File.Delete(target); throw; } // e.g. File.Move over a read-only format 1 file
        return modified;
    }
}

/// <summary>The case file was saved by another LEXIS (or another window) after this one read it: not written over.</summary>
public sealed class ChangedElsewhereException(string file) : IOException(
    Loc.T("{0} was changed by another LEXIS after it was opened here: nothing was saved. Close the case and open it again to see and keep both changes.", Path.GetFileName(file)));
