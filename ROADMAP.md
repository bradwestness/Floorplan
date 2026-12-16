# Roadmap

Forward-looking priorities for **Floorplan** in **Now / Next / Later** order. Shipped items move to [CHANGELOG.md](CHANGELOG.md).

## Now
- Roslyn `IOperation` / `ControlFlowGraph` → SMT-LIB2 → Z3 prover for pure `[FloorplanCore]` methods (`int`, `long`, `decimal`, `bool`, `enum`, `readonly record struct`, `ReadOnlySpan<T>`).
- BLAKE3 content-addressed Z3 proof cache and structured JSON counterexample diagnostics.
- Source-generated xUnit tests (`*.g.cs`) directly from `*.cs.md` example tables and Mermaid `stateDiagram-v2` state machines.

## Next
- `dotnet new` project templates (`Floorplan.Templates`) and optional `.mcp.json` registration in `dotnet fp init --mcp`.
- Per-slice `## Permissions` Roslyn analyzer enforcing allowed DI capability interfaces on `[FloorplanShell]` handlers and ASP.NET endpoint auth/tenant rules.
- `dotnet fp mcp` JSON-RPC 2.0 MCP verification oracle for AI coding agents.
- Boundary runtime precondition guards emitted as `*.g.cs` wrappers/interceptors from `Given` clauses.

## Later
- Deterministic shell orchestration & automatic fault-injection integration with Faultline.
- Branch-coverage / mutation completeness checks on agent-authored `*.g.cs` implementations.
- Static HTML API & specification doc generator (`dotnet fp doc`).
