# Contributing to Floorplan

Thank you for your interest in contributing to **Floorplan**!

## Prerequisites

- .NET 10+ SDK (`global.json` rolls forward to latest major)
- `z3` on `PATH` (for SMT proof integration tests as Z3 gates are added)

## Local Verification

Before opening a pull request, run the full verification suite:

```bash
./scripts/check-file-sizes.sh
dotnet format --verify-no-changes
dotnet build -c Release
dotnet test -c Release
```

## Pull Request Workflow

1. Create a short-lived, semantically named branch from `main` (`feat/<slug>`, `fix/<slug>`, `refactor/<slug>`, `perf/<slug>`, `chore/<slug>`, or `docs/<slug>`).
2. Keep changes focused, well-tested, and within file-size and complexity guardrails (`AGENTS.md`).
3. Update `CHANGELOG.md` under `## [Unreleased]` for notable user-facing changes (and `ROADMAP.md` / `docs/` when applicable).
4. Open a pull request against `main` describing the motivation, changes, and verification results. All PRs are squash-merged once required CI checks pass.
