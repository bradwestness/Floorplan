# Billing/DurableLedger

Durable payment ledger service exercising `verifiedmark-dotnet/0.2` Faultline crash/restart and fault-injection directives.

## Permissions
- Only: `db`, `fs`, `http`, `clock`, `rng`

## Behavior

### `RecordPayment(id: string) -> string`

Writes a durable payment receipt and settles with the upstream processor.

#### Scenario: flushed receipt survives host crash while unflushed scratch file is discarded
- Given `clock = "2026-01-01T00:00:00Z"`
- Given `http POST "https://pay.test/settle" -> 200 '{"ok":true}'`
- When `RecordPayment("inv-1")`
- Then `returns == "settled"`
- When `crash`
- Then `fs["/ledger/inv-1.log"] == "settled"`
- Then `fs["/tmp/scratch.log"] is absent`

#### Simulate (25 seeds, seed_start: 1000)
- Given `clock = "2026-01-01T00:00:00Z"`
- Given `http POST "https://pay.test/settle" -> 200 '{"ok":true}'`
- Fault `http fail_rate = 0.25`
- Fault `http latency = 5ms..150ms`
- Fault `fs torn_write_rate = 0.1`
- `RecordPayment("inv-1") == "settled" or RecordPayment("inv-1") == "retryable"`
