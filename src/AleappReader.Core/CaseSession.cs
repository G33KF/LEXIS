using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>An opened ALEAPP case: the manifest, its folder and read-only access to its databases.</summary>
public sealed class CaseSession : IDisposable
{
    public static readonly string[] ManifestNames = ["_lava_data.lava", "_lava_data.json"];

    public string ManifestPath { get; }
    public string RootDir { get; }
    public LavaManifest Manifest { get; }
    public string DbPath { get; }
    public string TimelinePath => Path.Combine(RootDir, "_Timeline", "tl.db");
    public bool HasTimeline => File.Exists(TimelinePath);
    /// <summary>Set when the case came out of a portable case zip; the temp folder is deleted on dispose.</summary>
    public string? ExtractedTempDir { get; private init; }
    public TagStore Tags { get; }
    /// <summary>The zip the case was opened from, null for a folder.</summary>
    public string? PackagePath { get; }
    /// <summary>The portable case checked against SHA256SUMS.txt and its signature when it was opened; null when the
    /// zip is not a portable case or the case is a folder.</summary>
    public PackageCheck? Package { get; private init; }
    /// <summary>A portable case's media, left in the zip and read from it when shown.</summary>
    public DeferredFiles? Deferred { get; private init; }

    Lazy<ExtractionFiles?> _extraction;
    readonly List<ExtractionFiles> _opened = []; // every extraction opened, the replaced ones too (views may still read one): disposed with the session
    /// <summary>The extraction the report was made from, listed on first use (slow for big zips: call off the UI thread).</summary>
    public ExtractionFiles? Extraction => _extraction.Value;

    readonly string _locatedFile;
    /// <summary>Where the examiner said the extraction is now, on this machine; null when not set. Kept under
    /// %LOCALAPPDATA%, never in the case or a portable case, so an examiner's path never travels with the report.</summary>
    public string? LocatedExtraction { get; private set; }

    /// <summary>Points the case at the extraction's new location (null: back to the recorded one).</summary>
    public void LocateExtraction(string? path)
    {
        if (path is null) File.Delete(_locatedFile);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_locatedFile)!);
            File.WriteAllText(_locatedFile, Path.GetFullPath(path));
        }
        LocatedExtraction = path is null ? null : Path.GetFullPath(path);
        lock (_opened) _extraction = new Lazy<ExtractionFiles?>(OpenExtraction);
    }

    /// <summary>Opens the encrypted backup this case was made from with its password, for this session only: the
    /// password is not kept or written anywhere. A wrong password throws CryptographicException.</summary>
    public void UnlockExtraction(string password)
    {
        var x = ExtractionFiles.Open(EvidenceOrigin.InputPath(this), password) ?? throw new IOException("The extraction is not reachable.");
        lock (_opened)
        {
            if (_closing.IsCancellationRequested) { x.Dispose(); return; } // closed meanwhile
            _opened.Add(x);
            _extraction = new Lazy<ExtractionFiles?>(x);
        }
    }

    readonly string _historyFile;
    /// <summary>The searches run on this case, newest first; kept under %LOCALAPPDATA% on this machine, never in the case.</summary>
    public IReadOnlyList<string> SearchHistory
    {
        get
        {
            try { return File.Exists(_historyFile) ? File.ReadAllLines(_historyFile).Where(l => l != "").ToList() : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    public void AddSearch(string query)
    {
        query = query.Trim().ReplaceLineEndings(" ");
        if (query == "") return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_historyFile)!);
            File.WriteAllLines(_historyFile, SearchHistory.Where(q => q != query).Prepend(query).Take(50));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // history is a convenience
    }

    public void RemoveSearch(string query)
    {
        try { if (File.Exists(_historyFile)) File.WriteAllLines(_historyFile, SearchHistory.Where(q => q != query)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void ClearSearchHistory()
    {
        try { File.Delete(_historyFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>When set, text searches and filters leave out the technical columns (<see cref="TechnicalColumns"/>).</summary>
    public bool SkipTechnical { get; set; }
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyCollection<string>> _technical = new();

    /// <summary>The columns a text search skips in this artifact: none unless <see cref="SkipTechnical"/>.</summary>
    public IReadOnlyCollection<string>? SearchSkips(ArtifactInfo a)
    {
        if (!SkipTechnical) return null;
        return _technical.GetOrAdd(a.TableName, _ =>
        {
            try { using var con = OpenDb(); return TechnicalColumns.Of(con, a); }
            catch (SqliteException) { return []; }
        });
    }

    CaseSession(string manifestPath, string? tempDir, string? zipPath = null, PackageCheck? package = null)
    {
        (PackagePath, Package) = (zipPath is null ? null : Path.GetFullPath(zipPath), package);
        ManifestPath = Path.GetFullPath(manifestPath);
        RootDir = Path.GetDirectoryName(ManifestPath)!;
        Manifest = LavaManifest.Load(ManifestPath);
        // LAVA resolves the database relative to the manifest, so a moved case still opens.
        DbPath = Path.Combine(RootDir, Path.GetFileName(Manifest.DbName));
        if (!File.Exists(DbPath)) throw new FileNotFoundException("LAVA database not found beside the manifest.", DbPath);
        ExtractedTempDir = tempDir;
        Tags = zipPath is null ? new TagStore(RootDir) : TagStore.ForPackage(zipPath, RootDir, package?.Root);
        _extraction = new Lazy<ExtractionFiles?>(OpenExtraction);
        AiDbPath = AiReadTables.PathFor(this);
        RefreshAiTables();
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(zipPath ?? RootDir).ToLowerInvariant())))[..16];
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AleappReader");
        _locatedFile = Path.Combine(local, "extraction", key + ".txt");
        _historyFile = Path.Combine(local, "searches", key + ".txt");
        try { LocatedExtraction = File.Exists(_locatedFile) ? File.ReadAllText(_locatedFile).Trim() is { Length: > 0 } p ? p : null : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Opens a case from a manifest file, a report folder (searched recursively) or a zip. A portable case zip is
    /// checked against SHA256SUMS.txt and its signature first (<see cref="Package"/>) and unpacked without the extraction's
    /// files, which are read from the zip.</summary>
    public static CaseSession Open(string path, CancellationToken ct = default)
    {
        if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            // listed first: a zip with no report (an extraction opened by mistake) is neither hashed nor unpacked into %TEMP%
            using (var z = System.IO.Compression.ZipFile.OpenRead(path))
                if (!z.Entries.Any(e => ManifestNames.Contains(e.Name, StringComparer.OrdinalIgnoreCase)))
                    throw new FileNotFoundException("No LAVA manifest inside the zip.", path);
            var check = PortableCase.Check(path, ct);
            var temp = Path.Combine(TempWork.Root, "AleappReader", Guid.NewGuid().ToString("N"));
            try
            {
                var deferred = PortableCase.Extract(path, temp, check is null ? null : $"{PortableCase.CaseDir}/{PortableCase.ExtractionDir}/",
                    check is null ? null : PortableCase.IsMedia, check);
                var manifest = FindManifest(temp) ?? throw new FileNotFoundException("No LAVA manifest inside the zip.", path);
                return new CaseSession(manifest, temp, path, check) { Deferred = check is null ? null : new DeferredFiles(path, deferred, check.Sums) };
            }
            catch
            {
                try { Directory.Delete(temp, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
        }
        if (File.Exists(path)) return new CaseSession(path, null);
        if (Directory.Exists(path))
            return new CaseSession(FindManifest(path) ?? throw new FileNotFoundException(
                "No _lava_data.lava found in this folder. Select an ALEAPP report folder.", path), null);
        throw new FileNotFoundException("Path not found.", path);
    }

    /// <summary>Newest manifest in the folder or below it (ALEAPP nests reports in ALEAPP_Reports_*).</summary>
    public static string? FindManifest(string dir) =>
        ManifestNames.SelectMany(n => Directory.EnumerateFiles(dir, n, SearchOption.AllDirectories))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

    /// <summary>Evidence databases are only ever opened read-only.</summary>
    public SqliteConnection OpenDb()
    {
        var con = OpenReadOnly(DbPath);
        if (!File.Exists(AiDbPath)) return con;
        // the tables LEXIS read with an AI recipe: attached to the read-only connection, so read-only too; named unqualified
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"ATTACH DATABASE $p AS {AiReadTables.Schema}";
        cmd.Parameters.AddWithValue("$p", AiDbPath);
        try { cmd.ExecuteNonQuery(); }
        catch (SqliteException) { } // unreadable: the report's own tables still open
        return con;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<ArtifactInfo, IReadOnlyList<AppPart>> _parts = new();

    /// <summary>The artifact by the app of its rows (<see cref="AppCatalog.PartsByApp"/>), read once.</summary>
    public IReadOnlyList<AppPart> PartsByApp(ArtifactInfo a) => _parts.GetOrAdd(a, x =>
    {
        if (!AppCatalog.SplitsByApp(x)) return [new(x.Category, null, x.RecordCount)];
        using var con = OpenDb();
        return AppCatalog.PartsByApp(con, x);
    });

    /// <summary>The case's own database of the tables read with an AI recipe (<see cref="AiReadTables"/>).</summary>
    public string AiDbPath { get; }

    /// <summary>Lists the tables read with an AI recipe as artifacts after the report's (on opening, and after a reading).</summary>
    public void RefreshAiTables() => Manifest.SetLexisTables(AiReadTables.Load(AiDbPath));

    public static SqliteConnection OpenReadOnly(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        var con = new SqliteConnection(cs.ToString());
        con.Open();
        con.CreateFunction<string, string?, bool>("regexp", ArtifactQuery.RegexMatch, isDeterministic: true); // "/regex/" filters
        // a datetime cell as the grid shows it, "yyyy-MM-dd HH:mm:ss" in the display zone, for text searches (SearchQuery.AtomSql);
        // with another date format chosen, also in that format ("01/05/2024 10:00:00"), the one the examiner reads and types
        // ponytail: one managed call per datetime cell outside UTC; a per-span offset table if 20M-row searches get slow
        con.CreateFunction<object?, string?>("shown_time",
            v => ValueFormatter.TryEpoch(v, out var t) && ValueFormatter.FormatTime(t)[..19] is var iso
                ? ValueFormatter.DateFormat == "yyyy-MM-dd" ? iso : iso + " " + ValueFormatter.Shown(iso) : null);
        return con;
    }

    /// <summary>Resolves a path stored relative to the case root, refusing anything that escapes it.</summary>
    public string? ResolveInCase(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        var full = Path.GetFullPath(Path.IsPathRooted(relative) ? relative : Path.Combine(RootDir, relative));
        var root = RootDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return full;
        // Older manifests store absolute paths from the machine that ran ALEAPP: fall back to the relative tail.
        var marker = relative.Replace('\\', '/').IndexOf("/media/", StringComparison.OrdinalIgnoreCase);
        return marker >= 0 ? ResolveInCase(relative[(marker + 1)..]) : null;
    }

    /// <summary>The device file a picture rendered for display was made from (<see cref="MediaRef.RenderedFrom"/>), under the
    /// rendering's media id so its checks and AI results stay one image's: the LEAPP's copy in the report's data/ (the module
    /// read that file), else a read-only copy of the extraction's file; null when neither has it.</summary>
    public (MediaRef File, bool InReport)? OriginalOf(MediaRef m)
    {
        if (m.RenderedFrom is not { } recorded) return null;
        if (Kept(m) is { } kept) return (kept, true);
        // ponytail: each original copied out stays in the case's copy folder until the case closes (one HEIC at a time)
        return Extraction is { } x && x.Locate(recorded) is { } rel && x.CopyOut(rel) is { } c ? (x.ToMedia(rel, c) with { RefId = m.RefId }, false) : null;
    }

    /// <summary>The LEAPP's copy in the report's data/ of the file a rendering was made from, on disk or in a portable
    /// case's zip; null when the report has none.</summary>
    MediaRef? Kept(MediaRef m) =>
        m.RenderedFrom is { } recorded && ResolveInCase(Path.Combine("data", recorded.Replace('\\', '/').TrimStart('/'))) is { } path
        && (m with { Name = Path.GetFileName(path), MimeType = null, ExtractionPath = null, FullPath = path, Embedded = false }) is { Exists: true } kept
            ? kept : null;

    /// <summary><paramref name="use"/> on a read-only stream of the original of a rendering (<see cref="OriginalOf"/>) read
    /// where it is, nothing copied (the indicators of every picture); default when there is none or it cannot be read.</summary>
    public T? ReadOriginal<T>(MediaRef m, Func<Stream, T> use)
    {
        if (Kept(m) is { } kept)
            try { using var f = kept.OpenRead(); return use(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return default; }
        return m.RenderedFrom is { } recorded && Extraction is { } x && x.Locate(recorded) is { } rel ? x.Read(rel, use) : default;
    }

    /// <summary>The folders of the copies of extraction files this case made (<see cref="ExtractionFiles.CopyOut"/>).</summary>
    public List<string> CopyDirs()
    {
        lock (_opened) return _opened.Select(x => x.CopyDir).ToList();
    }

    readonly CancellationTokenSource _closing = new();
    /// <summary>Cancelled when the report closes: the background jobs on it stop (Task 102).</summary>
    public CancellationToken Closing => _closing.Token;

    /// <summary>The extraction's files; closed at once when the report closed while they were being listed: Dispose
    /// cancels Closing before it takes the lock, so under the lock either Dispose will close it or Closing is seen.</summary>
    ExtractionFiles? OpenExtraction()
    {
        var x = ExtractionFiles.Open(this);
        if (x is null) return null;
        lock (_opened)
        {
            if (!_closing.IsCancellationRequested) { _opened.Add(x); return x; }
        }
        x.Dispose();
        return null;
    }

    public void Dispose()
    {
        _closing.Cancel();
        JourneyRoads.Forget(this); // cancels the report's build and closes its built road data
        SqliteConnection.ClearAllPools();
        Deferred?.Dispose();
        lock (_opened) foreach (var x in _opened) x.Dispose();
        if (ExtractedTempDir is null) return;
        try { Directory.Delete(ExtractedTempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
