# Floorplan MusicStore Sample

A complete, Floorplan-all-the-way-down .NET 10+ sample application demonstrating every layer of Floorplan's spec-first, capability-confined, Z3-verified architecture.

## Architecture

1. **Verified Pure Cores (`[FloorplanCore]`, `*.cs.md` -> `*.g.cs`)**
   - `Catalog/PricingRules.cs.md` — Exact `decimal` arithmetic (`Real` theory), structured `QuoteInput`/`CheckoutTotals` record structs, `starts_with` promo-code matching, `- Given` preconditions, and positional + named struct example tables.
   - `Catalog/InventoryRules.cs.md` — Checked 32-bit integer arithmetic (`- Overflow: checked`) proving zero signed overflow across reservations, restocks, and reorder checks.
   - `Orders/OrderLifecycle.cs.md` — Mermaid `stateDiagram-v2` finite state machine exhaustively verified by Z3 against both `ApplyEvent` and `CanTransition`, plus `IsRefundableState`.
   - `Orders/RefundRules.cs.md` — Multi-tenant refund authorization and remaining-balance math with cross-core static call inlining (`OrderLifecycle.IsRefundableState`).
   - `Security/ReceiptChecksum.cs.md` — Exact 32-bit two's-complement bit-vector (`- Overflow: bv32`) integrity tag using hex masks (`0x7FFFFFFF`, `0x5A5A`), XOR, and logical/arithmetic shifts (`<<`, `>>>`).
2. **Capability-Confined Shell (`[FloorplanShell]`, `[FloorplanCapability]`)**
   - `Capabilities/` declares `IAlbumCatalog`, `IOrderRepository`, and `IPaymentGateway`.
   - `Shell/MusicStoreShell.cs` injects **only** `[FloorplanCapability]` interfaces and `TimeProvider` (enforced at compile time by `FP0004`), checks untrusted boundaries via source-generated `*Guards` (`PricingRulesGuards`, `InventoryRulesGuards`, `RefundRulesGuards`), and delegates every business decision to the verified cores.
3. **Thin Adapters (`Infrastructure/`)**
   - `InMemoryAlbumCatalog`, `InMemoryOrderRepository`, and `FakePaymentGateway` implement the capability contracts cleanly outside the verified cores.
4. **Zero-Boilerplate Spec Example Tests (`../Floorplan.Samples.MusicStore.Tests/`)**
   - Includes `*.cs.md` specs as `<AdditionalFiles>` so `FloorplanSpecGenerator` automatically emits native xUnit `[Fact]` tests for every Markdown example row alongside shell integration tests in `MusicStoreShellTests.cs`.

## Commands

Verify all specs, Z3 proofs, FSMs, and Roslyn boundary rules:

```bash
dotnet run --project ../../src/Floorplan.Tool -- verify .
```

Run all generated Markdown example tests and shell integration tests:

```bash
dotnet test ../Floorplan.Samples.MusicStore.Tests
```
