using AleappReader.Core.Modules;
namespace AleappReader.Core.Tests;

public sealed class ModuleStoreTests
{
    [Fact] public void Beside_report_when_writable_non_zip()
    {
        var (db, media) = ModuleStore.Locate("vault", @"C:\case", @"C:\case\_reader_tags.db", hasPackage: false);
        Assert.Equal(Path.Combine(@"C:\case", "_reader_vault.db"), db);
        Assert.Equal(Path.Combine(@"C:\case", "_reader_vault"), media);
    }

    [Fact] public void Local_appdata_for_zip_or_unwritable()
    {
        var (db, media) = ModuleStore.Locate("vault", @"C:\case", @"C:\case\_reader_tags.db", hasPackage: true);
        Assert.StartsWith(TagStore.LocalFolder("vault"), db);
        Assert.Equal(db + "-media", media);
    }

    [Theory]
    [InlineData("vault")] [InlineData("secret-calc_2")]
    public void Valid_ids_pass(string id) => Assert.Equal(id, ModuleStore.Validate(id));

    [Theory]
    [InlineData("")] [InlineData("../evil")] [InlineData("Vault")] [InlineData("a b")]
    [InlineData("0123456789012345678901234567890123")]  // 34 chars
    public void Bad_ids_throw(string id) => Assert.Throws<ArgumentException>(() => ModuleStore.Validate(id));
}
