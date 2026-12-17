namespace AleappReader.Core.Tests;

public class EngineCacheTests
{
    static readonly string Guid = new('a', 32);

    [Fact]
    public void Sweep_deletes_older_builds_and_left_unpacks_of_the_kept_families_only()
    {
        var root = Directory.CreateTempSubdirectory("engine-").FullName;
        try
        {
            string Make(string name)
            {
                var d = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
                File.WriteAllText(Path.Combine(d, "aleapp.exe"), "x");
                return d;
            }
            var keep = new[] { "3726db7", "ileapp-455978c" };
            foreach (var k in keep) Make(k);
            var old = new[] { "34590d9", "ileapp-4350eb3", $"3726db7.tmp-{Guid}", $"ileapp-455978c.tmp-{Guid}", $"347b636.del-{Guid}" }.Select(Make).ToList();
            var other = Make("notes");
            var fresh = Make("3726c35");
            Directory.SetCreationTimeUtc(fresh, DateTime.UtcNow.AddHours(1));

            Assert.Equal(0, EngineCache.Sweep(root, keep, DateTime.UtcNow.AddMinutes(1)));
            Assert.All(old, d => Assert.False(Directory.Exists(d)));
            Assert.All(keep, k => Assert.True(File.Exists(Path.Combine(root, k, "aleapp.exe"))));
            Assert.True(Directory.Exists(other));
            Assert.True(Directory.Exists(fresh)); // created after the sweep began: another LEXIS may be unpacking it
            Assert.Equal(["3726c35", "3726db7", "ileapp-455978c", "notes"], Directory.GetDirectories(root).Select(Path.GetFileName).Order());

            // a build carrying only ALEAPP leaves the iLEAPP folders to the builds that have it
            Make("ileapp-4350eb3");
            Assert.Equal(0, EngineCache.Sweep(root, ["3726db7"], DateTime.UtcNow.AddMinutes(1)));
            Assert.True(Directory.Exists(Path.Combine(root, "ileapp-4350eb3")));
            Assert.Equal(0, EngineCache.Sweep(Path.Combine(root, "missing"), keep, DateTime.UtcNow));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Sweep_leaves_whole_an_engine_folder_in_use()
    {
        var root = Directory.CreateTempSubdirectory("engine-").FullName;
        try
        {
            var busy = Directory.CreateDirectory(Path.Combine(root, "34590d9")).FullName;
            File.WriteAllText(Path.Combine(busy, "base_library.zip"), "x");
            Directory.CreateDirectory(Path.Combine(root, "3726db7"));
            using (new FileStream(Path.Combine(busy, "aleapp.exe"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
                Assert.Equal(1, EngineCache.Sweep(root, ["3726db7"], DateTime.UtcNow.AddMinutes(1)));
            Assert.True(File.Exists(Path.Combine(busy, "base_library.zip"))); // not half deleted
            Assert.Equal(0, EngineCache.Sweep(root, ["3726db7"], DateTime.UtcNow.AddMinutes(1)));
            Assert.False(Directory.Exists(busy));
        }
        finally { Directory.Delete(root, true); }
    }
}
