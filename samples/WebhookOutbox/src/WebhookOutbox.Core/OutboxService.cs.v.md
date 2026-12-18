# WebhookOutbox/OutboxService

A file-backed outbox for one receiver. The host serializes commands sharing an outbox. Each event ID is 1–40 ASCII letters or digits and is matched case-insensitively. A queued ID keeps its original payload indefinitely. Dispatch sends that payload to a per-event URL so the receiver can deduplicate retries. If a crash occurs between remote acceptance and recording the receipt, a later dispatch can deliver the same event again.

## Permissions
- Only: `fs`, `http`

## Behavior

### `Queue(id: string, payload: string) -> string`

Returns `queued` after flushing the payload. The same ID and payload are safe to submit again. A different payload for an existing ID returns `conflict`. An invalid ID or empty payload returns `invalid`. An I/O error returns `storage-unavailable`.

#### Scenario: queued payload survives restart and duplicate IDs keep the original payload
- When `Queue("Report1", "ready")`
- Then `returns == "queued"`
- When `crash`
- Then `fs["/outbox/report1.payload"] == "ready"`
- When `Queue("report1", "ready")`
- Then `returns == "queued"`
- When `Queue("report1", "changed")`
- Then `returns == "conflict"`
- Then `fs["/outbox/report1.payload"] == "ready"`
- When `Queue("../report1", "changed")`
- Then `returns == "invalid"`

#### Scenario: disk full prevents accepting new work
- Fault `fs disk_full = true`
- When `Queue("full", "ready")`
- Then `returns == "storage-unavailable"`
- When `crash`
- Then `fs["/outbox/full.payload"] is absent`

### `Dispatch(id: string) -> string`

Returns `missing` for an unknown valid ID. A timeout, network failure, or retryable response returns `retry` and leaves the payload pending. A final response is flushed as `delivered` or `rejected`. Future dispatches return the recorded outcome. Invalid IDs return `invalid` and I/O errors return `storage-unavailable`.

#### Scenario: timeout leaves work pending and a later acknowledgement survives restart
- Given `http POST "https://receiver.test/events/event1" -> timeout`
- Given `http POST "https://receiver.test/events/event1" -> 204 ""`
- When `Queue("event1", "ready")`
- Then `returns == "queued"`
- When `Dispatch("event1")`
- Then `returns == "retry"`
- Then `fs["/outbox/event1.outcome"] is absent`
- When `Dispatch("event1")`
- Then `returns == "delivered"`
- Then `http POST "https://receiver.test/events/event1" was called with "ready"`
- When `crash`
- Then `fs["/outbox/event1.outcome"] == "delivered"`
- When `Dispatch("event1")`
- Then `returns == "delivered"`

#### Scenario: an acknowledgement can be retried when its receipt cannot be written
- Given `fs["/outbox/event4.payload"] = "ready"`
- Given `http POST "https://receiver.test/events/event4" -> 204 ""`
- Fault `fs disk_full = true`
- When `Dispatch("event4")`
- Then `returns == "storage-unavailable"`
- Then `http POST "https://receiver.test/events/event4" was called with "ready"`
- When `crash`
- Then `fs["/outbox/event4.payload"] == "ready"`
- Then `fs["/outbox/event4.outcome"] is absent`
- Fault `fs disk_full = false`
- When `Dispatch("event4")`
- Then `returns == "delivered"`

#### Scenario: permanent rejection is recorded
- Given `fs["/outbox/event2.payload"] = "ready"`
- Given `http POST "https://receiver.test/events/event2" -> 422 ""`
- When `Dispatch("event2")`
- Then `returns == "rejected"`
- When `crash`
- Then `fs["/outbox/event2.outcome"] == "rejected"`

#### Scenario: an already delivered event makes no outbound call
- Given `fs["/outbox/event3.payload"] = "ready"`
- Given `fs["/outbox/event3.outcome"] = "delivered"`
- When `Dispatch("event3")`
- Then `returns == "delivered"`
- Then `http POST "https://receiver.test/events/event3" was not called`

#### Scenario: dispatch never sends an event that has not been queued
- When `Dispatch("missing")`
- Then `returns == "missing"`
- Then `http POST "https://receiver.test/events/missing" was not called`

#### Simulate (32 seeds, seed_start: 200)
- Given `fs["/outbox/sim1.payload"] = "ready"`
- Given `http POST "https://receiver.test/events/sim1" -> 204 ""`
- Fault `http fail_rate = 0.35`
- `Dispatch("sim1") == "retry" or Dispatch("sim1") == "delivered"`

A transient failure short-circuits the property. If the receiver acknowledges the first call, the second call reads the persisted acknowledgement.
