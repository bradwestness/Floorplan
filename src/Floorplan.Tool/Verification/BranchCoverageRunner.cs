using System.Reflection;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Measures deterministic branch coverage across verified <c>*.g.cs</c> methods by executing
/// spec examples, <c>#### Fuzz</c>, <c>#### Scenario:</c>, and <c>#### Simulate</c> suites
/// against an in-memory Roslyn-instrumented compilation.
/// </summary>
internal static class BranchCoverageRunner
{
    public static BranchCoverageSummary Measure(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        IReadOnlySet<string>? functionFilter,
        List<VerifyIssue> issues)
    {
        List<VerifiedMethodTarget> targets = CompletenessExecutionHelper.DiscoverTargets(
            compilation,
            parsedSpecs,
            coreMap,
            shellMap,
            violatedTrees,
            functionFilter);

        Dictionary<SyntaxTree, Dictionary<TextSpan, InstrumentedMethodTarget>> targetsByTree = GroupByTree(targets);
        var branchPoints = new List<BranchPoint>();
        CSharpCompilation instrumented = BuildInstrumentedCompilation(compilation, targetsByTree, branchPoints);
        if (branchPoints.Count == 0)
        {
            return new BranchCoverageSummary(0, 0, []);
        }

        using var emitted = new EmittedCoreAssembly(instrumented);
        if (!emitted.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
        {
            issues.Add(new VerifyIssue(
                "branch-coverage",
                "(completeness)",
                "branch-coverage",
                $"Failed to emit instrumented assembly for branch coverage: {emitError}"));
            return new BranchCoverageSummary(0, branchPoints.Count, branchPoints);
        }

        foreach (VerifiedMethodTarget target in targets)
        {
            _ = CompletenessExecutionHelper.RunConcreteChecks(instrumented, emitted, target, stopOnFirstFailure: false);
        }

        bool[] hits = ReadHits(assembly, branchPoints.Count);
        var uncovered = new List<BranchPoint>();
        int covered = 0;
        foreach (BranchPoint bp in branchPoints)
        {
            if (bp.Id < hits.Length && hits[bp.Id])
            {
                covered++;
            }
            else
            {
                uncovered.Add(bp);
            }
        }

        return new BranchCoverageSummary(covered, branchPoints.Count, uncovered);
    }

    public static void EnforceAggregateThreshold(
        int covered,
        int total,
        IReadOnlyList<BranchPoint> uncovered,
        CompletenessOptions options,
        List<VerifyIssue> issues)
    {
        if (CompletenessRules.MeetsPercentageFloor(covered, total, options.MinBranchCoveragePercent))
        {
            return;
        }

        int actualPercent = CompletenessRules.ComputeWholePercent(covered, total);
        foreach (BranchPoint miss in uncovered)
        {
            string fileName = Path.GetFileName(miss.FilePath);
            issues.Add(new VerifyIssue(
                "branch-coverage",
                miss.SpecFileName,
                miss.MethodName,
                $"Uncovered {miss.Kind} branch at {fileName}:{miss.LineNumber} ('{miss.Snippet}'). Overall branch coverage {covered}/{total} ({actualPercent}%) is below required {options.MinBranchCoveragePercent}%.",
                Expected: $">= {options.MinBranchCoveragePercent}% branch coverage",
                Actual: $"{actualPercent}% ({covered}/{total}); uncovered {miss.Kind} at {fileName}:{miss.LineNumber}"));
        }
    }

    private static Dictionary<SyntaxTree, Dictionary<TextSpan, InstrumentedMethodTarget>> GroupByTree(
        List<VerifiedMethodTarget> targets)
    {
        var map = new Dictionary<SyntaxTree, Dictionary<TextSpan, InstrumentedMethodTarget>>();
        foreach (VerifiedMethodTarget target in targets)
        {
            SyntaxTree tree = target.MethodSyntax.SyntaxTree;
            if (!map.TryGetValue(tree, out Dictionary<TextSpan, InstrumentedMethodTarget>? bySpan))
            {
                bySpan = [];
                map[tree] = bySpan;
            }

            bySpan[target.MethodSyntax.Span] = new InstrumentedMethodTarget(
                target.SpecFileName,
                target.TypeFullName,
                target.SpecFunction.Name,
                target.MethodSyntax.Span);
        }

        return map;
    }

    private static CSharpCompilation BuildInstrumentedCompilation(
        CSharpCompilation original,
        Dictionary<SyntaxTree, Dictionary<TextSpan, InstrumentedMethodTarget>> targetsByTree,
        List<BranchPoint> branchPoints)
    {
        CSharpCompilation current = original;
        foreach ((SyntaxTree tree, Dictionary<TextSpan, InstrumentedMethodTarget> targets) in targetsByTree)
        {
            var rewriter = new BranchInstrumentationRewriter(targets, tree.FilePath, branchPoints);
            SyntaxNode rewrittenRoot = rewriter.Visit(tree.GetRoot());
            SyntaxTree newTree = tree.WithRootAndOptions(rewrittenRoot, tree.Options);
            current = current.ReplaceSyntaxTree(tree, newTree);
        }

        if (branchPoints.Count == 0)
        {
            return current;
        }

        CSharpParseOptions parseOptions = current.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions
            ?? CSharpParseOptions.Default;
        SyntaxTree trackerTree = CSharpSyntaxTree.ParseText(
            BranchInstrumentationRewriter.BuildTrackerSource(branchPoints.Count),
            parseOptions,
            path: "__FloorplanBranchTracker.g.cs");

        var diagOptions = new Dictionary<string, ReportDiagnostic>(current.Options.SpecificDiagnosticOptions, StringComparer.Ordinal)
        {
            ["CS8509"] = ReportDiagnostic.Suppress,
            ["CS8524"] = ReportDiagnostic.Suppress,
        };
        return current.WithOptions(current.Options.WithSpecificDiagnosticOptions(diagOptions)).AddSyntaxTrees(trackerTree);
    }

    private static bool[] ReadHits(Assembly assembly, int expectedCount)
    {
        Type? trackerType = assembly.GetType(BranchInstrumentationRewriter.TrackerTypeName);
        FieldInfo? field = trackerType?.GetField("Hits", BindingFlags.Public | BindingFlags.Static);
        return field?.GetValue(null) is bool[] hits ? hits : new bool[expectedCount];
    }
}
