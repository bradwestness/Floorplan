using System.Text.Json.Serialization;
using Floorplan.Samples.MusicStore.Capabilities;
using Floorplan.Samples.MusicStore.Domain;
using Floorplan.Samples.MusicStore.Shell;
using Floorplan.Samples.MusicStore.Web.Infrastructure;

namespace Floorplan.Samples.MusicStore.Web;

/// <summary>
/// HTTP request payload for placing an album order.
/// Note: <see cref="TenantId"/> and <see cref="IsAdmin"/> are demo-only body fields;
/// production hosts should derive <see cref="StoreActor"/> from authenticated <c>ClaimsPrincipal</c> claims.
/// </summary>
public sealed record CheckoutRequest(
    int TenantId,
    bool IsAdmin,
    string? Sku,
    int Quantity,
    LoyaltyTier Tier,
    string? PromoCode);

/// <summary>
/// HTTP request payload for advancing an order through the verified lifecycle FSM.
/// Note: <see cref="TenantId"/> and <see cref="IsAdmin"/> are demo-only body fields.
/// </summary>
public sealed record AdvanceOrderRequest(int TenantId, bool IsAdmin, OrderEvent Event);

/// <summary>
/// HTTP request payload for executing a partial or full refund.
/// Note: <see cref="TenantId"/> and <see cref="IsAdmin"/> are demo-only body fields.
/// </summary>
public sealed record RefundOrderRequest(int TenantId, bool IsAdmin, decimal Amount);

/// <summary>
/// HTTP response payload for receipt integrity verification.
/// </summary>
public sealed record ReceiptVerificationResponse(int OrderId, bool Valid);

/// <summary>
/// Host-level synchronization gate serializing multi-step read-modify-write operations
/// against the singleton in-memory sample adapters (production hosts use database transactions).
/// </summary>
public sealed class MusicStoreHostGate
{
    private readonly Lock _gate = new();

    public TResult Execute<TResult>(Func<TResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            return action();
        }
    }
}

/// <summary>
/// Thin composition-root DI wiring and Minimal API route mapping.
/// Contains zero business rules: every decision delegates to <see cref="MusicStoreShell"/>.
/// </summary>
public static class MusicStoreEndpoints
{
    public static IReadOnlyList<AlbumRecord> DefaultSeedAlbums { get; } =
    [
        new AlbumRecord("VINYL-001", "Kind of Blue", "Miles Davis", 40.00m, 10),
        new AlbumRecord("VINYL-002", "A Love Supreme", "John Coltrane", 350.00m, 5),
        new AlbumRecord("VINYL-003", "Time Out", "The Dave Brubeck Quartet", 29.99m, 15),
    ];

    public static IServiceCollection AddMusicStoreServices(
        this IServiceCollection services,
        IEnumerable<AlbumRecord>? seedAlbums = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddProblemDetails();
        services.ConfigureHttpJsonOptions(static options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddSingleton(clock ?? TimeProvider.System);
        services.AddSingleton<MusicStoreHostGate>();
        services.AddSingleton<IAlbumCatalog>(_ => new InMemoryAlbumCatalog(seedAlbums ?? DefaultSeedAlbums));
        services.AddSingleton<IOrderRepository, InMemoryOrderRepository>();
        services.AddSingleton<IPaymentGateway, FakePaymentGateway>();
        services.AddSingleton<MusicStoreShell>();
        return services;
    }

    public static IEndpointRouteBuilder MapMusicStoreEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapGet("/albums/{sku}", GetAlbum);
        endpoints.MapPost("/orders", Checkout);
        endpoints.MapPost("/orders/{orderId:int}/events", AdvanceOrder);
        endpoints.MapPost("/orders/{orderId:int}/refunds", RefundOrder);
        endpoints.MapGet("/orders/{orderId:int}/receipt", VerifyReceipt);
        return endpoints;
    }

    public static IResult GetAlbum(string sku, IAlbumCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (string.IsNullOrWhiteSpace(sku))
        {
            return Results.BadRequest(new { error = "Album SKU is required." });
        }

        AlbumRecord? album = catalog.GetBySku(sku);
        return album is not null ? Results.Ok(album) : Results.NotFound();
    }

    public static IResult Checkout(CheckoutRequest request, MusicStoreShell shell, MusicStoreHostGate gate)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(gate);

        if (string.IsNullOrWhiteSpace(request.Sku))
        {
            return Results.BadRequest(new { error = "Album SKU is required." });
        }

        var actor = new StoreActor(request.TenantId, request.IsAdmin);
        CheckoutOutcome outcome = gate.Execute(() => shell.Checkout(
            actor,
            request.Sku,
            request.Quantity,
            request.Tier,
            request.PromoCode ?? string.Empty));

        return outcome.Succeeded && outcome.Order is not null
            ? Results.Created($"/orders/{outcome.Order.OrderId}/receipt", outcome.Order)
            : Results.BadRequest(new { error = outcome.FailureReason });
    }

    public static IResult AdvanceOrder(int orderId, AdvanceOrderRequest request, MusicStoreShell shell, MusicStoreHostGate gate)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(gate);

        var actor = new StoreActor(request.TenantId, request.IsAdmin);
        OrderActionOutcome outcome = gate.Execute(() => shell.AdvanceOrder(actor, orderId, request.Event));
        return outcome.Succeeded && outcome.Order is not null
            ? Results.Ok(outcome.Order)
            : Results.BadRequest(new { error = outcome.FailureReason });
    }

    public static IResult RefundOrder(int orderId, RefundOrderRequest request, MusicStoreShell shell, MusicStoreHostGate gate)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(gate);

        var actor = new StoreActor(request.TenantId, request.IsAdmin);
        RefundOutcome outcome = gate.Execute(() => shell.RefundOrder(actor, orderId, request.Amount));
        return outcome.Succeeded && outcome.Order is not null
            ? Results.Ok(outcome)
            : Results.BadRequest(new { error = outcome.FailureReason });
    }

    public static IResult VerifyReceipt(int orderId, MusicStoreShell shell, MusicStoreHostGate gate)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(gate);
        return Results.Ok(new ReceiptVerificationResponse(orderId, gate.Execute(() => shell.VerifyReceipt(orderId))));
    }
}
