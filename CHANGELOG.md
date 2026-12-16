# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- 3-tier boundary enforcement: `[FloorplanCapability]` attribute plus Roslyn analyzers `FP0003` (restricts `[FloorplanCore]` to Z3-provable value types and other `[FloorplanCore]` types) and `FP0004` (restricts `[FloorplanCore]` and `[FloorplanShell]` constructor injection to Floorplan types and `TimeProvider`).
- End-to-end `dotnet fp verify [dir] [--json]` verification pipeline: contract expression parser (`ContractExprParser`), SMT-LIB2 encoder (`SmtEncoder`), `z3` solver bridge with SHA-256 proof cache (`Z3Solver`), Roslyn `IOperation` → SMT lowerer (`CSharpBodyLowerer`), and collectible in-memory Markdown example-table executor (`ExampleTableRunner`).
- First self-verified Floorplan module inside `src/Floorplan/` (`Verification/BudgetRules.cs.md` → `BudgetRules.g.cs`), consumed by `Z3Solver` and verified by `Floorplan.Analyzers` + `dotnet fp verify src/Floorplan` in CI (`8` Z3 proofs + `12` example rows).
- `dotnet fp init [dir] [--sync] [--sample]` to idempotently bootstrap `.gitattributes` (`*.g.cs linguist-generated=true`), `.agents/skills/floorplan/SKILL.md`, a fenced `AGENTS.md` pointer block, and an optional starter `*.cs.md` + `*.g.cs` slice.
- `dotnet fp guide [all|spec|core|workflow]` printing the version-locked Floorplan spec grammar and agent workflow reference directly from the CLI.
- Initial repository scaffold for `Floorplan`, `Floorplan.Analyzers`, `Floorplan.Tool` (`dotnet fp`), and `Floorplan.Tests`.
- `*.cs.md` Executable Markdown parser (`SpecParser`) supporting module headers, `## Permissions`, `## Behavior` signatures, `Given`/`When`/`Returns` contracts, and Markdown example tables.
- Roslyn capability-confinement analyzer (`FP0002`) inspecting `[FloorplanCore]` types (including `*.g.cs` files) and incremental source generator emitting `*.g.cs` spec metadata from `*.cs.md` `AdditionalFiles`.
- Full repository hygiene matching `Ferrous` and `Faultline`: `*.g.cs linguist-generated=true`, `Ferrous.Analyzers` + `Faultline.Analyzers` dogfooding on `src/`, `CA1502`/`CA1505`/`CA1506` code-metrics gates, 500-line file-size gate, 90% per-package CI coverage floor, CodeQL, OIDC NuGet Release workflow, Wiki auto-publish workflow, issue templates, and the golden `review-loop` skill.
