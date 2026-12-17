using System.Text.Json;

namespace AleappReader.Core;

/// <summary>
/// The interface language: what LEXIS itself writes, looked up by its English text in an embedded
/// <c>lang/ui.&lt;code&gt;.json</c>; a missing entry shows the English. Never applied to what the LEAPP report holds
/// (artifact names, categories, columns, values), nor to anything stored, compared or sent to a model.
/// </summary>
public static class Loc
{
    /// <summary>The languages offered, each named in itself; English first, the default.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages =
        [("en", "English"), ("it", "Italiano"), ("de", "Deutsch"), ("fr", "Français")];

    static Dictionary<string, string> _map = [];

    /// <summary>The language in use: <c>en</c> until <see cref="Init"/> loads another.</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>Loads a language once, at startup; an unknown code or a missing dictionary leaves English.</summary>
    public static void Init(string? code)
    {
        (_map, Language) = ([], "en");
        if (code is null || code == "en" || !Languages.Any(l => l.Code == code)) return;
        using var s = typeof(Loc).Assembly.GetManifestResourceStream($"lang/ui.{code}.json");
        if (s is null) return;
        _map = JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
        Language = code;
    }

    /// <summary>The text in the interface language, else as written.</summary>
    public static string T(string en) => _map.TryGetValue(en, out var t) && t.Length > 0 ? t : en;

    /// <summary>The text in the interface language with its {0}… filled in.</summary>
    public static string T(string en, params object?[] args) => string.Format(T(en), args);

    /// <summary>A text that needs another translation in another place: looked up as "context|text".</summary>
    public static string Tc(string context, string en) =>
        _map.TryGetValue(context + "|" + en, out var t) && t.Length > 0 ? t : en;
}
