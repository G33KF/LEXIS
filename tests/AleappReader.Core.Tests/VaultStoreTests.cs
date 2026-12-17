namespace AleappReader.Core.Tests;

public sealed class VaultStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }
    VaultStore New() => new(Path.Combine(_dir, "_reader_vault.db"), Path.Combine(_dir, "_reader_vault"));

    [Fact] public void Items_empty_before_any_write_no_db_file()
    {
        var s = New();
        Assert.Empty(s.Items());
        Assert.False(File.Exists(s.Path));           // reading must not create the sidecar
    }

    [Fact] public void SaveDecrypted_writes_file_and_row_and_dedups()
    {
        var s = New();
        var enc = "data/data/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete/guid-1";
        var it = s.SaveDecrypted(enc, [0xFF, 0xD8, 0xFF, 1, 2, 3], "image/jpeg");
        Assert.Equal(VaultStore.Decrypted, it.Status);
        Assert.Equal("v-" + VaultStore.Hash(enc), it.RefId);
        Assert.True(File.Exists(it.FullPath(s)));
        Assert.EndsWith(".jpg", it.File);
        var again = s.SaveDecrypted(enc, [0xFF, 0xD8, 0xFF, 1, 2, 3], "image/jpeg");
        Assert.Equal(it.File, again.File);            // same bytes → same content-hash file
        Assert.Single(s.Items());
        Assert.Equal(enc, s.Items()[enc].EncPath);
    }

    [Fact] public void Unknown_mime_is_marked_unrecognized_bin()
    {
        var it = New().SaveDecrypted("e", [1, 2, 3, 4], null);
        Assert.Equal(VaultStore.Unrecognized, it.Status);
        Assert.EndsWith(".bin", it.File);
    }
}
