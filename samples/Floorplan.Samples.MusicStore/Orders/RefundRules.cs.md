# MusicStore/Orders/RefundRules

Multi-tenant refund authorization and exact `decimal` remaining-balance rules.
The generated implementation delegates state eligibility to `OrderLifecycle.IsRefundableState`, which Z3 verifies inline via cross-core call lowering.

## Permissions
- Only: `pure`

## Behavior

### `CanRefund(actor: StoreActor, order: OrderSnapshot, amount: decimal) -> bool`

Authorizes a refund request enforcing tenant isolation, refundable lifecycle state, cumulative `$500.00` admin-approval threshold (preventing split-refund bypass), and remaining paid balance.

- Given `amount > 0.00`
- Given `order.PaidAmount >= 0.00`
- Given `order.RefundedAmount >= 0.00`
- Given `order.RefundedAmount <= order.PaidAmount`
- When `actor.TenantId != order.TenantId`, returns `result == false`
- When `actor.TenantId == order.TenantId and order.State != OrderState.Paid and order.State != OrderState.Delivered`, returns `result == false`
- When `actor.TenantId == order.TenantId and (order.State == OrderState.Paid or order.State == OrderState.Delivered) and order.RefundedAmount + amount > 500.00 and not actor.IsAdmin`, returns `result == false`
- When `actor.TenantId == order.TenantId and (order.State == OrderState.Paid or order.State == OrderState.Delivered) and (order.RefundedAmount + amount <= 500.00 or actor.IsAdmin) and amount > order.PaidAmount - order.RefundedAmount`, returns `result == false`
- When `actor.TenantId == order.TenantId and (order.State == OrderState.Paid or order.State == OrderState.Delivered) and (order.RefundedAmount + amount <= 500.00 or actor.IsAdmin) and amount <= order.PaidAmount - order.RefundedAmount`, returns `result == true`

| actor | order | amount | returns |
| --- | --- | --- | --- |
| StoreActor(1, false) | OrderSnapshot(10, 1, Paid, 100.00, 0.00) | 40.00 | true |
| StoreActor(2, true) | OrderSnapshot(10, 1, Paid, 100.00, 0.00) | 40.00 | false |
| StoreActor(1, true) | OrderSnapshot(10, 1, Shipped, 100.00, 0.00) | 40.00 | false |
| StoreActor(1, false) | OrderSnapshot(11, 1, Delivered, 800.00, 0.00) | 600.00 | false |
| StoreActor(1, false) | OrderSnapshot(11, 1, Delivered, 800.00, 400.00) | 200.00 | false |
| StoreActor(1, true) | OrderSnapshot(11, 1, Delivered, 800.00, 400.00) | 200.00 | true |
| StoreActor(1, true) | OrderSnapshot(12, 1, Paid, 100.00, 75.00) | 30.00 | false |

### `RemainingRefundable(paidAmount: decimal, refundedAmount: decimal) -> decimal`

Computes the exact non-negative refundable balance remaining on an order.

- Given `paidAmount >= 0.00`
- Given `refundedAmount >= 0.00`
- Given `refundedAmount <= paidAmount`
- Returns `result == paidAmount - refundedAmount`
- Returns `result >= 0.00`

| paidAmount | refundedAmount | returns |
| --- | --- | --- |
| 100.00 | 0.00 | 100.00 |
| 100.00 | 35.50 | 64.50 |
| 100.00 | 100.00 | 0.00 |
