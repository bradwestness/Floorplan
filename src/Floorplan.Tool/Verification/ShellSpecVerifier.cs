using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Coordinates Faultline-backed <c>#### Scenario:</c> and <c>#### Simulate</c> verification for
/// <c>[FloorplanSpec]</c> specifications.
/// </summary>
internal static class ShellSpecVerifier
{
    public static void VerifyUnboundSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        List<VerifyIssue> issues)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
        }

        if (spec.DocumentKind == SpecDocumentKind.Interface
            || (spec.DocumentKind == SpecDocumentKind.Tests && spec.Functions.Count == 0))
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
            $"No [FloorplanSpec(\"{specFileName}\")] implementation found for specification '{specFileName}'."));
    }

    public static void VerifyShellSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        List<INamedTypeSymbol> shellTypes,
        HashSet<string> violatedTrees,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool skipExamplesAndFsm,
        EmittedCoreAssembly emittedCore,
        List<VerifyIssue> issues,
        ref int exampleRows,
        ref int fuzzRuns,
        ref int scenariosPassed,
        ref int simulationsRun,
        bool hasViolatedDependency = false,
        ulong? seedOverride = null,
        string? specPath = null,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs = null,
        IReadOnlyDictionary<string, CoreBinding>? coreMap = null,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>>? shellMap = null,
        string? workspaceRoot = null)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
        }

        Dictionary<string, ContractExpr>? parsedConsts = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
        if (parsedConsts is not null)
        {
            _ = InvariantContractHelper.ResolveAndValidateInvariants(compilation, null, specFileName, spec, parsedConsts, issues);
        }

        if (skipExamplesAndFsm)
        {
            return;
        }

        bool compilationHasViolation = violatedTrees.Count > 0 || hasViolatedDependency;
        string? specDirectory = string.IsNullOrWhiteSpace(specPath) ? null : Path.GetDirectoryName(Path.GetFullPath(specPath));
        foreach (SpecFunction fn in spec.Functions)
        {
            VerifyShellFunction(
                compilation,
                specFileName,
                specDirectory,
                spec,
                fn,
                shellTypes,
                functionFilter,
                matchedFunctions,
                compilationHasViolation,
                emittedCore,
                seedOverride,
                issues,
                ref exampleRows,
                ref fuzzRuns,
                ref scenariosPassed,
                ref simulationsRun);
        }

        if (!compilationHasViolation
            && spec.Sequences.Count > 0
            && specPath is not null
            && workspaceSpecs is not null
            && coreMap is not null
            && shellMap is not null)
        {
            SequenceRunner.RunAndRecordSequences(specPath, specFileName, spec, workspaceSpecs, coreMap, shellMap, emittedCore, seedOverride, issues, ref scenariosPassed, workspaceRoot);
        }
    }

    private static void VerifyShellFunction(
        CSharpCompilation compilation,
        string specFileName,
        string? specDirectory,
        FloorplanSpec spec,
        SpecFunction fn,
        List<INamedTypeSymbol> shellTypes,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool compilationHasViolation,
        EmittedCoreAssembly emittedCore,
        ulong? seedOverride,
        List<VerifyIssue> issues,
        ref int exampleRows,
        ref int fuzzRuns,
        ref int scenariosPassed,
        ref int simulationsRun)
    {
        bool hasExamples = (fn.Examples is not null && fn.Examples.Rows.Count > 0) || fn.Cases.Count > 0;
        bool hasFuzz = fn.FuzzProperties.Count > 0;
        bool hasScenariosOrSim = fn.Scenarios.Count > 0 || fn.Simulations.Count > 0;
        if ((functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            || (!hasExamples && !hasFuzz && !hasScenariosOrSim))
        {
            return;
        }

        matchedFunctions?.Add(fn.Name);
        List<INamedTypeSymbol> matchingShells = shellTypes.Where(t => HasMethodInHierarchy(t, fn.Name)).ToList();
        if (matchingShells.Count > 1)
        {
            issues.Add(new VerifyIssue(
                "binding",
                specFileName,
                fn.Name,
                $"Ambiguous [FloorplanSpec] binding for '{fn.Name}' in '{specFileName}': multiple types declare this method ({string.Join(", ", matchingShells.Select(static s => s.Name))})."));
            return;
        }

        INamedTypeSymbol targetShell = matchingShells.Count == 1 ? matchingShells[0] : shellTypes[0];
        if (compilationHasViolation)
        {
            return;
        }

        if (AmbientHostEscapeScanner.TryFindDirectAmbientHostEscape(compilation, targetShell, out string? escapeDetail))
        {
            issues.Add(new VerifyIssue(
                "capabilities",
                specFileName,
                fn.Name,
                $"Shell '{targetShell.Name}' directly invokes ambient host API '{escapeDetail}', which cannot run safely inside Floorplan's unrewritten virtual host. Inject Floorplan.Simulation capabilities (IFloorplanKeyValueStore, IFloorplanFileSystem, IFloorplanHttpClient, IFloorplanConsole, IFloorplanRandom, TimeProvider) instead."));
            return;
        }

        int beforeScenarios = issues.Count;
        string clrName = CompletenessMethodResolver.GetClrMetadataName(targetShell);
        if (hasExamples)
        {
            IReadOnlyList<ExampleFailure> exampleFailures = ExampleTableRunner.RunExamples(
                compilation,
                clrName,
                fn,
                out int rowsExecuted,
                spec.Constants,
                suppressExecution: false,
                emittedCore,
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

        if (hasFuzz)
        {
            IReadOnlyList<FuzzFailure> fuzzFailures = FuzzRunner.RunFuzzProperties(
                compilation,
                clrName,
                fn,
                spec.Constants,
                out int executed,
                emittedCore,
                seedOverride);
            fuzzRuns += executed;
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
        }

        RunScenariosForType(
            compilation,
            specFileName,
            clrName,
            spec,
            fn,
            issues,
            ref scenariosPassed,
            suppressInProcessExecution: false,
            emittedCore);

        if (issues.Count == beforeScenarios)
        {
            RunSimulationsForType(
                compilation,
                specFileName,
                clrName,
                spec,
                fn,
                issues,
                ref simulationsRun,
                suppressInProcessExecution: false,
                emittedCore,
                seedOverride);
        }
    }

    public static void RunScenariosAndSimulationsForType(
        CSharpCompilation compilation,
        string specFileName,
        string typeFullName,
        FloorplanSpec spec,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int scenariosPassed,
        ref int simulationsRun,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly,
        ulong? seedOverride = null)
    {
        if (suppressInProcessExecution)
        {
            return;
        }

        RunScenariosForType(compilation, specFileName, typeFullName, spec, fn, issues, ref scenariosPassed, false, emittedAssembly);
        RunSimulationsForType(compilation, specFileName, typeFullName, spec, fn, issues, ref simulationsRun, false, emittedAssembly, seedOverride);
    }

    public static void RunScenariosForType(
        CSharpCompilation compilation,
        string specFileName,
        string typeFullName,
        FloorplanSpec spec,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int scenariosPassed,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly)
    {
        if (suppressInProcessExecution || fn.Scenarios.Count == 0)
        {
            return;
        }

        IReadOnlyList<ScenarioFailure> scenarioFailures = ScenarioRunner.RunScenarios(
            compilation,
            typeFullName,
            fn,
            spec.Constants,
            out int executed,
            emittedAssembly,
            spec.Functions);
        foreach (ScenarioFailure failure in scenarioFailures)
        {
            issues.Add(new VerifyIssue(
                "scenario",
                specFileName,
                fn.Name,
                failure.Message,
                WitnessSeed: failure.Seed,
                Expected: failure.Expected,
                Actual: failure.Actual));
        }

        scenariosPassed += Math.Max(0, executed - scenarioFailures.Count);
    }

    public static void RunSimulationsForType(
        CSharpCompilation compilation,
        string specFileName,
        string typeFullName,
        FloorplanSpec spec,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int simulationsRun,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly,
        ulong? seedOverride = null)
    {
        if (suppressInProcessExecution || fn.Simulations.Count == 0)
        {
            return;
        }

        IReadOnlyList<SimulateFailure> simFailures = SimulateRunner.RunSimulations(
            compilation,
            typeFullName,
            fn,
            spec.Constants,
            out int seedsExecuted,
            emittedAssembly,
            seedOverride);
        foreach (SimulateFailure failure in simFailures)
        {
            issues.Add(new VerifyIssue(
                "simulate",
                specFileName,
                fn.Name,
                failure.Message,
                WitnessSeed: failure.Seed,
                Expected: failure.Expected,
                Actual: failure.Actual));
        }

        simulationsRun += seedsExecuted;
    }

    private static bool HasMethodInHierarchy(INamedTypeSymbol type, string methodName)
    {
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            if (cur.GetMembers(methodName).OfType<IMethodSymbol>().Any())
            {
                return true;
            }
        }

        return false;
    }
}
