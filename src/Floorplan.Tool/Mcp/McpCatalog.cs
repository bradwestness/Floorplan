using System.Text.Json.Nodes;

namespace Floorplan.Tool.Mcp;

/// <summary>
/// Builds static MCP <c>tools/list</c> and <c>resources/list</c> metadata matching
/// VerifiedMark's <c>oracle-mcp.v0.5.schema.json</c> and version-locked <c>floorplan://guide/*</c> URIs.
/// </summary>
internal static class McpCatalog
{
    public const string ProtocolVersion = "2025-06-18";
    public const string ServerInstructions =
        "Floorplan VerifiedMark (.NET / C#) verification oracle. Author or update *.cs.v.md specs first, " +
        "read floorplan://guide/all for syntax & Roslyn rules, and iterate with verifiedmark_verify / verifiedmark_prove_fn.";

    public static JsonObject BuildToolsListResult()
    {
        return new JsonObject
        {
            ["tools"] = new JsonArray(
                BuildVerifyTool(),
                BuildProveFnTool(),
                BuildParseTool(),
                BuildGuideTool()),
        };
    }

    public static JsonObject BuildResourcesListResult()
    {
        return new JsonObject
        {
            ["resources"] = new JsonArray(
                BuildResource("floorplan://guide/all", "Floorplan Complete Guide", "Complete version-locked Floorplan spec syntax, core/shell rules, and workflow guide."),
                BuildResource("floorplan://guide/spec", "Floorplan Spec Format (*.cs.v.md)", "VerifiedMark Core v0.5 + verifiedmark-dotnet/0.5 specification format reference."),
                BuildResource("floorplan://guide/core", "Floorplan Specs, Capabilities & Analyzers", "Rules for [FloorplanSpec], [FloorplanCapability], *.g.cs, and FP0001-FP0006."),
                BuildResource("floorplan://guide/workflow", "Floorplan Agent Workflow", "Recommended spec-first verification workflow using dotnet fp.")),
        };
    }

    private static JsonObject BuildVerifyTool()
    {
        return new JsonObject
        {
            ["name"] = "verifiedmark_verify",
            ["description"] = "Run the full Floorplan VerifiedMark verification pipeline (Roslyn boundary analyzers, Z3 proofs, Mermaid FSM checks, Markdown examples, fuzzing, and vacuity checks) on a *.cs.v.md file or project directory. Returns verifiedmark-report/0.5 JSON.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("path"),
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["path"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Path to a *.cs.v.md specification file or project directory.",
                    },
                    ["implementation_path"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Optional explicit implementation file path when auto-resolution is overridden.",
                    },
                    ["overflow"] = BuildOverflowSchema(),
                    ["seed"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 0,
                        ["description"] = "Optional deterministic seed override for fuzzing or simulation.",
                    },
                    ["no_cache"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "Disable content-addressed Z3 proof caching for this invocation.",
                    },
                },
            },
            ["annotations"] = BuildReadOnlyAnnotations(),
        };
    }

    private static JsonObject BuildProveFnTool()
    {
        return new JsonObject
        {
            ["name"] = "verifiedmark_prove_fn",
            ["description"] = "Run fast targeted Z3 SMT verification for one or more functions in a *.cs.v.md specification or project directory (skipping unrelated functions, example tables, and FSMs). Returns verifiedmark-report/0.5 JSON.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("path"),
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["path"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Path to a *.cs.v.md specification file or project directory.",
                    },
                    ["function"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Single function name to prove.",
                    },
                    ["functions"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["minItems"] = 1,
                        ["items"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["minLength"] = 1,
                        },
                        ["description"] = "Subset of function names to prove.",
                    },
                    ["overflow"] = BuildOverflowSchema(),
                    ["no_cache"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = false,
                        ["description"] = "Disable content-addressed Z3 proof caching for this invocation.",
                    },
                },
            },
            ["annotations"] = BuildReadOnlyAnnotations(),
        };
    }

    private static JsonObject BuildParseTool()
    {
        return new JsonObject
        {
            ["name"] = "verifiedmark_parse",
            ["description"] = "Parse a VerifiedMark *.cs.v.md specification (from a file path or inline Markdown) into canonical verifiedmark-ast/0.5 JSON without invoking Z3.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["path"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Path to a *.cs.v.md specification file.",
                    },
                    ["markdown"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["description"] = "Inline VerifiedMark Markdown text to parse.",
                    },
                },
                ["oneOf"] = new JsonArray(
                    new JsonObject { ["required"] = new JsonArray("path") },
                    new JsonObject { ["required"] = new JsonArray("markdown") }),
            },
            ["annotations"] = BuildReadOnlyAnnotations(),
        };
    }

    private static JsonObject BuildGuideTool()
    {
        return new JsonObject
        {
            ["name"] = "verifiedmark_guide",
            ["description"] = "Return the version-locked VerifiedMark Core v0.5 + Floorplan (.NET / C#) authoring and workflow reference.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["topic"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("all", "spec", "contracts", "workflow"),
                        ["default"] = "all",
                        ["description"] = "Guide section to return.",
                    },
                },
            },
            ["annotations"] = BuildReadOnlyAnnotations(),
        };
    }

    private static JsonObject BuildOverflowSchema()
    {
        return new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray("unbounded", "checked", "bv"),
            ["description"] = "Optional monotonic arithmetic overflow mode override (cannot weaken an explicit spec limit).",
        };
    }

    private static JsonObject BuildReadOnlyAnnotations()
    {
        return new JsonObject
        {
            ["readOnlyHint"] = true,
            ["destructiveHint"] = false,
            ["idempotentHint"] = true,
            ["openWorldHint"] = false,
        };
    }

    private static JsonObject BuildResource(string uri, string name, string description)
    {
        return new JsonObject
        {
            ["uri"] = uri,
            ["name"] = name,
            ["description"] = description,
            ["mimeType"] = "text/markdown",
        };
    }
}
