using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Coordinates per-spec contract proving, constant/invariant checks, example table execution,
/// deterministic <c>#### Fuzz</c> execution, and Mermaid FSM + terminal-check verification.
/// </summary>
internal static class SpecCoreVerifier
{
    public static void VerifySpecAgainstCore(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached,
        ref int exampleRows,
        ref int stateMachinesVerified,
        ref int fuzzRuns,
        ref int scenariosPassed,
        ref int simulationsRun,
        IReadOnlySet<string>? functionFilter = null,
        HashSet<string>? matchedFunctions = null,
        bool skipExamplesAndFsm = false,
        bool suppressInProcessExecution = false,
        EmittedCoreAssembly? emittedAssembly = null,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs = null,
        ulong? seedOverride = null,
        IReadOnlySet<string>? violatedTrees = null,
        IReadOnlySet<string>? rejectedSpecPaths = null,
        string? specPath = null,
        IReadOnlyDictionary<string, CoreBinding>? coreMap = null,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>>? shellMap = null,
        IReadOnlyList<VerifiedForeignImport>? foreignImports = null,
        string? workspaceRoot = null)
    {
        if (functionFilter is { Count: > 0 } && !HasAnyMatchingFunction(spec.Functions, functionFilter))
        {
            return;
        }

        int issuesBeforeSpec = issues.Count;
        Dictionary<string, ContractExpr>? constants = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
        if (constants is null)
        {
            return;
        }

        List<ResolvedInvariant> invariants = InvariantContractHelper.ResolveAndValidateInvariants(
            compilation,
            core.Type,
            specFileName,
            spec,
            constants,
            issues);

        if (!suppressInProcessExecution
            && AmbientHostEscapeScanner.TryFindDirectAmbientHostEscape(compilation, core.Type, out string? escapeDetail))
        {
            issues.Add(new VerifyIssue(
                "capabilities",
                specFileName,
                core.Type.Name,
                $"Spec type '{core.Type.Name}' directly or transitively invokes ambient host API '{escapeDetail}', which cannot run safely inside Floorplan's in-process verifier."));
            suppressInProcessExecution = true;
        }

        List<SpecFunction> matchedFns = VerifyProofPhase(
            compilation,
            specFileName,
            spec,
            core,
            overflowMode,
            solver,
            constants,
            invariants,
            functionFilter,
            matchedFunctions,
            skipExamplesAndFsm,
            workspaceSpecs,
            violatedTrees,
            rejectedSpecPaths,
            foreignImports,
            issues,
            ref proved,
            ref cached,
            ref stateMachinesVerified);

        // Core §12 gate ordering: short-circuit concrete execution (scenario/simulate) when proof or FSM fails.
        if (skipExamplesAndFsm || issues.Count > issuesBeforeSpec)
        {
            return;
        }

        VerifyConcretePhase(
            compilation,
            specFileName,
            specPath,
            spec,
            core,
            matchedFns,
            suppressInProcessExecution,
            emittedAssembly,
            workspaceSpecs,
            coreMap,
            shellMap,
            workspaceRoot,
            seedOverride,
            issues,
            ref exampleRows,
            ref fuzzRuns,
            ref scenariosPassed,
            ref simulationsRun);
    }

    private static List<SpecFunction> VerifyProofPhase(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        OverflowMode overflowMode,
        Z3Solver solver,
        Dictionary<string, ContractExpr> constants,
        List<ResolvedInvariant> invariants,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool skipExamplesAndFsm,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs,
        IReadOnlySet<string>? violatedTrees,
        IReadOnlySet<string>? rejectedSpecPaths,
        IReadOnlyList<VerifiedForeignImport>? foreignImports,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached,
        ref int stateMachinesVerified)
    {
        List<SpecFunction> matchedFns = [];
        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            matchedFunctions?.Add(fn.Name);
            matchedFns.Add(fn);
            MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(
                compilation,
                core.Type,
                fn,
                out SemanticModel? methodModel,
                out IMethodSymbol? methodSymbol);

            if (methodSyntax is null || methodModel is null || methodSymbol is null)
            {
                methodSyntax = FindMethodSyntax(core.Syntax, fn.Name);
                methodModel = core.Model;
                methodSymbol = methodSyntax is not null ? core.Model.GetDeclaredSymbol(methodSyntax) : null;
            }

            if (methodSyntax is null || methodSymbol is null)
            {
                issues.Add(new VerifyIssue("signature", specFileName, fn.Name, $"Method '{fn.Name}' declared in '{specFileName}' was not found on '{core.Type.Name}'."));
                continue;
            }

            if (!ContractProver.CheckSignatureParity(specFileName, fn, methodSymbol, issues))
            {
                continue;
            }

            proved += ContractProver.ProveContracts(
                compilation,
                specFileName,
                fn,
                methodSymbol,
                methodModel,
                methodSyntax,
                overflowMode,
                solver,
                issues,
                ref cached,
                constants,
                invariants,
                workspaceSpecs,
                violatedTrees,
                rejectedSpecPaths,
                foreignImports);
        }

        if (!skipExamplesAndFsm && spec.StateMachines.Count > 0)
        {
            stateMachinesVerified += VerifyStateMachinesPerDiagram(
                compilation,
                specFileName,
                spec,
                core,
                overflowMode,
                solver,
                issues,
                ref proved,
                ref cached);
        }

        return matchedFns;
    }

    private static void VerifyConcretePhase(
        CSharpCompilation compilation,
        string specFileName,
        string? specPath,
        FloorplanSpec spec,
        CoreBinding core,
        List<SpecFunction> matchedFns,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs,
        IReadOnlyDictionary<string, CoreBinding>? coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>>? shellMap,
        string? workspaceRoot,
        ulong? seedOverride,
        List<VerifyIssue> issues,
        ref int exampleRows,
        ref int fuzzRuns,
        ref int scenariosPassed,
        ref int simulationsRun)
    {
        string? specDirectory = string.IsNullOrWhiteSpace(specPath) ? null : Path.GetDirectoryName(Path.GetFullPath(specPath));
        int issuesBeforeScenarios = issues.Count;
        foreach (SpecFunction fn in matchedFns)
        {
            RunExamplesFuzzAndScenarios(
                compilation,
                specFileName,
                specDirectory,
                spec,
                core,
                fn,
                issues,
                ref exampleRows,
                ref fuzzRuns,
                ref scenariosPassed,
                suppressInProcessExecution,
                emittedAssembly,
                seedOverride);
        }

        if (!suppressInProcessExecution
            && spec.Sequences.Count > 0
            && specPath is not null
            && emittedAssembly is not null
            && workspaceSpecs is not null
            && coreMap is not null
            && shellMap is not null)
        {
            SequenceRunner.RunAndRecordSequences(specPath, specFileName, spec, workspaceSpecs, coreMap, shellMap, emittedAssembly, seedOverride, issues, ref scenariosPassed, workspaceRoot);
        }

        if (issues.Count > issuesBeforeScenarios || suppressInProcessExecution)
        {
            return;
        }

        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(core.Type);
        foreach (SpecFunction fn in matchedFns)
        {
            ShellSpecVerifier.RunSimulationsForType(
                compilation,
                specFileName,
                typeFullName,
                spec,
                fn,
                issues,
                ref simulationsRun,
                suppressInProcessExecution: false,
                emittedAssembly,
                seedOverride);
        }
    }

    private static void RunExamplesFuzzAndScenarios(
        CSharpCompilation compilation,
        string specFileName,
        string? specDirectory,
        FloorplanSpec spec,
        CoreBinding core,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int exampleRows,
        ref int fuzzRuns,
        ref int scenariosPassed,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly,
        ulong? seedOverride = null)
    {
        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(core.Type);

        if ((fn.Examples is not null && fn.Examples.Rows.Count > 0) || fn.Cases.Count > 0)
        {
            IReadOnlyList<ExampleFailure> exampleFailures = ExampleTableRunner.RunExamples(
                compilation,
                typeFullName,
                fn,
                out int rowsExecuted,
                spec.Constants,
                suppressInProcessExecution,
                emittedAssembly,
                seedOverride,
                specDirectory);
            exampleRows += rowsExecuted;
            foreach (ExampleFailure failure in exampleFailures)
            {
                issues.Add(new VerifyIssue(
                    "examples",
                    specFileName,
                    fn.Name,
                    failure.Message,
                    Counterexample: failure.Inputs,
                    WitnessSeed: failure.Seed,
                    Expected: failure.Expected,
                    Actual: failure.Actual,
                    Line: failure.Line));
            }
        }

        if (!suppressInProcessExecution && fn.FuzzProperties.Count > 0)
        {
            IReadOnlyList<FuzzFailure> fuzzFailures = FuzzRunner.RunFuzzProperties(
                compilation,
                typeFullName,
                fn,
                spec.Constants,
                out int executed,
                emittedAssembly,
                seedOverride);
            foreach (FuzzFailure failure in fuzzFailures)
            {
                issues.Add(new VerifyIssue(
                    "fuzz",
                    specFileName,
                    fn.Name,
                    failure.Message,
                    Counterexample: failure.Inputs,
                    WitnessSeed: failure.Seed));
            }

            fuzzRuns += executed;
        }

        ShellSpecVerifier.RunScenariosForType(
            compilation,
            specFileName,
            typeFullName,
            spec,
            fn,
            issues,
            ref scenariosPassed,
            suppressInProcessExecution,
            emittedAssembly);
    }

    private static int VerifyStateMachinesPerDiagram(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached)
    {
        int verifiedCount = 0;
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            int beforeFsmIssues = issues.Count;
            FloorplanSpec singleFsmSpec = spec with { StateMachines = [fsm] };
            _ = FsmVerifier.VerifyStateMachines(
                compilation,
                specFileName,
                singleFsmSpec,
                core,
                overflowMode,
                solver,
                issues,
                ref proved,
                ref cached);

            FsmTerminalVerifier.VerifyTerminalChecksForFsm(
                compilation,
                specFileName,
                fsm,
                core,
                overflowMode,
                solver,
                issues,
                ref proved,
                ref cached);

            if (issues.Count == beforeFsmIssues)
            {
                verifiedCount++;
            }
        }

        return verifiedCount;
    }

    private static bool HasAnyMatchingFunction(IReadOnlyList<SpecFunction> functions, IReadOnlySet<string> filter)
    {
        foreach (SpecFunction fn in functions)
        {
            if (filter.Contains(fn.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodDeclarationSyntax? FindMethodSyntax(TypeDeclarationSyntax syntax, string methodName)
    {
        foreach (MemberDeclarationSyntax member in syntax.Members)
        {
            if (member is MethodDeclarationSyntax method && string.Equals(method.Identifier.Text, methodName, StringComparison.Ordinal))
            {
                return method;
            }
        }

        return null;
    }
}
