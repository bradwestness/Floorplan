using Floorplan;
using __AppNs__.Core.Services;

namespace __AppNs__.Core.Capabilities;

[FloorplanCapability("Services/CatalogService.cs.v.md")]
public interface IItemStore
{
    CatalogItem? FindById(string itemId);
}
