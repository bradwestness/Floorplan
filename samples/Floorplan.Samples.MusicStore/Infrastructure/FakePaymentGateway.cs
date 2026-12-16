using Floorplan.Samples.MusicStore.Capabilities;

namespace Floorplan.Samples.MusicStore.Infrastructure;

/// <summary>
/// Thin human-reviewed payment adapter recording charges and refunds for deterministic tests.
/// </summary>
public sealed class FakePaymentGateway : IPaymentGateway
{
    private readonly List<(int OrderId, decimal Amount)> _charges = [];
    private readonly List<(int OrderId, decimal Amount)> _refunds = [];

    public bool ApproveCharges { get; set; } = true;

    public bool ApproveRefunds { get; set; } = true;

    public IReadOnlyList<(int OrderId, decimal Amount)> Charges => _charges;

    public IReadOnlyList<(int OrderId, decimal Amount)> Refunds => _refunds;

    public bool Charge(int orderId, decimal amount)
    {
        if (!ApproveCharges)
        {
            return false;
        }

        _charges.Add((orderId, amount));
        return true;
    }

    public bool Refund(int orderId, decimal amount)
    {
        if (!ApproveRefunds)
        {
            return false;
        }

        _refunds.Add((orderId, amount));
        return true;
    }
}
