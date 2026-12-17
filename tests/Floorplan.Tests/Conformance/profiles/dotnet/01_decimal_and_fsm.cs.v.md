# Billing/InvoiceRules

Sample .NET Profile (`verifiedmark-dotnet/0.2`) specification exercising `decimal`, `long`, `readonly record struct`, and `## State Machine`.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## State Machine
- Verify: `CanTransition`

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Issued : Issue
    Issued --> Paid : Pay
    Issued --> Voided : Void
    Paid --> [*]
    Voided --> [*]
```

## Behavior

### `CalculateTotal(subtotal: decimal, taxRate: decimal) -> decimal`

Calculates invoice total with exact base-10 decimal arithmetic.

- Given `subtotal >= 0.00`
- Given `0.00 <= taxRate <= 1.00`
- Returns `result >= subtotal`

| subtotal | taxRate | returns |
| --- | --- | --- |
| 100.00 | 0.10 | 110.00 |
| 0.00 | 0.25 | 0.00 |

### `CanTransition(current: InvoiceState, trigger: InvoiceEvent) -> bool`

Returns `true` if and only if the transition is permitted by the state diagram above.
