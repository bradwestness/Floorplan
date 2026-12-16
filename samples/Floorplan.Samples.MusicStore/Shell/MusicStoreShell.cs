using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Catalog;
using Floorplan.Samples.MusicStore.Domain;
using Floorplan.Samples.MusicStore.Orders;
using Floorplan.Samples.MusicStore.Security;

namespace Floorplan.Samples.MusicStore.Shell;

/// <summary>
/// Capability-confined imperative shell orchestrating checkout, fulfillment, and refunds.
/// All business decisions delegate to Z3-verified <c>[FloorplanCore]</c> types and
/// source-generated <c>*Guards</c> precondition wrappers.
/// </summary>
[FloorplanShell]
public sealed class MusicStoreShell(
    IAlbumCatalog catalog,
    IOrderRepository orders,
    IPaymentGateway payments,
    TimeProvider clock)
{
    private const int DefaultTaxPercent = 8;
    private const int MaxPerOrder = 50;
    private const int WarehouseCap = 1_000_000;

    private readonly IAlbumCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly IOrderRepository _orders = orders ?? throw new ArgumentNullException(nameof(orders));
    private readonly IPaymentGateway _payments = payments ?? throw new ArgumentNullException(nameof(payments));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>
    /// Places an order: validates preconditions via generated guards, computes exact totals
    /// and cent-normalized payment amount before mutating state, reserves checked inventory,
    /// charges payment, advances the verified FSM, and stamps a bit-vector integrity tag.
    /// </summary>
    public CheckoutOutcome Checkout(
        StoreActor actor,
        string sku,
        int quantity,
        LoyaltyTier tier,
        string promoCode,
        int taxPercent = DefaultTaxPercent)
    {
        AlbumRecord? album = _catalog.GetBySku(sku);
        if (album is null)
        {
            return CheckoutOutcome.Fail($"Album '{sku}' was not found.");
        }

        var quote = new QuoteInput(album.Price, quantity, tier, promoCode);
        if (!PricingRulesGuards.CheckComputeCheckoutTotals(quote, taxPercent))
        {
            return CheckoutOutcome.Fail("Order pricing preconditions were not satisfied.");
        }

        if (!InventoryRulesGuards.CheckCanReserve(album.StockCount, quantity, MaxPerOrder)
            || !InventoryRulesGuards.CanReserve(album.StockCount, quantity, MaxPerOrder)
            || !InventoryRulesGuards.CheckReserveStock(album.StockCount, quantity))
        {
            return CheckoutOutcome.Fail("Insufficient inventory or invalid reservation quantity.");
        }

        // Compute pure pricing and validate cent representability before any side effects.
        CheckoutTotals rawTotals = PricingRulesGuards.ComputeCheckoutTotals(quote, taxPercent);
        CheckoutTotals totals = RoundToCents(rawTotals);
        if (!TryToExactCents(totals.Total, out int totalCents))
        {
            return CheckoutOutcome.Fail("Order total exceeds supported cent-denominated range.");
        }

        OrderTransitionResult reserved = OrderLifecycle.ApplyEvent(OrderState.Draft, OrderEvent.Reserve);
        if (!reserved.Accepted)
        {
            return CheckoutOutcome.Fail("Order could not enter Reserved state.");
        }

        int remainingStock = InventoryRulesGuards.ReserveStock(album.StockCount, quantity);
        if (!_catalog.TryUpdateStock(album.Sku, remainingStock))
        {
            return CheckoutOutcome.Fail("Failed to reserve inventory in catalog.");
        }

        int orderId = _orders.NextOrderId();
        if (!_payments.Charge(orderId, totals.Total))
        {
            bool rolledBack = false;
            if (InventoryRulesGuards.CheckRestock(remainingStock, quantity, WarehouseCap))
            {
                int restoredStock = InventoryRulesGuards.Restock(remainingStock, quantity, WarehouseCap);
                rolledBack = _catalog.TryUpdateStock(album.Sku, restoredStock);
            }

            _ = OrderLifecycle.ApplyEvent(reserved.NextState, OrderEvent.Cancel);
            return CheckoutOutcome.Fail(rolledBack
                ? "Payment was declined; inventory reservation rolled back."
                : "Payment was declined; inventory rollback could not be completed.");
        }

        OrderTransitionResult paid = OrderLifecycle.ApplyEvent(reserved.NextState, OrderEvent.Pay);
        if (!paid.Accepted)
        {
            return CheckoutOutcome.Fail("Order could not enter Paid state.");
        }

        int receiptTag = ReceiptChecksum.ComputeTag(orderId, totalCents, actor.TenantId);
        var record = new OrderRecord(
            orderId,
            actor.TenantId,
            album.Sku,
            quantity,
            paid.NextState,
            totals,
            0m,
            receiptTag,
            _clock.GetUtcNow());

        _orders.Save(record);
        return CheckoutOutcome.Ok(record);
    }

    /// <summary>
    /// Advances a persisted order using the Z3-verified <see cref="OrderLifecycle"/> state machine.
    /// </summary>
    public OrderActionOutcome AdvanceOrder(StoreActor actor, int orderId, OrderEvent evt)
    {
        if (evt == OrderEvent.Refund)
        {
            return OrderActionOutcome.Fail("Use RefundOrder to process refunds.");
        }

        OrderRecord? existing = _orders.GetById(orderId);
        if (existing is null)
        {
            return OrderActionOutcome.Fail($"Order {orderId} was not found.");
        }

        if (existing.TenantId != actor.TenantId)
        {
            return OrderActionOutcome.Fail("Order belongs to another tenant.");
        }

        if (!HasValidReceiptTag(existing))
        {
            return OrderActionOutcome.Fail("Order receipt integrity tag verification failed.");
        }

        OrderTransitionResult transition = OrderLifecycle.ApplyEvent(existing.State, evt);
        if (!transition.Accepted)
        {
            return OrderActionOutcome.Fail($"Transition '{evt}' is not permitted from state '{existing.State}'.");
        }

        OrderRecord updated = existing with { State = transition.NextState };
        _orders.Save(updated);
        return OrderActionOutcome.Ok(updated);
    }

    /// <summary>
    /// Authorizes and executes a partial or full refund via <see cref="RefundRulesGuards"/>
    /// and transitions fully refunded orders to <see cref="OrderState.Refunded"/>.
    /// </summary>
    public RefundOutcome RefundOrder(StoreActor actor, int orderId, decimal amount)
    {
        OrderRecord? existing = _orders.GetById(orderId);
        if (existing is null)
        {
            return RefundOutcome.Fail($"Order {orderId} was not found.");
        }

        if (!HasValidReceiptTag(existing))
        {
            return RefundOutcome.Fail("Order receipt integrity tag verification failed.");
        }

        if (!TryToExactCents(amount, out _))
        {
            return RefundOutcome.Fail("Refund amount must be denominated in exact cents.");
        }

        var snapshot = new OrderSnapshot(
            existing.OrderId,
            existing.TenantId,
            existing.State,
            existing.Totals.Total,
            existing.RefundedAmount);

        if (!RefundRulesGuards.CheckCanRefund(actor, snapshot, amount))
        {
            return RefundOutcome.Fail("Refund request violated contract preconditions.");
        }

        if (!RefundRulesGuards.CanRefund(actor, snapshot, amount))
        {
            return RefundOutcome.Fail("Refund was denied by authorization policy.");
        }

        if (!_payments.Refund(existing.OrderId, amount))
        {
            return RefundOutcome.Fail("Payment gateway declined the refund.");
        }

        decimal newRefundedAmount = existing.RefundedAmount + amount;
        decimal remaining = RefundRulesGuards.RemainingRefundable(existing.Totals.Total, newRefundedAmount);
        OrderState nextState = existing.State;

        if (remaining == 0m)
        {
            OrderTransitionResult refunded = OrderLifecycle.ApplyEvent(existing.State, OrderEvent.Refund);
            if (refunded.Accepted)
            {
                nextState = refunded.NextState;
            }

            AlbumRecord? album = _catalog.GetBySku(existing.Sku);
            if (album is not null && InventoryRulesGuards.CheckRestock(album.StockCount, existing.Quantity, WarehouseCap))
            {
                int restocked = InventoryRulesGuards.Restock(album.StockCount, existing.Quantity, WarehouseCap);
                _catalog.TryUpdateStock(album.Sku, restocked);
            }
        }

        OrderRecord updated = existing with
        {
            State = nextState,
            RefundedAmount = newRefundedAmount,
        };

        _orders.Save(updated);
        return RefundOutcome.Ok(updated, remaining);
    }

    /// <summary>
    /// Verifies the stored <c>bv32</c> integrity tag of a persisted order.
    /// </summary>
    public bool VerifyReceipt(int orderId)
    {
        OrderRecord? existing = _orders.GetById(orderId);
        return existing is not null && HasValidReceiptTag(existing);
    }

    private static bool HasValidReceiptTag(OrderRecord order)
    {
        return TryToExactCents(order.Totals.Total, out int totalCents)
            && ReceiptChecksum.VerifyTag(order.OrderId, totalCents, order.TenantId, order.ReceiptTag);
    }

    private static CheckoutTotals RoundToCents(CheckoutTotals raw)
    {
        decimal subtotal = decimal.Round(raw.Subtotal, 2, MidpointRounding.AwayFromZero);
        decimal discount = decimal.Round(raw.Discount, 2, MidpointRounding.AwayFromZero);
        decimal tax = decimal.Round(raw.Tax, 2, MidpointRounding.AwayFromZero);
        return new CheckoutTotals(subtotal, discount, tax, subtotal - discount + tax);
    }

    private static bool TryToExactCents(decimal amount, out int cents)
    {
        if (amount < int.MinValue / 100m || amount > int.MaxValue / 100m)
        {
            cents = 0;
            return false;
        }

        decimal scaled = amount * 100m;
        decimal truncated = decimal.Truncate(scaled);
        if (scaled != truncated || truncated < int.MinValue || truncated > int.MaxValue)
        {
            cents = 0;
            return false;
        }

        cents = (int)truncated;
        return true;
    }
}
