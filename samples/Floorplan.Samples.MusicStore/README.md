# Floorplan MusicStore Sample

A complete, Floorplan-all-the-way-down .NET 10+ sample application demonstrating Floorplan's canonical **two-project architecture**: a zero-dependency verified business-logic library (`Floorplan.Samples.MusicStore`) paired with a thin ASP.NET Core Minimal API composition root (`Floorplan.Samples.MusicStore.Web`).

## Solution Layout

1. **`Floorplan.Samples.MusicStore/` — Verified Business Logic Library (zero third-party SDK dependencies)**
   - **Verified Pure Cores (`[FloorplanCore]`, `*.cs.md` -> `*.g.cs`):**
     - `Catalog/PricingRules.cs.md` — Exact `decimal` arithmetic (`Real` theory), structured `QuoteInput`/`CheckoutTotals` record structs, `starts_with` promo-code matching, bounded `- Given` preconditions, and exact tier/promo/tax contracts.
     - `Catalog/InventoryRules.cs.md` — Checked 32-bit integer arithmetic (`Overflow: checked`) proving zero signed overflow across reservations and restocks.
     - `Orders/OrderLifecycle.cs.md` — Mermaid `stateDiagram-v2` finite state machine exhaustively verified by Z3 against both `ApplyEvent` and `CanTransition`, plus `IsRefundableState`.
     - `Orders/RefundRules.cs.md` — Multi-tenant refund authorization, cumulative `$500.00` non-admin threshold, exact remaining-balance math, and cross-core helper inlining (`OrderLifecycle.IsRefundableState`).
     - `Security/ReceiptChecksum.cs.md` — Exact 32-bit two's-complement bit-vector (`Overflow: bv32`) integrity tag using hex masks (`0x7FFFFFFF`, `0x5A5A`), XOR, and shifts (`<<`, `>>>`).
   - **Capabilities (`Capabilities/`, `[FloorplanCapability]`):** `IAlbumCatalog`, `IOrderRepository`, and `IPaymentGateway`.
   - **Capability-Confined Shell (`Shell/MusicStoreShell.cs`, `[FloorplanShell]`):** Injects **only** `[FloorplanCapability]` interfaces and `TimeProvider` (enforced by `FP0004`), validates untrusted boundaries via source-generated `*Guards` (`PricingRulesGuards`, `InventoryRulesGuards`, `RefundRulesGuards`), and delegates every business decision to the verified cores.
2. **`../Floorplan.Samples.MusicStore.Web/` — Thin ASP.NET Core Minimal API Host & Adapters**
   - `Program.cs` & `MusicStoreEndpoints.cs` wire DI (`AddMusicStoreServices`) and map HTTP endpoints (`GET /albums/{sku}`, `POST /orders`, `POST /orders/{orderId}/events`, `POST /orders/{orderId}/refunds`, `GET /orders/{orderId}/receipt`) straight to `MusicStoreShell` with zero business rules.
   - `Infrastructure/` holds the thin human-reviewed capability adapters (`InMemoryAlbumCatalog`, `InMemoryOrderRepository`, `FakePaymentGateway`) completely outside the Floorplan-verified core library.
3. **`../Floorplan.Samples.MusicStore.Tests/` — Auto-Generated Example Tests & Integration Tests**
   - Includes `../Floorplan.Samples.MusicStore/**/*.cs.md` as `<AdditionalFiles>` so `FloorplanSpecGenerator` automatically emits native xUnit `[Fact]` tests for every Markdown example row alongside shell (`MusicStoreShellTests.cs`) and web composition-root (`MusicStoreWebTests.cs`) tests.

## Commands

Verify all specs, Z3 proofs, FSMs, and Roslyn boundary rules against the pure business-logic library:

```bash
dotnet run --project ../../src/Floorplan.Tool -- verify .
```

Run the Minimal API host locally:

```bash
dotnet run --project ../Floorplan.Samples.MusicStore.Web
```

Run all generated Markdown example tests, shell tests, and web host tests:

```bash
dotnet test ../Floorplan.Samples.MusicStore.Tests
```
