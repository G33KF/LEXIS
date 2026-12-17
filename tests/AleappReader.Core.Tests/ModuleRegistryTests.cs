using AleappReader.Core;
using AleappReader.Core.Modules;
namespace AleappReader.Core.Tests;

file sealed class FakeModule(string table) : ILexisModule
{
    public ModuleManifest Manifest { get; } = new("fake", "Fake", "", ModuleKind.Builtin, null, table,
        [], null, null, [0], null);
    public bool AppliesTo(ArtifactInfo a, CaseSession s) => a.TableName == table;
    public Task<ModuleOutcome> RunAsync(ModuleContext ctx, IProgress<ModuleProgress> p, CancellationToken ct)
        => Task.FromResult(new ModuleOutcome(true, "ok", 0));
}

public sealed class ModuleRegistryTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    [Fact] public void For_returns_applicable_omits_others()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var contacts = s.Manifest.Artifacts.Single(a => a.TableName == "get_contacts");
        var mods = new ILexisModule[] { new FakeModule("get_chat") };
        Assert.Single(ModuleRegistry.For(s, chat, mods));
        Assert.Empty(ModuleRegistry.For(s, contacts, mods));
        Assert.Empty(ModuleRegistry.For(s, null, mods));
    }

    [Fact] public void TierOf_builtin_is_lexis()
        => Assert.Equal(ModuleTier.Lexis, ModuleRegistry.TierOf(new FakeModule("x")));
}
