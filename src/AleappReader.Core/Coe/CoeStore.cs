using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Coe;

/// <summary>Devices: what the COE's CoeRef.Device indexes. A device's COE holds "0" (its own report); a case COE holds the
/// report paths of its devices, in its own order, which the case's device order (a device moved or removed) does not change.</summary>
public sealed record CoeSummary(long Id, string Title, IReadOnlyList<string> Devices, DateTimeOffset Created, int Versions);
/// <summary>Where a promoted COE comes from: the store and version it was copied from, the change its v1 shows and the
/// exclusions it starts with.</summary>
public sealed record CoeOrigin(string Db, long VersionId, string Change, IReadOnlyList<CoeExclusion> Exclusions);
public sealed record CoeExclusion(int Device, string TableName, long RowId, string Reason);
/// <summary>A report file a COE read: its size and last write, to tell when the report changed (nothing is read).</summary>
public sealed record CoeSourceFile(string Path, long Bytes, long Ticks);
/// <summary>The events collected for a COE (Task 180), with the report files they came from and when.</summary>
public sealed record CoeSnapshot(CoeGraph Graph, string Source, DateTimeOffset Created);
/// <summary>A version in the tree: its name (v1, v4a, v6ab…) and its depth (v1 = 0), in depth-first order.</summary>
public sealed record CoeVersionNode(CoeVersion Version, string Name, int Depth)
{
    /// <summary>The branch letters of the name: 0 on the main line (v1…vN), 1 in a branch (v4a), 2 in a branch of a branch (v6ab).</summary>
    public int BranchLevel => Name.Length - ("v" + (Depth + 1)).Length;
}

/// <summary>The Chains of Events of a device: LEXIS file _reader_coe.db beside the report (or under LOCALAPPDATA when that
/// folder is not writable or the case is a zip, as ModuleStore decides). Never in the evidence. Versions are never changed; the events
/// collected for a COE are kept with it (coe_snapshot, Task 180) until it is deleted or rebuilt.
/// <paramref name="wal"/> false: SQLite's rollback journal, for the .lexiscase, which must stay one file.</summary>
public sealed class CoeStore(string dbPath, bool wal = true)
{
    public string Path { get; } = dbPath;
    bool _schema;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static CoeStore For(CaseSession s) => new(Modules.ModuleStore.For(s, "coe").Db);

    /// <summary>The COEs of an investigation case: in the .lexiscase (format 2) beside its tables, or where LexisCase.StorePath
    /// puts the case's data when its folder is not writable.</summary>
    public static CoeStore ForCase(string caseFile) => new(LexisCase.StorePath(caseFile), wal: false);

    SqliteConnection Open()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
        try
        {
            con.Open();
            // the .lexiscase may come from someone else: its schema calls no function not marked innocuous (as LexisCase.Open)
            using (var c = con.CreateCommand()) { c.CommandText = "PRAGMA trusted_schema = OFF"; c.ExecuteNonQuery(); }
            if (!_schema) Schema(con, wal);
            _schema = true;
            return con;
        }
        catch
        {
            con.Dispose(); // a file that is no SQLite stays unlocked
            throw;
        }
    }

    static void Schema(SqliteConnection con, bool wal)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = (wal ? "PRAGMA journal_mode=WAL;" : "") + """
            PRAGMA busy_timeout=3000;
            CREATE TABLE IF NOT EXISTS coe(id INTEGER PRIMARY KEY, title TEXT, devices TEXT, created INTEGER, origin_db TEXT, origin_version INTEGER);
            CREATE TABLE IF NOT EXISTS coe_versions(id INTEGER PRIMARY KEY, coe_id INTEGER, number INTEGER, parent_id INTEGER, origin TEXT, change TEXT,
                focus TEXT, request TEXT, ai_result_id INTEGER, ai_db TEXT, layout TEXT, is_proposal INTEGER, zone TEXT, created INTEGER);
            CREATE TABLE IF NOT EXISTS coe_exclusions(version_id INTEGER, device INTEGER, table_name TEXT, rowid INTEGER, reason TEXT,
                PRIMARY KEY(version_id, device, table_name, rowid));
            CREATE TABLE IF NOT EXISTS coe_snapshot(coe_id INTEGER NOT NULL, key TEXT NOT NULL, created INTEGER NOT NULL,
                source TEXT NOT NULL, payload BLOB NOT NULL, PRIMARY KEY(coe_id, key));
            """;
        cmd.ExecuteNonQuery();
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The COE and its version 1 (origin "default", change "Default"), with <paramref name="layout"/> (the examiner's
    /// default tiers, or none). Returns both ids. <paramref name="from"/>: a promoted COE, whose v1 (origin "user") is the copy of
    /// another COE's version, with its change and its exclusions.</summary>
    public (long CoeId, long VersionId) CreateCoe(string title, IReadOnlyList<string> devices, CoeFocus focus, string zone, string layout = "{}",
        CoeOrigin? from = null)
    {
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO coe(title, devices, created, origin_db, origin_version) VALUES($t, $d, $c, $odb, $ov); SELECT last_insert_rowid()";
        cmd.Parameters.AddWithValue("$t", title);
        cmd.Parameters.AddWithValue("$d", JsonSerializer.Serialize(devices));
        cmd.Parameters.AddWithValue("$c", Now);
        cmd.Parameters.AddWithValue("$odb", (object?)from?.Db ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ov", (object?)from?.VersionId ?? DBNull.Value);
        var coeId = (long)cmd.ExecuteScalar()!;
        var v1 = Insert(con, tx, coeId, null, 1, from is null ? "default" : "user", from?.Change ?? "Default", focus, layout, zone, null, null, null, false);
        Exclude(cmd, v1, from?.Exclusions ?? []);
        tx.Commit();
        return (coeId, v1);
    }

    static long Insert(SqliteConnection con, SqliteTransaction tx, long coeId, long? parentId, int number, string origin, string change,
        CoeFocus focus, string layout, string zone, string? request, long? aiResultId, string? aiDb, bool isProposal)
    {
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO coe_versions(coe_id, number, parent_id, origin, change, focus, request, ai_result_id, ai_db, layout, is_proposal, zone, created)
            VALUES($c, $n, $p, $o, $ch, $f, $r, $ai, $db, $l, $ip, $z, $at); SELECT last_insert_rowid()
            """;
        cmd.Parameters.AddWithValue("$c", coeId);
        cmd.Parameters.AddWithValue("$n", number);
        cmd.Parameters.AddWithValue("$p", (object?)parentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$o", origin);
        cmd.Parameters.AddWithValue("$ch", change);
        cmd.Parameters.AddWithValue("$f", JsonSerializer.Serialize(focus, Json));
        cmd.Parameters.AddWithValue("$r", (object?)request ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ai", (object?)aiResultId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$db", (object?)aiDb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$l", layout);
        cmd.Parameters.AddWithValue("$ip", isProposal ? 1 : 0);
        cmd.Parameters.AddWithValue("$z", zone);
        cmd.Parameters.AddWithValue("$at", Now);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>A new child of parentId: it inherits the parent's exclusions plus extraExclusions (same record: the new reason wins).</summary>
    public long AddVersion(long coeId, long parentId, string origin, string change, CoeFocus focus, string layoutJson, string zone,
        IReadOnlyList<CoeExclusion> extraExclusions, string? request = null, long? aiResultId = null, string? aiDb = null, bool isProposal = false)
    {
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT number FROM coe_versions WHERE id = $p AND coe_id = $c";
        cmd.Parameters.AddWithValue("$p", parentId);
        cmd.Parameters.AddWithValue("$c", coeId);
        var parentNumber = cmd.ExecuteScalar() as long? ?? throw new InvalidDataException($"Version {parentId} not found.");
        var id = Insert(con, tx, coeId, parentId, (int)parentNumber + 1, origin, change, focus, layoutJson, zone, request, aiResultId, aiDb, isProposal);
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT INTO coe_exclusions SELECT $id, device, table_name, rowid, reason FROM coe_exclusions WHERE version_id = $p";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$p", parentId);
        cmd.ExecuteNonQuery();
        Exclude(cmd, id, extraExclusions);
        tx.Commit();
        return id;
    }

    /// <summary>The exclusions of a version (same record: the new reason wins), in the command's transaction.</summary>
    static void Exclude(SqliteCommand cmd, long versionId, IReadOnlyList<CoeExclusion> exclusions)
    {
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT OR REPLACE INTO coe_exclusions VALUES($id, $d, $t, $r, $why)";
        cmd.Parameters.AddWithValue("$id", versionId);
        var d = cmd.Parameters.Add("$d", SqliteType.Integer);
        var t = cmd.Parameters.Add("$t", SqliteType.Text);
        var r = cmd.Parameters.Add("$r", SqliteType.Integer);
        var why = cmd.Parameters.Add("$why", SqliteType.Text);
        foreach (var e in exclusions)
        {
            d.Value = e.Device; t.Value = e.TableName; r.Value = e.RowId; why.Value = e.Reason;
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<CoeSummary> List()
    {
        if (!File.Exists(Path)) return [];
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT c.id, c.title, c.devices, c.created, (SELECT COUNT(*) FROM coe_versions v WHERE v.coe_id = c.id) FROM coe c ORDER BY c.id";
        return Rows(cmd, rd => new CoeSummary(rd.GetInt64(0), rd.GetString(1), DevicesOf(rd.GetString(2)),
            DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(3)), rd.GetInt32(4)));
    }

    /// <summary>Strings, or numbers as sidecars written before case COEs hold them ([0]).</summary>
    static List<string> DevicesOf(string json) =>
        [.. (JsonSerializer.Deserialize<JsonElement[]>(json) ?? throw new JsonException()).Select(e => e.ValueKind switch
        {
            JsonValueKind.String => e.GetString()!,
            JsonValueKind.Number => e.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new JsonException(),
        })];

    /// <summary>A sidecar written by something else, or damaged (not JSON, a NULL, a number out of range): what the COE's catches
    /// show in the status bar, never an exception they do not expect.</summary>
    internal InvalidDataException Damaged(Exception e) => new(Loc.T("{0} is not a LEXIS COE file, or it is damaged.", Path), e);

    List<T> Rows<T>(SqliteCommand cmd, Func<SqliteDataReader, T> row)
    {
        try
        {
            using var rd = cmd.ExecuteReader();
            var list = new List<T>();
            while (rd.Read()) list.Add(row(rd));
            return list;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or OverflowException or ArgumentOutOfRangeException or FormatException
            or InvalidDataException or NotSupportedException) { throw Damaged(e); }
    }

    /// <summary>The report files the devices' collection reads (the LAVA database, the timeline, the AI-read tables), each that exists.
    /// Path: the device's place and the file name ("0/_lava_artifacts.db"), so a case folder moved or a drive letter changed is no change.</summary>
    public static string SourceOf(IReadOnlyList<CaseSession> sessions) => JsonSerializer.Serialize(
        sessions.SelectMany((s, i) => new[] { s.DbPath, s.TimelinePath, s.AiDbPath }.Where(File.Exists).Select(p => new FileInfo(p))
            .Select(f => new CoeSourceFile($"{i}/{f.Name}", f.Length, f.LastWriteTimeUtc.Ticks))).ToList(), Json);

    /// <summary>Null when the files saved are as they were; else the newest last write (UTC) of those that changed. A file that
    /// appeared since (a timeline built later) or is gone is not compared.</summary>
    public static DateTime? ReportChanged(string saved, string current)
    {
        if (saved == current) return null;
        var then = (JsonSerializer.Deserialize<List<CoeSourceFile>>(saved, Json) ?? []).ToDictionary(f => f.Path);
        var changed = (JsonSerializer.Deserialize<List<CoeSourceFile>>(current, Json) ?? [])
            .Where(f => then.TryGetValue(f.Path, out var t) && (t.Bytes, t.Ticks) != (f.Bytes, f.Ticks)).ToList();
        return changed.Count == 0 ? null : new DateTime(changed.Max(f => f.Ticks), DateTimeKind.Utc);
    }

    /// <summary>The report files the COE's newest saved events are compared with (null when none): a view read later is compared with them,
    /// so a report changed since the COE was built is said in every view.</summary>
    public string? LastSource(long coeId)
    {
        if (!File.Exists(Path)) return null;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT source FROM coe_snapshot WHERE coe_id = $c ORDER BY created DESC, rowid DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$c", coeId);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>The events saved for a COE under the key of what was collected; null when none.</summary>
    public CoeSnapshot? Snapshot(long coeId, string key)
    {
        if (!File.Exists(Path)) return null;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT source, created, payload FROM coe_snapshot WHERE coe_id = $c AND key = $k";
        cmd.Parameters.AddWithValue("$c", coeId);
        cmd.Parameters.AddWithValue("$k", key);
        return Rows(cmd, rd =>
        {
            using var gz = new System.IO.Compression.GZipStream(rd.GetStream(2), System.IO.Compression.CompressionMode.Decompress);
            return new CoeSnapshot(JsonSerializer.Deserialize<CoeGraph>(gz, Json) ?? throw new JsonException(), rd.GetString(0),
                DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(1)));
        }).FirstOrDefault();
    }

    /// <summary>Saves (or replaces) the events collected for a COE under the key of what was collected (focus, zone, tiers, rule).</summary>
    public void SaveSnapshot(long coeId, string key, string source, CoeGraph graph)
    {
        var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(gz, graph, Json);
        using var con = Open();
        using var cmd = con.CreateCommand();
        // a load still running when its COE was deleted saves nothing (a new COE may get the same id)
        cmd.CommandText = "INSERT OR REPLACE INTO coe_snapshot SELECT $c, $k, $at, $s, $p WHERE EXISTS (SELECT 1 FROM coe WHERE id = $c)";
        cmd.Parameters.AddWithValue("$c", coeId);
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$at", Now);
        cmd.Parameters.AddWithValue("$s", source);
        cmd.Parameters.AddWithValue("$p", ms.ToArray());
        cmd.ExecuteNonQuery();
    }

    /// <summary>Deletes a COE with its versions, their exclusions and its saved events, in one transaction (Task 180). Returns the AI
    /// bases its versions named, where the caller deletes its answers.</summary>
    public IReadOnlyList<string> Delete(long coeId)
    {
        if (!File.Exists(Path)) return [];
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT DISTINCT ai_db FROM coe_versions WHERE coe_id = $c AND ai_db IS NOT NULL";
        cmd.Parameters.AddWithValue("$c", coeId);
        var bases = Rows(cmd, rd => rd.GetString(0));
        cmd.CommandText = """
            DELETE FROM coe_exclusions WHERE version_id IN (SELECT id FROM coe_versions WHERE coe_id = $c);
            DELETE FROM coe_versions WHERE coe_id = $c;
            DELETE FROM coe_snapshot WHERE coe_id = $c;
            DELETE FROM coe WHERE id = $c;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
        return bases;
    }

    public IReadOnlyList<CoeVersion> Versions(long coeId)
    {
        if (!File.Exists(Path)) return [];
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            SELECT id, number, parent_id, origin, change, focus, request, ai_result_id, ai_db, layout, is_proposal, zone, created
            FROM coe_versions WHERE coe_id = $c ORDER BY id
            """;
        cmd.Parameters.AddWithValue("$c", coeId);
        return Rows(cmd, rd => new CoeVersion(rd.GetInt64(0), rd.GetInt32(1), rd.IsDBNull(2) ? null : rd.GetInt64(2), rd.GetString(3), rd.GetString(4),
            JsonSerializer.Deserialize<CoeFocus>(rd.GetString(5), Json) ?? throw new JsonException(), rd.IsDBNull(6) ? null : rd.GetString(6),
            rd.IsDBNull(7) ? null : rd.GetInt64(7), rd.IsDBNull(8) ? null : rd.GetString(8), rd.GetString(9), rd.GetInt32(10) == 1,
            rd.GetString(11), DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(12))));
    }

    public IReadOnlyList<CoeExclusion> Exclusions(long versionId)
    {
        if (!File.Exists(Path)) return [];
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT device, table_name, rowid, reason FROM coe_exclusions WHERE version_id = $v ORDER BY device, table_name, rowid";
        cmd.Parameters.AddWithValue("$v", versionId);
        return Rows(cmd, rd => new CoeExclusion(rd.GetInt32(0), rd.GetString(1), rd.GetInt64(2), rd.GetString(3)));
    }

    /// <summary>The versions as the Versions panel draws them: depth first, children by Id; a child gets one more letter only when it
    /// has sisters, so the first child of v3 is "v4" until a sister makes it "v4a".</summary>
    public static IReadOnlyList<CoeVersionNode> Tree(IReadOnlyList<CoeVersion> versions)
    {
        var kids = versions.ToLookup(v => v.ParentId);
        var tree = new List<CoeVersionNode>();
        // a stack, not recursion: a chain of thousands of versions (or a damaged sidecar's) must not overflow the UI thread's stack
        var stack = new Stack<(CoeVersion V, string Letters, int Depth)>();
        void Push(long? parent, string letters, int depth)
        {
            var k = kids[parent].OrderBy(v => v.Id).ToList();
            for (var i = k.Count - 1; i >= 0; i--)
                stack.Push((k[i], letters + (k.Count > 1 ? ((char)('a' + i)).ToString() : ""), depth));
        }
        Push(null, "", 0);
        while (stack.TryPop(out var n))
        {
            tree.Add(new CoeVersionNode(n.V, "v" + (n.Depth + 1) + n.Letters, n.Depth));
            Push(n.V.Id, n.Letters, n.Depth + 1);
        }
        return tree;
    }
}
