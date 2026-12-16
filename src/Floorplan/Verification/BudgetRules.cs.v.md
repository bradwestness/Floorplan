# Floorplan/Verification/BudgetRules

Pure policy rules governing monotonic budget ceilings, solver timeout clamping, and integer coverage floors.

## Permissions
- Only: `pure`

## Behavior

### `IsTighterCeiling(parentLimit: long, childLimit: long) -> bool`

Returns `true` if and only if both limits are non-negative and `childLimit` does not widen `parentLimit`.

- When `parentLimit < 0 or childLimit < 0`, returns `result == false`
- When `parentLimit >= 0 and childLimit >= 0`, returns `result == (childLimit <= parentLimit)`

| parentLimit | childLimit | returns |
| --- | --- | --- |
| 500 | 500 | true |
| 500 | 250 | true |
| 500 | 501 | false |
| 500 | -1 | false |
| -1 | 100 | false |

### `ClampTimeoutSeconds(requestedSeconds: int, minSeconds: int, maxSeconds: int) -> int`

Clamps a requested Z3 solver timeout into the inclusive `[minSeconds, maxSeconds]` interval.

- Given `1 <= minSeconds <= maxSeconds`
- Returns `minSeconds <= result <= maxSeconds`
- When `requestedSeconds < minSeconds`, returns `result == minSeconds`
- When `requestedSeconds > maxSeconds`, returns `result == maxSeconds`
- When `minSeconds <= requestedSeconds <= maxSeconds`, returns `result == requestedSeconds`

| requestedSeconds | minSeconds | maxSeconds | returns |
| --- | --- | --- | --- |
| 0 | 1 | 120 | 1 |
| 10 | 1 | 120 | 10 |
| 500 | 1 | 120 | 120 |

### `IsCoveragePassing(coveredLines: int, totalLines: int, floorPercent: int) -> bool`

Checks whether covered lines meet a percentage floor using exact integer arithmetic.

- Given `0 <= coveredLines <= totalLines`
- Given `0 <= floorPercent <= 100`
- When `totalLines == 0`, returns `result == (floorPercent == 0)`
- When `totalLines > 0`, returns `result == (coveredLines * 100 >= totalLines * floorPercent)`

| coveredLines | totalLines | floorPercent | returns |
| --- | --- | --- | --- |
| 90 | 100 | 90 | true |
| 89 | 100 | 90 | false |
| 0 | 0 | 90 | false |
| 0 | 0 | 0 | true |
