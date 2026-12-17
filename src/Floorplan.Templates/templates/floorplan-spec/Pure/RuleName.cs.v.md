# __SpecNs__/__RuleType__

Pure, Z3-verified business rules.

## Permissions
- Only: `pure`

## Behavior

### `ClampScore(value: int, maxScore: int) -> int`

Clamps a score into `[0, maxScore]`.

- Given `maxScore >= 0`
- Returns `0 <= result <= maxScore`
- When `value < 0`, returns `result == 0`
- When `value > maxScore`, returns `result == maxScore`
- When `0 <= value <= maxScore`, returns `result == value`

| value | maxScore | returns |
| --- | --- | --- |
| -5 | 100 | 0 |
| 42 | 100 | 42 |
| 150 | 100 | 100 |
