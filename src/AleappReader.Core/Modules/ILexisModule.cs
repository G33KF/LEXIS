namespace AleappReader.Core.Modules;

/// <summary>How a module's code is run. Only Builtin is wired in scope A; Python/Exe/Self are the designed
/// external seam (a subprocess ModuleRunner, built when a real external module exists — see the spec).</summary>
public enum ModuleKind { Builtin, Python, Exe, Self }

/// <summary>Provenance / trust. Lexis = compiled into a LEXIS assembly, or (external seam) a file whose SHA-256
/// is in the exe's embedded-resource set. Custom = everything else: requires Settings.Plugins.CustomAllowed plus
/// a per-run SHA-256 confirmation. A manifest can never self-declare Lexis.</summary>
public enum ModuleTier { Lexis, Custom }

/// <summary>One argv/consent input a module declares (mirrors a script flag). Secret inputs are never persisted.</summary>
public sealed record ModuleInput(string Key, string Label, bool Required, bool Secret);

/// <summary>What a module is and how it is offered. Id is ^[a-z0-9_-]{1,32}$ (sidecar name). Name/Description are
/// examiner-facing (Loc keys). AppliesToTable is a quick filter (null = module decides in AppliesTo). The
/// ResultMarker/ResultField/OkExitCodes/Limit fields describe the stdout-sentinel external seam; Builtin leaves
/// them null/[0]/null.</summary>
public sealed record ModuleManifest(
    string Id, string Name, string Description, ModuleKind Kind, string? Entry,
    string? AppliesToTable, IReadOnlyList<ModuleInput> Inputs,
    string? ResultMarker, string? ResultField, IReadOnlyList<int> OkExitCodes, TimeSpan? Limit);

/// <summary>Everything a run gets: the case (evidence opened read-only), the node's artifact (null = case-level),
/// examiner-supplied inputs (secrets not persisted), and whether custom modules are allowed. The module reaches
/// its ONLY writable sink via ModuleStore.For(Session, Manifest.Id). Never a LEAPP file.</summary>
public sealed record ModuleContext(CaseSession Session, ArtifactInfo? Artifact,
    IReadOnlyDictionary<string, string> Inputs, bool AllowCustom);

public sealed record ModuleProgress(long? Total, long Done, string? Note);
public sealed record ModuleOutcome(bool Success, string? ResultSummary, int ExitCode);

/// <summary>An internal analysis module invoked on an open case (post-parse, on demand) — distinct from a LEAPP
/// artifact parser (extraction-time). Reads evidence read-only; writes only to its ModuleStore sidecar.</summary>
public interface ILexisModule
{
    ModuleManifest Manifest { get; }
    /// <summary>True when this module should be offered for this artifact in this case.</summary>
    bool AppliesTo(ArtifactInfo artifact, CaseSession session);
    Task<ModuleOutcome> RunAsync(ModuleContext ctx, IProgress<ModuleProgress> progress, CancellationToken ct);
}

/// <summary>The modules LEXIS knows. Builtins are compiled-in (tier Lexis). External/custom discovery is the
/// deferred seam; when added, those are tier Custom and gated. Pass a module list in tests.</summary>
public static class ModuleRegistry
{
    /// <summary>LEXIS modules (tier Lexis): those of the sealed assemblies the current LE licence opens (LeAssemblies).
    /// Read at each call, so a licence installed or removed in Tools > LE plugins counts at once.</summary>
    public static IReadOnlyList<ILexisModule> Builtins => LeAssemblies.Modules(LeLicence.Current, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>Modules offered for <paramref name="artifact"/> in this case.</summary>
    public static IEnumerable<ILexisModule> For(CaseSession session, ArtifactInfo? artifact,
        IEnumerable<ILexisModule>? modules = null) =>
        (modules ?? Builtins).Where(m => artifact is not null && m.AppliesTo(artifact, session));

    /// <summary>Trust tier. Scope A: the registry only holds compiled-in modules, so Lexis. The embedded-SHA /
    /// Custom classification ships with the external runner.</summary>
    public static ModuleTier TierOf(ILexisModule module) => ModuleTier.Lexis;
}
