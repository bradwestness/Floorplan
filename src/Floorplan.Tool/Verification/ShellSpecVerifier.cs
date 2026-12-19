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
        ref int scenariosPassed,
        ref int simulationsRun,
        bool hasViolatedDependency = false,
        ulong? seedOverride = null)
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

        if (skipExamplesAndFsm || spec.Functions.Count == 0)
        {
            return;
        }

        bool compilationHasViolation = violatedTrees.Count > 0 || hasViolatedDependency;
        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            if (fn.Scenarios.Count == 0 && fn.Simulations.Count == 0)
            {
                continue;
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
                continue;
            }

            INamedTypeSymbol targetShell = matchingShells.Count == 1 ? matchingShells[0] : shellTypes[0];
            if (compilationHasViolation)
            {
                continue;
            }

            if (AmbientHostEscapeScanner.TryFindDirectAmbientHostEscape(compilation, targetShell, out string? escapeDetail))
            {
                issues.Add(new VerifyIssue(
                    "capabilities",
                    specFileName,
                    fn.Name,
                    $"Shell '{targetShell.Name}' directly invokes ambient host API '{escapeDetail}', which cannot run safely inside Floorplan's unrewritten virtual host. Inject Floorplan.Simulation capabilities (IFloorplanKeyValueStore, IFloorplanFileSystem, IFloorplanHttpClient, IFloorplanConsole, IFloorplanRandom, TimeProvider) instead."));
                continue;
            }

            RunScenariosAndSimulationsForType(
                compilation,
                specFileName,
                CompletenessMethodResolver.GetClrMetadataName(targetShell),
                spec,
                fn,
                issues,
                ref scenariosPassed,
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

        if (fn.Scenarios.Count > 0)
        {
            IReadOnlyList<ScenarioFailure> scenarioFailures = ScenarioRunner.RunScenarios(
                compilation,
                typeFullName,
                fn,
                spec.Constants,
                out int executed,
                emittedAssembly);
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

        if (fn.Simulations.Count > 0)
        {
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
