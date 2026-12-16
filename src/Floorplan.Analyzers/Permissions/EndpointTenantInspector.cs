using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Compact, immutable per-method endpoint analysis summary (retaining zero <see cref="IOperation"/> references).
/// </summary>
internal sealed class MethodEndpointSummary
{
    public MethodEndpointSummary(
        ImmutableArray<INamedTypeSymbol> directShells,
        ImmutableArray<IMethodSymbol> calledMethods,
        bool hasTrustedTenantSource,
        string? spoofedTenantAccess)
    {
        DirectShells = directShells;
        CalledMethods = calledMethods;
        HasTrustedTenantSource = hasTrustedTenantSource;
        SpoofedTenantAccess = spoofedTenantAccess;
    }

    public ImmutableArray<INamedTypeSymbol> DirectShells { get; }

    public ImmutableArray<IMethodSymbol> CalledMethods { get; }

    public bool HasTrustedTenantSource { get; }

    public string? SpoofedTenantAccess { get; }
}

/// <summary>
/// Summarizes ASP.NET Core Minimal API handlers and MVC controller actions for <c>- Tenant: required</c>
/// enforcement without retaining <see cref="IOperation"/> trees across compilation end.
/// </summary>
internal static class EndpointTenantInspector
{
    private const string ClaimsPrincipalName = "System.Security.Claims.ClaimsPrincipal";
    private const string HttpContextName = "Microsoft.AspNetCore.Http.HttpContext";

    public static MethodEndpointSummary SummarizeMethod(IMethodSymbol? method, IOperation? body)
    {
        var shells = EndpointBindingExtractor.CollectBoundShells(method, body);
        var calledMethods = CollectCalledMethods(body);
        bool hasTrusted = HasTrustedTenantSource(method, body);
        string? spoofed = body is not null && EndpointTenantTaintAnalyzer.TryFindUntrustedTenantSpoofing(body, out string? access)
            ? access
            : null;
        return new MethodEndpointSummary(
            shells.ToImmutableArray(),
            calledMethods.ToImmutableArray(),
            hasTrusted,
            spoofed);
    }

    public static bool TryValidateTenant(
        SpecPermissionPolicy policy,
        bool hasTrustedTenantSource,
        string? spoofedTenantAccess,
        out string? violationMessage)
    {
        violationMessage = null;
        if (!string.Equals(policy.TenantRequirement, "required", StringComparison.Ordinal))
        {
            return true;
        }

        if (!hasTrustedTenantSource)
        {
            violationMessage = "endpoint requires '- Tenant: required' context; derive tenant identity from ClaimsPrincipal, HttpContext.User, or a [FloorplanCapability(Capability = \"tenant\")] provider";
            return false;
        }

        if (spoofedTenantAccess is not null)
        {
            violationMessage = $"endpoint passes untrusted request input '{spoofedTenantAccess}' into [FloorplanShell]; derive tenant identity from ClaimsPrincipal, HttpContext.User, or a [FloorplanCapability(Capability = \"tenant\")] provider";
            return false;
        }

        return true;
    }

    public static bool IsTrustedTenantType(ITypeSymbol type)
    {
        return string.Equals(type.ToDisplayString(), HttpContextName, StringComparison.Ordinal)
            || IsNonHttpContextTrustedType(type);
    }

    private static List<IMethodSymbol> CollectCalledMethods(IOperation? body)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var result = new List<IMethodSymbol>();
        if (body is null)
        {
            return result;
        }

        foreach (IOperation op in body.Descendants())
        {
            if (op is IInvocationOperation call)
            {
                IMethodSymbol orig = call.TargetMethod.OriginalDefinition;
                if (seen.Add(orig))
                {
                    result.Add(orig);
                }
            }
        }

        return result;
    }

    private static bool HasTrustedTenantSource(IMethodSymbol? handlerMethod, IOperation? body)
    {
        if (body is not null)
        {
            foreach (IOperation op in body.Descendants())
            {
                if (IsTrustedBodyAccess(op))
                {
                    return true;
                }
            }

            return false;
        }

        if (handlerMethod is not null)
        {
            foreach (IParameterSymbol param in handlerMethod.Parameters)
            {
                if (IsTrustedTenantType(param.Type))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsTrustedBodyAccess(IOperation op)
    {
        if (op is IParameterReferenceOperation paramRef && IsNonHttpContextTrustedType(paramRef.Parameter.Type))
        {
            return true;
        }

        if (op is IFieldReferenceOperation fieldRef && IsNonHttpContextTrustedType(fieldRef.Field.Type))
        {
            return true;
        }

        if (op is IPropertyReferenceOperation propRef)
        {
            if (IsNonHttpContextTrustedType(propRef.Property.Type))
            {
                return true;
            }

            if (propRef.Instance?.Type is ITypeSymbol instType
                && string.Equals(instType.ToDisplayString(), HttpContextName, StringComparison.Ordinal)
                && propRef.Property.Name is "User" or "Items" or "RequestServices")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNonHttpContextTrustedType(ITypeSymbol type)
    {
        if (string.Equals(type.ToDisplayString(), ClaimsPrincipalName, StringComparison.Ordinal))
        {
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            if (IsTenantCapabilityInterface(named))
            {
                return true;
            }

            foreach (INamedTypeSymbol iface in named.AllInterfaces)
            {
                if (IsTenantCapabilityInterface(iface))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsTenantCapabilityInterface(INamedTypeSymbol type)
    {
        if (!SpecPermissionIndex.HasAttribute(type, SpecPermissionIndex.CapabilityAttributeName))
        {
            return false;
        }

        string? category = SpecPermissionIndex.GetCapabilityCategory(type);
        return category is not null
            && string.Equals(SpecPermissionIndex.CanonicalizeToken(category), "tenant", StringComparison.Ordinal);
    }
}
