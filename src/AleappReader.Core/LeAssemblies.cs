using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AleappReader.Core.Modules;

namespace AleappReader.Core;

/// <summary>Reserved C# modules: an assembly built in the private tree and sealed, as base64 text, into each LE licence
/// (LexisLicenze), in the format of the Python reserved modules (lexis_common.unseal). The licence's own key opens and loads
/// it; without a licence, or with another key, an altered blob or another signer, nothing loads and no module is offered.</summary>
public static class LeAssemblies
{
    static readonly Dictionary<string, IReadOnlyList<ILexisModule>> Loaded = [];   // by code and key id

    /// <summary>The modules of the sealed assemblies <paramref name="licence"/> carries, each loaded once; none when the
    /// licence is missing or expired. The licence's Python modules are not assemblies and load nothing here.</summary>
    public static IReadOnlyList<ILexisModule> Modules(LeLicence? licence, DateOnly today)
    {
        if (licence is null || licence.ExpiredOn(today)) return [];
        var list = new List<ILexisModule>();
        foreach (var (code, blob) in licence.Modules)
            lock (Loaded)
            {
                if (!Loaded.TryGetValue($"{code}/{licence.KeyId}", out var modules))
                {
                    try { modules = Load(code, blob, licence); }
                    catch (InvalidDataException) { modules = []; }   // a Python module, another key or altered: see Tools > LE plugins
                    Loaded[$"{code}/{licence.KeyId}"] = modules;
                }
                list.AddRange(modules);
            }
        return list;
    }

    static IReadOnlyList<ILexisModule> Load(string code, byte[] blob, LeLicence licence)
    {
        byte[] key;
        try { key = Convert.FromBase64String(licence.ModuleKey); }
        catch (FormatException) { throw new InvalidDataException("the licence's module key is not base64"); }
        var text = Open(blob, code, key, LeLicence.EmbeddedPem());
        byte[] image;   // the watermark lines (#) name the licence; the rest is the assembly
        try { image = Convert.FromBase64String(string.Concat(text.Split('\n').Where(l => !l.StartsWith('#')))); }
        catch (FormatException) { throw new InvalidDataException($"{code} is not an assembly"); }
        var assembly = Assembly.Load(image);
        return [.. assembly.GetTypes().Where(t => typeof(ILexisModule).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })
            .Select(t => (ILexisModule)Activator.CreateInstance(t)!)];
    }

    /// <summary>The text sealed in <paramref name="blob"/> for <paramref name="code"/>: LXP1 | key id (16) | nonce (12) |
    /// ciphertext | GCM tag (16), associated data = header + code; the plaintext is a P-256 signature (r||s) of key id |
    /// code | 0 | text, then the text. InvalidDataException when the key, the blob or the signer is not the right one.</summary>
    public static string Open(byte[] blob, string code, byte[] moduleKey, string publicPem)
    {
        if (blob.Length < 32 + 64 + 16 || !blob.AsSpan(0, 4).SequenceEqual("LXP1"u8))
            throw new InvalidDataException("not a protected module");
        var plain = new byte[blob.Length - 48];
        try
        {
            using var gcm = new AesGcm(moduleKey, 16);
            byte[] associated = [.. blob[..32], .. Encoding.UTF8.GetBytes(code)];
            gcm.Decrypt(blob[20..32], blob[32..^16], blob[^16..], plain, associated);
        }
        catch (Exception x) when (x is CryptographicException or ArgumentException)
        {
            throw new InvalidDataException("sealed with another key, for another module, or altered", x);
        }
        using var signer = ECDsa.Create();
        signer.ImportFromPem(publicPem);
        byte[] signed = [.. blob[4..20], .. Encoding.UTF8.GetBytes(code), 0, .. plain[64..]];
        if (!signer.VerifyData(signed, plain[..64], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("not signed by the LEXIS key");
        return Encoding.UTF8.GetString(plain[64..]);
    }
}
