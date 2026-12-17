# MusicStore/Catalog/PricingRules

Exact decimal checkout pricing, loyalty tier discounts, promo code validation, and tax totals for the Floorplan Music Store.

## Permissions
- Only: `pure`

## Behavior

### `GetLoyaltyDiscountPercent(tier: LoyaltyTier) -> int`

Maps a customer's `LoyaltyTier` to an integer discount percentage.

- When `tier == LoyaltyTier.Standard`, returns `result == 0`
- When `tier == LoyaltyTier.Collector`, returns `result == 10`
- When `tier == LoyaltyTier.Backstage`, returns `result == 20`

| tier | returns |
| --- | --- |
| Standard | 0 |
| Collector | 10 |
| Backstage | 20 |

### `IsPromoCodeValid(promoCode: string) -> bool`

A promo code is valid if it begins with `"VINYL-"` and is at least 9 characters long.

- Given `is_ascii(promoCode)`
- Returns `result == (len(promoCode) >= 9 and starts_with(promoCode, "VINYL-"))`

| promoCode | returns |
| --- | --- |
| "VINYL-2026" | true |
| "VINYL-99" | false |
| "SAVE-2026" | false |
| "" | false |

### `CalculateDiscount(subtotal: decimal, tier: LoyaltyTier, promoCode: string) -> decimal`

Computes the loyalty discount plus a `$5.00` promo bonus when the promo code is valid and `subtotal >= 25.00`, capped at `subtotal`.

- Given `0.00 <= subtotal <= 10000000.00`
- Given `is_ascii(promoCode)`
- Given `tier == LoyaltyTier.Standard or tier == LoyaltyTier.Collector or tier == LoyaltyTier.Backstage`
- When `tier == LoyaltyTier.Standard and not (len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00)`, returns `result == 0.00`
- When `tier == LoyaltyTier.Standard and len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00`, returns `result == 5.00`
- When `tier == LoyaltyTier.Collector and not (len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00)`, returns `result == subtotal * 10 / 100.00`
- When `tier == LoyaltyTier.Collector and len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00`, returns `result == subtotal * 10 / 100.00 + 5.00`
- When `tier == LoyaltyTier.Backstage and not (len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00)`, returns `result == subtotal * 20 / 100.00`
- When `tier == LoyaltyTier.Backstage and len(promoCode) >= 9 and starts_with(promoCode, "VINYL-") and subtotal >= 25.00`, returns `result == subtotal * 20 / 100.00 + 5.00`
- Returns `result >= 0.00`
- Returns `result <= subtotal`

| subtotal | tier | promoCode | returns |
| --- | --- | --- | --- |
| 100.00 | Standard | "" | 0.00 |
| 100.00 | Collector | "" | 10.00 |
| 100.00 | Backstage | "VINYL-2026" | 25.00 |
| 20.00 | Standard | "VINYL-2026" | 0.00 |

### `ComputeCheckoutTotals(quote: QuoteInput, taxPercent: int) -> CheckoutTotals`

Computes exact decimal subtotal, discount, tax, and grand total for a music store line item.

- Given `0.00 <= quote.UnitPrice <= 100000.00`
- Given `1 <= quote.Quantity <= 50`
- Given `0 <= taxPercent <= 25`
- Given `is_ascii(quote.PromoCode)`
- Given `quote.Tier == LoyaltyTier.Standard or quote.Tier == LoyaltyTier.Collector or quote.Tier == LoyaltyTier.Backstage`
- Returns `result.Subtotal == quote.UnitPrice * quote.Quantity`
- Returns `result.Discount >= 0.00 and result.Discount <= result.Subtotal`
- Returns `result.Tax == (result.Subtotal - result.Discount) * taxPercent / 100.00`
- Returns `result.Tax >= 0.00`
- Returns `result.Total == result.Subtotal - result.Discount + result.Tax`
- Returns `result.Total >= 0.00`

| quote | taxPercent | returns |
| --- | --- | --- |
| QuoteInput(25.00, 2, Standard, "") | 10 | CheckoutTotals { Subtotal: 50.00, Discount: 0.00, Tax: 5.00, Total: 55.00 } |
| QuoteInput(50.00, 2, Collector, "VINYL-2026") | 10 | CheckoutTotals { Subtotal: 100.00, Discount: 15.00, Tax: 8.50, Total: 93.50 } |
| QuoteInput(30.00, 1, Backstage, "INVALID") | 0 | CheckoutTotals(30.00, 6.00, 0.00, 24.00) |
