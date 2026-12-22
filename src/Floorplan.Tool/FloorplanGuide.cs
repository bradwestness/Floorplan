namespace Floorplan.Tool;

/// <summary>
/// Authoritative, version-locked Floorplan documentation and scaffold templates used by
/// <c>dotnet fp guide</c> and <c>dotnet fp init</c>.
/// </summary>
internal static class FloorplanGuide
{
    public const string AgentsMarkerStart = "<!-- floorplan:start -->";
    public const string AgentsMarkerEnd = "<!-- floorplan:end -->";
    public const string GitAttributesRule = "*.g.cs linguist-generated=true";
    public const string VsCodeFileNestingValue = "${capture}.g.cs, ${capture}.*.g.cs";

    public const string AgentsSnippet = """
        <!-- floorplan:start -->
        ## Floorplan (`*.cs.v.md` → `*.g.cs`)

        This repository uses **Floorplan** (`dotnet fp`) for spec-first, mechanically verified C# development:
        - Humans author and review **`*.cs.v.md`** specifications.
        - Agents author and update **`*.g.cs`** implementations (collapsed in PR diffs via `.gitattributes`, still strictly checked by Floorplan Roslyn analyzers).
        - Before authoring or modifying any Floorplan slice, read `.agents/skills/floorplan/SKILL.md` or run `dotnet fp guide`.
        - Verify specs and implementations with `dotnet fp check .`, `dotnet build`, and `dotnet test`.
        <!-- floorplan:end -->
        """;

    public const string SpecSection = """
        # Floorplan Spec Format (`*.cs.v.md`)

        Floorplan `*.cs.v.md` specifications implement VerifiedMark Core v0.5 and the canonical .NET / C# Profile (`verifiedmark-dotnet/0.5`):

        ```markdown
        # Orders/RefundRules

        Determines whether an order refund is permitted.

        ## Permissions
        - Only: `pure`

        ## Behavior

        ### `CanRefund(amountCents: long, capturedCents: long, refundedCents: long) -> bool`

        - Given `capturedCents >= 0`
        - When `amountCents <= 0`, returns `result == false`
        - Returns `result == (amountCents > 0 and amountCents <= capturedCents - refundedCents)`

        | amountCents | capturedCents | refundedCents | returns |
        | --- | --- | --- | --- |
        | 500 | 1000 | 0 | true |
        | 1500 | 1000 | 0 | false |
        ```

        Key rules:
        - Top-level `# <Namespace/Name>` heading is required.
        - `## Permissions` declares allowed capabilities (`- Only: \`pure\``, or comma-separated capabilities).
        - Optional `## Constants` declares module constants (`- \`MAX_COUNT = 1000\``) substituted into contracts, invariants, and fuzz properties.
        - Optional `## Invariants` declares type-bound structural invariants (`- \`Counter\`: \`0 <= Value <= MAX_COUNT\``) automatically assumed on entry and proved on exit by Z3.
        - Optional `## Limits` declares verification bounds (`- Overflow: checked | unbounded | bv`).
        - Optional `## State Machine` or per-function `#### State Machine` declares Mermaid `stateDiagram-v2` finite state machines (with optional `- Verify: \`MethodName\`` and `- Terminal check: \`IsTerminal\``), exhaustively checked via Z3.
        - Optional `#### Fuzz (N runs, \`x\`: int(lo..=hi))` declares deterministic property-based fuzz tests with endpoint coverage and concrete witness reporting.
        - Optional `#### Scenario: <label>` declares multi-step stateful virtual-host scenarios (`Given db/fs/http/seed`, `When fn(...)`, `Then returns/stdout/db/fs/http`) executed inside Faultline's deterministic `SimWorld` against `[FloorplanSpec]` types (injecting `Floorplan.Simulation` capability interfaces + `TimeProvider`).
        - Optional `#### Simulate (N seeds, seed_start: M)` declares multi-seed deterministic chaos sweeps powered by Faultline with an automatic two-run Replay Determinism Gate on the first seed.
        - `## Behavior` lists public operations as `### \`Name(param: type) -> returnType\`` (supporting `int`, `long`, `decimal`, `bool`, `string`, `enum`, and `readonly record struct`).
        - Contracts use `- Given \`...\``, `- Returns \`...\``, and `- When \`cond\`, returns \`post\``, with dotted struct fields (`order.Subtotal`, `result.Total`) and string helpers (`len`, `is_empty`, `starts_with`, `ends_with`, `contains`, `is_ascii`, `is_ascii_printable`, `is_ascii_alphanumeric`, `has_control_chars`).
        - Inline Markdown tables directly under `### \`...\`` provide executable examples (including positional `Order(1, 10.00)` and named `Order { Id: 1, Total: 10.00 }` struct literals).
        """;

    public const string CoreSection = """
        # Verified Specs, Capabilities & `*.g.cs` Conventions

        - **Recommended Two-Project Layout:** Keep verified `[FloorplanSpec]` modules (`*.cs.v.md` / `*.g.cs`), pure value models, `[FloorplanCapability]` interfaces, and capability-confined services in a dedicated zero-SDK business-logic library (e.g., `MyApp.Core`), and keep DI bootstrapping, HTTP/worker endpoints, and third-party SDK adapters (`Infrastructure/`) in a thin host project (`MyApp.Web` / `MyApp.Host`). `dotnet fp verify .` automatically groups discovered specs by their enclosing `*.csproj` directory so `MyApp.Core` verifies cleanly without pulling web/test projects into the compilation.
        - Put generated and agent-authored Floorplan implementations in **`*.g.cs`** files so `.gitattributes` (`*.g.cs linguist-generated=true`) collapses them in human PR diffs, and `Floorplan.Analyzers` automatically nests them underneath sibling `*.cs.v.md` specs in Visual Studio, Rider, and VS Code via MSBuild `<DependentUpon>` (plus `.vscode/settings.json` from `dotnet fp init`).
        - Mark any spec-governed class or struct with `[FloorplanSpec("RelativeSpec.cs.v.md")]`. The spec's `## Permissions` section is the single source of truth:
          - Pure specs (`- Only: pure`) are restricted to Z3-provable value types & other pure `[FloorplanSpec]` types, with zero ambient I/O. `Floorplan.Analyzers` automatically generates companion `<Spec>Guards` boundary precondition helpers (`Check*`, `Ensure*`, `Try*`, guarded pass-throughs) from `- Given` clauses, and generates native xUnit `[Fact]` tests from inline Markdown example tables whenever xUnit is referenced.
          - Capability-confined specs (`- Only: IAlbumCatalog, clock`, `- Allow: db`, `- Deny: http`) may inject only `[FloorplanSpec]`, `[FloorplanCapability]`, `TimeProvider`, or `CancellationToken`, and every injected or ambient capability is checked against `## Permissions`.
        - Mark SDK adapter interfaces with `[FloorplanCapability("RelativeSpec.cs.v.md")]` (or `[FloorplanCapability(Capability = "db")]`), implemented by thin human-reviewed `.cs` adapters in `Infrastructure/`.
        - Floorplan Roslyn analyzers run with `GeneratedCodeAnalysisFlags.Analyze | ReportDiagnostics`, so `*.g.cs` files are always enforced at compile time.
        - Diagnostics:
          - `FP0001`: Invalid or empty `*.cs.v.md` specification.
          - `FP0002`: Ambient capability escape (`DateTime.Now`/`UtcNow`, `Console`, `File`, `Directory`, `Environment`, `HttpClient`, `Guid.NewGuid`, `Random.Shared`) inside a pure `[FloorplanSpec]`.
          - `FP0003`: Non-Z3-provable datatype inside a pure `[FloorplanSpec]` (use primitives, enums, `readonly record struct`, `ReadOnlySpan<T>`, or other pure `[FloorplanSpec]` types).
          - `FP0004`: Non-Floorplan dependency injected into `[FloorplanSpec]` (wrap SDKs like EF `DbContext` or `HttpClient` behind a `[FloorplanCapability]` interface).
          - `FP0005`: Per-slice `## Permissions` capability violation on a `[FloorplanSpec]` type (missing or denied `[FloorplanCapability]`, `TimeProvider`, transitive dependency, or ambient BCL call).
          - `FP0006`: ASP.NET Core Minimal API or controller endpoint violating a spec's `- Auth:` or `- Tenant: required` directive.
        """;

    public const string WorkflowSection = """
        # Agent Workflow (`dotnet fp`)

        1. Confirm or update the governing `*.cs.v.md` specification first.
        2. Implement or update the corresponding `*.g.cs` file (`[FloorplanSpec("...")]`).
        3. Run `dotnet fp verify [dir]` (with optional `--json`, `--overflow`, `--no-cache`, `--cache-dir <dir>`, or `--no-download`) to run Roslyn boundary analyzers (`FP0002`–`FP0004`), Z3 formal proofs (persisted in `.floorplan-cache/`), Mermaid `stateDiagram-v2` FSM verification, and inline Markdown example tables. If `z3` is not on `PATH` (or `FLOORPLAN_Z3`), `dotnet fp` automatically provisions a pinned, SHA-256-verified Z3 binary into `~/.floorplan/tools/z3/` (or run `dotnet fp setup` ahead of time).
        4. Run `dotnet build` and `dotnet test` to verify full compilation and tests.
        5. Run `dotnet fp init --sync` after upgrading `Floorplan.Tool` to refresh `.agents/skills/floorplan/SKILL.md` and the `AGENTS.md` pointer block (add `--mcp` to register `dotnet fp mcp` in `.mcp.json`).
        6. Scaffold new Floorplan projects or spec pairs with `dotnet new install Floorplan.Templates` (`floorplan-lib`, `floorplan-web`, `floorplan-spec`).
        """;

    public const string SampleSpec = """
        # Sample/RefundRules

        Determines whether a requested order refund amount is within the remaining refundable balance.

        ## Permissions
        - Only: `pure`

        ## Behavior

        ### `CanRefund(amountCents: long, capturedCents: long, refundedCents: long) -> bool`

        - Given `capturedCents >= 0`
        - Given `refundedCents >= 0`
        - When `amountCents <= 0`, returns `result == false`
        - Returns `result == (amountCents > 0 and amountCents <= capturedCents - refundedCents)`

        | amountCents | capturedCents | refundedCents | returns |
        | --- | --- | --- | --- |
        | 500 | 1000 | 0 | true |
        | 500 | 1000 | 500 | true |
        | 501 | 1000 | 500 | false |
        | 0 | 1000 | 0 | false |
        """;

    public const string SampleImplementation = """
        // <auto-generated/>
        // Managed by Floorplan from RefundRules.cs.v.md
        #nullable enable

        using Floorplan;

        namespace FloorplanSample;

        [FloorplanSpec("RefundRules.cs.v.md")]
        public static class RefundRules
        {
            public static bool CanRefund(long amountCents, long capturedCents, long refundedCents)
            {
                if (amountCents <= 0 || capturedCents < 0 || refundedCents < 0)
                {
                    return false;
                }

                return amountCents <= capturedCents - refundedCents;
            }
        }
        """;

    public static string BuildSkillMarkdown()
    {
        return string.Join(
            "\n\n",
            """
            ---
            name: floorplan
            description: >-
              Author and verify Floorplan VerifiedMark (*.cs.v.md, verifiedmark-dotnet/0.5)
              specifications and agent-managed *.g.cs implementations in .NET projects using
              dotnet fp and Floorplan Roslyn analyzers.
            ---
            """,
            SpecSection,
            CoreSection,
            WorkflowSection) + "\n";
    }

    public static bool TryGetTopic(string topic, out string content)
    {
        switch (topic.ToLowerInvariant())
        {
            case "all":
                content = string.Join("\n\n---\n\n", SpecSection, CoreSection, WorkflowSection);
                return true;
            case "spec":
                content = SpecSection;
                return true;
            case "core":
                content = CoreSection;
                return true;
            case "workflow":
                content = WorkflowSection;
                return true;
            default:
                content = string.Empty;
                return false;
        }
    }
}
