using System.Buffers.Binary;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace AleappReader.Core;

/// <summary>Read-only view of an extraction (the report's param_input, or where the examiner located it): a zip, a
/// tar or tar.gz, a folder, or an iTunes/Finder backup folder (files named by domain and path through Manifest.db).
/// Nothing is ever written to it; a file is copied out, read-only, only when someone opens it.</summary>
public sealed class ExtractionFiles : IDisposable
{
    public static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".gif", ".webp", ".bmp", ".avif", ".tif", ".tiff",
        ".mp4", ".mov", ".3gp", ".mkv", ".webm", ".avi", ".mp3", ".m4a", ".aac", ".amr", ".opus", ".ogg", ".wav",
    };

    /// <summary>The only types a file of the extraction is handed to its program for: media, plain text and documents.
    /// A file of any other type (a program, a script, a shortcut, a page, a disk image, a theme, a document with macros)
    /// is shown in its folder, so nothing from the phone runs or calls out on the examiner's machine.</summary>
    public static readonly HashSet<string> OpenableExtensions = new(MediaExtensions, StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".csv", ".json", ".plist", ".pdf", ".rtf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp",
    };

    /// <summary>One indexed file: a zip entry, a tar member (its data offset), or a backup's hashed file (with its wrapped
    /// key in an encrypted backup; an empty key when the backup records none, so the file reads as unreadable).</summary>
    sealed record Entry(long Size, ZipArchiveEntry? Zip = null, long TarData = -1, string? File = null, byte[]? Key = null,
                        int ZipIndex = -1, FileTimes? Times = null);

    /// <summary>Who recorded a file's times: the zip's Info-ZIP extended timestamp or NTFS times, its MS-DOS time (no zone),
    /// the tar header, the backup's Manifest.db, for a folder the copy on this computer (not necessarily the device's), or
    /// the report: what the LEAPP read for a file its modules read (<see cref="FileTimes.By"/> names its source); for the one
    /// file of a .gz, its header's modification time.</summary>
    public enum TimeSource { ZipExtended, ZipNtfs, ZipDos, Tar, Backup, Copy, Report, Gzip }

    /// <summary>How a portable case carries the times (portable_case.file_times): the sources by name.</summary>
    public static readonly System.Text.Json.JsonSerializerOptions TimesJson = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The times of a file the examiner sees (a report copy, an extraction file, one inside an archive of it), by the
    /// path the evidence records: the report's (_file_path_list), else those a portable case carries, else the extraction's.
    /// Why says, when there are none, why, and to analyze again when the report predates the times.</summary>
    public static (FileTimes? Times, string Why) TimesOf(CaseSession s, string recorded, long size = -1)
    {
        bool has;
        FileTimes? rt;
        try { using var con = s.OpenDb(); (has, rt) = ReportTimes(con, recorded); }
        catch (Microsoft.Data.Sqlite.SqliteException) { (has, rt) = (false, null); }
        if (rt is not null) return (rt, "");
        var x = s.Extraction;
        var rel = x?.Locate(recorded, size);
        if ((s.Manifest.CarriedTimes(recorded) ?? (rel is null ? null : s.Manifest.CarriedTimes(rel))) is { } ct) return (ct, "");
        if (rel is not null && x!.Times(rel) is { } et) return (et, "");
        var why = x is null ? Loc.T("Not read: the extraction is not reachable")
            : x.Kind == "portable case" ? Loc.T("Not read: the portable case was made before LEXIS carried them")
            : rel is null ? Loc.T("Not read: the extraction does not have this file")
            : Loc.T("Not read: the extraction does not record them for this file");
        return (null, has ? why : Loc.T("The report does not record them: analyze the extraction again with this version of LEXIS") + "\n" + why);
    }

    /// <summary>The times the extraction records for one of its files, in UTC; <see cref="NoZone"/> is an MS-DOS time, whose
    /// zone the zip does not record. Changed is a status (inode) change, not a creation.</summary>
    public sealed record FileTimes(TimeSource Source, DateTimeOffset? Modified = null, DateTimeOffset? Created = null,
                                   DateTimeOffset? Accessed = null, DateTimeOffset? Changed = null, DateTime? NoZone = null)
    {
        /// <summary>The report's own words for where its times came from ("tar header", "file system", …).</summary>
        public string? By { get; init; }
        /// <summary>Readings with no zone (a zip's DOS time, a FAT or exFAT entry) and exFAT's UTC offsets, as the report stores them.</summary>
        public string? ModifiedNoZone { get; init; }
        public string? CreatedNoZone { get; init; }
        public string? AccessedNoZone { get; init; }
        public string? Offsets { get; init; }
    }

    /// <summary>The times the report recorded for a file its modules read (_file_path_list, by the path in the evidence: "./a"
    /// and "/a" are "a"): the LEAPP's run with --hash keeps what its seeker read from the extraction, so they need no
    /// extraction. Times is null for a file no module read or with no time recorded; Has is false for a report made without --hash.</summary>
    public static (bool Has, FileTimes? Times) ReportTimes(Microsoft.Data.Sqlite.SqliteConnection con, string recorded)
    {
        var n = Normalize(recorded);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT modified_time, accessed_time, changed_time, created_time, time_source, modified_no_zone, created_no_zone, " +
                          "accessed_no_zone, utc_offsets_as_stored FROM _file_path_list WHERE file_path IN ($a, $b, $c, $d)";
        foreach (var (k, v) in new[] { ("$a", n), ("$b", "/" + n), ("$c", "./" + n), ("$d", n.Replace('/', '\\')) }) cmd.Parameters.AddWithValue(k, v);
        try
        {
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTimeOffset? At(int i)
                {
                    if (r.IsDBNull(i)) return null;
                    try { return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(r.GetDouble(i) * 1000)); }
                    catch (ArgumentOutOfRangeException) { return null; }
                }
                string? Text(int i) => r.IsDBNull(i) || r.GetString(i) is not { Length: > 0 } s ? null : s;
                var t = new FileTimes(TimeSource.Report, Modified: At(0), Created: At(3), Accessed: At(1), Changed: At(2))
                    { By = Text(4), ModifiedNoZone = Text(5), CreatedNoZone = Text(6), AccessedNoZone = Text(7), Offsets = Text(8) };
                if ((t.Modified ?? t.Created ?? t.Accessed ?? t.Changed) is not null || (t.ModifiedNoZone ?? t.CreatedNoZone ?? t.AccessedNoZone) is not null)
                    return (true, t);
            }
            return (true, null);
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { return (false, null); } // no time columns: a run without --hash
    }

    readonly Lazy<FileTimes?[]>? _zipTimes; // the zip's central directory, read at the first Times

    readonly Dictionary<int, byte[]>? _classKeys; // an unlocked encrypted backup's class keys, in memory only

    readonly ZipArchive? _zip;
    SqliteFile? _manifest; // an unencrypted backup's Manifest.db, copied once (never opened in the evidence)
    readonly string? _dir;  // a plain folder: read straight from disk, not indexed
    readonly string? _tar;
    readonly bool _gz;
    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal); // every file: Android paths are case-sensitive
    readonly ILookup<string, string> _byName;
    readonly Lazy<ILookup<string, string>> _byRecorded; // every file by its RecordedPath, built at the first Locate that needs it
    readonly string _cache;
    readonly Lock _lock = new(); // ZipArchive is not thread-safe; Dispose takes it too, so no read meets a closed zip

    /// <summary>Media files, as paths relative to the extraction root with '/' separators.</summary>
    public IReadOnlyList<string> Media { get; }

    /// <summary>The media files the report has no readable copy of at the same device path: the whole extraction's gallery
    /// is the report's media, part of the processing, and these besides. A report file whose copy is missing (no media/
    /// folder, an old absolute path) does not hide the extraction's file, which can still be opened; nor does an embedded
    /// one, whose bytes were derived from the file its SourcePath names (a HEIC rendered as JPEG is not the HEIC). Paths
    /// match as LEAPP records them, the exact path it read: case counts, as on Android, and one DevicePath would trim
    /// ("a.jpg " is another file) matches nothing. A copy hides one file, of its size: LEAPP copies a file's bytes as they
    /// are, so a copy of other bytes is not that file, and two files one device path names ("Dump/data/a.jpg", "data/a.jpg")
    /// are not one.</summary>
    public IEnumerable<string> MediaNotIn(IEnumerable<MediaRef> report) => NotIn(report, Media);

    /// <summary>Of <paramref name="files"/> (paths relative to the extraction root), those the report has no readable copy
    /// of, as <see cref="MediaNotIn"/> says (the Documents view: the extraction's documents).</summary>
    public IEnumerable<string> NotIn(IEnumerable<MediaRef> report, IEnumerable<string> files)
    {
        static bool Exact(string? p) => p is not null && p == p.Trim();
        var known = new Dictionary<string, MediaRef>(StringComparer.Ordinal);
        foreach (var m in report)
            if (m.Exists && !m.Embedded && (m.SourcePath ?? m.ExtractionPath) is var p && Exact(p)) known.TryAdd(EvidenceOrigin.DevicePath(p), m);
        // a list: Remove consumes the copy, so enumerating again would list the hidden files
        return files.Where(r => !(Exact(r) && EvidenceOrigin.RecordedPath(r) is var k && known.TryGetValue(k, out var m) && m.Size == SizeOf(r)
            && known.Remove(k))).ToList();
    }

    public string Name { get; }
    /// <summary>What it is: "zip", "tar", "tar.gz", "iTunes backup", "encrypted iTunes backup", "UFED advanced logical zip",
    /// "encrypted UFED advanced logical zip" or "folder".</summary>
    public string Kind { get; }
    /// <summary>An encrypted backup opened without its password: browsed as the folder of encrypted files it is on disk.</summary>
    public bool Locked { get; private init; }

    ExtractionFiles(string input, string kind, ZipArchive? zip = null, string? dir = null, string? tar = null, Dictionary<string, Entry>? index = null,
                    Dictionary<int, byte[]>? classKeys = null, string prefix = "")
    {
        (Kind, _zip, _dir, _tar, _gz, _classKeys) = (kind, zip, dir, tar, kind == "tar.gz", classKeys);
        Name = Path.GetFileName(input.TrimEnd('\\', '/'));
        if (zip is not null)
        {
            var count = zip.Entries.Count;
            for (var i = 0; i < count && index is null; i++)
                if (zip.Entries[i] is var e && e.FullName.StartsWith(prefix, StringComparison.Ordinal) && Normalize(e.FullName[prefix.Length..]) is { Length: > 0 } rel && !rel.EndsWith('/'))
                    _entries.TryAdd(rel, new Entry(e.Length, Zip: e, ZipIndex: i));
            _zipTimes = new(() => ReadZipTimes(input, count));
        }
        if (index is not null) _entries = index;
        IEnumerable<string> all = dir is null ? _entries.Keys
            : Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Select(f => Normalize(Path.GetRelativePath(dir, f)));
        Media = all.Where(r => MediaExtensions.Contains(Path.GetExtension(r))).ToList();
        _byName = Media.ToLookup(m => Path.GetFileName(m).ToLowerInvariant());
        _byRecorded = new(() => Files().ToLookup(f => EvidenceOrigin.RecordedPath(f.Path), f => f.Path, StringComparer.Ordinal));
        _cache = Path.Combine(CopyRoot, Hash(input));
    }

    /// <summary>Where this LEXIS puts the read-only copies of <see cref="CopyOut"/>: its own folder, deleted when its cases
    /// close; what a closed or crashed run left goes with its session (<see cref="TempWork.SweepSessions"/>).</summary>
    public static readonly string CopyRoot = Path.Combine(TempWork.Root, "AleappReader", "extraction", Guid.NewGuid().ToString("N")); // not the pid: a reused pid would find an old folder the start sweep deletes

    /// <summary>The extraction of this case, or null when it is not reachable from this machine. A portable case zip
    /// carrying the file system is read in place, under Case/extraction/, never unpacked.</summary>
    public static ExtractionFiles? Open(CaseSession s)
    {
        if (s.LocatedExtraction is not null || !s.Manifest.PortableFileSystem || s.PackagePath is not { } package) return Open(EvidenceOrigin.InputPath(s));
        try { return new ExtractionFiles(package, "portable case", zip: ZipFile.OpenRead(package), prefix: $"{PortableCase.CaseDir}/{PortableCase.ExtractionDir}/"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>A zip, tar, tar.gz, backup or folder opened read-only, or null when it is none of them or cannot be read.
    /// An encrypted backup needs <paramref name="password"/>; without it, it opens Locked. A wrong password throws
    /// CryptographicException.</summary>
    public static ExtractionFiles? Open(string input, string? password = null)
    {
        try
        {
            if (File.Exists(input))
            {
                var name = input.ToLowerInvariant();
                if (name.EndsWith(".zip"))
                {
                    var zip = ZipFile.OpenRead(input);
                    try
                    {
                        if (UfedLogical.Detect(zip) is { } snap)
                            try { return SnapshotZip(input, zip, snap, password); }
                            catch (Exception e) when (e is InvalidDataException or FormatException or Microsoft.Data.Sqlite.SqliteException) { } // a Snapshot it cannot list: the zip as stored
                        return new ExtractionFiles(input, "zip", zip: zip);
                    }
                    catch { zip.Dispose(); throw; }
                }
                if (name.EndsWith(".tar")) return new ExtractionFiles(input, "tar", tar: input, index: TarIndex(input, false));
                if (name.EndsWith(".tar.gz") || name.EndsWith(".tgz")) return new ExtractionFiles(input, "tar.gz", tar: input, index: TarIndex(input, true));
                return null;
            }
            if (!Directory.Exists(input)) return null;
            if (BackupIndex(input) is var (backup, manifest)) return new ExtractionFiles(input, "iTunes backup", index: backup) { _manifest = manifest };
            if (!ItunesBackup.IsEncrypted(input)) return new ExtractionFiles(input, "folder", dir: input);
            if (password is null) return new ExtractionFiles(input, "encrypted iTunes backup", dir: input) { Locked = true };
            var (index, keys) = EncryptedBackupIndex(input, password);
            return new ExtractionFiles(input, "encrypted iTunes backup", index: index, classKeys: keys);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
                                      or Microsoft.Data.Sqlite.SqliteException) { }
        return null;
    }

    /// <summary>Every regular file of a tar and where its data starts; a tar.gz is decompressed once to list it.</summary>
    static Dictionary<string, Entry> TarIndex(string path, bool gz)
    {
        using var fs = File.OpenRead(path);
        using var src = gz ? new GZipStream(fs, CompressionMode.Decompress) : (Stream)fs;
        using var r = new TarReader(src);
        var index = new Dictionary<string, Entry>(StringComparer.Ordinal);
        while (r.GetNextEntry() is { } e)
            if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile)
                index.TryAdd(Normalize(e.Name), new Entry(e.Length, TarData: gz ? -1 : e.DataOffset, Times: TarTimes(e)));
        return index;
    }

    /// <summary>An unencrypted iTunes/Finder backup: Manifest.db maps "domain/relativePath" to the file stored as
    /// xx/&lt;fileID&gt;. Null for any other folder, and for an encrypted backup (its Manifest.db is not SQLite).</summary>
    /// The evidence's Manifest.db is never opened: a copy with its sidecars (<see cref="SqliteFile"/>), kept for <see cref="Times"/>.
    static (Dictionary<string, Entry>, SqliteFile)? BackupIndex(string dir)
    {
        var db = Path.Combine(dir, "Manifest.db");
        if (!File.Exists(db)) return null;
        var head = new byte[16];
        using (var f = File.OpenRead(db)) f.ReadExactly(head);
        if (!head.AsSpan().SequenceEqual("SQLite format 3\0"u8)) return null;
        var copy = SqliteFile.Open(db);
        try { return (BackupIndex(dir, copy), copy); }
        catch { copy.Dispose(); throw; }
    }

    static Dictionary<string, Entry> BackupIndex(string dir, SqliteFile manifest)
    {
        var index = new Dictionary<string, Entry>(StringComparer.Ordinal);
        using var con = manifest.Connect(applyWal: true);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT fileID, domain, relativePath FROM Files WHERE flags = 1";
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var id = rd.IsDBNull(0) ? "" : rd.GetString(0);
            if (id.Length < 3 || id.Any(c => !char.IsAsciiHexDigit(c))) continue; // a file id names a file in the backup, nothing else
            var file = new FileInfo(Path.Combine(dir, id[..2], id));
            if (file.Exists) index.TryAdd(BackupKey(rd), new Entry(file.Length, File: file.FullName));
        }
        return index;
    }

    /// <summary>An encrypted backup: Manifest.db is decrypted to a temp file only while it is listed, then deleted; each
    /// file keeps its wrapped key and recorded size.</summary>
    static (Dictionary<string, Entry>, Dictionary<int, byte[]>) EncryptedBackupIndex(string dir, string password)
    {
        var plist = ItunesBackup.Manifest(dir) ?? throw new InvalidDataException("Manifest.plist cannot be read.");
        if (plist.GetValueOrDefault("BackupKeyBag") is not byte[] keybag || plist.GetValueOrDefault("ManifestKey") is not byte[] manifestKey)
            throw new InvalidDataException("Manifest.plist has no keybag or no manifest key.");
        var keys = ItunesBackup.ClassKeys(keybag, password);
        var tmp = Path.Combine(TempWork.Root, "AleappReader", "backup", Guid.NewGuid().ToString("N") + ".db");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        try
        {
            using (var src = File.OpenRead(Path.Combine(dir, "Manifest.db")))
            using (var plain = ItunesBackup.Decrypt(src, ItunesBackup.UnwrapClassed(keys, manifestKey), src.Length))
            using (var dst = File.Create(tmp))
            {
                plain.CopyTo(dst);
                if (dst.Length > 0)
                {
                    dst.Position = dst.Length - 1;
                    if (dst.ReadByte() is var pad and > 0 and <= 16) dst.SetLength(dst.Length - pad); // PKCS#7
                }
            }
            var index = new Dictionary<string, Entry>(StringComparer.Ordinal);
            using var con = CaseSession.OpenReadOnly(tmp);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT fileID, domain, relativePath, file FROM Files WHERE flags = 1";
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var id = rd.IsDBNull(0) ? "" : rd.GetString(0);
                if (id.Length < 3 || id.Any(c => !char.IsAsciiHexDigit(c))) continue;
                var file = new FileInfo(Path.Combine(dir, id[..2], id));
                if (!file.Exists) continue;
                var rec = rd.IsDBNull(3) ? null : ItunesBackup.FileRecord((byte[])rd[3]);
                index.TryAdd(BackupKey(rd), rec is { Size: { } size, Key: { } key }
                    ? new Entry(size, File: file.FullName, Key: key, Times: BackupTimes(rec))
                    : new Entry(file.Length, File: file.FullName, Key: [], Times: BackupTimes(rec))); // the times taken now: the decrypted Manifest.db is deleted
            }
            return (index, keys);
        }
        finally { File.Delete(tmp); }
    }

    /// <summary>The domain/relativePath of a Manifest.db row; a NULL column reads as "" instead of throwing, which left the
    /// whole backup unreadable. From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS).</summary>
    static string BackupKey(Microsoft.Data.Sqlite.SqliteDataReader rd) =>
        Normalize($"{(rd.IsDBNull(1) ? "" : rd.GetString(1))}/{(rd.IsDBNull(2) ? "" : rd.GetString(2))}").TrimEnd('/');

    /// <summary>A UFED/UFADE advanced logical zip, read in place: its Snapshot folder (an iTunes backup) is listed by domain
    /// and path, as a backup folder is, each file read from the zip and, in an encrypted backup, decrypted as it is read;
    /// the zip's other members (AFC media at private/var/mobile/Media, app documents, lockdown) and any Snapshot file
    /// Manifest.db does not list stay as the zip stores them, a name stored twice as "~2". Manifest.db is copied out (decrypted, in an encrypted backup) only while it is listed. The
    /// password is <paramref name="password"/>, else the one the .ufd records; without one that opens it, the zip opens
    /// Locked, its Snapshot shown as stored. A wrong <paramref name="password"/> throws CryptographicException.</summary>
    static ExtractionFiles SnapshotZip(string input, ZipArchive zip, UfedLogical.Snapshot snap, string? password)
    {
        var index = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < zip.Entries.Count; i++)
            if (zip.Entries[i] is var e && Normalize(e.FullName) is { Length: > 0 } rel && !rel.EndsWith('/'))
            {
                // From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): a member outside the Snapshot is listed at the path
                // iLEAPP reports it by (AFC Service/X is private/var/mobile/Media/X), and a name stored twice keeps both
                var key = rel.StartsWith(snap.Prefix, StringComparison.OrdinalIgnoreCase) ? rel : UfedLogical.IndexKey(rel);
                index.Add(UfedLogical.Unique(key, index.ContainsKey), new Entry(e.Length, Zip: e, ZipIndex: i));
                byName.TryAdd(UfedLogical.Norm(e.FullName), i);
            }
        ZipArchiveEntry? Member(string name) => byName.TryGetValue(snap.Prefix + name, out var i) ? zip.Entries[i] : null;
        var plist = Member("Manifest.plist") is { } mp ? Bplist.Parse(Read(mp)) as Dictionary<string, object?> : null;
        var encrypted = plist?.GetValueOrDefault("IsEncrypted") is true;
        Dictionary<int, byte[]>? keys = null;
        byte[]? manifestKey = null;
        if (encrypted && plist is not null)
        {
            if (plist.GetValueOrDefault("BackupKeyBag") is not byte[] keybag || plist.GetValueOrDefault("ManifestKey") is not byte[] mk)
                throw new InvalidDataException("Manifest.plist has no keybag or no manifest key.");
            manifestKey = mk;
            var pw = password ?? (UfdInfo.ForExtraction(input)?.BackupPassword is { Length: > 0 } u ? u : null);
            try { keys = pw is null ? null : ItunesBackup.ClassKeys(keybag, pw); }
            catch (CryptographicException) when (password is null) { } // the .ufd's password does not open it: Locked
            if (keys is null) return new ExtractionFiles(input, "encrypted UFED advanced logical zip", zip: zip, index: index) { Locked = true };
        }
        var db = Member("Manifest.db") ?? throw new InvalidDataException("The Snapshot has no Manifest.db.");
        var tmp = Path.Combine(TempWork.Root, "AleappReader", "backup", Guid.NewGuid().ToString("N") + ".db");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        try
        {
            using (var src = db.Open())
            using (var dst = File.Create(tmp))
                if (keys is null) src.CopyTo(dst);
                else
                {
                    using var plain = ItunesBackup.Decrypt(src, ItunesBackup.UnwrapClassed(keys, manifestKey!), db.Length);
                    plain.CopyTo(dst);
                    if (dst.Length > 0)
                    {
                        dst.Position = dst.Length - 1;
                        if (dst.ReadByte() is var pad and > 0 and <= 16) dst.SetLength(dst.Length - pad); // PKCS#7
                    }
                }
            using var con = CaseSession.OpenReadOnly(tmp);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT fileID, domain, relativePath, file FROM Files WHERE flags = 1";
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
            {
                var id = rd.IsDBNull(0) ? "" : rd.GetString(0);
                if (id.Length < 3 || id.Any(c => !char.IsAsciiHexDigit(c))) continue; // a file id names a file in the backup, nothing else
                if (Member(id[..2] + "/" + id) is not { } m) continue;
                var path = BackupKey(rd);
                if (index.ContainsKey(path)) continue; // a member of the zip with that very name keeps it
                var rec = rd.IsDBNull(3) ? null : ItunesBackup.FileRecord((byte[])rd[3]);
                index[path] = keys is null ? new Entry(m.Length, Zip: m, Times: BackupTimes(rec))
                    : rec is { Size: { } size, Key: { } key } ? new Entry(size, Zip: m, Key: key, Times: BackupTimes(rec))
                    : new Entry(m.Length, Zip: m, Key: [], Times: BackupTimes(rec));
                index.Remove(Normalize(m.FullName)); // listed by its domain path, not by its hash
            }
        }
        finally { File.Delete(tmp); }
        return new ExtractionFiles(input, encrypted ? "encrypted UFED advanced logical zip" : "UFED advanced logical zip", zip: zip, index: index, classKeys: keys);

        static byte[] Read(ZipArchiveEntry e)
        {
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    /// <summary>The times the extraction records for the file; null when it records none (a portable case, whose zip holds
    /// the time it was written: it carries them in its manifest) or does not have it. A file inside an archive of the
    /// extraction has those its archive records (zip, tar, a .gz header), once the archive is listed (<see cref="ArchiveFiles"/>).
    /// A folder gives its copy's modification time, said so (<see cref="TimeSource.Copy"/>), never the copy's creation time.</summary>
    public FileTimes? Times(string rel)
    {
        if (SplitInside(rel) is not null) lock (_inside) return _insideTimes.GetValueOrDefault(rel);
        if (Kind == "portable case") return null;
        if (_dir is not null)
            return InDir(rel) is { } p && File.Exists(p) ? new(TimeSource.Copy, Modified: new DateTimeOffset(File.GetLastWriteTimeUtc(p))) : null;
        if (!_entries.TryGetValue(rel, out var e)) return null;
        if (e.Zip is not null && e.ZipIndex >= 0) return _zipTimes!.Value is var all && e.ZipIndex < all.Length ? all[e.ZipIndex] : null;
        if (e.File is null || e.Key is not null) return e.Times;
        if (_manifest is null) return null;
        try // an unencrypted backup: the record of its Manifest.db (the copy read when it was listed)
        {
            using var con = _manifest.Connect(applyWal: true);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT file FROM Files WHERE fileID = $id";
            cmd.Parameters.AddWithValue("$id", Path.GetFileName(e.File));
            return cmd.ExecuteScalar() is byte[] blob ? BackupTimes(ItunesBackup.FileRecord(blob)) : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { return null; }
    }

    static DateTimeOffset? Unix(long? s) => s is >= -62135596800 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(s.Value) : null;

    static FileTimes? BackupTimes(ItunesBackup.BackupFile? r) => r is null || (r.Modified ?? r.Birth ?? r.Changed) is null ? null
        : new(TimeSource.Backup, Modified: Unix(r.Modified), Created: Unix(r.Birth), Changed: Unix(r.Changed));

    /// <summary>A tar header's times: the modification time, and the access, change and creation times a PAX header
    /// (atime, ctime, LIBARCHIVE.creationtime) or a GNU one (left zero when not recorded) adds.</summary>
    static FileTimes TarTimes(TarEntry e)
    {
        DateTimeOffset? Pax(string k) => e is PaxTarEntry p && p.ExtendedAttributes.TryGetValue(k, out var v)
            && decimal.TryParse(v, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s)
            && s is > -62135596800m and < 253402300799m ? DateTimeOffset.UnixEpoch.AddTicks((long)(s * TimeSpan.TicksPerSecond)) : null;
        static DateTimeOffset? Gnu(DateTimeOffset t) => t == DateTimeOffset.UnixEpoch ? null : t;
        return e is GnuTarEntry g ? new(TimeSource.Tar, e.ModificationTime, Accessed: Gnu(g.AccessTime), Changed: Gnu(g.ChangeTime))
            : new(TimeSource.Tar, e.ModificationTime, Created: Pax("LIBARCHIVE.creationtime"), Accessed: Pax("atime"), Changed: Pax("ctime"));
    }

    static int U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    /// <summary>The times of every entry of a zip, in its central directory's order (that of ZipArchive.Entries); empty
    /// when the directory cannot be read or does not list <paramref name="count"/> entries, so no file gets another's.</summary>
    static FileTimes?[] ReadZipTimes(string path, int count)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            var tail = new byte[(int)Math.Min(f.Length, 22 + 0xFFFF)];
            f.Seek(-tail.Length, SeekOrigin.End);
            f.ReadExactly(tail);
            var at = tail.Length - 22;
            while (at >= 0 && (U32(tail, at) != 0x06054b50 || at + 22 + U16(tail, at + 20) != tail.Length)) at--; // the end record, its comment last
            if (at < 0) return [];
            long entries = U16(tail, at + 10), offset = U32(tail, at + 16);
            if (entries == 0xFFFF || offset == 0xFFFFFFFF || U32(tail, at + 12) == 0xFFFFFFFF) // Zip64: the locator just before points to its end record
            {
                var end = f.Length - tail.Length + at;
                var b = new byte[56];
                if (end < 20) return [];
                f.Position = end - 20;
                f.ReadExactly(b, 0, 20);
                if (U32(b, 0) != 0x07064b50) return [];
                f.Position = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(8));
                f.ReadExactly(b);
                if (U32(b, 0) != 0x06064b50) return [];
                (entries, offset) = (BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(32)), BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(48)));
            }
            if (entries != count) return [];
            f.Position = offset;
            var list = new FileTimes?[count];
            var head = new byte[46];
            for (var i = 0; i < count; i++)
            {
                f.ReadExactly(head);
                if (U32(head, 0) != 0x02014b50) return [];
                f.Seek(U16(head, 28), SeekOrigin.Current);
                var extra = new byte[U16(head, 30)];
                f.ReadExactly(extra);
                f.Seek(U16(head, 32), SeekOrigin.Current);
                list[i] = ZipEntryTimes(extra, U16(head, 12), U16(head, 14));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    /// <summary>An entry's times from its central-directory extra fields: the NTFS times (0x000A), else the Info-ZIP
    /// extended timestamp (0x5455, the times its length holds), else the MS-DOS time, which has no zone.</summary>
    static FileTimes? ZipEntryTimes(ReadOnlySpan<byte> extra, int time, int date)
    {
        FileTimes? ut = null;
        for (var i = 0; i + 4 <= extra.Length; i += 4 + U16(extra, i + 2))
        {
            int id = U16(extra, i), len = U16(extra, i + 2);
            if (i + 4 + len > extra.Length) break; // a field longer than the extra: neither it nor what follows is read
            var d = extra.Slice(i + 4, len);
            if (id == 0x000A)
                for (var j = 4; j + 4 <= d.Length && j + 4 + U16(d, j + 2) <= d.Length; j += 4 + U16(d, j + 2))
                    if (U16(d, j) == 1 && U16(d, j + 2) >= 24)
                        return new(TimeSource.ZipNtfs, Modified: FileTime(d[(j + 4)..]), Accessed: FileTime(d[(j + 12)..]), Created: FileTime(d[(j + 20)..]));
            if (id == 0x5455 && len >= 1 && ut is null)
            {
                var t = new DateTimeOffset?[3];
                for (int bit = 0, k = 1; bit < 3; bit++)
                    if ((d[0] & (1 << bit)) != 0 && k + 4 <= len) { t[bit] = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt32LittleEndian(d[k..])); k += 4; }
                if (t.Any(x => x is not null)) ut = new(TimeSource.ZipExtended, Modified: t[0], Accessed: t[1], Created: t[2]);
            }
        }
        if (ut is not null) return ut;
        int y = 1980 + (date >> 9), mo = (date >> 5) & 15, day = date & 31, h = time >> 11, mi = (time >> 5) & 63, s = (time & 31) * 2;
        return mo is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(y, mo) && h < 24 && mi < 60 && s < 60
            ? new(TimeSource.ZipDos, NoZone: new DateTime(y, mo, day, h, mi, s)) : null;
    }

    static DateTimeOffset? FileTime(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt64LittleEndian(b) is var ft and > 0 and <= 2650467743999999999
        ? new DateTimeOffset(DateTime.FromFileTimeUtc(ft)) : null;

    internal static string Normalize(string p)
    {
        p = p.Replace('\\', '/');
        while (p.StartsWith("./")) p = p[2..];
        return p.TrimStart('/');
    }
    static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    /// <summary>The media file a record value names: a full device path ("/storage/emulated/0/DCIM/x.jpg") or a bare
    /// file name. Candidates with the same name are ranked by how many trailing folders they share with the value and
    /// with the other values of the record (e.g. a "DCIM/100APPLE" directory column); an unresolved tie gives null,
    /// so a record never shows somebody else's photo.</summary>
    public string? Find(string value, IEnumerable<string> context)
    {
        var v = Normalize(value.Trim());
        if (!MediaExtensions.Contains(Path.GetExtension(v))) return null;
        var hits = _byName[Path.GetFileName(v).ToLowerInvariant()].ToList();
        if (hits.Count <= 1) return hits.FirstOrDefault();
        var dirs = context.Select(c => Normalize(c.Trim()).TrimEnd('/')).Where(c => c.Contains('/') && c != v).ToList();
        var ranked = hits.Select(h => (h, score: SharedTail(h, v) + dirs.Count(d => Path.GetDirectoryName(h)!.Replace('\\', '/')
                .EndsWith(d, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(x => x.score).ToList();
        return ranked[0].score > 1 && ranked[0].score > ranked[1].score ? ranked[0].h : null;
    }

    /// <summary>Whether any media file of the extraction has the file name <paramref name="value"/> ends in (case ignored).</summary>
    public bool HasName(string value) => _byName.Contains(Path.GetFileName(Normalize(value.Trim())).ToLowerInvariant());

    static int SharedTail(string a, string b)
    {
        var x = a.Split('/'); var y = b.Split('/');
        int n = 0;
        while (n < x.Length && n < y.Length && string.Equals(x[^(n + 1)], y[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// <summary>Every file of the extraction, relative with '/' separators.</summary>
    public IEnumerable<string> AllPaths() => _dir is null ? _entries.Keys.ToList()
        : Directory.EnumerateFileSystemEntries(_dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Select(f => Normalize(Path.GetRelativePath(_dir, f)));

    /// <summary>Every file with its size, for the file browser.</summary>
    public IReadOnlyList<(string Path, long Size)> Files() => _dir is null ? _entries.Select(e => (e.Key, e.Value.Size)).ToList()
        : new DirectoryInfo(_dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            .Select(f => (Normalize(Path.GetRelativePath(_dir, f.FullName)), f.Length)).ToList();

    /// <summary>The file's bytes, for thumbnails; null when it is larger than <paramref name="max"/> or unreadable.</summary>
    public byte[]? Read(string rel, long max)
    {
        var size = SizeOf(rel);
        if (size < 0 || size > max) return null;
        // the size of a compressed file is what its archive declares: the copy stops at the limit whatever it says
        return Read(rel, s => { var ms = new MemoryStream((int)Math.Min(size, 1 << 20)); return CopyAtMost(s, ms, max) ? ms.ToArray() : null; });
    }

    /// <summary>Copies the stream, <paramref name="max"/> bytes at most: false when it holds more (the copy is then partial).</summary>
    public static bool CopyAtMost(Stream from, Stream to, long max)
    {
        var buffer = new byte[81920];
        long total = 0;
        for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if ((total += n) > max) return false;
            to.Write(buffer, 0, n);
        }
        return true;
    }

    /// <summary>Runs <paramref name="use"/> on a read-only stream of the file; default when it cannot be opened.</summary>
    public T? Read<T>(string rel, Func<Stream, T> use)
    {
        try { return Open(rel, use); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { return default; }
    }

    /// <summary>The extraction's file a path the report records names (a media's SourcePath), matched as <see cref="NotIn"/>
    /// matches them: the path itself, else the one file at its device path; null when there is none, or two, or (with
    /// <paramref name="size"/>) one of other bytes, which is not that file.</summary>
    public string? Locate(string recorded, long size = -1)
    {
        if (recorded != recorded.Trim()) return null; // "a.jpg " is another file
        var rel = Normalize(recorded);
        if (!Contains(rel) && _byRecorded.Value[EvidenceOrigin.DevicePath(recorded)].Take(2).ToList() is [var one]) rel = one;
        return Contains(rel) && (size < 0 || SizeOf(rel) == size) ? rel : null;
    }

    /// <summary>Whether the extraction has this file.</summary>
    public bool Contains(string rel) => SplitInside(rel) is not null ? InsideSize(rel) >= 0
        : _dir is null ? _entries.ContainsKey(rel) : InDir(rel) is { } p && File.Exists(p);

    /// <summary>The file's size; -1 when the extraction does not have it.</summary>
    public long SizeOf(string rel) => SplitInside(rel) is not null ? InsideSize(rel) :
        _dir is null ? _entries.GetValueOrDefault(rel)?.Size ?? -1 : InDir(rel) is { } p && new FileInfo(p) is { Exists: true } f ? f.Length : -1;

    /// <summary>The file under the extraction folder; null for a path that would leave it ("..", rooted).</summary>
    string? InDir(string rel)
    {
        var root = Path.GetFullPath(_dir!).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        // separators made native: a "\\?\" path, as ALEAPP records its input, is not normalised by Windows
        var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>Runs <paramref name="use"/> on a read-only stream of the file; a missing or unreadable file throws.</summary>
    // ponytail: the zip lock is held for the whole read; a multi-GB entry stalls thumbnails meanwhile
    // ponytail: a tar.gz member is found by decompressing from the start; Each() reads many in one pass
    public T Open<T>(string rel, Func<Stream, T> use)
    {
        if (SplitInside(rel) is var (archive, entry)) return OpenInside(archive, entry, use);
        if (_dir is not null)
        {
            using var f = File.OpenRead(InDir(rel) ?? throw new FileNotFoundException("Outside the extraction.", rel));
            return use(f);
        }
        if (!_entries.TryGetValue(rel, out var e)) throw new FileNotFoundException("Not in the extraction.", rel);
        if (e.Zip is not null)
            lock (_lock)
            {
                // From Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): a view or background job still reading after
                // the case closed (or the extraction was located again) gets an IOException, which every reader handles.
                if (_disposed) throw new ExtractionClosedException(rel);
                Stream zs;
                try { zs = e.Zip.Open(); }
                catch (ObjectDisposedException x) { throw new ExtractionClosedException(rel, x); }
                using var z = zs;
                if (e.Key is null) return use(z);
                using var plain = ItunesBackup.Decrypt(z, ItunesBackup.UnwrapClassed(_classKeys!, e.Key), e.Size); // a UFED zip's encrypted Snapshot
                return use(plain);
            }
        if (e.File is not null)
        {
            using var f = File.OpenRead(e.File);
            if (e.Key is null) return use(f);
            using var plain = ItunesBackup.Decrypt(f, ItunesBackup.UnwrapClassed(_classKeys!, e.Key), e.Size);
            return use(plain);
        }
        if (!_gz)
        {
            using var slice = new Slice(File.OpenRead(_tar!), e.TarData, e.Size);
            return use(slice);
        }
        T? result = default;
        var found = false;
        Each([rel], (_, s) => { result = use(s); found = true; });
        return found ? result! : throw new FileNotFoundException("Not readable in the extraction.", rel);
    }

    /// <summary>Runs <paramref name="use"/> on each of <paramref name="paths"/> it can read, in the extraction's own
    /// order (one pass over a tar.gz); <paramref name="failed"/> gets those it cannot.</summary>
    public void Each(IEnumerable<string> paths, Action<string, Stream> use, CancellationToken ct = default, Action<string>? failed = null)
    {
        var all = paths.ToList();
        var oneByOne = _gz ? all.Where(p => SplitInside(p) is not null).ToList() : all; // a tar.gz's own files in one pass
        foreach (var rel in oneByOne)
        {
            ct.ThrowIfCancellationRequested();
            try { Open(rel, s => { use(rel, s); return 0; }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { failed?.Invoke(rel); }
        }
        if (!_gz) return;
        var left = all.Except(oneByOne).ToHashSet(StringComparer.Ordinal);
        if (left.Count == 0) return;
        try
        {
            using var fs = File.OpenRead(_tar!);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var r = new TarReader(gz);
            while (left.Count > 0 && r.GetNextEntry() is { } e)
            {
                ct.ThrowIfCancellationRequested();
                if (e.DataStream is null || !left.Remove(Normalize(e.Name))) continue;
                // one file that fails is reported as failed and the pass goes on; a damaged archive ends it below
                // a cut archive ends a file early without an error: reading past the cut throws, so the file is failed,
                // never taken as whole
                try { use(Normalize(e.Name), new WholeOrThrow(e.DataStream, e.Length, e.Name)); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { failed?.Invoke(Normalize(e.Name)); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { }
        foreach (var rel in left) failed?.Invoke(rel);
    }

    /// <summary>A tar entry's data that throws where the archive ends before the entry does (a damaged or cut tar.gz),
    /// instead of ending quietly as if the file were shorter.</summary>
    sealed class WholeOrThrow(Stream inner, long length, string name) : Stream
    {
        long _read;
        public override int Read(byte[] buffer, int offset, int count) => Check(inner.Read(buffer, offset, count), count);
        public override int Read(Span<byte> buffer) => Check(inner.Read(buffer), buffer.Length);
        int Check(int n, int asked)
        {
            _read += n;
            if (n == 0 && asked > 0 && _read < length)
                throw new EndOfStreamException($"The archive ends inside {name}: {_read:N0} of its {length:N0} bytes.");
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The extraction's content manifest: one "&lt;sha256&gt;  &lt;path&gt;" line per file, paths relative, NFC and
    /// '/'-separated, sorted by their UTF-8 bytes. Its SHA-256 is the root: it names the content, whatever folder or zip
    /// the extraction sits in. Files that cannot be read are returned apart, never left out silently.</summary>
    public (string Manifest, string Root, IReadOnlyList<string> Unreadable) ContentManifest(IProgress<(int, int)>? progress = null, CancellationToken ct = default)
    {
        var files = _dir is null ? _entries.Keys.ToList()
            : Directory.EnumerateFiles(_dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 })
                .Select(f => Normalize(Path.GetRelativePath(_dir, f))).ToList();
        var lines = new List<(byte[] Key, string Line)>();
        var unreadable = new List<string>();
        var done = 0;
        Each(files, (rel, s) =>
        {
            var path = rel.Normalize(NormalizationForm.FormC);
            lines.Add((Encoding.UTF8.GetBytes(path), $"{Convert.ToHexStringLower(SHA256.HashData(s))}  {path}\n"));
            progress?.Report((++done, files.Count));
        }, ct, rel => { unreadable.Add(rel); progress?.Report((++done, files.Count)); });
        lines.Sort((a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        var manifest = string.Concat(lines.Select(l => l.Line));
        return (manifest, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))), unreadable);
    }

    /// <summary>A read-only copy of the file in the temp folder, for viewers that need a path; the evidence is never
    /// handed to another program.</summary>
    public string? CopyOut(string rel)
    {
        if (_disposed) return null; // the case closed while a background job still asks: its copies are being deleted
        var name = string.Concat(Path.GetFileName(rel).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var target = Path.Combine(_cache, Hash(rel), name is "" or "." or ".." ? "file" : name);
        var tmp = target + ".part";
        try
        {
            if (File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)) return target; // one that lost the mark may have been changed: copied again
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // a compressed file may expand without end: the copy never takes the last gigabyte of the temp disk
            var room = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(tmp))!).AvailableFreeSpace - (1L << 30);
            if (!Open(rel, s => { using var dst = File.Create(tmp); return CopyAtMost(s, dst, room); })) { File.Delete(tmp); return null; }
            File.Move(tmp, target, true);
            File.SetAttributes(target, FileAttributes.ReadOnly);
            if (!_disposed) return target;
            TempWork.DeleteTree(Path.GetDirectoryName(target)!); // closed during the copy: its folder may already be deleted
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { return null; }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    // ---- archives inside the extraction (zip, also APK/JAR/Office; tar; tar.gz; gz), browsed in place ----

    /// <summary>Separates an archive of the extraction from a file inside it: "sdcard/x.zip!/a/b.txt". Archives nest.</summary>
    public const string Inside = "!/";
    readonly HashSet<string> _archives = new(StringComparer.Ordinal);      // archives listed, so their files can be read
    readonly Dictionary<string, long> _inside = new(StringComparer.Ordinal); // their files, with their size
    readonly Dictionary<string, FileTimes> _insideTimes = new(StringComparer.Ordinal); // and the times their archive records

    /// <summary>The archive and the file inside it, for a path of a file in an archive listed by <see cref="ArchiveFiles"/>;
    /// null for any other path (a real folder named "x!" stays a folder).</summary>
    (string Archive, string Entry)? SplitInside(string rel)
    {
        lock (_inside)
        {
            if (_archives.Count == 0) return null;
            for (var i = rel.LastIndexOf(Inside, StringComparison.Ordinal); i > 0; i = rel.LastIndexOf(Inside, i - 1, StringComparison.Ordinal))
                if (_archives.Contains(rel[..i])) return (rel[..i], rel[(i + Inside.Length)..]);
            return null;
        }
    }

    long InsideSize(string rel) { lock (_inside) return _inside.TryGetValue(rel, out var n) ? n : -1; }

    /// <summary>What kind of archive the bytes start: "zip", "tar", "tar.gz" (by its name), "gz", or null.</summary>
    public static string? ArchiveKind(ReadOnlySpan<byte> head, string name)
    {
        if (head is [0x50, 0x4B, 0x03, 0x04, ..] or [0x50, 0x4B, 0x05, 0x06, ..]) return "zip";
        if (IsTar(head)) return "tar";
        if (head is [0x1F, 0x8B, ..])
            return name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ? "tar.gz" : "gz";
        return null;
    }

    static bool IsTar(ReadOnlySpan<byte> head) => head.Length >= 262 && head.Slice(257, 5).SequenceEqual("ustar"u8);

    static byte[] Head(Stream s, int max)
    {
        var b = new byte[max];
        int got = 0, n;
        while (got < max && (n = s.Read(b, got, max - got)) > 0) got += n;
        return b[..got];
    }

    /// <summary>The file's kind of archive by its first bytes ("gz" holding a tar is "tar.gz"); null when it is not one.</summary>
    public string? ArchiveKind(string rel)
    {
        var kind = Read(rel, s => ArchiveKind(Head(s, 512), rel));
        if (kind == "gz" && Read(rel, s => { using var g = new GZipStream(s, CompressionMode.Decompress); return IsTar(Head(g, 512)); })) kind = "tar.gz";
        return kind;
    }

    /// <summary>
    /// The files inside an archive of the extraction, as "archive!/name" paths that then read like any other file
    /// (archives inside it can be listed in turn); empty when it is not an archive or cannot be read. The archive is read
    /// from its read-only copy (<see cref="CopyOut"/>): nothing is unpacked, the extraction is not touched.
    /// </summary>
    // ponytail: 7-Zip and RAR are not read (no reader in .NET); add a library if they turn up
    public IReadOnlyList<(string Path, long Size)> ArchiveFiles(string rel)
    {
        var list = new List<(string Path, long Size, FileTimes? Times)>();
        try
        {
            if (ArchiveKind(rel) is not { } kind || CopyOut(rel) is not { } copy) return [];
            using var f = File.OpenRead(copy);
            switch (kind)
            {
                case "zip":
                    using (var z = new ZipArchive(f, ZipArchiveMode.Read))
                    {
                        var times = ReadZipTimes(copy, z.Entries.Count); // in the order of Entries
                        for (var i = 0; i < z.Entries.Count; i++)
                            if (z.Entries[i] is var e && !e.FullName.EndsWith('/'))
                                list.Add((rel + Inside + Normalize(e.FullName), e.Length, i < times.Length ? times[i] : null));
                    }
                    break;
                case "gz": // one file: its name without ".gz", its size from the trailer (modulo 4 GB), its time from the header (0: none)
                    var mtime = Head(f, 8) is { Length: 8 } h ? U32(h, 4) : 0;
                    var size = -1L;
                    if (f.Length >= 4) { f.Seek(-4, SeekOrigin.End); size = BitConverter.ToUInt32(Head(f, 4)); }
                    var name = Path.GetFileName(rel);
                    list.Add((rel + Inside + (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name + ".out"), size,
                              mtime > 0 ? new FileTimes(TimeSource.Gzip, Modified: Unix(mtime)) : null));
                    break;
                default:
                    using (Stream src = kind == "tar" ? f : new GZipStream(f, CompressionMode.Decompress))
                    using (var r = new TarReader(src))
                        while (r.GetNextEntry() is { } e)
                            if (e.DataStream is not null) list.Add((rel + Inside + Normalize(e.Name), e.Length, TarTimes(e)));
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException) { }
        lock (_inside)
        {
            if (list.Count > 0) _archives.Add(rel);
            foreach (var (p, s, t) in list)
            {
                _inside[p] = s;
                if (t is not null) _insideTimes[p] = t;
            }
        }
        return list.Select(e => (e.Path, e.Size)).ToList();
    }

    T OpenInside<T>(string archive, string entry, Func<Stream, T> use)
    {
        var kind = ArchiveKind(archive) ?? throw new InvalidDataException("Not an archive.");
        var copy = CopyOut(archive) ?? throw new FileNotFoundException("The archive cannot be read.", archive);
        using var f = File.OpenRead(copy);
        switch (kind)
        {
            case "zip":
            {
                using var z = new ZipArchive(f, ZipArchiveMode.Read);
                var e = z.Entries.FirstOrDefault(x => Normalize(x.FullName) == entry) ?? throw new FileNotFoundException("Not in the archive.", entry);
                using var s = e.Open();
                return use(s);
            }
            case "gz":
            {
                using var g = new GZipStream(f, CompressionMode.Decompress);
                return use(g);
            }
            default:
            {
                using Stream src = kind == "tar" ? f : new GZipStream(f, CompressionMode.Decompress);
                using var r = new TarReader(src);
                while (r.GetNextEntry() is { } e)
                    if (e.DataStream is { } ds && Normalize(e.Name) == entry) return use(ds);
                throw new FileNotFoundException("Not in the archive.", entry);
            }
        }
    }

    /// <summary>Media ids of extraction files: the prefix and a hash of the path, so each file keeps its own AI results.</summary>
    public const string RefPrefix = "x-";
    public static bool IsExtraction(MediaRef m) => m.RefId.StartsWith(RefPrefix, StringComparison.Ordinal);

    /// <summary>A gallery/details entry for an extraction file; FullPath is set once it has been copied out.</summary>
    public MediaRef ToMedia(string rel, string? copied = null) =>
        new(RefPrefix + Hash(rel), Path.GetFileName(rel), null, rel, null, copied, "", EvidenceOrigin.DevicePath(Path.GetDirectoryName(rel)));

    /// <summary>The folder of this extraction's copies (<see cref="CopyOut"/>), under <see cref="CopyRoot"/>.</summary>
    public string CopyDir => _cache;

    volatile bool _disposed;

    /// <summary>Closes the zip under the read lock: a read in progress finishes first, a later one gets
    /// <see cref="ExtractionClosedException"/> (from Alessio Ferrara's fork).</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _zip?.Dispose();
        }
        _manifest?.Dispose();
    }

    /// <summary>A read-only window on a tar member's bytes; owns the file stream it reads.</summary>
    sealed class Slice(Stream inner, long start, long length) : Stream
    {
        long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => _pos = Math.Clamp(value, 0, length); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= length) return 0;
            inner.Position = start + _pos;
            var n = inner.Read(buffer, offset, (int)Math.Min(count, length - _pos));
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>The extraction was closed (case closed, extraction located again) while a view or job still read from it.
/// An IOException, so every reader that skips an unreadable file skips this one too. From Alessio Ferrara's fork.</summary>
public sealed class ExtractionClosedException(string rel, Exception? inner = null)
    : IOException($"The extraction was closed while {rel} was being read.", inner);
