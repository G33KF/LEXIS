using System.Text.Json;
using AleappReader.Core.Modules;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>
/// The tables LEXIS read from unparsed stores with an AI recipe, kept in the case's own database (_reader_airead.db beside
/// the report, never the report's evidence database). The session attaches it read-only and lists its tables as artifacts
/// after the report's, so they show in the tree, search, timeline and COE, and are there again when the case is reopened.
/// </summary>
// ponytail: a portable case does not carry these tables; re-read the store in the portable case if it needs them
public static class AiReadTables
{
    public const string Schema = "lexis_airead", Prefix = "lexis_ai_";

    public static string PathFor(CaseSession s) => ModuleStore.For(s, "airead").Db;
    public static bool Is(ArtifactInfo a) => a.TableName.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The table a store's table is kept in: the same name for the same store and table, so a new reading replaces it.</summary>
    public static string TableFor(string store, string table) => Prefix + Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(store + "\n" + table)))[..16].ToLowerInvariant();

    static void Exec(this SqliteConnection con, string sql)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    static SqliteConnection Open(string db)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(db))!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        con.Open();
        con.Exec("""
            CREATE TABLE IF NOT EXISTS lexis_ai_index (tbl TEXT PRIMARY KEY, store TEXT NOT NULL, source TEXT NOT NULL, app TEXT NOT NULL,
              artifact TEXT NOT NULL, store_table TEXT NOT NULL, status TEXT NOT NULL, recipe TEXT NOT NULL, model TEXT NOT NULL,
              at TEXT NOT NULL, rows INTEGER NOT NULL, columns TEXT NOT NULL, category TEXT, title TEXT, description TEXT)
            """);
        // a database kept before the recipe told the category, the store's title and the app's description
        using (var info = con.CreateCommand())
        {
            info.CommandText = "SELECT name FROM pragma_table_info('lexis_ai_index')";
            using var r = info.ExecuteReader();
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (r.Read()) have.Add(r.GetString(0));
            r.Close();
            foreach (var c in new[] { "category", "title", "description" }.Where(c => !have.Contains(c)))
                con.Exec($"ALTER TABLE lexis_ai_index ADD COLUMN {c} TEXT");
        }
        return con;
    }

    /// <summary>Keeps every row of the tables read from one store, in place of what an earlier reading of the store kept
    /// (in one transaction: a reading that fails leaves the earlier one). A time the recipe decoded is kept as unix seconds
    /// (a datetime column); every other cell as the text shown. Returns the rows and the flagged rows kept, table by table.</summary>
    public static List<(long Rows, long Flagged)> Save(string db, string store, string source, string app, string status, string recipeJson, string model,
        IEnumerable<TableReading> tables)
    {
        using var con = Open(db);
        using var tx = con.BeginTransaction();
        Drop(con, store);
        var recipe = Recipe.Parse(recipeJson).Recipe;
        var kept = new List<(long, long)>();
        foreach (var t in tables)
        {
            var tbl = TableFor(store, t.Table);
            var times = t.Times.ToHashSet();
            long n = 0, flagged = 0;
            var cols = t.Headers.Select((h, i) => new ColumnInfo("c" + i, h, times.Contains(i) ? "datetime" : null)).ToList();
            con.Exec($"DROP TABLE IF EXISTS {ArtifactQuery.Q(tbl)}");
            con.Exec($"CREATE TABLE {ArtifactQuery.Q(tbl)} ({string.Join(", ", cols.Select(c => c.Sql + (c.IsDateTime ? " INTEGER" : " TEXT")))})");
            using (var ins = con.CreateCommand())
            {
                ins.CommandText = $"INSERT INTO {ArtifactQuery.Q(tbl)} VALUES ({string.Join(",", cols.Select((_, i) => "$p" + i))})";
                var ps = cols.Select((_, i) => ins.Parameters.Add(new SqliteParameter("$p" + i, null))).ToList();
                foreach (var r in t.Rows)
                {
                    var tk = 0;
                    for (var i = 0; i < cols.Count; i++)
                        ps[i].Value = cols[i].IsDateTime ? (object?)r.Seconds[tk++] ?? DBNull.Value : r.Cells[i];
                    ins.ExecuteNonQuery();
                    n++;
                    if (r.Flagged) flagged++;
                }
            }
            using var idx = con.CreateCommand();
            idx.CommandText = """
                INSERT OR REPLACE INTO lexis_ai_index (tbl, store, source, app, artifact, store_table, status, recipe, model, at, rows, columns,
                  category, title, description) VALUES ($t, $store, $source, $app, $artifact, $st, $status, $recipe, $model, $at, $rows, $cols, $cat, $title, $desc)
                """;
            idx.Parameters.AddWithValue("$t", tbl);
            idx.Parameters.AddWithValue("$store", store);
            idx.Parameters.AddWithValue("$source", source);
            idx.Parameters.AddWithValue("$app", app);
            idx.Parameters.AddWithValue("$artifact", t.Artifact);
            idx.Parameters.AddWithValue("$st", t.Table);
            idx.Parameters.AddWithValue("$status", status);
            idx.Parameters.AddWithValue("$recipe", recipeJson);
            idx.Parameters.AddWithValue("$model", model);
            idx.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("o"));
            idx.Parameters.AddWithValue("$rows", n);
            idx.Parameters.AddWithValue("$cols", JsonSerializer.Serialize(cols.Select(c => new[] { c.Sql, c.Display, c.Type })));
            idx.Parameters.AddWithValue("$cat", (object?)recipe?.Tables.FirstOrDefault(x => x.Table == t.Table)?.Category ?? DBNull.Value);
            idx.Parameters.AddWithValue("$title", recipe?.Title ?? "");
            idx.Parameters.AddWithValue("$desc", recipe?.Description ?? "");
            idx.ExecuteNonQuery();
            kept.Add((n, flagged));
        }
        tx.Commit();
        return kept;
    }

    /// <summary>Drops every table kept from one store (its recipe was rejected).</summary>
    public static int Remove(string db, string store)
    {
        if (!File.Exists(db)) return 0;
        using var con = Open(db);
        return Drop(con, store);
    }

    static int Drop(SqliteConnection con, string store)
    {
        var gone = Index(con).Where(e => e.Store == store).ToList();
        foreach (var e in gone) con.Exec($"DROP TABLE IF EXISTS {ArtifactQuery.Q(e.Table)}");
        using var del = con.CreateCommand();
        del.CommandText = "DELETE FROM lexis_ai_index WHERE store = $s";
        del.Parameters.AddWithValue("$s", store);
        del.ExecuteNonQuery();
        return gone.Count;
    }

    public sealed record Entry(string Table, string Store, string Source, string App, string Artifact, string StoreTable,
        string Status, string Model, string At, long Rows, IReadOnlyList<ColumnInfo> Columns, string? Category = null, string Title = "",
        string Description = "", string Recipe = "");

    static List<Entry> Index(SqliteConnection con)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT tbl, store, source, app, artifact, store_table, status, model, at, rows, columns, category, title, description, recipe FROM lexis_ai_index ORDER BY app, artifact";
        using var r = cmd.ExecuteReader();
        var list = new List<Entry>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                r.GetString(7), r.GetString(8), r.GetInt64(9),
                JsonSerializer.Deserialize<string?[][]>(r.GetString(10))!.Select(c => new ColumnInfo(c[0]!, c[1]!, c[2])).ToList(),
                r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? "" : r.GetString(12), r.IsDBNull(13) ? "" : r.GetString(13), r.GetString(14)));
        return list;
    }

    /// <summary>The kept tables, read-only; none when the database is not there or cannot be read.</summary>
    public static List<Entry> Entries(string db)
    {
        if (!File.Exists(db)) return [];
        try
        {
            using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            con.Open();
            return Index(con);
        }
        catch (SqliteException) { return []; }
    }

    /// <summary>The kept tables as artifacts of the case, their app as the category and the recipe's macro category as the
    /// report category; one read with a recipe the examiner has not validated says so in its name. An app's analysis view
    /// (spec task 6) is its own module, a conversation when its labels name the roles of a chat.</summary>
    public static List<ArtifactInfo> Load(string db) => Entries(db).Select(e =>
    {
        var view = AppAnalysis.IsAnalysis(e.Store);
        return new ArtifactInfo
        {
            Category = e.App, Name = $"{e.App} - {e.Artifact}" + (e.Status == RecipeStore.Proposal ? " " + Loc.T("(AI proposal, to validate)") : ""),
            TableName = e.Table, Module = view ? AppAnalysis.Module : "LEXIS AI recipe", ReportCategory = e.Category ?? MacroCategories.Other.Name,
            SourcePath = e.Source, RecordCount = e.Rows, Columns = e.Columns, Conversation = view ? ConversationView.Infer(e.Columns) : null,
        };
    }).ToList();
}
