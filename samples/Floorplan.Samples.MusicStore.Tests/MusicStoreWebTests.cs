using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;
using Floorplan.Samples.MusicStore.Shell;
using Floorplan.Samples.MusicStore.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

namespace Floorplan.Samples.MusicStore.Tests;

public sealed class MusicStoreWebTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public void WebCompositionRootWiresCapabilitiesAndDelegatesMinimalApiEndpointsToShell()
    {
        var services = new ServiceCollection();
        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero));
        services.AddMusicStoreServices(clock: fixedClock);

        using ServiceProvider provider = services.BuildServiceProvider();
        IAlbumCatalog catalog = provider.GetRequiredService<IAlbumCatalog>();
        MusicStoreShell shell = provider.GetRequiredService<MusicStoreShell>();
        MusicStoreHostGate gate = provider.GetRequiredService<MusicStoreHostGate>();

        // GET /albums/{sku}
        Ok<AlbumRecord> foundAlbum = Assert.IsType<Ok<AlbumRecord>>(MusicStoreEndpoints.GetAlbum("VINYL-001", catalog));
        Assert.Equal("Kind of Blue", foundAlbum.Value?.Title);
        Assert.IsType<NotFound>(MusicStoreEndpoints.GetAlbum("MISSING", catalog));

        // POST /orders
        IResult checkoutResult = MusicStoreEndpoints.Checkout(
            new CheckoutRequest(TenantId: 10, IsAdmin: true, Sku: "VINYL-001", Quantity: 2, Tier: LoyaltyTier.Collector, PromoCode: "VINYL-2026"),
            shell,
            gate);
        Created<OrderRecord> created = Assert.IsType<Created<OrderRecord>>(checkoutResult);
        OrderRecord order = Assert.IsType<OrderRecord>(created.Value);
        Assert.Equal(OrderState.Paid, order.State);
        Assert.Equal(72.36m, order.Totals.Total);
        Assert.Equal($"/orders/{order.OrderId}/receipt", created.Location);

        // GET /orders/{id}/receipt
        Ok<ReceiptVerificationResponse> receipt = Assert.IsType<Ok<ReceiptVerificationResponse>>(
            MusicStoreEndpoints.VerifyReceipt(order.OrderId, shell, gate));
        Assert.True(receipt.Value?.Valid);

        // POST /orders/{id}/events
        Ok<OrderRecord> shipped = Assert.IsType<Ok<OrderRecord>>(
            MusicStoreEndpoints.AdvanceOrder(order.OrderId, new AdvanceOrderRequest(10, true, OrderEvent.Ship), shell, gate));
        Assert.Equal(OrderState.Shipped, shipped.Value?.State);

        Ok<OrderRecord> delivered = Assert.IsType<Ok<OrderRecord>>(
            MusicStoreEndpoints.AdvanceOrder(order.OrderId, new AdvanceOrderRequest(10, true, OrderEvent.Deliver), shell, gate));
        Assert.Equal(OrderState.Delivered, delivered.Value?.State);

        // POST /orders/{id}/refunds with huge decimal does not throw OverflowException (clean 400).
        IResult hugeRefund = MusicStoreEndpoints.RefundOrder(
            order.OrderId,
            new RefundOrderRequest(10, true, decimal.MaxValue),
            shell,
            gate);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(hugeRefund).StatusCode);

        // POST /orders/{id}/refunds full refund succeeds.
        Ok<RefundOutcome> refunded = Assert.IsType<Ok<RefundOutcome>>(
            MusicStoreEndpoints.RefundOrder(order.OrderId, new RefundOrderRequest(10, true, 72.36m), shell, gate));
        Assert.Equal(OrderState.Refunded, refunded.Value?.Order?.State);
        Assert.Equal(0m, refunded.Value?.RemainingRefundable);

        // Null SKU or invalid quantity returns 400 BadRequest cleanly.
        IResult missingSku = MusicStoreEndpoints.Checkout(
            new CheckoutRequest(TenantId: 10, IsAdmin: false, Sku: null, Quantity: 1, Tier: LoyaltyTier.Standard, PromoCode: null),
            shell,
            gate);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(missingSku).StatusCode);
    }

    [Fact]
    public async Task MinimalApiHttpPipelineHandlesStringEnumsHugeDecimalsAndConcurrentCheckouts()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMusicStoreServices(
            seedAlbums: [new AlbumRecord("VINYL-LIMITED", "Limited Pressing", "Miles Davis", 50.00m, 10)],
            clock: new FixedTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));

        await using WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.MapMusicStoreEndpoints();
        await app.StartAsync();

        IServerAddressesFeature addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        using var client = new HttpClient { BaseAddress = new Uri(addresses.Addresses.Single()) };

        // Concurrent checkouts requesting 6 units each out of 10 stock: exactly one must succeed (no oversell).
        Task<HttpResponseMessage>[] concurrentOrders = Enumerable.Range(0, 4)
            .Select(_ => client.PostAsJsonAsync(
                "/orders",
                new { tenantId = 1, isAdmin = true, sku = "VINYL-LIMITED", quantity = 6, tier = "Collector", promoCode = "VINYL-2026" }))
            .ToArray();
        HttpResponseMessage[] responses = await Task.WhenAll(concurrentOrders);

        Assert.Equal(1, responses.Count(static r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(3, responses.Count(static r => r.StatusCode == HttpStatusCode.BadRequest));

        HttpResponseMessage winner = responses.Single(static r => r.StatusCode == HttpStatusCode.Created);
        OrderRecord? created = await winner.Content.ReadFromJsonAsync<OrderRecord>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(OrderState.Paid, created.State);

        // Verify huge decimal refund returns 400 BadRequest (never 500 OverflowException).
        HttpResponseMessage hugeRefund = await client.PostAsJsonAsync(
            $"/orders/{created.OrderId}/refunds",
            new { tenantId = 1, isAdmin = true, amount = decimal.MaxValue });
        Assert.Equal(HttpStatusCode.BadRequest, hugeRefund.StatusCode);

        // Verify string enum shipping event and receipt endpoint work over real HTTP.
        HttpResponseMessage shipResp = await client.PostAsJsonAsync(
            $"/orders/{created.OrderId}/events",
            new { tenantId = 1, isAdmin = true, @event = "Ship" });
        Assert.Equal(HttpStatusCode.OK, shipResp.StatusCode);

        ReceiptVerificationResponse? receipt = await client.GetFromJsonAsync<ReceiptVerificationResponse>(
            $"/orders/{created.OrderId}/receipt",
            JsonOptions);
        Assert.NotNull(receipt);
        Assert.True(receipt.Valid);

        await app.StopAsync();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
