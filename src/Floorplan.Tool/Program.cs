using System.Text.Json;
using Floorplan.Spec;
using Floorplan.Tool.Docs;
using Floorplan.Tool.Mcp;
using Floorplan.Tool.Verification;

namespace Floorplan.Tool;

/// <summary>
/// Entry point for the <c>dotnet fp</c> Floorplan verification CLI.
/// </summary>
public static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    /// <summary>
    /// Runs the CLI against the provided command-line arguments.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>Zero on success; non-zero on usage or verification errors.</returns>
    public static Task<int> Main(string[] args) => RunAsync(args, Console.In, Console.Out, Console.Error);

    internal static Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr)
        => RunAsync(args, TextReader.Null, stdout, stderr);

    internal static Task<int> RunAsync(string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        CliCommand command = args.Length == 0
            ? CliCommand.Help
            : CliRoutingRules.ClassifyCommand(args[0]);

        return command switch
        {
            CliCommand.Help => Task.FromResult(PrintUsage(stdout)),
            CliCommand.Version => Task.FromResult(PrintVersion(stdout)),
            CliCommand.Init => Task.FromResult(InitCommand.Run(args[1..], stdout, stderr)),
            CliCommand.Setup => SetupCommand.RunAsync(args[1..], stdout, stderr),
            CliCommand.Guide => Task.FromResult(RunGuide(args[1..], stdout, stderr)),
            CliCommand.Verify => VerifyCommand.RunAsync(args[1..], stdout, stderr),
            CliCommand.Parse => Task.FromResult(RunParse(args[1..], stdout, stderr)),
            CliCommand.Check => Task.FromResult(RunCheck(args[1..], stdout, stderr)),
            CliCommand.Doc => Task.FromResult(DocCommand.Run(args[1..], stdout, stderr)),
            CliCommand.Mcp => McpServer.RunCommandAsync(args[1..], stdin, stdout, stderr),
            _ => Task.FromResult(PrintUnknownCommand(args[0], stderr)),
        };
    }

    private static int RunGuide(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length > 1)
        {
            stderr.WriteLine("Usage: dotnet fp guide [all|spec|core|workflow]");
            return 2;
        }

        string topic = args.Length == 1 ? args[0] : "all";
        if (!FloorplanGuide.TryGetTopic(topic, out string content))
        {
            stderr.WriteLine($"Unknown guide topic '{topic}'. Available topics: all, spec, core, workflow.");
            return 2;
        }

        stdout.WriteLine(content);
        return 0;
    }

    private static int RunParse(string[] args, TextWriter stdout, TextWriter stderr)
    {
        bool jsonOutput = false;
        string? path = null;
        foreach (string arg in args)
        {
            if (arg == "--json")
            {
                jsonOutput = true;
            }
            else if (arg.StartsWith('-'))
            {
                stderr.WriteLine($"Unknown option '{arg}' for 'parse'.");
                stderr.WriteLine("Usage: dotnet fp parse [--json] <spec.cs.v.md>");
                return 2;
            }
            else if (path is null)
            {
                path = arg;
            }
            else
            {
                stderr.WriteLine("Usage: dotnet fp parse [--json] <spec.cs.v.md>");
                return 2;
            }
        }

        if (path is null)
        {
            stderr.WriteLine("Usage: dotnet fp parse [--json] <spec.cs.v.md>");
            return 2;
        }

        if (!File.Exists(path))
        {
            if (jsonOutput)
            {
                stdout.WriteLine(VerifiedMarkAstFormatter.BuildFailurePayload(path, $"Spec file not found: {path}", stage: "tool").ToJsonString(JsonOptions));
            }
            else
            {
                stderr.WriteLine($"Spec file not found: {path}");
            }

            return 1;
        }

        try
        {
            FloorplanSpec spec = SpecParser.Parse(File.ReadAllText(path));
            if (jsonOutput)
            {
                stdout.WriteLine(VerifiedMarkAstFormatter.BuildSuccessPayload(spec).ToJsonString(JsonOptions));
            }
            else
            {
                stdout.WriteLine(JsonSerializer.Serialize(spec, JsonOptions));
            }

            return 0;
        }
        catch (SpecParseException ex)
        {
            if (jsonOutput)
            {
                stdout.WriteLine(VerifiedMarkAstFormatter.BuildFailurePayload(path, ex.Message, ex.LineNumber).ToJsonString(JsonOptions));
            }
            else
            {
                stderr.WriteLine($"{path}: {ex.Message}");
            }

            return 1;
        }
    }

    private static int RunCheck(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string target = args.Length > 0 ? args[0] : ".";
        List<string> files = DiscoverSpecFiles(target);
        if (files.Count == 0)
        {
            stderr.WriteLine($"No *.cs.v.md specification files found under '{target}'.");
            return 1;
        }

        int failures = 0;
        foreach (string file in files)
        {
            try
            {
                FloorplanSpec spec = SpecParser.Parse(File.ReadAllText(file));
                string fsmSuffix = spec.StateMachines.Count > 0 ? $", {spec.StateMachines.Count} state machine(s)" : string.Empty;
                stdout.WriteLine($"OK   {file} ({spec.Name}: {spec.Functions.Count} behavior(s){fsmSuffix})");
            }
            catch (SpecParseException ex)
            {
                stderr.WriteLine($"FAIL {file}: {ex.Message}");
                failures++;
            }
        }

        return CliRoutingRules.ComputeExitCode(usageError: false, failureCount: failures);
    }

    private static List<string> DiscoverSpecFiles(string target)
    {
        if (File.Exists(target))
        {
            return [target];
        }

        if (!Directory.Exists(target))
        {
            return [];
        }

        return SpecDiscovery.DiscoverSpecFiles(target);
    }

    private static int PrintVersion(TextWriter stdout)
    {
        stdout.WriteLine($"floorplan {VerifiedMarkReportFormatter.ToolVersion}");
        return 0;
    }

    private static int PrintUsage(TextWriter stdout)
    {
        stdout.WriteLine("Floorplan (dotnet fp) — Agent-first Executable Markdown (*.cs.v.md) verifier for .NET");
        stdout.WriteLine();
        stdout.WriteLine("Usage:");
        stdout.WriteLine("  dotnet fp init [dir] [--sync] [--sample] [--mcp] Bootstrap .gitattributes, IDE nesting, AGENTS.md, Floorplan agent skill, and optional .mcp.json");
        stdout.WriteLine("  dotnet fp setup [--check] [--force] [--json] Verify or provision the pinned Z3 solver binary");
        stdout.WriteLine("  dotnet fp guide [all|spec|core|workflow]   Print version-locked spec format & agent workflow guide");
        stdout.WriteLine("  dotnet fp verify [dir] [--json] [--overflow] [--attestations <file>] [--completeness] [--branch-coverage] [--mutation] Run Roslyn checks, Z3 proofs, FSMs, examples, scenarios, and completeness gates");
        stdout.WriteLine("  dotnet fp parse [--json] <spec.cs.v.md>    Parse a spec and print its JSON AST (canonical verifiedmark-ast/0.3 with --json)");
        stdout.WriteLine("  dotnet fp check [path]                     Validate all *.cs.v.md specs under a file or directory");
        stdout.WriteLine("  dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch] Generate static HTML API & specification docs");
        stdout.WriteLine("  dotnet fp mcp [--no-download]              Start the JSON-RPC 2.0 stdio MCP verification oracle");
        stdout.WriteLine("  dotnet fp --version                        Print CLI version");
        stdout.WriteLine("  dotnet fp --help                           Show this help");
        return 0;
    }

    private static int PrintUnknownCommand(string command, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{command}'. Run 'dotnet fp --help' for usage.");
        return CliRoutingRules.ComputeExitCode(usageError: true, failureCount: 0);
    }
}
