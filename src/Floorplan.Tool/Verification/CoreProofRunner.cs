using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Coordinates workspace loading, boundary analysis, Z3 contract proving, and concrete example execution.
/// </summary>
internal static class CoreProofRunner
{
    public static Task<VerifyReport> VerifyDirectoryAsync(
        string targetPath,
        Z3Solver solver,
        bool forceOverflowCheck = false)
    {
        OverflowMode? overflowOverride = forceOverflowCheck ? OverflowMode.Checked : null;
        return VerifyTargetAsync(targetPath, solver, overflowOverride);
    }

    public static bool HasEligibleSpecs(string fullTarget) => SpecDiscovery.HasEligibleSpecs(fullTarget);

    public static string ResolveCompilationRootForFile(string fullFilePath) => SpecDiscovery.ResolveCompilationRootForFile(fullFilePath);

    public static async Task<VerifyReport> VerifyTargetAsync(
        string targetPath,
        Z3Solver solver,
        OverflowMode? overflowOverride = null,
        IReadOnlySet<string>? functionFilter = null,
        bool skipExamplesAndFsm = false)
    {
        string fullTarget = Path.GetFullPath(targetPath);
        if (!SpecDiscovery.TryResolveTarget(fullTarget, targetPath, out string? compilationRoot, out List<string>? specFiles, out bool isSingleFile, out VerifyReport? discoveryError))
        {
            return discoveryError ?? new VerifyReport(false, 0, 0, 0, [new VerifyIssue("discover", targetPath, targetPath, $"Path not found: {fullTarget}")]);
        }

        var issues = new List<VerifyIssue>();
        Dictionary<string, FloorplanSpec> parsedSpecs = SpecDiscovery.ParseAllSpecs(specFiles, issues);
        List<string> sourceFiles = SpecDiscovery.DiscoverFiles(compilationRoot, "*.cs");
        List<string> guardSpecFiles = SpecDiscovery.CollectGuardSpecFiles(compilationRoot, parsedSpecs);
        var generatorIssues = new List<VerifyIssue>();
        CSharpCompilation compilation = WorkspaceLoader.BuildCompilation(sourceFiles, guardSpecFiles, generatorIssues);
        AddRelevantGeneratorIssues(parsedSpecs, isSingleFile, generatorIssues, issues);

        Dictionary<string, CoreBinding> coreMap = CoreDiscovery.DiscoverFloorplanCores(compilation);
        Dictionary<string, List<INamedTypeSymbol>> shellMap = CoreDiscovery.DiscoverFloorplanShells(compilation);
        HashSet<string>? allowedBoundaryTrees = isSingleFile
            ? CollectTargetTreePaths(parsedSpecs, coreMap, shellMap)
            : null;
        HashSet<string>? targetSpecFileNames = isSingleFile
            ? CollectSpecFileNames(parsedSpecs)
            : null;
        HashSet<string> violatedTrees = await BoundaryCheckRunner
            .RunAsync(compilation, issues, allowedBoundaryTrees, guardSpecFiles, targetSpecFileNames)
            .ConfigureAwait(false);

        int proved = 0;
        int cached = 0;
        int exampleRows = 0;
        int stateMachinesVerified = 0;
        int fuzzRuns = 0;
        var declaredFunctions = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? matchedFunctions = functionFilter is { Count: > 0 }
            ? new HashSet<string>(StringComparer.Ordinal)
            : null;

        using var emittedCore = new EmittedCoreAssembly(compilation);
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            foreach (SpecFunction fn in spec.Functions)
            {
                declaredFunctions.Add(fn.Name);
            }

            string specFileName = Path.GetFileName(specPath);
            if (!coreMap.TryGetValue(specFileName, out CoreBinding? core))
            {
                VerifyUnboundSpec(compilation, specFileName, spec, shellMap.ContainsKey(specFileName), issues);
                continue;
            }

            OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
                spec.Overflow,
                spec.HasExplicitOverflow,
                overflowOverride ?? OverflowMode.Unbounded,
                hasOverride: overflowOverride is not null);
            bool coreHasCapabilityViolation = CoreHasViolatedTree(core, violatedTrees);
            SpecCoreVerifier.VerifySpecAgainstCore(
                compilation,
                specFileName,
                spec,
                core,
                effectiveOverflow,
                solver,
                issues,
                ref proved,
                ref cached,
                ref exampleRows,
                ref stateMachinesVerified,
                ref fuzzRuns,
                functionFilter,
                matchedFunctions,
                skipExamplesAndFsm: skipExamplesAndFsm,
                suppressInProcessExecution: coreHasCapabilityViolation,
                emittedAssembly: emittedCore);
        }

        ReportUnmatchedFunctions(fullTarget, parsedSpecs, declaredFunctions, functionFilter, matchedFunctions, issues);

        return new VerifyReport(
            issues.Count == 0,
            parsedSpecs.Count,
            proved,
            exampleRows,
            issues,
            cached,
            stateMachinesVerified,
            fuzzRuns);
    }

    private static HashSet<string> CollectSpecFileNames(Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string specPath in parsedSpecs.Keys)
        {
            string fileName = Path.GetFileName(specPath);
            if (!string.IsNullOrEmpty(fileName))
            {
                names.Add(fileName);
            }
        }

        return names;
    }

    private static HashSet<string> CollectTargetTreePaths(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (string specPath in parsedSpecs.Keys)
        {
            string specFileName = Path.GetFileName(specPath);
            if (coreMap.TryGetValue(specFileName, out CoreBinding? core))
            {
                foreach (SyntaxReference syntaxRef in core.Type.DeclaringSyntaxReferences)
                {
                    paths.Add(syntaxRef.SyntaxTree.FilePath);
                }
            }

            if (shellMap.TryGetValue(specFileName, out List<INamedTypeSymbol>? shellTypes))
            {
                foreach (INamedTypeSymbol shellType in shellTypes)
                {
                    foreach (SyntaxReference syntaxRef in shellType.DeclaringSyntaxReferences)
                    {
                        paths.Add(syntaxRef.SyntaxTree.FilePath);
                    }
                }
            }
        }

        return paths;
    }

    private static bool CoreHasViolatedTree(CoreBinding core, HashSet<string> violatedTrees)
    {
        if (violatedTrees.Count == 0)
        {
            return false;
        }

        foreach (SyntaxReference syntaxRef in core.Type.DeclaringSyntaxReferences)
        {
            if (violatedTrees.Contains(syntaxRef.SyntaxTree.FilePath))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddRelevantGeneratorIssues(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        bool isSingleFile,
        List<VerifyIssue> generatorIssues,
        List<VerifyIssue> targetIssues)
    {
        if (generatorIssues.Count == 0)
        {
            return;
        }

        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string specPath in parsedSpecs.Keys)
        {
            string fileName = Path.GetFileName(specPath);
            if (!string.IsNullOrEmpty(fileName))
            {
                targetNames.Add(fileName);
            }
        }

        foreach (VerifyIssue issue in generatorIssues)
        {
            bool matchesTarget = targetNames.Contains(issue.Spec)
                || (string.Equals(issue.Spec, "<generator>", StringComparison.Ordinal)
                    && (!isSingleFile || targetNames.Any(n => issue.Message.Contains(n, StringComparison.OrdinalIgnoreCase))));
            if (matchesTarget)
            {
                targetIssues.Add(issue);
            }
        }
    }

    private static void ReportUnmatchedFunctions(
        string fullTarget,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        HashSet<string> declaredFunctions,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        List<VerifyIssue> issues)
    {
        if (functionFilter is not { Count: > 0 } || matchedFunctions is null || parsedSpecs.Count == 0)
        {
            return;
        }

        foreach (string requested in functionFilter.OrderBy(static n => n, StringComparer.Ordinal))
        {
            if (matchedFunctions.Contains(requested))
            {
                continue;
            }

            if (declaredFunctions.Contains(requested))
            {
                if (issues.Count == 0)
                {
                    issues.Add(new VerifyIssue(
                        "binding",
                        Path.GetFileName(fullTarget),
                        requested,
                        $"Function '{requested}' is declared in an interface, test, or unbound spec and has no [FloorplanCore] implementation to prove."));
                }
            }
            else
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    Path.GetFileName(fullTarget),
                    requested,
                    $"Function '{requested}' was not found in the target specification(s)."));
            }
        }
    }

    private static void VerifyUnboundSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        bool isBoundToShell,
        List<VerifyIssue> issues)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
        }

        if (spec.DocumentKind is SpecDocumentKind.Interface or SpecDocumentKind.Tests
            || (isBoundToShell && spec.Functions.Count == 0))
        {
            Dictionary<string, ContractExpr>? parsedConsts = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
            if (parsedConsts is not null)
            {
                _ = InvariantContractHelper.ResolveAndValidateInvariants(compilation, null, specFileName, spec, parsedConsts, issues);
            }

            return;
        }

        issues.Add(new VerifyIssue(
            "binding",
            specFileName,
            spec.Name,
            $"No [FloorplanCore(\"{specFileName}\")] implementation found for specification '{specFileName}'."));
    }
}
