using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>Which files of the extraction a portable case carries: none, the source files of its artifacts, or every
/// file the parsing read (the ones ALEAPP copied under data/).</summary>
public enum FileSystemScope { None, Sources, AllRead }

/// <summary>What goes into a portable case: the artifacts (null = every one), only their tagged records, the media
/// files, the extraction's own files.</summary>
/// <param name="TaggedFiles">Also the files tagged in Extraction Files or the gallery (a file inside an archive brings
/// the archive), whatever <paramref name="FileSystem"/> says.</param>
public sealed record PortableSelection(IReadOnlySet<string>? Tables = null, bool TaggedOnly = false, bool Media = true,
                                       FileSystemScope FileSystem = FileSystemScope.None, bool TaggedFiles = false)
{
    public string Describe() =>
        (Tables is null ? "all artifacts" : $"{Tables.Count} selected artifacts") + (TaggedOnly ? ", tagged records only" : "") +
        (Media ? "" : ", without media files") +
        FileSystem switch
        {
            FileSystemScope.Sources => ", with the artifacts' source files from the extraction",
            FileSystemScope.AllRead => ", with every file the parsing read from the extraction",
            _ => "",
        } + (TaggedFiles ? ", with the tagged files of the extraction" : "");

    /// <summary>What the portable case's file system holds, for its manifest; null when it holds none.</summary>
    public string? FileSystemContent() =>
        string.Join(" and ", new[]
        {
            FileSystem switch { FileSystemScope.Sources => "source files of the included artifacts", FileSystemScope.AllRead => "every file the parsing read", _ => null },
            TaggedFiles ? "tagged files" : null,
        }.OfType<string>()) is { Length: > 0 } s ? s : null;
}

/// <summary>An extraction file for a portable case, as a path in the extraction: read from the extraction, from
/// ALEAPP's copy when the extraction does not have it, or missing from both (Size -1).</summary>
public sealed record PortableFile(string Rel, long Size, bool FromExtraction)
{
    public string Origin => FromExtraction ? "extraction" : Size < 0 ? "missing" : "ALEAPP copy";
}

/// <summary>A portable case checked file by file against its SHA256SUMS.txt, and its signature: Problems lists the files
/// modified, missing or added; SignatureValid is null when the package is not signed; Root is the SHA-256 of
/// SHA256SUMS.txt, which names the content whatever the zip is called or wherever it is.</summary>
public sealed record PackageCheck(IReadOnlyList<string> Problems, string? Fingerprint, bool? SignatureValid, string Root)
{
    /// <summary>SHA-256 of each entry as SHA256SUMS.txt lists it.</summary>
    public IReadOnlyDictionary<string, string> Sums { get; init; } = new Dictionary<string, string>();
    public bool Intact => Problems.Count == 0 && SignatureValid != false;

    public string Describe() => Intact
        ? "Portable case intact: every file matches SHA256SUMS.txt" + (SignatureValid == true
            ? $", which is signed by the key with fingerprint {Fingerprint}. Compare it with the fingerprint the examiner gave you by another channel."
            : ". It is not signed, so who made it is not established by the package.")
        : $"Portable case ALTERED: {Problems.Count} problem(s); its content is not what was packaged.\n" + string.Join("\n", Problems.Take(30)) +
          (Problems.Count > 30 ? $"\n… and {Problems.Count - 30} more" : "");
}

/// <summary>
/// Portable case: one zip with everything the reader needs (Case/: manifest, database, timeline, media,
/// the copies of the source files, tags; SHA256SUMS.txt over every Case/ file) and the reader beside it, which opens
/// the zip it sits next to. The examiner's paths stay out; the data source is recorded as it was when the case was made.
/// </summary>
public static partial class PortableCase
{
    public const string HashFile = "SHA256SUMS.txt";
    /// <summary>The ECDSA P-256 signature (SHA-256, base64) of SHA256SUMS.txt's bytes, and the public key that checks it.</summary>
    public const string SignatureFile = "SHA256SUMS.txt.sig";
    public const string PublicKeyFile = "examiner-public-key.pem";
    public const string CaseDir = "Case";
    public const string ReaderDir = "Reader";
    /// <summary>Where a portable case keeps the extraction's files, under Case/, at their paths in the extraction.</summary>
    public const string ExtractionDir = "extraction";

    /// <summary>The artifacts a selection takes: the chosen ones, and with TaggedOnly only those with tags.</summary>
    static List<ArtifactInfo> Chosen(CaseSession s, PortableSelection sel)
    {
        var tagged = sel.TaggedOnly ? s.Tags.All().Select(t => t.TableName).ToHashSet() : null;
        return s.Manifest.Artifacts.Where(a => !AiReadTables.Is(a) && (sel.Tables?.Contains(a.TableName) ?? true) && (tagged?.Contains(a.TableName) ?? true)).ToList();
    }

    /// <summary>The extraction files the selection carries, with -wal/-shm/-journal beside each when there is one, and
    /// their sizes, for the estimate and the build. A source in neither the extraction nor data/ is listed as missing.</summary>
    public static IReadOnlyList<PortableFile> FileSystemFiles(CaseSession s, PortableSelection sel, CancellationToken ct = default)
    {
        if (sel.FileSystem == FileSystemScope.None && !sel.TaggedFiles) return [];
        var x = s.Extraction;
        var data = Path.Combine(s.RootDir, "data");
        IEnumerable<string> wanted = sel.FileSystem == FileSystemScope.Sources
            ? Chosen(s, sel).SelectMany(EvidenceOrigin.RecordedSources).Select(p => p.Replace('\\', '/').TrimStart('/'))
            : sel.FileSystem == FileSystemScope.AllRead && Directory.Exists(data)
                ? Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(data, f).Replace('\\', '/'))
            : [];
        // tagged files: a file inside an archive brings the archive, which the recipient explores in turn; a tag on a
        // report's own media file (no path in the extraction) adds nothing, the media are carried with the case
        var tagged = sel.TaggedFiles
            ? s.Tags.FileTags().Keys.Select(k => k.IndexOf(ExtractionFiles.Inside, StringComparison.Ordinal) is var cut and > 0 ? k[..cut] : k).ToHashSet(StringComparer.Ordinal)
            : [];
        var list = new List<PortableFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in wanted.Concat(tagged).Where(p => p != "" && !p.Split('/').Contains("..") && !p.Contains(':')))
            foreach (var rel in new[] { source, source + "-wal", source + "-shm", source + "-journal" })
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(rel)) continue;
                if (x?.SizeOf(rel) is long size and >= 0) list.Add(new(rel, size, true));
                else if (s.ResolveInCase(Path.Combine("data", rel)) is { } c && File.Exists(c)) list.Add(new(rel, new FileInfo(c).Length, false));
                else if (rel == source && !tagged.Contains(source)) list.Add(new(rel, -1, false));
            }
        return list;
    }

    /// <param name="reader">The reader to put beside the zip: a single-file exe, or a build folder (copied to Reader\ with
    /// "Open Case.cmd" that opens the zip); null for none.</param>
    /// <param name="signer">The examiner's key, which signs SHA256SUMS.txt; its public half goes into the package.</param>
    public static void Build(CaseSession s, string zipPath, PortableSelection sel, string? reader, string readerExe = "AleappReader.exe",
        IProgress<string>? log = null, CancellationToken ct = default, IProgress<(long Done, long Total)>? bytes = null, ECDsa? signer = null)
    {
        var staging = Path.Combine(TempWork.Root, "AleappReader", "pc_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            var (caseFiles, counts, carried) = sel.Tables is null && !sel.TaggedOnly ? (CaseFilesAll(s, sel.Media, staging), null, []) : Stage(s, staging, sel, log);
            var fs = FileSystemFiles(s, sel, ct);
            var times = CarriedTimes(s, carried.Concat(fs.Select(f => f.Rel)), ct);
            caseFiles.Insert(0, (WriteManifest(s, staging, counts, sel.Describe(), sel.FileSystemContent(), fs, times), Path.GetFileName(s.ManifestPath)));
            // written aside and moved in place when complete, so a cancelled or failed build leaves no half-written zip
            var part = zipPath + ".part";
            File.Delete(part);
            try
            {
                using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
                {
                    var sums = new StringBuilder();
                    long total = caseFiles.Sum(f => new FileInfo(f.Item1).Length) + fs.Where(f => f.Size > 0).Sum(f => f.Size), done = 0;
                    void Wrote(int n) => bytes?.Report((done += n, total));
                    foreach (var (src, rel) in caseFiles)
                    {
                        ct.ThrowIfCancellationRequested();
                        var name = $"{CaseDir}/{rel.Replace('\\', '/')}";
                        log?.Report("Adding " + name);
                        using var input = File.OpenRead(src);
                        sums.Append(AddHashed(zip, input, name, File.GetLastWriteTime(src), Wrote, ct)).Append("  ").Append(name).Append('\n');
                    }
                    AddFileSystem(s, zip, fs, sums, log, Wrote, ct);
                    Text(zip, HashFile, sums.ToString());
                    if (signer is not null)
                    {
                        Text(zip, SignatureFile, Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(sums.ToString()), HashAlgorithmName.SHA256)));
                        Text(zip, PublicKeyFile, signer.ExportSubjectPublicKeyInfoPem());
                        log?.Report("Signed by the key with fingerprint " + Fingerprint(signer));
                    }
                }
                File.Move(part, zipPath, overwrite: true);
            }
            // the disk full again while the zip closes (its directory written last) would hide the message of the first
            catch (IOException e) when (DiskFull(e)) { throw new InvalidOperationException(Loc.T("The portable case could not be written: {0}", e.Message), e); }
            finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
            if (reader is not null) PlaceReader(Path.GetDirectoryName(Path.GetFullPath(zipPath))!, Path.GetFileName(zipPath), reader, readerExe, log, ct);
            log?.Report("Portable case written: " + zipPath);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Packs a report folder, just made, as the case's archive: every file under Case/ with SHA256SUMS.txt over
    /// them, as a portable case, so LEXIS checks it on every opening. Written aside, checked, moved in place (never over
    /// an existing file); only then is the folder removed. A folder that cannot be removed stays, and the log says so.
    /// To reopen it: README.txt inside (listed in the sums) says how, and a LEXIS case file beside it (name.lexiscase,
    /// the zip as its device by a relative path, so the two move together) opens it; one already there is never replaced.</summary>
    public static void Archive(string reportDir, string zipPath, IProgress<string>? log = null, CancellationToken ct = default, string number = "")
    {
        if (File.Exists(zipPath)) throw new IOException("An archive with this name already exists: " + zipPath);
        var part = zipPath + ".part";
        File.Delete(part);
        try
        {
            using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
            {
                var sums = new StringBuilder();
                foreach (var f in Directory.EnumerateFiles(reportDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = $"{CaseDir}/{Path.GetRelativePath(reportDir, f).Replace('\\', '/')}";
                    using var input = File.OpenRead(f);
                    sums.Append(AddHashed(zip, input, name, File.GetLastWriteTime(f), null, ct)).Append("  ").Append(name).Append('\n');
                }
                using (var readme = new MemoryStream(Encoding.UTF8.GetBytes(ArchiveReadme(Path.GetFileName(zipPath)))))
                    sums.Append(AddHashed(zip, readme, ArchiveReadmeName, DateTime.Now, null, ct)).Append("  ").Append(ArchiveReadmeName).Append('\n');
                Text(zip, HashFile, sums.ToString());
            }
            if (Check(part, ct) is not { Intact: true } check)
                throw new InvalidDataException("The archive does not match what was packed; the report folder is kept: " + reportDir);
            File.Move(part, zipPath);
            log?.Report($"Case archive written and checked: {zipPath} ({check.Sums.Count} files)");
        }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        try { Directory.Delete(reportDir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Report("The report folder could not be removed: " + e.Message); }
        var caseFile = Path.ChangeExtension(zipPath, LexisCase.Extension);
        if (File.Exists(caseFile)) return;
        var label = Path.GetFileNameWithoutExtension(zipPath);
        try
        {
            new LexisCase(label, number, [new LexisDevice(Path.GetFullPath(zipPath), label, LexisCase.Palette[0])]).Save(caseFile);
            log?.Report("LEXIS case file to reopen the archive: " + caseFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { log?.Report("The LEXIS case file could not be written beside the archive (open the zip itself with File > Open LEXIS file): " + e.Message); }
    }

    public const string ArchiveReadmeName = "README.txt";

    /// <summary>The text at the root of a case archive: what it is and how to reopen it.</summary>
    public static string ArchiveReadme(string zipName) => string.Join("\r\n",
        "LEXIS case archive: " + zipName,
        "",
        "To reopen it:",
        "- open " + Path.ChangeExtension(zipName, LexisCase.Extension) + ", kept beside this zip, with LEXIS (double-click it where LEXIS was",
        "  installed with its installer, or File > Open LEXIS file in LEXIS);",
        "- or, in LEXIS, File > Open LEXIS file and choose this zip.",
        "Do not unpack it to work on it: LEXIS checks every file against SHA256SUMS.txt each time it opens it, and never writes",
        "into the zip. The case file beside it keeps the examiner's work (cases, chains of events) and is not covered by",
        "SHA256SUMS.txt.") + "\r\n";

    static void PlaceReader(string dir, string zipName, string reader, string readerExe, IProgress<string>? log, CancellationToken ct)
    {
        if (File.Exists(reader))
        {
            var dest = Path.Combine(dir, Path.GetFileName(reader));
            log?.Report("Adding the reader: " + dest);
            if (!string.Equals(Path.GetFullPath(reader), dest, StringComparison.OrdinalIgnoreCase)) File.Copy(reader, dest, true);
            return;
        }
        var target = Path.Combine(dir, ReaderDir);
        if (!Directory.Exists(reader) || string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(reader)), target, StringComparison.OrdinalIgnoreCase)) return;
        log?.Report("Adding the reader folder");
        foreach (var f in Directory.EnumerateFiles(reader, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(target, Path.GetRelativePath(reader, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, true);
        }
        File.WriteAllText(Path.Combine(dir, "Open Case.cmd"), $"@echo off\r\nstart \"\" \"%~dp0{ReaderDir}\\{readerExe}\" \"%~dp0{zipName}\"\r\n");
    }

    /// <summary>The portable case zip in a folder (one holding SHA256SUMS.txt), for a reader shipped beside it; null when
    /// there is none or more than one, so the reader never opens one of several cases by guessing.</summary>
    public static string? FindBeside(string dir)
    {
        var found = Directory.EnumerateFiles(dir, "*.zip").Where(z =>
        {
            try { using var zip = ZipFile.OpenRead(z); return zip.GetEntry(HashFile) is not null; }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
        }).Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>The times of the extraction's files the case carries (its copied files, the sources of its records and
    /// media) as the report or the extraction records them (<see cref="ExtractionFiles.TimesOf"/>): its zip records only
    /// when they were written, and the extraction may not travel.</summary>
    // ponytail: a whole-report case carries the report's _file_path_list instead; one made from a report older than the
    // times carries none for its media (the Details say to analyze again)
    static Dictionary<string, ExtractionFiles.FileTimes> CarriedTimes(CaseSession s, IEnumerable<string> paths, CancellationToken ct)
    {
        var all = new Dictionary<string, ExtractionFiles.FileTimes>(StringComparer.Ordinal);
        foreach (var p in paths.Where(p => !WindowsPath().IsMatch(p))) // an old report's path of the examiner's machine stays out
        {
            ct.ThrowIfCancellationRequested();
            if (ExtractionFiles.Normalize(p) is { Length: > 0 } k && !all.ContainsKey(k) && ExtractionFiles.TimesOf(s, p).Times is { } t) all[k] = t;
        }
        return all;
    }

    static List<(string Src, string Rel)> CaseFilesAll(CaseSession s, bool media, string staging)
    {
        var files = new List<(string, string)> { (s.DbPath, Path.GetFileName(s.DbPath)) };
        if (s.HasTimeline) files.Add((s.TimelinePath, "_Timeline/tl.db"));
        foreach (var dir in media ? ["media", "data"] : new[] { "data" })
        {
            var full = Path.Combine(s.RootDir, dir);
            // a portable case opened from its zip leaves these files there: written out (checked) so they travel too
            if (s.Deferred is { } d)
                foreach (var p in d.Paths.Where(p => p.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList())
                    d.Materialize(p);
            if (Directory.Exists(full))
                files.AddRange(Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Select(f => (f, Path.GetRelativePath(s.RootDir, f))));
        }
        if (File.Exists(s.Tags.Path)) files.Add((s.Tags.Path, TagStore.FileName));
        if (media) files.AddRange(SilkAudio.ForExport(s, staging, null)); // the voice messages already decoded, played without decoding again
        files.AddRange(Transcripts(s, staging, null));
        return files;
    }

    /// <summary>The newest transcription of each audio the case carries (<paramref name="keys"/>, [media#id]; every one when
    /// null), as the examiner left it, in an AI base of its own: the reader shows it in the Details and the chat pages.</summary>
    static List<(string Src, string Rel)> Transcripts(CaseSession s, string staging, IReadOnlySet<string>? keys)
    {
        var store = AiStore.For(s);
        if (!File.Exists(store.Path)) return [];
        var ids = store.Transcripts().Where(kv => keys?.Contains(kv.Key) ?? true).Select(kv => kv.Value.Result.Id).Distinct().ToList();
        if (ids.Count == 0) return [];
        var dest = Path.Combine(staging, AiStore.FileName);
        store.CopyTo(dest, ids);
        return [(dest, AiStore.FileName)];
    }

    /// <summary>Copies the selected artifacts' rows (rowids kept, so tags still match), ALEAPP's copies of their source
    /// files and the media they reference.</summary>
    static (List<(string, string)> Files, Dictionary<string, long> Counts, List<string> Carried) Stage(CaseSession s, string staging, PortableSelection sel, IProgress<string>? log)
    {
        var tagged = sel.TaggedOnly
            ? s.Tags.All().GroupBy(t => t.TableName).ToDictionary(g => g.Key, g => g.Select(t => t.RowId).ToHashSet())
            : null;
        var arts = Chosen(s, sel);
        var dbPath = Path.Combine(staging, Path.GetFileName(s.DbPath));
        var mediaIds = new HashSet<string>();
        var counts = new Dictionary<string, long>();
        var files = new List<(string, string)> { (dbPath, Path.GetFileName(dbPath)) };

        using var src = s.OpenDb();
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        dst.Open();
        // from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): LAVA declares media_item_id REFERENCES _lava_media_items,
        // and references are copied before the items they point to; set outside the transaction, where SQLite ignores it
        Exec(dst, "PRAGMA foreign_keys=OFF");
        using var tx = dst.BeginTransaction();
        foreach (var art in arts)
        {
            log?.Report("Copying records: " + art.Name);
            Exec(dst, CreateSql(src, art.TableName) ?? throw new InvalidDataException("No table " + art.TableName));
            var cols = ArtifactQuery.ExistingColumns(src, art);
            using var ins = dst.CreateCommand();
            ins.CommandText = $"INSERT INTO {ArtifactQuery.Q(art.TableName)} (rowid, {string.Join(",", cols.Select(c => ArtifactQuery.Q(c.Sql)))}) " +
                              $"VALUES (@rowid, {string.Join(",", cols.Select((_, i) => "@p" + i))})";
            long n = 0;
            foreach (var row in ArtifactQuery.All(src, art, rowIds: tagged?[art.TableName]))
            {
                ins.Parameters.Clear();
                ins.Parameters.AddWithValue("@rowid", row.RowId);
                for (int i = 0; i < cols.Count; i++)
                {
                    ins.Parameters.AddWithValue("@p" + i, row.Values[i] ?? DBNull.Value);
                    if (sel.Media && cols[i].IsMedia) mediaIds.UnionWith(MediaResolver.RefIds(row.Values[i]));
                }
                ins.ExecuteNonQuery();
                n++;
            }
            counts[art.TableName] = n;
        }

        // Media tables: same schema as the source, only the referenced rows.
        var mediaFiles = new List<string>();
        var carried = arts.SelectMany(EvidenceOrigin.RecordedSources).ToList(); // the device's files whose times travel
        if (CreateSql(src, "_lava_media_items") is { } itemsSql && CreateSql(src, "_lava_media_references") is { } refsSql)
        {
            Exec(dst, itemsSql);
            Exec(dst, refsSql);
            if (CreateSql(src, "_lava_media_info") is { } viewSql) Exec(dst, viewSql);
            var resolver = new MediaResolver(s);
            foreach (var id in mediaIds)
            {
                CopyRow(src, dst, "_lava_media_references", "id", id);
                if (resolver.Get(src, id) is not { } m) continue;
                using var q = src.CreateCommand();
                q.CommandText = "SELECT media_item_id FROM _lava_media_references WHERE id=@id";
                q.Parameters.AddWithValue("@id", id);
                if (q.ExecuteScalar() is string itemId) CopyRow(src, dst, "_lava_media_items", "id", itemId);
                if (m.Exists) mediaFiles.Add(m.LocalFile());
                if (m.SourcePath is { Length: > 0 } sp) carried.Add(sp);
            }
        }
        tx.Commit();

        // The media files and ALEAPP's copies of the source files (for their SHA-256), at the same place in the case.
        var copies = arts.SelectMany(EvidenceOrigin.RecordedSources)
            .Select(p => s.ResolveInCase(Path.Combine("data", p.Replace('\\', '/').TrimStart('/')))).OfType<string>()
            .Select(f => s.Deferred?.Has(f) == true ? s.Deferred.Materialize(f) : f).Where(File.Exists);
        foreach (var f in mediaFiles.Concat(copies).Distinct(StringComparer.OrdinalIgnoreCase))
            files.Add((f, Path.GetRelativePath(s.RootDir, f)));
        files.AddRange(SilkAudio.ForExport(s, staging, mediaFiles)); // only the chosen voice messages' decoded audio
        files.AddRange(Transcripts(s, staging, mediaIds.Select(id => AiText.Key("media", id)).ToHashSet(StringComparer.Ordinal)));
        if (File.Exists(s.Tags.Path))
        {   // only the chosen artifacts' tags and notes travel, and the files' tags when the tagged files do
            var tags = Path.Combine(staging, TagStore.FileName);
            using (var tagSrc = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = s.Tags.Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            using (var tagDst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tags, Pooling = false }.ToString()))
            {
                tagSrc.Open();
                tagDst.Open();
                tagSrc.BackupDatabase(tagDst);
                using var cmd = tagDst.CreateCommand();
                cmd.CommandText = "DELETE FROM tags WHERE table_name NOT IN (SELECT value FROM json_each($t)) AND NOT ($f AND substr(table_name, 1, 5) = 'file:')";
                cmd.Parameters.AddWithValue("$f", sel.TaggedFiles);
                cmd.Parameters.AddWithValue("$t", System.Text.Json.JsonSerializer.Serialize(arts.Select(a => a.TableName)));
                cmd.ExecuteNonQuery();
            }
            files.Add((tags, TagStore.FileName));
        }
        return (files, counts, carried);
    }

    [GeneratedRegex(@"^([A-Za-z]:[\\/]|\\\\)")]
    private static partial Regex WindowsPath();

    /// <summary>The manifest of the package: only the copied artifacts with their new record counts, no path of the
    /// examiner's machine (a path keeps only its file or folder name), the data source frozen in portable_case.</summary>
    static string WriteManifest(CaseSession s, string staging, IReadOnlyDictionary<string, long>? counts, string content,
                                string? fsContent = null, IReadOnlyList<PortableFile>? fs = null,
                                IReadOnlyDictionary<string, ExtractionFiles.FileTimes>? times = null)
    {
        var root = JsonNode.Parse(File.ReadAllText(s.ManifestPath))!.AsObject();
        if (counts is not null && root["artifacts"] is JsonObject cats)
        {
            foreach (var cat in cats.ToList())
            {
                if (cat.Value is not JsonArray arr) continue;
                foreach (var a in arr.ToList())
                {
                    var t = a?["tablename"]?.GetValue<string>();
                    if (t is null || !counts.TryGetValue(t, out var c)) arr.Remove(a);
                    else a!["record_count"] = c;
                }
                if (arr.Count == 0) cats.Remove(cat.Key);
            }
        }
        var provenance = EvidenceOrigin.Provenance(s); // read while the extraction's full path is still known
        foreach (var (key, value) in root.ToList())
            if (value is JsonValue v && v.TryGetValue<string>(out var str) && WindowsPath().IsMatch(str))
                root[key] = Path.GetFileName(str.TrimEnd('\\', '/'));
        root["portable_case"] = new JsonObject
        {
            ["content"] = content,
            ["created_utc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["source_manifest"] = Path.GetFileName(s.ManifestPath),
            ["provenance"] = new JsonArray(provenance.Select(p => (JsonNode)new JsonObject
                { ["group"] = p.Group, ["name"] = p.Name, ["value"] = p.Value }).ToArray()),
        };
        if (fsContent is not null)
            root["portable_case"]!["file_system"] = new JsonObject
            {
                ["scope"] = fsContent,
                ["folder"] = $"{CaseDir}/{ExtractionDir}",
                ["files"] = new JsonArray((fs ?? []).Select(f => (JsonNode)new JsonObject
                    { ["path"] = f.Rel, ["device_path"] = EvidenceOrigin.DevicePath(f.Rel), ["size"] = f.Size, ["read_from"] = f.Origin }).ToArray()),
            };
        if (times is { Count: > 0 }) root["portable_case"]!["file_times"] = System.Text.Json.JsonSerializer.SerializeToNode(times, ExtractionFiles.TimesJson);
        var path = Path.Combine(staging, Path.GetFileName(s.ManifestPath));
        File.WriteAllText(path, root.ToJsonString(new() { WriteIndented = true }));
        return path;
    }

    static string? CreateSql(SqliteConnection con, string name)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT sql FROM sqlite_master WHERE name=@n";
        cmd.Parameters.AddWithValue("@n", name);
        return cmd.ExecuteScalar() as string;
    }

    static void Exec(SqliteConnection con, string sql)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    static void CopyRow(SqliteConnection src, SqliteConnection dst, string table, string keyCol, string key)
    {
        using var q = src.CreateCommand();
        q.CommandText = $"SELECT * FROM {ArtifactQuery.Q(table)} WHERE {ArtifactQuery.Q(keyCol)}=@k";
        q.Parameters.AddWithValue("@k", key);
        using var r = q.ExecuteReader();
        if (!r.Read()) return;
        using var ins = dst.CreateCommand();
        var names = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
        ins.CommandText = $"INSERT OR IGNORE INTO {ArtifactQuery.Q(table)} ({string.Join(",", names.Select(ArtifactQuery.Q))}) " +
                          $"VALUES ({string.Join(",", names.Select((_, i) => "@p" + i))})";
        for (int i = 0; i < names.Count; i++) ins.Parameters.AddWithValue("@p" + i, r.IsDBNull(i) ? DBNull.Value : r.GetValue(i));
        ins.ExecuteNonQuery();
    }

    /// <summary>The extraction files, at their paths in the extraction under Case/extraction/, read once (one pass over a
    /// tar.gz). Each one ALEAPP also copied must have the same SHA-256 as that copy: any difference, or a file the
    /// extraction lists but cannot give, stops the build, so no portable case carries files that disagree.</summary>
    static void AddFileSystem(CaseSession s, ZipArchive zip, IReadOnlyList<PortableFile> fs, StringBuilder sums, IProgress<string>? log,
                              Action<int> wrote, CancellationToken ct)
    {
        if (fs.Count == 0) return;
        var different = new List<string>();
        void Add(string rel, Stream src, bool check)
        {
            var name = $"{CaseDir}/{ExtractionDir}/{rel}";
            log?.Report("Adding " + name);
            string sha;
            try { sha = AddHashed(zip, src, name, null, wrote, ct); }
            // the case's own disk full: the run ends here and says so, never blaming the extraction's files
            catch (IOException e) when (DiskFull(e))
            { throw new InvalidOperationException(Loc.T("The portable case could not be written: {0}", e.Message), e); }
            sums.Append(sha).Append("  ").Append(name).Append('\n');
            if (check && s.ResolveInCase(Path.Combine("data", rel)) is { } copy && File.Exists(copy))
            {
                using var f = File.OpenRead(copy);
                if (Convert.ToHexStringLower(SHA256.HashData(f)) != sha) different.Add(EvidenceOrigin.DevicePath(rel));
            }
        }
        var unreadable = new List<string>();
        if (s.Extraction is { } x) x.Each(fs.Where(f => f.FromExtraction).Select(f => f.Rel), (rel, st) => Add(rel, st, true), ct, unreadable.Add);
        foreach (var f in fs.Where(f => !f.FromExtraction && f.Size >= 0))
        {
            using var copy = File.OpenRead(s.ResolveInCase(Path.Combine("data", f.Rel))!);
            Add(f.Rel, copy, false);
        }
        if (unreadable.Count > 0)
            throw new IOException($"{unreadable.Count} file(s) of the extraction cannot be read, the portable case was not written: {EvidenceOrigin.Join(unreadable.Select(EvidenceOrigin.DevicePath).ToList())}");
        if (different.Count > 0)
            throw new InvalidDataException($"{different.Count} file(s) of the extraction differ from ALEAPP's copies, the portable case was not written: {EvidenceOrigin.Join(different)}");
    }

    static bool DiskFull(IOException e) => e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027);

    static string AddHashed(ZipArchive zip, Stream input, string name, DateTime? modified, Action<int>? wrote = null, CancellationToken ct = default)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        if (modified is { } m) entry.LastWriteTime = m;
        using var output = entry.Open();
        return EvidenceOrigin.CopyHashed(input, output, wrote, ct).Sha;
    }

    static void Text(ZipArchive zip, string name, string content)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    /// <summary>A key's fingerprint: the SHA-256 of its public key (SubjectPublicKeyInfo), in groups of four.</summary>
    public static string Fingerprint(ECDsa key) =>
        string.Join(" ", Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).Chunk(4).Select(c => new string(c)));

    /// <summary>
    /// Checks a portable case zip, read-only and without unpacking it: every entry against SHA256SUMS.txt (modified,
    /// missing, added or repeated) and the signature of SHA256SUMS.txt with the public key it carries. Null when the
    /// zip is not a portable case.
    /// </summary>
    public static PackageCheck? Check(string zipPath, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.GetEntry(HashFile) is not { } sumsEntry) return null;
        byte[] Bytes(ZipArchiveEntry e) { using var st = e.Open(); using var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray(); }
        var sumsBytes = Bytes(sumsEntry);
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Encoding.UTF8.GetString(sumsBytes).Split('\n'))
            if (line.IndexOf("  ", StringComparison.Ordinal) is > 0 and var sep) expected.TryAdd(line[(sep + 2)..].TrimEnd('\r'), line[..sep]);

        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.FullName.EndsWith('/') || e.FullName is HashFile or SignatureFile or PublicKeyFile && zip.Entries.Count(x => x.FullName == e.FullName) == 1) continue;
            if (!expected.TryGetValue(e.FullName, out var sha)) { problems.Add("Added: " + e.FullName); continue; }
            if (!seen.Add(e.FullName)) { problems.Add("Repeated: " + e.FullName); continue; }
            using var st = e.Open();
            if (Convert.ToHexStringLower(SHA256.HashData(st)) != sha) problems.Add("Modified: " + e.FullName);
        }
        problems.AddRange(expected.Keys.Where(k => !seen.Contains(k)).Select(k => "Missing: " + k));

        string? fingerprint = null;
        bool? valid = null;
        var (sig, pub) = (zip.GetEntry(SignatureFile), zip.GetEntry(PublicKeyFile));
        if (sig is not null || pub is not null)
        {
            valid = false;
            try
            {
                using var key = ECDsa.Create();
                key.ImportFromPem(Encoding.UTF8.GetString(Bytes(pub ?? throw new FormatException("public key missing"))));
                fingerprint = Fingerprint(key);
                valid = key.VerifyData(sumsBytes, Convert.FromBase64String(Encoding.UTF8.GetString(Bytes(sig ?? throw new FormatException("signature missing"))).Trim()),
                    HashAlgorithmName.SHA256);
                if (valid == false) problems.Add("Signature: it does not match SHA256SUMS.txt");
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException) { problems.Add("Signature: " + ex.Message); }
        }
        return new PackageCheck(problems, fingerprint, valid, Convert.ToHexStringLower(SHA256.HashData(sumsBytes))) { Sums = expected };
    }

    /// <summary>A report's media files (media/ and _HTML/media/ folders), which a portable case leaves in the zip.</summary>
    public static bool IsMedia(string entry) => entry.Contains("/media/", StringComparison.OrdinalIgnoreCase) && !entry.EndsWith('/');

    /// <summary>Unpacks a zip into <paramref name="dir"/>, leaving out the entries under <paramref name="skip"/> and those
    /// <paramref name="defer"/> picks (both read from the zip when needed), refusing any entry that would land outside the
    /// folder. Returns the deferred entries by the full path they would have had. With <paramref name="check"/>, each file is
    /// hashed as it is written: one <see cref="Check"/> found matching SHA256SUMS.txt that no longer does means the zip
    /// changed between the check and the unpacking, and the case is not opened (what the check already found is only reported).</summary>
    public static Dictionary<string, string> Extract(string zipPath, string dir, string? skip, Func<string, bool>? defer = null, PackageCheck? check = null)
    {
        var reported = check is null ? [] : check.Problems.Select(p => p[(p.IndexOf(": ", StringComparison.Ordinal) + 2)..]).ToHashSet(StringComparer.Ordinal);
        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        var deferred = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var e in zip.Entries)
        {
            if (skip is not null && e.FullName.StartsWith(skip, StringComparison.Ordinal)) continue;
            var dest = Path.GetFullPath(Path.Combine(root, e.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("An entry of the zip points outside its folder: " + e.FullName);
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
            if (defer?.Invoke(e.FullName) == true) { deferred.TryAdd(dest, e.FullName); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (check is null || !check.Sums.TryGetValue(e.FullName, out var want) || reported.Contains(e.FullName)) { e.ExtractToFile(dest, overwrite: false); continue; }
            string sha;
            using (var src = e.Open()) using (var file = new FileStream(dest, FileMode.CreateNew)) sha = EvidenceOrigin.CopyHashed(src, file).Sha;
            File.SetLastWriteTime(dest, e.LastWriteTime.DateTime); // as ExtractToFile: FindManifest picks the newest
            if (sha != want) throw new IOException($"{e.FullName} in the portable case does not match SHA256SUMS.txt: the zip changed after it was checked.");
        }
        return deferred;
    }
}

/// <summary>Files of a portable case left in its zip (the media), read from it on demand: each read is checked against
/// its SHA-256 in SHA256SUMS.txt, so a zip changed after it was opened gives an error rather than other content. A
/// player that needs a file gets one written to the case's temporary folder, once.</summary>
public sealed class DeferredFiles(string zipPath, IReadOnlyDictionary<string, string> entries, IReadOnlyDictionary<string, string> sums) : IDisposable
{
    readonly Lock _lock = new();
    ZipArchive? _zip;

    public bool Has(string fullPath) => entries.ContainsKey(fullPath);

    /// <summary>The full paths of the files left in the zip.</summary>
    public IEnumerable<string> Paths => entries.Keys;

    public long Size(string fullPath)
    {
        lock (_lock) return Entry(fullPath).Length;
    }

    /// <summary>The file's bytes, checked, in memory.</summary>
    public Stream Open(string fullPath)
    {
        var ms = new MemoryStream();
        Copy(fullPath, ms);
        ms.Position = 0;
        return ms;
    }

    /// <summary>The file on disk, written (checked) on first use.</summary>
    public string Materialize(string fullPath)
    {
        lock (_lock)
        {
            if (File.Exists(fullPath)) return fullPath;
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var part = fullPath + ".part";
            try
            {
                using (var f = File.Create(part)) Copy(fullPath, f);
                File.Move(part, fullPath);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
            return fullPath;
        }
    }

    void Copy(string fullPath, Stream dest)
    {
        lock (_lock)
        {
            var e = Entry(fullPath);
            using var st = e.Open();
            var sha = EvidenceOrigin.CopyHashed(st, dest).Sha;
            if (!sums.TryGetValue(e.FullName, out var want) || sha != want)
                throw new IOException($"{e.FullName} in the portable case does not match SHA256SUMS.txt: the zip changed after it was opened.");
        }
    }

    ZipArchiveEntry Entry(string fullPath)
    {
        if (!entries.TryGetValue(fullPath, out var name)) throw new FileNotFoundException("Not in the portable case.", fullPath);
        _zip ??= ZipFile.OpenRead(zipPath);
        return _zip.GetEntry(name) ?? throw new FileNotFoundException("Not in the portable case.", name);
    }

    public void Dispose()
    {
        lock (_lock) { _zip?.Dispose(); _zip = null; }
    }
}
