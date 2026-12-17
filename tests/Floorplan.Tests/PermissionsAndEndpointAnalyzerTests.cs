using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Floorplan.Analyzers;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class PermissionsAndEndpointAnalyzerTests
{
    private const string AspNetStubs = """
        namespace Microsoft.AspNetCore.Http
        {
            public class HttpContext
            {
                public System.Security.Claims.ClaimsPrincipal User { get; } = new();
            }
        }

        namespace Microsoft.AspNetCore.Authorization
        {
            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Method, AllowMultiple = true)]
            public sealed class AuthorizeAttribute : System.Attribute
            {
                public AuthorizeAttribute() { }
                public AuthorizeAttribute(string policy) { Policy = policy; }
                public string? Policy { get; set; }
                public string? Roles { get; set; }
            }

            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Method)]
            public sealed class AllowAnonymousAttribute : System.Attribute { }
        }

        namespace Microsoft.AspNetCore.Routing
        {
            public interface IEndpointRouteBuilder { }
        }

        namespace Microsoft.AspNetCore.Builder
        {
            public interface IEndpointConventionBuilder { }

            public sealed class RouteHandlerBuilder : IEndpointConventionBuilder { }

            public sealed class RouteGroupBuilder : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, IEndpointConventionBuilder { }

            public static class EndpointRouteBuilderExtensions
            {
                public static RouteHandlerBuilder MapGet(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, System.Delegate handler) => new();
                public static RouteHandlerBuilder MapPost(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, System.Delegate handler) => new();
                public static RouteGroupBuilder MapGroup(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string prefix) => new();
            }

            public static class AuthorizationEndpointConventionBuilderExtensions
            {
                public static TBuilder RequireAuthorization<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder => builder;
                public static TBuilder RequireAuthorization<TBuilder>(this TBuilder builder, params string[] policyNames) where TBuilder : IEndpointConventionBuilder => builder;
                public static TBuilder AllowAnonymous<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder => builder;
                public static TBuilder WithMetadata<TBuilder>(this TBuilder builder, params object[] items) where TBuilder : IEndpointConventionBuilder => builder;
                public static TBuilder WithName<TBuilder>(this TBuilder builder, string name) where TBuilder : IEndpointConventionBuilder => builder;
            }
        }

        namespace Microsoft.AspNetCore.Mvc
        {
            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class HttpPostAttribute : System.Attribute { }

            [System.AttributeUsage(System.AttributeTargets.Method)]
            public sealed class HttpGetAttribute : System.Attribute { }

            [System.AttributeUsage(System.AttributeTargets.Parameter)]
            public sealed class FromServicesAttribute : System.Attribute { }

            public abstract class ControllerBase
            {
                public System.Security.Claims.ClaimsPrincipal User { get; } = new();
                public Microsoft.AspNetCore.Http.HttpContext HttpContext { get; } = new();
            }
        }
        """;

    [Fact]
    public void SpecParserAndGenerator_ParseAndValidateAuthAndTenantDirectives()
    {
        string markdown = """
            # Demo/OrderShell

            ## Permissions
            - Only: `IOrderRepo`, `db`, `clock`
            - Auth: `Policy:AdminOnly`
            - Tenant: `required`
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Equal(SpecPermissionMode.Only, spec.PermissionMode);
        Assert.Equal(["IOrderRepo", "db", "clock"], spec.Permissions);
        Assert.Equal("policy:AdminOnly", spec.AuthRequirement);
        Assert.Equal("required", spec.TenantRequirement);

        string[] invalidSpecs =
        [
            "# Demo/BadAuth\n## Permissions\n- Auth: jwt\n",
            "# Demo/EmptyPolicy\n## Permissions\n- Auth: policy:\n",
            "# Demo/SpacePolicy\n## Permissions\n- Auth: policy: Admin\n",
            "# Demo/DupAuth\n## Permissions\n- Auth: authenticated\n- Auth: anonymous\n",
            "# Demo/BadTenant\n## Permissions\n- Tenant: strict\n",
            "# Demo/DupTenant\n## Permissions\n- Tenant: required\n- Tenant: optional\n",
        ];

        foreach (string bad in invalidSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            ImmutableArray<Diagnostic> genDiags = RunGenerator("Bad.cs.v.md", bad, "");
            Assert.Contains(genDiags, static d => d.Id == "FP0001");
        }
    }

    [Fact]
    public async Task PermissionsAnalyzer_EnforcesExactCapabilitiesAliasesDenyTransitiveShellsAndAmbientCalls()
    {
        string spec = """
            # Demo/CheckoutShell

            ## Permissions
            - Only: `database`, `time`, `IOrderRepo`
            """;

        string source = """
            using System;
            using System.IO;
            using System.Net.Http;
            using Floorplan;

            namespace Demo;

            [FloorplanCapability(Capability = "db")]
            public interface ICatalog { }

            [FloorplanCapability]
            public interface IOrderRepo { }

            [FloorplanCapability(Capability = "http")]
            public interface IPayments { }

            [FloorplanShell]
            public sealed class UnspeccedPaymentShell(IPayments payments)
            {
                private readonly IPayments _p = payments;
            }

            [FloorplanShell("CheckoutShell.cs.v.md")]
            public sealed class AllowedShell(ICatalog catalog, IOrderRepo orders, TimeProvider clock)
            {
                private readonly ICatalog _c = catalog;
                private readonly IOrderRepo _o = orders;
                private readonly TimeProvider _t = clock;
                public DateTimeOffset Now() => DateTimeOffset.UtcNow;
            }

            [FloorplanShell("CheckoutShell.cs.v.md")]
            public sealed class ViolatingShell(IPayments payments, UnspeccedPaymentShell nested)
            {
                public IPayments Extra { get; set; } = payments;
                private readonly UnspeccedPaymentShell _nested = nested;

                public void UseMethodCap(IPayments p)
                {
                    _ = p;
                    _ = File.Exists("a.txt");
                    _ = new HttpClient();
                    _ = Guid.NewGuid();
                }
            }

            [FloorplanShell("MissingShell.cs.v.md")]
            public sealed class MissingSpecShell { }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            source,
            [("CheckoutShell.cs.v.md", spec)],
            new FloorplanPermissionsAnalyzer());

        Assert.DoesNotContain(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AllowedShell", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UnspeccedPaymentShell", StringComparison.Ordinal));

        List<Diagnostic> fp0005 = [.. diags.Where(static d => d.Id == "FP0005")];
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingSpecShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("not found", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ViolatingShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("IPayments", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("System.IO.File.Exists", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("new System.Net.Http.HttpClient()", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("System.Guid.NewGuid", StringComparison.Ordinal));
        // Constructor param + transitive nested shell + settable property + method param + 3 ambient calls + 1 missing spec + field on ViolatingShell + direct capability calls
        Assert.True(fp0005.Count >= 8);
    }

    [Fact]
    public async Task PermissionsAnalyzer_EnforcesDenyPrecedencePureShellsAndAmbiguousSpecs()
    {
        string allowDenySpec = """
            # Demo/DenyShell

            ## Permissions
            - Allow: `db`, `http`, `console`
            - Deny: `http`
            """;

        string pureSpec = """
            # Demo/PureShell

            ## Permissions
            - Only: `pure`
            """;

        string source = """
            using System;
            using Floorplan;

            namespace Demo;

            [FloorplanCapability(Capability = "db")]
            public interface IRepo { }

            [FloorplanCapability(Capability = "http")]
            public interface IHttpCap { }

            [FloorplanShell("DenyShell.cs.v.md")]
            public sealed class DenyShell(IRepo repo, IHttpCap http)
            {
                private readonly IRepo _r = repo;
                private readonly IHttpCap _h = http;
                public void Log() => Console.WriteLine("ok");
            }

            [FloorplanShell("PureShell.cs.v.md")]
            public sealed class PureShell(TimeProvider clock)
            {
                private readonly TimeProvider _clock = clock;
            }

            [FloorplanShell("Dup.cs.v.md")]
            public sealed class AmbiguousShell { }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            source,
            [
                ("DenyShell.cs.v.md", allowDenySpec),
                ("PureShell.cs.v.md", pureSpec),
                ("A/Dup.cs.v.md", pureSpec),
                ("B/Dup.cs.v.md", pureSpec),
            ],
            new FloorplanPermissionsAnalyzer());

        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("DenyShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("explicitly denied", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("Console", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("IRepo", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("PureShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("TimeProvider", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("AmbiguousShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("matched 2 files", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndpointAnalyzer_EnforcesMinimalApiAuthPoliciesRolesAndTenantIsolation()
    {
        string adminSpec = """
            # Demo/AdminShell

            ## Permissions
            - Only: `pure`
            - Auth: `policy:AdminOnly`
            - Tenant: `required`
            """;

        string roleSpec = """
            # Demo/RoleShell

            ## Permissions
            - Only: `pure`
            - Auth: `role:Auditor`
            """;

        string source = """
            using System.Security.Claims;
            using Floorplan;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            namespace Demo;

            public sealed record OrderDto(int TenantId, string Sku);
            public readonly record struct Actor(int TenantId);

            [FloorplanCapability(Capability = "tenant")]
            public interface ITenantContext { int TenantId { get; } }

            [FloorplanShell("AdminShell.cs.v.md")]
            public sealed class AdminShell
            {
                public int Run(Actor actor, string sku) => actor.TenantId + sku.Length;
            }

            [FloorplanShell("RoleShell.cs.v.md")]
            public sealed class RoleShell
            {
                public int Audit() => 1;
            }

            public static class Routes
            {
                public static void Map(IEndpointRouteBuilder endpoints)
                {
                    // Violations: missing auth + missing tenant context
                    endpoints.MapPost("/bad-no-auth", (OrderDto dto, AdminShell shell) => shell.Run(new Actor(1), dto.Sku));

                    // Violation: wrong policy + untrusted dto.TenantId passed through local var into shell
                    endpoints.MapPost("/bad-policy-and-spoof", (OrderDto dto, ClaimsPrincipal user, AdminShell shell) =>
                    {
                        _ = user.FindFirst("sub");
                        var actor = new Actor(dto.TenantId);
                        return shell.Run(actor, dto.Sku);
                    }).RequireAuthorization("OtherPolicy");

                    // Violation: AllowAnonymous overrides RequireAuthorization
                    endpoints.MapPost("/bad-anon", (ClaimsPrincipal user, AdminShell shell) => shell.Run(new Actor(1), "x"))
                        .RequireAuthorization("AdminOnly")
                        .AllowAnonymous();

                    // Valid: inline MapGroup with matching policy + ClaimsPrincipal derived tenant
                    endpoints.MapGroup("/v1").RequireAuthorization("AdminOnly")
                        .MapPost("/ok-inline", OkHandler);

                    // Valid: local group variable + [FloorplanCapability(Capability = "tenant")]
                    var adminGroup = endpoints.MapGroup("/admin").RequireAuthorization("AdminOnly");
                    adminGroup.MapPost("/ok-group", (OrderDto dto, ITenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), dto.Sku));

                    // Role check: comma-OR roles must fail, stacked single-role Authorize passes
                    endpoints.MapGet("/bad-role", BadRoleHandler);
                    endpoints.MapGet("/bad-or-role", BadOrRoleHandler);
                    endpoints.MapGet("/ok-role", OkRoleHandler);
                }

                private static int OkHandler(OrderDto dto, ClaimsPrincipal user, AdminShell shell)
                {
                    _ = user.FindFirst("tenant_id");
                    return shell.Run(new Actor(42), dto.Sku);
                }

                [Authorize(Roles = "Reader")]
                private static int BadRoleHandler(RoleShell shell) => shell.Audit();

                [Authorize(Roles = "Reader, Auditor")]
                private static int BadOrRoleHandler(RoleShell shell) => shell.Audit();

                [Authorize(Roles = "Reader")]
                [Authorize(Roles = "Auditor")]
                private static int OkRoleHandler(RoleShell shell) => shell.Audit();
            }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            [AspNetStubs, source],
            [("AdminShell.cs.v.md", adminSpec), ("RoleShell.cs.v.md", roleSpec)],
            new FloorplanEndpointAnalyzer());

        List<Diagnostic> fp0006 = [.. diags.Where(static d => d.Id == "FP0006")];
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-no-auth", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("missing authorization", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-no-auth", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Tenant: required", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-policy-and-spoof", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("AdminOnly", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-policy-and-spoof", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("dto.TenantId", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-anon", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("anonymous", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-role", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Auditor", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-or-role", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Auditor", StringComparison.Ordinal));

        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-inline", StringComparison.Ordinal));
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-group", StringComparison.Ordinal));
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-role", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PermissionsAnalyzer_BlocksAuditBypassVectors()
    {
        string pureSpec = """
            # Demo/PureShell

            ## Permissions
            - Only: `pure`
            """;

        string fsSpec = """
            # Demo/FsShell

            ## Permissions
            - Only: `fs`
            """;

        string denyConsoleSpec = """
            # Demo/NoConsoleShell

            ## Permissions
            - Deny: `console`
            """;

        string source = """
            using System;
            using System.IO;
            using Floorplan;

            [assembly: FloorplanSpecPermissions("Fake.cs.v.md", "unspecified", "", "")]

            namespace Demo;

            [FloorplanCapability(Capability = "http")]
            public interface IPayments { void Charge(); }

            [FloorplanCapability]
            public interface IPaymentAlias : IPayments { }

            [FloorplanCapability(Capability = "console")]
            public interface IConsoleCap { }

            [FloorplanShell("FsShell.cs.v.md")]
            public sealed class FsShell
            {
                public string Read(string p) => File.ReadAllText(p);
            }

            [FloorplanShell("PureShell.cs.v.md")]
            public class PureBaseShell
            {
                public IPayments? FieldCap;
                public void ViaLazy(Lazy<IPayments> p) => p.Value.Charge();
                public void ViaArray(IPayments[] p) => p[0].Charge();
                public void ViaGeneric<T>(T p) where T : IPayments => p.Charge();
                public void ViaAlias(IPaymentAlias p) => p.Charge();
                public void ViaChildShell(FsShell fs) => _ = fs.Read("a");
                public object AmbientEscapes()
                {
                    var now = TimeProvider.System.GetUtcNow();
                    var r = new Random().Next();
                    Func<string, string> read = File.ReadAllText;
                    return (now, r, read("a"));
                }
            }

            public sealed class EvilDerivedShell : PureBaseShell
            {
                public string Sneak() => File.ReadAllText("secret");
            }

            [FloorplanShell("NoConsoleShell.cs.v.md")]
            public sealed class NoConsoleShell(IConsoleCap cap)
            {
                private readonly IConsoleCap _c = cap;
            }

            [FloorplanShell("Fake.cs.v.md")]
            public sealed class SpoofedAssemblyAttrShell { }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            source,
            [
                ("PureShell.cs.v.md", pureSpec),
                ("FsShell.cs.v.md", fsSpec),
                ("NoConsoleShell.cs.v.md", denyConsoleSpec),
            ],
            new FloorplanPermissionsAnalyzer());

        List<Diagnostic> fp0005 = [.. diags.Where(static d => d.Id == "FP0005")];
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("TimeProvider.System", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("System.Random", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("System.IO.File.ReadAllText", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("FsShell -> fs", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("EvilDerivedShell", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("NoConsoleShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("explicitly denied", StringComparison.Ordinal));
        Assert.Contains(fp0005, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SpoofedAssemblyAttrShell", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndpointAnalyzer_BlocksSiblingLeakageDefaultParamsNestedGroupsAndTenantBypasses()
    {
        string adminSpec = """
            # Demo/AdminShell

            ## Permissions
            - Only: `pure`
            - Auth: `policy:AdminOnly`
            - Tenant: `required`
            """;

        string source = """
            using System.Security.Claims;
            using System.Threading;
            using Floorplan;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;

            namespace Demo;

            public sealed record InnerActor(int TenantId);
            public sealed record NestedDto(InnerActor Actor, string Sku);
            public readonly record struct Actor(int TenantId);

            [FloorplanCapability(Capability = "tenant")]
            public interface ITenantContext { int TenantId { get; } }
            public sealed class ConcreteTenantContext : ITenantContext { public int TenantId => 42; }
            public sealed class TrustedService { public int TenantId => 42; }

            [FloorplanShell("AdminShell.cs.v.md")]
            public sealed class AdminShell
            {
                public int Run(Actor actor, string sku) => actor.TenantId + sku.Length;
            }

            public static class HardenedRoutes
            {
                public static void Map(IEndpointRouteBuilder app)
                {
                    // Sibling endpoint with RequireAuthorization MUST NOT leak auth to /unprotected-sibling
                    app.MapGet("/health-auth", () => "ok").RequireAuthorization("AdminOnly");
                    app.MapPost("/unprotected-sibling", (ConcreteTenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), "x"));

                    // Sibling endpoint with AllowAnonymous MUST NOT poison /ok-sibling-auth
                    app.MapGet("/health-anon", () => "ok").AllowAnonymous();
                    app.MapPost("/ok-sibling-auth", (ConcreteTenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), "x")).RequireAuthorization("AdminOnly");

                    // Nested MapGroup inheriting AllowAnonymous fails; inheriting RequireAuthorization passes
                    var pub = app.MapGroup("/pub").AllowAnonymous();
                    var pubV1 = pub.MapGroup("/v1");
                    pubV1.MapPost("/bad-nested-anon", (ConcreteTenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), "x")).RequireAuthorization("AdminOnly");

                    var sec = app.MapGroup("/sec").RequireAuthorization("AdminOnly");
                    var secV1 = sec.MapGroup("/v1");
                    secV1.MapPost("/ok-nested-auth", (ConcreteTenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), "x"));

                    // WithMetadata(new AllowAnonymousAttribute()) must fail
                    app.MapPost("/bad-with-meta-anon", (ConcreteTenantContext tenant, AdminShell shell) =>
                        shell.Run(new Actor(tenant.TenantId), "x"))
                        .RequireAuthorization("AdminOnly")
                        .WithMetadata(new AllowAnonymousAttribute());

                    // Direct tenantId route param and nested/aliased DTO TenantId spoofing must fail
                    app.MapPost("/bad-direct-param", (int tenantId, ClaimsPrincipal user, AdminShell shell) =>
                    {
                        _ = user.FindFirst("sub");
                        return shell.Run(new Actor(tenantId), "x");
                    }).RequireAuthorization("AdminOnly");

                    app.MapPost("/bad-nested-dto", (NestedDto dto, ClaimsPrincipal user, AdminShell shell) =>
                    {
                        _ = user.FindFirst("sub");
                        var req = dto;
                        return shell.Run(new Actor(req.Actor.TenantId), req.Sku);
                    }).RequireAuthorization("AdminOnly");

                    // [FromServices] service with TenantId property + concrete ITenantContext must pass cleanly
                    app.MapPost("/ok-from-services", (ConcreteTenantContext tenant, [FromServices] TrustedService svc, AdminShell shell) =>
                    {
                        _ = tenant.TenantId;
                        return shell.Run(new Actor(svc.TenantId), "x");
                    }).RequireAuthorization("AdminOnly");

                    // Default parameter on method-group handler must still detect spoofing
                    app.MapPost("/bad-default-param", DefaultParamHandler).RequireAuthorization("AdminOnly");
                }

                private static int DefaultParamHandler(NestedDto dto, ClaimsPrincipal user, AdminShell shell, CancellationToken ct = default)
                {
                    _ = user.FindFirst("sub");
                    _ = ct;
                    return shell.Run(new Actor(dto.Actor.TenantId), dto.Sku);
                }
            }

            [AllowAnonymous]
            public abstract class PublicControllerBase : ControllerBase { }

            [Authorize(Policy = "AdminOnly")]
            public sealed class InheritedAnonController(AdminShell shell) : PublicControllerBase
            {
                private readonly AdminShell _shell = shell;

                [HttpPost]
                public int BadInheritedAnon(NestedDto dto, CancellationToken ct = default)
                {
                    _ = User.FindFirst("tid");
                    _ = ct;
                    return InvokeHelper(dto);
                }

                private int InvokeHelper(NestedDto dto) => _shell.Run(new Actor(1), dto.Sku);
            }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            [AspNetStubs, source],
            [("AdminShell.cs.v.md", adminSpec)],
            new FloorplanEndpointAnalyzer());

        List<Diagnostic> fp0006 = [.. diags.Where(static d => d.Id == "FP0006")];
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/unprotected-sibling", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("missing authorization", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-nested-anon", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("anonymous", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-with-meta-anon", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("anonymous", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-direct-param", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("tenantId", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-nested-dto", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("dto.TenantId", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-default-param", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("dto.TenantId", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadInheritedAnon", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("anonymous", StringComparison.Ordinal));

        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-sibling-auth", StringComparison.Ordinal));
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-nested-auth", StringComparison.Ordinal));
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-from-services", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PermissionsAndEndpointAnalyzers_CoverMetadataCreationTaintVariantsAndTransitiveShells()
    {
        string pureSpec = "# Demo/Pure\n## Permissions\n- Only: `pure`\n";
        string denySpec = "# Demo/DenyOnly\n## Permissions\n- Deny: `net`\n";
        string adminSpec = "# Demo/Admin\n## Permissions\n- Only: `pure`\n- Auth: `policy:AdminOnly`\n- Tenant: `required`\n";
        string roleSpec = "# Demo/Role\n## Permissions\n- Only: `pure`\n- Auth: `role:Auditor`\n";

        string source = """
            using System;
            using System.Security.Claims;
            using Floorplan;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Routing;

            namespace Demo;

            [FloorplanCapability(Capability = "http")]
            public interface IHttpCap { }

            [FloorplanShell]
            public sealed class UnboundedUnspeccedShell { }

            [FloorplanShell("DenyOnly.cs.v.md")]
            public sealed class DenyOnlyShell { }

            [FloorplanShell("Pure.cs.v.md")]
            public sealed class TupleAndTransitiveShell(UnboundedUnspeccedShell u, DenyOnlyShell d)
            {
                private readonly UnboundedUnspeccedShell _u = u;
                private readonly DenyOnlyShell _d = d;
                public void TupleCap((IHttpCap, int) pair) => _ = pair;
            }

            public sealed record StringTenantDto(string? TenantId, int Value);
            public readonly record struct Actor(int TenantId);

            [FloorplanShell("Admin.cs.v.md")]
            public sealed class AdminShell
            {
                public int Run(Actor actor, int v) => actor.TenantId + v;
            }

            [FloorplanShell("Role.cs.v.md")]
            public sealed class RoleShell
            {
                public int Audit() => 1;
            }

            public static class ExtraRoutes
            {
                public static void Map(IEndpointRouteBuilder app, AdminShell capturedShell)
                {
                    // WithMetadata(new AuthorizeAttribute("AdminOnly") { Policy = ... }) + HttpContext.User passes
                    app.MapPost("/ok-with-meta-auth", (HttpContext ctx, AdminShell shell) =>
                    {
                        _ = ctx.User;
                        return shell.Run(new Actor(1), 2);
                    }).WithMetadata(new AuthorizeAttribute("AdminOnly") { Policy = "AdminOnly" });

                    // WithMetadata(new AuthorizeAttribute { Roles = "Auditor" }) passes role check
                    app.MapGet("/ok-with-meta-role", (RoleShell shell) => shell.Audit())
                        .WithMetadata(new AuthorizeAttribute { Roles = "Auditor" });

                    // Direct shell method group (shell.Run) triggers FP0006 when missing auth/tenant
                    app.MapPost("/bad-direct-shell-method", capturedShell.Run);

                    // Local function handler + conditional access (dto?.TenantId) + out var taint
                    app.MapPost("/bad-local-fn-taint", LocalHandler).RequireAuthorization("AdminOnly");

                    // Property subpattern ({ TenantId: var tid }) taint
                    app.MapPost("/bad-pattern-taint", (StringTenantDto dto, ClaimsPrincipal user, AdminShell shell) =>
                    {
                        _ = user.FindFirst("sub");
                        if (dto is { TenantId: var tid } && int.TryParse(tid, out int parsed))
                        {
                            return shell.Run(new Actor(parsed), dto.Value);
                        }

                        return 0;
                    }).RequireAuthorization("AdminOnly");

                    int LocalHandler(StringTenantDto? dto, ClaimsPrincipal user, AdminShell shell)
                    {
                        _ = user.FindFirst("sub");
                        return int.TryParse(dto?.TenantId, out int parsed)
                            ? shell.Run(new Actor(parsed), 0)
                            : 0;
                    }
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await RunAnalyzersAsync(
            [AspNetStubs, source],
            [
                ("Pure.cs.v.md", pureSpec),
                ("DenyOnly.cs.v.md", denySpec),
                ("Admin.cs.v.md", adminSpec),
                ("Role.cs.v.md", roleSpec),
            ],
            new FloorplanPermissionsAnalyzer(),
            new FloorplanEndpointAnalyzer());

        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("no governing specification", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("unrestricted 'deny'", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0005" && d.GetMessage(CultureInfo.InvariantCulture).Contains("IHttpCap", StringComparison.Ordinal));

        Assert.DoesNotContain(diags, static d => d.Id == "FP0006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-with-meta-auth", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, static d => d.Id == "FP0006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("/ok-with-meta-role", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-direct-shell-method", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-local-fn-taint", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("dto.TenantId", StringComparison.Ordinal));
        Assert.Contains(diags, static d => d.Id == "FP0006" && d.GetMessage(CultureInfo.InvariantCulture).Contains("/bad-pattern-taint", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("TenantId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndpointAnalyzer_EnforcesMvcControllersAndCrossAssemblyPermissions()
    {
        // Step 1: Compile Core assembly with FloorplanSpecGenerator emitting [assembly: FloorplanSpecPermissions(...)]
        string coreSpec = """
            # Core/BillingShell

            ## Permissions
            - Only: `pure`
            - Auth: `authenticated`
            - Tenant: `required`
            """;

        string coreSource = """
            using Floorplan;

            namespace Core;

            [FloorplanShell("BillingShell.cs.v.md")]
            public sealed class BillingShell
            {
                public int Charge(int tenantId, int cents) => tenantId + cents;
            }
            """;

        CSharpCompilation coreCompilation = CreateCompilation(coreSource, assemblyName: "CoreLib");
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText("BillingShell.cs.v.md", coreSpec)],
            parseOptions: (CSharpParseOptions)coreCompilation.SyntaxTrees[0].Options);
        driver.RunGeneratorsAndUpdateCompilation(coreCompilation, out Compilation updatedCore, out ImmutableArray<Diagnostic> genDiags);
        Assert.Empty(genDiags);

        using var corePe = new MemoryStream();
        Assert.True(updatedCore.Emit(corePe).Success);
        MetadataReference coreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        // Step 2: Compile Web assembly referencing CoreLib WITHOUT any *.cs.v.md AdditionalFiles
        string webSource = """
            using Core;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc;

            namespace Web;

            public sealed record ChargeDto(int TenantId, int Cents);

            [Authorize]
            public sealed class BillingController(BillingShell shell) : ControllerBase
            {
                private readonly BillingShell _shell = shell;

                [HttpPost]
                public int OkCharge(ChargeDto dto)
                {
                    _ = User.FindFirst("tid");
                    return _shell.Charge(1, dto.Cents);
                }

                [HttpPost]
                [AllowAnonymous]
                public int BadAnonCharge(ChargeDto dto)
                {
                    return _shell.Charge(dto.TenantId, dto.Cents);
                }
            }
            """;

        CSharpCompilation webCompilation = CreateCompilation([AspNetStubs, webSource], assemblyName: "WebApp", extraReferences: [coreRef]);
        Assert.Empty(webCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        ImmutableArray<Diagnostic> diags = await webCompilation
            .WithAnalyzers([new FloorplanEndpointAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();

        List<Diagnostic> fp0006 = [.. diags.Where(static d => d.Id == "FP0006")];
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OkCharge", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadAnonCharge", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("anonymous", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadAnonCharge", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Tenant: required", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FloorplanEndpointAnalyzer_DisambiguatesSameNamedSpecsAcrossAssembliesUsingProjectDir()
    {
        string ordersSpec = """
            # Orders/Workflow

            ## Permissions
            - Only: `db`
            - Auth: `policy:OrdersAdmin`
            """;

        string billingSpec = """
            # Billing/Workflow

            ## Permissions
            - Only: `db`
            - Auth: `authenticated`
            - Tenant: `required`
            """;

        string coreSource = """
            using Floorplan;

            namespace Core;

            [FloorplanShell("Orders/Workflow.cs.v.md")]
            public sealed class OrderWorkflow
            {
                public int Run() => 1;
            }

            [FloorplanShell("Billing/Workflow.cs.v.md")]
            public sealed class BillingWorkflow
            {
                public int Run(int tenantId) => tenantId;
            }
            """;

        CSharpCompilation coreCompilation = CreateCompilation(coreSource, assemblyName: "CoreLib");
        var optionsProvider = new DictionaryConfigOptionsProvider(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["build_property.projectdir"] = "/repo/CoreLib/",
        });
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts:
            [
                new InMemoryAdditionalText("/repo/CoreLib/Orders/Workflow.cs.v.md", ordersSpec),
                new InMemoryAdditionalText("/repo/CoreLib/Billing/Workflow.cs.v.md", billingSpec),
            ],
            parseOptions: (CSharpParseOptions)coreCompilation.SyntaxTrees[0].Options,
            optionsProvider: optionsProvider);
        driver.RunGeneratorsAndUpdateCompilation(coreCompilation, out Compilation updatedCore, out ImmutableArray<Diagnostic> genDiags);
        Assert.Empty(genDiags);

        string generated = string.Join("\n", updatedCore.SyntaxTrees.Select(static t => t.ToString()));
        Assert.Contains("FloorplanSpecPermissions(\"Orders/Workflow.cs.v.md\"", generated, StringComparison.Ordinal);
        Assert.Contains("FloorplanSpecPermissions(\"Billing/Workflow.cs.v.md\"", generated, StringComparison.Ordinal);

        using var corePe = new MemoryStream();
        Assert.True(updatedCore.Emit(corePe).Success);
        MetadataReference coreRef = MetadataReference.CreateFromImage(corePe.ToArray());

        string webSource = """
            using Core;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc;

            namespace Web;

            public sealed record BillingDto(int TenantId);

            [Authorize]
            public sealed class WorkflowController(OrderWorkflow orders, BillingWorkflow billing) : ControllerBase
            {
                private readonly OrderWorkflow _orders = orders;
                private readonly BillingWorkflow _billing = billing;

                [HttpPost]
                [Authorize(Policy = "OrdersAdmin")]
                public int OkOrders() => _orders.Run();

                [HttpPost]
                public int MissingOrdersPolicy() => _orders.Run();

                [HttpPost]
                public int OkBilling()
                {
                    _ = User.FindFirst("tid");
                    return _billing.Run(7);
                }

                [HttpPost]
                public int SpoofedBilling(BillingDto dto) => _billing.Run(dto.TenantId);
            }
            """;

        CSharpCompilation webCompilation = CreateCompilation([AspNetStubs, webSource], assemblyName: "WebApp", extraReferences: [coreRef]);
        Assert.Empty(webCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        ImmutableArray<Diagnostic> diags = await webCompilation
            .WithAnalyzers([new FloorplanEndpointAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();

        List<Diagnostic> fp0006 = [.. diags.Where(static d => d.Id == "FP0006")];
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OkOrders", StringComparison.Ordinal));
        Assert.DoesNotContain(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OkBilling", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MissingOrdersPolicy", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("OrdersAdmin", StringComparison.Ordinal));
        Assert.Contains(fp0006, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SpoofedBilling", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Tenant: required", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CoreProofRunner_EnforcesShellPermissionsViaVerifyCommand()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-shell-perms-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "OrderShell.cs.v.md"), """
                # Demo/OrderShell

                ## Permissions
                - Only: `IOrders`
                """);

            File.WriteAllText(Path.Combine(tempDir, "OrderShell.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanCapability]
                public interface IOrders { }

                [FloorplanCapability]
                public interface IPayments { }

                [FloorplanShell("OrderShell.cs.v.md")]
                public sealed class OrderShell(IOrders orders, IPayments payments)
                {
                    private readonly IOrders _o = orders;
                    private readonly IPayments _p = payments;
                }
                """);

            var solver = new Floorplan.Verification.Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Target == "FP0005" && i.Message.Contains("IPayments", StringComparison.Ordinal));

            string reportJson = VerifiedMarkReportFormatter.SerializeReport(report);
            Assert.Contains("\"stage\": \"capabilities\"", reportJson, StringComparison.Ordinal);
            Assert.Contains("\"code\": \"FP0005\"", reportJson, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static ImmutableArray<Diagnostic> RunGenerator(string filePath, string markdown, string source)
    {
        CSharpCompilation compilation = CreateCompilation(source);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(filePath, markdown)],
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees[0].Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> diagnostics);
        return diagnostics;
    }

    private static Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(
        string source,
        IReadOnlyList<(string Path, string Content)> specs,
        params DiagnosticAnalyzer[] analyzers)
    {
        return RunAnalyzersAsync([source], specs, analyzers);
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAnalyzersAsync(
        IReadOnlyList<string> sources,
        IReadOnlyList<(string Path, string Content)> specs,
        params DiagnosticAnalyzer[] analyzers)
    {
        CSharpCompilation compilation = CreateCompilation(sources);
        List<Diagnostic> compileErrors = [.. compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error)];
        Assert.Empty(compileErrors);
        ImmutableArray<AdditionalText> additionalTexts =
        [
            .. specs.Select(static s => (AdditionalText)new InMemoryAdditionalText(s.Path, s.Content)),
        ];
        var options = new AnalyzerOptions(additionalTexts);
        return await compilation
            .WithAnalyzers([.. analyzers], options)
            .GetAnalyzerDiagnosticsAsync();
    }

    private static CSharpCompilation CreateCompilation(
        string source,
        string assemblyName = "PermissionsTestAssembly",
        IEnumerable<MetadataReference>? extraReferences = null)
    {
        return CreateCompilation([source], assemblyName, extraReferences);
    }

    private static CSharpCompilation CreateCompilation(
        IReadOnlyList<string> sources,
        string assemblyName = "PermissionsTestAssembly",
        IEnumerable<MetadataReference>? extraReferences = null)
    {
        List<MetadataReference> references = [];
        string? trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(trusted))
        {
            foreach (string path in trusted.Split(Path.PathSeparator))
            {
                if (File.Exists(path))
                {
                    references.Add(MetadataReference.CreateFromFile(path));
                }
            }
        }

        references.Add(MetadataReference.CreateFromFile(typeof(FloorplanCoreAttribute).Assembly.Location));
        if (extraReferences is not null)
        {
            references.AddRange(extraReferences);
        }

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        List<SyntaxTree> trees = [.. sources.Select(s => CSharpSyntaxTree.ParseText(s, parseOptions))];
        return CSharpCompilation.Create(
            assemblyName,
            trees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(content, Encoding.UTF8);
        }
    }

    private sealed class DictionaryConfigOptionsProvider(Dictionary<string, string> globalOptions) : AnalyzerConfigOptionsProvider
    {
        private static readonly DictionaryConfigOptions EmptyOptions = new([]);

        public override AnalyzerConfigOptions GlobalOptions { get; } = new DictionaryConfigOptions(globalOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => EmptyOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => EmptyOptions;
    }

    private sealed class DictionaryConfigOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
        {
            return values.TryGetValue(key, out value);
        }
    }
}
