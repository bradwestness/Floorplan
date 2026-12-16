using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Infrastructure;

/// <summary>
/// Thin human-reviewed in-memory implementation of <see cref="IAlbumCatalog"/>.
/// </summary>
public sealed class InMemoryAlbumCatalog : IAlbumCatalog
{
    private readonly Dictionary<string, AlbumRecord> _albums = new(StringComparer.Ordinal);

    public InMemoryAlbumCatalog(IEnumerable<AlbumRecord> seedAlbums)
    {
        foreach (AlbumRecord album in seedAlbums)
        {
            _albums[album.Sku] = album;
        }
    }

    public AlbumRecord? GetBySku(string sku)
    {
        return _albums.TryGetValue(sku, out AlbumRecord? album) ? album : null;
    }

    public bool TryUpdateStock(string sku, int newStockCount)
    {
        if (!_albums.TryGetValue(sku, out AlbumRecord? existing))
        {
            return false;
        }

        _albums[sku] = existing with { StockCount = newStockCount };
        return true;
    }
}
