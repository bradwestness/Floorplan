using Floorplan;
using MusicStore.Core.Domain;

namespace MusicStore.Core.Capabilities;

/// <summary>
/// Capability interface granting controlled persistence access for Music Store orders.
/// </summary>
[FloorplanCapability(Capability = "db")]
public interface IOrderRepository
{
    int NextOrderId();

    OrderRecord? GetById(int orderId);

    void Save(OrderRecord order);
}
