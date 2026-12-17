using System.IO;
using System.IO.Compression;
using AleappReader.Core;

namespace AleappReader.App;

/// <summary>The ALEAPP and iLEAPP builds (PyInstaller one-folder, zipped by build.ps1) embedded in this exe: unpacked
/// once per build into %LOCALAPPDATA%\AleappReader\engine, so no LEAPP folder or Python is needed on the machine.
/// <c>tool</c> is "aleapp" or "ileapp".</summary>
static class BundledEngine
{
    static string Resource(string tool) => tool + "-engine.zip";

    static Stream? Open(string tool) => typeof(BundledEngine).Assembly.GetManifestResourceStream(Resource(tool));

    public static bool Available(string tool) => typeof(BundledEngine).Assembly.GetManifestResourceInfo(Resource(tool)) is not null;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<string?>> Dirs = new();

    /// The zip's SHA-256 names the build (hashed once per run), so another build of the same size never reuses this folder.
    static string? Dir(string tool) => Dirs.GetOrAdd(tool, t => new(() =>
    {
        using var s = Open(t);
        return s is null ? null : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AleappReader", "engine", (t == "aleapp" ? "" : t + "-") + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s))[..16].ToLowerInvariant());
    })).Value;

    /// <summary>The tool's exe if this build is already unpacked, else null.</summary>
    public static string? Ready(string tool) =>
        Dir(tool) is { } d && File.Exists(Path.Combine(d, tool + ".exe")) ? Path.Combine(d, tool + ".exe") : null;

    /// <summary>Unpacks the engine if needed (into a temp folder, then renamed, so a half-unpacked one is never used).</summary>
    public static string Ensure(string tool)
    {
        if (Ready(tool) is { } exe) return exe;
        var dir = Dir(tool) ?? throw new InvalidOperationException($"This build carries no {tool} engine.");
        var tmp = dir + ".tmp-" + Guid.NewGuid().ToString("N");
        using (var s = Open(tool)!) ZipFile.ExtractToDirectory(s, tmp);
        try { Directory.Move(tmp, dir); }
        catch (IOException) when (Ready(tool) is not null) { Directory.Delete(tmp, true); } // another instance won the race
        return Ready(tool) ?? throw new FileNotFoundException($"The bundled engine has no {tool}.exe.", dir);
    }

    /// <summary>The tool to run: the built-in one (unpacked if needed), else the source checkout of a development build;
    /// null when neither is here.</summary>
    public static AleappInstall? Engine(string tool) => Available(tool) ? new(null, null, Ensure(tool), tool)
        : AleappInstall.Detect(AppContext.BaseDirectory, tool) is { IsValid: true } d ? d : null;

    /// <summary>Deletes the engines of other builds and the unpacks a closed run left; folders still in use stay. Two
    /// builds used in turn delete each other's, so each unpacks its own again (about a minute) on its first extraction.</summary>
    public static void Sweep(DateTime before)
    {
        var keep = new[] { "aleapp", "ileapp" }.Select(Dir).OfType<string>().ToList();
        if (keep.Count > 0) EngineCache.Sweep(Path.GetDirectoryName(keep[0])!, keep.Select(Path.GetFileName).OfType<string>().ToList(), before);
    }
}
