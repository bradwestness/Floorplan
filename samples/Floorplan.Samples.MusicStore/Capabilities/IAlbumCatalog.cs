using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Capabilities;

/// <summary>
/// Capability interface granting controlled read/stock-update access to the album catalog.
/// </summary>
[FloorplanCapability]
public interface IAlbumCatalog
{
    AlbumRecord? GetBySku(string sku);

    bool TryUpdateStock(string sku, int newStockCount);
}
