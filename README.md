# Floorplan

**Floorplan** (`dotnet fp`) brings an agent-first, Executable Markdown (`*.cs.md`) specification and formal verification workflow to everyday **.NET / C#** applications.

Humans author and review concise **`*.cs.md`** specifications declaring capabilities, contracts, state machines, and executable examples. AI coding agents implement the verified C# cores and generated artifacts as **`*.g.cs`** files (collapsed in PR diffs via `linguist-generated=true` in `.gitattributes`), and Roslyn + Z3 + deterministic test harnesses verify the implementation mechanically—so you review the floorplan, not the wiring.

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
| **`Floorplan`** | Core `*.cs.md` parser, AST models, and `[FloorplanCore]` / `[FloorplanShell]` attributes (`net10.0;net11.0`, zero runtime NuGet dependencies) |
| **`Floorplan.Analyzers`** | Roslyn capability-confinement analyzers (`FP0001`/`FP0002`, active on `*.g.cs`) and `*.cs.md` → `*.g.cs` incremental source generator (`netstandard2.0`) |
| **`Floorplan.Tool`** | `dotnet fp` local/global CLI tool for parsing, validating, and verifying `*.cs.md` specifications (`net10.0`) |

## Quick Start

Requires the **.NET 10+ SDK** (and `z3` on `PATH` for upcoming SMT proof gates).

```bash
./scripts/check-file-sizes.sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
```

Run the CLI directly from source:

```bash
dotnet run --project src/Floorplan.Tool -- --help
dotnet run --project src/Floorplan.Tool -- init /path/to/repo --sample
dotnet run --project src/Floorplan.Tool -- guide
dotnet run --project src/Floorplan.Tool -- check .
```

## Documentation

- [Wiki & Spec Reference](https://github.com/bradwestness/Floorplan/wiki)
- [Roadmap](https://github.com/bradwestness/Floorplan/blob/main/ROADMAP.md)
- [Changelog](https://github.com/bradwestness/Floorplan/blob/main/CHANGELOG.md)
- [Contributing](https://github.com/bradwestness/Floorplan/blob/main/CONTRIBUTING.md)

## License

MIT — see [LICENSE](https://github.com/bradwestness/Floorplan/blob/main/LICENSE).
