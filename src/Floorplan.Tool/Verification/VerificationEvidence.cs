using System.Security.Cryptography;
using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Resolved effective permissions recorded inside <c>verifiedmark-report/0.3</c> <c>evidence[].effective_policy</c>.
/// </summary>
internal sealed record EffectivePermissionsEvidence(
    string Mode,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string>? Denied = null);

/// <summary>
/// Resolved effective verification policy recorded inside <c>verifiedmark-report/0.3</c> <c>evidence[]</c>.
/// </summary>
internal sealed record EffectivePolicyEvidence(
    EffectivePermissionsEvidence Permissions,
    string Overflow,
    IReadOnlyDictionary<string, string>? Limits = null);

/// <summary>
/// Optional executable artifact binding inside <c>verifiedmark-report/0.3</c> <c>evidence[].artifact</c>.
/// </summary>
internal sealed record ArtifactBindingEvidence(
    string Path,
    string Digest,
    string Abi);

/// <summary>
/// Per-subject federation evidence record emitted under <c>verifiedmark-report/0.3</c> <c>evidence[]</c>.
/// </summary>
internal sealed record VerificationEvidence(
    string Spec,
    string SpecDigest,
    string Core,
    string Profile,
    EffectivePolicyEvidence EffectivePolicy,
    IReadOnlyDictionary<string, string> CheckedInputs,
    bool Eligible,
    ArtifactBindingEvidence? Artifact = null);

/// <summary>
/// Parsed <c>effective_policy</c> extracted from a foreign <c>verifiedmark-report/0.3</c> evidence entry.
/// </summary>
internal sealed record ForeignEvidencePolicy(
    SpecPermissionMode PermissionMode,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Denied,
    OverflowMode Overflow)
{
    public static bool TryParseOverflowMode(string? value, out OverflowMode mode)
    {
        OverflowMode? parsed = value switch
        {
            "unbounded" => OverflowMode.Unbounded,
            "checked" => OverflowMode.Checked,
            "bv" => OverflowMode.BitVec,
            _ => null,
        };
        mode = parsed ?? OverflowMode.Unbounded;
        return parsed.HasValue;
    }

    public static bool TryParsePermissionMode(string? value, out SpecPermissionMode mode)
    {
        SpecPermissionMode? parsed = value switch
        {
            "only" => SpecPermissionMode.Only,
            "allow" => SpecPermissionMode.Allow,
            "deny" => SpecPermissionMode.Deny,
            "unspecified" => SpecPermissionMode.Unspecified,
            _ => null,
        };
        mode = parsed ?? SpecPermissionMode.Unspecified;
        return parsed.HasValue;
    }

    public static string FormatOverflow(OverflowMode mode) => mode switch
    {
        OverflowMode.Checked => "checked",
        OverflowMode.BitVec => "bv",
        _ => "unbounded",
    };

    public static bool IsValidProfileId(string value)
    {
        if (!value.StartsWith("verifiedmark-", StringComparison.Ordinal))
        {
            return false;
        }

        int slash = value.IndexOf('/', 13);
        if (slash <= 13 || slash >= value.Length - 1)
        {
            return false;
        }

        for (int i = 13; i < slash; i++)
        {
            char c = value[i];
            if (!(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        string ver = value[(slash + 1)..];
        int dot = ver.IndexOf('.', StringComparison.Ordinal);
        return dot > 0
            && dot < ver.Length - 1
            && ver.IndexOf('.', dot + 1) < 0
            && ver[..dot].All(static c => c is >= '0' and <= '9')
            && ver[(dot + 1)..].All(static c => c is >= '0' and <= '9');
    }

    public static string? InferExpectedProfilePrefix(string specPath)
    {
        string lower = specPath.ToLowerInvariant();
        if (lower.EndsWith(".rs.v.md", StringComparison.Ordinal))
        {
            return "verifiedmark-rust/";
        }

        if (lower.EndsWith(".trn.v.md", StringComparison.Ordinal) || lower.EndsWith(".wasm.v.md", StringComparison.Ordinal))
        {
            return "verifiedmark-wasm/";
        }

        if (lower.EndsWith(".py.v.md", StringComparison.Ordinal))
        {
            return "verifiedmark-python/";
        }

        if (lower.EndsWith(".go.v.md", StringComparison.Ordinal))
        {
            return "verifiedmark-go/";
        }

        if (lower.EndsWith(".ts.v.md", StringComparison.Ordinal) || lower.EndsWith(".js.v.md", StringComparison.Ordinal))
        {
            return "verifiedmark-ts/";
        }

        return lower.EndsWith(".cs.v.md", StringComparison.Ordinal) ? "verifiedmark-dotnet/" : null;
    }
}

/// <summary>
/// Mutable aggregate verification counters, diagnostics, and per-subject federation evidence for a single run.
/// </summary>
internal sealed class VerificationTotals(IReadOnlySet<string>? functionFilter)
{
    private readonly EvidenceSession _evidenceSession = new();

    public List<VerifyIssue> Issues { get; } = [];

    public HashSet<string> DeclaredFunctions { get; } = new(StringComparer.Ordinal);

    public HashSet<string>? MatchedFunctions { get; } = functionFilter is { Count: > 0 }
        ? new HashSet<string>(StringComparer.Ordinal)
        : null;

    public int SpecsChecked;
    public int Proved;
    public int Cached;
    public int ExampleRows;
    public int StateMachinesVerified;
    public int FuzzRuns;
    public int ScenariosPassed;
    public int SimulationsRun;
    public int UncheckedExports;
    public int StubChecksPassed;
    public int StubChecksTotal;

    public static OverflowMode ResolveEffectiveOverflow(FloorplanSpec spec, OverflowMode? overflowOverride)
    {
        return McpProtocolRules.ResolveEffectiveOverflow(
            spec.Overflow,
            spec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);
    }

    public void RunVacuityCheck(
        CSharpCompilation compilation,
        string specPath,
        FloorplanSpec spec,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        IReadOnlySet<string>? functionFilter)
    {
        coreMap.TryGetValue(specPath, out CoreBinding? core);
        shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shellTypes);
        if (core is null && (shellTypes is null || shellTypes.Count == 0))
        {
            return;
        }

        VacuityChecker.RunForSpec(
            compilation,
            Path.GetFileName(specPath),
            spec,
            core,
            shellTypes,
            ResolveEffectiveOverflow(spec, overflowOverride),
            solver,
            functionFilter,
            Issues,
            ref UncheckedExports,
            ref StubChecksPassed,
            ref StubChecksTotal,
            Path.GetDirectoryName(Path.GetFullPath(specPath)));
    }

    public void RecordSubjectEvidence(
        string specPath,
        string workspaceRoot,
        FloorplanSpec spec,
        OverflowMode? overflowOverride,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        bool isFullCoverageRun,
        bool hasViolatedDependency,
        int violatedTreeCount,
        bool specPassed)
    {
        _evidenceSession.Record(
            specPath,
            workspaceRoot,
            spec,
            overflowOverride,
            coreMap,
            shellMap,
            isFullCoverageRun,
            hasViolatedDependency,
            violatedTreeCount,
            specPassed);
    }

    public VerifyReport BuildReport(CompletenessSession completenessSession)
    {
        return _evidenceSession.BuildReport(
            SpecsChecked,
            Proved,
            ExampleRows,
            Issues,
            Cached,
            StateMachinesVerified,
            FuzzRuns,
            ScenariosPassed,
            SimulationsRun,
            UncheckedExports,
            StubChecksPassed,
            StubChecksTotal,
            completenessSession);
    }
}

/// <summary>
/// Accumulates per-subject SHA-256 digests and <see cref="VerificationEvidence"/> records across a verification run.
/// </summary>
internal sealed class EvidenceSession
{
    private readonly Dictionary<string, string> _digests = new(StringComparer.Ordinal);
    private readonly List<VerificationEvidence> _evidence = [];

    public IReadOnlyDictionary<string, string>? Digests => _digests.Count > 0 ? _digests : null;

    public void Record(
        string specPath,
        string workspaceRoot,
        FloorplanSpec spec,
        OverflowMode? overflowOverride,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        bool isFullCoverageRun,
        bool hasViolatedDependency,
        int violatedTreeCount,
        bool specPassed)
    {
        EvidenceBuilder.RecordSubjectEvidence(
            specPath,
            workspaceRoot,
            spec,
            overflowOverride,
            coreMap,
            shellMap,
            isFullCoverageRun,
            hasViolatedDependency,
            violatedTreeCount,
            specPassed,
            _digests,
            _evidence);
    }

    public VerifyReport BuildReport(
        int specsChecked,
        int proved,
        int exampleRows,
        IReadOnlyList<VerifyIssue> issues,
        int cached,
        int stateMachinesVerified,
        int fuzzRuns,
        int scenariosPassed,
        int simulationsRun,
        int uncheckedExports,
        int stubChecksPassed,
        int stubChecksTotal,
        CompletenessSession completenessSession)
    {
        bool passed = issues.Count == 0;
        return new VerifyReport(
            passed,
            specsChecked,
            proved,
            exampleRows,
            issues,
            cached,
            stateMachinesVerified,
            fuzzRuns,
            scenariosPassed,
            simulationsRun,
            completenessSession.BranchesCovered,
            completenessSession.BranchesTotal,
            completenessSession.MutantsKilled,
            completenessSession.MutantsTotal,
            Digests: _digests.Count > 0 ? _digests : null,
            Evidence: EvidenceBuilder.FinalizeEvidence(passed, _evidence),
            UncheckedExports: uncheckedExports,
            StubChecksPassed: stubChecksPassed,
            StubChecksTotal: stubChecksTotal);
    }
}

/// <summary>
/// Builds deterministic <see cref="VerificationEvidence"/> records and SHA-256 content digests
/// for verified specifications.
/// </summary>
internal static class EvidenceBuilder
{
    public static string ComputeSha256Digest(string filePath)
    {
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(filePath)));
    }

    public static string FormatRelativePath(string workspaceRoot, string filePath)
    {
        string fullRoot = Path.GetFullPath(workspaceRoot);
        string fullFile = Path.GetFullPath(filePath);
        if (SpecDiscovery.IsPathWithinDirectory(fullFile, fullRoot))
        {
            return Path.GetRelativePath(fullRoot, fullFile).Replace('\\', '/');
        }

        return Path.GetFileName(fullFile);
    }

    public static void RecordSubjectEvidence(
        string specPath,
        string workspaceRoot,
        FloorplanSpec spec,
        OverflowMode? overflowOverride,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        bool isFullCoverageRun,
        bool hasViolatedDependency,
        int violatedTreeCount,
        bool specPassed,
        Dictionary<string, string> digests,
        List<VerificationEvidence> evidence)
    {
        bool specEligible = isFullCoverageRun
            && !hasViolatedDependency
            && violatedTreeCount == 0
            && specPassed
            && spec.ExpectFailure is null
            && spec.DocumentKind != SpecDocumentKind.Tests;
        VerificationEvidence ev = BuildSubjectEvidence(specPath, workspaceRoot, spec, overflowOverride, coreMap, shellMap, specEligible);
        digests[ev.Spec] = ev.SpecDigest;
        evidence.Add(ev);
    }

    public static List<VerificationEvidence>? FinalizeEvidence(bool passed, List<VerificationEvidence> evidence)
    {
        if (evidence.Count == 0)
        {
            return null;
        }

        return passed ? evidence : evidence.Select(static e => e with { Eligible = false }).ToList();
    }

    public static VerificationEvidence BuildSubjectEvidence(
        string specPath,
        string workspaceRoot,
        FloorplanSpec spec,
        OverflowMode? overflowOverride,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        bool eligible)
    {
        string specRel = FormatRelativePath(workspaceRoot, specPath);
        string specDigest = ComputeSha256Digest(specPath);

        OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
            spec.Overflow,
            spec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);

        string overflowName = effectiveOverflow switch
        {
            OverflowMode.Checked => "checked",
            OverflowMode.BitVec => "bv",
            _ => "unbounded",
        };

        string permMode = spec.PermissionMode switch
        {
            SpecPermissionMode.Only => "only",
            SpecPermissionMode.Allow => "allow",
            SpecPermissionMode.Deny => "deny",
            _ => spec.Permissions.Count > 0 ? "only" : spec.DeniedPermissions.Count > 0 ? "deny" : "unspecified",
        };

        IReadOnlyList<string>? denied = spec.DeniedPermissions.Count > 0 ? [.. spec.DeniedPermissions] : null;
        var permissions = new EffectivePermissionsEvidence(permMode, [.. spec.Permissions], denied);
        var policy = new EffectivePolicyEvidence(permissions, overflowName);
        SortedDictionary<string, string> checkedInputs = CollectCheckedInputs(specPath, workspaceRoot, coreMap, shellMap);

        return new VerificationEvidence(
            Spec: specRel,
            SpecDigest: specDigest,
            Core: VerifiedMarkReportFormatter.CoreId,
            Profile: VerifiedMarkReportFormatter.ProfileId,
            EffectivePolicy: policy,
            CheckedInputs: checkedInputs,
            Eligible: eligible);
    }

    private static SortedDictionary<string, string> CollectCheckedInputs(
        string specPath,
        string workspaceRoot,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap)
    {
        var inputs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (coreMap.TryGetValue(specPath, out CoreBinding? core))
        {
            AddSymbolSourceFiles(core.Type, workspaceRoot, inputs);
        }
        else if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shells))
        {
            foreach (INamedTypeSymbol shell in shells)
            {
                AddSymbolSourceFiles(shell, workspaceRoot, inputs);
            }
        }

        return inputs;
    }

    private static void AddSymbolSourceFiles(
        INamedTypeSymbol symbol,
        string workspaceRoot,
        SortedDictionary<string, string> inputs)
    {
        foreach (Location location in symbol.Locations)
        {
            string? filePath = location.SourceTree?.FilePath;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                continue;
            }

            string rel = FormatRelativePath(workspaceRoot, filePath);
            if (!inputs.ContainsKey(rel))
            {
                inputs[rel] = ComputeSha256Digest(filePath);
            }
        }
    }
}
