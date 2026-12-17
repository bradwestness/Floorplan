using __AppNs__.Core.Capabilities;
using __AppNs__.Core.Services;

namespace __AppNs__.Web.Infrastructure;

public sealed class InMemoryItemStore : IItemStore
{
    private static readonly Dictionary<string, CatalogItem> Items = new(StringComparer.OrdinalIgnoreCase)
    {
        ["starter"] = new CatalogItem("starter", "Starter Plan", 2500),
        ["pro"] = new CatalogItem("pro", "Pro Plan", 9900),
    };

    public CatalogItem? FindById(string itemId)
    {
        return Items.TryGetValue(itemId, out CatalogItem item) ? item : null;
    }
}
