using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AleappReader.Core.Tests;

/// <summary>An encrypted iTunes backup built here the way Apple's keybag works, read back through ExtractionFiles.</summary>
public class BackupTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    [Fact]
    public void Aes_key_wrap_matches_rfc3394()
    {
        var kek = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        var wrapped = Convert.FromHexString("1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5");
        Assert.Equal(wrapped, Wrap(kek, key));
        Assert.Equal(key, ItunesBackup.Unwrap(kek, wrapped));
        Assert.Null(ItunesBackup.Unwrap(new byte[16], wrapped)); // the wrong key fails the integrity check
    }

    [Fact]
    public void An_encrypted_backup_opens_locked_and_reads_with_its_password()
    {
        byte[] Rnd(int n) => RandomNumberGenerator.GetBytes(n);
        var (dpsl, salt, classKey, manifestKey, fileKey) = (Rnd(20), Rnd(20), Rnd(32), Rnd(32), Rnd(32));
        var kek = Rfc2898DeriveBytes.Pbkdf2(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes("pw"), dpsl, 10, HashAlgorithmName.SHA256, 32),
                                            salt, 1, HashAlgorithmName.SHA1, 32);
        var keybag = Tlv(("VERS", Be(4)), ("TYPE", Be(1)), ("UUID", Rnd(16)), ("WRAP", Be(0)), ("SALT", salt), ("ITER", Be(1)),
                         ("DPWT", Be(1)), ("DPIC", Be(10)), ("DPSL", dpsl),
                         ("UUID", Rnd(16)), ("CLAS", Be(3)), ("WRAP", Be(2)), ("KTYP", Be(0)), ("WPKY", Wrap(kek, classKey)));
        byte[] Classed(byte[] key) => [3, 0, 0, 0, .. Wrap(classKey, key)];

        var backup = Path.Combine(_c.Root, "enc-backup");
        var id = "3d0d7e5fb2ce288813306e4d4636395e047a3d28";
        Directory.CreateDirectory(Path.Combine(backup, id[..2]));
        File.WriteAllBytes(Path.Combine(backup, id[..2], id), Enc(fileKey, "sms"u8.ToArray()));
        File.WriteAllBytes(Path.Combine(backup, id[..2], id[..2] + "ff"), Enc(fileKey, "x"u8.ToArray()));
        var mbFile = Plist(new Dictionary<string, object>
        {
            ["$top"] = new Dictionary<string, object> { ["root"] = new Bplist.Uid(1) },
            ["$objects"] = new object[] { "$null", new Dictionary<string, object> { ["Size"] = 3L, ["ProtectionClass"] = 3L, ["EncryptionKey"] = new Bplist.Uid(2),
                                              ["LastModified"] = 1_700_000_000L, ["Birth"] = 1_600_000_000L, ["LastStatusChange"] = 1_700_000_200L },
                                          new Dictionary<string, object> { ["NS.data"] = Classed(fileKey) } },
        });
        var plainDb = Path.Combine(_c.Root, "plain-manifest.db");
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={plainDb};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE Files(fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB);" +
                              "INSERT INTO Files VALUES($id,'HomeDomain','Library/SMS/sms.db',1,$f),($id2,'HomeDomain','nokey.db',1,NULL);";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$id2", id[..2] + "ff");
            cmd.Parameters.AddWithValue("$f", mbFile);
            cmd.ExecuteNonQuery();
        }
        File.WriteAllBytes(Path.Combine(backup, "Manifest.db"), Enc(manifestKey, File.ReadAllBytes(plainDb)));
        File.WriteAllBytes(Path.Combine(backup, "Manifest.plist"), Plist(new Dictionary<string, object>
        {
            ["IsEncrypted"] = true, ["BackupKeyBag"] = keybag, ["ManifestKey"] = Classed(manifestKey),
        }));

        using (var locked = ExtractionFiles.Open(backup)!) Assert.True(locked.Locked);
        Assert.Throws<CryptographicException>(() => ExtractionFiles.Open(backup, "wrong"));
        using var x = ExtractionFiles.Open(backup, "pw")!;
        Assert.Equal(("encrypted iTunes backup", false), (x.Kind, x.Locked));
        Assert.Contains(("HomeDomain/Library/SMS/sms.db", 3L), x.Files());
        Assert.Equal("sms", x.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal(new ExtractionFiles.FileTimes(ExtractionFiles.TimeSource.Backup, Modified: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            Created: DateTimeOffset.FromUnixTimeSeconds(1_600_000_000), Changed: DateTimeOffset.FromUnixTimeSeconds(1_700_000_200)),
            x.Times("HomeDomain/Library/SMS/sms.db")); // taken while the decrypted Manifest.db is listed: it is deleted after
        Assert.Null(x.Times("HomeDomain/nokey.db"));
        Assert.Equal(["HomeDomain/nokey.db"], x.ContentManifest().Unreadable); // no key recorded: listed as unreadable, never as ciphertext
        Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), "AleappReader", "backup")) &&
                     Directory.EnumerateFiles(Path.Combine(Path.GetTempPath(), "AleappReader", "backup")).Any()); // the decrypted Manifest.db is gone
    }

    [Fact]
    public void An_unencrypted_backup_gives_the_times_of_its_manifest()
    {
        var backup = Path.Combine(_c.Root, "plain-backup");
        var id = "3d0d7e5fb2ce288813306e4d4636395e047a3d28";
        Directory.CreateDirectory(Path.Combine(backup, id[..2]));
        File.WriteAllText(Path.Combine(backup, id[..2], id), "sms");
        File.WriteAllText(Path.Combine(backup, id[..2], id[..2] + "ff"), "x");
        var mbFile = Plist(new Dictionary<string, object>
        {
            ["$top"] = new Dictionary<string, object> { ["root"] = new Bplist.Uid(1) },
            ["$objects"] = new object[] { "$null", new Dictionary<string, object> { ["Size"] = 3L, ["LastModified"] = 1_700_000_000L, ["Birth"] = 1_600_000_000L } },
        });
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(backup, "Manifest.db")};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE Files(fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB);" +
                              "INSERT INTO Files VALUES($id,'HomeDomain','Library/SMS/sms.db',1,$f),($id2,'HomeDomain','none.db',1,NULL);";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$id2", id[..2] + "ff");
            cmd.Parameters.AddWithValue("$f", mbFile);
            cmd.ExecuteNonQuery();
        }
        using var x = ExtractionFiles.Open(backup)!;
        Assert.Equal("iTunes backup", x.Kind);
        Assert.Equal(new ExtractionFiles.FileTimes(ExtractionFiles.TimeSource.Backup, Modified: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            Created: DateTimeOffset.FromUnixTimeSeconds(1_600_000_000)), x.Times("HomeDomain/Library/SMS/sms.db"));
        Assert.Null(x.Times("HomeDomain/none.db"));
    }

    const string Snap = "iPhoneDump/Backup Service/abcdefabcdefabcdefabcdefabcdefabcdefabcd/Snapshot/";
    const string SmsId = "3d0d7e5fb2ce288813306e4d4636395e047a3d28";

    [Fact]
    public void A_ufed_zip_is_browsed_by_domain_from_the_zip_itself()
    {
        var rec = Plist(new Dictionary<string, object>
        {
            ["$top"] = new Dictionary<string, object> { ["root"] = new Bplist.Uid(1) },
            ["$objects"] = new object[] { "$null", new Dictionary<string, object> { ["Size"] = 3L, ["LastModified"] = 1_700_000_000L, ["Birth"] = 1_600_000_000L } },
        });
        var zip = ZipOf(Path.Combine(_c.Root, "ufed.zip"),
            (Snap + "Manifest.plist", Plist(new Dictionary<string, object> { ["IsEncrypted"] = false })),
            (Snap + "Manifest.db", ManifestDb(("HomeDomain", "Library/SMS/sms.db", SmsId, rec))),
            (Snap + "3d/" + SmsId, "sms"u8.ToArray()), (Snap + "3d/3dff", "orphan"u8.ToArray()),
            ("iPhoneDump/AFC Service/DCIM/a.jpg", "jpeg"u8.ToArray()));
        using var x = ExtractionFiles.Open(zip)!;
        Assert.Equal(("UFED advanced logical zip", false), (x.Kind, x.Locked));
        var files = x.Files().ToList();
        Assert.Contains(("HomeDomain/Library/SMS/sms.db", 3L), files);
        Assert.DoesNotContain(files, f => f.Path == Snap + "3d/" + SmsId); // listed by its domain path, not by its hash
        Assert.Contains(files, f => f.Path == Snap + "3d/3dff"); // a file Manifest.db does not list stays as stored
        Assert.Contains("private/var/mobile/Media/DCIM/a.jpg", x.Media); // AFC Service/X at the path iLEAPP reports it by
        Assert.Equal("sms", x.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal(new ExtractionFiles.FileTimes(ExtractionFiles.TimeSource.Backup, Modified: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            Created: DateTimeOffset.FromUnixTimeSeconds(1_600_000_000)), x.Times("HomeDomain/Library/SMS/sms.db"));
    }

    [Fact]
    public void A_ufade_zip_lists_the_afc_media_at_its_device_path_and_keeps_a_name_stored_twice()
    {
        // from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS)
        var zip = ZipOf(Path.Combine(_c.Root, "twice.zip"),
            (Snap + "Manifest.plist", Plist(new Dictionary<string, object> { ["IsEncrypted"] = false })),
            (Snap + "Manifest.db", ManifestDb()),
            ("iPhoneDump/AFC Service/Books/dup.epub", "first"u8.ToArray()), ("iPhoneDump/AFC Service/Books/dup.epub", "second"u8.ToArray()),
            ("iPhoneDump/Lockdown Service/device_values.plist", "values"u8.ToArray()));
        using var x = ExtractionFiles.Open(zip)!;
        Assert.Equal("UFED advanced logical zip", x.Kind);
        string? Text(string p) => x.Read(p, s => new StreamReader(s).ReadToEnd());
        Assert.Equal("first", Text("private/var/mobile/Media/Books/dup.epub"));
        Assert.Equal("second", Text("private/var/mobile/Media/Books/dup~2.epub")); // before: the second copy was dropped
        Assert.Equal("values", Text("iPhoneDump/Lockdown Service/device_values.plist"));
    }

    [Fact]
    public void An_encrypted_ufed_zip_opens_with_the_ufd_password_and_locked_without_it()
    {
        byte[] Rnd(int n) => RandomNumberGenerator.GetBytes(n);
        var (classKey, manifestKey, fileKey) = (Rnd(32), Rnd(32), Rnd(32));
        var keybag = Keybag("12345", classKey);
        byte[] Classed(byte[] key) => [3, 0, 0, 0, .. Wrap(classKey, key)];
        var rec = Plist(new Dictionary<string, object>
        {
            ["$top"] = new Dictionary<string, object> { ["root"] = new Bplist.Uid(1) },
            ["$objects"] = new object[] { "$null", new Dictionary<string, object> { ["Size"] = 3L, ["EncryptionKey"] = new Bplist.Uid(2), ["LastModified"] = 1_700_000_000L },
                                          new Dictionary<string, object> { ["NS.data"] = Classed(fileKey) } },
        });
        (string, byte[])[] members =
        [
            (Snap + "Manifest.plist", Plist(new Dictionary<string, object> { ["IsEncrypted"] = true, ["BackupKeyBag"] = keybag, ["ManifestKey"] = Classed(manifestKey) })),
            (Snap + "Manifest.db", Enc(manifestKey, ManifestDb(("HomeDomain", "Library/SMS/sms.db", SmsId, rec)))),
            (Snap + "3d/" + SmsId, Enc(fileKey, "sms"u8.ToArray())),
        ];
        var dir = Directory.CreateDirectory(Path.Combine(_c.Root, "withufd")).FullName;
        var zip = ZipOf(Path.Combine(dir, "Apple_x.zip"), members);
        File.WriteAllText(Path.Combine(dir, "Apple_x.ufd"), "[General]\nBackupPassword=12345\n[Dumps]\nFileDump=Apple_x.zip\n");
        using (var x = ExtractionFiles.Open(zip)!)
        {
            Assert.Equal(("encrypted UFED advanced logical zip", false), (x.Kind, x.Locked));
            Assert.Equal("sms", x.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), x.Times("HomeDomain/Library/SMS/sms.db")!.Modified);
        }
        Assert.Throws<CryptographicException>(() => ExtractionFiles.Open(zip, "wrong"));
        var bare = ZipOf(Path.Combine(Directory.CreateDirectory(Path.Combine(_c.Root, "noufd")).FullName, "Apple_x.zip"), members);
        using (var locked = ExtractionFiles.Open(bare)!)
        {
            Assert.True(locked.Locked);
            Assert.Contains(locked.Files(), f => f.Path == Snap + "3d/" + SmsId); // shown as stored, encrypted
        }
        using var unlocked = ExtractionFiles.Open(bare, "12345")!;
        Assert.Equal("sms", unlocked.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
    }

    static byte[] Keybag(string pw, byte[] classKey)
    {
        var (dpsl, salt) = (RandomNumberGenerator.GetBytes(20), RandomNumberGenerator.GetBytes(20));
        var kek = Rfc2898DeriveBytes.Pbkdf2(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pw), dpsl, 10, HashAlgorithmName.SHA256, 32),
                                            salt, 1, HashAlgorithmName.SHA1, 32);
        return Tlv(("VERS", Be(4)), ("TYPE", Be(1)), ("UUID", RandomNumberGenerator.GetBytes(16)), ("WRAP", Be(0)), ("SALT", salt), ("ITER", Be(1)),
                   ("DPWT", Be(1)), ("DPIC", Be(10)), ("DPSL", dpsl),
                   ("UUID", RandomNumberGenerator.GetBytes(16)), ("CLAS", Be(3)), ("WRAP", Be(2)), ("KTYP", Be(0)), ("WPKY", Wrap(kek, classKey)));
    }

    byte[] ManifestDb(params (string Domain, string Path, string Id, byte[] Rec)[] rows)
    {
        var db = Path.Combine(_c.Root, Guid.NewGuid().ToString("N") + ".db");
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE Files(fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER, file BLOB);";
            cmd.ExecuteNonQuery();
            foreach (var r in rows)
            {
                cmd.CommandText = "INSERT INTO Files VALUES($id,$d,$p,1,$f)";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$id", r.Id);
                cmd.Parameters.AddWithValue("$d", r.Domain);
                cmd.Parameters.AddWithValue("$p", r.Path);
                cmd.Parameters.AddWithValue("$f", r.Rec);
                cmd.ExecuteNonQuery();
            }
        }
        return File.ReadAllBytes(db);
    }

    static string ZipOf(string path, params (string Name, byte[] Data)[] members)
    {
        using var z = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (n, data) in members)
        {
            using var s = z.CreateEntry(n).Open();
            s.Write(data);
        }
        return path;
    }

    static byte[] Be(int v) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); return b; }

    static byte[] Tlv(params (string Tag, byte[] V)[] items) => [.. items.SelectMany(t => (byte[])[.. Encoding.ASCII.GetBytes(t.Tag), .. Be(t.V.Length), .. t.V])];

    static byte[] Enc(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], PaddingMode.PKCS7);
    }

    /// <summary>RFC 3394 wrap, the other direction of the reader's unwrap.</summary>
    static byte[] Wrap(byte[] kek, byte[] key)
    {
        int n = key.Length / 8;
        var a = 0xA6A6A6A6A6A6A6A6UL;
        var r = Enumerable.Range(0, n).Select(i => BinaryPrimitives.ReadUInt64BigEndian(key.AsSpan(8 * i))).ToArray();
        using var aes = Aes.Create();
        aes.Key = kek;
        var block = new byte[16];
        for (int j = 0; j < 6; j++)
            for (int i = 0; i < n; i++)
            {
                BinaryPrimitives.WriteUInt64BigEndian(block, a);
                BinaryPrimitives.WriteUInt64BigEndian(block.AsSpan(8), r[i]);
                var e = aes.EncryptEcb(block, PaddingMode.None);
                a = BinaryPrimitives.ReadUInt64BigEndian(e) ^ (ulong)(n * j + i + 1);
                r[i] = BinaryPrimitives.ReadUInt64BigEndian(e.AsSpan(8));
            }
        var outp = new byte[8 * (n + 1)];
        BinaryPrimitives.WriteUInt64BigEndian(outp, a);
        for (int i = 0; i < n; i++) BinaryPrimitives.WriteUInt64BigEndian(outp.AsSpan(8 * (i + 1)), r[i]);
        return outp;
    }

    /// <summary>A minimal bplist00 writer: dictionaries, arrays, data, ASCII strings, 8-byte ints, booleans, UIDs.</summary>
    static byte[] Plist(object root)
    {
        var objs = new List<byte[]>();
        static byte[] Len(int marker, int n) => n < 15 ? [(byte)(marker | n)] : [(byte)(marker | 0xF), 0x12, .. Be(n)];
        static byte[] Refs(List<int> r) => [.. r.SelectMany(x => new[] { (byte)(x >> 8), (byte)x })];
        int Add(object o)
        {
            var i = objs.Count;
            objs.Add([]);
            objs[i] = o switch
            {
                bool b => [(byte)(b ? 0x09 : 0x08)],
                long l => [0x13, .. BitConverter.GetBytes(l).Reverse()],
                string s => [.. Len(0x50, s.Length), .. Encoding.ASCII.GetBytes(s)],
                byte[] d => [.. Len(0x40, d.Length), .. d],
                Bplist.Uid u => [0x80, (byte)u.Value],
                object[] a => [.. Len(0xA0, a.Length), .. Refs(a.Select(Add).ToList())],
                Dictionary<string, object> d => [.. Len(0xD0, d.Count), .. Refs(d.Keys.Select(k => Add(k)).ToList()), .. Refs(d.Values.Select(Add).ToList())],
                _ => throw new ArgumentException(o.GetType().Name),
            };
            return i;
        }
        Add(root);
        var ms = new MemoryStream();
        ms.Write("bplist00"u8);
        var offsets = objs.Select(o => { var at = ms.Position; ms.Write(o); return (int)at; }).ToList();
        var table = ms.Position;
        foreach (var off in offsets) ms.Write(Be(off));
        var trailer = new byte[32];
        (trailer[6], trailer[7]) = (4, 2);
        BinaryPrimitives.WriteInt64BigEndian(trailer.AsSpan(8), objs.Count);
        BinaryPrimitives.WriteInt64BigEndian(trailer.AsSpan(24), table);
        ms.Write(trailer);
        return ms.ToArray();
    }
}
