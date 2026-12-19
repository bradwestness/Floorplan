using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Tracks a specification declaring <c>## Expect Failure</c> along with the file names whose
/// diagnostics belong to that specification.
/// </summary>
internal sealed class ExpectFailureRecord(string specPath, string specFileName, FloorplanSpec spec, SpecExpectFailure expected)
{
    private readonly HashSet<string> _ownedIssueSpecs = new(StringComparer.OrdinalIgnoreCase) { specFileName };

    public string SpecPath { get; } = specPath;

    public string SpecFileName { get; } = specFileName;

    public FloorplanSpec Spec { get; } = spec;

    public SpecExpectFailure Expected { get; } = expected;

    public void AddOwnedFile(string fileName)
    {
        if (!string.IsNullOrEmpty(fileName))
        {
            _ownedIssueSpecs.Add(fileName);
        }
    }

    public bool OwnsSpec(string issueSpec) => _ownedIssueSpecs.Contains(issueSpec);
}

/// <summary>
/// Enforces VerifiedMark Core §11 <c>## Expect Failure</c> negative test semantics, ensuring
/// matching definitive failures invert to pass while wrong stages, unexpected passes, and
/// inconclusive solver outcomes always fail.
/// </summary>
internal static class ExpectFailureEvaluator
{
    public static List<ExpectFailureRecord> Capture(IReadOnlyDictionary<string, FloorplanSpec> parsedSpecs)
    {
        var records = new List<ExpectFailureRecord>();
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            if (spec.ExpectFailure is SpecExpectFailure expected)
            {
                records.Add(new ExpectFailureRecord(specPath, Path.GetFileName(specPath), spec, expected));
            }
        }

        return records;
    }

    public static void AttachBoundTypeFiles(
        List<ExpectFailureRecord> records,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap)
    {
        foreach (ExpectFailureRecord record in records)
        {
            if (coreMap.TryGetValue(record.SpecPath, out CoreBinding? core))
            {
                AddTypeFiles(core.Type, record);
            }

            if (shellMap.TryGetValue(record.SpecPath, out List<INamedTypeSymbol>? shells))
            {
                foreach (INamedTypeSymbol shell in shells)
                {
                    AddTypeFiles(shell, record);
                }
            }
        }
    }

    public static void Evaluate(List<ExpectFailureRecord> records, List<VerifyIssue> issues)
    {
        foreach (ExpectFailureRecord record in records)
        {
            EvaluateRecord(record, issues);
        }
    }

    private static void EvaluateRecord(ExpectFailureRecord record, List<VerifyIssue> issues)
    {
        SpecExpectFailure expected = record.Expected;
        List<VerifyIssue> ownedIssues = [];
        for (int i = issues.Count - 1; i >= 0; i--)
        {
            if (record.OwnsSpec(issues[i].Spec))
            {
                ownedIssues.Add(issues[i]);
                issues.RemoveAt(i);
            }
        }

        ownedIssues.Reverse();

        if (ownedIssues.Count == 0)
        {
            issues.Add(new VerifyIssue(
                "check",
                record.SpecFileName,
                record.Spec.Name,
                $"Specification declared '## Expect Failure' (stage '{expected.Stage}'), but verification unexpectedly passed.",
                Line: expected.LineNumber));
            return;
        }

        VerifyIssue? inconclusive = ownedIssues.FirstOrDefault(static issue => issue.IsInconclusive);
        if (inconclusive is not null)
        {
            issues.Add(new VerifyIssue(
                inconclusive.Stage,
                record.SpecFileName,
                record.Spec.Name,
                $"Inconclusive verification outcome cannot satisfy '## Expect Failure' (expected definitive failure at stage '{expected.Stage}'): {inconclusive.Message}",
                Line: expected.LineNumber,
                IsInconclusive: true));
            return;
        }

        string primaryStage = McpProtocolRules.NormalizeReportStage(ownedIssues[0].Stage);
        bool hasMatchingFailure = string.Equals(primaryStage, expected.Stage, StringComparison.Ordinal)
            && ownedIssues.Any(issue => MatchesExpectation(issue, expected));
        if (hasMatchingFailure)
        {
            return;
        }

        string observedStages = string.Join(
            ", ",
            ownedIssues.Select(static i => McpProtocolRules.NormalizeReportStage(i.Stage)).Distinct(StringComparer.Ordinal));
        string containsClause = string.IsNullOrEmpty(expected.Contains)
            ? string.Empty
            : $" containing '{expected.Contains}'";
        issues.Add(new VerifyIssue(
            "check",
            record.SpecFileName,
            record.Spec.Name,
            $"Expected failure at stage '{expected.Stage}'{containsClause}, but observed stage(s) [{observedStages}]: {ownedIssues[0].Message}",
            Line: expected.LineNumber));
    }

    private static bool MatchesExpectation(VerifyIssue issue, SpecExpectFailure expected)
    {
        string normalizedStage = McpProtocolRules.NormalizeReportStage(issue.Stage);
        if (!string.Equals(normalizedStage, expected.Stage, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.IsNullOrEmpty(expected.Contains))
        {
            return true;
        }

        return issue.Message.Contains(expected.Contains, StringComparison.Ordinal)
            || issue.Target.Contains(expected.Contains, StringComparison.Ordinal)
            || issue.Spec.Contains(expected.Contains, StringComparison.Ordinal);
    }

    private static void AddTypeFiles(INamedTypeSymbol type, ExpectFailureRecord record)
    {
        foreach (SyntaxReference syntaxRef in type.DeclaringSyntaxReferences)
        {
            record.AddOwnedFile(Path.GetFileName(syntaxRef.SyntaxTree.FilePath));
        }
    }
}
