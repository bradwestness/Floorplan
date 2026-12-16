# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- Idiomatic IDE file nesting for `*.g.cs` and `*.<suffix>.g.cs` underneath sibling `*.cs.md` specs: `Floorplan.Analyzers` now ships `buildTransitive/Floorplan.Analyzers.targets` setting MSBuild `<DependentUpon>` automatically in Visual Studio, JetBrains Rider, and VS Code C# Dev Kit (with `<FloorplanAutoNestGeneratedFiles>false</FloorplanAutoNestGeneratedFiles>` opt-out), and `dotnet fp init` idempotently configures `.vscode/settings.json` `explorer.fileNesting.patterns`.
- **VerifiedMark Core `v0.1` + Canonical `.NET` Profile Conformance (`docs/Spec-Format.md`):** Unified Floorplan's specification documentation, README, CLI guide (`dotnet fp guide`), and project site around [VerifiedMark Core `v0.1`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) and the canonical [.NET / C# Profile (`verifiedmark-dotnet/0.1`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md), consolidating Floorplan's Roslyn 3-tier analyzers (`FP0001`–`FP0004`), MSBuild/IDE nesting, `.floorplan-cache/` proof caching, and `dotnet fp` bindings into one page without duplicating the upstream standard.
- Automatic pinned, SHA-256-verified Z3 (`5.4.1`) binary provisioning (`Z3ReleaseManifest`, `Z3Provisioner`, `Z3ArchiveExtractor`, and `dotnet fp setup [--check] [--force] [--json]`) with `FLOORPLAN_Z3` → `PATH` → `~/.floorplan/tools/z3/` precedence (Z3-verified in `CliRoutingRules.DecideZ3Action`) plus `--no-download` / `FLOORPLAN_NO_DOWNLOAD=1` offline controls for x64 & ARM64 across Linux, macOS, and Windows.
- Persistent content-addressed SHA-256 on-disk Z3 proof cache (`.floorplan-cache/` with atomic writes, LF/CRLF normalization, corruption recovery, `--no-cache`, and `--cache-dir <dir>` in `dotnet fp verify`).
- Exhaustive Mermaid `stateDiagram-v2` finite state machine parsing (`## States`, `SpecStateMachine`, `MermaidStateDiagramParser`), structural graph checks (determinism, reachability, dead-ends, livelock traps), C# tuple & property pattern `switch` lowering (`PatternLowerer`), and exhaustive Z3 FSM verification across `(TState, TState) -> bool`, `(TState, TEvent) -> bool`, `(TState, TEvent) -> TState`, and `(TState, TEvent) -> readonly record struct(bool, TState)` implementations with enum-decoded counterexamples.
- `decimal` exact Z3 `Real` arithmetic, `readonly record struct` scalarization (input fields, constructed outputs, `default`, and Markdown table struct literals), path-sensitive `Overflow: checked` / `--overflow` proof obligations (signed `int`/`long` overflow, unary negation overflow, division by zero, `MinValue / -1`, short-circuit `&&`/`||`, and `switch` arm guards), and cross-`[FloorplanCore]` modular helper composition with cycle detection.
- SMT-LIB2 `String` theory (`len`, `starts_with`, `ends_with`, `contains`), `enum` constant resolution, `char` literals, and C# `switch` expression / pattern lowering in `ContractExprParser`, `SmtEncoder`, `CSharpBodyLowerer`, `PatternAndCallLowerer`, and `ExampleTableRunner`.
- Spec-driven self-verification across `src/Floorplan` and `src/Floorplan.Tool` (**5 specs, 61 Z3 proofs, 79 example rows**):
  - `BudgetRules.cs.md` → `BudgetRules.g.cs` (monotonic ceilings, solver timeout clamping, integer coverage floors)
  - `SmtSortRules.cs.md` → `SmtSortRules.g.cs` (SMT-LIB2 type sort and unary/binary operator mappings)
  - `SpecSyntaxRules.cs.md` → `SpecSyntaxRules.g.cs` (heading/keyword classification, ASCII identifier & backtick/colon bounds, build-artifact path detection)
  - `Z3OutputRules.cs.md` → `Z3OutputRules.g.cs` (Z3 verdict classification, internal helper filtering, negative SMT term recognition)
  - `CliRoutingRules.cs.md` → `CliRoutingRules.g.cs` (`dotnet fp` command routing, POSIX exit codes, and `init` managed-file idempotency)
- 3-tier boundary enforcement: `[FloorplanCapability]` attribute plus Roslyn analyzers `FP0003` (restricts `[FloorplanCore]` to Z3-provable value types and other `[FloorplanCore]` types) and `FP0004` (restricts `[FloorplanCore]` and `[FloorplanShell]` constructor injection to Floorplan types and `TimeProvider`).
- End-to-end `dotnet fp verify [dir] [--json]` verification pipeline: contract expression parser (`ContractExprParser`), SMT-LIB2 encoder (`SmtEncoder`), `z3` solver bridge with SHA-256 proof cache (`Z3Solver`), Roslyn `IOperation` → SMT lowerer (`CSharpBodyLowerer`), and collectible in-memory Markdown example-table executor (`ExampleTableRunner`).
- `dotnet fp init [dir] [--sync] [--sample]` to idempotently bootstrap `.gitattributes` (`*.g.cs linguist-generated=true`), `.agents/skills/floorplan/SKILL.md`, a fenced `AGENTS.md` pointer block, and an optional starter `*.cs.md` + `*.g.cs` slice.
- `dotnet fp guide [all|spec|core|workflow]` printing the version-locked Floorplan spec grammar and agent workflow reference directly from the CLI.
- Initial repository scaffold for `Floorplan`, `Floorplan.Analyzers`, `Floorplan.Tool` (`dotnet fp`), and `Floorplan.Tests`.
- `*.cs.md` Executable Markdown parser (`SpecParser`) supporting module headers, `## Permissions`, `## Behavior` signatures, `Given`/`When`/`Returns` contracts, and Markdown example tables.
- Roslyn capability-confinement analyzer (`FP0002`) inspecting `[FloorplanCore]` types (including `*.g.cs` files) and incremental source generator emitting `*.g.cs` spec metadata from `*.cs.md` `AdditionalFiles`.
- Full repository hygiene matching `Ferrous` and `Faultline`: `*.g.cs linguist-generated=true`, `Ferrous.Analyzers` + `Faultline.Analyzers` dogfooding on `src/`, `CA1502`/`CA1505`/`CA1506` code-metrics gates, 500-line file-size gate, 90% per-package CI coverage floor, CodeQL, OIDC NuGet Release workflow, Wiki auto-publish workflow, issue templates, and the golden `review-loop` skill.
