# MusicStore/Services/AdminOrderService

Capability-confined service demonstrating `verifiedmark-dotnet/0.2` per-slice `## Permissions` with ASP.NET Core `- Auth:` and `- Tenant:` directives.

## Permissions
- Only: `IAlbumCatalog`, `IOrderRepository`, `IPaymentGateway`, `clock`
- Auth: `policy:AdminOnly`
- Tenant: `required`
