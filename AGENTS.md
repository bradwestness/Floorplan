# AGENTS.md — Floorplan

Guidance for AI agents and contributors working in this repository.

## Project Overview

**Floorplan** (`dotnet fp`) is an agent-first Executable Markdown (`*.cs.md`) specification, Roslyn capability-confinement, and Z3 formal verification toolkit for .NET / C# applications.

- Humans review **`*.cs.md`** specifications and core library/analyzer infrastructure under `src/`.
- Generated and agent-owned C# implementation artifacts use the **`*.g.cs`** suffix and are marked `linguist-generated=true` in `.gitattributes` so PR diffs stay centered on specs.
- Floorplan's Roslyn analyzers explicitly run with `GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics` so `*.g.cs` implementations are always strictly checked.

## Repository Layout

- `src/Floorplan/` — Core library (`net10.0;net11.0`): `*.cs.md` parser, AST types, verification models, and `[FloorplanCore]` / `[FloorplanShell]` attributes.
- `src/Floorplan.Analyzers/` — Roslyn analyzer & incremental source generator (`netstandard2.0`): enforces `*.cs.md` syntax and `[FloorplanCore]` capability boundaries (`FP0001`, `FP0002`), and generates `*.g.cs` artifacts from `AdditionalFiles`.
- `src/Floorplan.Tool/` — `dotnet` CLI tool (`net10.0`, `ToolCommandName=dotnet-fp`): `dotnet fp parse`, `dotnet fp check`, and upcoming Z3/MCP verification commands.
- `tests/Floorplan.Tests/` — xUnit test suite (`net10.0;net11.0`).
- `scripts/check-file-sizes.sh` — 500-line ceiling gate for hand-authored production files under `src/` (`*.g.cs` excluded).

## Engineering Invariants

1. **Strict .NET build hygiene:**
   - `TreatWarningsAsErrors=true`, `Nullable=enable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, and `GenerateDocumentationFile=true` on `src/`.
   - Complexity guardrails enforced via `src/.globalconfig` and `src/CodeMetricsConfig.txt` (`CA1502 <= 20`, `CA1505 >= 20`, `CA1506 <= 50`).
   - Keep hand-authored production files under `src/` `<= 500` lines (`./scripts/check-file-sizes.sh`). Decompose genuinely by responsibility rather than using `partial` classes or mechanical splits to dodge size limits.
2. **Generated files (`*.g.cs`):**
   - Any generated C# file emitted by Floorplan source generators or CLI scaffolding MUST use the `.g.cs` extension (collapsed in diffs via `*.g.cs linguist-generated=true` in `.gitattributes`).
   - All Floorplan analyzers MUST configure `GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics` so `.g.cs` implementations cannot silently bypass capability or contract checks.
3. **Deterministic, flake-free verification & tests:**
   - Generated `*.g.cs` output, JSON AST serialization, SMT-LIB2 emission, and proof caches must be 100% deterministic across OSes and runs.
   - Never rely on fixed `Thread.Sleep` / `Task.Delay` assertions in tests.
4. **Repository hygiene in sync:**
   - Update `CHANGELOG.md` under `## [Unreleased]` for notable changes and keep `ROADMAP.md` strictly forward-looking (`Now / Next / Later`).

## Convergent Adversarial Review (`review-loop`)

Before committing or opening a PR for any non-trivial analyzer, parser, Z3 encoding, source generator, or CLI change, run `.agents/skills/review-loop/SKILL.md` via `run_workflow` scoped to the touched files (`min_severity="high"`, `max_rounds=4`), fix every verified `critical`/`high` finding, and add regression tests.

## Branch & Pull Request Workflow

All changes land on `main` via short-lived, semantically named branches (`feat/<slug>`, `fix/<slug>`, `refactor/<slug>`, `perf/<slug>`, `chore/<slug>`, `docs/<slug>`) and squash-merged PRs once CI passes.

## Verification Commands

```bash
./scripts/check-file-sizes.sh
dotnet format --verify-no-changes
dotnet build -c Release
dotnet test -c Release
```
