# VerifiedMark .NET Profile Samples

Each sample has a standalone solution, a verified core, a host, and xUnit tests. All sample specs run under `dotnet fp verify samples` from the repository root.

| Sample | What it does | Profile features |
| --- | --- | --- |
| [MusicStore](MusicStore-Case-Study) | Checkout, shipping, and refunds | Decimal and bit-vector arithmetic, Mermaid state machine, cross-spec calls |
| [RoomBooking](https://github.com/bradwestness/Floorplan/tree/main/samples/RoomBooking) | Reserve and cancel time in a shared room over HTTP | Spec-only interface, imports, refinement, binding, nullable values, checked arithmetic |
| [WebhookOutbox](https://github.com/bradwestness/Floorplan/tree/main/samples/WebhookOutbox) | Queue, retry, and record delivery of durable work | Filesystem and HTTP permissions, crash scenarios, seeded Faultline simulation and replay |

RoomBooking proves the time-window rules against a portable interface. Its store contract requires atomic compare-and-swap. xUnit forces a stale snapshot and races overlapping HTTP requests to check the behavior of the service and host adapter.

WebhookOutbox executes the same service code against the local demo receiver and Floorplan's virtual filesystem and HTTP capabilities. The simulated crash checks whether a payload or receipt survives restart. The CLI tests also exercise file publication and replay with real files.

## Spec authoring notes

- Scenario steps can assert multiple facts about a single call using `returns`. Simulation properties are expressions. Each call in an expression runs afresh, and the format has no local binding for inspecting one stateful result more than once. The outbox orders its property so a transient failure short-circuits and a repeated call reads a durable acknowledgement.
- The virtual host controls built-in capabilities and supports sequential steps. The room store is a custom capability whose atomicity and concurrent interleavings are exercised through deterministic xUnit tests.
