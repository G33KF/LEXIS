using System.IO.Compression;
using OsmSharp;
using OsmSharp.Streams;
using OsmSharp.Tags;
using Itinero;
using Itinero.IO.Osm;
using Itinero.Osm.Vehicles;

namespace AleappReader.Core.Tests;

public class EstimatedRoutesTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("lexis-route-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    // An L of residential road A(45.00, 9.00) - B(45.00, 9.01) - C(45.01, 9.01), no road from A to C directly, and a
    // footway from C north to D(45.02, 9.01): about 1.1 km from any road a car may use.
    static readonly (double Lat, double Lon) A = (45.00, 9.00), B = (45.00, 9.01), C = (45.01, 9.01), D = (45.02, 9.01);

    string Pbf()
    {
        var path = Path.Combine(_dir, "test.osm.pbf");
        Node N(long id, (double Lat, double Lon) p) => new() { Id = id, Latitude = p.Lat, Longitude = p.Lon, Version = 1, TimeStamp = DateTime.UnixEpoch, ChangeSetId = 1, UserId = 1, UserName = "t", Visible = true };
        Way W(long id, string highway, params long[] nodes) => new() { Id = id, Nodes = nodes, Tags = new TagsCollection(new Tag("highway", highway)), Version = 1, TimeStamp = DateTime.UnixEpoch, ChangeSetId = 1, UserId = 1, UserName = "t", Visible = true };
        // midpoints keep each edge short, as real data does
        OsmGeo[] data = [N(1, A), N(2, (45.00, 9.005)), N(3, B), N(4, (45.005, 9.01)), N(5, C), N(6, (45.015, 9.01)), N(7, D),
            W(10, "residential", 1, 2, 3, 4, 5), W(11, "footway", 5, 6, 7)];
        using (var file = File.Create(path))
        {
            var target = new OsmSharp.Streams.PBFOsmStreamTarget(file);
            target.RegisterSource(data);
            target.Pull();
            target.Flush();
        }
        return path;
    }

    static double Metres((double Lat, double Lon) a, (double Lat, double Lon) b) => CrossDevice.Meters(a.Lat, a.Lon, b.Lat, b.Lon);

    [Fact]
    public void Car_route_follows_the_road_not_the_straight_line()
    {
        var routes = new EstimatedRoutes(Pbf());
        var (route, why) = routes.Compute([A, C], RouteProfile.Car);
        Assert.Null(why);
        Assert.NotNull(route);
        Assert.Equal(RouteProfile.Car, route.Profile);
        Assert.Equal("Itinero 1.5.1", route.Engine);
        Assert.Equal("test.osm.pbf", route.OsmFile);
        Assert.Contains(route.Shape, p => Metres(p, B) < 20);               // through the corner of the L
        var road = Metres(A, B) + Metres(B, C);
        Assert.InRange(route.Meters, road * 0.95, road * 1.05);             // the road's length, not the straight line's
        Assert.True(route.Meters > Metres(A, C) * 1.25);
        Assert.True(route.Seconds > 0);
    }

    [Fact]
    public void A_position_far_from_any_road_of_the_profile_gives_the_reason_and_no_route()
    {
        var routes = new EstimatedRoutes(Pbf());
        var (car, why) = routes.Compute([A, D], RouteProfile.Car);    // D is on a footway only
        Assert.Null(car);
        Assert.Equal(Loc.T("Position {0} is not within {1} m of a road usable {2}", 2, 200, Loc.T("by car")), why);

        var (foot, none) = routes.Compute([A, D], RouteProfile.Foot); // same roads, read once
        Assert.Null(none);
        Assert.Contains(foot!.Shape, p => Metres(p, C) < 20);
    }

    [Fact]
    public void Every_waypoint_is_visited_in_order()
    {
        var routes = new EstimatedRoutes(Pbf());
        var (there, _) = routes.Compute([A, C, B], RouteProfile.Foot);
        Assert.NotNull(there);
        var road = Metres(A, B) + Metres(B, C) * 2;                         // A to C by B, then back to B
        Assert.InRange(there.Meters, road * 0.95, road * 1.05);
    }

    [Fact]
    public void Osm_date_is_the_replication_timestamp_the_header_records()
    {
        Assert.Equal("", EstimatedRoutes.OsmDate(Pbf()));                   // OsmSharp writes none

        // a header blob as osmium writes it: HeaderBlock field 32 = osmosis_replication_timestamp (seconds)
        var block = new MemoryStream();
        block.Write([0x22, 0x0E, .. "OsmSchema-V0.6"u8]);                   // 4: required_features
        block.Write([0x80, 0x02]);                                          // 32, varint
        var v = (ulong)new DateTimeOffset(2026, 10, 1, 20, 21, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        while (v >= 0x80) { block.WriteByte((byte)(v | 0x80)); v >>= 7; }
        block.WriteByte((byte)v);
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(block.ToArray());
        var blob = new MemoryStream();
        blob.Write([0x10, (byte)block.Length]);                            // 2: raw_size
        blob.Write([0x1A, (byte)z.Length, .. z.ToArray()]);                 // 3: zlib_data
        var header = new MemoryStream();
        header.Write([0x0A, 0x09, .. "OSMHeader"u8, 0x18, (byte)blob.Length]); // 1: type, 3: datasize
        var path = Path.Combine(_dir, "dated.osm.pbf");
        using (var f = File.Create(path))
        {
            f.Write([0, 0, 0, (byte)header.Length]);
            f.Write(header.ToArray());
            f.Write(blob.ToArray());
        }
        Assert.Equal("2026-10-01 20:21 UTC", EstimatedRoutes.OsmDate(path));
        Assert.Equal("", EstimatedRoutes.OsmDate(Path.Combine(_dir, "missing.osm.pbf")));
    }

    [Fact]
    public void Area_is_the_box_with_a_margin_of_at_least_5_km_clamped_to_the_globe()
    {
        var a = EstimatedRoutes.Area([A, C]); // diagonal about 1.4 km: the margin is 5 km
        Assert.Equal(44.9551, a.S, 4); // 45.00 - 5 / 111.32
        Assert.Equal(45.0549, a.N, 4);
        Assert.Equal(8.9365, a.W, 4);  // 9.00 - 5 / (111.32 * cos 45.005°)
        Assert.Equal(9.0735, a.E, 4);
        var pole = EstimatedRoutes.Area([(89.99, 179.99), (89.995, 179.995)]);
        Assert.Equal(90, pole.N);
        Assert.Equal(180, pole.E);
        Assert.True(pole.S < 89.99 && pole.W < 179.99);
    }

    [Fact]
    public void Compute_on_a_built_router_db_does_not_read_the_road_file()
    {
        var pbf = Pbf();
        var db = new RouterDb();
        using (var f = File.OpenRead(pbf))
            db.LoadOsmData(new PBFOsmStreamSource(f), Vehicle.Car, Vehicle.Pedestrian, Vehicle.Bicycle);
        var expected = new EstimatedRoutes(pbf).Compute([A, C], RouteProfile.Car).Route!;
        // a road file that does not exist: the route can only come from the built db
        var (route, why) = new EstimatedRoutes(Path.Combine(_dir, "missing.osm.pbf")).Compute([A, C], RouteProfile.Car, db);
        Assert.Null(why);
        Assert.NotNull(route);
        Assert.InRange(route.Meters, expected.Meters - 1, expected.Meters + 1);
        Assert.Equal(expected.Shape.Count, route.Shape.Count);
        Assert.Equal("missing.osm.pbf", route.OsmFile);
    }
}
