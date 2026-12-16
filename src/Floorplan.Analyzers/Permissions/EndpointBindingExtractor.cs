using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Compact captured ASP.NET Core Minimal API endpoint registration (retaining zero <see cref="IOperation"/> trees).
/// </summary>
internal sealed class MinimalApiEndpointSite
{
    public MinimalApiEndpointSite(
        Location location,
        string endpointLabel,
        IMethodSymbol? handlerMethod,
        MethodEndpointSummary? inlineSummary,
        EndpointAuthMetadata authMetadata)
    {
        Location = location;
        EndpointLabel = endpointLabel;
        HandlerMethod = handlerMethod;
        InlineSummary = inlineSummary;
        AuthMetadata = authMetadata;
    }

    public Location Location { get; }

    public string EndpointLabel { get; }

    public IMethodSymbol? HandlerMethod { get; }

    public MethodEndpointSummary? InlineSummary { get; }

    public EndpointAuthMetadata AuthMetadata { get; }
}

/// <summary>
/// Extracts ASP.NET Core Minimal API endpoint registrations, MVC controller actions, and bound
/// <c>[FloorplanShell]</c> symbols purely from Roslyn <see cref="IOperation"/> trees.
/// </summary>
internal static class EndpointBindingExtractor
{
    private const string EndpointRouteBuilderExtensionsName = "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions";
    private const string EndpointRouteBuilderInterfaceName = "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder";
    private const string ControllerBaseName = "Microsoft.AspNetCore.Mvc.ControllerBase";
    private const string ApiControllerAttributeName = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
    private const string ControllerAttributeName = "Microsoft.AspNetCore.Mvc.ControllerAttribute";
    private const string NonActionAttributeName = "Microsoft.AspNetCore.Mvc.NonActionAttribute";

    private static readonly ImmutableHashSet<string> MinimalApiMapMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Map",
        "MapGet",
        "MapPost",
        "MapPut",
        "MapDelete",
        "MapPatch",
        "MapMethods",
        "MapFallback");

    private static readonly ImmutableHashSet<string> MvcActionAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Microsoft.AspNetCore.Mvc.HttpGetAttribute",
        "Microsoft.AspNetCore.Mvc.HttpPostAttribute",
        "Microsoft.AspNetCore.Mvc.HttpPutAttribute",
        "Microsoft.AspNetCore.Mvc.HttpDeleteAttribute",
        "Microsoft.AspNetCore.Mvc.HttpPatchAttribute",
        "Microsoft.AspNetCore.Mvc.HttpHeadAttribute",
        "Microsoft.AspNetCore.Mvc.HttpOptionsAttribute",
        "Microsoft.AspNetCore.Mvc.AcceptVerbsAttribute",
        "Microsoft.AspNetCore.Mvc.RouteAttribute");

    public static IOperation? FindBodyBlock(ImmutableArray<IOperation> operationBlocks)
    {
        for (int i = 0; i < operationBlocks.Length; i++)
        {
            if (operationBlocks[i] is IMethodBodyOperation or IBlockOperation)
            {
                return operationBlocks[i];
            }
        }

        return null;
    }

    public static MinimalApiEndpointSite? TryExtractMinimalApiSite(IInvocationOperation invocation)
    {
        if (!IsMinimalApiMapCall(invocation)
            || !TryExtractHandler(invocation, out IMethodSymbol? handlerMethod, out IAnonymousFunctionOperation? lambda))
        {
            return null;
        }

        EndpointAuthMetadata authMeta = EndpointAuthInspector.CollectForMinimalApi(invocation, handlerMethod, lambda);
        string label = ExtractRouteLabel(invocation, handlerMethod);
        MethodEndpointSummary? inlineSummary = lambda is not null
            ? EndpointTenantInspector.SummarizeMethod(handlerMethod, lambda.Body)
            : null;
        return new MinimalApiEndpointSite(
            invocation.Syntax.GetLocation(),
            label,
            handlerMethod?.OriginalDefinition,
            inlineSummary,
            authMeta);
    }

    public static bool IsMvcAction(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsStatic)
        {
            return false;
        }

        foreach (AttributeData attr in method.GetAttributes())
        {
            string? fullName = attr.AttributeClass?.ToDisplayString();
            if (string.Equals(fullName, NonActionAttributeName, StringComparison.Ordinal))
            {
                return false;
            }

            if (fullName is not null && MvcActionAttributes.Contains(fullName))
            {
                return true;
            }
        }

        return method.DeclaredAccessibility == Accessibility.Public
            && method.ContainingType is INamedTypeSymbol owner
            && IsMvcControllerType(owner);
    }

    public static List<INamedTypeSymbol> CollectBoundShells(IMethodSymbol? handlerMethod, IOperation? body)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var result = new List<INamedTypeSymbol>();

        if (handlerMethod is not null)
        {
            if (handlerMethod.ContainingType is INamedTypeSymbol owner
                && SpecPermissionIndex.FindAttributedShellType(owner) is not null
                && seen.Add(owner))
            {
                result.Add(owner);
            }

            foreach (IParameterSymbol param in handlerMethod.Parameters)
            {
                if (param.Type is INamedTypeSymbol named
                    && SpecPermissionIndex.FindAttributedShellType(named) is not null
                    && seen.Add(named))
                {
                    result.Add(named);
                }
            }
        }

        if (body is not null)
        {
            foreach (IOperation op in body.Descendants())
            {
                if (op is IInvocationOperation call
                    && call.TargetMethod.ContainingType is INamedTypeSymbol targetType
                    && SpecPermissionIndex.FindAttributedShellType(targetType) is not null
                    && seen.Add(targetType))
                {
                    result.Add(targetType);
                }
            }
        }

        return result;
    }

    private static bool IsMvcControllerType(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (string.Equals(cur.ToDisplayString(), ControllerBaseName, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (AttributeData attr in cur.GetAttributes())
            {
                string? name = attr.AttributeClass?.ToDisplayString();
                if (string.Equals(name, ApiControllerAttributeName, StringComparison.Ordinal)
                    || string.Equals(name, ControllerAttributeName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsMinimalApiMapCall(IInvocationOperation invocation)
    {
        if (!MinimalApiMapMethods.Contains(invocation.TargetMethod.Name))
        {
            return false;
        }

        string? containingType = invocation.TargetMethod.ContainingType?.ToDisplayString();
        if (string.Equals(containingType, EndpointRouteBuilderExtensionsName, StringComparison.Ordinal))
        {
            return true;
        }

        ITypeSymbol? receiverType = invocation.Instance?.Type
            ?? (invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value.Type : null);
        return ImplementsRouteBuilder(receiverType);
    }

    private static bool ImplementsRouteBuilder(ITypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        if (string.Equals(type.ToDisplayString(), EndpointRouteBuilderInterfaceName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (string.Equals(iface.ToDisplayString(), EndpointRouteBuilderInterfaceName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractHandler(
        IInvocationOperation invocation,
        out IMethodSymbol? handlerMethod,
        out IAnonymousFunctionOperation? lambda)
    {
        handlerMethod = null;
        lambda = null;

        for (int i = invocation.Arguments.Length - 1; i >= 0; i--)
        {
            IOperation val = invocation.Arguments[i].Value;
            while (val is IConversionOperation or IDelegateCreationOperation)
            {
                val = val is IConversionOperation conv ? conv.Operand : ((IDelegateCreationOperation)val).Target;
            }

            if (val is IMethodReferenceOperation methodRef)
            {
                handlerMethod = methodRef.Method;
                return true;
            }

            if (val is IAnonymousFunctionOperation anon)
            {
                lambda = anon;
                handlerMethod = anon.Symbol;
                return true;
            }
        }

        return false;
    }

    private static string ExtractRouteLabel(IInvocationOperation invocation, IMethodSymbol? handlerMethod)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Value.ConstantValue is { HasValue: true, Value: string route } && route.Length > 0)
            {
                return $"{invocation.TargetMethod.Name}({route})";
            }
        }

        return handlerMethod is not null ? handlerMethod.Name : invocation.TargetMethod.Name;
    }
}
