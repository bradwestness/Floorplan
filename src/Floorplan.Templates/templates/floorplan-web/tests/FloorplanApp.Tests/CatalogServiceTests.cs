using __AppNs__.Core.Capabilities;
using __AppNs__.Core.Domain;
using __AppNs__.Core.Services;

namespace __AppNs__.Tests;

public sealed class CatalogServiceTests
{
    [Fact]
    public void QuoteItem_AppliesVerifiedDiscountWithInjectedClock()
    {
        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));
        var service = new CatalogService(new FakeItemStore(), fixedClock);

        QuoteResult? quote = service.QuoteItem("starter", 20);

        Assert.NotNull(quote);
        Assert.Equal(2000, quote.Value.TotalCents);
        Assert.Equal(fixedClock.GetUtcNow(), quote.Value.QuotedAt);
        Assert.False(PricingRulesGuards.CheckApplyDiscount(2500, 60));
    }

    private sealed class FakeItemStore : IItemStore
    {
        public CatalogItem? FindById(string itemId)
        {
            return string.Equals(itemId, "starter", StringComparison.Ordinal)
                ? new CatalogItem("starter", "Starter Plan", 2500)
                : null;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
