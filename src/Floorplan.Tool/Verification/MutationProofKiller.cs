using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Precomputed Z3 proof context for fast, zero-emit contract and FSM mutation killing on a verified core method.
/// </summary>
internal sealed record CoreMutationProofContext(
    OverflowMode Overflow,
    IReadOnlyDictionary<string, ContractExpr> Constants,
    IReadOnlyList<ResolvedInvariant> Invariants);

/// <summary>
/// Builds mutated Roslyn compilations and runs fast Z3 contract/FSM proof checks to kill mutants
/// without needing an in-memory IL emit.
/// </summary>
internal static class MutationProofKiller
{
    public static CoreMutationProofContext? TryCreateContext(
        CSharpCompilation compilation,
        VerifiedMethodTarget target,
        OverflowMode? overflowOverride)
    {
        if (!target.IsCore || target.CoreBinding is null)
        {
            return null;
        }

        var parseIssues = new List<VerifyIssue>();
        Dictionary<string, ContractExpr>? constants = InvariantContractHelper.TryParseConstants(target.SpecFileName, target.Spec, parseIssues);
        if (constants is null)
        {
            return null;
        }

        List<ResolvedInvariant> invariants = InvariantContractHelper.ResolveAndValidateInvariants(
            compilation,
            target.CoreBinding.Type,
            target.SpecFileName,
            target.Spec,
            constants,
            parseIssues);
        OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
            target.Spec.Overflow,
            target.Spec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);
        return new CoreMutationProofContext(effectiveOverflow, constants, invariants);
    }

    public static bool IsKilledByProof(
        CSharpCompilation mutated,
        VerifiedMethodTarget target,
        CoreMutationProofContext ctx,
        Z3Solver solver)
    {
        Dictionary<string, CoreBinding> mutatedCores = CoreDiscovery.DiscoverFloorplanCores(mutated);
        if (!mutatedCores.TryGetValue(target.SpecFileName, out CoreBinding? mutatedCore))
        {
            return false;
        }

        (MethodDeclarationSyntax? mutatedMethod, SemanticModel? mutatedModel, IMethodSymbol? methodSymbol) =
            ResolveMutatedMethod(mutated, mutatedCore, target.SpecFunction);
        if (mutatedMethod is null || mutatedModel is null || methodSymbol is null)
        {
            return false;
        }

        var proofIssues = new List<VerifyIssue>();
        List<ResolvedInvariant> mutatedInvariants = ctx.Invariants.Count == 0
            ? []
            : InvariantContractHelper.ResolveAndValidateInvariants(
                mutated,
                mutatedCore.Type,
                target.SpecFileName,
                target.Spec,
                ctx.Constants,
                proofIssues);
        int ignoredCached = 0;
        _ = ContractProver.ProveContracts(
            mutated,
            target.SpecFileName,
            target.SpecFunction,
            methodSymbol,
            mutatedModel,
            mutatedMethod,
            ctx.Overflow,
            solver,
            proofIssues,
            ref ignoredCached,
            ctx.Constants,
            mutatedInvariants);

        if (proofIssues.Count > 0)
        {
            return true;
        }

        if (target.Spec.StateMachines.Count > 0)
        {
            int ignoredProved = 0;
            _ = FsmVerifier.VerifyStateMachines(mutated, target.SpecFileName, target.Spec, mutatedCore, ctx.Overflow, solver, proofIssues, ref ignoredProved, ref ignoredCached);
            foreach (SpecStateMachine fsm in target.Spec.StateMachines)
            {
                FsmTerminalVerifier.VerifyTerminalChecksForFsm(mutated, target.SpecFileName, fsm, mutatedCore, ctx.Overflow, solver, proofIssues, ref ignoredProved, ref ignoredCached);
            }

            return proofIssues.Count > 0;
        }

        return false;
    }

    public static bool IsEquivalentByProof(
        CSharpCompilation originalCompilation,
        CSharpCompilation mutatedCompilation,
        VerifiedMethodTarget target,
        CoreMutationProofContext ctx,
        Z3Solver solver)
    {
        SemanticModel origModel = originalCompilation.GetSemanticModel(target.MethodSyntax.SyntaxTree);
        if (origModel.GetDeclaredSymbol(target.MethodSyntax) is not IMethodSymbol origSymbol)
        {
            return false;
        }

        Dictionary<string, CoreBinding> mutatedCores = CoreDiscovery.DiscoverFloorplanCores(mutatedCompilation);
        if (!mutatedCores.TryGetValue(target.SpecFileName, out CoreBinding? mutatedCore))
        {
            return false;
        }

        (MethodDeclarationSyntax? mutatedMethod, SemanticModel? mutatedModel, IMethodSymbol? mutSymbol) =
            ResolveMutatedMethod(mutatedCompilation, mutatedCore, target.SpecFunction);
        if (mutatedMethod is null || mutatedModel is null || mutSymbol is null)
        {
            return false;
        }

        return MutationEquivalenceProver.IsSemanticallyEquivalent(
            originalCompilation,
            mutatedCompilation,
            target.SpecFileName,
            target.SpecFunction,
            origSymbol,
            origModel,
            target.MethodSyntax,
            mutSymbol,
            mutatedModel,
            mutatedMethod,
            ctx.Overflow,
            solver,
            ctx.Constants,
            ctx.Invariants);
    }

    private static (MethodDeclarationSyntax? Syntax, SemanticModel? Model, IMethodSymbol? Symbol) ResolveMutatedMethod(
        CSharpCompilation compilation,
        CoreBinding core,
        SpecFunction fn)
    {
        foreach (SyntaxReference syntaxRef in core.Type.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is TypeDeclarationSyntax decl)
            {
                MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(decl, fn);
                if (methodSyntax is not null)
                {
                    SemanticModel model = compilation.GetSemanticModel(decl.SyntaxTree);
                    if (model.GetDeclaredSymbol(methodSyntax) is IMethodSymbol symbol)
                    {
                        return (methodSyntax, model, symbol);
                    }
                }
            }
        }

        return (null, null, null);
    }
}
