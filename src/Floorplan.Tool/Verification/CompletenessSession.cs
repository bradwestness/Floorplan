using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Accumulates branch-coverage and mutation-completeness metrics across verification scopes
/// and enforces aggregate percentage thresholds once all scopes complete.
/// </summary>
internal sealed class CompletenessSession(CompletenessOptions options)
{
    private readonly List<BranchPoint> _uncoveredBranches = [];
    private readonly List<MutantCandidate> _survivingMutants = [];
    private bool _branchCoverageRan;
    private int _branchesCovered;
    private int _branchesTotal;
    private bool _mutationRan;
    private int _mutantsKilled;
    private int _mutantsTotal;

    public int? BranchesCovered => _branchCoverageRan ? _branchesCovered : null;

    public int? BranchesTotal => _branchCoverageRan ? _branchesTotal : null;

    public int? MutantsKilled => _mutationRan ? _mutantsKilled : null;

    public int? MutantsTotal => _mutationRan ? _mutantsTotal : null;

    public void RunScope(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        List<VerifyIssue> issues)
    {
        if (options.CheckBranchCoverage)
        {
            BranchCoverageSummary branchSummary = BranchCoverageRunner.Measure(
                compilation,
                parsedSpecs,
                coreMap,
                shellMap,
                violatedTrees,
                functionFilter,
                issues);
            _branchCoverageRan = true;
            _branchesCovered += branchSummary.CoveredBranches;
            _branchesTotal += branchSummary.TotalBranches;
            _uncoveredBranches.AddRange(branchSummary.UncoveredBranches);
        }

        if (options.CheckMutations)
        {
            (MutationSummary mutationSummary, List<MutantCandidate> survivors) = MutationCompletenessRunner.Run(
                compilation,
                parsedSpecs,
                coreMap,
                shellMap,
                violatedTrees,
                overflowOverride,
                solver,
                functionFilter);
            _mutationRan = true;
            _mutantsKilled += mutationSummary.Killed;
            _mutantsTotal += mutationSummary.Total;
            _survivingMutants.AddRange(survivors);
        }
    }

    public void EnforceAggregateThresholds(List<VerifyIssue> issues)
    {
        if (_branchCoverageRan)
        {
            BranchCoverageRunner.EnforceAggregateThreshold(
                _branchesCovered,
                _branchesTotal,
                _uncoveredBranches,
                options,
                issues);
        }

        if (_mutationRan)
        {
            MutationCompletenessRunner.EnforceAggregateThreshold(
                _mutantsKilled,
                _mutantsTotal,
                _survivingMutants,
                options,
                issues);
        }
    }
}
