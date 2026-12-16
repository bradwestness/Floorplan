using System.Text.Json;
using Floorplan.Verification;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured verification report emitted by <c>dotnet fp verify</c>.
/// </summary>
internal sealed record VerifyReport(
    bool Passed,
    int SpecsChecked,
    int ProofsProved,
    int ExampleRowsChecked,
    IReadOnlyList<VerifyIssue> Issues);

/// <summary>
/// A single verification diagnostic emitted by <c>dotnet fp verify</c>.
/// </summary>
internal sealed record VerifyIssue(
    string Stage,
    string Spec,
    string Target,
    string Message,
    IReadOnlyDictionary<string, string>? Counterexample = null);

/// <summary>
/// CLI entrypoint for <c>dotnet fp verify [directory] [--json]</c>.
/// </summary>
internal static class VerifyCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, Z3Solver? solver = null)
    {
        if (!TryParseArgs(args, out string targetPath, out bool jsonOutput, out bool forceOverflow, out string? error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine("Usage: dotnet fp verify [directory] [--json] [--overflow]");
            return 2;
        }

        VerifyReport report = await CoreProofRunner
            .VerifyDirectoryAsync(targetPath, solver ?? new Z3Solver(), forceOverflow)
            .ConfigureAwait(false);

        if (jsonOutput)
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
        }
        else
        {
            WriteHumanSummary(report, stdout, stderr);
        }

        return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: report.Issues.Count);
    }

    private static bool TryParseArgs(
        string[] args,
        out string targetPath,
        out bool jsonOutput,
        out bool forceOverflow,
        out string? error)
    {
        targetPath = ".";
        jsonOutput = false;
        forceOverflow = false;
        error = null;
        bool hasPath = false;

        foreach (string arg in args)
        {
            if (arg == "--json")
            {
                jsonOutput = true;
            }
            else if (arg == "--overflow")
            {
                forceOverflow = true;
            }
            else if (arg.StartsWith('-'))
            {
                error = $"Unknown option '{arg}' for 'verify'.";
                return false;
            }
            else if (hasPath)
            {
                error = $"Unexpected extra argument '{arg}' for 'verify'.";
                return false;
            }
            else
            {
                targetPath = arg;
                hasPath = true;
            }
        }

        return true;
    }

    private static void WriteHumanSummary(VerifyReport report, TextWriter stdout, TextWriter stderr)
    {
        if (report.Passed)
        {
            stdout.WriteLine(
                $"PASS  Verified {report.SpecsChecked} spec(s): {report.ProofsProved} Z3 proof(s) proved, {report.ExampleRowsChecked} example row(s) passed.");
            return;
        }

        foreach (VerifyIssue issue in report.Issues)
        {
            stderr.WriteLine($"FAIL  [{issue.Stage}] {issue.Spec} :: {issue.Target}: {issue.Message}");
            if (issue.Counterexample is { Count: > 0 })
            {
                string pairs = string.Join(", ", issue.Counterexample.Select(static kv => $"{kv.Key}={kv.Value}"));
                stderr.WriteLine($"      counterexample: {pairs}");
            }
        }
    }
}
