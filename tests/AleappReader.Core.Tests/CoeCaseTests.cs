namespace AleappReader.Core.Tests;

public sealed class CoeCaseTests
{
    [Fact]
    public void Fixture_opens_with_seven_artifacts_shared_and_equal_media_files()
    {
        using var c = new CoeCase();
        using var s = CaseSession.Open(c.Report);
        Assert.Equal(new[] { "Call Logs", "Device Usage (logcat)", "GPS Points", "Gallery", "Netstats", "Notifications", "WhatsApp - Messages" },
            s.Manifest.Artifacts.Select(a => a.Name).Order(StringComparer.Ordinal));
        Assert.Equal(File.ReadAllBytes(Path.Combine(c.Report, "media", "aaa.jpg")), File.ReadAllBytes(Path.Combine(c.Report, "media", "bbb.jpg")));
        Assert.Equal("WhatsApp", CrossDevice.AppOf(s.Manifest.Artifacts.Single(a => a.TableName == "get_chat")));
        Assert.Equal(MacroCategories.Media, MacroCategories.Of(s.Manifest.Artifacts.Single(a => a.TableName == "get_gallery")));
        using var con = s.OpenDb();
        var media = new MediaResolver(s);
        Assert.Equal(Assert.Single(media.Resolve(con, "ref1")).FullPath, Assert.Single(media.Resolve(con, "ref3")).FullPath); // two refs, one file
    }
}
