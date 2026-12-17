# AGENTS.md

<!-- floorplan:start -->
## Floorplan (`*.cs.v.md` → `*.g.cs`)

This repository uses **Floorplan** (`dotnet fp`) for spec-first, mechanically verified C# development:
- Humans author and review **`*.cs.v.md`** specifications.
- Agents author and update **`*.g.cs`** implementations (collapsed in PR diffs via `.gitattributes`, still strictly checked by Floorplan Roslyn analyzers).
- Before authoring or modifying any Floorplan slice, read `.agents/skills/floorplan/SKILL.md` or run `dotnet fp guide`.
- Verify specs and implementations with `dotnet fp verify src/__AppName__.Core --overflow`, `dotnet build`, and `dotnet test`.
<!-- floorplan:end -->
