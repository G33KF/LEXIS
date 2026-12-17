using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

public sealed class CoeStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "coestore_" + Guid.NewGuid().ToString("N"));
    CoeStore Store => new(Path.Combine(_dir, "_reader_coe.db"));
    public void Dispose() { SqliteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static CoeFocus Focus(long a, long b) => new([new CoeAnchor(CoeAnchorKind.Period, [a.ToString(), b.ToString()], "p", "user")], 0, 0);

    [Fact]
    public void List_is_empty_without_a_file_and_create_makes_v1_default()
    {
        Assert.Empty(Store.List());
        Assert.False(File.Exists(Store.Path));
        var (coe, v1) = Store.CreateCoe("Test", ["0"], Focus(10, 20), "UTC");
        var s = Assert.Single(Store.List());
        Assert.Equal(("Test", 1), (s.Title, s.Versions));
        Assert.Equal(new[] { "0" }, s.Devices);
        var v = Assert.Single(Store.Versions(coe));
        Assert.Equal((v1, 1, (long?)null, "default", "Default", false, "UTC"), (v.Id, v.Number, v.ParentId, v.Origin, v.Change, v.IsProposal, v.Zone));
        Assert.Equal("10", v.Focus.Anchors[0].Keys[0]);
        Assert.Equal("{}", v.LayoutJson);
    }

    [Fact]
    public void AddVersion_inherits_and_extends_exclusions()
    {
        var (coe, v1) = Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
        var v2 = Store.AddVersion(coe, v1, "user", "Hide netstats", Focus(10, 20), """{"tiers":{"netstats":"Hidden"}}""", "UTC",
            [new CoeExclusion(0, "get_chat", 3, "noise")]);
        var v3 = Store.AddVersion(coe, v2, "user", "Exclude a call", Focus(10, 20), "{}", "Europe/Rome",
            [new CoeExclusion(0, "get_calls", 1, "wrong number")]);
        Assert.Empty(Store.Exclusions(v1));
        Assert.Single(Store.Exclusions(v2));
        var ex = Store.Exclusions(v3);
        Assert.Equal(2, ex.Count);
        Assert.Contains(ex, e => e.TableName == "get_chat" && e.RowId == 3 && e.Reason == "noise");
        var vs = Store.Versions(coe);
        Assert.Equal(new long?[] { null, v1, v2 }, vs.Select(v => v.ParentId));
        Assert.Equal(new[] { 1, 2, 3 }, vs.Select(v => v.Number));
        Assert.Equal("Europe/Rome", vs[2].Zone);
        Assert.Equal(3, Store.List()[0].Versions);
    }

    [Fact]
    public void AddVersion_with_same_exclusion_twice_keeps_one()
    {
        var (coe, v1) = Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
        var v2 = Store.AddVersion(coe, v1, "user", "x", Focus(10, 20), "{}", "UTC", [new CoeExclusion(0, "t", 1, "a")]);
        var v3 = Store.AddVersion(coe, v2, "user", "y", Focus(10, 20), "{}", "UTC", [new CoeExclusion(0, "t", 1, "b")]);
        var one = Assert.Single(Store.Exclusions(v3));
        Assert.Equal("b", one.Reason);   // la nuova ragione vince
    }

    [Fact]
    public void Tree_lists_versions_depth_first_with_branch_letters()
    {
        CoeVersion V(long id, long? parent) => new(id, 1, parent, "user", "", Focus(0, 1), null, null, null, "{}", false, "UTC", DateTimeOffset.UnixEpoch);
        var tree = CoeStore.Tree([V(1, null), V(2, 1), V(3, 2), V(4, 3), V(5, 3), V(6, 4), V(7, 6), V(8, 6), V(9, 5)]);
        Assert.Equal(new long[] { 1, 2, 3, 4, 6, 7, 8, 5, 9 }, tree.Select(n => n.Version.Id));
        Assert.Equal(new[] { "v1", "v2", "v3", "v4a", "v5a", "v6aa", "v6ab", "v4b", "v5b" }, tree.Select(n => n.Name));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 5, 3, 4 }, tree.Select(n => n.Depth));
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 2, 2, 1, 1 }, tree.Select(n => n.BranchLevel));   // la catena lineare resta a 0
    }

    [Fact]
    public void Tree_of_a_long_chain_needs_no_deep_stack()
    {
        var chain = Enumerable.Range(1, 10_000).Select(i =>
            new CoeVersion(i, i, i == 1 ? null : i - 1, "user", "", Focus(0, 1), null, null, null, "{}", false, "UTC", DateTimeOffset.UnixEpoch)).ToList();
        var tree = CoeStore.Tree(chain);
        Assert.Equal(10_000, tree.Count);
        Assert.Equal(("v10000", 9_999, 0), (tree[^1].Name, tree[^1].Depth, tree[^1].BranchLevel));
    }

    [Fact]
    public void A_file_that_is_no_sqlite_fails_and_stays_unlocked()
    {
        Directory.CreateDirectory(_dir);
        var store = new CoeStore(Path.Combine(_dir, "junk.db"));
        File.WriteAllBytes(store.Path, [.. Enumerable.Repeat((byte)'x', 4096)]);
        Assert.ThrowsAny<Exception>(() => store.List());
        File.Delete(store.Path);                                                      // no connection left holding it
    }

    [Fact]
    public void A_new_COE_starts_from_the_layout_it_is_given()
    {
        var tiers = new Dictionary<string, CoeTier> { ["wifi"] = CoeTier.Hidden, [CoeLayout.KeyOf(CoeLane.Positions, "other")] = CoeTier.Secondary };
        var (coe, _) = Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC", new CoeLayout(Tiers: tiers).ToJson());
        var layout = CoeLayout.Parse(Assert.Single(Store.Versions(coe)).LayoutJson);
        Assert.Equal((CoeTier.Hidden, CoeTier.Secondary), (layout.TierOf(CoeLane.Device, "wifi"), layout.TierOf(CoeLane.Positions, "other")));
    }

    [Fact]
    public void Siblings_share_their_number_and_take_letters()
    {
        var (coe, v1) = Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
        Store.AddVersion(coe, v1, "user", "a", Focus(10, 20), "{}", "UTC", []);
        Assert.Equal(new[] { "v1", "v2" }, CoeStore.Tree(Store.Versions(coe)).Select(n => n.Name));
        Store.AddVersion(coe, v1, "user", "b", Focus(10, 20), "{}", "UTC", []);
        var vs = Store.Versions(coe);
        Assert.Equal(new[] { 1, 2, 2 }, vs.Select(v => v.Number));
        Assert.Equal(new[] { "v1", "v2a", "v2b" }, CoeStore.Tree(vs).Select(n => n.Name));   // la prima figlia passa da v2 a v2a
    }

    [Fact]
    public void A_damaged_or_foreign_sidecar_is_invalid_data()
    {
        CoeStore Damaged(string sql)   // coe 1, versions 1 and 2, one exclusion in version 2
        {
            var store = new CoeStore(Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".db"));
            var (coe, v1) = store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
            store.AddVersion(coe, v1, "user", "x", Focus(10, 20), "{}", "UTC", [new CoeExclusion(0, "t", 1, "a")]);
            using var con = new SqliteConnection($"Data Source={store.Path};Pooling=False");
            con.Open();
            using var c = con.CreateCommand();
            c.CommandText = sql;
            c.ExecuteNonQuery();
            return store;
        }
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe SET devices = 'x'").List());
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe SET title = NULL").List());
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe SET created = 9223372036854775807").List());
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe_versions SET focus = 'null'").Versions(1));
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe_versions SET number = 9223372036854775807").Versions(1));
        Assert.Throws<InvalidDataException>(() => Damaged("UPDATE coe_exclusions SET reason = NULL").Exclusions(2));
    }

    [Fact]
    public void Proposal_versions_keep_request_and_ai_pointer()
    {
        var (coe, v1) = Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
        var p = Store.AddVersion(coe, v1, "ai", "Proposal", Focus(10, 20), "{}", "UTC", [], request: "group by party", aiResultId: 42, aiDb: "_reader_ai.db", isProposal: true);
        var v = Store.Versions(coe).Single(x => x.Id == p);
        Assert.True(v.IsProposal);
        Assert.Equal(("group by party", (long?)42, "_reader_ai.db"), (v.Request, v.AiResultId, v.AiDb));
    }

    static string Pragma(string db, string sql)
    {
        using var con = new SqliteConnection($"Data Source={db};Pooling=False");
        con.Open();
        using var c = con.CreateCommand();
        c.CommandText = sql;
        return Convert.ToString(c.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public void A_case_COE_lives_in_the_case_file_beside_its_tables_and_the_case_still_loads()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "c.lexiscase");
        var (a, b) = (Path.Combine(_dir, "A"), Path.Combine(_dir, "B"));
        new LexisCase("N", "1", [new LexisDevice(a, "A", "#1F77B4"), new LexisDevice(b, "B", "#D62728")]).Save(file);
        var store = CoeStore.ForCase(file);
        Assert.Equal(Path.GetFullPath(file), store.Path);
        var (coe, _) = store.CreateCoe("Joint", [a, b], Focus(10, 20), "UTC");
        Assert.Equal("delete", Pragma(file, "PRAGMA journal_mode"));                  // no WAL: the case stays one file
        new LexisCase("N2", "1", [new LexisDevice(b, "B", "#D62728")]).Save(file);    // saved in place: the COE tables stay
        var c = LexisCase.Load(file);
        Assert.Equal(("N2", b), (c.Name, Assert.Single(c.Devices).Path));
        Assert.Equal(new[] { a, b }, Assert.Single(CoeStore.ForCase(file).List()).Devices);
        Assert.Single(CoeStore.ForCase(file).Versions(coe));
    }

    [Fact]
    public void Old_sidecars_list_their_device_as_0()
    {
        Store.CreateCoe("T", ["0"], Focus(10, 20), "UTC");
        Pragma(Store.Path, "UPDATE coe SET devices = '[0]'");
        Assert.Equal(new[] { "0" }, Assert.Single(Store.List()).Devices);
        Pragma(Store.Path, "UPDATE coe SET devices = '[1e99]'");
        Assert.Throws<InvalidDataException>(() => Store.List());
    }

    [Fact]
    public void A_promoted_COE_starts_from_the_copied_version_and_names_its_origin()
    {
        var from = new CoeOrigin(@"C:\r\_reader_coe.db", 7, "From A, COE 3 v2", [new CoeExclusion(0, "get_calls", 1, "wrong number")]);
        var (coe, v1) = Store.CreateCoe("T", ["a", "b"], Focus(10, 20), "Europe/Rome", """{"tiers":{"wifi":"Hidden"}}""", from);
        var v = Assert.Single(Store.Versions(coe));
        Assert.Equal(("user", "From A, COE 3 v2", "Europe/Rome", """{"tiers":{"wifi":"Hidden"}}"""), (v.Origin, v.Change, v.Zone, v.LayoutJson));
        Assert.Equal(("get_calls", "wrong number"), (Assert.Single(Store.Exclusions(v1)).TableName, Store.Exclusions(v1)[0].Reason));
        Assert.Equal(@"C:\r\_reader_coe.db|7", Pragma(Store.Path, "SELECT origin_db || '|' || origin_version FROM coe"));
    }
}
