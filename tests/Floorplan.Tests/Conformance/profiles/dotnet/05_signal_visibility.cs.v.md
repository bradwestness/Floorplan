# Signal

Spec-driven visibility fixture for `verifiedmark-dotnet/0.3`: only `Ready` and the state machine helper `CanAdvance` are exposed on the verified surface.

## Permissions

- Only: `pure`

## State Machine

- Verify: `CanAdvance`

```mermaid
stateDiagram-v2
    [*] --> Green
    Green --> Yellow
    Yellow --> Red
    Red --> Green
```

## Behavior

### `Ready() -> bool`

- Returns `result == true`
