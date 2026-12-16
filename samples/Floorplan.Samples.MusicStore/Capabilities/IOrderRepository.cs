using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Capabilities;

/// <summary>
/// Capability interface granting controlled persistence access for Music Store orders.
/// </summary>
[FloorplanCapability]
public interface IOrderRepository
{
    int NextOrderId();

    OrderRecord? GetById(int orderId);

    void Save(OrderRecord order);
}
