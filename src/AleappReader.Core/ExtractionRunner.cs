using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>Where a LEAPP lives (Tool "aleapp" for Android, "ileapp" for iOS): a source checkout run by Python, or a
/// built exe. The two share their command line, plugin loader and LAVA output.</summary>
public sealed record AleappInstall(string? PythonExe, string? AleappDir, string? AleappExe, string Tool = "aleapp")
{
    public string Name => Tool == "ileapp" ? "iLEAPP" : "ALEAPP";
    public bool IsSource => !string.IsNullOrEmpty(PythonExe) && !string.IsNullOrEmpty(AleappDir) &&
                            File.Exists(Path.Combine(AleappDir, Tool + ".py"));
    public bool IsValid => IsSource || (!string.IsNullOrEmpty(AleappExe) && File.Exists(AleappExe));

    /// <summary>A development build's engine: the checkout in the LEXIS source tree (beside AleappReader.slnx) the app was
    /// built in, run by that checkout's own .venv. Never a LEAPP found in any other parent folder, nor the python of PATH:
    /// a build started from a folder others can write to would run their code.</summary>
    public static AleappInstall Detect(string startDir, string tool = "aleapp")
    {
        for (var d = new DirectoryInfo(startDir); d is not null; d = d.Parent)
        {
            if (!File.Exists(Path.Combine(d.FullName, "AleappReader.slnx"))) continue;
            var dir = Path.Combine(d.FullName, tool.ToUpperInvariant());
            var venv = Path.Combine(dir, ".venv", "Scripts", "python.exe");
            if (File.Exists(Path.Combine(dir, tool + ".py")) && File.Exists(venv)) return new AleappInstall(venv, dir, null, tool);
            break;
        }
        return new AleappInstall(null, null, null, tool);
    }
}

public sealed record PluginInfo(string Name, string Category, string Artifact, string Module);

/// <summary>Where a LEAPP run stands, read off the lines ALEAPP and iLEAPP print around each artifact:
/// "[n/N] name [module] artifact started", "No file found", "name [module] artifact completed in"/"failed after".</summary>
public sealed partial class RunProgress
{
    public int Done { get; private set; }
    public int Total { get; private set; }
    public int Failed { get; private set; }
    public int NoFiles { get; private set; }
    /// <summary>The artifact running now, "name [module]"; empty before the first and after the last.</summary>
    public string Current { get; private set; } = "";
    public string Phase => Total == 0 ? "Reading the input" : Done < Total ? "Parsing artifacts" : "Writing the report";

    [GeneratedRegex(@"^\[(\d+)/(\d+)\] (.+ \[[^\]]+\]) artifact started")] private static partial Regex Started();
    [GeneratedRegex(@" \[[^\]]+\] artifact (completed in|failed after) ")] private static partial Regex Ended();
    [GeneratedRegex(@"^\[(\d+)/(\d+)\] ")] private static partial Regex Counter(); // a start line worded otherwise still sets the total

    /// <summary>A copy for the UI thread, which reads it while the next lines arrive.</summary>
    public RunProgress Snapshot() => (RunProgress)MemberwiseClone();

    /// <summary>Takes one log line; true when the state changed.</summary>
    public bool Feed(string line)
    {
        if (Started().Match(line) is { Success: true } s)
        {
            if (!int.TryParse(s.Groups[2].Value, out var total)) return false; // a line of the engine never stops LEXIS
            (Total, Current) = (total, s.Groups[3].Value);
            return true;
        }
        if (Total == 0 && Counter().Match(line) is { Success: true } c && int.TryParse(c.Groups[2].Value, out var n)) { Total = n; return true; }
        if (line == "No file found") { NoFiles++; return true; }
        if (Ended().Match(line) is not { Success: true } e) return false;
        Done++;
        if (e.Groups[1].Value == "failed after") Failed++;
        if (Done >= Total) Current = "";
        return true;
    }
}

/// <param name="Hash">The algorithm LEAPP hashes every file the modules read with (md5, sha1, sha256), or null for none.</param>
/// <param name="FolderName">The report's folder under OutputDir (<see cref="ExtractionRunner.ReportName"/>), or null for
/// LEAPP's own dated name.</param>
public sealed record ExtractionOptions(string InputType, string InputPath, string OutputDir,
    IReadOnlyCollection<string>? Plugins, IReadOnlyDictionary<string, string>? CaseData, string? ImagePassword, string? Keychain = null,
    string? Hash = null, string? FolderName = null, string? CustomArtifacts = null);

/// <summary>Runs ALEAPP or iLEAPP as a child process. Arguments go through ArgumentList: no shell, no quoting bugs.</summary>
public static partial class ExtractionRunner
{
    public static string[] InputTypes(string tool) => tool == "ileapp" ? ["fs", "tar", "zip", "gz", "itunes", "raw"] : ["fs", "tar", "zip", "gz", "raw", "ab", "ram"];

    const string ListScript = """
        import json, sys
        sys.path.insert(0, '.')
        from scripts.plugin_loader import PluginLoader
        out = [{"name": p.name, "category": p.category or "", "artifact": (p.artifact_info or {}).get("name") or p.name,
                "module": p.module_name} for p in PluginLoader().plugins]
        print("@@PLUGINS@@" + json.dumps(out))
        """;

    /// <summary>The file build.ps1 writes beside a bundled aleapp.exe: ListScript's output for that build.</summary>
    public const string PluginsFile = "plugins.json";

    /// <summary>Lists ALEAPP's plugins: from a source checkout, or from plugins.json beside a built aleapp.exe.</summary>
    public static async Task<IReadOnlyList<PluginInfo>> ListPluginsAsync(AleappInstall inst, CancellationToken ct = default)
    {
        if (!inst.IsSource)
        {
            var json = inst.AleappExe is null ? null : Path.Combine(Path.GetDirectoryName(inst.AleappExe)!, PluginsFile);
            return json is not null && File.Exists(json) ? ParsePlugins(await File.ReadAllTextAsync(json, ct)) : [];
        }
        var script = Path.Combine(TempWork.Root, $"aleapp_list_{Guid.NewGuid():N}.py");
        await File.WriteAllTextAsync(script, ListScript, ct);
        try
        {
            var psi = Psi(inst.PythonExe!, inst.AleappDir!);
            psi.ArgumentList.Add(script);
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            _ = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            var line = (await stdout).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("@@PLUGINS@@"));
            if (line is null) throw new InvalidOperationException(inst.Name + " did not list its plugins. Check the Python environment.");
            return ParsePlugins(line["@@PLUGINS@@".Length..]);
        }
        finally { File.Delete(script); }
    }

    static List<PluginInfo> ParsePlugins(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => new PluginInfo(
            e.GetProperty("name").GetString()!, e.GetProperty("category").GetString()!,
            e.GetProperty("artifact").GetString()!, e.GetProperty("module").GetString()!))
            .OrderBy(x => x.Category).ThenBy(x => x.Artifact).ToList();
    }

    /// <summary>The algorithms LEAPP's --hash takes.</summary>
    public static readonly string[] HashAlgorithms = ["md5", "sha1", "sha256"];

    /// <summary>Input, output and hashing arguments. LEAPP records the times the extraction records of every file the
    /// modules read in the report (_file_path_list) on every run, so the Details show them with no extraction at hand
    /// (ExtractionFiles.ReportTimes); --hash adds each file's digest, only when the examiner asks for one.</summary>
    public static IReadOnlyList<string> LeappArgs(ExtractionOptions o)
    {
        List<string> args = ["-t", o.InputType, "-i", o.InputPath, "-o", o.OutputDir];
        if (!string.IsNullOrEmpty(o.FolderName)) args.AddRange(["--custom_output_folder", o.FolderName]);
        // Task 108: the modules LEXIS wrote and the examiner installed, loaded beside LEAPP's own
        if (!string.IsNullOrEmpty(o.CustomArtifacts)) args.AddRange(["--custom_artifacts_path", o.CustomArtifacts]);
        if (o.Hash is null) return args;
        if (!HashAlgorithms.Contains(o.Hash)) throw new ArgumentException("Unknown hash algorithm: " + o.Hash);
        args.AddRange(["--hash", o.Hash]);
        return args;
    }

    /// <summary>A name for the report's folder and archive: the first of <paramref name="candidates"/> given (the exhibit,
    /// the case, the device), with the characters LEAPP refuses in a folder name (Windows' and the apostrophe) as "_";
    /// " (2)", " (3)"… when <paramref name="outputDir"/> already holds a folder or a .zip of that name.</summary>
    public static string ReportName(string outputDir, params string?[] candidates)
    {
        var bad = Path.GetInvalidFileNameChars().Append('\'').ToHashSet();
        var raw = candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim() ?? "";
        var name = new string(raw.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        if (name.Length > 80) name = name[..80];
        name = name.Trim(' ', '.');
        if (name == "") name = "LEXIS_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
        bool Taken(string n) => outputDir != "" && Directory.Exists(Path.Combine(outputDir, n)) || File.Exists(Path.Combine(outputDir, n + ".zip"));
        var result = name;
        for (var i = 2; Taken(result); i++) result = $"{name} ({i})";
        return result;
    }

    /// <summary>Runs the extraction and returns the manifest it produced.</summary>
    public static async Task<string> RunAsync(AleappInstall inst, ExtractionOptions o, IProgress<string> log,
        IProgress<RunProgress>? progress = null, CancellationToken ct = default)
    {
        if (!inst.IsValid) throw new InvalidOperationException(inst.Name + " location is not configured.");
        if (!InputTypes(inst.Tool).Contains(o.InputType)) throw new ArgumentException("Unknown input type: " + o.InputType);
        Directory.CreateDirectory(o.OutputDir);
        // this run's own temporary folder, the engine's TEMP and TMP too: what Python's tempfile writes stays in this session
        var run = TempWork.NewFolder("run-").FullName;
        var started = DateTime.UtcNow;
        // a report folder already there is another run's (LEAPP refuses a taken one): its carving copies are never touched
        var ownReport = string.IsNullOrEmpty(o.FolderName) || !Directory.Exists(ReportDir(o.OutputDir, o.FolderName));
        try
        {
            var psi = inst.IsSource ? Psi(inst.PythonExe!, inst.AleappDir!) : Psi(inst.AleappExe!, Path.GetDirectoryName(inst.AleappExe)!);
            psi.Environment["TEMP"] = psi.Environment["TMP"] = psi.Environment["TMPDIR"] = run; // TMPDIR: Python reads it first
            if (inst.IsSource) psi.ArgumentList.Add(Path.Combine(inst.AleappDir!, inst.Tool + ".py"));
            foreach (var a in LeappArgs(o)) psi.ArgumentList.Add(a);

            if (o.Plugins is { Count: > 0 })
            {
                var profile = Path.Combine(run, $"reader_{Guid.NewGuid():N}.{(inst.Tool == "ileapp" ? "ilprofile" : "alprofile")}");
                await File.WriteAllTextAsync(profile, JsonSerializer.Serialize(new { leapp = inst.Tool, format_version = 1, plugins = o.Plugins }), ct);
                psi.ArgumentList.Add("-m"); psi.ArgumentList.Add(profile);
            }
            if (o.CaseData is { Count: > 0 })
            {
                var cd = Path.Combine(run, $"reader_{Guid.NewGuid():N}.lcasedata");
                await File.WriteAllTextAsync(cd, JsonSerializer.Serialize(new { leapp = "case_data", case_data_values = o.CaseData }), ct);
                psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(cd);
            }
            if (!string.IsNullOrEmpty(o.ImagePassword))
            {
                // Passed through the environment, never on the command line where other processes can read it.
                psi.Environment["ALEAPP_READER_IMAGE_PW"] = o.ImagePassword;
                psi.ArgumentList.Add("--image_password_env"); psi.ArgumentList.Add("ALEAPP_READER_IMAGE_PW");
            }
            if (!string.IsNullOrEmpty(o.Keychain))
            {
                // The keys captured beside the extraction: an iOS keychain, or an Android keystore export
                if (!File.Exists(o.Keychain)) throw new ArgumentException("Key file not found: " + o.Keychain);
                psi.ArgumentList.Add(inst.Tool == "ileapp" ? "--keychain" : "--keystore"); psi.ArgumentList.Add(o.Keychain);
            }

            log.Report("> " + Path.GetFileName(psi.FileName) + " " + string.Join(" ", psi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
            using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var state = new RunProgress();
            void OnLine(string? line)
            {
                if (line is null) return;
                log.Report(line);
                lock (state) if (state.Feed(line)) progress?.Report(state.Snapshot()); // stdout and stderr arrive on two threads
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Start();
            p.StandardInput.Close(); // nothing may prompt: a missing password fails instead of hanging
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            // Killed inside Cancel() itself, not in a continuation: LEXIS closing mid-run must not leave the tool running.
            using (ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }))
                try { await p.WaitForExitAsync(ct); }
                catch (OperationCanceledException) { p.WaitForExit(5000); throw; } // the killed engine lets go of its files before they are deleted
            if (p.ExitCode != 0) throw new InvalidOperationException($"{inst.Name} exited with code {p.ExitCode}.");

            return FindManifest(o.OutputDir, o.FolderName, started)
                   ?? throw new FileNotFoundException(inst.Name + " finished but no LAVA manifest was written.", o.OutputDir);
        }
        finally
        {
            TempWork.DeleteTree(run);
            if (ownReport) DeleteCarving(ReportDir(o.OutputDir, o.FolderName), started);
        }
    }

    static string ReportDir(string outputDir, string? folderName) => string.IsNullOrEmpty(folderName) ? outputDir : Path.Combine(outputDir, folderName);

    /// <summary>Deletes the decrypted database copies (lexis_carving_*) LEXIS's modules make in the report folder: removed by
    /// the engine at its exit, which a killed or crashed run never reaches. With no folder name LEAPP names the report folder
    /// inside <paramref name="report"/>: only folders made since <paramref name="startedUtc"/>, never another run's.</summary>
    static void DeleteCarving(string report, DateTime startedUtc)
    {
        try
        {
            var top = new DirectoryInfo(report);
            if (!top.Exists) return;
            foreach (var d in top.EnumerateDirectories().Where(d => d.CreationTimeUtc >= startedUtc).Prepend(top))
                foreach (var c in d.EnumerateDirectories("lexis_carving_*")) TempWork.DeleteTree(c.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The manifest this run wrote: in its own report folder (LEAPP writes it at output/folder name), so a run
    /// another LEXIS makes at the same time in the same output folder is never taken for it; the newest since the start.</summary>
    public static string? FindManifest(string outputDir, string? folderName, DateTime startedUtc)
    {
        var dir = ReportDir(outputDir, folderName);
        if (!Directory.Exists(dir)) return null;
        return CaseSession.ManifestNames
            .SelectMany(n => Directory.EnumerateFiles(dir, n, SearchOption.AllDirectories))
            .Where(f => File.GetLastWriteTimeUtc(f) >= startedUtc.AddMinutes(-1))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    [GeneratedRegex("[0-9A-Fa-f]{40}|[0-9A-Fa-f]{8}-[0-9A-Fa-f]{16}")] private static partial Regex Udid();

    /// <summary>A keychain plist captured beside the extraction, such as <c>UDID_keychain.plist</c> next to it
    /// or a folder or two up: the one naming the device's UDID found in the extraction's path, else the only one; null
    /// when there is none or several and none names the device. <paramref name="patterns"/> picks another kind of key file,
    /// such as <see cref="KeystorePatterns"/>.</summary>
    public static string? KeychainBeside(string input, params string[] patterns)
    {
        if (patterns.Length == 0) patterns = ["*keychain*.plist"];
        var found = new List<string>();
        var d = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(input));
        for (var i = 0; i < 3 && !string.IsNullOrEmpty(d); i++, d = Path.GetDirectoryName(d))
        {
            try { foreach (var p in patterns) found.AddRange(Directory.EnumerateFiles(d, p)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var udids = Udid().Matches(input).Select(m => m.Value).ToList();
        return found.FirstOrDefault(f => udids.Any(u => Path.GetFileName(f).Contains(u, StringComparison.OrdinalIgnoreCase)))
               ?? (found.Count == 1 ? found[0] : null);
    }

    /// <summary>An Android keystore export captured beside the extraction, such as <c>SERIAL_android_keystore.zip</c>.</summary>
    public static readonly string[] KeystorePatterns = ["*keystore*.zip", "*keystore*.json"];

    /// <summary>The keychain dump a zip extraction carries (a backup_keychain_v2.plist, an iTunes keychain-backup.plist),
    /// which iLEAPP reads when no other is given; null when it carries none.</summary>
    public static string? KeychainInside(string zip)
    {
        try
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(zip);
            return z.Entries.FirstOrDefault(e => e.Name is "backup_keychain_v2.plist" or "keychain-backup.plist")?.FullName;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What the run said about the keys supplied, from its screen log in the report: iLEAPP's "Keychain:" and
    /// ALEAPP's "Keystore:" lines and the Find My key lines (BeaconStore, FMIPDataManager),
    /// or null when the report keeps no log (a portable case without _HTML).</summary>
    public static IReadOnlyList<string>? KeychainLog(string reportRoot) => ScreenLog(reportRoot)?
        .Where(l => l.StartsWith("Keychain:", StringComparison.Ordinal) || l.StartsWith("Keystore:", StringComparison.Ordinal)
                    || l.Contains("BeaconStore", StringComparison.Ordinal) || l.Contains("FMIPDataManager", StringComparison.Ordinal))
        .Distinct().ToList();

    /// <summary>Why each artifact that failed did, by artifact name: the last "Error was" line the run logged between
    /// the artifact's start and its "failed after" line (empty when it logged none). Null when the report keeps no log.</summary>
    public static IReadOnlyDictionary<string, string>? FailureReasons(string reportRoot)
    {
        if (ScreenLog(reportRoot) is not { } lines) return null;
        var reasons = new Dictionary<string, string>();
        var error = "";
        foreach (var l in lines)
            if (l.Contains("] artifact started", StringComparison.Ordinal)) error = "";
            else if (l.StartsWith("Error was ", StringComparison.Ordinal)) error = l["Error was ".Length..];
            else if (l.IndexOf("] artifact failed after ", StringComparison.Ordinal) is > 0 and var end
                     && l.LastIndexOf(" [", end, StringComparison.Ordinal) is > 0 and var name)
                reasons[l[..name]] = error;
        return reasons;
    }

    /// <summary>The LEXIS extensions the run did not apply, where the public LEAPP module or artifact ran instead
    /// (plugin_loader and lexis_common log "LEXIS extension X not applied[ to 'key']: ..."). Null without a log.</summary>
    public static IReadOnlyList<string>? LexisNotApplied(string reportRoot) => ScreenLog(reportRoot)?
        .Select(l => NotApplied().Match(l)).Where(m => m.Success)
        .Select(m => m.Groups[2].Success ? $"{m.Groups[1].Value} ({m.Groups[2].Value})" : m.Groups[1].Value)
        .Distinct().ToList();

    [GeneratedRegex(@"^LEXIS extension (\S+) not applied(?: to '([^']+)')?: ")] private static partial Regex NotApplied();

    /// <summary>The lines of the run's screen log the report keeps, or null when it keeps none.</summary>
    static IEnumerable<string>? ScreenLog(string reportRoot)
    {
        var log = Path.Combine(reportRoot, "_HTML", "_Script_Logs", "Screen_Output.html");
        return File.Exists(log)
            ? File.ReadLines(log).SelectMany(l => l.Split("<br>", StringSplitOptions.TrimEntries)).Select(l => System.Net.WebUtility.HtmlDecode(l) ?? "")
            : null;
    }

    /// <summary>The keychains the Keychain artifacts were read from, each with their records: iLEAPP logs a keychain only
    /// when a supplied one fails, so one it read (inside the extraction or supplied) shows only here.</summary>
    public static IReadOnlyList<(string Path, long Records)> KeychainRead(IEnumerable<ArtifactInfo> artifacts) =>
        [.. artifacts.Where(a => a.Category == "Keychain" && a.RecordCount > 0 && !string.IsNullOrEmpty(a.SourcePath))
            .GroupBy(a => a.SourcePath!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Sum(a => a.RecordCount)))];

    static ProcessStartInfo Psi(string exe, string workDir)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        LeLicence.AddTo(LeLicence.Current, psi.Environment,DateOnly.FromDateTime(DateTime.Today)); // the key in the environment, never in the logged arguments
        return psi;
    }
}
