# RoomBooking/BookingWindow

Portable contract for booking one room on one day. Times are integer minutes after midnight and each window includes its start and excludes its end. Bookings last between 15 minutes and four hours.

## Permissions
- Only: `pure`

## Limits
- Overflow: checked

## Interface

### `ResolveEnd(start: int, requestedEnd: int?) -> int?`

Omitting the end selects a 60-minute booking when it fits before midnight. An invalid window has no resolved end.

- Returns `(result == null) == (start < 0 or start > 1425 or (requestedEnd == null and start > 1380) or (requestedEnd != null and (requestedEnd.Value < start + 15 or requestedEnd.Value > start + 240 or requestedEnd.Value > 1440)))`
- When `requestedEnd == null and 0 <= start <= 1380`, returns `result != null and result.Value == start + 60`
- Returns `result == null or requestedEnd == null or result == requestedEnd`

### `Overlaps(start: int, end: int, otherStart: int, otherEnd: int) -> bool`

- Given `0 <= start < end <= 1440`
- Given `0 <= otherStart < otherEnd <= 1440`
- Returns `result == (start < otherEnd and otherStart < end)`
