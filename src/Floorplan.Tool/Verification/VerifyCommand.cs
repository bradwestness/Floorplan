using System.Diagnostics.CodeAnalysis;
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
    int StateMachinesVerified = 0,
    int FuzzRuns = 0,
    int ScenariosPassed = 0,
    int SimulationsRun = 0,
    int? BranchesCovered = null,
    int? BranchesTotal = null,
    int? MutantsKilled = null,
    int? MutantsTotal = null,
    IReadOnlyList<VerifyReport>? Reports = null,
    IReadOnlyDictionary<string, string>? Digests = null,
    IReadOnlyList<VerificationEvidence>? Evidence = null,
    int UncheckedExports = 0,
    int StubChecksPassed = 0,
    int StubChecksTotal = 0);

/// <summary>
/// A single verification diagnostic emitted by <c>dotnet fp verify</c>.
/// </summary>
internal sealed record VerifyIssue(
    string Stage,
    string Spec,
    string Target,
    string Message,
    IReadOnlyDictionary<string, string>? Counterexample = null,
    ulong? WitnessSeed = null,
    string? Expected = null,
    string? Actual = null,
    string? File = null,
    int? Line = null,
    int? Column = null,
    int? EndLine = null,
    int? EndColumn = null,
    bool IsInconclusive = false);

/// <summary>
/// CLI entrypoint for <c>dotnet fp verify [directory] [--json]</c>.
/// </summary>
internal static class VerifyCommand
{
    public const string DefaultCacheFolderName = ".floorplan-cache";

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Z3Solver? solver = null,
        Z3ProvisionEnvironment? provisionEnvironment = null)
    {
        if (!TryParseArgs(args, out VerifyOptions options, out string? error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine("Usage: dotnet fp verify [path] [--json] [--overflow] [--no-cache] [--cache-dir <dir>] [--no-download] [--attestations <file>] [--branch-coverage] [--min-branch-coverage <0..100>] [--mutation] [--min-mutation-score <0..100>] [--completeness]");
            return CliRoutingRules.ComputeExitCode(usageError: true, failureCount: 0);
        }

        Z3Solver effectiveSolver;
        if (solver is not null)
        {
            effectiveSolver = solver;
        }
        else
        {
            (Z3Solver? resolvedSolver, VerifyReport? solverFailure) = await ResolveDefaultSolverAsync(
                options,
                stderr,
                provisionEnvironment).ConfigureAwait(false);
            if (solverFailure is not null)
            {
                WriteReport(solverFailure, options.JsonOutput, stdout, stderr);
                return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: solverFailure.Issues.Count);
            }

            effectiveSolver = resolvedSolver ?? new Z3Solver();
        }

        VerifyReport report = await CoreProofRunner
            .VerifyDirectoryAsync(options.TargetPath, effectiveSolver, options.ForceOverflow, options.Completeness, options.AttestationsPath)
            .ConfigureAwait(false);

        WriteReport(report, options.JsonOutput, stdout, stderr);
        return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: report.Issues.Count);
    }

    private static void WriteReport(VerifyReport report, bool jsonOutput, TextWriter stdout, TextWriter stderr)
    {
        if (jsonOutput)
        {
            stdout.WriteLine(VerifiedMarkReportFormatter.SerializeReport(report));
        }
        else
        {
            WriteHumanSummary(report, stdout, stderr);
        }
    }

    private static async Task<(Z3Solver? Solver, VerifyReport? Failure)> ResolveDefaultSolverAsync(
        VerifyOptions options,
        TextWriter stderr,
        Z3ProvisionEnvironment? provisionEnvironment)
    {
        string fullRoot = options.TargetPath;
        if (!CoreProofRunner.HasEligibleSpecs(fullRoot))
        {
            return (new Z3Solver(), null);
        }

        string cacheBaseDir = File.Exists(fullRoot)
            ? CoreProofRunner.ResolveCompilationRootForFile(fullRoot)
            : fullRoot;

        Z3ResolutionResult resolution = await Z3Provisioner
            .ResolveAsync(
                allowDownload: !options.DisableDownload,
                forceInstall: false,
                statusWriter: options.JsonOutput ? null : stderr,
                environment: provisionEnvironment)
            .ConfigureAwait(false);

        if (!resolution.Success || resolution.ExecutablePath is not string z3Executable)
        {
            var failure = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("solver", options.TargetPath, "z3", resolution.Error ?? "Unable to locate or provision z3.", IsInconclusive: true)]);
            return (null, failure);
        }

        string? cacheDirectory = ResolveCacheDirectory(options, cacheBaseDir);
        return (new Z3Solver(z3Executable: z3Executable, cacheDirectory: cacheDirectory), null);
    }

    private static string? ResolveCacheDirectory(VerifyOptions options, string fullRoot)
    {
        if (options.DisableCache)
        {
            return null;
        }

        return options.CacheDirectory ?? Path.Combine(fullRoot, DefaultCacheFolderName);
    }

    private static bool TryParseArgs(string[] args, out VerifyOptions options, out string? error)
    {
        string targetPath = ".";
        bool jsonOutput = false;
        bool forceOverflow = false;
        bool disableCache = false;
        bool disableDownload = false;
        string? cacheDir = null;
        string? attestationsPath = null;
        bool checkBranchCoverage = false;
        int minBranchCoverage = 100;
        bool checkMutations = false;
        int minMutationScore = 100;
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
            else if (arg == "--no-download")
            {
                disableDownload = true;
            }
            else if (arg == "--branch-coverage")
            {
                checkBranchCoverage = true;
            }
            else if (arg == "--mutation")
            {
                checkMutations = true;
            }
            else if (arg == "--completeness")
            {
                checkBranchCoverage = true;
                checkMutations = true;
            }
            else if (arg is "--min-branch-coverage" or "--min-mutation-score")
            {
                if (!TryConsumePercent(args, ref i, arg, out int pct, out error))
                {
                    options = default;
                    return false;
                }

                if (arg == "--min-branch-coverage")
                {
                    checkBranchCoverage = true;
                    minBranchCoverage = pct;
                }
                else
                {
                    checkMutations = true;
                    minMutationScore = pct;
                }
            }
            else if (arg == "--cache-dir")
            {
                if (!TryConsumePathOption(args, ref i, "--cache-dir", "directory", out cacheDir, out error))
                {
                    options = default;
                    return false;
                }
            }
            else if (arg == "--attestations")
            {
                if (!TryConsumePathOption(args, ref i, "--attestations", "file", out attestationsPath, out error))
                {
                    options = default;
                    return false;
                }
            }
            else if (arg.StartsWith('-'))
            {
                error = $"Unknown option '{arg}' for 'verify'.";
                options = default;
                return false;
            }
            else if (string.IsNullOrWhiteSpace(arg))
            {
                error = "Target path for 'verify' cannot be empty or whitespace.";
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

        if (!TryGetFullPath(targetPath, out string? fullTargetPath))
        {
            error = "Invalid target path for 'verify'.";
            options = default;
            return false;
        }

        var completeness = new CompletenessOptions(checkBranchCoverage, minBranchCoverage, checkMutations, minMutationScore);
        options = new VerifyOptions(fullTargetPath, jsonOutput, forceOverflow, disableCache, disableDownload, cacheDir, attestationsPath, completeness);
        return true;
    }

    private static bool TryConsumePercent(string[] args, ref int optionIndex, string flag, out int percent, out string? error)
    {
        percent = 100;
        if (IsMissingOptionValue(args, optionIndex))
        {
            error = $"Option '{flag}' requires an integer percentage between 0 and 100.";
            return false;
        }

        string raw = args[++optionIndex];
        if (!int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed)
            || !CompletenessRules.IsValidThresholdPercent(parsed))
        {
            error = $"Invalid value '{raw}' for '{flag}'; expected an integer between 0 and 100.";
            return false;
        }

        percent = parsed;
        error = null;
        return true;
    }

    private static bool TryConsumePathOption(
        string[] args,
        ref int optionIndex,
        string flag,
        string kindLabel,
        out string? resolvedPath,
        out string? error)
    {
        if (IsMissingOptionValue(args, optionIndex))
        {
            resolvedPath = null;
            error = $"Option '{flag}' requires a {kindLabel} path.";
            return false;
        }

        string raw = args[++optionIndex];
        if (!TryGetFullPath(raw, out string? fullPath))
        {
            resolvedPath = null;
            error = $"Invalid {kindLabel} path for '{flag}'.";
            return false;
        }

        resolvedPath = fullPath;
        error = null;
        return true;
    }

    private static bool TryGetFullPath(string rawPath, [NotNullWhen(true)] out string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            fullPath = null;
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(rawPath);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullPath = null;
            return false;
        }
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
            string branchSuffix = report.BranchesTotal is int bt
                ? $", {report.BranchesCovered ?? 0}/{bt} branch(es) covered ({CompletenessRules.ComputeWholePercent(report.BranchesCovered ?? 0, bt)}%)"
                : string.Empty;
            string mutationSuffix = report.MutantsTotal is int mt
                ? $", {report.MutantsKilled ?? 0}/{mt} mutant(s) killed ({CompletenessRules.ComputeWholePercent(report.MutantsKilled ?? 0, mt)}%)"
                : string.Empty;
            stdout.WriteLine(
                $"PASS  Verified {report.SpecsChecked} spec(s): {report.ProofsProved} Z3 proof(s) proved{cacheSuffix}, {report.ExampleRowsChecked} example row(s) passed{fsmSuffix}{branchSuffix}{mutationSuffix}.");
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
        bool DisableDownload,
        string? CacheDirectory,
        string? AttestationsPath,
        CompletenessOptions Completeness);
}
