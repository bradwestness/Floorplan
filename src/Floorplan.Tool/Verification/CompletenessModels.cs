namespace Floorplan.Tool.Verification;

/// <summary>
/// Opt-in branch-coverage and mutation-completeness gates for <c>dotnet fp verify</c>.
/// </summary>
internal readonly record struct CompletenessOptions(
    bool CheckBranchCoverage = false,
    int MinBranchCoveragePercent = 100,
    bool CheckMutations = false,
    int MinMutationScorePercent = 100)
{
    public bool IsAnyEnabled => CheckBranchCoverage || CheckMutations;
}

/// <summary>
/// A single instrumented branch site discovered in a verified <c>*.g.cs</c> method.
/// </summary>
internal sealed record BranchPoint(
    int Id,
    string SpecFileName,
    string TypeFullName,
    string MethodName,
    string FilePath,
    int LineNumber,
    string Kind,
    string Snippet);

/// <summary>
/// Aggregated branch-coverage metrics across verified <c>*.g.cs</c> methods.
/// </summary>
internal sealed record BranchCoverageSummary(
    int CoveredBranches,
    int TotalBranches,
    IReadOnlyList<BranchPoint> UncoveredBranches);

/// <summary>
/// A single deterministic syntax mutation candidate in a verified <c>*.g.cs</c> method.
/// </summary>
internal sealed record MutantCandidate(
    string SpecFileName,
    string TypeFullName,
    string MethodName,
    string FilePath,
    int LineNumber,
    string OperatorKind,
    string OriginalCode,
    string MutatedCode,
    int SyntaxTreeIndex,
    Microsoft.CodeAnalysis.Text.TextSpan OriginalSpan,
    Microsoft.CodeAnalysis.CSharp.SyntaxKind OriginalKind,
    Microsoft.CodeAnalysis.SyntaxNode ReplacementNode);

/// <summary>
/// Aggregated mutation-completeness metrics across verified <c>*.g.cs</c> methods.
/// </summary>
internal sealed record MutationSummary(
    int KilledByProof,
    int KilledByTests,
    int Survived,
    int SkippedUncompilable,
    int SkippedEquivalent = 0)
{
    public int Killed => KilledByProof + KilledByTests;

    public int Total => Killed + Survived;
}
