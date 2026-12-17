# Case Study: Floorplan MusicStore

The [`samples/MusicStore`](https://github.com/bradwestness/Floorplan/tree/main/samples/MusicStore) solution (`MusicStore.slnx`) is a complete, standalone .NET 10+ reference application built with Floorplan from top to bottom. It demonstrates how to structure a real web application so **business logic is mathematically verified, side effects are statically confined, and human pull-request review stays focused on concise `*.cs.v.md` specifications**.

> Browse the live generated API & Specification documentation for this sample at **[floorplan.westness.cc/examples/musicstore](https://floorplan.westness.cc/examples/musicstore/)** (built with `dotnet fp doc ./samples/MusicStore/src`).

At a glance, `MusicStore.Core` compiles with zero third-party SDK dependencies and verifies automatically via `dotnet fp verify`:

- **5** VerifiedMark specifications (`*.cs.v.md` → `*.g.cs`)
- **47** Z3 formal proofs (exact `decimal` arithmetic, checked 32-bit overflow, `bv32` bit-vectors, multi-tenant authorization, and cross-core call inlining)
- **1** exhaustively verified Mermaid `stateDiagram-v2` order lifecycle FSM
- **63** Markdown example rows automatically compiled into native xUnit `[Fact]` tests (plus 10 shell & HTTP integration tests = **73 tests** across `net10.0` & `net11.0`)

---

## 1. Why the Two-Project Idiom?

In everyday .NET apps, business rules often end up tangled inside Minimal API handlers, controllers, or EF Core repositories—pulling `Microsoft.AspNetCore.App`, database drivers, and HTTP SDKs into every unit test and verification pass.

Floorplan recommends splitting every application into **two clean projects**:

```mermaid
flowchart LR
  HTTP["HTTP Client"] --> Web["MusicStore.Web\n(Thin Composition Root & Adapters)"]
  Web -->|"DI + Route Mapping"| Service["MusicStoreService\n[FloorplanSpec]"]
  Service -->|"Boundary Validation"| Guards["Generated *Guards\n(Pricing / Inventory / Refund)"]
  Service -->|"Pure Decisions"| Specs["5 Pure Verified Specs\n[FloorplanSpec] (Z3-Proved)"]
  Service -->|"Scoped Interfaces (FP0004/FP0005)"| Caps["[FloorplanCapability]\nIAlbumCatalog · IOrderRepository · IPaymentGateway"]
  Web -.->|"Implements"| Caps
```

1. **`src/MusicStore.Core/` — Verified Business-Logic Library (Zero Third-Party SDKs):**
   - References **only** `Floorplan` (attributes) and `Floorplan.Analyzers` (compile-time Roslyn checks + source generators).
   - Holds pure value models (`Domain/`), all five pure `[FloorplanSpec]` rules (`*.cs.v.md` → `*.g.cs`), `[FloorplanCapability]` interfaces (`Capabilities/`), and the capability-confined `[FloorplanSpec]` service (`Services/MusicStoreService.cs`).
   - Because it has zero web, ORM, or cloud SDK dependencies, `dotnet fp verify src/MusicStore.Core` loads in milliseconds and proves every rule offline with Z3.
2. **`src/MusicStore.Web/` — Thin ASP.NET Core Host & Infrastructure Adapters:**
   - Owns `Program.cs` (9 lines), Minimal API route bindings (`MusicStoreEndpoints.cs`), DI wiring, and thin human-reviewed implementations of the capability interfaces (`Infrastructure/InMemoryAlbumCatalog.cs`, `InMemoryOrderRepository.cs`, `FakePaymentGateway.cs`—where a production app would plug in EF Core, Stripe, or Redis).
   - Contains **zero business rules**: every validation, pricing calculation, state transition, refund check, and receipt checksum delegates directly to `MusicStoreService`.
3. **`tests/MusicStore.Tests/` — Zero-Boilerplate Example Tests + Integration Tests:**
   - Includes `src/MusicStore.Core/**/*.cs.v.md` as `<AdditionalFiles>`. Because xUnit is referenced, `FloorplanSpecGenerator` automatically emits a `[Fact]` for every Markdown example table row across all five pure specs—leaving hand-written tests focused solely on end-to-end service orchestration (`MusicStoreServiceTests.cs`) and HTTP wiring (`MusicStoreWebTests.cs`).

---

## 2. Solution Layout & IDE File Nesting

```text
samples/MusicStore/
├── MusicStore.slnx
├── src/
│   ├── MusicStore.Core/
│   │   ├── Catalog/
│   │   │   ├── PricingRules.cs.v.md          # Human spec (exact decimal + structs + string predicates)
│   │   │   │   └── PricingRules.g.cs         # Agent implementation (nested in IDE, collapsed in PRs)
│   │   │   ├── InventoryRules.cs.v.md        # Human spec (Overflow: checked)
│   │   │   │   └── InventoryRules.g.cs
│   │   ├── Orders/
│   │   │   ├── OrderLifecycle.cs.v.md        # Human spec (Mermaid stateDiagram-v2 FSM)
│   │   │   │   └── OrderLifecycle.g.cs
│   │   │   ├── RefundRules.cs.v.md           # Human spec (multi-tenant auth + cross-core call)
│   │   │   │   └── RefundRules.g.cs
│   │   ├── Security/
│   │   │   ├── ReceiptChecksum.cs.v.md       # Human spec (Overflow: bv32 bit-vector math)
│   │   │   │   └── ReceiptChecksum.g.cs
│   │   ├── Capabilities/
│   │   │   ├── IAlbumCatalog.cs              # [FloorplanCapability(Capability = "db")]
│   │   │   ├── IOrderRepository.cs           # [FloorplanCapability(Capability = "db")]
│   │   │   └── IPaymentGateway.cs            # [FloorplanCapability(Capability = "http")]
│   │   ├── Domain/
│   │   │   ├── Models.cs                     # readonly record structs & enums
│   │   │   └── Outcomes.cs                   # CheckoutOutcome, TransitionOutcome, RefundOutcome
│   │   └── Services/
│   │       ├── MusicStoreService.cs.v.md     # Per-slice ## Permissions contract (FP0005)
│   │       └── MusicStoreService.cs          # [FloorplanSpec("MusicStoreService.cs.v.md")] service
│   └── MusicStore.Web/
│       ├── Infrastructure/                   # Human-reviewed capability adapters
│       │   ├── InMemoryAlbumCatalog.cs
│       │   ├── InMemoryOrderRepository.cs
│       │   └── FakePaymentGateway.cs
│       ├── MusicStoreEndpoints.cs            # Minimal API route mapping & DI registration
│       └── Program.cs                        # 9-line composition root
└── tests/
    └── MusicStore.Tests/
        ├── MusicStoreServiceTests.cs         # Service workflow & rollback tests
        └── MusicStoreWebTests.cs             # Minimal API HTTP tests
```

`Floorplan.Analyzers` ships MSBuild `<DependentUpon>` rules so every `*.g.cs` nests directly underneath its sibling `*.cs.v.md` in Visual Studio, Rider, and VS Code C# Dev Kit, while `.gitattributes` (`*.g.cs linguist-generated=true`) collapses `*.g.cs` files in GitHub PR diffs so reviewers read the specifications first.

---

## 3. Inside the Five Pure Verified Specs

Each pure `[FloorplanSpec]` slice (`- Only: pure`) in `MusicStore.Core` exercises a distinct part of `verifiedmark-dotnet/0.1`, enforced statically by `FP0002`–`FP0005` (zero ambient I/O, clock, or randomness) and proved across all inputs by Z3:

| Spec (`*.cs.v.md`) | Verification Features Demonstrated | Key Contracts Proved |
| :--- | :--- | :--- |
| **`Catalog/PricingRules.cs.v.md`** | Exact `decimal` via Z3 `Real` theory, `readonly record struct` (`QuoteInput`, `CheckoutTotals`), `enum`, ordinal `starts_with` / `len` string predicates | Loyalty tier discounts (`0%`/`10%`/`20%`), `"VINYL-"` promo eligibility (`len >= 9` and `subtotal >= 25.00`), exact tax & non-negative grand total |
| **`Catalog/InventoryRules.cs.v.md`** | `## Limits` → `- Overflow: checked` | Path-sensitive proof of zero 32-bit signed integer overflow across `CanReserve`, `ReserveStock`, and `warehouseCap`-clamped `Restock` |
| **`Orders/OrderLifecycle.cs.v.md`** | Closed-world Mermaid `stateDiagram-v2` FSM | Exhaustive Z3 equivalence of every `(OrderState, OrderEvent)` pair against `ApplyEvent` and `CanTransition`, reachability from `Draft`, and terminal soundness (`Cancelled`, `Refunded`) |
| **`Orders/RefundRules.cs.v.md`** | Multi-tenant authorization, exact `decimal`, **cross-core call inlining** | Tenant isolation (`actor.TenantId == order.TenantId`), refundable state check delegating to `OrderLifecycle.IsRefundableState`, and cumulative `$500.00` non-admin threshold preventing split-refund bypass |
| **`Security/ReceiptChecksum.cs.v.md`** | `## Limits` → `- Overflow: bv32` | Exact 32-bit two's-complement wrapping arithmetic, hex masks (`0x7FFFFFFF`, `0x5A5A`), XOR, and shifts (`<<`, `>>>`) proving non-negative integrity tags |

### Example: Closed-World Order Lifecycle FSM

In `Orders/OrderLifecycle.cs.v.md`, the Mermaid diagram renders natively on GitHub **and** serves as the normative Z3 proof specification:

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Reserved: Reserve
    Draft --> Cancelled: Cancel
    Reserved --> Paid: Pay
    Reserved --> Cancelled: Cancel
    Paid --> Shipped: Ship
    Paid --> Refunded: Refund
    Shipped --> Delivered: Deliver
    Delivered --> Refunded: Refund
    Cancelled --> [*]
    Refunded --> [*]
```

If an agent accidentally adds a shortcut allowing `Shipped --> Refunded` in `OrderLifecycle.g.cs`, `dotnet fp verify` rejects the build immediately with a decoded enum counterexample (`current=Shipped, evt=Refund`).

### Example: Preventing Split-Refund Bypass Across Cores

`Orders/RefundRules.cs.v.md` declares tenant isolation and a cumulative `$500.00` refund cap for non-admins:

```markdown
- When `actor.TenantId != order.TenantId`, returns `result == false`
- When `actor.TenantId == order.TenantId and (order.State == OrderState.Paid or order.State == OrderState.Delivered) and order.RefundedAmount + amount > 500.00 and not actor.IsAdmin`, returns `result == false`
```

In `RefundRules.g.cs`, `CanRefund` calls `OrderLifecycle.IsRefundableState(order.State)` rather than duplicating the state check. Floorplan's `CSharpBodyLowerer` inlines verified cross-core helpers into SMT-LIB2 automatically, so Z3 proves the combined behavior across both files.

---

## 4. How the Capability-Confined Service, Generated `*Guards`, and Web Host Fit Together

Pure specs prove properties **assuming their `- Given` preconditions hold**. In a real HTTP API, incoming payloads are untrusted—so `MusicStoreService` bridges untrusted input to verified rules using **source-generated `*Guards`** emitted automatically by `FloorplanSpecGenerator`:

```csharp
[FloorplanSpec("MusicStoreService.cs.v.md")]
public sealed class MusicStoreService(
    IAlbumCatalog catalog,
    IOrderRepository orders,
    IPaymentGateway payments,
    TimeProvider clock)
{
    public CheckoutOutcome Checkout(
        StoreActor actor, string sku, int quantity, LoyaltyTier tier, string promoCode, int taxPercent = 8)
    {
        AlbumRecord? album = _catalog.GetBySku(sku);
        if (album is null)
            return CheckoutOutcome.Fail($"Album '{sku}' was not found.");

        // 1. Validate untrusted boundary inputs via source-generated - Given guards
        var quote = new QuoteInput(album.Price, quantity, tier, promoCode);
        if (!PricingRulesGuards.CheckComputeCheckoutTotals(quote, taxPercent))
            return CheckoutOutcome.Fail("Order pricing preconditions were not satisfied.");

        if (!InventoryRulesGuards.CheckCanReserve(album.StockCount, quantity, MaxPerOrder)
            || !InventoryRulesGuards.CanReserve(album.StockCount, quantity, MaxPerOrder))
            return CheckoutOutcome.Fail("Insufficient inventory or invalid reservation quantity.");

        // 2. Compute exact decimal totals before mutating any state
        CheckoutTotals totals = RoundToCents(PricingRulesGuards.ComputeCheckoutTotals(quote, taxPercent));

        // 3. Advance the verified FSM, reserve inventory, charge payment (with rollback on decline)
        OrderTransitionResult reserved = OrderLifecycle.ApplyEvent(OrderState.Draft, OrderEvent.Reserve);
        int remainingStock = InventoryRulesGuards.ReserveStock(album.StockCount, quantity);
        _catalog.TryUpdateStock(album.Sku, remainingStock);

        // 4. Stamp deterministic bv32 receipt tag and persist
        int receiptTag = ReceiptChecksum.ComputeTag(orderId, totalCents, actor.TenantId);
        ...
    }
}
```

Notice what the compiler enforces at every step:
- **`FP0004` & `FP0005` on `MusicStoreService`:** If an agent tries to inject `HttpClient`, `DbContext`, or `ILogger<T>` directly into `MusicStoreService`—or injects a capability not listed in `MusicStoreService.cs.v.md`'s `## Permissions`—the build fails at compile time. Side effects must cross an explicit `[FloorplanCapability]` interface (`IAlbumCatalog`, `IOrderRepository`, `IPaymentGateway`) or `TimeProvider`.
- **No duplicate guard boilerplate:** `PricingRulesGuards`, `InventoryRulesGuards`, and `RefundRulesGuards` are regenerated automatically from the `- Given` clauses in `*.cs.v.md`. If a human tightens `- Given \`1 <= quote.Quantity <= 50\`` to `<= 25`, the runtime guard updates immediately on the next build.
- **9-line `Program.cs`:** `MusicStore.Web/Program.cs` just wires DI (`AddMusicStoreServices`) and maps HTTP routes (`MapMusicStoreEndpoints`) to `MusicStoreService`. Zero pricing, inventory, or refund logic lives in the web layer.

---

## 5. How the Spec-First Workflow Works in Practice

Suppose a product requirement changes: **Backstage members should receive a 25% discount instead of 20%, and refunds up to `$750.00` should no longer require admin approval.**

1. **Human (or agent) edits only the specs first:**
   - Update `Catalog/PricingRules.cs.v.md` (`Backstage` contract + example table).
   - Update `Orders/RefundRules.cs.v.md` (`500.00` → `750.00` + example rows).
2. **Agent updates `PricingRules.g.cs` and `RefundRules.g.cs`** and iterates against the mechanical oracle—either from the CLI (`dotnet fp verify src/MusicStore.Core --json`) or via the MCP server (`dotnet fp mcp` calling `verifiedmark_prove_fn` on `RefundRules.cs.v.md` / `CanRefund`).
3. **If the agent misses a branch** (for example, updating the table but forgetting to update `RefundRules.g.cs`), Z3 immediately returns a structured `verifiedmark-report/0.1` counterexample witness (`amount=600.00`, `actor.IsAdmin=false`, `result=false`) and the auto-generated xUnit `[Fact]` tests fail on `dotnet test`.
4. **Pull-request review:** GitHub collapses `PricingRules.g.cs` and `RefundRules.g.cs` automatically (`*.g.cs linguist-generated=true`). The human reviewer reads the 6-line Markdown diff in `PricingRules.cs.v.md` and `RefundRules.cs.v.md`, confirms CI's `dotnet fp verify` and `dotnet test` checks are green, and merges with mathematical certainty that the implementation obeys every contract.

---

## 6. Run It Locally

From the repository root:

```bash
# 1. Run Roslyn boundary checks, 47 Z3 proofs, 1 FSM check, and 63 example rows
dotnet run --project src/Floorplan.Tool -- verify samples/MusicStore/src/MusicStore.Core

# 2. Emit normative verifiedmark-report/0.1 JSON
dotnet run --project src/Floorplan.Tool -- verify samples/MusicStore/src/MusicStore.Core --json

# 3. Verify a single spec file (automatically resolves MusicStore.Core.csproj)
dotnet run --project src/Floorplan.Tool -- verify samples/MusicStore/src/MusicStore.Core/Orders/RefundRules.cs.v.md

# 4. Build and run all 73 xUnit tests (63 auto-generated from *.cs.v.md + 10 shell/HTTP tests)
dotnet test samples/MusicStore/MusicStore.slnx

# 5. Launch the Minimal API host
dotnet run --project samples/MusicStore/src/MusicStore.Web
```
