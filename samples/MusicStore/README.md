# Floorplan MusicStore Sample (`MusicStore.slnx`)

A standalone, Floorplan-all-the-way-down .NET 10+ sample solution demonstrating Floorplan's canonical **two-project architecture**: a zero-SDK verified business-logic library (`src/MusicStore.Core`) paired with a thin ASP.NET Core Minimal API composition root (`src/MusicStore.Web`).

## Solution Layout

```text
samples/MusicStore/
├── MusicStore.slnx
├── src/
│   ├── MusicStore.Core/     # Verified [FloorplanSpec] rules & service, domain models, and [FloorplanCapability] interfaces
│   └── MusicStore.Web/      # Thin ASP.NET Core Minimal API host, DI wiring, and Infrastructure/ capability adapters
└── tests/
    └── MusicStore.Tests/    # Auto-generated xUnit [Fact] example tests + service & HTTP integration tests
```

1. **`src/MusicStore.Core/` — Verified Business Logic Library (zero third-party SDK dependencies)**
   - **Pure Verified Specs (`[FloorplanSpec]` with `- Only: pure`, `*.cs.v.md` -> `*.g.cs`):**
     - `Catalog/PricingRules.cs.v.md` — Exact `decimal` arithmetic (`Real` theory), structured `QuoteInput`/`CheckoutTotals` record structs, `starts_with` promo-code matching, bounded `- Given` preconditions, and exact tier/promo/tax contracts.
     - `Catalog/InventoryRules.cs.v.md` — Checked 32-bit integer arithmetic (`Overflow: checked`) proving zero signed overflow across reservations and restocks.
     - `Orders/OrderLifecycle.cs.v.md` — Mermaid `stateDiagram-v2` finite state machine exhaustively verified by Z3 against both `ApplyEvent` and `CanTransition`, plus `IsRefundableState`.
     - `Orders/RefundRules.cs.v.md` — Multi-tenant refund authorization, cumulative `$500.00` non-admin threshold, exact remaining-balance math, and cross-core helper inlining (`OrderLifecycle.IsRefundableState`).
     - `Security/ReceiptChecksum.cs.v.md` — Exact 32-bit two's-complement bit-vector (`Overflow: bv32`) integrity tag using hex masks (`0x7FFFFFFF`, `0x5A5A`), XOR, and shifts (`<<`, `>>>`).
   - **Capabilities (`Capabilities/`, `[FloorplanCapability]`):** `IAlbumCatalog`, `IOrderRepository`, and `IPaymentGateway`.
   - **Capability-Confined Service (`Services/MusicStoreService.cs`, `[FloorplanSpec("MusicStoreService.cs.v.md")]`):** Injects **only** `[FloorplanCapability]` interfaces and `TimeProvider` (enforced by `FP0004`/`FP0005`), validates untrusted boundaries via source-generated `*Guards` (`PricingRulesGuards`, `InventoryRulesGuards`, `RefundRulesGuards`), and delegates every business decision to the pure verified specs.
2. **`src/MusicStore.Web/` — Thin ASP.NET Core Minimal API Host & Adapters**
   - `Program.cs` & `MusicStoreEndpoints.cs` wire DI (`AddMusicStoreServices`) and map HTTP endpoints (`GET /albums/{sku}`, `POST /orders`, `POST /orders/{orderId}/events`, `POST /orders/{orderId}/refunds`, `GET /orders/{orderId}/receipt`) straight to `MusicStoreService` with zero business rules.
   - `Infrastructure/` holds the thin human-reviewed capability adapters (`InMemoryAlbumCatalog`, `InMemoryOrderRepository`, `FakePaymentGateway`) completely outside the Floorplan-verified core library.
3. **`tests/MusicStore.Tests/` — Auto-Generated Example Tests & Integration Tests**
   - Includes `src/MusicStore.Core/**/*.cs.v.md` as `<AdditionalFiles>` so `FloorplanSpecGenerator` automatically emits native xUnit `[Fact]` tests for every Markdown example row alongside service (`MusicStoreServiceTests.cs`) and web composition-root (`MusicStoreWebTests.cs`) tests.

## Commands

From `samples/MusicStore/`:

```bash
# Verify all specs, Z3 proofs, FSMs, and Roslyn boundary rules against MusicStore.Core
dotnet run --project ../../src/Floorplan.Tool -- verify src/MusicStore.Core

# Build and test the standalone MusicStore solution
dotnet build MusicStore.slnx
dotnet test MusicStore.slnx

# Run the Minimal API host locally
dotnet run --project src/MusicStore.Web
```
