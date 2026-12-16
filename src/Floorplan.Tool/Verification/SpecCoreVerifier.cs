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
        IReadOnlySet<string>? functionFilter = null,
        HashSet<string>? matchedFunctions = null,
        bool skipExamplesAndFsm = false,
        bool suppressInProcessExecution = false)
    {
        if (functionFilter is { Count: > 0 } && !spec.Functions.Any(f => functionFilter.Contains(f.Name)))
        {
            return;
        }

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

        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            matchedFunctions?.Add(fn.Name);
            MethodDeclarationSyntax? methodSyntax = core.Syntax.Members
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => string.Equals(m.Identifier.Text, fn.Name, StringComparison.Ordinal));

            if (methodSyntax is null || core.Model.GetDeclaredSymbol(methodSyntax) is not IMethodSymbol methodSymbol)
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
                core.Model,
                methodSyntax,
                overflowMode,
                solver,
                issues,
                ref cached,
                constants,
                invariants);

            if (!skipExamplesAndFsm)
            {
                RunExamplesAndFuzz(compilation, specFileName, spec, core, fn, issues, ref exampleRows, suppressInProcessExecution);
            }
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
    }

    private static void RunExamplesAndFuzz(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int exampleRows,
        bool suppressInProcessExecution)
    {
        string typeFullName = core.Type.ToDisplayString();

        if (fn.Examples is not null && fn.Examples.Rows.Count > 0)
        {
            exampleRows += fn.Examples.Rows.Count;
            foreach (string failure in ExampleTableRunner.RunExamples(compilation, typeFullName, fn, spec.Constants, suppressInProcessExecution))
            {
                issues.Add(new VerifyIssue("examples", specFileName, fn.Name, failure));
            }
        }

        if (!suppressInProcessExecution && fn.FuzzProperties.Count > 0)
        {
            foreach (string failure in FuzzRunner.RunFuzzProperties(compilation, typeFullName, fn, spec.Constants))
            {
                issues.Add(new VerifyIssue("fuzz", specFileName, fn.Name, failure));
            }
        }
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

            if (fsm.TerminalCheckMethod is not null)
            {
                List<FsmMethodBinding> bindings = FsmBindingResolver.ResolveBindings(specFileName, fsm, core, []);
                HashSet<INamedTypeSymbol> checkedEnums = new(SymbolEqualityComparer.Default);
                foreach (FsmMethodBinding binding in bindings)
                {
                    if (!checkedEnums.Add(binding.StateEnum))
                    {
                        continue;
                    }

                    FsmEnumMap? stateMap = FsmEnumValidator.TryBuildEnumMap(specFileName, binding.Method.Name, binding.StateEnum, []);
                    if (stateMap is not null && FsmEnumValidator.ValidateStateEnumCompleteness(specFileName, binding.Method.Name, fsm, stateMap, []))
                    {
                        FsmTerminalVerifier.VerifyTerminalCheck(
                            compilation,
                            specFileName,
                            fsm,
                            core,
                            binding.StateEnum,
                            stateMap,
                            overflowMode,
                            solver,
                            issues,
                            ref proved,
                            ref cached);
                    }
                }
            }

            if (issues.Count == beforeFsmIssues)
            {
                verifiedCount++;
            }
        }

        return verifiedCount;
    }
}
