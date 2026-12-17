# AGENTS.md — Floorplan

Guidance for AI agents and contributors working in this repository.

## Project Overview

**Floorplan** (`dotnet fp`) is an agent-first Executable Markdown (`*.cs.v.md`) specification, Roslyn capability-confinement, and Z3 formal verification toolkit for .NET 10+ applications—bringing the spec-first "review the spec, not the implementation" workflow to everyday C# / .NET apps without leaving the NuGet/SDK ecosystem.

- Humans author and review concise **`*.cs.v.md`** specifications declaring capabilities (`## Permissions`), contracts (`Given` / `When` / `Returns`), state machines, and executable examples.
- Generated and agent-owned C# implementation artifacts use the **`*.g.cs`** suffix and are marked `linguist-generated=true` in `.gitattributes` so GitHub PR diffs collapse them automatically and keep review focused on `*.cs.v.md`.
- Floorplan's Roslyn analyzers explicitly run with `GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics` so `*.g.cs` implementations can never bypass capability or contract checks.

## Repository Layout

- `src/Floorplan/` — Core library (`Floorplan` NuGet package, `net10.0;net11.0`). Zero third-party runtime dependencies (BCL only). Contains `*.cs.v.md` parser (`Spec/`), contract AST / SMT-LIB2 encoder / Z3 solver (`Verification/`), `[FloorplanCore]` / `[FloorplanCapability]` / `[FloorplanShell]` attributes, and self-verified modules (`Verification/BudgetRules.cs.v.md` → `BudgetRules.g.cs`). Self-hosts `Floorplan.Analyzers` at compile time.
- `src/Floorplan.Analyzers/` — `netstandard2.0` Roslyn analyzers (`FP0001`–`FP0004`) and incremental source generator (`FloorplanSpecGenerator`) packaged as a `DevelopmentDependency` (`Floorplan.Analyzers` NuGet package). Includes `buildTransitive/Floorplan.Analyzers.props` to auto-register `**/*.cs.v.md` as `AdditionalFiles`.
- `src/Floorplan.Tool/` — Global/local .NET CLI tool (`Floorplan.Tool`, command `dotnet-fp` / `dotnet fp`) providing `init` (including `--mcp`), `guide`, `verify` (Roslyn boundary/permission checks + Z3 proofs + Markdown example execution), `parse`, `check`, and `mcp`.
- `src/Floorplan.Templates/` — `dotnet new` template pack (`Floorplan.Templates` NuGet package) providing `floorplan-lib`, `floorplan-web`, and `floorplan-spec`.
- `src/Directory.Build.props` — Enables `GenerateDocumentationFile=true`, `Ferrous.Analyzers`, `Faultline.Analyzers`, and `src/CodeMetricsConfig.txt` across all production packages in `src/`.
- `samples/MusicStore/` — Standalone reference solution (`MusicStore.slnx`) demonstrating Floorplan's canonical two-project idiom: zero-SDK verified core/shell library (`src/MusicStore.Core`), thin ASP.NET Core Minimal API host & adapters (`src/MusicStore.Web`), and auto-generated xUnit example + integration tests (`tests/MusicStore.Tests`).
- `tests/Floorplan.Tests/` — xUnit test suite (`net10.0;net11.0`) covering `SpecParser`, vendored official `verifiedmark/conformance/` fixtures (`Conformance/`), Roslyn analyzers/generators, Z3/FSM/fuzz verification, and `dotnet fp` CLI behavior.
- `docs/` — **User-facing documentation** synced to the GitHub Wiki via `.github/workflows/publish-wiki.yml`.
- `site/` — Static landing page deployed to `https://floorplan.westness.cc` (alongside generated API docs at `/api/`) via `.github/workflows/publish-docs.yml`.
- `assets/` — Brand assets (`logo.png` 512×512, `icon.png` 128×128 embedded in NuGet packages via `src/Directory.Build.props`).
- `scripts/check-file-sizes.sh` — 500-line ceiling gate for hand-authored production files under `src/` (`*.g.cs` excluded).
- `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `.editorconfig`, `.gitattributes`, `global.json` — Shared `.NET 10` / `.NET 11` (`runtime-async=on` on `net11.0`) build settings, strict analyzers, formatting rules, `*.g.cs` Linguist rules, and Central Package Management.

## Engineering Invariants

1. **Minimal dependencies in `src/`:**
   - `Floorplan`: BCL only (zero runtime NuGet dependencies).
   - `Floorplan.Analyzers`: `Microsoft.CodeAnalysis.CSharp` (`PrivateAssets="all"`).
   - `src/` production projects dogfood `Ferrous.Analyzers` and `Faultline.Analyzers` (`PrivateAssets="all"`).
2. **Strict build quality & anti-god-class guardrails:**
   - `TreatWarningsAsErrors`, `Nullable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `IDE0055`, `GenerateDocumentationFile`, and Central Package Management (`Directory.Packages.props`) are enforced solution-wide.
   - Roslyn code metrics (`CA1502 <= 20`, `CA1505 >= 20`, `CA1506 <= 50`) are enforced as build errors on `src/**/*.cs` via `src/.globalconfig` and `src/CodeMetricsConfig.txt`.
   - Keep **one primary public type per file** where practical and enforce the **500-line ceiling** on hand-authored production source files via `./scripts/check-file-sizes.sh`—decompose genuinely by responsibility rather than using `partial` classes or mechanical file-splitting to dodge limits.
3. **Generated files (`*.g.cs`) & analyzer coverage:**
   - All generated or agent-authored implementation files emitted by Floorplan workflows MUST use the `.g.cs` suffix (collapsed in PR diffs via `*.g.cs linguist-generated=true` in `.gitattributes`).
   - All Floorplan Roslyn analyzers MUST configure `GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics` so `*.g.cs` files are strictly verified.
4. **Analyzer release tracking:**
   - Whenever adding or changing Roslyn diagnostic rules in `src/Floorplan.Analyzers/`, update `AnalyzerReleases.Unshipped.md` (and move entries to `AnalyzerReleases.Shipped.md` on release).
5. **90% line coverage floor:**
   - CI enforces a minimum **90.0%** line coverage on each of `Floorplan`, `Floorplan.Analyzers`, and `Floorplan.Tool`. Keep every package at or above 90% when adding features or fixes.
6. **Deterministic, flake-free verification & tests:**
   - Generated `*.g.cs` output, JSON AST serialization, SMT-LIB2 emission, and proof caches must be 100% deterministic across OSes and runs.
   - Never rely on fixed `Thread.Sleep` / `Task.Delay` assertions in tests.
7. **Spec-first workflow (`*.cs.v.md` before `*.g.cs`):**
   - Whenever adding or changing observable behavior of any Floorplan-verified core (`BudgetRules`, `SmtSortRules`, `SpecSyntaxRules`, `Z3OutputRules`, `CliRoutingRules`, `MusicStore.Core`, or any new `[FloorplanCore]` slice), **update its `*.cs.v.md` specification first** (contracts, permissions, constants, invariants, overflow mode, FSMs, examples/fuzz) before editing `*.g.cs`, and verify with `dotnet fp verify`.
   - Prefer moving pure decision/classification/validation logic inside `Floorplan` and `Floorplan.Tool` into self-verified `*.cs.v.md` → `*.g.cs` cores wherever practical.
   - If `*.cs.v.md` (or VerifiedMark Core `v0.1` / `verifiedmark-dotnet/0.1`) cannot yet express a behavioral contract, explicitly flag that spec-language gap to the user rather than silently relying on out-of-band unit tests.
8. **Post-feature dogfooding retrospective & upstream feedback:**
   - After implementing any significant feature, parser/verifier pass, analyzer rule, or sample slice, briefly note any rough edges, spec/DSL ergonomics friction, or VerifiedMark Core / `.NET` profile (`../verifiedmark`) gaps encountered while building and dogfooding it—so spec improvements and new conformance fixtures can be fed back upstream to `bradwestness/verifiedmark` and tracked in `ROADMAP.md`.

## Convergent Adversarial Review (`review-loop`)

Before committing or pushing any non-trivial new feature, parser/grammar extension, Roslyn analyzer/generator rule, Z3 SMT encoding, or CLI/MCP change:

1. **Run the repository's `review-loop` skill** (`.agents/skills/review-loop/SKILL.md` via `run_workflow` using `.agents/skills/review-loop/scripts/review_loop.py`) scoped to the newly added or modified files (typically 2–18 files, `min_severity="high"`, `max_rounds=4`).
2. **Fix every verified `critical`/`high` finding** and add targeted deterministic regression tests before committing.
3. **Skip `review-loop` only for trivial changes** (docs-only edits, roadmap/changelog tweaks, single-line typo/copy fixes, or pure dependency bumps).

## Branch & Pull Request Workflow

All changes MUST land on `main` via short-lived, semantically named Pull Requests—never commit or push directly to `main`:

1. **Always create a semantically named branch off up-to-date `main`:** Use conventional semantic prefixes (`feat/<slug>`, `fix/<slug>`, `refactor/<slug>`, `perf/<slug>`, `chore/<slug>`, or `docs/<slug>`).
2. **Run `review-loop` & all local verification gates on the branch** before opening or updating the PR.
3. **Open a Pull Request against `main`** (`gh pr create`) with a concise summary and verification notes.
4. **Wait for all required CI checks** (`build-and-test`) to pass, then **squash-merge** into `main` (`gh pr merge --squash`). Immediately switch back to `main`, run `git pull --ff-only && git fetch --prune`, and delete the merged local branch (`git branch -D <branch>`).

## Repository Hygiene — Keep Everything In Sync

After every notable feature, API change, milestone, or bug fix, keep all user-facing artifacts up to date in the same PR/commit:

1. **`CHANGELOG.md`** — Add a concise entry under `## [Unreleased]` following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). This is the single historical record of completed work.
2. **`ROADMAP.md`** — Keep the roadmap strictly forward-looking in **Now / Next / Later** order (prioritized by value/impact). **Remove** items once implemented (they belong in `CHANGELOG.md`, not as checked boxes in `ROADMAP.md`).
3. **`docs/` (GitHub Wiki)** — Update relevant pages in `docs/` (and `docs/_Sidebar.md` if pages are added/renamed/removed). Remember `publish-wiki.yml` syncs `docs/` with `rsync --delete`.
4. **`README.md`** — Keep quick-start examples, package lists, and links accurate. Always use **pure Markdown (no raw HTML)** and **absolute GitHub/website URLs** (never relative repo links) because `README.md` is embedded in NuGet packages and NuGet.org escapes raw HTML.
5. **`tests/Floorplan.Tests/`** — Every new feature or bug fix must include deterministic unit/Roslyn tests maintaining the >= 90% coverage floor.

## Verification Commands

Before committing or pushing any change, run the full local CI gate:

```bash
./scripts/check-file-sizes.sh
dotnet restore
dotnet restore samples/MusicStore/MusicStore.slnx
dotnet format --verify-no-changes --no-restore
dotnet format samples/MusicStore/MusicStore.slnx --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet build samples/MusicStore/MusicStore.slnx --configuration Release --no-restore
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify src/Floorplan
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify src/Floorplan.Tool
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify samples/MusicStore/src/MusicStore.Core
dotnet test --configuration Release --no-build
dotnet test samples/MusicStore/MusicStore.slnx --configuration Release --no-build
```

To verify NuGet packaging across all four packages:

```bash
dotnet pack src/Floorplan/Floorplan.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Floorplan.Analyzers/Floorplan.Analyzers.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Floorplan.Tool/Floorplan.Tool.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Floorplan.Templates/Floorplan.Templates.csproj -c Release --no-build -o ./artifacts
```

*(Note on Fedora Silverblue/Bazzite where `/home` symlinks to `/var/home`: run `cd -P` to the canonical path before `dotnet restore` if MSBuild reports duplicate dgspec paths.)*

## Releases

- Automated via `.github/workflows/release.yml` using **NuGet.org OIDC Trusted Publishing** (`NUGET_USER` repository variable).
- Move `## [Unreleased]` entries in `CHANGELOG.md` under a dated `## [x.y.z] - YYYY-MM-DD` heading before tagging.
- Pushing a `v*` tag (e.g., `v0.1.0`) verifies file sizes, formatting, builds, runs all tests, packs and pushes all packages (`Floorplan`, `Floorplan.Analyzers`, `Floorplan.Tool`, `Floorplan.Templates`) in lockstep, and creates a GitHub Release with notes extracted from `CHANGELOG.md`.
