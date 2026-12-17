# __RootNs__/OrderRules

Pure, Z3-verified order discount rules.

## Permissions
- Only: `pure`

## Behavior

### `ApplyDiscount(subtotalCents: long, discountPercent: int) -> long`

Applies a percentage discount (`0..=50`) to a non-negative order subtotal in cents.

- Given `0 <= subtotalCents <= 1000000000000`
- Given `0 <= discountPercent <= 50`
- Returns `result >= 0`
- Returns `result <= subtotalCents`
- When `discountPercent == 0`, returns `result == subtotalCents`
- Returns `result == subtotalCents - (subtotalCents * discountPercent / 100)`

| subtotalCents | discountPercent | returns |
| --- | --- | --- |
| 1000 | 0 | 1000 |
| 1000 | 10 | 900 |
| 2500 | 20 | 2000 |
| 0 | 50 | 0 |
