# Floorplan/Tool/Verification/CompletenessRules

Z3-proved completeness policy rules governing branch-coverage floors, mutation-score thresholds, and combined completeness verdicts on verified `*.g.cs` implementations.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## Behavior

### `IsValidThresholdPercent(percent: int) -> bool`

Returns `true` if and only if a requested branch-coverage or mutation-score threshold percentage lies within `[0, 100]`.

- When `percent >= 0 and percent <= 100`, returns `result == true`
- When `percent < 0 or percent > 100`, returns `result == false`

| percent | returns |
| --- | --- |
| -1 | false |
| 0 | true |
| 80 | true |
| 100 | true |
| 101 | false |

### `MeetsPercentageFloor(covered: long, total: long, minPercent: long) -> bool`

Determines whether `covered / total` meets or exceeds `minPercent` percent without floating-point rounding drift (`covered * 100 >= minPercent * total`), treating `total == 0` as vacuously passing.

- Given `covered >= 0 and total >= 0 and covered <= total and total <= 1000000 and minPercent >= 0 and minPercent <= 100`
- When `total == 0`, returns `result == true`
- When `total > 0 and covered * 100 >= minPercent * total`, returns `result == true`
- When `total > 0 and covered * 100 < minPercent * total`, returns `result == false`

| covered | total | minPercent | returns |
| --- | --- | --- | --- |
| 0 | 0 | 100 | true |
| 4 | 4 | 100 | true |
| 3 | 4 | 75 | true |
| 3 | 4 | 76 | false |
| 0 | 5 | 0 | true |

### `ComputeWholePercent(covered: long, total: long) -> int`

Computes the truncated whole-number percentage in `[0, 100]` (`100` when `total == 0`).

- Given `covered >= 0 and total >= 0 and covered <= total and total <= 1000000`
- Returns `0 <= result <= 100`
- When `total == 0`, returns `result == 100`
- When `total > 0 and covered == total`, returns `result == 100`
- When `total > 0 and covered == 0`, returns `result == 0`

| covered | total | returns |
| --- | --- | --- |
| 0 | 0 | 100 |
| 0 | 5 | 0 |
| 3 | 4 | 75 |
| 2 | 3 | 66 |
| 5 | 5 | 100 |
