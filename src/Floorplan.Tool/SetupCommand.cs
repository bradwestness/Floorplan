using System.Text.Json;
using Floorplan.Tool.Verification;

namespace Floorplan.Tool;

/// <summary>
/// CLI entrypoint for <c>dotnet fp setup [--check] [--force] [--json]</c>, inspecting or provisioning
/// the pinned, SHA-256-verified Z3 solver binary.
/// </summary>
internal static class SetupCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        Z3ProvisionEnvironment? environment = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseArgs(args, out SetupOptions options, out string? error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine("Usage: dotnet fp setup [--check] [--force] [--json]");
            return CliRoutingRules.ComputeExitCode(usageError: true, failureCount: 0);
        }

        Z3ResolutionResult result = await Z3Provisioner
            .ResolveAsync(
                allowDownload: !options.CheckOnly,
                forceInstall: options.ForceInstall,
                statusWriter: options.JsonOutput ? null : stderr,
                environment: environment,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (options.JsonOutput)
        {
            stdout.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else if (result.Success)
        {
            stdout.WriteLine($"OK    Z3 ready ({result.Source}): {result.ExecutablePath}");
        }
        else
        {
            stderr.WriteLine($"FAIL  [solver] {result.Error}");
        }

        return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: result.Success ? 0 : 1);
    }

    private static bool TryParseArgs(string[] args, out SetupOptions options, out string? error)
    {
        bool checkOnly = false;
        bool forceInstall = false;
        bool jsonOutput = false;
        error = null;

        foreach (string arg in args)
        {
            if (arg == "--check")
            {
                checkOnly = true;
            }
            else if (arg == "--force")
            {
                forceInstall = true;
            }
            else if (arg == "--json")
            {
                jsonOutput = true;
            }
            else
            {
                error = $"Unknown argument '{arg}' for 'setup'.";
                options = default;
                return false;
            }
        }

        if (checkOnly && forceInstall)
        {
            error = "Options '--check' and '--force' cannot be used together.";
            options = default;
            return false;
        }

        options = new SetupOptions(checkOnly, forceInstall, jsonOutput);
        return true;
    }

    private readonly record struct SetupOptions(bool CheckOnly, bool ForceInstall, bool JsonOutput);
}
