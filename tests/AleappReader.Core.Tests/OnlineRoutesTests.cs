namespace AleappReader.Core.Tests;

public class OnlineRoutesTests
{
    static readonly (double Lat, double Lon)[] Pts = [(45.123456, 9.000049), (45.2, -0.5)];

    [Fact]
    public void The_url_sends_four_decimals_lon_first_and_the_200_m_rule()
    {
        Assert.Equal("https://routing.openstreetmap.de/routed-foot/route/v1/driving/9,45.1235;-0.5,45.2?overview=full&geometries=geojson&radiuses=200;200",
            OnlineRoutes.Url(Pts, RouteProfile.Foot));
        Assert.Contains("/routed-car/", OnlineRoutes.Url(Pts, RouteProfile.Car));
        Assert.Contains("/routed-bike/", OnlineRoutes.Url(Pts, RouteProfile.Bicycle));
        Assert.Equal(["45.1235,9", "45.2,-0.5"], OnlineRoutes.Sent(Pts));
    }

    [Fact]
    public void The_url_does_not_depend_on_the_culture()
    {
        var was = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("it-IT");
            Assert.Contains("9,45.1235;-0.5,45.2", OnlineRoutes.Url(Pts, RouteProfile.Car));
        }
        finally { Thread.CurrentThread.CurrentCulture = was; }
    }

    [Fact]
    public void An_answer_with_a_route_gives_its_shape_lat_first()
    {
        var (route, why) = OnlineRoutes.Parse("""
            {"code":"Ok","data_version":"2026-11-08T21:21:00Z","routes":[{"distance":1234.5,"duration":321.0,
             "geometry":{"type":"LineString","coordinates":[[9.0,45.1],[9.01,45.11],[9.02,45.12]]}}]}
            """, RouteProfile.Car);
        Assert.Null(why);
        Assert.NotNull(route);
        Assert.Equal([(45.1, 9.0), (45.11, 9.01), (45.12, 9.02)], route.Shape);
        Assert.Equal(1234.5, route.Meters);
        Assert.Equal(321.0, route.Seconds);
        Assert.Equal("2026-11-08T21:21:00Z", route.OsmDate);
        Assert.Equal(OnlineRoutes.Host, route.OsmFile);
        Assert.Equal(OnlineRoutes.Engine, route.Engine);
    }

    [Fact]
    public void A_data_version_that_is_not_a_date_is_left_out()
    {
        var (route, _) = OnlineRoutes.Parse("""{"code":"Ok","data_version":"<b>x</b>\n","routes":[{"distance":1,"duration":1,"geometry":{"coordinates":[[9,45],[9.1,45.1]]}}]}""", RouteProfile.Car);
        Assert.Equal("", route!.OsmDate);
    }

    [Fact]
    public void No_road_near_a_position_names_it()
    {
        var (route, why) = OnlineRoutes.Parse("""{"code":"NoSegment","message":"Could not find a matching segment for coordinate 1"}""", RouteProfile.Car);
        Assert.Null(route);
        Assert.Contains("2", why);
        Assert.Contains("200", why);
    }

    [Fact]
    public void No_route_and_other_answers_are_told_never_thrown()
    {
        Assert.NotNull(OnlineRoutes.Parse("""{"code":"NoRoute","message":"Impossible route between points"}""", RouteProfile.Foot).Why);
        Assert.Contains("TooBig", OnlineRoutes.Parse("""{"code":"TooBig","message":"Too many trace coordinates"}""", RouteProfile.Car).Why);
        Assert.NotNull(OnlineRoutes.Parse("<html>502</html>", RouteProfile.Car).Why);
        Assert.NotNull(OnlineRoutes.Parse("""{"code":"Ok","routes":[{"distance":"x","geometry":{"coordinates":[[9,45]]}}]}""", RouteProfile.Car).Why);
        Assert.NotNull(OnlineRoutes.Parse("""{"code":"Ok","code":"Ok"}""", RouteProfile.Car).Why); // a repeated key
        Assert.Null(OnlineRoutes.Parse("[]", RouteProfile.Car).Route);
    }
}
