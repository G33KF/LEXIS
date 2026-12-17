using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AleappReader.Core.Tests;

/// <summary>Synthetic UFED/UFADE advanced logical zips, no device data. From Alessio Ferrara's fork
/// (github.com/Medvjed80/LEXIS).</summary>
public class UfedLogicalTests : IDisposable
{
    readonly SyntheticCase _c = new();
    const string Udid = "abcdefabcdefabcdefabcdefabcdefabcdefabcd";
    static string Snap => $"iPhoneDump/Backup Service/{Udid}/Snapshot/";

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_c.Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        _c.Dispose();
    }

    [Fact]
    public async Task Detect_and_Stage_copy_only_the_snapshot_read_only_and_leave_other_zips_alone()
    {
        var plain = Zip("plain.zip", ("readme.txt", "hello"));
        Assert.Null(UfedLogical.Detect(plain));
        Assert.Null(UfedLogical.Choose(plain));
        Assert.Null(UfedLogical.Detect(Zip("ffs.zip", ("filesystem1/private/var/mobile/a.db", "sms"))));

        var ufed = Zip("stage.zip", (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db"), (Snap + "3d/file", "bytes"),
                       ("iPhoneDump/AFC Service/DCIM/a.jpg", "jpeg"));
        Assert.Equal((Snap, Udid), (UfedLogical.Detect(ufed)!.Prefix, UfedLogical.Detect(ufed)!.Udid));
        using (var x = ExtractionFiles.Open(ufed)!) Assert.Equal("zip", x.Kind); // a Snapshot it cannot list: the zip as stored
        var staged = await UfedLogical.Stage(ufed, _c.Root, null);
        Assert.False(File.Exists(Path.Combine(staged.Folder, "3d", "file"))); // the hashed files stay in the zip
        Assert.Equal([Path.GetFullPath(ufed), Snap], File.ReadAllLines(Path.Combine(staged.Folder, UfedLogical.ZipMarker)));
        Assert.False(File.Exists(Path.Combine(staged.Folder, "DCIM", "a.jpg")));
        Assert.True((File.GetAttributes(Path.Combine(staged.Folder, "Manifest.db")) & FileAttributes.ReadOnly) != 0);
        Assert.Equal(["Manifest.db", "Manifest.plist"], staged.Files.Select(f => f.Path).Order());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("db"u8.ToArray())), staged.Files.Single(f => f.Path == "Manifest.db").Sha256);
    }

    [Fact]
    public async Task Stage_refuses_a_path_out_of_the_folder_a_wrong_zip_hash_and_a_cancel()
    {
        var evil = Zip("evil.zip", (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db"), (Snap + "../../evil.txt", "nope"));
        await UfedLogical.Stage(evil, _c.Root, null); // only the Snapshot's root files are written
        Assert.False(File.Exists(Path.Combine(_c.Root, "evil.txt")));
        await Assert.ThrowsAsync<InvalidDataException>(() => UfedLogical.Stage(Zip("dots.zip", (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db"), (Snap + "..", "nope")), _c.Root, null));

        var bad = Zip("bad-hash.zip", (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db"));
        var ufd = Path.Combine(_c.Root, "bad-hash.ufd");
        File.WriteAllText(ufd, "[SHA256]\nbad-hash.zip=" + new string('a', 64) + "\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => UfedLogical.Stage(bad, _c.Root, UfdInfo.Parse(ufd)));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UfedLogical.Stage(bad, _c.Root, null, null, cts.Token));
    }

    [Fact]
    public void The_backup_password_comes_from_the_ufd_and_is_never_shown_or_put_on_the_command_line()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_c.Root, "withufd")).FullName;
        var zip = Zip(Path.Combine(dir, "Apple_test.zip"), (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db"));
        File.WriteAllText(Path.Combine(dir, "Apple_test.ufd"),
            "[General]\nExtractionType=AdvancedLogical\nVendor=Apple\nBackupPassword=12345\nFullName=Phone\n[Dumps]\nFileDump=Apple_test.zip\n");
        var choice = UfedLogical.Choose(zip)!;
        Assert.Equal(("ileapp", "itunes", "12345"), (choice.Tool, choice.InputType, choice.Password));
        Assert.Equal("12345", UfdInfo.ForExtraction(zip)!.BackupPassword);
        Assert.DoesNotContain(UfdInfo.ForExtraction(zip)!.Summary(), x => x.Value.Contains("12345") || x.Name.Contains("Password"));
        var args = ExtractionRunner.LeappArgs(new ExtractionOptions("itunes", zip, _c.Root, null, null, choice.Password));
        Assert.DoesNotContain("12345", string.Join("\n", args));

        var none = Directory.CreateDirectory(Path.Combine(_c.Root, "noufd")).FullName;
        Assert.Null(UfedLogical.Choose(Zip(Path.Combine(none, "x.zip"), (Snap + "Manifest.plist", "plist"), (Snap + "Manifest.db", "db")))!.Password);
    }

    [Fact]
    public void The_report_records_the_zip_not_the_staged_backup()
    {
        var manifest = Path.Combine(_c.Root, "_lava_data.lava");
        File.WriteAllText(manifest, """{"param_input":"C:/out/_lexis_itunes/staged","param_type":"itunes","artifacts":{}}""");
        var zip = Path.Combine(_c.Root, "Apple_test.zip");
        File.WriteAllBytes(zip, [9]);
        UfedLogical.RememberEvidence(manifest, zip);
        var node = JsonNode.Parse(File.ReadAllText(manifest))!;
        Assert.Equal(Path.GetFullPath(zip), (string)node["param_input"]!);
        Assert.Equal("itunes", (string)node["param_type"]!);
    }

    [Fact]
    public void Index_keys_and_unique_names()
    {
        Assert.Equal("private/var/mobile/Media/DCIM/a.jpg", UfedLogical.IndexKey("iPhoneDump/AFC Service/DCIM/a.jpg"));
        Assert.Equal("private/var/mobile/Media/a", UfedLogical.IndexKey("AFC Service/a"));
        Assert.Equal("iPhoneDump/XAFC Service/a", UfedLogical.IndexKey("iPhoneDump/XAFC Service/a"));
        Assert.Equal("iPhoneDump/Applications/x/AFC Service/a", UfedLogical.IndexKey("iPhoneDump/Applications/x/AFC Service/a"));
        Assert.Equal("a/b~3.txt", UfedLogical.Unique("a/b.txt", k => k is "a/b.txt" or "a/b~2.txt"));
        Assert.Equal("a.d/b~2", UfedLogical.Unique("a.d/b", k => k == "a.d/b"));
    }

    [Fact]
    public void The_ufd_summary_shows_the_udid_and_device_class_ufade_writes()
    {
        var path = Path.Combine(_c.Root, "sum.ufd");
        File.WriteAllText(path, "[General]\nGUID=" + Udid + "\nDevice=IPHONE\nIsEncrypted=True\nBackupPassword=12345\n");
        var sum = UfdInfo.Parse(path).Summary();
        Assert.Contains(sum, s => s.Name == "UDID" && s.Value == Udid);
        Assert.Contains(sum, s => s.Name == "Device class" && s.Value == "IPHONE");
        Assert.Contains(sum, s => s.Name == "Encrypted backup" && s.Value == "True");
        Assert.DoesNotContain(sum, s => s.Value == "12345");
    }

    [Fact]
    public void An_itunes_backup_folder_with_a_NULL_domain_or_path_still_opens_and_lists_every_file()
    {
        // from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS)
        var dir = Path.Combine(_c.Root, "itunes-null");
        var (a, b, c) = (new string('1', 40), new string('2', 40), new string('3', 40));
        foreach (var (id, text) in new[] { (a, "sms"), (b, "null-path"), (c, "null-domain") })
        {
            Directory.CreateDirectory(Path.Combine(dir, id[..2]));
            File.WriteAllText(Path.Combine(dir, id[..2], id), text);
        }
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(dir, "Manifest.db")};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE Files(fileID TEXT PRIMARY KEY, domain TEXT, relativePath TEXT, flags INTEGER);" +
                              "INSERT INTO Files VALUES($a,'HomeDomain','Library/SMS/sms.db',1);" +
                              "INSERT INTO Files VALUES($b,'MediaDomain',NULL,1);" +
                              "INSERT INTO Files VALUES($c,NULL,'Library/x.plist',1);" +
                              "INSERT INTO Files VALUES(NULL,'HomeDomain','Library/none',1);";
            cmd.Parameters.AddWithValue("$a", a);
            cmd.Parameters.AddWithValue("$b", b);
            cmd.Parameters.AddWithValue("$c", c);
            cmd.ExecuteNonQuery();
        }
        using var x = ExtractionFiles.Open(dir)!; // before: a NULL column threw and the backup did not open at all
        Assert.Equal(3, x.Files().Count);
        Assert.Equal("sms", x.Read("HomeDomain/Library/SMS/sms.db", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal("null-path", x.Read("MediaDomain", s => new StreamReader(s).ReadToEnd()));
        Assert.Equal("null-domain", x.Read("Library/x.plist", s => new StreamReader(s).ReadToEnd()));
    }

    string Zip(string name, params (string Name, string Text)[] files)
    {
        var path = Path.IsPathRooted(name) ? name : Path.Combine(_c.Root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (n, text) in files)
        {
            using var s = z.CreateEntry(n).Open();
            s.Write(Encoding.UTF8.GetBytes(text));
        }
        return path;
    }
}
