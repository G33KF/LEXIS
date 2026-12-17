using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>The common contacts compared on an investigation case's reports, kept in the .lexiscase (format 2, beside its
/// tables) or where <see cref="LexisCase.StorePath"/> puts the case's data, with the reports they were compared on:
/// shown at once when the case is opened again, compared again when a report changed.</summary>
public static class CommonContactStore
{
    /// <summary>The reports as compared: each manifest with the size and write time of its database. The rule's version
    /// leads, so a comparison kept under an older rule (phone numbers by their last nine digits) is made again.</summary>
    public static string Fingerprint(IReadOnlyList<CaseSession> sessions) => "phone-rule:2|" + JsonSerializer.Serialize(sessions.Select(s =>
        new FileInfo(s.DbPath) is var f && f.Exists ? $"{Path.GetFullPath(s.ManifestPath)}|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : Path.GetFullPath(s.ManifestPath)));

    /// <summary>Where the comparison is kept; null when the case file is still format 1 (JSON, converted only on a save the
    /// examiner confirms) or not saved yet.</summary>
    static string? StoreOf(string caseFile)
    {
        var path = LexisCase.StorePath(caseFile);
        if (path != Path.GetFullPath(caseFile)) return path;
        return File.Exists(path) && LexisCase.FormatOf(path) == 2 ? path : null;
    }

    static SqliteConnection Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 2 }.ToString());
        con.Open();
        using var c = con.CreateCommand();
        c.CommandText = "PRAGMA trusted_schema = OFF";   // the .lexiscase may come from someone else (as LexisCase.Open)
        c.ExecuteNonQuery();
        return con;
    }

    /// <summary>The comparison kept for exactly these reports, unchanged since; null when there is none, it was made on other
    /// reports or a report changed, or an artifact it cites is no longer in its report.</summary>
    public static IReadOnlyList<CommonContact>? Load(string caseFile, IReadOnlyList<CaseSession> sessions)
    {
        if (StoreOf(caseFile) is not { } path || !File.Exists(path)) return null;
        using var con = Open(path);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('common_contacts_run', 'common_contacts')";
        if ((long)cmd.ExecuteScalar()! != 2) return null;
        cmd.CommandText = "SELECT reports FROM common_contacts_run LIMIT 1";
        if (cmd.ExecuteScalar() as string != Fingerprint(sessions)) return null;
        var tables = sessions.Select(s => s.Manifest.Artifacts.GroupBy(a => a.TableName).ToDictionary(g => g.Key, g => g.First())).ToList();
        cmd.CommandText = "SELECT contact, key, kind, device, table_name, row_id, field, value, name FROM common_contacts ORDER BY contact, ord";
        var all = new List<CommonContact>();
        List<ContactSource>? sources = null;
        long current = -1;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = r.GetInt32(3);
            if (d < 0 || d >= sessions.Count || !tables[d].TryGetValue(r.GetString(4), out var artifact)) return null;
            if (r.GetInt64(0) != current)
            {
                current = r.GetInt64(0);
                all.Add(new CommonContact(r.GetString(1), r.GetString(2), sources = []));
            }
            sources!.Add(new ContactSource(d, artifact, r.GetInt64(5), r.GetString(6), r.GetString(7), r.GetString(8)));
        }
        return all;
    }

    /// <summary>Replaces the kept comparison with <paramref name="all"/>, made on <paramref name="sessions"/>. Nothing is
    /// written when the case file is format 1 or not saved yet.</summary>
    public static void Save(string caseFile, IReadOnlyList<CaseSession> sessions, IReadOnlyList<CommonContact> all)
    {
        if (StoreOf(caseFile) is not { } path) return;
        using var con = Open(path);
        using var tx = con.BeginTransaction();
        using var cmd = con.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS common_contacts_run(reports TEXT NOT NULL, made INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS common_contacts(contact INTEGER NOT NULL, ord INTEGER NOT NULL, key TEXT NOT NULL, kind TEXT NOT NULL,
                device INTEGER NOT NULL, table_name TEXT NOT NULL, row_id INTEGER NOT NULL, field TEXT NOT NULL, value TEXT NOT NULL,
                name TEXT NOT NULL, PRIMARY KEY(contact, ord));
            DELETE FROM common_contacts_run;
            DELETE FROM common_contacts;
            INSERT INTO common_contacts_run VALUES($r, $m);
            """;
        cmd.Parameters.AddWithValue("$r", Fingerprint(sessions));
        cmd.Parameters.AddWithValue("$m", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();
        cmd.CommandText = "INSERT INTO common_contacts VALUES($c, $o, $k, $t, $d, $a, $i, $f, $v, $n)";
        var p = "$c $o $k $t $d $a $i $f $v $n".Split(' ').Select(n => cmd.Parameters.Add(new SqliteParameter { ParameterName = n })).ToArray();
        for (int c = 0; c < all.Count; c++)
            for (int o = 0; o < all[c].Sources.Count; o++)
            {
                var s = all[c].Sources[o];
                object[] values = [c, o, all[c].Key, all[c].Kind, s.Device, s.Artifact.TableName, s.RowId, s.Field, s.Value, s.Name];
                for (int i = 0; i < p.Length; i++) p[i].Value = values[i];
                cmd.ExecuteNonQuery();
            }
        tx.Commit();
    }
}
