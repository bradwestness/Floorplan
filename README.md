[![Floorplan Logo](https://raw.githubusercontent.com/bradwestness/Floorplan/main/assets/icon.png)](https://floorplan.westness.cc/)

# Floorplan

[![CI](https://github.com/bradwestness/Floorplan/actions/workflows/ci.yml/badge.svg)](https://github.com/bradwestness/Floorplan/actions/workflows/ci.yml)
[![Website & API Docs](https://github.com/bradwestness/Floorplan/actions/workflows/publish-docs.yml/badge.svg)](https://floorplan.westness.cc/)
[![NuGet](https://img.shields.io/nuget/v/Floorplan.svg)](https://www.nuget.org/packages/Floorplan/)
[![.NET 10 / 11](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/bradwestness/Floorplan/blob/main/LICENSE)

[Website](https://floorplan.westness.cc) · [API Docs](https://floorplan.westness.cc/api/) · [MusicStore Docs](https://floorplan.westness.cc/examples/musicstore/) · [Wiki](https://github.com/bradwestness/Floorplan/wiki) · [Roadmap](https://github.com/bradwestness/Floorplan/blob/main/ROADMAP.md) · [Changelog](https://github.com/bradwestness/Floorplan/blob/main/CHANGELOG.md)

**Floorplan** (`dotnet fp`) brings an agent-first, **[VerifiedMark](https://verifiedmark.westness.cc/)** (`*.cs.v.md`) specification and formal verification workflow to everyday **.NET / C#** applications—implementing [VerifiedMark Core `v0.4`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) and the canonical [.NET / C# Profile (`verifiedmark-dotnet/0.4`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md).

Humans author and review concise **`*.cs.v.md`** specifications declaring capabilities, contracts, Mermaid state machines, and executable examples. AI coding agents implement the verified C# cores and generated artifacts as **`*.g.cs`** files (automatically nested under `*.cs.v.md` in Visual Studio, Rider, and VS Code, and collapsed in PR diffs via `linguist-generated=true` in `.gitattributes`), and Roslyn + Z3 + deterministic test harnesses verify the implementation mechanically—so you review the floorplan, not the wiring.

## Quick Example

```markdown
# Orders/RefundRules

Determines whether an order refund is permitted.

## Permissions
- Only: `pure`

## Behavior

### `CanRefund(amountCents: long, capturedCents: long, refundedCents: long) -> bool`

- Given `capturedCents >= 0`
- When `amountCents <= 0`, returns `result == false`
- Returns `result == (amountCents > 0 and amountCents <= capturedCents - refundedCents)`

| amountCents | capturedCents | refundedCents | returns |
| --- | --- | --- | --- |
| 500 | 1000 | 0 | true |
| 1500 | 1000 | 0 | false |
```

## Packages

| Package | Role |
| :--- | :--- |
| **`Floorplan`** | Core `*.cs.v.md` parser (including Mermaid `stateDiagram-v2`), contract AST + SMT-LIB2 encoder, Z3 subprocess solver + persistent `.floorplan-cache/` SHA-256 proof cache, `[FloorplanSpec]` / `[FloorplanCapability]` attributes, and self-verified rule modules (`net10.0;net11.0`, zero runtime NuGet dependencies) |
| **`Floorplan.Analyzers`** | Roslyn 3-tier boundary, per-slice shell permission, and ASP.NET Core endpoint security analyzers (`FP0001`–`FP0006`, active on `*.g.cs`), `*.cs.v.md` incremental source generator (spec metadata + cross-assembly `[assembly: FloorplanSpecPermissions]`, `- Given` boundary precondition guards `*.Guards.g.cs`, and xUnit `[Fact]` example tests `*.Examples.g.cs`), and automatic MSBuild `<DependentUpon>` IDE file nesting (`netstandard2.0`) |
| **`Floorplan.Tool`** | `dotnet fp` CLI tool (`init`, `setup`, `guide`, `verify`, `parse`, `check`, `mcp`) with automatic pinned SHA-256-verified Z3 provisioning, Roslyn boundary/permission checks, disk-cached Z3 formal proofs, Mermaid `stateDiagram-v2` exhaustive FSM verification, Markdown example tables, Faultline-powered `#### Scenario:` & `#### Simulate` virtual host execution, and optional `.mcp.json` registration (`--mcp`) (`net10.0`) |
| **`Floorplan.Templates`** | `dotnet new` project and item templates (`floorplan-lib`, `floorplan-web`, `floorplan-spec`) scaffolding verified core libraries, canonical two-project Minimal API solutions (`Core` + `Web` + `Tests`), and paired `*.cs.v.md` / `*.g.cs` specs (`--kind pure\|service`) |

## Quick Start

Requires the **.NET 10+ SDK**. `dotnet fp` automatically uses `FLOORPLAN_Z3` or an existing `z3` on `PATH`, or provisions a pinned, SHA-256-verified [`z3`](https://github.com/Z3Prover/z3) binary into `~/.floorplan/tools/z3/` on first run (or via `dotnet fp setup`; pass `--no-download` or set `FLOORPLAN_NO_DOWNLOAD=1` for strictly offline environments).

```bash
./scripts/check-file-sizes.sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify src/Floorplan
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify src/Floorplan.Tool
dotnet run --project src/Floorplan.Tool --configuration Release --no-build -- verify samples
dotnet test --configuration Release --no-build
for solution in samples/*/*.slnx; do
  dotnet test "$solution" --configuration Release
done
```

Run the CLI directly from source:

```bash
dotnet tool install -g Floorplan.Tool
dotnet new install Floorplan.Templates

dotnet new floorplan-web -n MyShop --mcp
dotnet fp init --sample --mcp
dotnet fp verify ./src --json
dotnet fp mcp
dotnet fp guide
```

## Documentation

- [VerifiedMark .NET Profile Samples](https://github.com/bradwestness/Floorplan/wiki/Profile-Samples). [RoomBooking](https://github.com/bradwestness/Floorplan/tree/main/samples/RoomBooking) proves booking rules against a spec-only interface, and [WebhookOutbox](https://github.com/bradwestness/Floorplan/tree/main/samples/WebhookOutbox) exercises durable delivery under simulated faults.
- [MusicStore Case Study](https://github.com/bradwestness/Floorplan/wiki/MusicStore-Case-Study), [Live MusicStore API & Spec Docs](https://floorplan.westness.cc/examples/musicstore/), & [Sample Solution](https://github.com/bradwestness/Floorplan/tree/main/samples/MusicStore) — end-to-end architectural walkthrough of `MusicStore.slnx` showcasing Floorplan's two-project idiom (`MusicStore.Core` + `MusicStore.Web` + auto-generated xUnit tests) and live `dotnet fp doc` output
- [Spec Format (`*.cs.v.md`) & VerifiedMark Conformance](https://github.com/bradwestness/Floorplan/wiki/Spec-Format) — implementing [VerifiedMark Core `v0.4`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md) + the canonical [.NET / C# Profile (`verifiedmark-dotnet/0.4`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)
- [Wiki](https://github.com/bradwestness/Floorplan/wiki)
- [Roadmap](https://github.com/bradwestness/Floorplan/blob/main/ROADMAP.md)
- [Changelog](https://github.com/bradwestness/Floorplan/blob/main/CHANGELOG.md)
- [Contributing](https://github.com/bradwestness/Floorplan/blob/main/CONTRIBUTING.md)

## License

MIT — see [LICENSE](https://github.com/bradwestness/Floorplan/blob/main/LICENSE).
