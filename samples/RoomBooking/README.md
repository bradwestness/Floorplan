# RoomBooking

RoomBooking is an ASP.NET Core API for scheduling shared rooms. It proves the window policy against an independent VerifiedMark interface and uses immutable snapshots to stop overlapping reservations under concurrent writes.

- `BookingWindow.cs.v.md` describes the contract callers can depend on. `WindowRules.cs.v.md` imports it, declares its implementation and binding, and proves checked minute arithmetic and half-open overlap. Omitting the end requests 60 minutes. Explicit windows run for 15 to 240 minutes and must end by midnight.
- `ScheduleService` can access only the schedule store. It reads the latest snapshot and retries if another request changes the room's schedule before a write is committed. Cancelled IDs are retained for that room and day so a delayed retry cannot recreate a cancelled booking.
- `RoomBooking.Web` supplies the in-memory store and HTTP routes. Run it on loopback for the sample. Schedules and cancelled IDs live for the lifetime of the process.

## Try it

Run from the repository root with the .NET 10 and 11 SDKs installed.

```bash
dotnet run --project samples/RoomBooking/src/RoomBooking.Web -f net10.0 -- --urls http://127.0.0.1:5078
```

Send the requests from another terminal.

```bash
schedule=http://127.0.0.1:5078/rooms/studio-a/bookings/2026-10-12
id=10000000-0000-0000-0000-000000000001
curl -i -H 'Content-Type: application/json' \
  -d "{\"id\":\"$id\",\"start\":540}" "$schedule"
curl "$schedule"
curl -i -X DELETE "$schedule/$id"
```

The first request reserves 09:00–10:00. A booking starting at 10:00 is allowed, and one starting at 09:59 gets HTTP 409. Replaying an active reservation returns HTTP 200. Replaying the same ID after cancellation returns HTTP 410. Use a new ID to book the freed time.

## Verify it

```bash
dotnet run --project src/Floorplan.Tool -- verify samples/RoomBooking
dotnet test samples/RoomBooking/RoomBooking.slnx
```

Verification runs the interface and implementation proofs and Markdown examples. xUnit also tests the HTTP API and forces a competing store write to exercise the snapshot retry.
