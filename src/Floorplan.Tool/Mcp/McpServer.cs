using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tool.Mcp;

/// <summary>
/// Zero-dependency newline-delimited JSON-RPC 2.0 stdio MCP verification oracle (<c>dotnet fp mcp</c>).
/// Keeps <c>stdout</c> strictly reserved for JSON-RPC frames.
/// </summary>
internal static class McpServer
{
    public const int ParseErrorCode = -32700;
    public const int InvalidRequestCode = -32600;
    public const int MethodNotFoundCode = -32601;
    public const int InternalErrorCode = -32603;

    internal const int DefaultMaxFrameChars = 4 * 1024 * 1024;

    public static async Task<int> RunCommandAsync(
        string[] args,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        Z3Solver? solver = null,
        Z3ProvisionEnvironment? provisionEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        bool disableDownload = false;
        foreach (string arg in args)
        {
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine("Usage: dotnet fp mcp [--no-download]");
                stdout.WriteLine("Starts the Floorplan VerifiedMark JSON-RPC 2.0 stdio MCP verification oracle.");
                return 0;
            }

            if (arg == "--no-download")
            {
                disableDownload = true;
            }
            else
            {
                stderr.WriteLine($"Unknown option '{arg}' for 'mcp'.");
                stderr.WriteLine("Usage: dotnet fp mcp [--no-download]");
                return CliRoutingRules.ComputeExitCode(usageError: true, failureCount: 0);
            }
        }

        bool redirectConsoleOut = ReferenceEquals(stdout, Console.Out);
        if (redirectConsoleOut)
        {
            Console.SetOut(stderr);
        }

        try
        {
            await RunLoopAsync(stdin, stdout, solver, provisionEnvironment, disableDownload, DefaultMaxFrameChars, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (redirectConsoleOut)
            {
                Console.SetOut(stdout);
            }
        }

        return 0;
    }

    public static async Task RunLoopAsync(
        TextReader input,
        TextWriter output,
        Z3Solver? solver = null,
        Z3ProvisionEnvironment? provisionEnvironment = null,
        bool disableDownload = false,
        int maxFrameChars = DefaultMaxFrameChars,
        CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            (string? line, bool exceededLimit) = await ReadBoundedLineAsync(input, maxFrameChars, cancellationToken)
                .ConfigureAwait(false);
            if (exceededLimit)
            {
                await WriteFrameAsync(output, BuildErrorResponse(null, InvalidRequestCode, "JSON-RPC frame exceeds maximum size limit."))
                    .ConfigureAwait(false);
                continue;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonObject? response = await HandleLineAsync(line, solver, provisionEnvironment, disableDownload)
                .ConfigureAwait(false);
            if (response is not null)
            {
                await WriteFrameAsync(output, response).ConfigureAwait(false);
            }
        }
    }

    internal static async Task<JsonObject?> HandleLineAsync(
        string line,
        Z3Solver? solver = null,
        Z3ProvisionEnvironment? provisionEnvironment = null,
        bool disableDownload = false)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            return BuildErrorResponse(null, ParseErrorCode, $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildErrorResponse(null, InvalidRequestCode, "JSON-RPC request must be a JSON object.");
            }

            if (!root.TryGetProperty("jsonrpc", out JsonElement versionEl)
                || versionEl.ValueKind != JsonValueKind.String
                || !string.Equals(versionEl.GetString(), "2.0", StringComparison.Ordinal))
            {
                return BuildErrorResponse(null, InvalidRequestCode, "Field 'jsonrpc' must equal '2.0'.");
            }

            bool hasId = root.TryGetProperty("id", out JsonElement idElement);
            JsonValue? idNode = null;
            if (hasId && !TryCloneRequestId(idElement, out idNode))
            {
                return BuildErrorResponse(null, InvalidRequestCode, "Field 'id' must be a string or finite integer.");
            }

            if (!root.TryGetProperty("method", out JsonElement methodEl)
                || methodEl.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(methodEl.GetString()))
            {
                return BuildErrorResponse(idNode, InvalidRequestCode, "Missing required non-empty string field 'method'.");
            }

            bool hasParams = root.TryGetProperty("params", out JsonElement paramsEl);
            if (hasParams && paramsEl.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            {
                return BuildErrorResponse(idNode, McpToolDispatcher.InvalidParamsError, "Field 'params' must be a JSON object when provided.");
            }

            string method = methodEl.GetString() ?? string.Empty;
            if (!hasId)
            {
                // Valid JSON-RPC 2.0 notifications never receive a response.
                return null;
            }

            return await DispatchRequestAsync(
                idNode,
                method,
                hasParams ? paramsEl : default,
                solver,
                provisionEnvironment,
                disableDownload).ConfigureAwait(false);
        }
    }

    private static async Task<(string? Line, bool ExceededLimit)> ReadBoundedLineAsync(
        TextReader input,
        int maxChars,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        bool exceeded = false;
        bool sawAny = false;
        char[] single = new char[1];

        while (!cancellationToken.IsCancellationRequested)
        {
            int read = await input.ReadAsync(single.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            sawAny = true;
            char ch = single[0];
            if (ch == '\n')
            {
                break;
            }

            if (ch == '\r')
            {
                continue;
            }

            if (!exceeded)
            {
                if (sb.Length >= maxChars)
                {
                    exceeded = true;
                    sb.Clear();
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }

        if (exceeded)
        {
            return (null, true);
        }

        return sawAny ? (sb.ToString(), false) : (null, false);
    }

    private static async Task<JsonObject> DispatchRequestAsync(
        JsonNode? idNode,
        string method,
        JsonElement paramsEl,
        Z3Solver? solver,
        Z3ProvisionEnvironment? provisionEnvironment,
        bool disableDownload)
    {
        try
        {
            switch (McpProtocolRules.ClassifyMethod(method))
            {
                case McpMethod.Initialize:
                    return BuildResultResponse(idNode, BuildInitializeResult(paramsEl));

                case McpMethod.NotificationsInitialized:
                case McpMethod.Ping:
                    return BuildResultResponse(idNode, new JsonObject());

                case McpMethod.ToolsList:
                    return BuildResultResponse(idNode, McpCatalog.BuildToolsListResult());

                case McpMethod.ToolsCall:
                    McpDispatchResult dispatch = await McpToolDispatcher
                        .DispatchToolCallAsync(paramsEl, solver, provisionEnvironment, disableDownload)
                        .ConfigureAwait(false);
                    return ToJsonRpcResponse(idNode, dispatch);

                case McpMethod.ResourcesList:
                    return BuildResultResponse(idNode, McpCatalog.BuildResourcesListResult());

                case McpMethod.ResourcesRead:
                    return ToJsonRpcResponse(idNode, McpToolDispatcher.DispatchResourceRead(paramsEl));

                default:
                    return BuildErrorResponse(idNode, MethodNotFoundCode, $"Method not found: '{method}'.");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return BuildErrorResponse(idNode, InternalErrorCode, $"Internal oracle error: {ex.Message}");
        }
    }

    private static JsonObject BuildInitializeResult(JsonElement paramsEl)
    {
        string negotiated = McpCatalog.ProtocolVersion;
        if (paramsEl.ValueKind == JsonValueKind.Object
            && paramsEl.TryGetProperty("protocolVersion", out JsonElement clientVersionEl)
            && clientVersionEl.ValueKind == JsonValueKind.String)
        {
            string? requested = clientVersionEl.GetString();
            if (requested is "2024-11-05" or "2025-03-26" or "2025-06-18")
            {
                negotiated = requested;
            }
        }

        return new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject(),
                ["resources"] = new JsonObject(),
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = VerifiedMarkReportFormatter.ToolName,
                ["version"] = VerifiedMarkReportFormatter.ToolVersion,
            },
            ["instructions"] = McpCatalog.ServerInstructions,
        };
    }

    private static JsonObject ToJsonRpcResponse(JsonNode? idNode, McpDispatchResult dispatch)
    {
        if (dispatch.ErrorCode is int code)
        {
            return BuildErrorResponse(idNode, code, dispatch.ErrorMessage ?? "Request failed.");
        }

        return BuildResultResponse(idNode, dispatch.Result ?? new JsonObject());
    }

    private static JsonObject BuildResultResponse(JsonNode? idNode, JsonObject result)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result,
        };
    }

    private static JsonObject BuildErrorResponse(JsonNode? idNode, int code, string message)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
    }

    private static bool TryCloneRequestId(JsonElement idElement, out JsonValue? idNode)
    {
        switch (idElement.ValueKind)
        {
            case JsonValueKind.String:
                idNode = JsonValue.Create(idElement.GetString());
                return true;

            case JsonValueKind.Number when idElement.TryGetInt64(out long signedVal):
                idNode = JsonValue.Create(signedVal);
                return true;

            case JsonValueKind.Number when idElement.TryGetUInt64(out ulong unsignedVal):
                idNode = JsonValue.Create(unsignedVal);
                return true;

            default:
                idNode = null;
                return false;
        }
    }

    private static async Task WriteFrameAsync(TextWriter output, JsonObject frame)
    {
        await output.WriteLineAsync(frame.ToJsonString()).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }
}
