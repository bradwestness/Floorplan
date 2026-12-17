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
        bool forceOverflowCheck = false,
        CompletenessOptions completeness = default)
    {
        OverflowMode? overflowOverride = forceOverflowCheck ? OverflowMode.Checked : null;
        return VerifyTargetAsync(targetPath, solver, overflowOverride, completeness: completeness);
    }

    public static bool HasEligibleSpecs(string fullTarget) => SpecDiscovery.HasEligibleSpecs(fullTarget);

    public static string ResolveCompilationRootForFile(string fullFilePath) => SpecDiscovery.ResolveCompilationRootForFile(fullFilePath);

    public static async Task<VerifyReport> VerifyTargetAsync(
        string targetPath,
        Z3Solver solver,
        OverflowMode? overflowOverride = null,
        IReadOnlySet<string>? functionFilter = null,
        bool skipExamplesAndFsm = false,
        CompletenessOptions completeness = default)
    {
        string fullTarget = Path.GetFullPath(targetPath);
        if (!SpecDiscovery.TryResolveTargets(fullTarget, targetPath, out List<VerificationScope>? scopes, out VerifyReport? discoveryError))
        {
            return discoveryError ?? new VerifyReport(false, 0, 0, 0, [new VerifyIssue("discover", targetPath, targetPath, $"Path not found: {fullTarget}")]);
        }

        var totals = new VerificationTotals(functionFilter);
        ProjectVerificationPlan? plan = ProjectGraphLoader.BuildPlan(scopes, totals.Issues);
        if (plan is null)
        {
            return new VerifyReport(false, 0, 0, 0, totals.Issues);
        }

        var completenessSession = new CompletenessSession(completeness);
        foreach (ProjectGraphNode node in plan.OrderedProjects)
        {
            await VerifyProjectNodeAsync(
                plan,
                node,
                solver,
                overflowOverride,
                functionFilter,
                skipExamplesAndFsm,
                completeness,
                completenessSession,
                totals)
                .ConfigureAwait(false);
        }

        ReportUnmatchedFunctions(fullTarget, totals.SpecsChecked, totals.DeclaredFunctions, functionFilter, totals.MatchedFunctions, totals.Issues);
        completenessSession.EnforceAggregateThresholds(totals.Issues);

        return new VerifyReport(
            totals.Issues.Count == 0,
            totals.SpecsChecked,
            totals.Proved,
            totals.ExampleRows,
            totals.Issues,
            totals.Cached,
            totals.StateMachinesVerified,
            totals.FuzzRuns,
            totals.ScenariosPassed,
            totals.SimulationsRun,
            completenessSession.BranchesCovered,
            completenessSession.BranchesTotal,
            completenessSession.MutantsKilled,
            completenessSession.MutantsTotal);
    }

    private static async Task VerifyProjectNodeAsync(
        ProjectVerificationPlan plan,
        ProjectGraphNode node,
        Z3Solver solver,
        OverflowMode? overflowOverride,
        IReadOnlySet<string>? functionFilter,
        bool skipExamplesAndFsm,
        CompletenessOptions completeness,
        CompletenessSession completenessSession,
        VerificationTotals totals)
    {
        List<string> sourceFiles = SpecDiscovery.DiscoverProjectFiles(node.CompilationRoot, "*.cs");
        bool hasViolatedDependency = plan.HasViolatedDependency(node);
        if (node.Scope is not VerificationScope scope)
        {
            List<string> depGuardSpecs = SpecDiscovery.CollectGuardSpecFiles(node.CompilationRoot, new Dictionary<string, FloorplanSpec>(StringComparer.Ordinal));
            CSharpCompilation depCompilation = plan.CompileNode(node, sourceFiles, depGuardSpecs, generatorIssues: null);
            HashSet<string> depViolatedTrees = await BoundaryCheckRunner
                .RunAsync(depCompilation, totals.Issues, null, depGuardSpecs, null)
                .ConfigureAwait(false);
            if (hasViolatedDependency || depViolatedTrees.Count > 0)
            {
                plan.MarkViolated(node);
            }

            return;
        }

        int issuesBeforeScope = totals.Issues.Count;
        Dictionary<string, FloorplanSpec> parsedSpecs = SpecDiscovery.ParseAllSpecs(scope.SpecFiles, totals.Issues);
        totals.SpecsChecked += parsedSpecs.Count;
        List<string> guardSpecFiles = SpecDiscovery.CollectGuardSpecFiles(scope.CompilationRoot, parsedSpecs);
        var generatorIssues = new List<VerifyIssue>();
        CSharpCompilation compilation = plan.CompileNode(node, sourceFiles, guardSpecFiles, generatorIssues);
        AddRelevantGeneratorIssues(parsedSpecs, scope.IsScopedSubset, generatorIssues, totals.Issues);

        Dictionary<string, CoreBinding> coreMap = CoreDiscovery.DiscoverFloorplanCores(compilation);
        Dictionary<string, List<INamedTypeSymbol>> shellMap = CoreDiscovery.DiscoverFloorplanShells(compilation);
        HashSet<string>? allowedBoundaryTrees = scope.IsScopedSubset
            ? CollectTargetTreePaths(compilation, parsedSpecs, coreMap, shellMap, scope.ScopedTargetDirectory)
            : null;
        HashSet<string>? targetSpecFileNames = scope.IsScopedSubset
            ? CollectSpecFileNames(parsedSpecs)
            : null;
        HashSet<string> violatedTrees = await BoundaryCheckRunner
            .RunAsync(compilation, totals.Issues, allowedBoundaryTrees, guardSpecFiles, targetSpecFileNames)
            .ConfigureAwait(false);
        if (hasViolatedDependency || violatedTrees.Count > 0)
        {
            plan.MarkViolated(node);
        }

        using var emittedCore = new EmittedCoreAssembly(compilation);
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            foreach (SpecFunction fn in spec.Functions)
            {
                totals.DeclaredFunctions.Add(fn.Name);
            }

            string specFileName = Path.GetFileName(specPath);
            if (!coreMap.TryGetValue(specFileName, out CoreBinding? core))
            {
                if (shellMap.TryGetValue(specFileName, out List<INamedTypeSymbol>? shellTypes) && shellTypes.Count > 0)
                {
                    ShellSpecVerifier.VerifyShellSpec(
                        compilation,
                        specFileName,
                        spec,
                        shellTypes,
                        violatedTrees,
                        functionFilter,
                        totals.MatchedFunctions,
                        skipExamplesAndFsm,
                        emittedCore,
                        totals.Issues,
                        ref totals.ScenariosPassed,
                        ref totals.SimulationsRun,
                        hasViolatedDependency);
                }
                else
                {
                    ShellSpecVerifier.VerifyUnboundSpec(compilation, specFileName, spec, totals.Issues);
                }

                continue;
            }

            OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
                spec.Overflow,
                spec.HasExplicitOverflow,
                overflowOverride ?? OverflowMode.Unbounded,
                hasOverride: overflowOverride is not null);
            bool coreHasCapabilityViolation = hasViolatedDependency || CoreHasViolatedTree(core, violatedTrees);
            SpecCoreVerifier.VerifySpecAgainstCore(
                compilation,
                specFileName,
                spec,
                core,
                effectiveOverflow,
                solver,
                totals.Issues,
                ref totals.Proved,
                ref totals.Cached,
                ref totals.ExampleRows,
                ref totals.StateMachinesVerified,
                ref totals.FuzzRuns,
                ref totals.ScenariosPassed,
                ref totals.SimulationsRun,
                functionFilter,
                totals.MatchedFunctions,
                skipExamplesAndFsm: skipExamplesAndFsm,
                suppressInProcessExecution: coreHasCapabilityViolation,
                emittedAssembly: emittedCore);
        }

        if (!skipExamplesAndFsm && completeness.IsAnyEnabled && !hasViolatedDependency && totals.Issues.Count == issuesBeforeScope)
        {
            completenessSession.RunScope(
                compilation,
                parsedSpecs,
                coreMap,
                shellMap,
                violatedTrees,
                overflowOverride,
                solver,
                functionFilter,
                totals.Issues);
        }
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
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        string? scopedTargetDirectory)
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

        if (!string.IsNullOrEmpty(scopedTargetDirectory))
        {
            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                if (!string.IsNullOrWhiteSpace(tree.FilePath)
                    && SpecDiscovery.IsPathWithinDirectory(tree.FilePath, scopedTargetDirectory))
                {
                    paths.Add(tree.FilePath);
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
        int specsChecked,
        HashSet<string> declaredFunctions,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        List<VerifyIssue> issues)
    {
        if (functionFilter is not { Count: > 0 } || matchedFunctions is null || specsChecked == 0)
        {
            return;
        }

        string targetLabel = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullTarget));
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
                        targetLabel,
                        requested,
                        $"Function '{requested}' is declared in an interface, test, or unbound spec and has no [FloorplanCore] implementation to prove."));
                }
            }
            else
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    targetLabel,
                    requested,
                    $"Function '{requested}' was not found in the target specification(s)."));
            }
        }
    }

    private sealed class VerificationTotals(IReadOnlySet<string>? functionFilter)
    {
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
    }
}
