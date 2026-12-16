using Floorplan.Samples.MusicStore.Catalog;
using Floorplan.Samples.MusicStore.Domain;
using Floorplan.Samples.MusicStore.Orders;
using Floorplan.Samples.MusicStore.Security;
using Floorplan.Samples.MusicStore.Shell;
using Floorplan.Samples.MusicStore.Web.Infrastructure;

namespace Floorplan.Samples.MusicStore.Tests;

public sealed class MusicStoreShellTests
{
    private static readonly DateTimeOffset FixedTimestamp = new(2026, 6, 15, 14, 30, 0, TimeSpan.Zero);

    private static (MusicStoreShell Shell, InMemoryAlbumCatalog Catalog, InMemoryOrderRepository Orders, FakePaymentGateway Payments) CreateStore(
        params AlbumRecord[] albums)
    {
        AlbumRecord[] seed = albums.Length > 0
            ? albums
            :
            [
                new AlbumRecord("VINYL-001", "Kind of Blue", "Miles Davis", 40.00m, 10),
                new AlbumRecord("VINYL-002", "A Love Supreme", "John Coltrane", 350.00m, 5),
            ];

        var catalog = new InMemoryAlbumCatalog(seed);
        var orders = new InMemoryOrderRepository();
        var payments = new FakePaymentGateway();
        var clock = new FixedTimeProvider(FixedTimestamp);
        var shell = new MusicStoreShell(catalog, orders, payments, clock);
        return (shell, catalog, orders, payments);
    }

    [Fact]
    public void CheckoutAppliesLoyaltyAndVinylPromoReservesStockAndStampsReceipt()
    {
        (MusicStoreShell shell, InMemoryAlbumCatalog catalog, _, FakePaymentGateway payments) = CreateStore();
        var actor = new StoreActor(TenantId: 7, IsAdmin: false);

        CheckoutOutcome outcome = shell.Checkout(
            actor,
            sku: "VINYL-001",
            quantity: 2,
            tier: LoyaltyTier.Collector,
            promoCode: "VINYL-JAZZ");

        Assert.True(outcome.Succeeded);
        OrderRecord order = Assert.IsType<OrderRecord>(outcome.Order);
        // Subtotal = 80.00; Collector 10% (8.00) + VINYL-JAZZ promo bonus (5.00) = 13.00 discount;
        // Taxable = 67.00; 8% tax = 5.36; Total = 72.36.
        Assert.Equal(OrderState.Paid, order.State);
        Assert.Equal(80.00m, order.Totals.Subtotal);
        Assert.Equal(13.00m, order.Totals.Discount);
        Assert.Equal(5.36m, order.Totals.Tax);
        Assert.Equal(72.36m, order.Totals.Total);
        Assert.Equal(FixedTimestamp, order.CreatedAtUtc);
        Assert.Equal(8, catalog.GetBySku("VINYL-001")?.StockCount);
        Assert.Single(payments.Charges);
        Assert.Equal((order.OrderId, 72.36m), payments.Charges[0]);
        Assert.True(shell.VerifyReceipt(order.OrderId));
    }

    [Fact]
    public void CheckoutDeclinedPaymentRollsBackInventoryReservation()
    {
        (MusicStoreShell shell, InMemoryAlbumCatalog catalog, InMemoryOrderRepository orders, FakePaymentGateway payments) = CreateStore();
        payments.ApproveCharges = false;

        CheckoutOutcome outcome = shell.Checkout(
            new StoreActor(1, false),
            sku: "VINYL-001",
            quantity: 3,
            tier: LoyaltyTier.Standard,
            promoCode: string.Empty);

        Assert.False(outcome.Succeeded);
        Assert.Null(outcome.Order);
        Assert.Equal(10, catalog.GetBySku("VINYL-001")?.StockCount);
        Assert.Null(orders.GetById(1));
    }

    [Fact]
    public void CheckoutRejectsInvalidQuantityOrInsufficientStockViaGeneratedGuards()
    {
        (MusicStoreShell shell, InMemoryAlbumCatalog catalog, _, FakePaymentGateway payments) = CreateStore();
        var actor = new StoreActor(1, false);

        CheckoutOutcome zeroQty = shell.Checkout(actor, "VINYL-001", 0, LoyaltyTier.Standard, string.Empty);
        CheckoutOutcome tooMany = shell.Checkout(actor, "VINYL-001", 11, LoyaltyTier.Standard, string.Empty);

        Assert.False(zeroQty.Succeeded);
        Assert.False(tooMany.Succeeded);
        Assert.Equal(10, catalog.GetBySku("VINYL-001")?.StockCount);
        Assert.Empty(payments.Charges);
    }

    [Fact]
    public void FulfillmentLifecycleFollowsVerifiedMermaidFsm()
    {
        (MusicStoreShell shell, _, _, _) = CreateStore();
        var tenant = new StoreActor(3, false);

        OrderRecord placed = Assert.IsType<OrderRecord>(
            shell.Checkout(tenant, "VINYL-001", 1, LoyaltyTier.Standard, string.Empty).Order);

        OrderActionOutcome invalidDeliver = shell.AdvanceOrder(tenant, placed.OrderId, OrderEvent.Deliver);
        Assert.False(invalidDeliver.Succeeded);

        OrderActionOutcome shipped = shell.AdvanceOrder(tenant, placed.OrderId, OrderEvent.Ship);
        Assert.True(shipped.Succeeded);
        Assert.Equal(OrderState.Shipped, shipped.Order?.State);

        OrderActionOutcome crossTenantDeliver = shell.AdvanceOrder(new StoreActor(99, true), placed.OrderId, OrderEvent.Deliver);
        Assert.False(crossTenantDeliver.Succeeded);

        OrderActionOutcome delivered = shell.AdvanceOrder(tenant, placed.OrderId, OrderEvent.Deliver);
        Assert.True(delivered.Succeeded);
        Assert.Equal(OrderState.Delivered, delivered.Order?.State);
    }

    [Fact]
    public void RefundEnforcesTenantIsolationAdminThresholdStateAndRestocksOnFullRefund()
    {
        (MusicStoreShell shell, InMemoryAlbumCatalog catalog, _, FakePaymentGateway payments) = CreateStore();
        var regularUser = new StoreActor(TenantId: 5, IsAdmin: false);
        var adminUser = new StoreActor(TenantId: 5, IsAdmin: true);
        var otherTenantAdmin = new StoreActor(TenantId: 6, IsAdmin: true);

        OrderRecord bigOrder = Assert.IsType<OrderRecord>(
            shell.Checkout(regularUser, "VINYL-002", 2, LoyaltyTier.Standard, string.Empty).Order);
        Assert.Equal(3, catalog.GetBySku("VINYL-002")?.StockCount);

        // Total is 700.00 + 8% tax = 756.00
        Assert.Equal(756.00m, bigOrder.Totals.Total);

        // Cross-tenant admin is denied.
        Assert.False(shell.RefundOrder(otherTenantAdmin, bigOrder.OrderId, 100.00m).Succeeded);

        // Non-admin cannot refund > 500.00 in a single request.
        Assert.False(shell.RefundOrder(regularUser, bigOrder.OrderId, 600.00m).Succeeded);

        // Partial refund by non-admin <= 500.00 succeeds and keeps state Paid.
        RefundOutcome partial = shell.RefundOrder(regularUser, bigOrder.OrderId, 200.00m);
        Assert.True(partial.Succeeded);
        Assert.Equal(556.00m, partial.RemainingRefundable);
        Assert.Equal(OrderState.Paid, partial.Order?.State);
        Assert.Equal(3, catalog.GetBySku("VINYL-002")?.StockCount);

        // Split-refund bypass attempt: cumulative 200.00 + 350.00 = 550.00 > 500.00 is denied for non-admin.
        Assert.False(shell.RefundOrder(regularUser, bigOrder.OrderId, 350.00m).Succeeded);

        // Over-refunding remaining balance is denied.
        Assert.False(shell.RefundOrder(adminUser, bigOrder.OrderId, 600.00m).Succeeded);

        // Full remaining refund > 500.00 by tenant admin transitions to Refunded and restocks.
        RefundOutcome finalRefund = shell.RefundOrder(adminUser, bigOrder.OrderId, 556.00m);
        Assert.True(finalRefund.Succeeded);
        Assert.Equal(0m, finalRefund.RemainingRefundable);
        Assert.Equal(OrderState.Refunded, finalRefund.Order?.State);
        Assert.Equal(5, catalog.GetBySku("VINYL-002")?.StockCount);
        Assert.Equal(2, payments.Refunds.Count);
    }

    [Fact]
    public void TamperedOrderFailsBitVectorReceiptVerification()
    {
        (MusicStoreShell shell, _, InMemoryOrderRepository orders, _) = CreateStore();
        var actor = new StoreActor(4, true);

        OrderRecord order = Assert.IsType<OrderRecord>(
            shell.Checkout(actor, "VINYL-001", 1, LoyaltyTier.Standard, string.Empty).Order);

        Assert.True(shell.VerifyReceipt(order.OrderId));

        // Simulate storage tampering of the persisted total (including sub-cent and overflow extremes).
        orders.Save(order with { Totals = order.Totals with { Total = 0.01m } });
        Assert.False(shell.VerifyReceipt(order.OrderId));
        Assert.False(shell.AdvanceOrder(actor, order.OrderId, OrderEvent.Ship).Succeeded);
        Assert.False(shell.RefundOrder(actor, order.OrderId, 0.01m).Succeeded);

        orders.Save(order with { Totals = order.Totals with { Total = order.Totals.Total + 0.004m } });
        Assert.False(shell.VerifyReceipt(order.OrderId));

        orders.Save(order with { Totals = order.Totals with { Total = 99_999_999_999.00m } });
        Assert.False(shell.VerifyReceipt(order.OrderId));
    }

    [Fact]
    public void SubCentPricingRoundsCleanlyAndLargeWarehouseRollbackPreservesStock()
    {
        (MusicStoreShell shell, InMemoryAlbumCatalog catalog, _, FakePaymentGateway payments) = CreateStore(
            new AlbumRecord("VINYL-ODD", "Bitches Brew", "Miles Davis", 19.99m, 20_000),
            new AlbumRecord("VINYL-HUGE", "Ultra Rare Box", "Various", 200_000.00m, 5));

        var actor = new StoreActor(8, false);

        // Out-of-bounds price (> 100,000) and null promoCode are rejected cleanly before mutating stock.
        Assert.False(shell.Checkout(actor, "VINYL-HUGE", 1, LoyaltyTier.Standard, string.Empty).Succeeded);
        Assert.Equal(5, catalog.GetBySku("VINYL-HUGE")?.StockCount);
        Assert.False(shell.Checkout(actor, "VINYL-ODD", 1, LoyaltyTier.Standard, null!).Succeeded);
        Assert.Equal(20_000, catalog.GetBySku("VINYL-ODD")?.StockCount);

        // Declined payment on > 10,000 stock restores full 20,000 units without clamping.
        payments.ApproveCharges = false;
        Assert.False(shell.Checkout(actor, "VINYL-ODD", 3, LoyaltyTier.Standard, string.Empty).Succeeded);
        Assert.Equal(20_000, catalog.GetBySku("VINYL-ODD")?.StockCount);
        payments.ApproveCharges = true;

        // $19.99 with Collector 10% (2.00 rounded) + 8% tax (1.44 rounded) -> $19.43 exact cents.
        CheckoutOutcome oddOrder = shell.Checkout(actor, "VINYL-ODD", 1, LoyaltyTier.Collector, string.Empty);
        Assert.True(oddOrder.Succeeded);
        OrderRecord order = Assert.IsType<OrderRecord>(oddOrder.Order);
        Assert.Equal(19.43m, order.Totals.Total);

        // Cent-denominated full refund transitions cleanly to Refunded and restocks to 20,000.
        RefundOutcome refunded = shell.RefundOrder(actor, order.OrderId, 19.43m);
        Assert.True(refunded.Succeeded);
        Assert.Equal(0m, refunded.RemainingRefundable);
        Assert.Equal(OrderState.Refunded, refunded.Order?.State);
        Assert.Equal(20_000, catalog.GetBySku("VINYL-ODD")?.StockCount);
    }

    [Fact]
    public void GeneratedGuardsEnforceSpecPreconditionsDirectly()
    {
        var invalidQuote = new QuoteInput(-10.00m, 1, LoyaltyTier.Standard, string.Empty);
        Assert.False(PricingRulesGuards.CheckComputeCheckoutTotals(invalidQuote, 8));
        Assert.Throws<ArgumentException>(() => PricingRulesGuards.EnsureComputeCheckoutTotals(invalidQuote, 8));
        Assert.False(PricingRulesGuards.TryComputeCheckoutTotals(invalidQuote, 8, out _));

        Assert.False(InventoryRulesGuards.CheckReserveStock(2, 5));
        Assert.Throws<ArgumentException>(() => InventoryRulesGuards.ReserveStock(2, 5));

        var actor = new StoreActor(1, true);
        var snapshot = new OrderSnapshot(1, 1, OrderState.Paid, 100.00m, 0.00m);
        Assert.False(RefundRulesGuards.CheckCanRefund(actor, snapshot, 0.00m));
        Assert.Throws<ArgumentException>(() => RefundRulesGuards.CanRefund(actor, snapshot, 0.00m));

        int tag = ReceiptChecksum.ComputeTag(42, 7236, 7);
        Assert.True(tag >= 0);
        Assert.True(ReceiptChecksum.VerifyTag(42, 7236, 7, tag));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
