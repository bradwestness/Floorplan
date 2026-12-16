using Floorplan.Samples.MusicStore.Capabilities;

namespace Floorplan.Samples.MusicStore.Web.Infrastructure;

/// <summary>
/// Thin human-reviewed payment adapter recording charges and refunds for local execution and tests.
/// Lives in the host/composition root outside the Floorplan-verified core library.
/// </summary>
public sealed class FakePaymentGateway : IPaymentGateway
{
    private readonly Lock _gate = new();
    private readonly List<(int OrderId, decimal Amount)> _charges = [];
    private readonly List<(int OrderId, decimal Amount)> _refunds = [];
    private bool _approveCharges = true;
    private bool _approveRefunds = true;

    public bool ApproveCharges
    {
        get
        {
            lock (_gate)
            {
                return _approveCharges;
            }
        }
        set
        {
            lock (_gate)
            {
                _approveCharges = value;
            }
        }
    }

    public bool ApproveRefunds
    {
        get
        {
            lock (_gate)
            {
                return _approveRefunds;
            }
        }
        set
        {
            lock (_gate)
            {
                _approveRefunds = value;
            }
        }
    }

    public IReadOnlyList<(int OrderId, decimal Amount)> Charges
    {
        get
        {
            lock (_gate)
            {
                return [.. _charges];
            }
        }
    }

    public IReadOnlyList<(int OrderId, decimal Amount)> Refunds
    {
        get
        {
            lock (_gate)
            {
                return [.. _refunds];
            }
        }
    }

    public bool Charge(int orderId, decimal amount)
    {
        lock (_gate)
        {
            if (!_approveCharges)
            {
                return false;
            }

            _charges.Add((orderId, amount));
            return true;
        }
    }

    public bool Refund(int orderId, decimal amount)
    {
        lock (_gate)
        {
            if (!_approveRefunds)
            {
                return false;
            }

            _refunds.Add((orderId, amount));
            return true;
        }
    }
}
