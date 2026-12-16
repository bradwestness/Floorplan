# Roadmap

Forward-looking priorities for **Floorplan** in **Now / Next / Later** order. Shipped items move to [CHANGELOG.md](CHANGELOG.md).

## Now
- Bit-vector (`bv32`/`bv64`) exact two's-complement wrapping mode alongside `checked` and `unbounded` integer modes.
- Floorplan-all-the-way-down sample application under `samples/` (end-to-end `[FloorplanCore]` / `[FloorplanCapability]` / `[FloorplanShell]` showcase with Mermaid FSMs, Z3 proofs, source-generated `Given` guards, and generated xUnit example tests).

## Next
- Align `SpecParser` with [VerifiedMark Core `v0.1`](https://github.com/bradwestness/verifiedmark) Level 2 (`#### State Machine`, `## Constants`, `## Invariants`, `#### Fuzz`, and shared `verifiedmark/conformance/` fixture CI checks).
- `dotnet fp mcp` JSON-RPC 2.0 MCP verification oracle exposing `verify_spec`, `parse_spec`, and version-locked `floorplan://guide/*` resources.
- Per-slice `## Permissions` Roslyn analyzer enforcing exact allowed `[FloorplanCapability]` interfaces on `[FloorplanShell]` handlers and ASP.NET endpoint auth/tenant rules.
- `dotnet new` project templates (`Floorplan.Templates`) and optional `.mcp.json` registration in `dotnet fp init --mcp`.

## Later
- Deterministic shell orchestration & automatic fault-injection integration with Faultline.
- Branch-coverage / mutation completeness checks on agent-authored `*.g.cs` implementations.
- Static HTML API & specification doc generator (`dotnet fp doc`).
