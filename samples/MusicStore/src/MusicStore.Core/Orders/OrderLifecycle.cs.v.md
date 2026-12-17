# MusicStore/Orders/OrderLifecycle

Closed-world finite state machine for Music Store orders, verified exhaustively by Z3 against both `ApplyEvent` and `CanTransition`.

## Permissions
- Only: `pure`

## State Machine

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Reserved: Reserve
    Draft --> Cancelled: Cancel
    Reserved --> Paid: Pay
    Reserved --> Cancelled: Cancel
    Paid --> Shipped: Ship
    Paid --> Refunded: Refund
    Shipped --> Delivered: Deliver
    Delivered --> Refunded: Refund
    Cancelled --> [*]
    Refunded --> [*]
```

## Behavior

### `ApplyEvent(current: OrderState, evt: OrderEvent) -> OrderTransitionResult`

Applies a domain event to the current order state according to the verified Mermaid state machine.

| current | evt | returns |
| --- | --- | --- |
| Draft | Reserve | OrderTransitionResult { Accepted: true, NextState: Reserved } |
| Draft | Pay | OrderTransitionResult { Accepted: false, NextState: Draft } |
| Reserved | Pay | OrderTransitionResult { Accepted: true, NextState: Paid } |
| Reserved | Cancel | OrderTransitionResult { Accepted: true, NextState: Cancelled } |
| Paid | Ship | OrderTransitionResult { Accepted: true, NextState: Shipped } |
| Paid | Refund | OrderTransitionResult { Accepted: true, NextState: Refunded } |
| Shipped | Deliver | OrderTransitionResult { Accepted: true, NextState: Delivered } |
| Shipped | Refund | OrderTransitionResult { Accepted: false, NextState: Shipped } |
| Delivered | Refund | OrderTransitionResult { Accepted: true, NextState: Refunded } |
| Cancelled | Pay | OrderTransitionResult { Accepted: false, NextState: Cancelled } |

### `CanTransition(from: OrderState, to: OrderState) -> bool`

Returns whether a direct transition from `from` to `to` exists in the verified Mermaid state machine.

| from | to | returns |
| --- | --- | --- |
| Draft | Reserved | true |
| Draft | Shipped | false |
| Paid | Refunded | true |
| Delivered | Refunded | true |
| Refunded | Draft | false |

### `IsRefundableState(state: OrderState) -> bool`

An order is refundable only when it is in `Paid` or `Delivered` state.

- When `state == OrderState.Paid or state == OrderState.Delivered`, returns `result == true`
- When `state != OrderState.Paid and state != OrderState.Delivered`, returns `result == false`

| state | returns |
| --- | --- |
| Draft | false |
| Paid | true |
| Shipped | false |
| Delivered | true |
| Cancelled | false |
| Refunded | false |
