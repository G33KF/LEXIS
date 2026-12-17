using System.IO;
using System.Text.Json;

namespace AleappReader.Core;

/// <summary>A query offered in the SQLite reader: shown only when every table it names is in the open file.</summary>
public sealed record SavedQuery(string Name, IReadOnlyList<string> Tables, string Sql, string Note);

/// <summary>
/// The SQLite reader's saved queries: the embedded sqlite_queries.json, then the examiner's own file of the same shape
/// (sql as a string or as an array of lines). An entry without a name, tables or sql is skipped and named in the problem.
/// </summary>
public static class SqliteQueryLibrary
{
    public static IReadOnlyList<SavedQuery> Load(string? userFile, out string problem)
    {
        var all = new List<SavedQuery>();
        var skipped = new List<string>();
        using (var s = typeof(SqliteQueryLibrary).Assembly.GetManifestResourceStream("sqlite_queries.json")!)
            Read(JsonDocument.Parse(s), all, skipped);
        if (userFile is not null && File.Exists(userFile))
        {
            try { Read(JsonDocument.Parse(File.ReadAllText(userFile)), all, skipped); }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { skipped.Add($"{userFile}: {e.Message}"); }
        }
        problem = skipped.Count == 0 ? "" : Loc.T("Saved queries skipped: {0}", string.Join("; ", skipped));
        return all;
    }

    /// <summary>The queries whose tables all exist (names compared case-insensitively), in their order.</summary>
    public static IReadOnlyList<SavedQuery> For(IEnumerable<SavedQuery> all, IEnumerable<string> tables)
    {
        var have = tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Where(q => q.Tables.All(have.Contains)).ToList();
    }

    static void Read(JsonDocument doc, List<SavedQuery> into, List<string> skipped)
    {
        if (doc.RootElement.ValueKind != JsonValueKind.Array) { skipped.Add("not a list"); return; }
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            var name = Str(e, "name");
            var tables = e.TryGetProperty("tables", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
            var sql = e.TryGetProperty("sql", out var q) ? q.ValueKind switch
            {
                JsonValueKind.String => q.GetString() ?? "",
                JsonValueKind.Array => string.Join("\n", q.EnumerateArray().Select(x => x.GetString())),
                _ => "",
            } : "";
            if (name == "" || tables.Count == 0 || sql.Trim() == "") { skipped.Add(name == "" ? "(no name)" : name); continue; }
            into.Add(new SavedQuery(name, tables, sql, Str(e, "note")));
        }
    }

    static string Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
