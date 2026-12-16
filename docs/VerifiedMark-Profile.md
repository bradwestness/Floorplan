# Floorplan VerifiedMark Conformance & .NET Bindings

**Implements:**
- [VerifiedMark Core `v0.1` (Level 1 + Closed-World Mermaid FSM)](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md)
- [VerifiedMark .NET / C# Profile (`verifiedmark-dotnet/0.1`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)

The canonical `*.cs.md` specification grammar, .NET type-to-SMT mappings (`int`, `long`, `decimal`, `string`, `char`, `enum`, `readonly record struct`), checked overflow semantics, and C# state-machine verification signatures are defined in the tool-agnostic **[VerifiedMark .NET Profile](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)**.

This page documents **Floorplan's tool-specific implementation details** (Roslyn analyzers, source generators, proof caching, and `dotnet fp` CLI mechanics). For a quick authoring tutorial, see [Spec Format (`*.cs.md`)](Spec-Format).

---

## 1. Roslyn 3-Tier Capability Confinement (`Floorplan.Analyzers`)

Floorplan enforces `## Permissions` at compile time inside any standard .NET build via Roslyn analyzers (`FP0001`–`FP0004`) over a 3-tier attribute architecture:

| Attribute | Role | Compile-Time Enforcement |
| :--- | :--- | :--- |
| `[FloorplanCore]` | Pure, Z3-verified domain rules (`Only: pure`) | `FP0002` forbids ambient I/O, filesystem, network, clock, and randomness APIs (including across `*.g.cs`); `FP0003` restricts signatures/fields to Z3-provable value types and other `[FloorplanCore]` types; `FP0004` restricts constructor injection. |
| `[FloorplanCapability]` | Scoped host side-effect interface (database, HTTP, clock) | Declares audited host capability boundaries injectable into shells. |
| `[FloorplanShell]` | Imperative orchestration layer connecting cores and capabilities | `FP0004` restricts constructor dependencies strictly to `[FloorplanCore]`, `[FloorplanCapability]`, `[FloorplanShell]`, and `TimeProvider`. |

- `FP0001` validates `*.cs.md` syntax at build time inside the IDE and `dotnet build`.
- Every Floorplan analyzer runs with `GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics` so `*.g.cs` implementations can never bypass capability or contract checks.

---

## 2. MSBuild & Incremental Source Generation

- `buildTransitive/Floorplan.Analyzers.props` automatically registers `**/*.cs.md` as MSBuild `AdditionalFiles`.
- `FloorplanSpecGenerator` emits deterministic `*.g.cs` spec metadata into the compilation.
- `dotnet fp init` configures `.gitattributes` (`*.g.cs linguist-generated=true`), agent skills, and `AGENTS.md` onboarding pointers.

---

## 3. Z3 Verification, Caching & Provisioning (`dotnet fp`)

- **Roslyn `IOperation` Lowering (`CSharpBodyLowerer`):** Lowers `[FloorplanCore]` methods (including C# tuple/property-pattern `switch` expressions and modular cross-`[FloorplanCore]` helper calls with cycle detection) directly into SMT-LIB2 verification conditions.
- **Collectible Example Execution (`ExampleTableRunner`):** Compiles verified implementations into an isolated collectible `AssemblyLoadContext` to execute every Markdown example table row deterministically.
- **Persistent Proof Cache (`.floorplan-cache/`):** Stores SHA-256 content-addressed `Proved` verdicts normalized across LF/CRLF line endings, with atomic writes, corruption recovery, `--no-cache`, and `--cache-dir <dir>`.
- **Pinned Z3 Provisioning (`dotnet fp setup`):** Resolves `FLOORPLAN_Z3` -> `PATH` -> `~/.floorplan/tools/z3/`, automatically provisioning a pinned, SHA-256-verified Z3 binary on first run (disable with `--no-download` or `FLOORPLAN_NO_DOWNLOAD=1`).

---

## 4. Roadmap Toward VerifiedMark Core Level 2

Upcoming Floorplan milestones to reach full `verifiedmark-core/0.1` Level 2 conformance:
- Per-function `#### State Machine` heading alongside `## States` / `## State Machine`.
- `## Constants`, `## Invariants`, `#### Fuzz`, and `## Tests` + `## Expect Failure` native test specs.
- `Overflow: bv32` / `bv64` bitvector wrapping mode and source-generated runtime precondition guards from `Given` clauses.
