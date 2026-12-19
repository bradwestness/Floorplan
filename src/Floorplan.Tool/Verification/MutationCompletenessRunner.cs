using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Evaluates specification completeness by applying deterministic syntax mutations to verified
/// <c>*.g.cs</c> methods and verifying that either Z3 proofs or concrete spec checks
/// (examples, <c>#### Fuzz</c>, <c>#### Scenario:</c>, <c>#### Simulate</c>, FSMs) kill every mutant.
/// </summary>
internal static class MutationCompletenessRunner
{
    private enum MutantOutcome
    {
        KilledByProof,
        KilledByTests,
        Survived,
        SkippedUncompilable,
        SkippedEquivalent,
    }

    public static (MutationSummary Summary, List<MutantCandidate> Survivors) Run(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter)
    {
        List<VerifiedMethodTarget> targets = CompletenessExecutionHelper.DiscoverTargets(
            compilation,
            parsedSpecs,
            coreMap,
            shellMap,
            violatedTrees,
            functionFilter);

        int killedByProof = 0;
        int killedByTests = 0;
        int skipped = 0;
        int equivalent = 0;
        var survivors = new List<MutantCandidate>();
        SyntaxTree[] trees = [.. compilation.SyntaxTrees];

        foreach (VerifiedMethodTarget target in targets)
        {
            EvaluateTarget(
                compilation,
                trees,
                target,
                overflowOverride,
                solver,
                ref killedByProof,
                ref killedByTests,
                ref skipped,
                ref equivalent,
                survivors);
        }

        return (new MutationSummary(killedByProof, killedByTests, survivors.Count, skipped, equivalent), survivors);
    }

    public static void EnforceAggregateThreshold(
        int killed,
        int total,
        IReadOnlyList<MutantCandidate> survivors,
        CompletenessOptions options,
        List<VerifyIssue> issues)
    {
        if (CompletenessRules.MeetsPercentageFloor(killed, total, options.MinMutationScorePercent))
        {
            return;
        }

        int actualPercent = CompletenessRules.ComputeWholePercent(killed, total);
        foreach (MutantCandidate survivor in survivors)
        {
            string fileName = Path.GetFileName(survivor.FilePath);
            issues.Add(new VerifyIssue(
                "mutation",
                survivor.SpecFileName,
                survivor.MethodName,
                $"Surviving {survivor.OperatorKind} mutant at {fileName}:{survivor.LineNumber} ('{survivor.OriginalCode}' -> '{survivor.MutatedCode}') passed all proofs and tests. Mutation score {killed}/{total} ({actualPercent}%) is below required {options.MinMutationScorePercent}%.",
                Expected: "mutant killed by contract proof or example/fuzz/scenario",
                Actual: $"{survivor.OriginalCode} -> {survivor.MutatedCode}"));
        }
    }

    private static void EvaluateTarget(
        CSharpCompilation compilation,
        SyntaxTree[] trees,
        VerifiedMethodTarget target,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        ref int killedByProof,
        ref int killedByTests,
        ref int skipped,
        ref int equivalent,
        List<MutantCandidate> survivors)
    {
        SyntaxTree tree = target.MethodSyntax.SyntaxTree;
        int treeIndex = Array.IndexOf(trees, tree);
        if (treeIndex < 0)
        {
            return;
        }

        SemanticModel model = target.CoreBinding?.Model ?? compilation.GetSemanticModel(tree);
        List<MutantCandidate> candidates = MutationSiteCollector.CollectForMethod(
            treeIndex,
            target.SpecFileName,
            target.TypeFullName,
            target.MethodSyntax,
            model);

        if (candidates.Count == 0)
        {
            return;
        }

        CoreMutationProofContext? proofCtx = MutationProofKiller.TryCreateContext(compilation, target, overflowOverride);
        foreach (MutantCandidate candidate in candidates)
        {
            MutantOutcome outcome = EvaluateMutant(compilation, tree, target, candidate, proofCtx, solver);
            RecordOutcome(outcome, candidate, ref killedByProof, ref killedByTests, ref skipped, ref equivalent, survivors);
        }
    }

    private static MutantOutcome EvaluateMutant(
        CSharpCompilation compilation,
        SyntaxTree originalTree,
        VerifiedMethodTarget target,
        MutantCandidate candidate,
        CoreMutationProofContext? proofCtx,
        Z3Solver solver)
    {
        if (!MutationSiteCollector.TryApplyMutation(compilation, originalTree, candidate, out CSharpCompilation? mutated)
            || mutated is null)
        {
            return MutantOutcome.SkippedUncompilable;
        }

        if (proofCtx is not null && MutationProofKiller.IsKilledByProof(mutated, target, proofCtx, solver))
        {
            return MutantOutcome.KilledByProof;
        }

        using var emitted = new EmittedCoreAssembly(mutated);
        if (!emitted.TryGetAssembly(out _, out _))
        {
            return MutantOutcome.SkippedUncompilable;
        }

        if (CompletenessExecutionHelper.RunConcreteChecks(mutated, emitted, target, stopOnFirstFailure: true))
        {
            return MutantOutcome.KilledByTests;
        }

        if (proofCtx is not null
            && MutationProofKiller.IsEquivalentByProof(compilation, mutated, target, proofCtx, solver))
        {
            return MutantOutcome.SkippedEquivalent;
        }

        return MutantOutcome.Survived;
    }

    private static void RecordOutcome(
        MutantOutcome outcome,
        MutantCandidate candidate,
        ref int killedByProof,
        ref int killedByTests,
        ref int skipped,
        ref int equivalent,
        List<MutantCandidate> survivors)
    {
        switch (outcome)
        {
            case MutantOutcome.KilledByProof:
                killedByProof++;
                break;
            case MutantOutcome.KilledByTests:
                killedByTests++;
                break;
            case MutantOutcome.Survived:
                survivors.Add(candidate);
                break;
            case MutantOutcome.SkippedUncompilable:
                skipped++;
                break;
            case MutantOutcome.SkippedEquivalent:
                equivalent++;
                break;
        }
    }
}
