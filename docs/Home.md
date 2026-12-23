# Floorplan Wiki

Welcome to **Floorplan** (`dotnet fp`)—a .NET / C# implementation of **[VerifiedMark](https://verifiedmark.westness.cc/)** (`verifiedmark-core/0.5` + canonical [`verifiedmark-dotnet/0.5`](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)) combining `*.cs.v.md` specifications, Roslyn capability confinement, and Z3 formal verification.

- **Packages & Releases:** [`Floorplan.Tool`](https://www.nuget.org/packages/Floorplan.Tool) (`dotnet tool install -g Floorplan.Tool`) · [`Floorplan`](https://www.nuget.org/packages/Floorplan/) (NuGet) · [GitHub Releases (`v0.10.0`)](https://github.com/bradwestness/Floorplan/releases) · [Conformance Status](Spec-Format#verifiedmark-conformance-status)

## Philosophy: Review the Floorplan, Not the Wiring

- **Humans own `*.cs.v.md`:** Concise, GitHub-rendered VerifiedMark specifications declaring capabilities (`## Permissions`), verification bounds (`## Limits`), formal contracts (`Given` / `When` / `Returns`), Mermaid state machines (`## State Machine`), architecture dependency graphs (`## Topology`), interaction scripts (`## Sequence`), concrete fixtures (`#### Case:` / `@file`), and test suites (`## Tests`, `## Expect Failure`).
- **Agents own `*.g.cs`:** Generated and agent-authored C# implementations nested under sibling `*.cs.v.md` specs in your IDE and collapsed in GitHub PR diffs via `*.g.cs linguist-generated=true`.
- **Mechanical verification replaces manual code review:** Roslyn boundary, per-slice permission, and ASP.NET Core endpoint analyzers (`FP0001`–`FP0006`), the Core §12 `export` visibility gate, disk-cached Z3 formal proofs on pure `[FloorplanSpec]` types, `sha256:` / `blake3:` federation receipts, and concrete Markdown execution (`dotnet fp verify`) verify that implementations match their specs.

## Quick Onboarding

- `dotnet tool install -g Floorplan.Tool` — installs the [`Floorplan.Tool`](https://www.nuget.org/packages/Floorplan.Tool) `v0.10.0` global CLI (`dotnet fp`).
- `dotnet new install Floorplan.Templates` — installs `floorplan-lib` (pure verified core library), `floorplan-web` (canonical two-project `Core` + `Web` + `Tests` Minimal API solution), and `floorplan-spec` (`*.cs.v.md` + `*.g.cs` item pair; supports `--kind pure|service`).
- `dotnet fp init [--sample] [--mcp]` — bootstraps `.gitattributes`, `.vscode/settings.json` file nesting, `.agents/skills/floorplan/SKILL.md`, a fenced `AGENTS.md` pointer block, and optional `.mcp.json` registration for `dotnet fp mcp` (refresh later with `dotnet fp init --sync`).
- `dotnet fp setup [--check|--force]` — inspects or pre-provisions the pinned, SHA-256-verified Z3 binary (`FLOORPLAN_Z3` → `PATH` → `~/.floorplan/tools/z3/`).
- `dotnet fp guide [all|spec|core|workflow]` — prints the version-locked spec and workflow reference directly from the CLI.
- `dotnet fp verify [path] [--overflow] [--attestations <file>] [--completeness] [--branch-coverage] [--mutation] [--json]` — resolves multi-project `<ProjectReference>` DAGs topologically without MSBuild startup overhead, runs canonical Core §12 pipeline gates with short-circuiting and the Full-Count Invariant (`parse` → `dependencies` including `## Topology`, `sha256:` / `blake3:` federation receipts with `evidence[]`, multi-receiver `sequenceDiagram` participant bindings, and cross-profile foreign axiom propagation → `capabilities` via `FP0001`–`FP0006` including read-only pure byte sequences → `export` public method visibility → `proof` via Z3 contracts including `forall`/`exists`/`count`/`permutation`, mutable `record`/`class` `## Invariants`, and Mermaid FSMs → `scenario` via example tables with replay `seed` witnesses, `#### Case:` / `@file`, `## Sequence`, `## Tests`, `## Expect Failure`, `#### Fuzz` including `buf(...)`, and Faultline `#### Scenario:` with scoped HTTP/proc counts and `fails with` settling → `simulate` with per-seed `let` bindings → `vacuity` Stage 10 trivial-stub checks), and opt-in branch-coverage & mutation completeness checks (emitting canonical `verifiedmark-report/0.5` JSON with `--json`).
- `dotnet fp check [path]` — parses and validates `*.cs.v.md` specification syntax.
- `dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch]` — generates a self-contained static HTML API & `*.cs.v.md` specification documentation site with light/dark mode, styled scrollbars, instant `/` search, and live Mermaid diagrams.
- `dotnet fp mcp [--no-download]` — starts the JSON-RPC 2.0 stdio MCP verification oracle (`verifiedmark_verify`, `verifiedmark_prove_fn`, `verifiedmark_parse`, `verifiedmark_guide`, and `floorplan://guide/*` resources).

## Documentation

- [Spec Format (`*.cs.v.md`) & VerifiedMark Conformance](Spec-Format) — Quick example, recommended two-project layout (`MyApp.Core` + `MyApp.Web`), Roslyn analyzers, Core 0.5 pipeline gates (`- Unchecked:`, §6.1 no silent prose, §6.3 `forall`/`exists`/`count`/`permutation`, §6.5 balanced `bool` examples & Stage 10 `vacuity`, §12 Full-Count Invariant, `export`, `## Tests`, `## Expect Failure`, `#### Case:` / `@file`, `## Topology`, multi-receiver `## Sequence`, `#### Scenario:` HTTP/proc counts & `fails with`, `#### Simulate` `let` bindings, `evidence[]` federation), MSBuild/IDE nesting, proof caching, and [Conformance Status](Spec-Format#verifiedmark-conformance-status).
- [VerifiedMark .NET Profile Samples](Profile-Samples) — Run RoomBooking and WebhookOutbox to see verified interfaces, concurrent writes, and deterministic fault scenarios.
- [Case Study: Floorplan MusicStore](MusicStore-Case-Study) & [Live Generated MusicStore API & Spec Docs](https://floorplan.westness.cc/examples/musicstore/) — End-to-end architectural walkthrough of [`samples/MusicStore`](https://github.com/bradwestness/Floorplan/tree/main/samples/MusicStore): the two-project idiom, all 5 pure Z3-verified specs (`47` proofs, `1` Mermaid FSM, `63` auto-generated xUnit facts), generated `*Guards`, capability-confined `MusicStoreService`, and live `dotnet fp doc` output.
- [VerifiedMark Core `v0.5`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) & [.NET / C# Profile (`verifiedmark-dotnet/0.5`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md) — Canonical upstream specification grammar and SMT semantics.

## VerifiedMark Ecosystem (6 Canonical Verifiers)

Floorplan is part of the [VerifiedMark](https://verifiedmark.westness.cc/) (`0.5`) verifier ecosystem ([Reference Implementations](https://github.com/bradwestness/verifiedmark/wiki/Reference-Implementations)):

- **[Terrane](https://terrane.westness.cc/)** (`verifiedmark-wasm/0.5`, `*.wasm.v.md`) — WebAssembly
- **[Floorplan](https://floorplan.westness.cc/)** (`verifiedmark-dotnet/0.5`, `*.cs.v.md`) — .NET / C#
- **[Plimsoll](https://plimsoll.westness.cc/)** (`verifiedmark-rust/0.5`, `*.rs.v.md`) — Rust
- **[Antivenin](https://antivenin.westness.cc/)** (`verifiedmark-python/0.3`, `*.py.v.md`) — Python
- **[Storeypole](https://storeypole.westness.cc/)** (`verifiedmark-go/0.3`, `*.go.v.md`) — Go
- **[Portafilter](https://portafilter.westness.cc/)** (`verifiedmark-ts/0.3`, `*.ts.v.md` / `*.js.v.md`) — JavaScript / TypeScript
