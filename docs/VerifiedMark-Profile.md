# Floorplan Profile for VerifiedMark (`floorplan-dotnet/0.1`)

**Status:** Working Draft `v0.1` (Normative Profile Specification)  
**Profile ID:** `floorplan-dotnet/0.1`  
**Core Baseline:** [VerifiedMark Core `v0.1` (Level 1 + FSM)](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md)  
**Extension Rules:** [VerifiedMark Profile & Extension Guide](https://github.com/bradwestness/verifiedmark/blob/main/EXTENSIONS.md)

**Floorplan** (`dotnet fp`) implements the **VerifiedMark Core `v0.1`** specification (Level 1 plus closed-world Mermaid `stateDiagram-v2` finite state machines) and extends it with idiomatic .NET / C# value types (`decimal`, `long`, `readonly record struct`), Roslyn 3-tier capability-confinement analyzers, persistent SHA-256 Z3 proof caching, and `*.g.cs` PR diff hygiene.

For a quick authoring guide, see [Spec Format (`*.cs.md`)](Spec-Format).

---

## 1. Profile Identity & File Conventions

| Property | Value |
| :--- | :--- |
| **Profile ID** | `floorplan-dotnet/0.1` |
| **Core Baseline** | `verifiedmark-core/0.1` (Level 1 + Closed-World Mermaid `stateDiagram-v2` FSMs) |
| **Specification File Suffix** | `*.cs.md` (auto-registered as MSBuild `AdditionalFiles` via `Floorplan.Analyzers`) |
| **Implementation Artifact** | `<Name>.g.cs` (verified C# `[FloorplanCore]` / `[FloorplanShell]` code and generated metadata) |
| **PR Diff Hygiene** | `*.g.cs linguist-generated=true` in `.gitattributes` |
| **Analyzer Coverage Rule** | All Floorplan Roslyn analyzers MUST set `GeneratedCodeAnalysisFlags.Analyze \| GeneratedCodeAnalysisFlags.ReportDiagnostics` so `*.g.cs` implementations can never bypass capability or contract checks. |

All non-negotiable VerifiedMark Core invariants apply strictly: GFM renderability, anti-cheat contract overlay (`*.cs.md` contracts are authoritative during Z3 verification), reserved `result` parameter prohibition, fail-closed parsing (unclosed code fences, missing `# <name>`, malformed signatures/directives), and deterministic verification verdicts with concrete counterexample witnesses.

---

## 2. Core Baseline Summary (`verifiedmark-core/0.1`)

Floorplan currently implements **VerifiedMark Core `v0.1` Level 1** plus **Closed-World Mermaid State Machines** from [VerifiedMark `SPEC.md`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md):

- **Header & Docstrings:** `# Namespace/TypeName` and free-form summary prose.
- **`## Permissions`:** `- Only: \`pure\`` (and capability lists).
- **`## Limits` (Core):** `- Overflow: checked | unbounded` (`int`), enforcing signed overflow and division-by-zero proofs in Z3.
- **`## Behavior`:** Exported method signatures `### \`MethodName(param: Type, ...) -> ReturnType\``, BDD contracts (`- Given \`...\``, `- Returns \`...\``, `- When \`...\`, returns \`...\``), expression grammar with chained comparisons (`0 <= a <= b`), `and`/`or`/`not`/`implies`, dotted member access (`order.Subtotal`, `result.Total`), and inline GFM pipe tables (`returns`).
- **Executable Mermaid State Machines (`stateDiagram-v2`):** Module-level `## States` (with optional `- Verify: \`MethodName\``) and `stateDiagram-v2` fences inside `## Behavior`, checked for determinism, reachability, dead-end/livelock soundness, 1-to-1 C# `enum` completeness, and exhaustive Z3 transition equivalence.
- **Verification Pipeline & JSON Diagnostics:** `dotnet fp verify [dir] [--json]` emitting structured deterministic verdicts and enum/value-decoded counterexamples.

The sections below specify every **.NET / C# extension** added by `floorplan-dotnet/0.1`.

---

## 3. .NET / C# Host Types & SMT Theories (Extension Point 2.1)

In addition to VerifiedMark Core portable types (`bool`, `int`, `string`, enums, structs), `floorplan-dotnet/0.1` maps idiomatic C# types directly to exact Z3 SMT-LIB2 theories:

| C# / Spec Type | SMT-LIB2 Encoding | Notes |
| :--- | :--- | :--- |
| `int` (`Int32`) | `Int` (with `[-2^31, 2^31 - 1]` bounds under `Overflow: checked`) | Signed 32-bit integer. |
| `long` (`Int64`) | `Int` (with `[-2^63, 2^63 - 1]` bounds under `Overflow: checked`) | Signed 64-bit integer. |
| `decimal` | Exact `Real` arithmetic | Base-10 decimal literals (`19.99`, `0.00`) proved without binary floating-point rounding drift. |
| `string` | SMT-LIB2 `String` theory | Supports built-in string predicates `len(s)`, `starts_with(s, p)`, `ends_with(s, p)`, and `contains(s, p)`. |
| `char` | Integer Unicode code unit (`0..=65535`) | Supports C# `char` literals. |
| `enum` | Bounded integer discriminant | Qualified or unqualified enum constants decoded back to C# member names in counterexamples. |
| `readonly record struct` | Scalarized per-field SMT variables | Referenced via dotted names (`order.Subtotal`, `result.Total`); supports both named (`Summary { Tax: 10.00, Total: 110.00 }`) and positional (`OrderSnapshot(1, 100.00, 0.00)`) Markdown table literals. |

---

## 4. Roslyn 3-Tier Capability Confinement (Extension Point 2.2)

Instead of relying on a custom bytecode sandbox, `floorplan-dotnet/0.1` enforces `## Permissions` at compile time inside any standard .NET build via **Roslyn analyzers (`Floorplan.Analyzers`)** over a 3-tier architecture:

| Tier Attribute | Role | Compile-Time Enforcement |
| :--- | :--- | :--- |
| `[FloorplanCore]` | Pure, Z3-verified domain rules (`Only: pure`) | `FP0002` forbids ambient I/O, filesystem, network, clock, and randomness APIs (including across `*.g.cs`); `FP0003` restricts signatures/fields to Z3-provable value types and other `[FloorplanCore]` types; `FP0004` restricts constructor injection. |
| `[FloorplanCapability]` | Explicitly scoped side-effect interface (e.g., database, HTTP, clock) | Declares audited host capability boundaries injectable into shells. |
| `[FloorplanShell]` | Imperative orchestration layer connecting cores and capabilities | `FP0004` restricts constructor dependencies strictly to `[FloorplanCore]`, `[FloorplanCapability]`, `[FloorplanShell]`, and `TimeProvider`. |

`FP0001` validates `*.cs.md` specification syntax at build time inside the IDE and `dotnet build`.

---

## 5. Profile Directives, Verification & Proof Caching (Extension Point 2.3)

### 5.1 Checked Overflow Semantics (`## Limits`)

Under `- Overflow: checked` (or CLI `--overflow`), `floorplan-dotnet/0.1` generates path-sensitive Z3 proof obligations covering:
- Signed `int` (`Int32`) and `long` (`Int64`) addition, subtraction, multiplication, and unary negation (`MinValue`) overflow.
- Division and remainder by zero, plus `MinValue / -1` and `MinValue % -1`.
- Short-circuit boolean guards (`&&`, `||`) and C# `switch` expression arm guards.

### 5.2 Exhaustive Z3 FSM Verification (`## States`)

`## States` supports an optional `- Verify: \`MethodName\`` directive binding a `stateDiagram-v2` block to a `[FloorplanCore]` transition method. Floorplan verifies all four idiomatic C# transition signatures exhaustively in Z3 (including tuple and property pattern `switch` expressions):
- `(TState, TState) -> bool`
- `(TState, TEvent) -> bool`
- `(TState, TEvent) -> TState`
- `(TState, TEvent) -> readonly record struct(bool, TState)`

### 5.3 Content-Addressed Z3 Proof Cache (`.floorplan-cache/`)

`dotnet fp verify` caches `Proved` verdicts keyed by a deterministic SHA-256 digest (normalized across LF/CRLF line endings) inside `.floorplan-cache/`, with atomic writes, corruption recovery, `--no-cache`, and `--cache-dir <dir>`.

### 5.4 Pinned Z3 Provisioning (`dotnet fp setup`)

`dotnet fp` resolves Z3 deterministically via `FLOORPLAN_Z3` -> `PATH` -> `~/.floorplan/tools/z3/`, automatically provisioning a pinned, SHA-256-verified Z3 binary on first run (disable with `--no-download` or `FLOORPLAN_NO_DOWNLOAD=1` in offline environments).

---

## 6. Implementation Binding, Roslyn Generation & Execution (Extension Points 2.4 & 2.5)

1. **Incremental Roslyn Source Generator (`FloorplanSpecGenerator`):** Reads `**/*.cs.md` `AdditionalFiles` (auto-wired by `buildTransitive/Floorplan.Analyzers.props`) and emits deterministic `*.g.cs` spec metadata into the compilation.
2. **Roslyn `IOperation` Lowering (`CSharpBodyLowerer`):** Compiles C# `[FloorplanCore]` implementations directly from Roslyn semantic trees into SMT-LIB2 verification conditions, supporting modular cross-`[FloorplanCore]` helper composition with cycle detection.
3. **Collectible Example Execution (`ExampleTableRunner`):** Compiles verified implementations into an isolated collectible `AssemblyLoadContext` to execute every Markdown example table row deterministically.
4. **Onboarding (`dotnet fp init` & `dotnet fp guide`):** Idempotently sets up `.gitattributes` (`*.g.cs linguist-generated=true`), agent skills, and `AGENTS.md` guidance.

---

## 7. Alignment Roadmap Toward VerifiedMark Core Level 2

The following VerifiedMark Core `v0.1` Level 2 features are tracked for upcoming `floorplan-dotnet` releases:
- Per-function `#### State Machine` subsection heading alongside `## States` / `## State Machine`.
- `## Constants`, `## Invariants`, `#### Fuzz`, and `## Tests` + `## Expect Failure` native test specs.
- `Overflow: bv32` / `bv64` two's-complement bitvector mode and source-generated runtime precondition guards from `Given` clauses.
