using System.Globalization;
using System.Text.Json;
using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class CoeSnapshotTests : IDisposable
{
    readonly CoeCase _c = new();
    CoeStore Store => new(Path.Combine(_c.Root, "_reader_coe.db"));
    public void Dispose() { SqliteConnection.ClearAllPools(); _c.Dispose(); }
    const long T0 = CoeCase.T0;
    static string S(long v) => v.ToString(CultureInfo.InvariantCulture);
    static CoeFocus Period(long from, long to) => new([new CoeAnchor(CoeAnchorKind.Period, [S(from), S(to)], "", "user")], 0, 0);

    [Fact]
    public void Saved_graph_reads_back_as_collected()
    {
        using var s = CaseSession.Open(_c.Report);
        var focus = Period(T0 - 3600, T0 + 3600);
        var g = CoeCollector.Collect([s], focus) with { Owners = [new HashSet<string> { "tel:1001", "a@b.c" }] };   // as a case COE has
        var (coe, _) = Store.CreateCoe("T", ["0"], focus, "UTC");
        Assert.Null(Store.Snapshot(coe, "k1"));
        Store.SaveSnapshot(coe, "k1", CoeStore.SourceOf([s]), g);
        var back = Assert.IsType<CoeSnapshot>(Store.Snapshot(coe, "k1"));
        Assert.Equal(JsonSerializer.Serialize(g, CoeStore.Json), JsonSerializer.Serialize(back.Graph, CoeStore.Json));
        Assert.Equal(CoeStore.SourceOf([s]), back.Source);
    }

    [Fact]
    public void A_new_key_adds_a_row_and_the_same_key_replaces_it()
    {
        using var s = CaseSession.Open(_c.Report);
        var a = CoeCollector.Collect([s], Period(T0 - 3600, T0 + 3600));
        var b = CoeCollector.Collect([s], Period(T0 - 60, T0 + 60));
        var (coe, _) = Store.CreateCoe("T", ["0"], a.Focus, "UTC");
        Store.SaveSnapshot(coe, "k1", "[]", a);
        Store.SaveSnapshot(coe, "k2", "[]", b);
        Assert.Equal(a.Events.Count, Store.Snapshot(coe, "k1")!.Graph.Events.Count);
        Assert.Equal(b.Events.Count, Store.Snapshot(coe, "k2")!.Graph.Events.Count);
        Store.SaveSnapshot(coe, "k1", "[]", b);
        Assert.Equal(b.Events.Count, Store.Snapshot(coe, "k1")!.Graph.Events.Count);
    }

    [Fact]
    public void Report_changed_only_when_a_file_changed()
    {
        string before;
        using (var s = CaseSession.Open(_c.Report)) before = CoeStore.SourceOf([s]);
        using (var s = CaseSession.Open(_c.Report)) Assert.Null(CoeStore.ReportChanged(before, CoeStore.SourceOf([s])));
        var db = Directory.GetFiles(_c.Report, "*.db").First();
        File.SetLastWriteTimeUtc(db, new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        using (var s = CaseSession.Open(_c.Report))
            Assert.Equal(new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc), CoeStore.ReportChanged(before, CoeStore.SourceOf([s])));
    }

    [Fact]
    public void Delete_removes_the_coe_its_versions_exclusions_and_snapshot_only()
    {
        var focus = Period(T0, T0 + 60);
        var (keep, _) = Store.CreateCoe("Keep", ["0"], focus, "UTC");
        var (gone, v1) = Store.CreateCoe("Gone", ["0"], focus, "UTC");
        var v2 = Store.AddVersion(gone, v1, "ai", "Review", focus, "{}", "UTC", [new CoeExclusion(0, "get_chat", 1, "x")], aiResultId: 7, aiDb: "C:/x/_reader_ai.db");
        using (var s = CaseSession.Open(_c.Report)) Store.SaveSnapshot(gone, "k", "[]", CoeCollector.Collect([s], focus));
        Assert.Equal(["C:/x/_reader_ai.db"], Store.Delete(gone));
        Assert.Equal(keep, Assert.Single(Store.List()).Id);
        Assert.Empty(Store.Versions(gone));
        Assert.Empty(Store.Exclusions(v2));
        Assert.Null(Store.Snapshot(gone, "k"));
    }

    [Fact]
    public void DeleteResults_takes_the_scope_and_leaves_sends_and_others()
    {
        var ai = new AiStore(Path.Combine(_c.Root, "_reader_ai.db"));
        var p = new AiProvider("LM Studio", AiKind.OpenAi, "http://localhost:1234/v1");
        var send = ai.LogSend(p, "m", "COE review", "x");
        ai.Save(p, "m", "COE review", "p", "coe:2/v1", "a", [], [], send);
        ai.Save(p, "m", "COE question", "p", "coe:2/v3", "b", [], [], send);
        ai.Save(p, "m", "COE review", "p", "coe:21/v1", "c", [], [], send);
        ai.Save(p, "m", "COE review", "p", "coe:case:2/v1", "d", [], [], send);
        Assert.Equal(2, ai.DeleteResults("coe:2/"));
        Assert.Equal(["coe:21/v1", "coe:case:2/v1"], ai.Results().Select(r => r.Scope).Order());
        Assert.Single(ai.Sends());
    }

    [Fact]
    public void A_damaged_snapshot_reads_as_a_damaged_file()
    {
        var (coe, _) = Store.CreateCoe("T", ["0"], Period(T0, T0 + 60), "UTC");
        Store.SaveSnapshot(coe, "k", "[]", new CoeGraph(Period(T0, T0 + 60), [0], [], [], [], [], [], false));
        using (var con = new SqliteConnection($"Data Source={Store.Path};Pooling=False"))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "UPDATE coe_snapshot SET payload = x'00010203'";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(() => Store.Snapshot(coe, "k"));
    }

    [Fact]
    public void Report_change_compares_only_the_files_saved_and_names_the_newest_changed()
    {
        static string J(params (string P, long B, long T)[] f) => JsonSerializer.Serialize(f.Select(x => new CoeSourceFile(x.P, x.B, x.T)).ToList(), CoeStore.Json);
        var then = J(("0/_lava_artifacts.db", 10, 100));
        Assert.Null(CoeStore.ReportChanged(then, J(("0/_lava_artifacts.db", 10, 100), ("0/tl.db", 5, 900))));   // a timeline built later
        Assert.Null(CoeStore.ReportChanged(then, J()));                                                          // a file gone
        Assert.Equal(new DateTime(200, DateTimeKind.Utc), CoeStore.ReportChanged(then, J(("0/_lava_artifacts.db", 11, 200), ("0/tl.db", 5, 900))));
    }

    [Fact]
    public void A_deleted_coe_gets_no_snapshot_and_the_last_source_is_the_newest()
    {
        var g = new CoeGraph(Period(T0, T0 + 60), [0], [], [], [], [], [], false);
        var (coe, _) = Store.CreateCoe("T", ["0"], g.Focus, "UTC");
        Assert.Null(Store.LastSource(coe));
        Store.SaveSnapshot(coe, "k1", "first", g);
        Thread.Sleep(5);
        Store.SaveSnapshot(coe, "k2", "second", g);
        Assert.Equal("second", Store.LastSource(coe));
        Store.Delete(coe);
        Store.SaveSnapshot(coe, "k1", "late", g);   // a load still running when the COE was deleted
        Assert.Null(Store.Snapshot(coe, "k1"));
    }
}
