using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AleappReader.Core;

/// <summary>A personal LE licence, issued and signed by LEXIS-Licenze. It carries the reserved modules themselves, sealed
/// for it alone (its own key, a watermark naming it): they are never published with LEXIS. Same canonical form as
/// LexisLicenze.Licence (the shared test vector in Fixtures/le_vector keeps the two equal); the modules are outside it,
/// each signed on its own and bound to key_id.</summary>
public sealed record LeLicence(string Id, string Holder, string Organization, string? Email, DateOnly Issued, DateOnly? Expires,
    string KeyId, string ModuleKey)
{
    public const int Format = 2;
    static readonly JsonWriterOptions Compact = new() { Encoder = JavaScriptEncoder.Default };

    /// <summary>The sealed modules the licence carries, by code (LXP1 blobs).</summary>
    public IReadOnlyDictionary<string, byte[]> Modules { get; init; } = new Dictionary<string, byte[]>();

    /// <summary>The valid licence LEXIS holds (set at start and by the Plugins window); null: none.</summary>
    public static LeLicence? Current { get; set; }

    /// <summary>The window title and the reports name the holder of the licence in use.</summary>
    public static string Title => Current is { } l ? $"LEXIS:LE - Lic. {l.Holder}" : "LEXIS";

    /// <summary>For the reports: the LE licence of this LEXIS, or null without one.</summary>
    public static string? ReportLine => Current is { } l ? $"{l.Id} – {l.Holder}, {l.Organization}" : null;

    static readonly System.Text.RegularExpressions.Regex CodeName = new("^[A-Za-z0-9_]{1,64}$");

    internal static string EmbeddedPem()
    {
        using var s = typeof(LeLicence).Assembly.GetManifestResourceStream("le-public.pem")
            ?? throw new InvalidDataException("this LEXIS carries no licence key");
        return new StreamReader(s).ReadToEnd();
    }

    public bool ExpiredOn(DateOnly today) => Expires is { } e && today > e;

    /// <summary>The module key, the licence's name and the folder of its sealed modules for the engine (ExtractionRunner.Psi),
    /// only while it is valid. The environment, never the arguments: those are written to the log. Values LEXIS itself
    /// inherited are dropped first, so no licence, an expired one or a removed one never leaves the engine a key. The
    /// modules are written still sealed (the licence file holds them the same way).</summary>
    public static void AddTo(LeLicence? licence, IDictionary<string, string?> environment, DateOnly today)
    {
        environment.Remove("LEXIS_LE_KEY");
        environment.Remove("LEXIS_LE_LICENSE");
        environment.Remove("LEXIS_LE_DIR");
        if (licence is null || licence.ExpiredOn(today)) return;
        environment["LEXIS_LE_KEY"] = licence.ModuleKey;
        environment["LEXIS_LE_LICENSE"] = $"{licence.Id} ({licence.Holder})";
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LEXIS-LE", licence.KeyId)).FullName;
            foreach (var (code, blob) in licence.Modules) File.WriteAllBytes(Path.Combine(dir, code + ".lxp"), blob);
            environment["LEXIS_LE_DIR"] = dir;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }   // the engine then says the modules are missing
    }

    /// <summary>The reserved modules the licence carries and their state, read from the key id in each .lxp header:
    /// "unlocked", "expired" (the licence is past its date, so <see cref="AddTo"/> gives the engine no key) or "other key"
    /// (a module that is not this licence's). None without a licence: the modules come only with one.</summary>
    public static IReadOnlyList<(string Code, string State)> ModuleStates(LeLicence? licence, DateOnly? today = null)
    {
        if (licence is null) return [];
        var expired = licence.ExpiredOn(today ?? DateOnly.FromDateTime(DateTime.Today));
        return [.. licence.Modules.Select(m => (m.Key,
                m.Value.Length < 20 || !Convert.ToHexString(m.Value, 4, 16).Equals(licence.KeyId, StringComparison.OrdinalIgnoreCase) ? "other key"
                : expired ? "expired" : "unlocked"))
            .OrderBy(m => m.Item1, StringComparer.Ordinal)];
    }

    public byte[] Canonical()
    {
        var fields = new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["format"] = Format, ["id"] = Id, ["holder"] = Holder, ["organization"] = Organization,
            ["issued"] = Issued.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["key_id"] = KeyId, ["module_key"] = ModuleKey,
        };
        if (Email is { Length: > 0 }) fields["email"] = Email;
        if (Expires is { } e) fields["expires"] = e.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Compact))
        {
            w.WriteStartObject();
            foreach (var (k, v) in fields)
                if (v is int n) w.WriteNumber(k, n); else w.WriteString(k, (string)v);
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    public static LeLicence Parse(string json) => Parse(json, EmbeddedPem());

    /// <summary>The licence in json after checking its format and signature, or InvalidDataException with the reason.</summary>
    public static LeLicence Parse(string json, string publicPem)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string S(string k) => r.GetProperty(k).GetString() ?? throw new InvalidDataException($"{k} is empty");
            string? O(string k) => r.TryGetProperty(k, out var v) ? v.GetString() : null;
            if (r.GetProperty("format").GetInt32() != Format) throw new InvalidDataException("unknown licence format");
            var licence = new LeLicence(S("id"), S("holder"), S("organization"), O("email"),
                DateOnly.ParseExact(S("issued"), "yyyy-MM-dd", CultureInfo.InvariantCulture), O("expires") is { } e ? DateOnly.ParseExact(e, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
                S("key_id"), S("module_key"));
            if (licence.KeyId.Length != 32 || !licence.KeyId.All(char.IsAsciiHexDigit)) throw new InvalidDataException("key_id is not hexadecimal");  // a folder name in AddTo
            var modules = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (r.TryGetProperty("modules", out var m))
                foreach (var p in m.EnumerateObject())  // outside the signature: the names become file names
                    modules[CodeName.IsMatch(p.Name) ? p.Name : throw new InvalidDataException($"bad module name {p.Name}")]
                        = Convert.FromBase64String(p.Value.GetString() ?? "");
            licence = licence with { Modules = modules };
            using var key = ECDsa.Create();
            key.ImportFromPem(publicPem);
            if (!key.VerifyData(licence.Canonical(), Convert.FromBase64String(S("signature")), HashAlgorithmName.SHA256))
                throw new InvalidDataException("the signature does not match");
            return licence;
        }
        catch (Exception x) when (x is JsonException or KeyNotFoundException or FormatException or InvalidOperationException
                                      or ArgumentException or CryptographicException)
        {
            throw new InvalidDataException($"not a LEXIS licence ({x.Message})", x);
        }
    }
}
