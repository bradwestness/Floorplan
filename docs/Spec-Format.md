# Floorplan Spec Format (`*.cs.md`)

Floorplan specifications are standard CommonMark files ending in `.cs.md` so they render natively in GitHub PRs, editors, and documentation sites while parsing deterministically into the `FloorplanSpec` AST.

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

## Generated Files (`*.g.cs`)

All generated and agent-authored C# implementation artifacts use the `*.g.cs` extension:
- Collapsed in GitHub PR diffs via `*.g.cs linguist-generated=true` in `.gitattributes`.
- Explicitly inspected by Floorplan Roslyn analyzers (`GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics`).
