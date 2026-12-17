using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>An input file of a run (an indicator file, a hash set, a rules file) with the SHA-256 it had when the run was made.</summary>
public sealed record IndicatorInput(string File, string Sha256);

/// <summary>One saved run of an indicator analysis: when it was made, its kind (<see cref="IndicatorStore.Kinds"/>), the
/// LEXIS that made it, the report it was made on (<see cref="IndicatorStore.ReportKey"/>), its input files and its counts.</summary>
public sealed record IndicatorRun(long Id, DateTimeOffset At, string Kind, string What, string Version, string ReportKey,
                                  IReadOnlyList<IndicatorInput> Inputs, int Hits, int Values, int Records)
{
    public string When => ValueFormatter.FormatTime(At);

    /// <summary>The run as the list of runs shows it; the LEXIS that made it only when it is not the one running.</summary>
    public string Label => Loc.T("{0} · {1} · {2:N0} matches", When, What, Hits) + (Version == IndicatorStore.Version ? "" : $" · LEXIS {Version}");
}

/// <summary>
/// The history of a case's indicator analyses (indicator files and hash sets, root and jailbreak traces, security
/// settings, crypto addresses and wallets, tagging rules): every finished run with its hits, so a result is read again
/// without a new scan. LEXIS file _reader_indicators.db beside the report (or under
/// LOCALAPPDATA, as ModuleStore decides): never in the evidence. Runs are never changed or removed.
/// </summary>
public sealed class IndicatorStore(string dbPath)
{
    public const string Ioc = "ioc", Root = "root", Posture = "posture", Crypto = "crypto", Rules = "rules";
    public static readonly string[] Kinds = [Ioc, Root, Posture, Crypto, Rules];

    /// <summary>A saved cell is cut here: the hit names its record, which holds the whole value.</summary>
    const int CellMax = 4000;

    public string Path { get; } = dbPath;
    bool _schema;

    public static IndicatorStore For(CaseSession s) => new(Modules.ModuleStore.For(s, "indicators").Db);

    /// <summary>The LEXIS running now. The built-in lists change with the version, so it is what identifies them.</summary>
    public static string Version => typeof(IndicatorStore).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>What identifies the report a run was made on: when LEAPP started it and the size of its artifacts
    /// database. A report made again has another key, and the record numbers of an older run may no longer be its own.</summary>
    public static string ReportKey(CaseSession s) =>
        $"{(s.Manifest.ParserInfo.TryGetValue("start_timestamp", out var t) ? t : "")}|{(File.Exists(s.DbPath) ? new FileInfo(s.DbPath).Length : 0)}";

    /// <summary>What makes two hits the same match: two runs with the same keys found the same.</summary>
    public static string Key(IocHit h) => string.Join('\u001f',
        h.Artifact?.TableName ?? h.MissingTable ?? "", h.RowId, h.Column, h.Indicator.Type, h.Indicator.Value.ToLowerInvariant(),
        h.Artifact is null && h.MissingTable is null ? h.Cell : "");

    SqliteConnection Open()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
        try
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema = OFF;" + (_schema ? "" : """
                CREATE TABLE IF NOT EXISTS runs(id INTEGER PRIMARY KEY, at INTEGER, kind TEXT, what TEXT, lexis_version TEXT, report_key TEXT,
                    inputs TEXT, hits INTEGER, distinct_values INTEGER, records INTEGER, hits_hash TEXT, same_as INTEGER);
                CREATE TABLE IF NOT EXISTS hits(run_id INTEGER, table_name TEXT, row_id INTEGER, column_name TEXT, cell TEXT,
                    ind_type TEXT, ind_value TEXT, collection TEXT, ind_file TEXT);
                CREATE INDEX IF NOT EXISTS hits_run ON hits(run_id);
                """);
            cmd.ExecuteNonQuery();
            _schema = true;
            return con;
        }
        catch
        {
            con.Dispose(); // a file that is no SQLite stays unlocked
            throw;
        }
    }

    /// <summary>Saves a finished run and its hits in one transaction. A run whose hits are those of an earlier run of its
    /// kind on the same report keeps a pointer to them (same_as) and no copy.</summary>
    public IndicatorRun Save(string kind, string what, IEnumerable<string> inputFiles, string reportKey, IReadOnlyList<IocHit> hits)
    {
        var inputs = inputFiles.Select(f => new IndicatorInput(f, Sha256(f))).ToList();
        var at = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', hits.Select(h => Key(h)).Order(StringComparer.Ordinal)))));
        var values = hits.Select(h => h.Indicator.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var records = hits.Where(h => h.Artifact is not null).Select(h => (h.Artifact, h.RowId)).Distinct().Count();
        using var con = Open();
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO runs(at, kind, what, lexis_version, report_key, inputs, hits, distinct_values, records, hits_hash, same_as)
            VALUES($at, $kind, $what, $ver, $key, $inputs, $hits, $values, $records, $hash,
                   (SELECT COALESCE(same_as, id) FROM runs WHERE kind = $kind AND report_key = $key AND hits_hash = $hash ORDER BY id DESC LIMIT 1));
            SELECT id, same_as FROM runs WHERE id = last_insert_rowid()
            """;
        cmd.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$what", what);
        cmd.Parameters.AddWithValue("$ver", Version);
        cmd.Parameters.AddWithValue("$key", reportKey);
        cmd.Parameters.AddWithValue("$inputs", JsonSerializer.Serialize(inputs));
        cmd.Parameters.AddWithValue("$hits", hits.Count);
        cmd.Parameters.AddWithValue("$values", values);
        cmd.Parameters.AddWithValue("$records", records);
        cmd.Parameters.AddWithValue("$hash", hash);
        long id;
        bool copy;
        using (var r = cmd.ExecuteReader())
        {
            r.Read();
            id = r.GetInt64(0);
            copy = r.IsDBNull(1);
        }
        if (copy && hits.Count > 0)
        {
            using var ins = con.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO hits VALUES($run, $table, $row, $column, $cell, $type, $value, $collection, $file)";
            var names = new[] { "$run", "$table", "$row", "$column", "$cell", "$type", "$value", "$collection", "$file" };
            foreach (var n in names) ins.Parameters.Add(new SqliteParameter { ParameterName = n });
            foreach (var h in hits)
            {
                object?[] v = [id, h.Artifact?.TableName ?? h.MissingTable, h.RowId, h.Column, h.Cell.Length > CellMax ? h.Cell[..CellMax] + "…" : h.Cell,
                               h.Indicator.Type, h.Indicator.Value, h.Indicator.Collection, h.Indicator.File];
                for (int i = 0; i < v.Length; i++) ins.Parameters[i].Value = v[i] ?? DBNull.Value;
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return new IndicatorRun(id, at, kind, what, Version, reportKey, inputs, hits.Count, values, records);
    }

    /// <summary>Every run, the newest first; none when the case has no history yet (no file is made to find that out).</summary>
    public IReadOnlyList<IndicatorRun> Runs()
    {
        var runs = new List<IndicatorRun>();
        if (!File.Exists(Path)) return runs;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT id, at, kind, what, lexis_version, report_key, inputs, hits, distinct_values, records FROM runs ORDER BY id DESC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            runs.Add(new IndicatorRun(r.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), JsonSerializer.Deserialize<List<IndicatorInput>>(r.GetString(6)) ?? [], r.GetInt32(7), r.GetInt32(8), r.GetInt32(9)));
        return runs;
    }

    /// <summary>The hits of a run. Those of a run made on the report open now stand on its artifacts and open their
    /// records; those of a run made on an earlier report keep only the table's name (<see cref="IocHit.MissingTable"/>):
    /// their record numbers are that report's, and would open other records here.</summary>
    public IReadOnlyList<IocHit> Hits(long runId, CaseSession s)
    {
        var hits = new List<IocHit>();
        if (!File.Exists(Path)) return hits;
        var artifacts = s.Manifest.Artifacts.GroupBy(a => a.TableName).ToDictionary(g => g.Key, g => g.First());
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            SELECT h.table_name, h.row_id, h.column_name, h.cell, h.ind_type, h.ind_value, h.collection, h.ind_file, r.report_key = $key
            FROM runs r JOIN hits h ON h.run_id = COALESCE(r.same_as, r.id) WHERE r.id = $id ORDER BY h.rowid
            """;
        cmd.Parameters.AddWithValue("$id", runId);
        cmd.Parameters.AddWithValue("$key", ReportKey(s));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var table = r.IsDBNull(0) ? null : r.GetString(0);
            var artifact = table is not null && r.GetBoolean(8) && artifacts.TryGetValue(table, out var a) ? a : null;
            hits.Add(new IocHit(artifact, r.GetInt64(1), r.GetString(2), r.GetString(3), new Indicator(r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7)))
                { MissingTable = artifact is null ? table : null });
        }
        return hits;
    }

    static string Sha256(string file)
    {
        try
        {
            using var f = File.OpenRead(file);
            return Convert.ToHexStringLower(SHA256.HashData(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
