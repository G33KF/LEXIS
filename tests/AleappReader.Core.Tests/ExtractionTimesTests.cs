using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using static AleappReader.Core.ExtractionFiles;

namespace AleappReader.Core.Tests;

/// <summary>The times an extraction records for its files: a zip's central directory (Info-ZIP extended timestamp, NTFS
/// times, else the MS-DOS time, with no zone), a tar header, a backup's Manifest.db; a folder only has its copy's.</summary>
public class ExtractionTimesTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    static DateTimeOffset U(long s) => DateTimeOffset.FromUnixTimeSeconds(s);

    static byte[] Ut(byte flags, params int[] times) // 0x5455: flags, then the times its length holds
    {
        var d = new byte[1 + 4 * times.Length];
        d[0] = flags;
        for (var i = 0; i < times.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(1 + 4 * i), times[i]);
        return Field(0x5455, d);
    }

    static byte[] Ntfs(DateTimeOffset m, DateTimeOffset a, DateTimeOffset c)
    {
        var d = new byte[32];
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(6), 24);
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(8), m.ToFileTime());
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(16), a.ToFileTime());
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(24), c.ToFileTime());
        return Field(0x000A, d);
    }

    static byte[] Field(ushort id, byte[] data, int? size = null)
    {
        var f = new byte[4 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(f, id);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(2), (ushort)(size ?? data.Length));
        data.CopyTo(f, 4);
        return f;
    }

    // 2020-01-02 03:04:06 as MS-DOS time and date
    const ushort DosTime = (3 << 11) | (4 << 5) | 3, DosDate = ((2020 - 1980) << 9) | (1 << 5) | 2;

    /// <summary>A zip of empty stored files with these central-directory extras, written by hand (.NET writes no extras);
    /// with <paramref name="zip64"/> its end record points to a Zip64 one.</summary>
    static byte[] Zip(bool zip64, params (string Name, byte[] Extra)[] entries)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        var offsets = new List<uint>();
        foreach (var (name, _) in entries)
        {
            offsets.Add((uint)ms.Position);
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)0); w.Write(DosTime); w.Write(DosDate);
            w.Write(0u); w.Write(0u); w.Write(0u); w.Write((ushort)Encoding.UTF8.GetByteCount(name)); w.Write((ushort)0); w.Write(Encoding.UTF8.GetBytes(name));
        }
        var cd = ms.Position;
        for (var i = 0; i < entries.Length; i++)
        {
            var (name, extra) = entries[i];
            w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)0); w.Write(DosTime); w.Write(DosDate);
            w.Write(0u); w.Write(0u); w.Write(0u); w.Write((ushort)Encoding.UTF8.GetByteCount(name)); w.Write((ushort)extra.Length); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(offsets[i]); w.Write(Encoding.UTF8.GetBytes(name)); w.Write(extra);
        }
        var cdSize = ms.Position - cd;
        if (zip64)
        {
            var at = ms.Position;
            w.Write(0x06064b50u); w.Write(44UL); w.Write((ushort)45); w.Write((ushort)45); w.Write(0u); w.Write(0u);
            w.Write((ulong)entries.Length); w.Write((ulong)entries.Length); w.Write((ulong)cdSize); w.Write((ulong)cd);
            w.Write(0x07064b50u); w.Write(0u); w.Write((ulong)at); w.Write(1u);
        }
        w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0);
        w.Write(zip64 ? (ushort)0xFFFF : (ushort)entries.Length); w.Write(zip64 ? (ushort)0xFFFF : (ushort)entries.Length);
        w.Write(zip64 ? 0xFFFFFFFFu : (uint)cdSize); w.Write(zip64 ? 0xFFFFFFFFu : (uint)cd); w.Write((ushort)0);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_zip_gives_the_times_its_central_directory_records(bool zip64)
    {
        var (m, a, c) = (U(1_700_000_000), U(1_700_000_100), U(1_600_000_000));
        var path = Path.Combine(_c.Root, $"times{zip64}.zip");
        File.WriteAllBytes(path, Zip(zip64,
            ("a/", []),
            ("a/ut3.txt", Ut(7, 1_700_000_000, 1_700_000_100, 1_600_000_000)),
            ("a/ut1.txt", Ut(7, 1_700_000_000)), // a central directory usually keeps the modification time alone
            ("a/ntfs.txt", Ntfs(m.AddTicks(1234567), a, c)),
            ("a/dos.txt", []),
            ("a/bad.txt", Field(0x5455, [7, 1, 2, 3, 4], size: 13)), // a field longer than the extra: not read
            ("a/zero.txt", Ut(1, 0))));
        using var x = ExtractionFiles.Open(path)!;
        Assert.Equal(new FileTimes(TimeSource.ZipExtended, Modified: m, Accessed: a, Created: c), x.Times("a/ut3.txt"));
        Assert.Equal(new FileTimes(TimeSource.ZipExtended, Modified: m), x.Times("a/ut1.txt"));
        Assert.Equal(new FileTimes(TimeSource.ZipNtfs, Modified: m.AddTicks(1234567), Accessed: a, Created: c), x.Times("a/ntfs.txt"));
        var dos = new FileTimes(TimeSource.ZipDos, NoZone: new DateTime(2020, 1, 2, 3, 4, 6));
        Assert.Equal(dos, x.Times("a/dos.txt"));
        Assert.Equal(dos, x.Times("a/bad.txt"));
        Assert.Equal(new FileTimes(TimeSource.ZipExtended, Modified: U(0)), x.Times("a/zero.txt")); // recorded as written
        Assert.Null(x.Times("a/missing.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_tar_gives_its_header_times(bool gz)
    {
        var path = Path.Combine(_c.Root, gz ? "t.tar.gz" : "t.tar");
        using (var f = File.Create(path))
        using (Stream s = gz ? new GZipStream(f, CompressionLevel.Fastest) : f)
        using (var w = new TarWriter(s, leaveOpen: true))
        {
            w.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "p.txt", new Dictionary<string, string>
            {
                ["atime"] = "1700000100.5", ["ctime"] = "1700000200", ["LIBARCHIVE.creationtime"] = "1600000000",
            }) { ModificationTime = U(1_700_000_000) });
            w.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, "g.txt")
                { ModificationTime = U(1_700_000_000), AccessTime = U(1_700_000_300), ChangeTime = U(1_700_000_400) });
            w.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "u.txt") { ModificationTime = U(1_700_000_000) });
        }
        using var x = ExtractionFiles.Open(path)!;
        Assert.Equal(new FileTimes(TimeSource.Tar, Modified: U(1_700_000_000), Accessed: U(1_700_000_100).AddMilliseconds(500),
                                   Changed: U(1_700_000_200), Created: U(1_600_000_000)), x.Times("p.txt"));
        Assert.Equal(new FileTimes(TimeSource.Tar, Modified: U(1_700_000_000), Accessed: U(1_700_000_300), Changed: U(1_700_000_400)), x.Times("g.txt"));
        Assert.Equal(new FileTimes(TimeSource.Tar, Modified: U(1_700_000_000)), x.Times("u.txt"));
    }

    [Fact]
    public void A_file_inside_an_archive_of_the_extraction_gives_the_times_its_archive_records()
    {
        var dir = Path.Combine(_c.Root, "nest");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "in.zip"), Zip(false, ("a.txt", Ut(1, 1_700_000_000))));
        using (var f = File.Create(Path.Combine(dir, "in.tar")))
        using (var w = new TarWriter(f))
            w.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "t.txt") { ModificationTime = U(1_600_000_000), DataStream = new MemoryStream("t"u8.ToArray()) });
        var gz = Path.Combine(dir, "g.txt.gz");
        using (var f = File.Create(gz))
        using (var g = new GZipStream(f, CompressionLevel.Fastest)) g.Write("gz"u8);
        var bytes = File.ReadAllBytes(gz);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1_500_000_000); // the header's MTIME, which .NET leaves 0
        File.WriteAllBytes(gz, bytes);
        using var x = ExtractionFiles.Open(dir)!;
        Assert.Null(x.Times("in.zip!/a.txt")); // its archive not listed yet
        foreach (var a in new[] { "in.zip", "in.tar", "g.txt.gz" }) Assert.NotEmpty(x.ArchiveFiles(a));
        Assert.Equal(new FileTimes(TimeSource.ZipExtended, Modified: U(1_700_000_000)), x.Times("in.zip!/a.txt"));
        Assert.Equal(new FileTimes(TimeSource.Tar, Modified: U(1_600_000_000)), x.Times("in.tar!/t.txt"));
        Assert.Equal(new FileTimes(TimeSource.Gzip, Modified: U(1_500_000_000)), x.Times("g.txt.gz!/g.txt"));
    }

    [Fact]
    public void A_folder_gives_only_its_copys_modification_time()
    {
        var dir = Path.Combine(_c.Root, "fs");
        Directory.CreateDirectory(Path.Combine(dir, "sdcard"));
        var file = Path.Combine(dir, "sdcard", "a.txt");
        File.WriteAllText(file, "a");
        File.SetLastWriteTimeUtc(file, U(1_700_000_000).UtcDateTime);
        using var x = ExtractionFiles.Open(dir)!;
        Assert.Equal(new FileTimes(TimeSource.Copy, Modified: U(1_700_000_000)), x.Times("sdcard/a.txt"));
        File.WriteAllText(Path.Combine(_c.Root, "outside.txt"), "o");
        Assert.Null(x.Times("../outside.txt")); // beside the folder: never reached through it
        Assert.Null(x.Times("sdcard/none.txt"));
    }

    [Fact]
    public void A_path_the_report_records_is_found_in_the_extraction_as_the_same_file_or_not_at_all()
    {
        var dir = Path.Combine(_c.Root, "loc");
        foreach (var (rel, text) in new[] { ("Dump/data/media/0/DCIM/a.jpg", "12345"), ("CameraRollDomain/Media/b.jpg", "b"),
                     ("data/x.jpg", "x"), ("Dump/data/x.jpg", "dx"), ("Dump/data/y.jpg", "y1"), ("Other/data/y.jpg", "y2") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, rel))!);
            File.WriteAllText(Path.Combine(dir, rel), text);
        }
        using var x = ExtractionFiles.Open(dir)!;
        Assert.Equal("Dump/data/media/0/DCIM/a.jpg", x.Locate("Dump/data/media/0/DCIM/a.jpg"));  // as it is
        Assert.Equal("Dump/data/media/0/DCIM/a.jpg", x.Locate("/data/media/0/DCIM/a.jpg"));      // its device path
        Assert.Equal("Dump/data/media/0/DCIM/a.jpg", x.Locate("/data/media/0/DCIM/a.jpg", 5));   // same bytes count
        Assert.Null(x.Locate("/data/media/0/DCIM/a.jpg", 6));                                    // other bytes: not that file
        Assert.Equal("CameraRollDomain/Media/b.jpg", x.Locate("/private/var/mobile/Media/b.jpg")); // a backup domain
        Assert.Equal("data/x.jpg", x.Locate("/data/x.jpg"));  // the exact path first
        Assert.Null(x.Locate("/data/y.jpg"));                 // two files at that device path: neither
        Assert.Null(x.Locate("/data/none.jpg"));
        Assert.Null(x.Locate("/data/media/0/DCIM/a.jpg "));   // "a.jpg " is another file
    }

    [Fact]
    public void The_report_gives_the_times_its_LEAPP_read_for_each_file_its_modules_read()
    {
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_c.Root, "hash.db")}");
        con.Open();
        con.Exec("""
            CREATE TABLE _file_path_list (id INTEGER PRIMARY KEY, file_path TEXT NOT NULL, sha256 TEXT, kind TEXT,
              modified_time REAL, accessed_time REAL, changed_time REAL, created_time REAL, time_source TEXT,
              modified_no_zone TEXT, created_no_zone TEXT, accessed_no_zone TEXT, utc_offsets_as_stored TEXT);
            INSERT INTO _file_path_list VALUES (1, 'data/data/com.a/databases/a.db', 'ab', 'file', 1.7e9, 1.7e9 + 100, 1.7e9 + 200,
              1.6e9, 'tar header', NULL, NULL, NULL, NULL);
            INSERT INTO _file_path_list VALUES (2, './sdcard/DCIM/b.jpg', NULL, 'file', 1700000000.5, NULL, NULL, NULL,
              'Info-ZIP extended timestamp', NULL, NULL, NULL, NULL);
            INSERT INTO _file_path_list VALUES (3, 'SD/c.txt', NULL, 'file', NULL, NULL, NULL, NULL, 'FAT directory entry',
              '2020-01-02 03:04:06', '2020-01-02 03:04:05.12', '2020-01-03', 'modified -05:00');
            INSERT INTO _file_path_list VALUES (4, 'none.txt', NULL, 'file', NULL, NULL, NULL, NULL, 'none', NULL, NULL, NULL, NULL);
            """);
        Assert.Equal((true, new FileTimes(TimeSource.Report, Modified: U(1_700_000_000), Created: U(1_600_000_000), Accessed: U(1_700_000_100),
            Changed: U(1_700_000_200)) { By = "tar header" }), ReportTimes(con, "data/data/com.a/databases/a.db"));
        var b = new FileTimes(TimeSource.Report, Modified: DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_500)) { By = "Info-ZIP extended timestamp" };
        Assert.Equal((true, b), ReportTimes(con, "sdcard/DCIM/b.jpg"));  // "./a" and "/a" are "a"
        Assert.Equal((true, b), ReportTimes(con, "/sdcard/DCIM/b.jpg"));
        Assert.Equal((true, new FileTimes(TimeSource.Report) { By = "FAT directory entry", ModifiedNoZone = "2020-01-02 03:04:06",
            CreatedNoZone = "2020-01-02 03:04:05.12", AccessedNoZone = "2020-01-03", Offsets = "modified -05:00" }), ReportTimes(con, "SD/c.txt"));
        Assert.Equal((true, (FileTimes?)null), ReportTimes(con, "none.txt"));   // read, no time recorded
        Assert.Equal((true, (FileTimes?)null), ReportTimes(con, "other.txt"));  // no module read it
        con.Exec("ALTER TABLE _file_path_list RENAME TO old; CREATE TABLE _file_path_list (id INTEGER PRIMARY KEY, file_path TEXT NOT NULL, sha256 TEXT, kind TEXT)");
        Assert.Equal((false, (FileTimes?)null), ReportTimes(con, "data/data/com.a/databases/a.db")); // a report made without --hash
    }
}
