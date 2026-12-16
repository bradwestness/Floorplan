# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- Initial repository scaffold for `Floorplan`, `Floorplan.Analyzers`, `Floorplan.Tool` (`dotnet fp`), and `Floorplan.Tests`.
- `*.cs.md` Executable Markdown parser (`SpecParser`) supporting module headers, `## Permissions`, `## Behavior` signatures, `Given`/`When`/`Returns` contracts, and Markdown example tables.
- Roslyn capability-confinement analyzer (`FP0002`) inspecting `[FloorplanCore]` types (including `*.g.cs` files) and incremental source generator emitting `*.g.cs` spec metadata from `*.cs.md` `AdditionalFiles`.
- `.gitattributes` marking `*.g.cs` as `linguist-generated=true`, plus file-size, code-metrics, formatting, and CI verification gates.
