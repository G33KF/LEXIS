using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>The engines a LEXIS build unpacks from itself: one folder per build, named by its zip's SHA-256 in hex (by its length before 2026-12-08)
/// (ALEAPP bare, iLEAPP after "ileapp-"), first unpacked into "&lt;name&gt;.tmp-&lt;guid&gt;" and then renamed.</summary>
public static class EngineCache
{
    static readonly Regex Folder = new(@"^(ileapp-)?[0-9a-f]+(\.(tmp|del)-[0-9a-f]{32})?$");

    /// <summary>Deletes the engine folders under <paramref name="root"/> other than <paramref name="keep"/>: those of
    /// other builds (older or newer: a folder name does not say which) and the unpacks a closed run left. Only the
    /// families (ALEAPP, iLEAPP) of <paramref name="keep"/>, so a build without an engine leaves that engine's folders
    /// alone, and none created at or after <paramref name="before"/>. A folder in use (an engine running from it) stays whole and is counted.</summary>
    public static int Sweep(string root, IReadOnlyCollection<string> keep, DateTime before)
    {
        if (!Directory.Exists(root)) return 0;
        var families = keep.Select(Family).ToHashSet();
        var left = 0;
        foreach (var d in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (!Folder.IsMatch(d.Name) || keep.Contains(d.Name) || !families.Contains(Family(d.Name)) || d.CreationTimeUtc >= before) continue;
            // renamed first: Windows refuses while a file inside is open or a process works in it (an engine runs with its
            // folder as working directory), where a delete would go file by file and leave a running engine half there
            var gone = Path.Combine(root, d.Name.Split('.')[0] + ".del-" + Guid.NewGuid().ToString("N"));
            try { d.MoveTo(gone); Directory.Delete(gone, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left++; }
        }
        return left;
    }

    static string Family(string folder) => folder.StartsWith("ileapp-", StringComparison.Ordinal) ? "ileapp" : "aleapp";
}
