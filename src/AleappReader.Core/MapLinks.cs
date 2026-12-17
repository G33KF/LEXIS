namespace AleappReader.Core;

public enum MapApp { Google, Apple }

/// <summary>The link that opens a journey in the maps app it comes from (spec 2026-11-09-estimated-route-design.md,
/// revision 3, part B): the app computes its own route today between the positions, rounded to 4 decimals. The app is
/// known by the artifact's exact module and name, never from a URL in the evidence.</summary>
public static class MapLinks
{
    public static MapApp? AppOf(ArtifactInfo a) => (a.Module, a.Name) switch
    {
        ("googleMapsGmm", "Google Maps Directions") or ("LEXIS_GoogleMapsGmm", "Google Maps Directions") => MapApp.Google,
        ("mapsSync", "Maps Sync") or ("LEXIS_MapsSync", "Maps Sync") => MapApp.Apple,
        _ => null,
    };

    public static string Name(MapApp app) => app == MapApp.Google ? "Google Maps" : "Apple Maps";

    /// <summary>The URL, its host, and how many positions it leaves out: the positions in route order through
    /// <see cref="OnlineRoutes.Sent"/>. Apple Maps opens a route on the web between two positions only (not with
    /// <c>waypoint</c>), so the positions between are left out. <paramref name="pts"/> holds at least two positions:
    /// the caller shows the link only then, as <c>MapView.EstimateAsync</c> estimates only then.</summary>
    public static (string Url, string Host, int LeftOut) For(MapApp app, IReadOnlyList<(double Lat, double Lon)> pts, RouteProfile profile)
    {
        var sent = OnlineRoutes.Sent(pts);
        if (app == MapApp.Apple)
        {
            var mode = profile switch { RouteProfile.Car => "driving", RouteProfile.Foot => "walking", _ => "cycling" };
            return ($"https://maps.apple.com/directions?source={sent[0]}&destination={sent[^1]}&mode={mode}", "maps.apple.com", pts.Count - 2);
        }
        var travel = profile switch { RouteProfile.Car => "driving", RouteProfile.Foot => "walking", _ => "bicycling" };
        var between = sent.Count > 2 ? "&waypoints=" + Uri.EscapeDataString(string.Join("|", sent.Skip(1).Take(sent.Count - 2))) : "";
        return ($"https://www.google.com/maps/dir/?api=1&origin={Uri.EscapeDataString(sent[0])}&destination={Uri.EscapeDataString(sent[^1])}{between}&travelmode={travel}",
            "www.google.com", 0);
    }
}
