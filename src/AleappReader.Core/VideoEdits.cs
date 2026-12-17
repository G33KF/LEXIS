using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>A row of the HONOR Video Editor projects linked to a media file; <paramref name="Label"/> is the source video's
/// path (or id) for "Edited from", the project file for "Used in".</summary>
public sealed record VideoEdit(ArtifactInfo Artifact, long RowId, string Label);

/// <summary>"Edited from" and "Used in": the Video Editor project rows that name a media file, matched on the file's path in
/// the extraction as checked in, never on its name alone.</summary>
public static class VideoEdits
{
    public const string ArtifactName = "HONOR - Video Editor Projects";

    public static bool InCase(LavaManifest m) => m.Artifacts.Any(a => a.Name == ArtifactName);

    /// <summary>Edited from: the source rows of every project exported to <paramref name="file"/>.
    /// Used in: the rows of the projects <paramref name="file"/> is a source video of.</summary>
    public static (List<VideoEdit> EditedFrom, List<VideoEdit> UsedIn) Of(SqliteConnection con, LavaManifest m, MediaResolver media, MediaRef file)
    {
        var (from, usedIn) = (new List<VideoEdit>(), new List<VideoEdit>());
        if (Key(file) is not { } key) return (from, usedIn);
        foreach (var a in m.Artifacts.Where(a => a.Name == ArtifactName))
        {
            if (a.Column("Exported Video") is not { } export || a.Column("Source Video") is not { } source) continue;
            string Sel(ColumnInfo? c) => c is null ? "NULL" : ArtifactQuery.Q(c.Sql);
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"SELECT rowid, {Sel(export)}, {Sel(source)}, {Sel(a.Column("Source Path"))}, {Sel(a.Column("Source ID"))}, " +
                              $"{Sel(a.Column("Project File"))} FROM {ArtifactQuery.Q(a.TableName)}";
            try
            {
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string T(int i) => r.IsDBNull(i) ? "" : r.GetValue(i).ToString() ?? "";
                    bool Names(int i) => media.Resolve(con, T(i)).Any(x => Key(x) == key);
                    if (Names(1) && (T(3) != "" ? T(3) : T(4)) is { Length: > 0 } src) from.Add(new(a, r.GetInt64(0), src));
                    if (Names(2)) usedIn.Add(new(a, r.GetInt64(0), T(5)));
                }
            }
            catch (SqliteException) { } // a table that does not read links nothing
        }
        return (from, usedIn);
    }

    /// <summary>The file's path in the extraction; none for embedded bytes, which are not the file itself.</summary>
    static string? Key(MediaRef m) => m.Embedded || string.IsNullOrWhiteSpace(m.SourcePath) ? null : m.SourcePath.Replace('\\', '/').TrimStart('/');
}
