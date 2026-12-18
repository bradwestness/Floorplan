# Floorplan Wiki

Welcome to **Floorplan** (`dotnet fp`)—a .NET / C# implementation of **[VerifiedMark](https://verifiedmark.westness.cc/)** (`verifiedmark-core/0.2` + [`verifiedmark-dotnet/0.2`](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)) combining `*.cs.v.md` specifications, Roslyn capability confinement, and Z3 formal verification.

## Philosophy: Review the Floorplan, Not the Wiring

- **Humans own `*.cs.v.md`:** Concise, GitHub-rendered VerifiedMark specifications declaring capabilities (`## Permissions`), verification bounds (`## Limits`), formal contracts (`Given` / `When` / `Returns`), Mermaid state machines (`## State Machine`), and executable example tables.
- **Agents own `*.g.cs`:** Generated and agent-authored C# implementations nested under sibling `*.cs.v.md` specs in your IDE and collapsed in GitHub PR diffs via `*.g.cs linguist-generated=true`.
- **Mechanical verification replaces manual code review:** Roslyn boundary, per-slice permission, and ASP.NET Core endpoint analyzers (`FP0001`–`FP0006`), disk-cached Z3 formal proofs on pure `[FloorplanSpec]` types, and concrete Markdown example execution (`dotnet fp verify`) verify that implementations match their specs.

## Quick Onboarding

- `dotnet new install Floorplan.Templates` — installs `floorplan-lib` (pure verified core library), `floorplan-web` (canonical two-project `Core` + `Web` + `Tests` Minimal API solution), and `floorplan-spec` (`*.cs.v.md` + `*.g.cs` item pair; supports `--kind pure|service`).
- `dotnet fp init [--sample] [--mcp]` — bootstraps `.gitattributes`, `.vscode/settings.json` file nesting, `.agents/skills/floorplan/SKILL.md`, a fenced `AGENTS.md` pointer block, and optional `.mcp.json` registration for `dotnet fp mcp` (refresh later with `dotnet fp init --sync`).
- `dotnet fp setup [--check|--force]` — inspects or pre-provisions the pinned, SHA-256-verified Z3 binary (`FLOORPLAN_Z3` → `PATH` → `~/.floorplan/tools/z3/`).
- `dotnet fp guide [all|spec|core|workflow]` — prints the version-locked spec and workflow reference directly from the CLI.
- `dotnet fp verify [path] [--overflow] [--completeness] [--branch-coverage] [--mutation] [--json]` — resolves multi-project `<ProjectReference>` DAGs topologically without MSBuild startup overhead, runs Roslyn boundary & permission analyzers (`FP0001`–`FP0006`), Z3 formal proofs (including cross-project pure `[FloorplanSpec]` inlining), Mermaid FSM verification, Markdown example tables, `#### Fuzz`, Faultline-powered `#### Scenario:` & `#### Simulate` virtual host execution, and opt-in branch-coverage & mutation completeness checks (emitting canonical `verifiedmark-report/0.2` JSON with `--json`).
- `dotnet fp check [path]` — parses and validates `*.cs.v.md` specification syntax.
- `dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch]` — generates a self-contained static HTML API & `*.cs.v.md` specification documentation site with light/dark mode, styled scrollbars, instant `/` search, and live Mermaid diagrams.
- `dotnet fp mcp [--no-download]` — starts the JSON-RPC 2.0 stdio MCP verification oracle (`verifiedmark_verify`, `verifiedmark_prove_fn`, `verifiedmark_parse`, `verifiedmark_guide`, and `floorplan://guide/*` resources).

## Documentation

- [Spec Format (`*.cs.v.md`) & VerifiedMark Conformance](Spec-Format) — Quick example, recommended two-project layout (`MyApp.Core` + `MyApp.Web`), Roslyn analyzers, MSBuild/IDE nesting, proof caching, and `dotnet fp` bindings.
- [VerifiedMark .NET Profile Samples](Profile-Samples). Run RoomBooking and WebhookOutbox to see verified interfaces, concurrent writes, and deterministic fault scenarios.
- [Case Study: Floorplan MusicStore](MusicStore-Case-Study) & [Live Generated MusicStore API & Spec Docs](https://floorplan.westness.cc/examples/musicstore/) — End-to-end architectural walkthrough of [`samples/MusicStore`](https://github.com/bradwestness/Floorplan/tree/main/samples/MusicStore): the two-project idiom, all 5 pure Z3-verified specs (`47` proofs, `1` Mermaid FSM, `63` auto-generated xUnit facts), generated `*Guards`, capability-confined `MusicStoreService`, and live `dotnet fp doc` output.
- [VerifiedMark Core `v0.2`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) & [.NET / C# Profile (`verifiedmark-dotnet/0.2`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md) — Canonical upstream specification grammar and SMT semantics.
