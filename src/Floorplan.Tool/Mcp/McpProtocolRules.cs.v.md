# Floorplan/Tool/Mcp/McpProtocolRules

Z3-proved JSON-RPC 2.0 MCP method routing, tool dispatch classification, guide resource URI parsing, canonical `verifiedmark-report/0.5` stage normalization, and anti-cheat overflow ceiling rules for `dotnet fp mcp`.

## Permissions
- Only: `pure`

## Behavior

### `ClassifyMethod(method: string) -> McpMethod`

Maps an incoming JSON-RPC 2.0 method string to a strongly-typed `McpMethod`.

- When `method == "initialize"`, returns `result == McpMethod.Initialize`
- When `method == "notifications/initialized"`, returns `result == McpMethod.NotificationsInitialized`
- When `method == "ping"`, returns `result == McpMethod.Ping`
- When `method == "tools/list"`, returns `result == McpMethod.ToolsList`
- When `method == "tools/call"`, returns `result == McpMethod.ToolsCall`
- When `method == "resources/list"`, returns `result == McpMethod.ResourcesList`
- When `method == "resources/read"`, returns `result == McpMethod.ResourcesRead`

| method | returns |
| --- | --- |
| "initialize" | Initialize |
| "notifications/initialized" | NotificationsInitialized |
| "ping" | Ping |
| "tools/list" | ToolsList |
| "tools/call" | ToolsCall |
| "resources/list" | ResourcesList |
| "resources/read" | ResourcesRead |
| "unknown/method" | Unknown |

### `ClassifyTool(name: string) -> McpToolKind`

Classifies a canonical `verifiedmark_*` oracle tool name (plus `verify_spec` / `parse_spec` aliases).

- When `name == "verifiedmark_verify" or name == "verify_spec"`, returns `result == McpToolKind.Verify`
- When `name == "verifiedmark_prove_fn"`, returns `result == McpToolKind.ProveFn`
- When `name == "verifiedmark_parse" or name == "parse_spec"`, returns `result == McpToolKind.Parse`
- When `name == "verifiedmark_guide"`, returns `result == McpToolKind.Guide`

| name | returns |
| --- | --- |
| "verifiedmark_verify" | Verify |
| "verify_spec" | Verify |
| "verifiedmark_prove_fn" | ProveFn |
| "verifiedmark_parse" | Parse |
| "parse_spec" | Parse |
| "verifiedmark_guide" | Guide |
| "other" | Unknown |

### `ClassifyGuideResourceUri(uri: string) -> McpGuideTopic`

Resolves a version-locked `floorplan://guide/*` MCP resource URI to its guide topic.

- When `uri == "floorplan://guide/all"`, returns `result == McpGuideTopic.All`
- When `uri == "floorplan://guide/spec"`, returns `result == McpGuideTopic.Spec`
- When `uri == "floorplan://guide/core"`, returns `result == McpGuideTopic.Core`
- When `uri == "floorplan://guide/workflow"`, returns `result == McpGuideTopic.Workflow`

| uri | returns |
| --- | --- |
| "floorplan://guide/all" | All |
| "floorplan://guide/spec" | Spec |
| "floorplan://guide/core" | Core |
| "floorplan://guide/workflow" | Workflow |
| "floorplan://guide/unknown" | Unknown |

### `NormalizeReportStage(rawStage: string) -> string`

Normalizes an internal Floorplan verification stage to a normative `verifiedmark-report/0.5` pipeline stage (`parse`, `dependencies`, `check`, `capabilities`, `export`, `proof`, `budget`, `scenario`, `simulate`, `vacuity`, `coverage`, `mutation`, `tool`).

- When `rawStage == "parse" or rawStage == "generator"`, returns `result == "parse"`
- When `rawStage == "dependencies" or rawStage == "imports"`, returns `result == "dependencies"`
- When `rawStage == "analyzer" or rawStage == "boundary" or rawStage == "capabilities"`, returns `result == "capabilities"`
- When `rawStage == "export" or rawStage == "signature"`, returns `result == "export"`
- When `rawStage == "proof" or rawStage == "overflow" or rawStage == "fsm"`, returns `result == "proof"`
- When `rawStage == "budget"`, returns `result == "budget"`
- When `rawStage == "examples" or rawStage == "fuzz" or rawStage == "scenario"`, returns `result == "scenario"`
- When `rawStage == "simulate"`, returns `result == "simulate"`
- When `rawStage == "vacuity"`, returns `result == "vacuity"`
- When `rawStage == "branch-coverage" or rawStage == "coverage"`, returns `result == "coverage"`
- When `rawStage == "mutation"`, returns `result == "mutation"`
- When `rawStage == "discover" or rawStage == "solver" or rawStage == "tool"`, returns `result == "tool"`

| rawStage | returns |
| --- | --- |
| "parse" | "parse" |
| "generator" | "parse" |
| "dependencies" | "dependencies" |
| "imports" | "dependencies" |
| "analyzer" | "capabilities" |
| "boundary" | "capabilities" |
| "capabilities" | "capabilities" |
| "compile" | "check" |
| "binding" | "check" |
| "signature" | "export" |
| "export" | "export" |
| "proof" | "proof" |
| "overflow" | "proof" |
| "fsm" | "proof" |
| "budget" | "budget" |
| "examples" | "scenario" |
| "fuzz" | "scenario" |
| "scenario" | "scenario" |
| "vacuity" | "vacuity" |
| "branch-coverage" | "coverage" |
| "coverage" | "coverage" |
| "mutation" | "mutation" |
| "simulate" | "simulate" |
| "discover" | "tool" |
| "solver" | "tool" |

### `ResolveEffectiveOverflow(specOverflow: OverflowMode, hasExplicitOverflow: bool, requestedOverflow: OverflowMode, hasOverride: bool) -> OverflowMode`

Enforces monotonic anti-cheat overflow selection: an explicit `## Limits` overflow mode declared in the specification (including explicit `unbounded`) can never be weakened or replaced by an MCP or CLI override flag.

- When `not hasOverride`, returns `result == specOverflow`
- When `hasOverride and (hasExplicitOverflow or specOverflow != OverflowMode.Unbounded)`, returns `result == specOverflow`
- When `hasOverride and not hasExplicitOverflow and specOverflow == OverflowMode.Unbounded`, returns `result == requestedOverflow`

| specOverflow | hasExplicitOverflow | requestedOverflow | hasOverride | returns |
| --- | --- | --- | --- | --- |
| Unbounded | false | Checked | false | Unbounded |
| Unbounded | false | Checked | true | Checked |
| Unbounded | false | BitVec | true | BitVec |
| Unbounded | true | BitVec | true | Unbounded |
| Checked | false | Unbounded | true | Checked |
| Checked | true | Unbounded | true | Checked |
| BitVec | true | Checked | true | BitVec |
| BitVec | true | Unbounded | true | BitVec |
