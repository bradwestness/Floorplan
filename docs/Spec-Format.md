# Floorplan Spec Format (`*.cs.md`)

Floorplan specifications are standard CommonMark files ending in `.cs.md` so they render natively in GitHub PRs, editors, and documentation sites while parsing deterministically into the `FloorplanSpec` AST.

> Floorplan's `*.cs.md` format implements **[VerifiedMark Core `v0.1`](https://github.com/bradwestness/verifiedmark/blob/main/SPEC.md)** and the canonical **[VerifiedMark .NET Profile (`verifiedmark-dotnet/0.1`)](https://github.com/bradwestness/verifiedmark/blob/main/profiles/dotnet.md)**. See [Floorplan VerifiedMark Conformance](VerifiedMark-Profile) for Floorplan's Roslyn analyzer, caching, and CLI bindings.

## Structure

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

## Limits (`Overflow: checked`)

Add an optional `## Limits` section to require Z3 proofs that signed `int`/`long` arithmetic never overflows and divisors are never zero (or pass `--overflow` to `dotnet fp verify`):

```markdown
## Limits
- Overflow: checked
```

## Struct & Decimal Support

`[FloorplanCore]` methods may accept and return `decimal` (verified using exact Z3 `Real` arithmetic) and `readonly record struct` snapshots (referenced in contracts via dotted names like `order.Subtotal` and `result.Total`, and in Markdown tables via `OrderSnapshot(1, 100.00, 0.00)` or `CheckoutSummary { Tax: 10.00, Total: 110.00 }`).

## State Machines (`## States` + Mermaid `stateDiagram-v2`)

Declare finite state machines directly in `*.cs.md` using a standard Mermaid `stateDiagram-v2` fenced block under `## States` (with an optional `- Verify: \`MethodName\`` binding):

```markdown
## States

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Submitted : Submit
    Submitted --> Paid : Pay
    Submitted --> Cancelled : Cancel
    Paid --> [*]
    Cancelled --> [*]
```
```

During `dotnet fp verify`, Floorplan checks:
- **Structural graph soundness**: determinism of `(State, Event)` transitions, reachability from `[*] --> Initial`, and dead-end / livelock trap detection when `--> [*]` terminal states are declared.
- **1-to-1 enum completeness**: every diagram state exists on the C# state `enum` and no undocumented enum members exist.
- **Exhaustive Z3 transition equivalence**: proves every valid and invalid `(state, next)` or `(state, event)` pair against `(TState, TState) -> bool`, `(TState, TEvent) -> bool`, `(TState, TEvent) -> TState`, or `(TState, TEvent) -> readonly record struct(bool, TState)` implementations (including C# tuple `switch` expressions), decoding counterexamples back to enum names.

## Proof Cache (`.floorplan-cache/`)

`dotnet fp verify` persists SHA-256 content-addressed Z3 `Proved` verdicts in `.floorplan-cache/` inside the verified directory (normalized across LF/CRLF line endings for cross-OS determinism). Use `--no-cache` to bypass disk caching or `--cache-dir <dir>` to customize the cache path, and add `.floorplan-cache/` to `.gitignore`.

## Generated Files (`*.g.cs`)

All generated and agent-authored C# implementation artifacts use the `*.g.cs` extension:
- Collapsed in GitHub PR diffs via `*.g.cs linguist-generated=true` in `.gitattributes`.
- Automatically nested underneath their sibling `*.cs.md` spec in Visual Studio, JetBrains Rider, and VS Code (C# Dev Kit) via `Floorplan.Analyzers`'s MSBuild `<DependentUpon>` targets (opt out with `<FloorplanAutoNestGeneratedFiles>false</FloorplanAutoNestGeneratedFiles>`), and in VS Code's file explorer via `.vscode/settings.json` configured by `dotnet fp init`.
- Explicitly inspected by Floorplan Roslyn analyzers (`GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics`).
