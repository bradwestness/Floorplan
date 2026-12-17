using __AppNs__.Core.Capabilities;
using __AppNs__.Core.Services;
using __AppNs__.Web.Infrastructure;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IItemStore, InMemoryItemStore>();
builder.Services.AddSingleton<CatalogService>();

WebApplication app = builder.Build();

app.MapGet("/items/{id}/quote", (string id, int discountPercent, CatalogService catalog) =>
{
    QuoteResult? quote = catalog.QuoteItem(id, discountPercent);
    return quote is null ? Results.NotFound() : Results.Ok(quote);
});

app.Run();
