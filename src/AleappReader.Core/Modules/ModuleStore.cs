using System.Text.RegularExpressions;

namespace AleappReader.Core.Modules;

/// <summary>Where a module's own sidecar lives for one case: _reader_&lt;id&gt;.db (+ optional _reader_&lt;id&gt;
/// media folder) beside the report when that folder is writable and the case is not a zip, else under
/// %LOCALAPPDATA%\AleappReader\&lt;id&gt;\ keyed by the tags path. Never a LEAPP file. Core-only (TagStore.LocalPath
/// is internal). Generalises VaultStore's own path choice; a module builds its schema on top of these paths.</summary>
public static partial class ModuleStore
{
    [GeneratedRegex("^[a-z0-9_-]{1,32}$")] private static partial Regex IdRe();

    /// <summary>Returns the id if valid, else throws. Sidecar names embed it, so it must be path-safe.</summary>
    public static string Validate(string id) =>
        IdRe().IsMatch(id) ? id : throw new ArgumentException($"Invalid module id '{id}'.", nameof(id));

    /// <summary>Pure (db, mediaDir) choice; testable without a CaseSession.</summary>
    public static (string Db, string MediaDir) Locate(string id, string rootDir, string tagsPath, bool hasPackage)
    {
        Validate(id);
        var beside = string.Equals(Path.GetDirectoryName(tagsPath), rootDir, StringComparison.OrdinalIgnoreCase) && !hasPackage;
        var db = beside ? Path.Combine(rootDir, $"_reader_{id}.db") : TagStore.LocalPath(id, tagsPath);
        return (db, beside ? Path.Combine(rootDir, $"_reader_{id}") : db + "-media");
    }

    public static (string Db, string MediaDir) For(CaseSession s, string id) =>
        Locate(id, s.RootDir, s.Tags.Path, s.PackagePath is not null);
}
