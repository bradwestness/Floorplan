# __AppNs__/Domain/PricingRules

Pure, Z3-verified catalog pricing and discount rules.

## Permissions
- Only: `pure`

## Behavior

### `ApplyDiscount(priceCents: long, discountPercent: int) -> long`

Applies a percentage discount (`0..=50`) to a non-negative item price in cents.

- Given `0 <= priceCents <= 1000000000000`
- Given `0 <= discountPercent <= 50`
- Returns `result >= 0`
- Returns `result <= priceCents`
- When `discountPercent == 0`, returns `result == priceCents`
- Returns `result == priceCents - (priceCents * discountPercent / 100)`

| priceCents | discountPercent | returns |
| --- | --- | --- |
| 1000 | 0 | 1000 |
| 1000 | 10 | 900 |
| 2500 | 20 | 2000 |
| 0 | 50 | 0 |
