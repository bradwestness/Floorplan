# WebhookOutbox

WebhookOutbox queues event payloads on disk and dispatches them to a receiver. Each event ID is reused on retry. Successful delivery and permanent rejection are recorded so a later dispatch can return the same outcome. Timeouts, HTTP 5xx, and HTTP 408, 425, and 429 leave the event pending.

- `DeliveryPolicy.cs.v.md` proves the HTTP response classification.
- `OutboxService.cs.v.md` grants filesystem and HTTP capabilities and exercises the service with Faultline. Scenarios cover process restart, a full disk, permanent rejection, and timeouts. The seeded simulation injects intermittent HTTP failures.
- `WebhookOutbox.Cli` publishes staged files by renaming them after a file flush and serializes CLI commands that share a directory. The demo receiver handles the HTTP capability locally by writing one file per accepted event. These adapters demonstrate process restart recovery. Power-loss durability also requires durable directory metadata.

There is a window between receiver acceptance and writing the delivery receipt. If the process stops there, the next dispatch resends the event under the same ID. The receiver uses the ID to deduplicate. The sample retains payloads and receipts for replay and handles one event per command.

## Try it

Run from the repository root with the .NET 10 and 11 SDKs installed.

```bash
outbox=$(mktemp -d)
project=samples/WebhookOutbox/src/WebhookOutbox.Cli
dotnet run --project "$project" -f net10.0 -- queue "$outbox" Invoice12 'invoice ready'
dotnet run --project "$project" -f net10.0 -- dispatch "$outbox" Invoice12 503
dotnet run --project "$project" -f net10.0 -- dispatch "$outbox" Invoice12
cat "$outbox/receiver/event-invoice12.payload"
```

The commands print `queued`, `retry`, and `delivered`. The retry exits with status 1. Dispatching again returns `delivered` from the saved receipt. The optional status argument lets you exercise other responses with a new event ID.

## Verify it

```bash
dotnet run --project src/Floorplan.Tool -- verify samples/WebhookOutbox
dotnet test samples/WebhookOutbox/WebhookOutbox.slnx
```

Floorplan runs the policy proofs, examples, and virtual-host checks. xUnit runs the CLI against a temporary directory, including recovery after an incomplete receipt write.
