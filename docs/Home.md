# Floorplan Wiki

Welcome to **Floorplan** (`dotnet fp`)—an agent-first Executable Markdown (`*.cs.md`) specification, Roslyn capability confinement, and Z3 formal verification toolkit for .NET / C# applications.

## Philosophy: Review the Floorplan, Not the Wiring

- **Humans own `*.cs.md`:** Concise, GitHub-rendered specifications declaring capabilities (`## Permissions`), formal contracts (`Given` / `When` / `Returns`), state machines, and executable examples.
- **Agents own `*.g.cs`:** Generated and agent-authored C# implementations collapsed in PR diffs via `*.g.cs linguist-generated=true` in `.gitattributes`.
- **Mechanical verification replaces manual code review:** Roslyn 3-tier boundary analyzers (`FP0001`–`FP0004`), Z3 formal proofs on `[FloorplanCore]` types, and concrete Markdown example execution (`dotnet fp verify`) verify that implementations match their specs.

## Onboarding a Project (`dotnet fp init`)

Run `dotnet fp init` (optionally with `--sample`) in any .NET repository to configure:
- `.gitattributes` with `*.g.cs linguist-generated=true`
- `.vscode/settings.json` file nesting (`*.cs.md` → `${capture}.g.cs, ${capture}.*.g.cs`) alongside automatic MSBuild `<DependentUpon>` nesting in Visual Studio, Rider, and VS Code C# Dev Kit via `Floorplan.Analyzers`
- `.agents/skills/floorplan/SKILL.md` with the version-locked `*.cs.md` grammar and workflow
- A compact fenced Floorplan section in `AGENTS.md` (refreshable via `dotnet fp init --sync`)

Run `dotnet fp guide [all|spec|core|workflow]` at any time to print the reference directly from the installed CLI, and `dotnet fp setup` (or `--check` / `--force`) to inspect or pre-provision the pinned, SHA-256-verified Z3 binary (`FLOORPLAN_Z3` → `PATH` → `~/.floorplan/tools/z3/`).

## Documentation

- [Spec Format (`*.cs.md`)](Spec-Format)
- [Floorplan VerifiedMark Conformance](VerifiedMark-Profile) — How Floorplan implements [VerifiedMark Core `v0.1`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) + the canonical [.NET Profile (`verifiedmark-dotnet/0.1`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md).
