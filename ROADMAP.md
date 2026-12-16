# Roadmap

Forward-looking priorities for **Floorplan** in **Now / Next / Later** order. Shipped items move to [CHANGELOG.md](CHANGELOG.md).

## Now
- `dotnet fp mcp` JSON-RPC 2.0 MCP verification oracle exposing `verify_spec`, `parse_spec`, and version-locked `floorplan://guide/*` resources.
- Per-slice `## Permissions` Roslyn analyzer enforcing exact allowed `[FloorplanCapability]` interfaces on `[FloorplanShell]` handlers and ASP.NET endpoint auth/tenant rules.

## Next
- `dotnet new` project templates (`Floorplan.Templates`) and optional `.mcp.json` registration in `dotnet fp init --mcp`.
- Deterministic `#### Scenario:` & `#### Simulate` virtual host execution powered by Faultline.

## Later
- Branch-coverage / mutation completeness checks on agent-authored `*.g.cs` implementations.
- Static HTML API & specification doc generator (`dotnet fp doc`).
