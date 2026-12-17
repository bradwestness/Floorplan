using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tool.Mcp;

/// <summary>
/// Result of dispatching a single MCP tool call or resource read.
/// </summary>
internal sealed record McpDispatchResult(
    JsonObject? Result,
    int? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Executes MCP <c>tools/call</c> and <c>resources/read</c> requests against Floorplan's
/// read-only verification and specification services.
/// </summary>
internal static class McpToolDispatcher
{
    public const int InvalidParamsError = -32602;
    public const int ResourceNotFoundError = -32002;

    private static readonly ImmutableArray<string> VerifyAllowedKeys = ["path", "implementation_path", "overflow", "seed", "no_cache"];
    private static readonly ImmutableArray<string> ProveFnAllowedKeys = ["path", "function", "functions", "overflow", "no_cache"];
    private static readonly ImmutableArray<string> ParseAllowedKeys = ["path", "markdown"];
    private static readonly ImmutableArray<string> GuideAllowedKeys = ["topic"];

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
    };

    public static async Task<McpDispatchResult> DispatchToolCallAsync(
        JsonElement paramsElement,
        Z3Solver? solver,
        Z3ProvisionEnvironment? provisionEnvironment,
        bool disableDownload)
    {
        if (paramsElement.ValueKind != JsonValueKind.Object)
        {
            return InvalidParams("Tool call 'params' must be a JSON object.");
        }

        if (!McpArgumentParser.TryReadRequiredString(paramsElement, "name", out string toolName, out string? nameErr))
        {
            return InvalidParams(nameErr);
        }

        JsonElement arguments = default;
        if (paramsElement.TryGetProperty("arguments", out JsonElement rawArgs))
        {
            if (rawArgs.ValueKind != JsonValueKind.Object)
            {
                return InvalidParams("Tool call 'arguments' must be a JSON object.");
            }

            arguments = rawArgs;
        }

        return McpProtocolRules.ClassifyTool(toolName) switch
        {
            McpToolKind.Verify => await HandleVerifyAsync(arguments, solver, provisionEnvironment, disableDownload, targetedProve: false).ConfigureAwait(false),
            McpToolKind.ProveFn => await HandleVerifyAsync(arguments, solver, provisionEnvironment, disableDownload, targetedProve: true).ConfigureAwait(false),
            McpToolKind.Parse => HandleParse(arguments),
            McpToolKind.Guide => HandleGuide(arguments),
            _ => InvalidParams($"Unknown tool '{toolName}'."),
        };
    }

    public static McpDispatchResult DispatchResourceRead(JsonElement paramsElement)
    {
        if (paramsElement.ValueKind != JsonValueKind.Object)
        {
            return InvalidParams("Resource read 'params' must be a JSON object.");
        }

        if (!McpArgumentParser.TryReadRequiredString(paramsElement, "uri", out string uri, out string? uriErr))
        {
            return InvalidParams(uriErr);
        }

        string? topic = McpProtocolRules.ClassifyGuideResourceUri(uri) switch
        {
            McpGuideTopic.All => "all",
            McpGuideTopic.Spec => "spec",
            McpGuideTopic.Core => "core",
            McpGuideTopic.Workflow => "workflow",
            _ => null,
        };

        if (topic is null || !FloorplanGuide.TryGetTopic(topic, out string content))
        {
            return new McpDispatchResult(null, ResourceNotFoundError, $"Unknown resource URI '{uri}'.");
        }

        var result = new JsonObject
        {
            ["contents"] = new JsonArray(
                new JsonObject
                {
                    ["uri"] = uri,
                    ["mimeType"] = "text/markdown",
                    ["text"] = content,
                }),
        };

        return new McpDispatchResult(result);
    }

    private static async Task<McpDispatchResult> HandleVerifyAsync(
        JsonElement arguments,
        Z3Solver? injectedSolver,
        Z3ProvisionEnvironment? provisionEnvironment,
        bool disableDownload,
        bool targetedProve)
    {
        ImmutableArray<string> allowed = targetedProve ? ProveFnAllowedKeys : VerifyAllowedKeys;
        if (!McpArgumentParser.TryRejectUnknownProperties(arguments, allowed, out string? unknownErr))
        {
            return InvalidParams(unknownErr);
        }

        if (!McpArgumentParser.TryReadRequiredString(arguments, "path", out string rawPath, out string? pathErr))
        {
            return InvalidParams(pathErr);
        }

        if (!McpArgumentParser.TryResolveFullPath(rawPath, out string fullPath))
        {
            return InvalidParams($"Invalid path '{rawPath}'.");
        }

        if (!McpArgumentParser.TryReadOptionalOverflow(arguments, out OverflowMode? overflowOverride, out string? overflowErr))
        {
            return InvalidParams(overflowErr);
        }

        if (!McpArgumentParser.TryReadOptionalBool(arguments, "no_cache", out bool noCache, out string? cacheErr))
        {
            return InvalidParams(cacheErr);
        }

        string? implementationPath = null;
        ulong? seedOverride = null;
        if (!targetedProve)
        {
            bool hasImpl = McpArgumentParser.TryGetOptionalString(arguments, "implementation_path", out string? rawImpl, out string? implErr);
            if (implErr is not null)
            {
                return InvalidParams(implErr);
            }

            if (hasImpl && rawImpl is not null)
            {
                if (!McpArgumentParser.TryResolveFullPath(rawImpl, out string resolvedImpl))
                {
                    return InvalidParams($"Invalid implementation_path '{rawImpl}'.");
                }

                implementationPath = resolvedImpl;
            }

            if (!McpArgumentParser.TryReadOptionalSeed(arguments, out seedOverride, out string? seedErr))
            {
                return InvalidParams(seedErr);
            }
        }

        HashSet<string>? functionFilter = null;
        if (targetedProve && !McpArgumentParser.TryReadFunctionFilter(arguments, out functionFilter, out string? fnErr))
        {
            return InvalidParams(fnErr);
        }

        (Z3Solver? effectiveSolver, VerifyReport? solverFailure) = await ResolveSolverAsync(
            fullPath,
            noCache,
            disableDownload,
            injectedSolver,
            provisionEnvironment).ConfigureAwait(false);

        VerifyReport report = solverFailure ?? await CoreProofRunner.VerifyTargetAsync(
            fullPath,
            effectiveSolver ?? new Z3Solver(),
            overflowOverride,
            functionFilter,
            skipExamplesAndFsm: targetedProve,
            implementationPath: implementationPath,
            seedOverride: seedOverride).ConfigureAwait(false);

        JsonObject payload = VerifiedMarkReportFormatter.ToReportJsonObject(report);
        return WrapToolPayload(payload);
    }

    private static McpDispatchResult HandleParse(JsonElement arguments)
    {
        if (!McpArgumentParser.TryRejectUnknownProperties(arguments, ParseAllowedKeys, out string? unknownErr))
        {
            return InvalidParams(unknownErr);
        }

        bool hasPath = McpArgumentParser.TryGetOptionalString(arguments, "path", out string? path, out string? pathErr);
        if (pathErr is not null)
        {
            return InvalidParams(pathErr);
        }

        bool hasMarkdown = McpArgumentParser.TryGetOptionalString(arguments, "markdown", out string? markdown, out string? mdErr);
        if (mdErr is not null)
        {
            return InvalidParams(mdErr);
        }

        if (hasPath == hasMarkdown)
        {
            return InvalidParams("Specify exactly one of 'path' or 'markdown'.");
        }

        string sourceText;
        string specLabel;
        if (hasPath && path is not null)
        {
            if (!McpArgumentParser.TryResolveFullPath(path, out string fullPath))
            {
                return InvalidParams($"Invalid path '{path}'.");
            }

            if (Directory.Exists(fullPath))
            {
                return InvalidParams($"Argument 'path' must refer to a *.v.md file, not a directory: '{path}'.");
            }

            if (!fullPath.EndsWith(".v.md", StringComparison.OrdinalIgnoreCase))
            {
                return InvalidParams($"Argument 'path' must refer to a VerifiedMark (*.v.md) file: '{path}'.");
            }

            if (!McpArgumentParser.TryReadBoundedTextFile(fullPath, out string? loadedText, out string? readErr))
            {
                return WrapToolPayload(VerifiedMarkAstFormatter.BuildFailurePayload(path, readErr ?? $"Unable to read '{path}'.", stage: "tool"));
            }

            sourceText = loadedText ?? string.Empty;
            specLabel = path;
        }
        else
        {
            sourceText = markdown ?? string.Empty;
            specLabel = "<inline>";
        }

        try
        {
            FloorplanSpec spec = SpecParser.Parse(sourceText);
            return WrapToolPayload(VerifiedMarkAstFormatter.BuildSuccessPayload(spec));
        }
        catch (SpecParseException ex)
        {
            return WrapToolPayload(VerifiedMarkAstFormatter.BuildFailurePayload(specLabel, ex.Message, ex.LineNumber));
        }
    }

    private static McpDispatchResult HandleGuide(JsonElement arguments)
    {
        if (!McpArgumentParser.TryRejectUnknownProperties(arguments, GuideAllowedKeys, out string? unknownErr))
        {
            return InvalidParams(unknownErr);
        }

        string topic = "all";
        if (McpArgumentParser.TryGetOptionalString(arguments, "topic", out string? requestedTopic, out string? topicErr))
        {
            if (requestedTopic is not null)
            {
                topic = requestedTopic.Trim().ToLowerInvariant();
            }
        }
        else if (topicErr is not null)
        {
            return InvalidParams(topicErr);
        }

        string? markdown = topic switch
        {
            "all" when FloorplanGuide.TryGetTopic("all", out string allText) => allText,
            "spec" when FloorplanGuide.TryGetTopic("spec", out string specText) => specText,
            "contracts" => string.Join("\n\n---\n\n", FloorplanGuide.SpecSection, FloorplanGuide.CoreSection),
            "workflow" when FloorplanGuide.TryGetTopic("workflow", out string wfText) => wfText,
            _ => null,
        };

        if (markdown is null)
        {
            return InvalidParams($"Unknown guide topic '{topic}'. Expected one of: all, spec, contracts, workflow.");
        }

        var payload = new JsonObject
        {
            ["profile"] = VerifiedMarkReportFormatter.ProfileId,
            ["topic"] = topic,
            ["markdown"] = markdown,
        };
        return WrapToolPayload(payload);
    }

    private static async Task<(Z3Solver? Solver, VerifyReport? Failure)> ResolveSolverAsync(
        string fullTargetPath,
        bool noCache,
        bool disableDownload,
        Z3Solver? injectedSolver,
        Z3ProvisionEnvironment? provisionEnvironment)
    {
        if (injectedSolver is not null)
        {
            return (injectedSolver, null);
        }

        if (!CoreProofRunner.HasEligibleSpecs(fullTargetPath))
        {
            return (new Z3Solver(), null);
        }

        Z3ResolutionResult resolution = await Z3Provisioner
            .ResolveAsync(
                allowDownload: !disableDownload,
                forceInstall: false,
                statusWriter: null,
                environment: provisionEnvironment)
            .ConfigureAwait(false);

        if (!resolution.Success || resolution.ExecutablePath is not string z3Executable)
        {
            var failure = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("solver", fullTargetPath, "z3", resolution.Error ?? "Unable to locate or provision z3.")]);
            return (null, failure);
        }

        string cacheBaseDir = File.Exists(fullTargetPath)
            ? CoreProofRunner.ResolveCompilationRootForFile(fullTargetPath)
            : fullTargetPath;
        string? cacheDir = noCache ? null : Path.Combine(cacheBaseDir, VerifyCommand.DefaultCacheFolderName);
        return (new Z3Solver(z3Executable: z3Executable, cacheDirectory: cacheDir), null);
    }

    private static McpDispatchResult WrapToolPayload(JsonObject payload)
    {
        string text = payload.ToJsonString(IndentedJson);
        var result = new JsonObject
        {
            ["content"] = new JsonArray(
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                }),
            ["structuredContent"] = payload,
            ["isError"] = false,
        };

        return new McpDispatchResult(result);
    }

    private static McpDispatchResult InvalidParams(string? message)
    {
        return new McpDispatchResult(null, InvalidParamsError, message ?? "Invalid parameters.");
    }
}
