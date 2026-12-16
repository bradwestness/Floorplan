# Roadmap

Forward-looking priorities for **Floorplan** in **Now / Next / Later** order. Shipped items move to [CHANGELOG.md](CHANGELOG.md).

## Now
- Per-slice `## Permissions` Roslyn analyzer enforcing exact allowed `[FloorplanCapability]` interfaces on `[FloorplanShell]` handlers and ASP.NET endpoint auth/tenant rules.
- `dotnet new` project templates (`Floorplan.Templates`) and optional `.mcp.json` registration in `dotnet fp init --mcp`.

## Next
- Deterministic `#### Scenario:` & `#### Simulate` virtual host execution powered by Faultline.
- Structured `witness.seed` / `witness.inputs` emission for `#### Fuzz` and example-table failures (completing `ORACLE.md` § 1.3 Rule 3).

## Later
- Branch-coverage / mutation completeness checks on agent-authored `*.g.cs` implementations.
- Static HTML API & specification doc generator (`dotnet fp doc`).
