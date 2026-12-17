using AleappReader.Core.Modules;
using Itinero;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Box = (double S, double W, double N, double E);

namespace AleappReader.Core.Tests;

[Collection("Display settings")] // Status is compared with Loc.T, and LocTests changes the language
public sealed class JourneyRoadsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("lexis-roads-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static readonly (double Lat, double Lon) A = (45.00, 9.00), B = (45.00, 9.01), C = (45.01, 9.01), Far = (46.00, 10.00);

    // A - B - C as two residential ways that meet at B: 10 (A-B) and 12 (B-C); way 13 far to the north-east.
    // Relations: 20 no U-turn at B on way 10, 21 no U-turn on way 13, 22 a bicycle route on way 12.
    string Pbf(string name = "roads.osm.pbf")
    {
        var path = Path.Combine(_dir, name);
        Node N(long id, (double Lat, double Lon) p) => new() { Id = id, Latitude = p.Lat, Longitude = p.Lon, Version = 1, TimeStamp = DateTime.UnixEpoch, ChangeSetId = 1, UserId = 1, UserName = "t", Visible = true };
        Way W(long id, params long[] nodes) => new() { Id = id, Nodes = nodes, Tags = new TagsCollection(new Tag("highway", "residential")), Version = 1, TimeStamp = DateTime.UnixEpoch, ChangeSetId = 1, UserId = 1, UserName = "t", Visible = true };
        Relation R(long id, Tag[] tags, params RelationMember[] members) => new() { Id = id, Members = members, Tags = new TagsCollection(tags), Version = 1, TimeStamp = DateTime.UnixEpoch, ChangeSetId = 1, UserId = 1, UserName = "t", Visible = true };
        Tag[] noUTurn = [new Tag("type", "restriction"), new Tag("restriction", "no_u_turn")];
        // nodes, then ways, then relations, as Geofabrik writes them; midpoints keep each edge short
        OsmGeo[] data = [N(1, A), N(2, (45.00, 9.005)), N(3, B), N(4, (45.005, 9.01)), N(5, C), N(8, Far), N(9, (46.00, 10.01)),
            W(10, 1, 2, 3), W(12, 3, 4, 5), W(13, 8, 9),
            R(20, noUTurn, new RelationMember(10, "from", OsmGeoType.Way), new RelationMember(3, "via", OsmGeoType.Node), new RelationMember(10, "to", OsmGeoType.Way)),
            R(21, noUTurn, new RelationMember(13, "from", OsmGeoType.Way), new RelationMember(9, "via", OsmGeoType.Node), new RelationMember(13, "to", OsmGeoType.Way)),
            R(22, [new Tag("type", "route"), new Tag("route", "bicycle")], new RelationMember(12, "", OsmGeoType.Way))];
        using (var file = File.Create(path))
        {
            var target = new PBFOsmStreamTarget(file);
            target.RegisterSource(data);
            target.Pull();
            target.Flush();
        }
        return path;
    }

    static readonly Box AroundB = (44.999, 9.009, 45.001, 9.011); // holds node 3 (B) only

    [Fact]
    public void Key_is_the_same_for_the_boxes_in_any_order_and_changes_with_the_file_or_a_box()
    {
        var f = Path.Combine(_dir, "roads.osm.pbf");
        File.WriteAllBytes(f, [1, 2, 3]);
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(f, t);
        Box b1 = (44.9, 8.9, 45.1, 9.1), b2 = (41.8, 12.4, 42.0, 12.6);
        var key = JourneyRoads.Key(f, [b1, b2]);
        Assert.Matches("^[0-9a-f]{16}$", key);
        Assert.Equal(key, JourneyRoads.Key(f, [b2, b1]));
        Assert.NotEqual(key, JourneyRoads.Key(f, [b1]));
        Assert.NotEqual(key, JourneyRoads.Key(f, [b1, (41.8, 12.4, 42.0, 12.7)]));
        File.SetLastWriteTimeUtc(f, t.AddSeconds(1));
        Assert.NotEqual(key, JourneyRoads.Key(f, [b1, b2]));
        File.WriteAllBytes(f, [1, 2, 3, 4]);
        File.SetLastWriteTimeUtc(f, t);
        Assert.NotEqual(key, JourneyRoads.Key(f, [b1, b2]));
        File.WriteAllBytes(f, [1, 2, 3]);
        File.SetLastWriteTimeUtc(f, t);
        Assert.Equal(key, JourneyRoads.Key(f, [b1, b2]));
    }

    [Fact]
    public void Plan_puts_a_map_road_data_before_the_chosen_file_and_leaves_out_a_journey_neither_covers()
    {
        var mapRoads = Path.Combine(_dir, "map.osm.pbf");
        var chosen = Path.Combine(_dir, "chosen.osm.pbf");
        File.WriteAllBytes(mapRoads, [1]);
        File.WriteAllBytes(chosen, [2]);
        var map = new OfflineMap("t", "Test", Path.Combine(_dir, "t.pmtiles"), "pmtiles", false, [8.0, 44.0, 10.0, 46.0], 14, "", "",
            Roads: new OfflineData(mapRoads, "", "", 1));
        IReadOnlyList<(double Lat, double Lon)> inside = [A, C], far = [(41.90, 12.49), (41.91, 12.50)], single = [Far];

        var plan = JourneyRoads.Plan([inside, far, inside, single], [map], chosen);
        Assert.Equal(2, plan.Count);
        Assert.Equal(mapRoads, plan[0].Pbf);
        Assert.Equal(EstimatedRoutes.Area(inside), Assert.Single(plan[0].Boxes)); // the same journey twice: one box
        Assert.Equal(chosen, plan[1].Pbf);
        Assert.Equal(EstimatedRoutes.Area(far), Assert.Single(plan[1].Boxes));

        var only = Assert.Single(JourneyRoads.Plan([inside, far], [map], null)); // no file chosen: the far journey is left out
        Assert.Equal(mapRoads, only.Pbf);
        Assert.Empty(JourneyRoads.Plan([inside, far], [], Path.Combine(_dir, "missing.osm.pbf")));
    }

    [Fact]
    public void Pass_one_keeps_a_way_crossing_the_box_whole_with_its_restriction_and_bicycle_route()
    {
        var (nodes, ways, relations) = JourneyRoads.Kept(Pbf(), [AroundB], CancellationToken.None);
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, nodes.Order());
        Assert.Equal(new long[] { 10, 12 }, ways.Order());
        Assert.Equal(new long[] { 20, 22 }, relations.Order());
    }

    [Fact]
    public void The_route_across_the_box_edge_is_found_on_the_built_file()
    {
        var pbf = Pbf();
        var target = Path.Combine(_dir, "t.routerdb");
        JourneyRoads.Build(pbf, [AroundB], target, CancellationToken.None);
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(target + ".part"));
        using var f = File.OpenRead(target);
        var db = RouterDb.Deserialize(f, RouterDbProfile.NoCache);
        var routes = new EstimatedRoutes(pbf);
        var expected = routes.Compute([A, C], RouteProfile.Car).Route!.Meters;
        var (route, why) = routes.Compute([A, C], RouteProfile.Car, db); // A and C lie outside the box, on the ways that cross it
        Assert.Null(why);
        Assert.InRange(route!.Meters, expected - 1, expected + 1);
        Assert.NotNull(routes.Compute([Far, (46.00, 10.01)], RouteProfile.Car, db).Why); // way 13 was left out
    }

    [Fact]
    public void A_cancelled_build_leaves_neither_the_file_nor_a_part()
    {
        var pbf = Pbf();
        var target = Path.Combine(_dir, "t.routerdb");
        File.WriteAllText(target + ".part", "left by a build that stopped");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => JourneyRoads.Build(pbf, [(44.9, 8.9, 45.1, 9.1)], target, cts.Token));
        Assert.False(File.Exists(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public void Journeys_are_the_records_holding_a_route_in_step_order()
    {
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var j = Assert.Single(JourneyRoads.Journeys(s, CancellationToken.None)); // the null island and invalid rows give none
        Assert.Equal(2, j.Count);
        Assert.Equal((45.4642, 9.19), j[0]);
        Assert.Equal((41.9028, 12.4964), j[1]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => JourneyRoads.Journeys(s, cts.Token));
    }

    static string Ready => Loc.T("Road data for the journeys: ready");
    static readonly IReadOnlyList<(double Lat, double Lon)> MilanRome = [(45.4642, 9.19), (41.9028, 12.4964)]; // SyntheticCase get_trips

    [Fact]
    public void A_report_s_journeys_are_built_in_the_background_and_computed_on_the_built_file()
    {
        var pbf = Pbf();
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        Assert.Null(JourneyRoads.Find(s)); // Find never adds a report
        var roads = JourneyRoads.For(s);
        Assert.Same(roads, JourneyRoads.For(s));
        Assert.Same(roads, JourneyRoads.Find(s));
        Assert.Null(roads.Status);
        var dir = ModuleStore.For(s, "routes").MediaDir;
        Directory.CreateDirectory(dir);
        var old = Path.Combine(dir, "0123456789abcdef.routerdb"); // the file of an old key
        File.WriteAllText(old, "old");
        File.WriteAllText(Path.Combine(dir, "fedcba9876543210.routerdb.part"), "left by a build that stopped");
        var foreign = Path.Combine(dir, "notes.routerdb"); // not a name LEXIS gives
        File.WriteAllText(foreign, "kept");
        File.WriteAllText(foreign + ".part", "kept");
        roads.Prepare([], pbf);
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        Assert.False(File.Exists(old)); // a new build deletes the files of old keys and any .part, of the names it gives only
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(foreign + ".part"));
        File.Delete(foreign);
        File.Delete(foreign + ".part");
        Assert.Single(Directory.GetFiles(dir, "*.routerdb"));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        var log = File.ReadAllText(Path.Combine(dir, "build.log"));
        Assert.Contains("roads.osm.pbf", log);
        Assert.DoesNotContain("45.46", log);
        Assert.DoesNotContain("41.90", log);

        Assert.NotNull(roads.Built(pbf, MilanRome));
        var built = roads.Built(pbf, [A, C]); // inside the journey's box
        Assert.NotNull(built);
        var (route, why) = new EstimatedRoutes(pbf).Compute([A, C], RouteProfile.Car, built);
        Assert.Null(why);
        Assert.True(route!.Meters > 1800, $"{route.Meters} m"); // A-B-C, not the straight line of about 1.4 km
        Assert.Null(roads.Built(pbf, [(50.0, 20.0), (50.01, 20.01)])); // outside every box

        using (var again = CaseSession.Open(c.Report)) // the same key: ready at once, not built again
        {
            var other = JourneyRoads.For(again);
            other.Prepare([], pbf);
            Assert.True(SpinWait.SpinUntil(() => other.Status == Ready, TimeSpan.FromSeconds(60)), other.Status);
        }
        Assert.Single(File.ReadAllLines(Path.Combine(dir, "build.log")));

        File.SetLastWriteTimeUtc(pbf, File.GetLastWriteTimeUtc(pbf).AddMinutes(-1)); // the road file changed
        Assert.Null(roads.Built(pbf, [A, C]));
    }

    [Fact]
    public void A_build_that_fails_gives_the_reason_and_is_tried_again_at_the_next_prepare()
    {
        var pbf = Pbf();
        var locked = Path.Combine(_dir, "locked.osm.pbf");
        File.Copy(pbf, locked);
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var roads = JourneyRoads.For(s);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None)) // the build cannot open it
        {
            roads.Prepare([], locked);
            Assert.True(SpinWait.SpinUntil(() => roads.Status?.Contains("IOException: ") == true, TimeSpan.FromSeconds(60)), roads.Status);
        }
        Assert.StartsWith(Loc.T("Road data for the journeys: not prepared: {0}", "IOException: "), roads.Status);
        var log = File.ReadAllText(Path.Combine(ModuleStore.For(s, "routes").MediaDir, "build.log"));
        Assert.Contains("locked.osm.pbf", log);
        Assert.Contains("IOException", log);
        Assert.DoesNotContain("45.46", log);
        Assert.DoesNotContain("41.90", log);
        Assert.Null(roads.Built(locked, [A, C]));

        roads.Prepare([], locked); // the next opening or new road file (decision Failure): tried again, and the worker still runs
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        Assert.NotNull(roads.Built(locked, [A, C]));
    }

    [Fact]
    public void A_built_file_that_cannot_be_read_gives_the_reason_and_is_built_again_at_the_next_prepare()
    {
        var pbf = Pbf();
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var roads = JourneyRoads.For(s);
        roads.Prepare([], pbf);
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        var built = Assert.Single(Directory.GetFiles(ModuleStore.For(s, "routes").MediaDir, "*.routerdb"));
        File.WriteAllText(built, "damaged");

        Assert.Null(roads.Built(pbf, [A, C])); // read on request, and not in silence
        Assert.StartsWith(Loc.T("Road data for the journeys: not prepared: {0}", ""), roads.Status);
        Assert.False(File.Exists(built));

        roads.Prepare([], pbf);
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        Assert.NotNull(roads.Built(pbf, [A, C]));
    }

    [Fact]
    public void A_job_of_a_closed_report_does_nothing()
    {
        var pbf = Pbf();
        using var c0 = new SyntheticCase();
        using var c1 = new SyntheticCase();
        using var c2 = new SyntheticCase();
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        // keeps the one worker busy in its Changed, so the closed report's job is still queued when the report closes
        Action hold = () => { if (Thread.CurrentThread.Name == "LEXIS journey roads") { held.Set(); release.Wait(); } };
        JourneyRoads.Changed += hold;
        string dir1;
        try
        {
            using var s0 = CaseSession.Open(c0.Report);
            JourneyRoads.For(s0).Prepare([], pbf);
            Assert.True(held.Wait(TimeSpan.FromSeconds(60))); // the worker has built s0 and waits
            var s1 = CaseSession.Open(c1.Report);
            dir1 = ModuleStore.For(s1, "routes").MediaDir;
            var r1 = JourneyRoads.For(s1);
            r1.Prepare([], pbf);
            Assert.True(SpinWait.SpinUntil(() => r1.Status == Loc.T("Road data for the journeys: preparing…"), TimeSpan.FromSeconds(60)), r1.Status); // its job is queued
            s1.Dispose(); // CaseSession.Dispose -> JourneyRoads.Forget: cancelled while its job waits
            Assert.Null(JourneyRoads.Find(s1));
        }
        finally
        {
            JourneyRoads.Changed -= hold;
            release.Set();
        }
        using var s2 = CaseSession.Open(c2.Report);
        var roads = JourneyRoads.For(s2);
        roads.Prepare([], pbf); // one build at a time, in order: the closed report's job has run before this one
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        // without the check at the start of Do, its build would stop at once and write "cancelled" in a build.log there
        Assert.False(Directory.Exists(dir1));
    }

    [Fact]
    public void Without_a_road_file_there_is_no_status_nor_folder_and_a_file_no_longer_used_is_dropped()
    {
        var pbf = Pbf();
        using var c = new SyntheticCase();
        using var s = CaseSession.Open(c.Report);
        var roads = JourneyRoads.For(s);
        using var searched = new ManualResetEventSlim();
        // the search of the journeys raises Changed on a pool thread; a build of another test would raise it on the worker
        Action done = () => { if (Thread.CurrentThread.Name != "LEXIS journey roads") searched.Set(); };
        JourneyRoads.Changed += done;
        try
        {
            roads.Prepare([], null);
            Assert.True(searched.Wait(TimeSpan.FromSeconds(60)));
        }
        finally { JourneyRoads.Changed -= done; }
        Assert.Null(roads.Status);
        Assert.False(Directory.Exists(ModuleStore.For(s, "routes").MediaDir)); // nothing built, nothing written

        roads.Prepare([], pbf);
        Assert.True(SpinWait.SpinUntil(() => roads.Status == Ready, TimeSpan.FromSeconds(60)), roads.Status);
        roads.Prepare([], null); // the file is no longer chosen: its built file is no longer ready
        Assert.True(SpinWait.SpinUntil(() => roads.Status is null, TimeSpan.FromSeconds(60)), roads.Status);
        Assert.Null(roads.Built(pbf, [A, C]));
    }
}
