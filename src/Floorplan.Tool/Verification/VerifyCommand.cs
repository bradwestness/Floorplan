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
    IReadOnlyList<VerifyIssue> Issues,
    int ProofsCached = 0,
    int StateMachinesVerified = 0);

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
    public const string DefaultCacheFolderName = ".floorplan-cache";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, Z3Solver? solver = null)
    {
        if (!TryParseArgs(args, out VerifyOptions options, out string? error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine("Usage: dotnet fp verify [directory] [--json] [--overflow] [--no-cache] [--cache-dir <dir>]");
            return 2;
        }

        Z3Solver effectiveSolver = solver ?? CreateDefaultSolver(options);
        VerifyReport report = await CoreProofRunner
            .VerifyDirectoryAsync(options.TargetPath, effectiveSolver, options.ForceOverflow)
            .ConfigureAwait(false);

        if (options.JsonOutput)
        {
            stdout.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
        }
        else
        {
            WriteHumanSummary(report, stdout, stderr);
        }

        return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: report.Issues.Count);
    }

    private static Z3Solver CreateDefaultSolver(VerifyOptions options)
    {
        if (options.DisableCache)
        {
            return new Z3Solver();
        }

        if (options.CacheDirectory is not null)
        {
            return new Z3Solver(cacheDirectory: options.CacheDirectory);
        }

        string fullRoot = Path.GetFullPath(options.TargetPath);
        string? defaultCache = Directory.Exists(fullRoot)
            ? Path.Combine(fullRoot, DefaultCacheFolderName)
            : null;
        return new Z3Solver(cacheDirectory: defaultCache);
    }

    private static bool TryParseArgs(string[] args, out VerifyOptions options, out string? error)
    {
        string targetPath = ".";
        bool jsonOutput = false;
        bool forceOverflow = false;
        bool disableCache = false;
        string? cacheDir = null;
        error = null;
        bool hasPath = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--json")
            {
                jsonOutput = true;
            }
            else if (arg == "--overflow")
            {
                forceOverflow = true;
            }
            else if (arg == "--no-cache")
            {
                disableCache = true;
            }
            else if (arg == "--cache-dir")
            {
                if (IsMissingOptionValue(args, i))
                {
                    error = "Option '--cache-dir' requires a directory path.";
                    options = default;
                    return false;
                }

                cacheDir = args[++i];
            }
            else if (arg.StartsWith('-'))
            {
                error = $"Unknown option '{arg}' for 'verify'.";
                options = default;
                return false;
            }
            else if (hasPath)
            {
                error = $"Unexpected extra argument '{arg}' for 'verify'.";
                options = default;
                return false;
            }
            else
            {
                targetPath = arg;
                hasPath = true;
            }
        }

        options = new VerifyOptions(targetPath, jsonOutput, forceOverflow, disableCache, cacheDir);
        return true;
    }

    private static bool IsMissingOptionValue(string[] args, int optionIndex)
    {
        return optionIndex + 1 >= args.Length
            || string.IsNullOrWhiteSpace(args[optionIndex + 1])
            || args[optionIndex + 1].StartsWith('-');
    }

    private static void WriteHumanSummary(VerifyReport report, TextWriter stdout, TextWriter stderr)
    {
        if (report.Passed)
        {
            string cacheSuffix = report.ProofsCached > 0 ? $" ({report.ProofsCached} cached)" : string.Empty;
            string fsmSuffix = report.StateMachinesVerified > 0 ? $", {report.StateMachinesVerified} state machine(s) verified" : string.Empty;
            stdout.WriteLine(
                $"PASS  Verified {report.SpecsChecked} spec(s): {report.ProofsProved} Z3 proof(s) proved{cacheSuffix}, {report.ExampleRowsChecked} example row(s) passed{fsmSuffix}.");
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

    private readonly record struct VerifyOptions(
        string TargetPath,
        bool JsonOutput,
        bool ForceOverflow,
        bool DisableCache,
        string? CacheDirectory);
}
