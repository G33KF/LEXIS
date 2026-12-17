using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>A vault that cannot be unlocked, with the examiner-facing reason. Public: the reader shows it even where the
/// unlock module (LE only) is absent.</summary>
public sealed class VaultException(string message) : Exception(message);

/// <summary>The app vaults LEXIS can unlock in-app, by their LEAPP artifact table names: the inventory
/// artifact (listed, gets the padlock) and its _key sibling (holds the material).</summary>
public static class VaultCatalog
{
    public sealed record Entry(string Inventory, string Key, string Label);
    public static readonly IReadOnlyList<Entry> All =
        [new("secretcalcphotovault", "secretcalcphotovault_key", "Secret Calculator Photo Vault")];
    public static Entry? ForInventory(string tableName) => All.FirstOrDefault(e => e.Inventory == tableName);
}

/// <summary>A display-time snapshot of the vault sidecar for one case: look up a decrypted item by its stable
/// encrypted-source path, or resolve a synthetic "v-" media ref to a MediaRef over the sidecar file. Loaded
/// once on the worker thread; holds no DB connection, so the UI thread never hits the sidecar. The LEAPP
/// output is never read here.</summary>
public sealed class VaultOverlay
{
    readonly VaultStore _store;
    readonly IReadOnlyDictionary<string, VaultItem> _byEnc;
    readonly Dictionary<string, VaultItem> _byRef;

    VaultOverlay(VaultStore store, IReadOnlyDictionary<string, VaultItem> items)
    {
        _store = store; _byEnc = items;
        _byRef = items.Values.ToDictionary(i => i.RefId, i => i, StringComparer.Ordinal);
    }

    public static VaultOverlay Load(CaseSession s)
    {
        var store = VaultStore.For(s);
        return new VaultOverlay(store, store.Items());
    }

    public bool Any => _byEnc.Count > 0;
    public VaultItem? ForEnc(string encPath) => _byEnc.TryGetValue(encPath, out var i) ? i : null;

    /// <summary>A MediaRef over the sidecar file for a synthetic "v-" ref, to render like any other media;
    /// null when the ref is not a vault ref or has no file on disk.</summary>
    public MediaRef? Resolve(string refId)
    {
        if (!refId.StartsWith(VaultStore.RefPrefix, StringComparison.Ordinal)
            || !_byRef.TryGetValue(refId, out var i) || i.FullPath(_store) is not { } full || !File.Exists(full))
            return null;
        return new MediaRef(i.RefId, Path.GetFileName(full), i.Mime, null, null, full, "", "LEXIS vault (decrypted)");
    }
}

/// <summary>Whether a vault inventory is fully unlocked by LEXIS: counts the encrypted rows in the (read-only,
/// unchanged) lava table and how many have a sidecar entry. Green iff there are encrypted files and every one
/// is covered; amber otherwise.</summary>
public static class VaultLockState
{
    public sealed record State(bool HasVault, int Total, int Unlocked)
    {
        public bool AllUnlocked => HasVault && Total > 0 && Unlocked >= Total;
    }

    public static State Of(CaseSession s, ArtifactInfo inventory, VaultOverlay overlay)
    {
        if (VaultCatalog.ForInventory(inventory.TableName) is null) return new State(false, 0, 0);
        using var con = s.OpenDb();
        return Of(con, inventory, overlay);
    }

    internal static State Of(SqliteConnection con, ArtifactInfo inventory, VaultOverlay overlay)
    {
        var cols = ArtifactQuery.ExistingColumns(con, inventory);
        int enc = EncColumn(cols);
        int total = 0, unlocked = 0;
        foreach (var r in ArtifactQuery.All(con, inventory, null, null, null))
            if (ValueFormatter.Format(r.Values[enc], cols[enc]) is { Length: > 0 } p)
            { total++; if (overlay.ForEnc(p) is not null) unlocked++; }
        return new State(true, total, unlocked);
    }

    /// <summary>Index of the "Encrypted Source" column, matched by header text (index-drift-proof).</summary>
    public static int EncColumn(IReadOnlyList<ColumnInfo> cols) =>
        cols.Select((c, i) => (c, i)).First(x => x.c.Display.Contains("Encrypted", StringComparison.OrdinalIgnoreCase)).i;
}
