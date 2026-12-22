using Floorplan.Spec;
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
        CompletenessOptions completeness = default,
        string? attestationsPath = null)
    {
        OverflowMode? overflowOverride = forceOverflowCheck ? OverflowMode.Checked : null;
        return VerifyTargetAsync(targetPath, solver, overflowOverride, completeness: completeness, attestationsPath: attestationsPath);
    }

    public static bool HasEligibleSpecs(string fullTarget) => SpecDiscovery.HasEligibleSpecs(fullTarget);

    public static string ResolveCompilationRootForFile(string fullFilePath) => SpecDiscovery.ResolveCompilationRootForFile(fullFilePath);

    public static async Task<VerifyReport> VerifyTargetAsync(
        string targetPath,
        Z3Solver solver,
        OverflowMode? overflowOverride = null,
        IReadOnlySet<string>? functionFilter = null,
        bool skipExamplesAndFsm = false,
        CompletenessOptions completeness = default,
        string? implementationPath = null,
        ulong? seedOverride = null,
        string? attestationsPath = null)
    {
        string fullTarget = Path.GetFullPath(targetPath);
        if (!SpecDiscovery.TryResolveTargets(fullTarget, targetPath, out List<VerificationScope>? scopes, out VerifyReport? discoveryError))
        {
            return discoveryError ?? new VerifyReport(false, 0, 0, 0, [new VerifyIssue("discover", targetPath, targetPath, $"Path not found: {fullTarget}")]);
        }

        string? fullImplPath = null;
        if (!string.IsNullOrWhiteSpace(implementationPath))
        {
            fullImplPath = Path.GetFullPath(implementationPath);
            if (!File.Exists(fullImplPath))
            {
                return new VerifyReport(false, 0, 0, 0, [new VerifyIssue("discover", targetPath, implementationPath, $"Implementation file not found: {fullImplPath}")]);
            }
        }

        var totals = new VerificationTotals(functionFilter);
        using ForeignAttestationStore? attestationStore = FederationVerifier.TryLoadAttestations(attestationsPath, totals.Issues);
        if (attestationStore is null)
        {
            return new VerifyReport(false, 0, 0, 0, totals.Issues);
        }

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
                fullTarget,
                fullImplPath,
                seedOverride,
                solver,
                overflowOverride,
                functionFilter,
                skipExamplesAndFsm,
                completeness,
                completenessSession,
                attestationStore,
                totals)
                .ConfigureAwait(false);
        }

        ScopeDiagnosticsHelper.ReportUnmatchedFunctions(fullTarget, totals.SpecsChecked, totals.DeclaredFunctions, functionFilter, totals.MatchedFunctions, totals.Issues);
        completenessSession.EnforceAggregateThresholds(totals.Issues);

        return totals.BuildReport(completenessSession);
    }

    private static async Task VerifyProjectNodeAsync(
        ProjectVerificationPlan plan,
        ProjectGraphNode node,
        string fullTarget,
        string? fullImplPath,
        ulong? seedOverride,
        Z3Solver solver,
        OverflowMode? overflowOverride,
        IReadOnlySet<string>? functionFilter,
        bool skipExamplesAndFsm,
        CompletenessOptions completeness,
        CompletenessSession completenessSession,
        ForeignAttestationStore attestationStore,
        VerificationTotals totals)
    {
        List<string> sourceFiles = SpecDiscovery.DiscoverProjectFiles(node.CompilationRoot, "*.cs");
        if (fullImplPath is not null && node.Scope is not null && !sourceFiles.Contains(fullImplPath, StringComparer.OrdinalIgnoreCase))
        {
            sourceFiles.Add(fullImplPath);
        }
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
        List<ExpectFailureRecord> expectFailureRecords = ExpectFailureEvaluator.Capture(parsedSpecs);
        totals.SpecsChecked += parsedSpecs.Count;
        string workspaceRoot = FederationVerifier.ResolveWorkspaceRoot(node.CompilationRoot, fullTarget);
        foreach ((_, FloorplanSpec spec) in parsedSpecs)
        {
            foreach (SpecFunction function in spec.Functions)
            {
                totals.DeclaredFunctions.Add(function.Name);
            }
        }

        var rejectedSpecPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        FederationVerifier.RemoveUnresolvedImports(parsedSpecs, workspaceRoot, totals.Issues, rejectedSpecPaths, attestationStore, overflowOverride);

        List<string> guardSpecFiles = SpecDiscovery.CollectGuardSpecFiles(scope.CompilationRoot, parsedSpecs);
        var generatorIssues = new List<VerifyIssue>();
        CSharpCompilation compilation = plan.CompileNode(node, sourceFiles, guardSpecFiles, generatorIssues);
        if (parsedSpecs.Count == 0)
        {
            FinalizeScope(plan, node, expectFailureRecords, violatedTrees: null, hasViolatedDependency, issuesBeforeScope, totals.Issues);
            return;
        }

        ScopeDiagnosticsHelper.AddRelevantGeneratorIssues(parsedSpecs, scope.IsScopedSubset, generatorIssues, totals.Issues);

        CoreDiscovery.PartitionByPurity(
            compilation,
            parsedSpecs,
            out Dictionary<string, CoreBinding> coreMap,
            out Dictionary<string, List<INamedTypeSymbol>> shellMap);
        ExpectFailureEvaluator.AttachBoundTypeFiles(expectFailureRecords, coreMap, shellMap);
        TopologyVerifier.RemoveInvalidTopologies(parsedSpecs, plan, node, compilation, coreMap, shellMap, rejectedSpecPaths, totals.Issues, workspaceRoot);
        if (parsedSpecs.Count == 0)
        {
            FinalizeScope(plan, node, expectFailureRecords, violatedTrees: null, hasViolatedDependency, issuesBeforeScope, totals.Issues);
            return;
        }

        HashSet<string>? allowedBoundaryTrees = scope.IsScopedSubset
            ? ScopeDiagnosticsHelper.CollectTargetTreePaths(compilation, parsedSpecs, coreMap, shellMap, scope.ScopedTargetDirectory)
            : null;
        HashSet<string>? targetSpecFileNames = scope.IsScopedSubset
            ? ScopeDiagnosticsHelper.CollectSpecFileNames(parsedSpecs)
            : null;
        HashSet<string> violatedTrees = await BoundaryCheckRunner
            .RunAsync(compilation, totals.Issues, allowedBoundaryTrees, guardSpecFiles, targetSpecFileNames)
            .ConfigureAwait(false);
        CoreDiscovery.MarkRejectedSpecTrees(compilation, rejectedSpecPaths, violatedTrees);
        CoreDiscovery.RemoveSpecsWithUnlistedExports(parsedSpecs, coreMap, shellMap, violatedTrees, rejectedSpecPaths, totals.Issues);

        VerifyScopeSpecs(
            compilation,
            parsedSpecs,
            coreMap,
            shellMap,
            violatedTrees,
            rejectedSpecPaths,
            hasViolatedDependency,
            overflowOverride,
            seedOverride,
            solver,
            functionFilter,
            skipExamplesAndFsm,
            attestationStore,
            workspaceRoot,
            totals);

        FinalizeScope(plan, node, expectFailureRecords, violatedTrees, hasViolatedDependency, issuesBeforeScope, totals.Issues);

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

    private static void VerifyScopeSpecs(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        HashSet<string> rejectedSpecPaths,
        bool hasViolatedDependency,
        OverflowMode? overflowOverride,
        ulong? seedOverride,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        bool skipExamplesAndFsm,
        ForeignAttestationStore attestationStore,
        string workspaceRoot,
        VerificationTotals totals)
    {
        bool isFullCoverageRun = !skipExamplesAndFsm && (functionFilter is null || functionFilter.Count == 0);
        using var emittedCore = new EmittedCoreAssembly(compilation);
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            int issuesBeforeSpec = totals.Issues.Count;
            VerifySingleSpec(
                compilation,
                specPath,
                spec,
                parsedSpecs,
                coreMap,
                shellMap,
                violatedTrees,
                rejectedSpecPaths,
                hasViolatedDependency,
                overflowOverride,
                seedOverride,
                solver,
                functionFilter,
                skipExamplesAndFsm,
                emittedCore,
                attestationStore,
                workspaceRoot,
                totals);

            if (!skipExamplesAndFsm
                && totals.Issues.Count == issuesBeforeSpec
                && !hasViolatedDependency
                && violatedTrees.Count == 0)
            {
                totals.RunVacuityCheck(
                    compilation,
                    specPath,
                    spec,
                    overflowOverride,
                    solver,
                    coreMap,
                    shellMap,
                    functionFilter);
            }

            totals.RecordSubjectEvidence(
                specPath,
                workspaceRoot,
                spec,
                overflowOverride,
                coreMap,
                shellMap,
                isFullCoverageRun,
                hasViolatedDependency,
                violatedTrees.Count,
                totals.Issues.Count == issuesBeforeSpec);
        }

        FederationVerifier.VerifyRefinements(
            compilation,
            parsedSpecs,
            coreMap,
            overflowOverride,
            solver,
            totals.Issues,
            ref totals.Proved,
            ref totals.Cached);
    }

    private static void VerifySingleSpec(
        CSharpCompilation compilation,
        string specPath,
        FloorplanSpec spec,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        HashSet<string> rejectedSpecPaths,
        bool hasViolatedDependency,
        OverflowMode? overflowOverride,
        ulong? seedOverride,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        bool skipExamplesAndFsm,
        EmittedCoreAssembly emittedCore,
        ForeignAttestationStore attestationStore,
        string workspaceRoot,
        VerificationTotals totals)
    {
        string specFileName = Path.GetFileName(specPath);

        if (FederationVerifier.HasPairedInterfaceArtifact(specPath, specFileName, spec, coreMap, shellMap, totals.Issues))
        {
            return;
        }

        if (spec.DocumentKind == SpecDocumentKind.Tests)
        {
            TestSuiteRunner.VerifyTestSpec(
                compilation,
                specPath,
                specFileName,
                spec,
                parsedSpecs,
                coreMap,
                shellMap,
                violatedTrees,
                rejectedSpecPaths,
                hasViolatedDependency,
                overflowOverride,
                seedOverride,
                solver,
                functionFilter,
                totals.MatchedFunctions,
                skipExamplesAndFsm,
                emittedCore,
                totals.Issues,
                ref totals.Proved,
                ref totals.Cached,
                ref totals.ExampleRows,
                ref totals.ScenariosPassed,
                ref totals.SimulationsRun);
            return;
        }

        if (!coreMap.TryGetValue(specPath, out CoreBinding? core))
        {
            if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shellTypes) && shellTypes.Count > 0)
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
                    ref totals.ExampleRows,
                    ref totals.FuzzRuns,
                    ref totals.ScenariosPassed,
                    ref totals.SimulationsRun,
                    hasViolatedDependency,
                    seedOverride,
                    specPath,
                    parsedSpecs,
                    coreMap,
                    shellMap,
                    workspaceRoot);
            }
            else
            {
                ShellSpecVerifier.VerifyUnboundSpec(compilation, specFileName, spec, totals.Issues);
            }

            return;
        }

        OverflowMode effectiveOverflow = VerificationTotals.ResolveEffectiveOverflow(spec, overflowOverride);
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
            suppressInProcessExecution: hasViolatedDependency || violatedTrees.Count > 0,
            emittedAssembly: emittedCore,
            workspaceSpecs: parsedSpecs,
            seedOverride: seedOverride,
            violatedTrees: violatedTrees,
            rejectedSpecPaths: rejectedSpecPaths,
            specPath: specPath,
            coreMap: coreMap,
            shellMap: shellMap,
            foreignImports: attestationStore.GetVerifiedForeignImports(specPath),
            workspaceRoot: workspaceRoot);
    }

    private static void FinalizeScope(
        ProjectVerificationPlan plan,
        ProjectGraphNode node,
        List<ExpectFailureRecord> expectFailureRecords,
        HashSet<string>? violatedTrees,
        bool hasViolatedDependency,
        int issuesBeforeScope,
        List<VerifyIssue> issues)
    {
        ExpectFailureEvaluator.Evaluate(expectFailureRecords, issues);
        bool scopeFailed = hasViolatedDependency
            || issues.Count > issuesBeforeScope
            || (violatedTrees is { Count: > 0 } && expectFailureRecords.Count == 0);
        plan.MarkViolated(node, scopeFailed);
    }
}
