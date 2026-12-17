using System.Security.Cryptography;
using AleappReader.Core;
using Xunit;

namespace AleappReader.Core.Tests;

/// <summary>The sealed C# modules open as the Python ones do: Fixtures/le_vector/TEST_LE.lxp is the vector of
/// test_lexis_protected.py (throwaway key pair), sealed by LexisLicenze around the text "VALUE = 42\n" with the licence's
/// watermark line in front; the vector licence carries the same blob.</summary>
public class LeAssembliesTests
{
    static string Dir(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "le_vector", name);
    static byte[] Blob => File.ReadAllBytes(Dir("TEST_LE.lxp"));
    static string Pem => File.ReadAllText(Dir("le-public.pem"));
    static LeLicence Licence => LeLicence.Parse(File.ReadAllText(Dir("licence.lexislicense")), Pem);

    [Fact]
    public void The_licence_key_opens_the_sealed_text() =>
        Assert.Equal("# LEXIS LE TEST_LE: licence 00000000-0000-4000-8000-000000000001, Prova Àccentata\nVALUE = 42\n", LeAssemblies.Open(Blob, "TEST_LE", Convert.FromBase64String(Licence.ModuleKey), Pem));

    [Fact]
    public void Another_key_code_signer_or_an_altered_blob_open_nothing()
    {
        var key = Convert.FromBase64String(Licence.ModuleKey);
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open(Blob, "TEST_LE", new byte[32], Pem));
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open(Blob, "OTHER_LE", key, Pem));
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open(Blob, "TEST_LE", new byte[5], Pem));
        var altered = Blob;
        altered[40] ^= 1;
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open(altered, "TEST_LE", key, Pem));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open(Blob, "TEST_LE", key, other.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<InvalidDataException>(() => LeAssemblies.Open([.. "LXP0"u8, .. Blob[4..]], "TEST_LE", key, Pem));
    }

    [Fact]
    public void No_licence_or_an_expired_one_offers_no_reserved_module()
    {
        Assert.Empty(LeAssemblies.Modules(null, new DateOnly(2027, 1, 1)));
        Assert.Empty(LeAssemblies.Modules(Licence, new DateOnly(2030, 1, 2)));   // the vector licence expires 2030-01-01
    }

    [Fact]
    public void A_licence_module_that_is_not_an_assembly_loads_nothing_and_throws_nothing()
    {
        Assert.Equal(Blob, Licence.Modules["TEST_LE"]);
        Assert.Empty(LeAssemblies.Modules(Licence, new DateOnly(2027, 1, 1)));   // TEST_LE is Python text: no C# module offered
    }
}
