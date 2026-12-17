using System.Text.Json;

namespace AleappReader.Core;

/// <summary>ALEAPP/iLEAPP 2026-11 file their artifacts under 30 generic categories (Messaging, Browsers, ...) instead of
/// one per app. The reader files them by app as before: the category the artifact had in the earlier version (by LAVA
/// table, then by module), else, under a category that version did not have, the app its name starts with
/// ("Signal - Stories"). A report made before the change already carries those categories and reads the same.
/// Resources/legacy_categories.json comes from tools/leapp/legacy_categories.py.</summary>
public static class LegacyCategories
{
    sealed record Core(Dictionary<string, string> Tables, Dictionary<string, string> Modules, HashSet<string> Groups);

    static readonly Lazy<Dictionary<string, Core>> _cores = new(() =>
    {
        using var s = typeof(LegacyCategories).Assembly.GetManifestResourceStream("legacy_categories.json")!;
        using var doc = JsonDocument.Parse(s);
        static Dictionary<string, string> Map(JsonElement e, string name, StringComparer cmp) =>
            e.GetProperty(name).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, cmp);
        return doc.RootElement.EnumerateObject().ToDictionary(c => c.Name, c => new Core(
            Map(c.Value, "tables", StringComparer.OrdinalIgnoreCase), Map(c.Value, "modules", StringComparer.Ordinal),
            c.Value.GetProperty("groups").EnumerateArray().Select(g => g.GetString()!).ToHashSet(StringComparer.Ordinal)));
    });

    /// <summary>The category the reader files the artifact under; core is "aleapp" or "ileapp" (null: as reported).</summary>
    public static string Of(string? leapp, string table, string module, string name, string category)
    {
        if (leapp is null || !_cores.Value.TryGetValue(leapp, out var core)) return category;
        if (core.Tables.TryGetValue(table, out var c) || core.Modules.TryGetValue(module, out c)) return c;
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        return core.Groups.Contains(category) && dash > 0 ? name[..dash].Trim() : category;
    }
}
