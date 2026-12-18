# RoomBooking/WindowRules

Concrete booking window policy used by the room scheduling service.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## Imports
- `BookingWindow.cs.v.md` (allow: `pure`)

## Implements
- `WindowRules` : `RoomBooking/BookingWindow`

## Bindings
- `RoomBooking/BookingWindow` = `RoomBooking/WindowRules::WindowRules`

## Behavior

### `ResolveEnd(start: int, requestedEnd: int?) -> int?`

- When `start < 0 or start > 1425`, returns `result == null`
- When `0 <= start <= 1380 and requestedEnd == null`, returns `result != null and result.Value == start + 60`
- When `1380 < start <= 1425 and requestedEnd == null`, returns `result == null`
- When `0 <= start <= 1425 and requestedEnd != null and start + 15 <= requestedEnd.Value and requestedEnd.Value <= start + 240 and requestedEnd.Value <= 1440`, returns `result == requestedEnd`
- When `0 <= start <= 1425 and requestedEnd != null and (requestedEnd.Value < start + 15 or requestedEnd.Value > start + 240 or requestedEnd.Value > 1440)`, returns `result == null`

| start | requestedEnd | returns |
| --- | --- | --- |
| -2147483648 | null | null |
| 0 | null | 60 |
| 1380 | null | 1440 |
| 1381 | null | null |
| 1425 | 1440 | 1440 |
| 1426 | 1440 | null |
| 600 | 614 | null |
| 600 | 615 | 615 |
| 600 | 840 | 840 |
| 600 | 841 | null |
| 600 | 2147483647 | null |
| 2147483647 | null | null |

### `Overlaps(start: int, end: int, otherStart: int, otherEnd: int) -> bool`

The concrete policy returns false for malformed windows. For well-formed windows it applies the interface's half-open interval rule.

- Returns `result == (0 <= start and start < end and end <= 1440 and 0 <= otherStart and otherStart < otherEnd and otherEnd <= 1440 and start < otherEnd and otherStart < end)`

| start | end | otherStart | otherEnd | returns |
| --- | --- | --- | --- | --- |
| 540 | 600 | 600 | 660 | false |
| 540 | 601 | 600 | 660 | true |
| 540 | 660 | 560 | 580 | true |
| 540 | 600 | 540 | 600 | true |
| 540 | 540 | 480 | 600 | false |
| 540 | 600 | -1 | 560 | false |
