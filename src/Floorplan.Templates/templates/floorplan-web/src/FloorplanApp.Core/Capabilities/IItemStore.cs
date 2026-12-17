using Floorplan;
using __AppNs__.Core.Shell;

namespace __AppNs__.Core.Capabilities;

[FloorplanCapability("Shell/CatalogShell.cs.v.md")]
public interface IItemStore
{
    CatalogItem? FindById(string itemId);
}
