using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Infrastructure;

/// <summary>
/// Thin human-reviewed in-memory implementation of <see cref="IOrderRepository"/>.
/// </summary>
public sealed class InMemoryOrderRepository : IOrderRepository
{
    private readonly Dictionary<int, OrderRecord> _orders = [];
    private int _nextId;

    public int NextOrderId()
    {
        _nextId++;
        return _nextId;
    }

    public OrderRecord? GetById(int orderId)
    {
        return _orders.TryGetValue(orderId, out OrderRecord? order) ? order : null;
    }

    public void Save(OrderRecord order)
    {
        _orders[order.OrderId] = order;
    }
}
