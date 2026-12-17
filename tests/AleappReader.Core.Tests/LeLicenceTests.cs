using System.Diagnostics;
using System.Security.Cryptography;
using AleappReader.Core;
using Xunit;

namespace AleappReader.Core.Tests;

/// <summary>Fixtures/le_vector: a licence signed by `LexisLicenze test-vector` with a throwaway key pair, never the real one.</summary>
public class LeLicenceTests
{
    static string Vector(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "le_vector", name));
    static LeLicence Sample() => LeLicence.Parse(Vector("licence.lexislicense"), Vector("le-public.pem"));

    [Fact]
    public void Licence_from_the_licence_program_verifies()
    {
        var l = Sample();
        Assert.Equal("Prova Àccentata", l.Holder);
        Assert.Equal(new DateOnly(2030, 1, 1), l.Expires);
    }

    [Fact]
    public void Altered_or_unknown_licences_are_refused()
    {
        var json = Vector("licence.lexislicense");
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse(json.Replace("Ente di prova", "Altro ente"), Vector("le-public.pem")));
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse(json.Replace("\"format\":2", "\"format\":9"), Vector("le-public.pem")));
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse("{}", Vector("le-public.pem")));
        // the modules are outside the signature: their names become file names, so only plain codes pass
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse(json.Replace("\"TEST_LE\":", "\"..\\\\x\":"), Vector("le-public.pem")));
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse("not json", Vector("le-public.pem")));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => LeLicence.Parse(json, other.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public void Expiry_is_inclusive_of_its_day()
    {
        var l = Sample();
        Assert.False(l.ExpiredOn(new DateOnly(2030, 1, 1)));
        Assert.True(l.ExpiredOn(new DateOnly(2030, 1, 2)));
        Assert.False((l with { Expires = null }).ExpiredOn(new DateOnly(2099, 1, 1)));
    }

    [Fact]
    public void Engine_gets_key_and_name_in_the_environment_only_while_valid_never_in_arguments()
    {
        var l = Sample();
        var psi = new ProcessStartInfo("x");
        LeLicence.AddTo(l, psi.Environment, new DateOnly(2029, 1, 1));
        Assert.Equal(l.ModuleKey, psi.Environment["LEXIS_LE_KEY"]);
        Assert.Equal($"{l.Id} ({l.Holder})", psi.Environment["LEXIS_LE_LICENSE"]);
        Assert.Equal(l.Modules["TEST_LE"], File.ReadAllBytes(Path.Combine(psi.Environment["LEXIS_LE_DIR"]!, "TEST_LE.lxp")));  // still sealed
        Assert.Empty(psi.ArgumentList);
        foreach (var (licence, day) in new[] { (l, new DateOnly(2031, 1, 1)), ((LeLicence?)null, new DateOnly(2029, 1, 1)) })
        {
            var inherited = new ProcessStartInfo("x");  // a key in LEXIS's own environment never reaches the engine
            inherited.Environment["LEXIS_LE_KEY"] = "inherited";
            inherited.Environment["LEXIS_LE_LICENSE"] = "inherited";
            inherited.Environment["LEXIS_LE_DIR"] = "inherited";
            LeLicence.AddTo(licence, inherited.Environment, day);
            Assert.False(inherited.Environment.ContainsKey("LEXIS_LE_KEY"));
            Assert.False(inherited.Environment.ContainsKey("LEXIS_LE_LICENSE"));
            Assert.False(inherited.Environment.ContainsKey("LEXIS_LE_DIR"));
        }
    }

    [Fact]
    public void Dates_are_gregorian_whatever_the_user_calendar()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("th-TH");  // Thai Buddhist calendar
            Assert.Equal(new DateOnly(2030, 1, 1), Sample().Expires);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Module_states_are_those_the_licence_carries_read_from_each_key_id()
    {
        var l = Sample();
        Assert.Equal([("TEST_LE", "unlocked")], LeLicence.ModuleStates(l, new DateOnly(2029, 1, 1)));
        Assert.Empty(LeLicence.ModuleStates(null));                              // no licence, no modules: they come with one
        // past its date the engine gets no key (AddTo), so the window must not say unlocked
        Assert.Equal([("TEST_LE", "expired")], LeLicence.ModuleStates(l, l.Expires!.Value.AddDays(1)));
        Assert.Equal([("TEST_LE", "unlocked")], LeLicence.ModuleStates(l, l.Expires!.Value));
        var foreign = l with { Modules = new Dictionary<string, byte[]> { ["B_LE"] = [.. "LXP1"u8, .. new byte[116]] } };
        Assert.Equal([("B_LE", "other key")], LeLicence.ModuleStates(foreign, new DateOnly(2029, 1, 1)));
    }

    [Fact]
    public void Title_and_reports_name_the_holder_of_the_licence_in_use()
    {
        var before = LeLicence.Current;
        try
        {
            LeLicence.Current = null;
            Assert.Equal("LEXIS", LeLicence.Title);
            Assert.Null(LeLicence.ReportLine);
            LeLicence.Current = Sample();
            Assert.Equal("LEXIS:LE - Lic. Prova Àccentata", LeLicence.Title);
            Assert.Equal("00000000-0000-4000-8000-000000000001 – Prova Àccentata, Ente di prova", LeLicence.ReportLine);
        }
        finally { LeLicence.Current = before; }
    }
}
