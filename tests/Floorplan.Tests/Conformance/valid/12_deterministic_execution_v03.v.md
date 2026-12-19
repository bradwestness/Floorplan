# Checkout/RetryWorkflow

Exercises Core v0.3 deterministic execution and observation rules: scoped HTTP request counts, modeled failure assertions, immutable simulation bindings, and explicit multi-receiver sequence participants.

## Permissions
- Allow: `http`, `clock`, `rng`

## Behavior

### `dispatch(order_id: i64) -> bool`

- Given `order_id > 0`
- Returns `result == true or result == false`

#### Scenario: Scoped HTTP counts and modeled failure
- Given `http POST "https://api.example/charge" -> 503 'retry'`
- When `dispatch(1)`
- Then `fails with "service_unavailable"`
- Then `http POST "https://api.example/charge" was called 1 times in last call`
- Given `http POST "https://api.example/charge" -> 200 'ok'`
- When `dispatch(2)`
- Then `returns == true`
- Then `http POST "https://api.example/charge" was called 1 times in last call`
- Then `http POST "https://api.example/charge" was called 2 times`

#### Simulate (8 seeds, seed_start: 1)
- `let ok = dispatch(1)`
- `ok == true or ok == false`

## Sequence: Multi-receiver checkout
```mermaid
sequenceDiagram
    participant Client
    participant Gateway as checkout/gateway
    participant Ledger as billing/ledger
    Client->>Gateway: dispatch(1)
    Gateway->>Ledger: record(1)
    Ledger-->>Gateway: true
    Gateway-->>Client: true
```
