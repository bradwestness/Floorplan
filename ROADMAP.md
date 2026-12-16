# Roadmap

Forward-looking priorities for **Floorplan** in **Now / Next / Later** order. Shipped items move to [CHANGELOG.md](CHANGELOG.md).

## Now
- Expand `CSharpBodyLowerer` & `SmtEncoder` to cover `decimal` (fixed-point scaled arithmetic), `enum`, `readonly record struct` field access, `switch` expressions, `checked` overflow (`bv32`/`bv64`), and cross-`[FloorplanCore]` modular contract composition.
- Persist Z3 proof cache on disk (`.floorplan-cache/`) and support Mermaid `stateDiagram-v2` exhaustive FSM verification in `dotnet fp verify`.
- Source-generated boundary precondition guards (`*.g.cs`) from `Given` clauses and xUnit test generation from `*.cs.md` tables.

## Next
- `dotnet fp mcp` JSON-RPC 2.0 MCP verification oracle exposing `verify_spec`, `parse_spec`, and version-locked `floorplan://guide/*` resources.
- Per-slice `## Permissions` Roslyn analyzer enforcing exact allowed `[FloorplanCapability]` interfaces on `[FloorplanShell]` handlers and ASP.NET endpoint auth/tenant rules.
- `dotnet new` project templates (`Floorplan.Templates`) and optional `.mcp.json` registration in `dotnet fp init --mcp`.

## Later
- Deterministic shell orchestration & automatic fault-injection integration with Faultline.
- Branch-coverage / mutation completeness checks on agent-authored `*.g.cs` implementations.
- Static HTML API & specification doc generator (`dotnet fp doc`).
