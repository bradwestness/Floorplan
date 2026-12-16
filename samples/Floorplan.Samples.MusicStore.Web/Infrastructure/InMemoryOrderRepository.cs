using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Web.Infrastructure;

/// <summary>
/// Thin human-reviewed in-memory implementation of <see cref="IOrderRepository"/>.
/// Lives in the host/composition root outside the Floorplan-verified core library.
/// </summary>
public sealed class InMemoryOrderRepository : IOrderRepository
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, OrderRecord> _orders = [];
    private int _nextId;

    public int NextOrderId()
    {
        lock (_gate)
        {
            _nextId++;
            return _nextId;
        }
    }

    public OrderRecord? GetById(int orderId)
    {
        lock (_gate)
        {
            return _orders.TryGetValue(orderId, out OrderRecord? order) ? order : null;
        }
    }

    public void Save(OrderRecord order)
    {
        ArgumentNullException.ThrowIfNull(order);
        lock (_gate)
        {
            _orders[order.OrderId] = order;
        }
    }
}
