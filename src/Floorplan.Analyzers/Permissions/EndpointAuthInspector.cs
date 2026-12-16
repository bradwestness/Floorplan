using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Collected ASP.NET Core authorization metadata for a Minimal API route or MVC action.
/// </summary>
internal sealed class EndpointAuthMetadata
{
    public bool HasAuthorize { get; set; }

    public bool AllowAnonymous { get; set; }

    public HashSet<string> Policies { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Roles { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Inspects ASP.NET Core Minimal API fluent chains, nested <c>MapGroup</c> builders,
/// and MVC <c>[Authorize]</c>/<c>[AllowAnonymous]</c> rules purely via Roslyn metadata names.
/// </summary>
internal static class EndpointAuthInspector
{
    private const string EndpointConventionBuilderName = "Microsoft.AspNetCore.Builder.IEndpointConventionBuilder";

    public static EndpointAuthMetadata CollectForMinimalApi(
        IInvocationOperation mapInvocation,
        IMethodSymbol? handlerMethod,
        IAnonymousFunctionOperation? lambda)
    {
        var meta = new EndpointAuthMetadata();

        InspectFluentChainAbove(mapInvocation, meta);

        IOperation? receiver = GetReceiver(mapInvocation);
        if (receiver is not null)
        {
            var visitedLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
            InspectRouteBuilderReceiver(receiver, mapInvocation, meta, visitedLocals);
        }

        if (handlerMethod is not null)
        {
            EndpointAuthAttributeCollector.CollectTypeAttributes(handlerMethod.ContainingType, meta);
            EndpointAuthAttributeCollector.CollectMethodAttributes(handlerMethod, meta);
        }

        if (lambda is not null && lambda.Symbol is IMethodSymbol lambdaSymbol)
        {
            EndpointAuthAttributeCollector.CollectMethodAttributes(lambdaSymbol, meta);
        }

        return meta;
    }

    public static EndpointAuthMetadata CollectForMvcAction(IMethodSymbol actionMethod)
    {
        var meta = new EndpointAuthMetadata();
        EndpointAuthAttributeCollector.CollectTypeAttributes(actionMethod.ContainingType, meta);
        EndpointAuthAttributeCollector.CollectMethodAttributes(actionMethod, meta);
        return meta;
    }

    public static bool TryValidateAuth(
        SpecPermissionPolicy policy,
        EndpointAuthMetadata auth,
        out string? violationMessage)
    {
        violationMessage = null;
        string? requirement = policy.AuthRequirement;
        if (requirement is null
            || string.Equals(requirement, "none", StringComparison.Ordinal)
            || string.Equals(requirement, "anonymous", StringComparison.Ordinal))
        {
            return true;
        }

        bool requiresPolicy = requirement.StartsWith("policy:", StringComparison.Ordinal);
        bool requiresRole = requirement.StartsWith("role:", StringComparison.Ordinal);
        bool requiresSpecific = requiresPolicy || requiresRole;
        string expectedConstraint = requiresPolicy
            ? requirement.Substring(7)
            : requiresRole
                ? requirement.Substring(5)
                : string.Empty;

        bool constraintMatched = (requiresPolicy && auth.Policies.Contains(expectedConstraint))
            || (requiresRole && auth.Roles.Contains(expectedConstraint));

        bool satisfied = !auth.AllowAnonymous
            && auth.HasAuthorize
            && (!requiresSpecific || constraintMatched);

        if (satisfied)
        {
            return true;
        }

        if (auth.AllowAnonymous)
        {
            violationMessage = $"endpoint allows anonymous access but '{policy.SpecFileName}' requires '- Auth: {requirement}'";
            return false;
        }

        if (!auth.HasAuthorize)
        {
            violationMessage = $"endpoint is missing authorization (.RequireAuthorization() or [Authorize]) required by '- Auth: {requirement}'";
            return false;
        }

        violationMessage = requiresPolicy
            ? $"endpoint authorization does not enforce required policy '{expectedConstraint}' from '- Auth: {requirement}'"
            : $"endpoint authorization does not enforce required role '{expectedConstraint}' from '- Auth: {requirement}'";
        return false;
    }

    private static void InspectFluentChainAbove(IOperation current, EndpointAuthMetadata meta)
    {
        IOperation child = current;
        while (child.Parent is not null)
        {
            IOperation parent = child.Parent;
            if (parent is IConversionOperation)
            {
                child = parent;
                continue;
            }

            if (parent is IArgumentOperation arg && arg.Parent is IInvocationOperation extCall)
            {
                if (!IsReceiverArgument(extCall, arg))
                {
                    break;
                }

                if (!ApplyEndpointConventionCall(extCall, meta) && !ReturnsConventionBuilder(extCall.TargetMethod))
                {
                    break;
                }

                child = extCall;
                continue;
            }

            if (parent is IInvocationOperation instanceCall && ReferenceEquals(instanceCall.Instance, child))
            {
                if (!ApplyEndpointConventionCall(instanceCall, meta) && !ReturnsConventionBuilder(instanceCall.TargetMethod))
                {
                    break;
                }

                child = instanceCall;
                continue;
            }

            break;
        }
    }

    private static bool IsReceiverArgument(IInvocationOperation invocation, IArgumentOperation argument)
    {
        return invocation.TargetMethod.IsExtensionMethod
            && invocation.Arguments.Length > 0
            && ReferenceEquals(invocation.Arguments[0], argument);
    }

    private static IOperation? GetReceiver(IInvocationOperation invocation)
    {
        if (invocation.Instance is not null)
        {
            return UnwrapConversion(invocation.Instance);
        }

        if (invocation.TargetMethod.IsExtensionMethod && invocation.Arguments.Length > 0)
        {
            return UnwrapConversion(invocation.Arguments[0].Value);
        }

        return null;
    }

    private static void InspectRouteBuilderReceiver(
        IOperation receiver,
        IOperation anchor,
        EndpointAuthMetadata meta,
        HashSet<ILocalSymbol> visitedLocals)
    {
        if (receiver is IInvocationOperation receiverCall)
        {
            ApplyEndpointConventionCall(receiverCall, meta);
            IOperation? inner = GetReceiver(receiverCall);
            if (inner is not null)
            {
                InspectRouteBuilderReceiver(inner, anchor, meta, visitedLocals);
            }

            return;
        }

        if (receiver is ILocalReferenceOperation localRef && visitedLocals.Add(localRef.Local))
        {
            IOperation? enclosingBody = FindEnclosingBodyRoot(anchor);
            if (enclosingBody is not null)
            {
                InspectLocalGroupBuilder(enclosingBody, localRef.Local, meta, visitedLocals);
            }
        }
    }

    private static void InspectLocalGroupBuilder(
        IOperation bodyRoot,
        ILocalSymbol groupLocal,
        EndpointAuthMetadata meta,
        HashSet<ILocalSymbol> visitedLocals)
    {
        IBlockOperation? declBlock = null;
        IOperation? initializerValue = null;

        foreach (IOperation op in bodyRoot.Descendants())
        {
            if (op is ISimpleAssignmentOperation assignment
                && UnwrapConversion(assignment.Target) is ILocalReferenceOperation assignedLocal
                && SymbolEqualityComparer.Default.Equals(assignedLocal.Local, groupLocal))
            {
                return;
            }

            if (op is IVariableDeclaratorOperation declarator
                && SymbolEqualityComparer.Default.Equals(declarator.Symbol, groupLocal)
                && declarator.Initializer is not null)
            {
                initializerValue = UnwrapConversion(declarator.Initializer.Value);
                declBlock = FindImmediateEnclosingBlock(declarator);
            }
        }

        if (initializerValue is not null)
        {
            InspectRouteBuilderReceiver(initializerValue, bodyRoot, meta, visitedLocals);
        }

        if (declBlock is null)
        {
            return;
        }

        foreach (IOperation statement in declBlock.Operations)
        {
            if (statement is IExpressionStatementOperation exprStmt)
            {
                InspectGroupConventionStatement(UnwrapConversion(exprStmt.Operation), groupLocal, meta);
            }
        }
    }

    private static void InspectGroupConventionStatement(
        IOperation expr,
        ILocalSymbol groupLocal,
        EndpointAuthMetadata meta)
    {
        var chain = new List<IInvocationOperation>();
        IOperation? current = expr;
        while (current is IInvocationOperation call)
        {
            chain.Add(call);
            current = GetReceiver(call);
        }

        if (current is not ILocalReferenceOperation rootLocal
            || !SymbolEqualityComparer.Default.Equals(rootLocal.Local, groupLocal))
        {
            return;
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            IInvocationOperation call = chain[i];
            if (!IsConventionMethodName(call.TargetMethod.Name))
            {
                return;
            }

            ApplyEndpointConventionCall(call, meta);
        }
    }

    private static bool IsConventionMethodName(string name)
    {
        return name is "RequireAuthorization" or "AllowAnonymous" or "WithMetadata"
            or "WithName" or "WithTags" or "WithDescription" or "WithSummary";
    }

    private static bool ApplyEndpointConventionCall(IInvocationOperation invocation, EndpointAuthMetadata meta)
    {
        if (!IsAspNetConventionMethod(invocation.TargetMethod))
        {
            return false;
        }

        string methodName = invocation.TargetMethod.Name;
        if (string.Equals(methodName, "RequireAuthorization", StringComparison.Ordinal))
        {
            meta.HasAuthorize = true;
            EndpointAuthAttributeCollector.ExtractPolicyAndMetadataArguments(invocation, meta);
            return true;
        }

        if (string.Equals(methodName, "AllowAnonymous", StringComparison.Ordinal))
        {
            meta.AllowAnonymous = true;
            return true;
        }

        if (string.Equals(methodName, "WithMetadata", StringComparison.Ordinal))
        {
            EndpointAuthAttributeCollector.ExtractPolicyAndMetadataArguments(invocation, meta);
            return true;
        }

        return false;
    }

    private static bool IsAspNetConventionMethod(IMethodSymbol method)
    {
        string? ns = method.ContainingType?.ContainingNamespace?.ToDisplayString();
        if (ns is not null && ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
        {
            return true;
        }

        return ReturnsConventionBuilder(method);
    }

    private static bool ReturnsConventionBuilder(IMethodSymbol method)
    {
        return EndpointAuthAttributeCollector.ImplementsType(method.ReturnType, EndpointConventionBuilderName);
    }

    private static IBlockOperation? FindImmediateEnclosingBlock(IOperation operation)
    {
        IOperation? current = operation.Parent;
        while (current is not null)
        {
            if (current is IBlockOperation block)
            {
                return block;
            }

            current = current.Parent;
        }

        return null;
    }

    private static IOperation? FindEnclosingBodyRoot(IOperation operation)
    {
        IOperation? current = operation;
        while (current.Parent is not null)
        {
            if (current is IMethodBodyOperation or IBlockOperation { Parent: IMethodBodyOperation or IAnonymousFunctionOperation })
            {
                return current;
            }

            current = current.Parent;
        }

        return current;
    }

    private static IOperation UnwrapConversion(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation conv)
        {
            current = conv.Operand;
        }

        return current;
    }
}
