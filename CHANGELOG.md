# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- `dotnet fp init [dir] [--sync] [--sample]` to idempotently bootstrap `.gitattributes` (`*.g.cs linguist-generated=true`), `.agents/skills/floorplan/SKILL.md`, a fenced `AGENTS.md` pointer block, and an optional starter `*.cs.md` + `*.g.cs` slice.
- `dotnet fp guide [all|spec|core|workflow]` printing the version-locked Floorplan spec grammar and agent workflow reference directly from the CLI.
- Initial repository scaffold for `Floorplan`, `Floorplan.Analyzers`, `Floorplan.Tool` (`dotnet fp`), and `Floorplan.Tests`.
- `*.cs.md` Executable Markdown parser (`SpecParser`) supporting module headers, `## Permissions`, `## Behavior` signatures, `Given`/`When`/`Returns` contracts, and Markdown example tables.
- Roslyn capability-confinement analyzer (`FP0002`) inspecting `[FloorplanCore]` types (including `*.g.cs` files) and incremental source generator emitting `*.g.cs` spec metadata from `*.cs.md` `AdditionalFiles`.
- Full repository hygiene matching `Ferrous` and `Faultline`: `*.g.cs linguist-generated=true`, `Ferrous.Analyzers` + `Faultline.Analyzers` dogfooding on `src/`, `CA1502`/`CA1505`/`CA1506` code-metrics gates, 500-line file-size gate, 90% per-package CI coverage floor, CodeQL, OIDC NuGet Release workflow, Wiki auto-publish workflow, issue templates, and the golden `review-loop` skill.
