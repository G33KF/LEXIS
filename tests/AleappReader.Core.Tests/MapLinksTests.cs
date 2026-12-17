using System.Globalization;

namespace AleappReader.Core.Tests;

public sealed class MapLinksTests
{
    // invented positions near public places
    static readonly IReadOnlyList<(double Lat, double Lon)> Two = [(45.464211, 9.190049), (41.902783, 12.496366)];
    static readonly IReadOnlyList<(double Lat, double Lon)> Four = [(45.464211, 9.190049), (44.494887, 11.342616), (43.769562, 11.255814), (41.902783, 12.496366)];

    [Fact]
    public void Google_link_has_the_positions_rounded_to_4_decimals_and_encoded()
    {
        var (url, host, leftOut) = MapLinks.For(MapApp.Google, Two, RouteProfile.Car);
        Assert.Equal("https://www.google.com/maps/dir/?api=1&origin=45.4642%2C9.19&destination=41.9028%2C12.4964&travelmode=driving", url);
        Assert.Equal("www.google.com", host);
        Assert.Equal(0, leftOut);
    }

    [Fact]
    public void A_four_position_journey_gives_two_waypoints_on_Google_and_two_left_out_on_Apple()
    {
        var google = MapLinks.For(MapApp.Google, Four, RouteProfile.Car);
        Assert.Equal("https://www.google.com/maps/dir/?api=1&origin=45.4642%2C9.19&destination=41.9028%2C12.4964&waypoints=44.4949%2C11.3426%7C43.7696%2C11.2558&travelmode=driving", google.Url);
        Assert.Equal(0, google.LeftOut);
        var apple = MapLinks.For(MapApp.Apple, Four, RouteProfile.Car);
        Assert.Equal("https://maps.apple.com/directions?source=45.4642,9.19&destination=41.9028,12.4964&mode=driving", apple.Url);
        Assert.Equal("maps.apple.com", apple.Host);
        Assert.Equal(2, apple.LeftOut);
    }

    [Theory]
    [InlineData(RouteProfile.Car, "travelmode=driving", "mode=driving")]
    [InlineData(RouteProfile.Foot, "travelmode=walking", "mode=walking")]
    [InlineData(RouteProfile.Bicycle, "travelmode=bicycling", "mode=cycling")]
    public void Each_profile_has_the_mode_of_each_service(RouteProfile profile, string google, string apple)
    {
        Assert.EndsWith("&" + google, MapLinks.For(MapApp.Google, Two, profile).Url);
        Assert.EndsWith("&" + apple, MapLinks.For(MapApp.Apple, Two, profile).Url);
    }

    [Fact]
    public void A_culture_with_a_decimal_comma_gives_the_same_links()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("it-IT");
            Assert.Equal("https://www.google.com/maps/dir/?api=1&origin=45.4642%2C9.19&destination=41.9028%2C12.4964&travelmode=walking",
                MapLinks.For(MapApp.Google, Two, RouteProfile.Foot).Url);
            Assert.Equal("https://maps.apple.com/directions?source=45.4642,9.19&destination=41.9028,12.4964&mode=walking",
                MapLinks.For(MapApp.Apple, Two, RouteProfile.Foot).Url);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("googleMapsGmm", "Google Maps Directions", MapApp.Google)]
    [InlineData("LEXIS_GoogleMapsGmm", "Google Maps Directions", MapApp.Google)]
    [InlineData("mapsSync", "Maps Sync", MapApp.Apple)]
    [InlineData("LEXIS_MapsSync", "Maps Sync", MapApp.Apple)]
    [InlineData("googleMapsGmm", "Google Maps Label Places", null)]
    [InlineData("someOtherModule", "Maps Sync", null)]
    [InlineData("appleMapsTrips", "Apple Maps Trips (routined)", null)]
    public void The_app_is_known_by_the_exact_module_and_name(string module, string name, MapApp? app) =>
        Assert.Equal(app, MapLinks.AppOf(new ArtifactInfo { Category = "Locations", Name = name, TableName = "t", Columns = [], Module = module }));
}
