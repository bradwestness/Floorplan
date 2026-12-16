using Floorplan;

namespace MusicStore.Core.Capabilities;

/// <summary>
/// Capability interface granting controlled payment charge and refund execution.
/// </summary>
[FloorplanCapability(Capability = "http")]
public interface IPaymentGateway
{
    bool Charge(int orderId, decimal amount);

    bool Refund(int orderId, decimal amount);
}
