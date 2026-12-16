namespace Floorplan.Samples.MusicStore.Domain;

/// <summary>
/// Customer loyalty tier determining base checkout discount rates.
/// </summary>
public enum LoyaltyTier
{
    Standard = 0,
    Collector = 1,
    Backstage = 2,
}

/// <summary>
/// Closed-world finite state machine states for a Music Store order.
/// </summary>
public enum OrderState
{
    Draft = 0,
    Reserved = 1,
    Paid = 2,
    Shipped = 3,
    Delivered = 4,
    Cancelled = 5,
    Refunded = 6,
}

/// <summary>
/// Events driving transitions in the <see cref="OrderState"/> lifecycle.
/// </summary>
public enum OrderEvent
{
    Reserve = 0,
    Pay = 1,
    Ship = 2,
    Deliver = 3,
    Cancel = 4,
    Refund = 5,
}

/// <summary>
/// Immutable input snapshot for pure checkout pricing rules.
/// </summary>
public readonly record struct QuoteInput(decimal UnitPrice, int Quantity, LoyaltyTier Tier, string PromoCode);

/// <summary>
/// Exact decimal totals computed by <see cref="Catalog.PricingRules"/>.
/// </summary>
public readonly record struct CheckoutTotals(decimal Subtotal, decimal Discount, decimal Tax, decimal Total);

/// <summary>
/// Result of applying an <see cref="OrderEvent"/> to an <see cref="OrderState"/>.
/// </summary>
public readonly record struct OrderTransitionResult(bool Accepted, OrderState NextState);

/// <summary>
/// Authenticated actor attempting an order or refund operation.
/// </summary>
public readonly record struct StoreActor(int TenantId, bool IsAdmin);

/// <summary>
/// Pure order snapshot passed into refund authorization rules.
/// </summary>
public readonly record struct OrderSnapshot(
    int OrderId,
    int TenantId,
    OrderState State,
    decimal PaidAmount,
    decimal RefundedAmount);

/// <summary>
/// Catalog entry stored by <see cref="Capabilities.IAlbumCatalog"/>.
/// </summary>
public sealed record AlbumRecord(string Sku, string Title, string Artist, decimal Price, int StockCount);

/// <summary>
/// Persisted order record managed by <see cref="Capabilities.IOrderRepository"/>.
/// </summary>
public sealed record OrderRecord(
    int OrderId,
    int TenantId,
    string Sku,
    int Quantity,
    OrderState State,
    CheckoutTotals Totals,
    decimal RefundedAmount,
    int ReceiptTag,
    DateTimeOffset CreatedAtUtc);
