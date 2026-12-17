using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class LexisCaseTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lexiscase_" + Guid.NewGuid().ToString("N"));
    readonly string _dev;

    public LexisCaseTests()
    {
        _dev = Path.Combine(_dir, "devA");
        Directory.CreateDirectory(_dev);
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir)) File.SetAttributes(f, FileAttributes.Normal);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Two_LEXIS_on_one_case_file_never_save_over_each_other()
    {
        var file = Path.Combine(_dir, "shared" + LexisCase.Extension);
        var first = new LexisCase("Case", "1", [new LexisDevice(_dev, "A", LexisCase.Palette[0])]).Save(file);
        Assert.Equal(first, LexisCase.ModifiedOf(file));
        // both opened it at "first"; one saves a change, then the other tries to save its own
        var second = new LexisCase("Case", "1", [new LexisDevice(_dev, "A2", LexisCase.Palette[0])]).Save(file, expectedModified: first);
        Assert.True(second > first);
        Assert.Throws<ChangedElsewhereException>(() =>
            new LexisCase("Case", "1", [new LexisDevice(_dev, "A3", LexisCase.Palette[1])]).Save(file, expectedModified: first));
        Assert.Equal("A2", Assert.Single(LexisCase.Load(file).Devices).Label);   // the other's change kept
        new LexisCase("Case", "1", [new LexisDevice(_dev, "A3", LexisCase.Palette[1])]).Save(file, expectedModified: second); // read again: saved
        Assert.Equal("A3", Assert.Single(LexisCase.Load(file).Devices).Label);
    }

    string WriteV1(string name)
    {
        var file = Path.Combine(_dir, name + LexisCase.Extension);
        File.WriteAllText(file, """
            {"lexis": "investigation case", "format_version": 1, "name": "Caso", "number": "7",
             "devices": [{"path": "devA", "label": "A", "color": "#FF0000"}]}
            """);
        return file;
    }

    static SqliteConnection Db(string file)
    {
        var con = new SqliteConnection($"Data Source={file};Pooling=False");
        con.Open();
        return con;
    }

    static object? Scalar(string file, string sql)
    {
        using var con = Db(file);
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    [Fact]
    public void FormatOf_tells_json_from_sqlite_and_rejects_anything_else()
    {
        Assert.Equal(1, LexisCase.FormatOf(WriteV1("a")));
        var bom = Path.Combine(_dir, "bom.lexiscase");
        File.WriteAllText(bom, "\n {}", System.Text.Encoding.UTF8); // UTF-8 con BOM, poi spazi
        Assert.Equal(1, LexisCase.FormatOf(bom));
        var v2 = Path.Combine(_dir, "b.lexiscase");
        new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000")]).Save(v2);
        Assert.Equal(2, LexisCase.FormatOf(v2));
        var other = Path.Combine(_dir, "c.lexiscase");
        File.WriteAllText(other, "hello, this is not a case");
        Assert.Throws<InvalidDataException>(() => LexisCase.FormatOf(other));
        File.WriteAllText(other, "");
        Assert.Throws<InvalidDataException>(() => LexisCase.FormatOf(other)); // file vuoto: "format 1 or 2"
    }

    [Fact]
    public void A_case_held_open_by_a_pooled_sqlite_connection_still_opens_and_saves()
    {
        var file = Path.Combine(_dir, "m.lexiscase");
        var c = new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000")]);
        c.Save(file);
        try
        {
            using (var con = new SqliteConnection($"Data Source={file}")) // pooling di default: l'handle resta aperto dopo il Dispose
            {
                con.Open();
                using var cmd = con.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM devices";
                cmd.ExecuteScalar();
            }
            Assert.Equal(2, LexisCase.FormatOf(file));
            Assert.Equal("Caso", LexisCase.Load(file).Name);
            (c with { Name = "Caso 2" }).Save(file);
            Assert.Equal("Caso 2", LexisCase.Load(file).Name);
        }
        finally { SqliteConnection.ClearAllPools(); }
    }

    [Fact]
    public void Save_writes_format_2_with_relative_paths_and_Load_reads_it_back()
    {
        var file = Path.Combine(_dir, "d.lexiscase");
        var elsewhere = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "elsewhere_report"));
        new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000"), new LexisDevice(elsewhere, "B", "#00FF00")]).Save(file);
        Assert.Equal("devA", Scalar(file, "SELECT path FROM devices WHERE ord = 0"));      // sotto la cartella del caso: relativo
        Assert.Equal(elsewhere, Scalar(file, "SELECT path FROM devices WHERE ord = 1"));   // altrove: assoluto
        var c = LexisCase.Load(file);
        Assert.Equal(("Caso", "7"), (c.Name, c.Number));
        Assert.Equal(new[] { (_dev, "A", "#FF0000"), (elsewhere, "B", "#00FF00") }, c.Devices.Select(d => (d.Path, d.Label, d.Color)));
    }

    [Fact]
    public void A_format_1_case_converts_to_format_2_and_keeps_a_byte_identical_v1_copy()
    {
        var file = WriteV1("e");
        var before = File.ReadAllBytes(file);
        var v1 = LexisCase.Load(file);
        Assert.Equal(_dev, v1.Devices[0].Path);
        v1.Save(file);
        Assert.Equal(2, LexisCase.FormatOf(file));
        Assert.Equal(before, File.ReadAllBytes(file + ".v1.json"));
        var v2 = LexisCase.Load(file);
        Assert.Equal((v1.Name, v1.Number), (v2.Name, v2.Number));
        Assert.Equal(v1.Devices.Select(d => (d.Path, d.Label, d.Color)), v2.Devices.Select(d => (d.Path, d.Label, d.Color)));
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public void An_existing_v1_copy_is_never_overwritten()
    {
        var file = WriteV1("f");
        File.WriteAllText(file + ".v1.json", "older copy");
        LexisCase.Load(file).Save(file);
        Assert.Equal(2, LexisCase.FormatOf(file));
        Assert.Equal("older copy", File.ReadAllText(file + ".v1.json"));
    }

    [Fact]
    public void Saving_a_format_2_case_updates_it_in_place_keeping_created_and_other_tables()
    {
        var file = Path.Combine(_dir, "g.lexiscase");
        var c = new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000")]);
        c.Save(file);
        using (var con = Db(file)) con.Exec("UPDATE lexis_case SET created = 123; CREATE TABLE coe_x(v TEXT); INSERT INTO coe_x VALUES('kept');");
        (c with { Name = "Caso 2", Devices = [] }).Save(file);
        Assert.Equal(123L, Scalar(file, "SELECT created FROM lexis_case"));
        Assert.Equal(1L, Scalar(file, "SELECT count(*) FROM lexis_case"));
        Assert.Equal("kept", Scalar(file, "SELECT v FROM coe_x"));
        var back = LexisCase.Load(file);
        Assert.Equal("Caso 2", back.Name);
        Assert.Empty(back.Devices);
        Assert.False(File.Exists(file + ".v1.json"));
    }

    [Fact]
    public void Replacing_a_file_writes_a_new_case_without_its_tables_or_creation_time()
    {
        var file = Path.Combine(_dir, "l.lexiscase");
        new LexisCase("Vecchio", "1", [new LexisDevice(_dev, "A", "#FF0000")]).Save(file);
        using (var con = Db(file)) con.Exec("UPDATE lexis_case SET created = 123; CREATE TABLE coe_x(v TEXT);");
        new LexisCase("Nuovo", "2", []).Save(file, replace: true);
        Assert.NotEqual(123L, Scalar(file, "SELECT created FROM lexis_case"));
        Assert.Equal(0L, Scalar(file, "SELECT count(*) FROM sqlite_master WHERE name = 'coe_x'"));
        var back = LexisCase.Load(file);
        Assert.Equal(("Nuovo", "2"), (back.Name, back.Number));
        Assert.Empty(back.Devices);
        Assert.False(File.Exists(file + ".v1.json"));
        Assert.False(File.Exists(file + ".tmp"));
    }

    /// <summary>A save cut between BEGIN and COMMIT: the file and its -journal as they are on disk at that moment.</summary>
    (string File, string Journal) Interrupted(string name)
    {
        var src = Path.Combine(_dir, "src_" + name + LexisCase.Extension);
        new LexisCase("Prima", "1", [new LexisDevice(_dev, "A", "#FF0000")]).Save(src);
        var file = Path.Combine(_dir, name + LexisCase.Extension);
        static void Copy(string from, string to)
        {
            using var a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var b = File.Create(to);
            a.CopyTo(b);
        }
        using (var con = Db(src))
        {
            con.Exec("PRAGMA synchronous = OFF");   // the journal header is written at once, as after the sync of a commit cut short
            using var tx = con.BeginTransaction();
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE lexis_case SET name = 'Dopo'";
            cmd.ExecuteNonQuery();
            Assert.True(File.Exists(src + "-journal"));
            Copy(src, file);
            Copy(src + "-journal", file + "-journal");
        }
        using (var ro = new SqliteConnection($"Data Source={file};Mode=ReadOnly;Pooling=False"))
        {
            ro.Open();
            using var cmd = ro.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM sqlite_master";
            Assert.Throws<SqliteException>(() => cmd.ExecuteScalar());   // hot: read-only, SQLite refuses the file (what LoadV2 met)
        }
        return (file, file + "-journal");
    }

    [Fact]
    public void A_case_left_with_a_hot_journal_is_rolled_back_and_opens()
    {
        var (file, journal) = Interrupted("hot");
        Assert.Equal(("Prima", 1), LexisCase.Load(file) is var c ? (c.Name, c.Devices.Count) : default);
        Assert.False(File.Exists(journal));                                          // rolled back by the read-write open
    }

    [Fact]
    public void Replacing_a_file_drops_its_old_journal_with_it()
    {
        var (file, journal) = Interrupted("old");
        new LexisCase("Nuovo", "2", []).Save(file, replace: true);
        Assert.False(File.Exists(journal));                                          // its pages would roll back onto the new case
        Assert.Equal("Nuovo", LexisCase.Load(file).Name);
    }

    [Fact]
    public void A_locked_case_says_so_instead_of_not_a_case()
    {
        var file = Path.Combine(_dir, "locked" + LexisCase.Extension);
        new LexisCase("C", "1", []).Save(file);
        using var con = Db(file);
        con.Exec("BEGIN EXCLUSIVE; UPDATE lexis_case SET name = 'x';");               // another program in the middle of a write
        var e = Assert.Throws<IOException>(() => LexisCase.Load(file));                // within DefaultTimeout (2 s), not 30
        Assert.IsType<SqliteException>(e.InnerException);
    }

    [Fact]
    public void Duplicate_labels_are_refused_and_the_file_stays_as_it_was()
    {
        var file = Path.Combine(_dir, "h.lexiscase");
        var c = new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000")]);
        c.Save(file);
        var before = File.ReadAllBytes(file);
        var ex = Assert.Throws<InvalidDataException>(() =>
            (c with { Devices = [c.Devices[0], new LexisDevice(_dir, "a", "#00FF00")] }).Save(file));
        Assert.Contains("same label", ex.Message);
        Assert.Equal(before, File.ReadAllBytes(file));
        // un formato 2 scritto a mano con etichette doppie (stessa lettera, maiuscola e minuscola) non si carica
        var hand = Path.Combine(_dir, "i.lexiscase");
        using (var con = Db(hand))
            con.Exec("""
                CREATE TABLE lexis_case(format_version INTEGER, name TEXT, number TEXT, created INTEGER, modified INTEGER);
                INSERT INTO lexis_case VALUES(2, 'X', '1', 0, 0);
                CREATE TABLE devices(ord INTEGER PRIMARY KEY, path TEXT, label TEXT, color TEXT);
                INSERT INTO devices VALUES(0, 'a', 'A', '#000000'), (1, 'b', 'a', '#000001');
                """);
        Assert.Contains("same label", Assert.Throws<InvalidDataException>(() => LexisCase.Load(hand)).Message);
    }

    [Fact]
    public void A_foreign_sqlite_file_is_not_a_case()
    {
        var file = Path.Combine(_dir, "j.lexiscase");
        using (var con = Db(file)) con.Exec("CREATE TABLE t(x)");
        Assert.Equal(2, LexisCase.FormatOf(file));
        Assert.Throws<InvalidDataException>(() => LexisCase.Load(file));
        var before = File.ReadAllBytes(file);
        Assert.Throws<InvalidDataException>(() => new LexisCase("Caso", "7", []).Save(file)); // niente tabelle aggiunte
        Assert.Equal(before, File.ReadAllBytes(file));
        // un formato 2 scritto a mano con NULL in devices non si carica
        var nulls = Path.Combine(_dir, "n.lexiscase");
        using (var con = Db(nulls))
            con.Exec("""
                CREATE TABLE lexis_case(format_version INTEGER, name TEXT, number TEXT, created INTEGER, modified INTEGER);
                INSERT INTO lexis_case VALUES(2, 'X', '1', 0, 0);
                CREATE TABLE devices(ord INTEGER PRIMARY KEY, path TEXT, label TEXT, color TEXT);
                INSERT INTO devices VALUES(0, NULL, 'A', '#000000');
                """);
        Assert.Throws<InvalidDataException>(() => LexisCase.Load(nulls));
    }

    [Fact]
    public void A_view_or_a_trigger_in_place_of_the_tables_is_not_a_case_and_is_never_written()
    {
        string Hand(string name, string sql)
        {
            var f = Path.Combine(_dir, name + LexisCase.Extension);
            using (var con = Db(f)) con.Exec(sql);
            return f;
        }
        const string Case = "CREATE TABLE lexis_case(format_version INTEGER, name TEXT, number TEXT, created INTEGER, modified INTEGER); INSERT INTO lexis_case VALUES(2, 'X', '1', 0, 0);";
        const string Devices = "CREATE TABLE devices(ord INTEGER PRIMARY KEY, path TEXT, label TEXT, color TEXT);";
        var view = Hand("v1", "CREATE VIEW lexis_case AS SELECT 2 AS format_version, 'X' AS name, '1' AS number; " + Devices);
        var devView = Hand("v2", Case + " CREATE VIEW devices AS SELECT 0 AS ord, 'a' AS path, 'A' AS label, '#000000' AS color;");
        var trigger = Hand("v3", Case + Devices + " CREATE TABLE log(x); CREATE TRIGGER t AFTER UPDATE ON lexis_case BEGIN INSERT INTO log VALUES(1); END;");
        foreach (var f in new[] { view, devView, trigger })
        {
            Assert.Throws<InvalidDataException>(() => LexisCase.Load(f));
            var before = File.ReadAllBytes(f);
            Assert.Throws<InvalidDataException>(() => new LexisCase("Caso", "7", []).Save(f));
            Assert.Equal(before, File.ReadAllBytes(f));
        }
    }

    [Fact]
    public void A_read_only_case_opens_and_refuses_to_save()
    {
        var file = Path.Combine(_dir, "k.lexiscase");
        var c = new LexisCase("Caso", "7", [new LexisDevice(_dev, "A", "#FF0000")]);
        c.Save(file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        Assert.Equal("Caso", LexisCase.Load(file).Name);
        Assert.Throws<IOException>(() => (c with { Name = "Other" }).Save(file));
        File.SetAttributes(file, FileAttributes.Normal);
        Assert.Equal("Caso", LexisCase.Load(file).Name);
        // formato 1 in sola lettura: File.Move fallisce, il .tmp non resta e il file è com'era
        var v1 = WriteV1("o");
        var bytes = File.ReadAllBytes(v1);
        File.SetAttributes(v1, FileAttributes.ReadOnly);
        Assert.Throws<UnauthorizedAccessException>(() => LexisCase.Load(v1).Save(v1));
        Assert.False(File.Exists(v1 + ".tmp"));
        Assert.Equal(bytes, File.ReadAllBytes(v1));
    }

    [Fact]
    public void StorePath_is_the_file_when_its_folder_is_writable()
    {
        var file = Path.Combine(_dir, "g.lexiscase");
        Assert.Equal(Path.GetFullPath(file), LexisCase.StorePath(file));
    }

    [Fact]
    public void StorePath_falls_back_under_localappdata_when_the_folder_is_not_writable()
    {
        var file = Path.Combine(_dir, "missing-subdir", "h.lexiscase"); // cartella inesistente: la sonda fallisce
        var p = LexisCase.StorePath(file);
        Assert.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AleappReader", "case"), p);
        Assert.EndsWith(".db", p);
        Assert.Equal(p, LexisCase.StorePath(file.ToUpperInvariant())); // la chiave non dipende dalle maiuscole
    }
}
