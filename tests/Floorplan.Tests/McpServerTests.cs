using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Tool;
using Floorplan.Tool.Mcp;
using Floorplan.Tool.Verification;

namespace Floorplan.Tests;

public sealed class McpServerTests
{
    private static readonly string[] MissingFunctions = ["DoesNotExist"];

    [Fact]
    public async Task McpCommand_HandlesHandshakeCatalogResourcesAndHelp()
    {
        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        Assert.Equal(0, await Program.RunAsync(["mcp", "--help"], helpOut, helpErr));
        Assert.Contains("dotnet fp mcp", helpOut.ToString(), StringComparison.Ordinal);

        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        Assert.Equal(2, await Program.RunAsync(["mcp", "--unknown"], badOut, badErr));
        Assert.Contains("Unknown option", badErr.ToString(), StringComparison.Ordinal);

        string inputScript = string.Join(
            "\n",
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","clientInfo":{"name":"test","version":"1.0"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            "",
            """{"jsonrpc":"2.0","id":"ping-1","method":"ping"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"resources/list"}""",
            """{"jsonrpc":"2.0","id":4,"method":"resources/read","params":{"uri":"floorplan://guide/spec"}}""",
            """{"jsonrpc":"2.0","id":5,"method":"resources/read","params":{"uri":"floorplan://guide/all"}}""",
            """{"jsonrpc":"2.0","id":6,"method":"resources/read","params":{"uri":"floorplan://guide/core"}}""",
            """{"jsonrpc":"2.0","id":7,"method":"resources/read","params":{"uri":"floorplan://guide/workflow"}}""");

        using var stdin = new StringReader(inputScript);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await Program.RunAsync(["mcp", "--no-download"], stdin, stdout, stderr);

        Assert.Equal(0, exit);
        Assert.Empty(stderr.ToString());

        string[] lines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // 8 requests with ids (notifications/initialized and blank line produce no output)
        Assert.Equal(8, lines.Length);

        using (JsonDocument initDoc = JsonDocument.Parse(lines[0]))
        {
            Assert.Equal("2.0", initDoc.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, initDoc.RootElement.GetProperty("id").GetInt32());
            JsonElement res = initDoc.RootElement.GetProperty("result");
            Assert.Equal("2024-11-05", res.GetProperty("protocolVersion").GetString());
            Assert.Equal("floorplan", res.GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.True(res.GetProperty("capabilities").TryGetProperty("tools", out _));
            Assert.True(res.GetProperty("capabilities").TryGetProperty("resources", out _));
        }

        using (JsonDocument pingDoc = JsonDocument.Parse(lines[1]))
        {
            Assert.Equal("ping-1", pingDoc.RootElement.GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Object, pingDoc.RootElement.GetProperty("result").ValueKind);
        }

        using (JsonDocument toolsDoc = JsonDocument.Parse(lines[2]))
        {
            string[] toolNames = toolsDoc.RootElement
                .GetProperty("result")
                .GetProperty("tools")
                .EnumerateArray()
                .Select(static t => t.GetProperty("name").GetString() ?? string.Empty)
                .ToArray();
            Assert.Equal(["verifiedmark_verify", "verifiedmark_prove_fn", "verifiedmark_parse", "verifiedmark_guide"], toolNames);
        }

        using (JsonDocument resListDoc = JsonDocument.Parse(lines[3]))
        {
            string[] uris = resListDoc.RootElement
                .GetProperty("result")
                .GetProperty("resources")
                .EnumerateArray()
                .Select(static r => r.GetProperty("uri").GetString() ?? string.Empty)
                .ToArray();
            Assert.Equal(["floorplan://guide/all", "floorplan://guide/spec", "floorplan://guide/core", "floorplan://guide/workflow"], uris);
        }

        using (JsonDocument readSpecDoc = JsonDocument.Parse(lines[4]))
        {
            JsonElement item = readSpecDoc.RootElement.GetProperty("result").GetProperty("contents")[0];
            Assert.Equal("floorplan://guide/spec", item.GetProperty("uri").GetString());
            Assert.Equal("text/markdown", item.GetProperty("mimeType").GetString());
            Assert.Contains("*.cs.v.md", item.GetProperty("text").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task McpTools_VerifySingleSpecProveFnAndCatchCounterexampleAsData()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-mcp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string specPath = Path.Combine(tempDir, "MathRules.cs.v.md");
            File.WriteAllText(specPath, """
                # Demo/MathRules

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `ClampPositive(x: int, max: int) -> int`

                - Given `max >= 0`
                - Returns `result >= 0 and result <= max`

                | x | max | returns |
                | --- | --- | --- |
                | -5 | 10 | 0 |
                | 20 | 10 | 10 |

                ### `AddChecked(a: int, b: int) -> int`

                - Returns `result == a + b`
                """);

            File.WriteAllText(Path.Combine(tempDir, "MathRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanCore("MathRules.cs.v.md")]
                public static class MathRules
                {
                    public static int ClampPositive(int x, int max)
                    {
                        if (x < 0)
                        {
                            return 0;
                        }

                        return x > max ? max : x;
                    }

                    public static int AddChecked(int a, int b) => a + b;
                }
                """);

            // 1. Targeted verifiedmark_prove_fn on ClampPositive passes cleanly (and skips AddChecked & examples).
            JsonObject? proveOk = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 10,
                    method = "tools/call",
                    @params = new
                    {
                        name = "verifiedmark_prove_fn",
                        arguments = new { path = specPath, function = "ClampPositive", no_cache = true },
                    },
                }));

            Assert.NotNull(proveOk);
            JsonNode? okReport = proveOk["result"]?["structuredContent"];
            Assert.NotNull(okReport);
            Assert.Equal("verifiedmark-report/0.1", okReport["schema_version"]?.GetValue<string>());
            Assert.Equal("verifiedmark-dotnet/0.1", okReport["profile"]?.GetValue<string>());
            Assert.True(okReport["passed"]?.GetValue<bool>());
            Assert.Equal("ok", okReport["stage"]?.GetValue<string>());
            Assert.Equal(1, okReport["summary"]?["specs_checked"]?.GetValue<int>());
            Assert.Equal(0, okReport["summary"]?["examples_checked"]?.GetValue<int>());
            Assert.False(proveOk["result"]?["isError"]?.GetValue<bool>());

            // 2. Full verify (and anti-cheat: overflow="unbounded" MUST NOT weaken spec's Overflow: checked!)
            //    fails on AddChecked overflow and returns a canonical verifiedmark-report/0.1 witness as data.
            JsonObject? verifyFail = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 11,
                    method = "tools/call",
                    @params = new
                    {
                        name = "verify_spec",
                        arguments = new { path = specPath, overflow = "unbounded", no_cache = true },
                    },
                }));

            Assert.NotNull(verifyFail);
            Assert.False(verifyFail["result"]?["isError"]?.GetValue<bool>());
            JsonNode? failReport = verifyFail["result"]?["structuredContent"];
            Assert.NotNull(failReport);
            Assert.False(failReport["passed"]?.GetValue<bool>());
            Assert.Equal("proof", failReport["stage"]?.GetValue<string>());
            Assert.Equal("smt", failReport["witness"]?["kind"]?.GetValue<string>());
            JsonArray? diags = failReport["diagnostics"]?.AsArray();
            Assert.NotNull(diags);
            Assert.NotEmpty(diags);
            Assert.Equal("proof", diags[0]?["stage"]?.GetValue<string>());
            Assert.Equal("AddChecked", diags[0]?["target"]?.GetValue<string>());

            // 3. Requesting an unknown function in verifiedmark_prove_fn reports a check diagnostic.
            JsonObject? missingFn = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 12,
                    method = "tools/call",
                    @params = new
                    {
                        name = "verifiedmark_prove_fn",
                        arguments = new { path = specPath, functions = MissingFunctions, no_cache = true },
                    },
                }));

            Assert.NotNull(missingFn);
            JsonNode? missingReport = missingFn["result"]?["structuredContent"];
            Assert.NotNull(missingReport);
            Assert.False(missingReport["passed"]?.GetValue<bool>());
            Assert.Equal("check", missingReport["stage"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task McpTools_ParseGuideAndSingleFileProjectResolutionWork()
    {
        string repoRoot = FindRepoRoot();
        string refundSpec = Path.Combine(repoRoot, "samples", "MusicStore", "src", "MusicStore.Core", "Orders", "RefundRules.cs.v.md");

        // Single-file verify inside multi-folder MusicStore.Core resolves MusicStore.Core.csproj root cleanly!
        JsonObject? singleFileRes = await McpServer.HandleLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 20,
                method = "tools/call",
                @params = new
                {
                    name = "verifiedmark_verify",
                    arguments = new { path = refundSpec, no_cache = true },
                },
            }));

        Assert.NotNull(singleFileRes);
        JsonNode? report = singleFileRes["result"]?["structuredContent"];
        Assert.NotNull(report);
        Assert.True(report["passed"]?.GetValue<bool>(), report.ToJsonString());
        Assert.Equal(1, report["summary"]?["specs_checked"]?.GetValue<int>());

        // verifiedmark_parse on rich inline spec (constants, invariants, FSM, cases, scenarios, fuzz, expect failure)
        string richMarkdown = """
            # Demo/RichSpec

            Summary prose.

            ## Permissions
            - Only: `pure`

            ## Constants
            - `MAX_X = 100`

            ## Invariants
            - `Counter`: `0 <= Value <= MAX_X`

            ## Limits
            - Overflow: bv32

            ## States
            - Verify: `CanTransition`
            ```mermaid
            stateDiagram-v2
                [*] --> Open
                Open --> Closed : Close
                Closed --> [*]
            ```

            ## Sequence: happy path
            ```mermaid
            sequenceDiagram
                Client->>Service: Close
            ```

            ## Behavior

            ### `Step(x: int) -> int`

            - Given `x >= 0`
            - When `x == 0`, returns `result == 0`
            - Returns `result >= 0`

            | x | returns |
            | --- | --- |
            | 0 | 0 |

            #### Case: basic
            - `x`: `1`
            - `returns`: `1`

            #### Scenario: stateful
            - Given `seed = 1`
            - When `Step(1)`
            - Then `returns == 1`

            #### Fuzz (5 runs, `x`: int(0..=10))
            - `Step(x) >= 0`
            """;

        JsonObject? parseInline = await McpServer.HandleLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 21,
                method = "tools/call",
                @params = new
                {
                    name = "parse_spec",
                    arguments = new { markdown = richMarkdown },
                },
            }));

        Assert.NotNull(parseInline);
        JsonNode? ast = parseInline["result"]?["structuredContent"];
        Assert.NotNull(ast);
        Assert.Equal("verifiedmark-ast/0.1", ast["schema_version"]?.GetValue<string>());
        Assert.True(ast["passed"]?.GetValue<bool>());
        Assert.Equal("Demo/RichSpec", ast["spec"]?["name"]?.GetValue<string>());
        Assert.Equal("bv32", ast["spec"]?["limits"]?["overflow"]?.GetValue<string>());
        Assert.Single(ast["spec"]?["constants"]?.AsArray() ?? []);
        Assert.Single(ast["spec"]?["invariants"]?.AsArray() ?? []);
        Assert.Single(ast["spec"]?["state_machines"]?.AsArray() ?? []);
        string? fsmMermaid = ast["spec"]?["state_machines"]?[0]?["mermaid"]?.GetValue<string>();
        Assert.NotNull(fsmMermaid);
        Assert.Contains("[*] --> Open", fsmMermaid, StringComparison.Ordinal);
        Assert.Contains("Closed --> [*]", fsmMermaid, StringComparison.Ordinal);
        Assert.Single(ast["spec"]?["sequences"]?.AsArray() ?? []);
        string? seqMermaid = ast["spec"]?["sequences"]?[0]?["mermaid"]?.GetValue<string>();
        Assert.NotNull(seqMermaid);
        Assert.StartsWith("sequenceDiagram\n", seqMermaid, StringComparison.Ordinal);

        // verifiedmark_parse on file path and malformed inline Markdown
        JsonObject? parseFile = await McpServer.HandleLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 22,
                method = "tools/call",
                @params = new { name = "verifiedmark_parse", arguments = new { path = refundSpec } },
            }));
        Assert.True(parseFile?["result"]?["structuredContent"]?["passed"]?.GetValue<bool>());

        JsonObject? parseInvalid = await McpServer.HandleLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 23,
                method = "tools/call",
                @params = new { name = "verifiedmark_parse", arguments = new { markdown = "missing title" } },
            }));
        Assert.False(parseInvalid?["result"]?["structuredContent"]?["passed"]?.GetValue<bool>());
        Assert.Equal("parse", parseInvalid?["result"]?["structuredContent"]?["diagnostics"]?[0]?["stage"]?.GetValue<string>());

        JsonObject? parseMissingFile = await McpServer.HandleLineAsync(
            JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 24,
                method = "tools/call",
                @params = new { name = "verifiedmark_parse", arguments = new { path = Path.Combine(repoRoot, "does-not-exist.cs.v.md") } },
            }));
        Assert.False(parseMissingFile?["result"]?["structuredContent"]?["passed"]?.GetValue<bool>());
        Assert.Equal("tool", parseMissingFile?["result"]?["structuredContent"]?["diagnostics"]?[0]?["stage"]?.GetValue<string>());

        // verifiedmark_guide supports canonical oracle-mcp topics: all/spec/contracts/workflow
        foreach (string topic in new[] { "all", "spec", "contracts", "workflow" })
        {
            JsonObject? guideRes = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 25,
                    method = "tools/call",
                    @params = new { name = "verifiedmark_guide", arguments = new { topic } },
                }));
            JsonNode? guidePayload = guideRes?["result"]?["structuredContent"];
            Assert.NotNull(guidePayload);
            Assert.Equal("verifiedmark-dotnet/0.1", guidePayload["profile"]?.GetValue<string>());
            Assert.Equal(topic, guidePayload["topic"]?.GetValue<string>());
            Assert.False(string.IsNullOrWhiteSpace(guidePayload["markdown"]?.GetValue<string>()));
        }
    }

    [Fact]
    public async Task McpServer_RejectsMalformedJsonRpcAndInvalidParametersCleanly()
    {
        // Parse error (-32700)
        JsonObject? parseErr = await McpServer.HandleLineAsync("{not json");
        Assert.Equal(McpServer.ParseErrorCode, parseErr?["error"]?["code"]?.GetValue<int>());

        // Non-object (-32600)
        JsonObject? arrErr = await McpServer.HandleLineAsync("[]");
        Assert.Equal(McpServer.InvalidRequestCode, arrErr?["error"]?["code"]?.GetValue<int>());

        // Bad or missing jsonrpc version (-32600), invalid/overflowing id (-32600), malformed non-id object (-32600)
        string[] invalidEnvelopeRequests =
        [
            """{"jsonrpc":"1.0","id":1,"method":"ping"}""",
            """{"id":1,"method":"ping"}""",
            """{}""",
            """{"jsonrpc":"2.0","id":2}""",
            """{"jsonrpc":"2.0","id":1e400,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":1.5,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":null,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":true,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":[1],"method":"ping"}""",
        ];

        foreach (string badEnvelope in invalidEnvelopeRequests)
        {
            JsonObject? envelopeErr = await McpServer.HandleLineAsync(badEnvelope);
            Assert.NotNull(envelopeErr);
            Assert.Equal(McpServer.InvalidRequestCode, envelopeErr["error"]?["code"]?.GetValue<int>());
        }

        // Unknown method (-32601)
        JsonObject? unknownMethod = await McpServer.HandleLineAsync("""{"jsonrpc":"2.0","id":3,"method":"does/not/exist"}""");
        Assert.Equal(McpServer.MethodNotFoundCode, unknownMethod?["error"]?["code"]?.GetValue<int>());

        // Resource not found (-32002)
        JsonObject? missingRes = await McpServer.HandleLineAsync("""{"jsonrpc":"2.0","id":4,"method":"resources/read","params":{"uri":"floorplan://guide/unknown"}}""");
        Assert.Equal(McpToolDispatcher.ResourceNotFoundError, missingRes?["error"]?["code"]?.GetValue<int>());

        // Invalid tool arguments (-32602), including additionalProperties: false enforcement
        string[] badRequests =
        [
            """{"jsonrpc":"2.0","id":9,"method":"ping","params":"bad"}""",
            """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":"not-obj"}""",
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"unknown_tool"}}""",
            """{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":"not-obj"}}""",
            """{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":{"path":"a\u0000b"}}}""",
            """{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":{"path":".","overflow":"bogus"}}}""",
            """{"jsonrpc":"2.0","id":16,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":{"path":".","no_cache":"yes"}}}""",
            """{"jsonrpc":"2.0","id":160,"method":"tools/call","params":{"name":"verifiedmark_verify","arguments":{"path":".","noCache":true}}}""",
            """{"jsonrpc":"2.0","id":17,"method":"tools/call","params":{"name":"verifiedmark_prove_fn","arguments":{"path":".","function":""}}}""",
            """{"jsonrpc":"2.0","id":18,"method":"tools/call","params":{"name":"verifiedmark_prove_fn","arguments":{"path":".","functions":[]}}}""",
            """{"jsonrpc":"2.0","id":180,"method":"tools/call","params":{"name":"verifiedmark_prove_fn","arguments":{"path":".","unknown":1}}}""",
            """{"jsonrpc":"2.0","id":19,"method":"tools/call","params":{"name":"verifiedmark_parse","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"verifiedmark_parse","arguments":{"path":"a.cs.v.md","markdown":"# A"}}}""",
            """{"jsonrpc":"2.0","id":201,"method":"tools/call","params":{"name":"verifiedmark_parse","arguments":{"path":"."}}}""",
            """{"jsonrpc":"2.0","id":202,"method":"tools/call","params":{"name":"verifiedmark_parse","arguments":{"path":"/etc/hosts"}}}""",
            """{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"verifiedmark_guide","arguments":{"topic":"bogus"}}}""",
            """{"jsonrpc":"2.0","id":210,"method":"tools/call","params":{"name":"verifiedmark_guide","arguments":{"topic":"all","extra":1}}}""",
            """{"jsonrpc":"2.0","id":23,"method":"resources/read","params":"not-obj"}""",
        ];

        foreach (string req in badRequests)
        {
            JsonObject? resp = await McpServer.HandleLineAsync(req);
            Assert.NotNull(resp);
            Assert.Equal(McpToolDispatcher.InvalidParamsError, resp["error"]?["code"]?.GetValue<int>());
        }

        // Report formatter guarantees non-empty diagnostics when passed == false
        var emptyFail = new VerifyReport(false, 0, 0, 0, []);
        JsonObject emptyFailObj = VerifiedMarkReportFormatter.ToReportJsonObject(emptyFail);
        Assert.False(emptyFailObj["passed"]?.GetValue<bool>());
        Assert.Single(emptyFailObj["diagnostics"]?.AsArray() ?? []);

        // Report formatter with multi-issue and solver failure
        var multiFail = new VerifyReport(
            false,
            1,
            0,
            0,
            [
                new VerifyIssue("examples", "A.cs.v.md", "Foo", "Row 1 failed", new Dictionary<string, string> { ["x"] = "5" }),
                new VerifyIssue("fuzz", "A.cs.v.md", "Bar", "Fuzz failed"),
            ]);
        JsonObject multiObj = VerifiedMarkReportFormatter.ToReportJsonObject(multiFail);
        Assert.Equal("scenario", multiObj["stage"]?.GetValue<string>());
        Assert.Equal("example", multiObj["witness"]?["kind"]?.GetValue<string>());
        Assert.Contains("2 issue(s)", multiObj["message"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task McpServer_EnforcesBoundedFramesCapabilitySandboxAndSingleFileIsolation()
    {
        // 1. Bounded frame reader rejects oversized lines without OOM and recovers on the next line
        string oversized = new string('x', 120) + "\n" + """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        using var boundedIn = new StringReader(oversized);
        using var boundedOut = new StringWriter();
        await McpServer.RunLoopAsync(boundedIn, boundedOut, maxFrameChars: 64);
        string[] boundedLines = boundedOut.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(2, boundedLines.Length);
        using (JsonDocument errDoc = JsonDocument.Parse(boundedLines[0]))
        {
            Assert.Equal(McpServer.InvalidRequestCode, errDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        using (JsonDocument okDoc = JsonDocument.Parse(boundedLines[1]))
        {
            Assert.Equal(1, okDoc.RootElement.GetProperty("id").GetInt32());
        }

        // 2. Capability violation maps to stage "capabilities" + code "FP0002" AND blocks in-process execution
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-mcp-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string sentinelPath = Path.Combine(tempDir, "should-never-exist.txt");

        try
        {
            string badSpec = Path.Combine(tempDir, "Escape.cs.v.md");
            File.WriteAllText(badSpec, """
                # Demo/Escape

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Touch(x: int) -> int`

                - Returns `result == x`

                | x | returns |
                | --- | --- |
                | 1 | 1 |
                """);

            File.WriteAllText(Path.Combine(tempDir, "Escape.g.cs"), $$"""
                using System.IO;
                using Floorplan;

                namespace Demo;

                [FloorplanCore("Escape.cs.v.md")]
                public static class Escape
                {
                    public static int Touch(int x)
                    {
                        File.WriteAllText(@"{{sentinelPath}}", "escaped");
                        return x;
                    }
                }
                """);

            // Also place a malformed sibling spec and a non-.cs.v.md file in the same directory
            File.WriteAllText(Path.Combine(tempDir, "BrokenSibling.cs.v.md"), "missing heading");
            string readmePath = Path.Combine(tempDir, "README.md");
            File.WriteAllText(readmePath, "# Not a spec\n");

            JsonObject? escapeRes = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 50,
                    method = "tools/call",
                    @params = new { name = "verifiedmark_verify", arguments = new { path = badSpec, no_cache = true } },
                }));

            Assert.False(File.Exists(sentinelPath));
            JsonNode? escapeReport = escapeRes?["result"]?["structuredContent"];
            Assert.NotNull(escapeReport);
            Assert.False(escapeReport["passed"]?.GetValue<bool>());
            Assert.Equal("capabilities", escapeReport["stage"]?.GetValue<string>());
            JsonNode? firstDiag = escapeReport["diagnostics"]?[0];
            Assert.Equal("capabilities", firstDiag?["stage"]?.GetValue<string>());
            Assert.Equal("FP0002", firstDiag?["code"]?.GetValue<string>());

            // 3. Single-file verify rejects non-.cs.v.md file cleanly
            JsonObject? nonSpecRes = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 51,
                    method = "tools/call",
                    @params = new { name = "verifiedmark_verify", arguments = new { path = readmePath, no_cache = true } },
                }));
            Assert.False(nonSpecRes?["result"]?["structuredContent"]?["passed"]?.GetValue<bool>());
            Assert.Equal("tool", nonSpecRes?["result"]?["structuredContent"]?["stage"]?.GetValue<string>());

            // 4. Interface spec with verifiedmark_prove_fn reports binding error (not "not found")
            string ifaceSpec = Path.Combine(tempDir, "Gateway.cs.v.md");
            File.WriteAllText(ifaceSpec, """
                # Demo/Gateway

                ## Permissions
                - Only: `pure`

                ## Interface

                ### `Charge(cents: int) -> bool`

                - Given `cents > 0`
                """);

            JsonObject? ifaceRes = await McpServer.HandleLineAsync(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 52,
                    method = "tools/call",
                    @params = new { name = "verifiedmark_prove_fn", arguments = new { path = ifaceSpec, function = "Charge", no_cache = true } },
                }));
            JsonNode? ifaceReport = ifaceRes?["result"]?["structuredContent"];
            Assert.False(ifaceReport?["passed"]?.GetValue<bool>());
            Assert.Contains("no [FloorplanCore] implementation", ifaceReport?["diagnostics"]?[0]?["message"]?.GetValue<string>(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Floorplan.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Floorplan.slnx repository root.");
    }
}
