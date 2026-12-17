namespace AleappReader.Core.Tests;

public sealed class VaultOverlayTests : IDisposable
{
    readonly VaultCase _c = new();
    public void Dispose() => _c.Dispose();

    [Fact] public void Catalog_knows_the_inventory_and_its_key()
    {
        var e = VaultCatalog.ForInventory("secretcalcphotovault");
        Assert.NotNull(e); Assert.Equal("secretcalcphotovault_key", e!.Key);
        Assert.Null(VaultCatalog.ForInventory("get_chat"));
    }

    [Fact] public void Lockstate_amber_before_unlock_green_after()
    {
        using var s = CaseSession.Open(_c.Report);
        var inv = s.Manifest.Artifacts.Single(a => a.TableName == "secretcalcphotovault");
        var before = VaultLockState.Of(s, inv, VaultOverlay.Load(s));
        Assert.True(before.HasVault); Assert.Equal(2, before.Total); Assert.Equal(0, before.Unlocked);
        Assert.False(before.AllUnlocked);

        var store = VaultStore.For(s);
        foreach (var enc in _c.EncPaths) store.SaveDecrypted(enc, [0xFF, 0xD8, 0xFF, 1], "image/jpeg");
        var after = VaultLockState.Of(s, inv, VaultOverlay.Load(s));
        Assert.True(after.AllUnlocked);
    }

    [Fact] public void Overlay_resolves_v_ref_to_sidecar_mediaref()
    {
        using var s = CaseSession.Open(_c.Report);
        var it = VaultStore.For(s).SaveDecrypted(_c.EncPaths[0], [0xFF, 0xD8, 0xFF, 1], "image/jpeg");
        var m = VaultOverlay.Load(s).Resolve(it.RefId);
        Assert.NotNull(m); Assert.True(m!.Exists); Assert.Equal("image/jpeg", m.MimeType);
        Assert.Null(VaultOverlay.Load(s).Resolve("x-deadbeef"));   // non-vault ref ignored
    }
}
