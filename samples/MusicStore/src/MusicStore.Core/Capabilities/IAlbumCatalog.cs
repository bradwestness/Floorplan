using Floorplan;
using MusicStore.Core.Domain;

namespace MusicStore.Core.Capabilities;

/// <summary>
/// Capability interface granting controlled read/stock-update access to the album catalog.
/// </summary>
[FloorplanCapability(Capability = "db")]
public interface IAlbumCatalog
{
    AlbumRecord? GetBySku(string sku);

    bool TryUpdateStock(string sku, int newStockCount);
}
