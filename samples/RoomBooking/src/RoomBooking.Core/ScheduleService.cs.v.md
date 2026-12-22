# RoomBooking/ScheduleService

Schedules reservations by room and calendar day. A room name contains 1–32 ASCII letters, digits, or hyphens and is matched case-insensitively. Availability uses half-open windows from the booking policy. Clients identify a reservation by the ID returned on creation.

## Permissions
- Only: `IScheduleStore`
- Auth: none

## Behavior

### `Book(room: string, day: DateOnly, start: int, end: int?, id: Guid) -> BookingResult`

An invalid room, window, or empty ID is rejected before reading storage. Availability is checked against a snapshot. The service retries against the latest snapshot whenever a competing write wins. For the same room and day, submitting an active ID and its original resolved window returns the original booking. Using an active ID for another window or requesting an overlapping window returns a conflict. A cancelled ID cannot be reused and returns `Gone`, including on a delayed retry.

- Unchecked: `custom IScheduleStore orchestration covered by RoomBooking.Tests`

### `List(room: string, day: DateOnly) -> ImmutableArray<Booking>`

Returns the current snapshot sorted by start time. An invalid room returns an empty list.

- Unchecked: `custom IScheduleStore orchestration covered by RoomBooking.Tests`

### `Cancel(room: string, day: DateOnly, id: Guid) -> bool`

Cancels the reservation with this ID, frees its window, and records the cancelled ID for the room and day. An invalid room or missing ID returns false. A stale snapshot is retried so cancellation preserves concurrent changes to other reservations.

- Unchecked: `custom IScheduleStore orchestration covered by RoomBooking.Tests`

### `Find(room: string, day: DateOnly, id: Guid) -> Booking?`

Returns the reservation with this ID from the current snapshot. An invalid room or missing ID returns no reservation.

- Unchecked: `custom IScheduleStore orchestration covered by RoomBooking.Tests`
