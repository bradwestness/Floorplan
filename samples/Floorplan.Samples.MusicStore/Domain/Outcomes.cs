namespace Floorplan.Samples.MusicStore.Domain;

/// <summary>
/// Result of attempting to place and pay for an album order through <see cref="Shell.MusicStoreShell"/>.
/// </summary>
public sealed record CheckoutOutcome(bool Succeeded, OrderRecord? Order, string? FailureReason)
{
    public static CheckoutOutcome Ok(OrderRecord order) => new(true, order, null);

    public static CheckoutOutcome Fail(string reason) => new(false, null, reason);
}

/// <summary>
/// Result of applying a fulfillment lifecycle event to an existing order.
/// </summary>
public sealed record OrderActionOutcome(bool Succeeded, OrderRecord? Order, string? FailureReason)
{
    public static OrderActionOutcome Ok(OrderRecord order) => new(true, order, null);

    public static OrderActionOutcome Fail(string reason) => new(false, null, reason);
}

/// <summary>
/// Result of attempting a partial or full refund against an existing order.
/// </summary>
public sealed record RefundOutcome(bool Succeeded, OrderRecord? Order, decimal RemainingRefundable, string? FailureReason)
{
    public static RefundOutcome Ok(OrderRecord order, decimal remainingRefundable)
    {
        return new(true, order, remainingRefundable, null);
    }

    public static RefundOutcome Fail(string reason) => new(false, null, 0m, reason);
}
