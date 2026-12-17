using System.IO.Compression;

namespace AleappReader.Core;

/// <summary>
/// Figures worked out once from a report (its statistics, its timeline) and kept in a LEXIS file beside it, or under
/// LOCALAPPDATA when that folder cannot be written or the case is a zip (as <see cref="Modules.ModuleStore"/> decides):
/// read back while the report's database and its AI-read tables are the ones they were worked out from (same size and
/// date) and LEXIS is the same version; worked out again otherwise. Never in the evidence. A file that cannot be written
/// or read only costs the time of working the figures out again.
/// </summary>
public static class ReportCache
{
    /// <summary>Raised when the way a figure kept here is worked out changes, so files of the old way are not read back.</summary>
    const int Format = 1;

    public static string PathOf(CaseSession s, string id) => Path.ChangeExtension(Modules.ModuleStore.For(s, id).Db, ".bin");

    /// <summary>What the figures are worked out from: the report's database, its AI-read tables, this LEXIS (the
    /// program's version, the version of this cache's format). Taken before working them out, so a change made meanwhile
    /// leaves the file stale, not wrongly current.</summary>
    public static string Key(CaseSession s) =>
        $"{Stamp(s.DbPath)}|{Stamp(s.AiDbPath)}|{System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version}|{Format}";

    static string Stamp(string path) => File.Exists(path) ? $"{new FileInfo(path).Length}:{File.GetLastWriteTimeUtc(path).Ticks}" : "-";

    /// <summary>The figures kept for this report, or null when there are none, they are of another state of the report or
    /// of another LEXIS, or the file cannot be read.</summary>
    public static T? Read<T>(CaseSession s, string id, Func<BinaryReader, T?> read) where T : class
    {
        try
        {
            using var f = File.OpenRead(PathOf(s, id));
            using var z = new GZipStream(f, CompressionMode.Decompress);
            using var r = new BinaryReader(z);
            return r.ReadString() == Key(s) ? read(r) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException
                                       or FormatException or ArgumentException or OverflowException or NotSupportedException) { return null; }
    }

    /// <summary>Keeps the figures, written beside and moved over (a write cut short never leaves half a file); nothing when
    /// the folder cannot be written.</summary>
    public static void Write(CaseSession s, string id, string key, Action<BinaryWriter> write)
    {
        var path = PathOf(s, id);
        var part = path + "." + Environment.ProcessId + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var f = File.Create(part))
            using (var z = new GZipStream(f, CompressionLevel.Fastest))
            using (var w = new BinaryWriter(z))
            {
                w.Write(key);
                write(w);
            }
            File.Move(part, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                       or InvalidOperationException) // not kept: worked out again next time
        {
            try { File.Delete(part); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A value as JSON, length first, inside a cache file.</summary>
    public static void WriteJson<T>(BinaryWriter w, T value)
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value);
        w.Write(bytes.Length);
        w.Write(bytes);
    }

    public static T? ReadJson<T>(BinaryReader r) => System.Text.Json.JsonSerializer.Deserialize<T>(r.ReadBytes(r.ReadInt32()));
}
