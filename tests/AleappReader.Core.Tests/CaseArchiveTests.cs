using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>Task 51: processing names the report (exhibit or device, made safe, "(2)" when taken), LEAPP writes it in a
/// folder of that name, and with "Create an archive" LEXIS packs it as name.zip with SHA256SUMS, checks it, removes the
/// folder, and the archive opens as a checked case.</summary>
public sealed class CaseArchiveTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "lexis_archive_" + Guid.NewGuid().ToString("N"));

    public CaseArchiveTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void The_name_is_the_first_given_made_safe_and_free_in_the_output_folder()
    {
        Assert.Equal("Exhibit 4_B_ x", ExtractionRunner.ReportName(_root, null, "  ", " Exhibit 4/B' x. "));
        Assert.Equal("Phone", ExtractionRunner.ReportName(_root, "", "Phone", "other"));
        Directory.CreateDirectory(Path.Combine(_root, "Phone"));
        File.WriteAllText(Path.Combine(_root, "Phone (2).zip"), "");
        Assert.Equal("Phone (3)", ExtractionRunner.ReportName(_root, "Phone"));
        Assert.StartsWith("LEXIS_", ExtractionRunner.ReportName(_root, null, ""));
    }

    [Fact]
    public void LEAPP_is_told_the_folder_name() =>
        Assert.Equal(["-t", "zip", "-i", @"C:\in.zip", "-o", @"C:\out", "--custom_output_folder", "Phone (2)"],
            ExtractionRunner.LeappArgs(new("zip", @"C:\in.zip", @"C:\out", null, null, null, FolderName: "Phone (2)")));

    [Fact]
    public void A_run_takes_the_manifest_of_its_own_report_folder_not_one_another_LEXIS_wrote_beside_it()
    {
        var started = DateTime.UtcNow;
        var mine = Directory.CreateDirectory(Path.Combine(_root, "Phone")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_root, "Tablet")).FullName;
        File.WriteAllText(Path.Combine(mine, "_lava_data.lava"), "{}");
        File.WriteAllText(Path.Combine(other, "_lava_data.lava"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(other, "_lava_data.lava"), started.AddSeconds(30)); // written later, by the other run
        Assert.Equal(Path.Combine(mine, "_lava_data.lava"), ExtractionRunner.FindManifest(_root, "Phone", started));
        Assert.Null(ExtractionRunner.FindManifest(_root, "Missing", started));
    }

    [Fact]
    public void The_archive_is_checked_the_folder_removed_and_it_opens_as_a_checked_case()
    {
        var rep = Path.Combine(_root, "Phone");
        Directory.CreateDirectory(Path.Combine(rep, "_HTML"));
        File.WriteAllText(Path.Combine(rep, "_HTML", "index.html"), "<html/>");
        File.WriteAllText(Path.Combine(rep, "_lava_data.lava"), """
        { "lava_schema_version": 2, "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/t.zip", "param_type": "zip", "param_profile": null, "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db", "modules": [{"module_name": "m", "module_status": "Complete"}],
          "artifacts": { "Logs": [
            { "artifact_key": "a", "name": "A", "tablename": "a", "module": "m",
              "column_map": {"v": "V"}, "record_count": 1, "object_columns": [] }] } }
        """);
        using (var con = new SqliteConnection($"Data Source={Path.Combine(rep, "_lava_artifacts.db")};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE a (v TEXT); INSERT INTO a VALUES ('x');";
            cmd.ExecuteNonQuery();
        }
        var zip = rep + ".zip";
        PortableCase.Archive(rep, zip, number: "RG 1/26");

        Assert.False(Directory.Exists(rep));
        var check = PortableCase.Check(zip);
        Assert.NotNull(check);
        Assert.True(check.Intact);
        Assert.Contains("Case/_HTML/index.html", check.Sums.Keys);
        using (var s = CaseSession.Open(zip))
        {
            Assert.True(s.Package?.Intact);
            Assert.Single(s.Manifest.Artifacts);
        }
        Assert.Throws<IOException>(() => PortableCase.Archive(rep, zip)); // never over an existing archive

        // it says how to reopen it, inside (listed in the sums, so still intact) and with a LEXIS case file beside it
        Assert.Contains(PortableCase.ArchiveReadmeName, check.Sums.Keys);
        using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
        using (var r = new StreamReader(z.GetEntry(PortableCase.ArchiveReadmeName)!.Open()))
            Assert.Contains("Phone.lexiscase", r.ReadToEnd());
        var caseFile = Path.ChangeExtension(zip, LexisCase.Extension);
        var lc = LexisCase.Load(caseFile);
        Assert.Equal(("Phone", "RG 1/26"), (lc.Name, lc.Number));
        Assert.Equal(Path.GetFullPath(zip), Assert.Single(lc.Devices).Path);
        // the two moved together: the case file still finds its archive (a relative path)
        var moved = Directory.CreateDirectory(Path.Combine(_root, "moved")).FullName;
        SqliteConnection.ClearAllPools();
        File.Move(zip, Path.Combine(moved, "Phone.zip"));
        File.Move(caseFile, Path.Combine(moved, "Phone.lexiscase"));
        Assert.Equal(Path.Combine(moved, "Phone.zip"), Assert.Single(LexisCase.Load(Path.Combine(moved, "Phone.lexiscase")).Devices).Path);
    }
}
