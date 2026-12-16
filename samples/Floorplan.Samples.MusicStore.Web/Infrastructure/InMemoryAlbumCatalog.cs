using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;

namespace Floorplan.Samples.MusicStore.Web.Infrastructure;

/// <summary>
/// Thin human-reviewed in-memory implementation of <see cref="IAlbumCatalog"/>.
/// Lives in the host/composition root outside the Floorplan-verified core library.
/// </summary>
public sealed class InMemoryAlbumCatalog : IAlbumCatalog
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AlbumRecord> _albums = new(StringComparer.Ordinal);

    public InMemoryAlbumCatalog(IEnumerable<AlbumRecord> seedAlbums)
    {
        ArgumentNullException.ThrowIfNull(seedAlbums);
        foreach (AlbumRecord album in seedAlbums)
        {
            ArgumentNullException.ThrowIfNull(album);
            ArgumentException.ThrowIfNullOrWhiteSpace(album.Sku);
            _albums[album.Sku] = album;
        }
    }

    public AlbumRecord? GetBySku(string sku)
    {
        if (sku is null)
        {
            return null;
        }

        lock (_gate)
        {
            return _albums.TryGetValue(sku, out AlbumRecord? album) ? album : null;
        }
    }

    public bool TryUpdateStock(string sku, int newStockCount)
    {
        if (sku is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_albums.TryGetValue(sku, out AlbumRecord? existing))
            {
                return false;
            }

            _albums[sku] = existing with { StockCount = newStockCount };
            return true;
        }
    }
}
