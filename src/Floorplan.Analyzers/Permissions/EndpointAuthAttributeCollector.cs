using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Extracts ASP.NET Core <c>[Authorize]</c>, <c>[AllowAnonymous]</c>, <c>IAllowAnonymous</c>,
/// and <c>WithMetadata</c>/<c>RequireAuthorization</c> policy/role metadata from symbols and operations.
/// </summary>
internal static class EndpointAuthAttributeCollector
{
    private const string AuthorizeAttributeName = "Microsoft.AspNetCore.Authorization.AuthorizeAttribute";
    private const string AllowAnonymousAttributeName = "Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute";
    private const string AllowAnonymousInterfaceName = "Microsoft.AspNetCore.Authorization.IAllowAnonymous";

    public static void CollectTypeAttributes(INamedTypeSymbol? type, EndpointAuthMetadata meta)
    {
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            CollectAttributesOnSymbol(cur, meta);
        }
    }

    public static void CollectMethodAttributes(IMethodSymbol method, EndpointAuthMetadata meta)
    {
        for (IMethodSymbol? cur = method; cur is not null; cur = cur.OverriddenMethod)
        {
            CollectAttributesOnSymbol(cur, meta);
        }
    }

    public static void ExtractPolicyAndMetadataArguments(
        IInvocationOperation invocation,
        EndpointAuthMetadata meta)
    {
        int startIndex = invocation.TargetMethod.IsExtensionMethod ? 1 : 0;
        for (int i = startIndex; i < invocation.Arguments.Length; i++)
        {
            ExtractSingleMetadataValue(UnwrapConversion(invocation.Arguments[i].Value), meta);
        }
    }

    public static bool ImplementsType(ITypeSymbol type, string fullName)
    {
        if (string.Equals(type.ToDisplayString(), fullName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (string.Equals(iface.ToDisplayString(), fullName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ExtractSingleMetadataValue(IOperation value, EndpointAuthMetadata meta)
    {
        if (value.ConstantValue is { HasValue: true, Value: string policy } && !string.IsNullOrWhiteSpace(policy))
        {
            meta.Policies.Add(policy.Trim());
            return;
        }

        if (value is IArrayCreationOperation { Initializer: not null } arrayCreation)
        {
            foreach (IOperation elem in arrayCreation.Initializer.ElementValues)
            {
                ExtractSingleMetadataValue(UnwrapConversion(elem), meta);
            }

            return;
        }

        if (value is ICollectionExpressionOperation collection)
        {
            foreach (IOperation elem in collection.Elements)
            {
                ExtractSingleMetadataValue(UnwrapConversion(elem), meta);
            }

            return;
        }

        if (value is IObjectCreationOperation creation && creation.Type is INamedTypeSymbol createdType)
        {
            if (IsAllowAnonymousType(createdType))
            {
                meta.AllowAnonymous = true;
                return;
            }

            if (IsAuthorizeType(createdType))
            {
                meta.HasAuthorize = true;
                ExtractAuthorizeCreationProps(creation, meta);
            }
        }
    }

    private static void ExtractAuthorizeCreationProps(IObjectCreationOperation creation, EndpointAuthMetadata meta)
    {
        if (creation.Arguments.Length > 0
            && creation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string ctorPolicy }
            && !string.IsNullOrWhiteSpace(ctorPolicy))
        {
            meta.Policies.Add(ctorPolicy.Trim());
        }

        if (creation.Initializer is null)
        {
            return;
        }

        foreach (IOperation init in creation.Initializer.Initializers)
        {
            if (init is not ISimpleAssignmentOperation assign
                || assign.Target is not IPropertyReferenceOperation propRef
                || assign.Value.ConstantValue is not { HasValue: true, Value: string strVal })
            {
                continue;
            }

            if (string.Equals(propRef.Property.Name, "Policy", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(strVal))
            {
                meta.Policies.Add(strVal.Trim());
            }
            else if (string.Equals(propRef.Property.Name, "Roles", StringComparison.Ordinal))
            {
                AddSingleRoleOnly(strVal, meta.Roles);
            }
        }
    }

    private static void CollectAttributesOnSymbol(ISymbol symbol, EndpointAuthMetadata meta)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is not INamedTypeSymbol attrClass)
            {
                continue;
            }

            if (IsAllowAnonymousType(attrClass))
            {
                meta.AllowAnonymous = true;
                continue;
            }

            if (!IsAuthorizeType(attrClass))
            {
                continue;
            }

            meta.HasAuthorize = true;
            if (attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string ctorPolicy
                && !string.IsNullOrWhiteSpace(ctorPolicy))
            {
                meta.Policies.Add(ctorPolicy.Trim());
            }

            foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
            {
                if (string.Equals(named.Key, "Policy", StringComparison.Ordinal)
                    && named.Value.Value is string policy
                    && !string.IsNullOrWhiteSpace(policy))
                {
                    meta.Policies.Add(policy.Trim());
                }
                else if (string.Equals(named.Key, "Roles", StringComparison.Ordinal)
                    && named.Value.Value is string rolesRaw)
                {
                    AddSingleRoleOnly(rolesRaw, meta.Roles);
                }
            }
        }
    }

    private static void AddSingleRoleOnly(string rolesRaw, HashSet<string> roles)
    {
        // In ASP.NET Core, comma-separated roles within a single [Authorize(Roles = "A, B")] are OR-ed.
        // Only a single-role requirement (or stacked [Authorize(Roles = "A")][Authorize(Roles = "B")]) guarantees membership.
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (string role in rolesRaw.Split(','))
        {
            string trimmed = role.Trim();
            if (trimmed.Length > 0)
            {
                distinct.Add(trimmed);
            }
        }

        if (distinct.Count == 1)
        {
            foreach (string single in distinct)
            {
                roles.Add(single);
            }
        }
    }

    private static bool IsAllowAnonymousType(INamedTypeSymbol type)
    {
        return DerivesFromOrEquals(type, AllowAnonymousAttributeName)
            || ImplementsType(type, AllowAnonymousInterfaceName);
    }

    private static bool IsAuthorizeType(INamedTypeSymbol type)
    {
        return DerivesFromOrEquals(type, AuthorizeAttributeName);
    }

    private static bool DerivesFromOrEquals(INamedTypeSymbol type, string fullName)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (string.Equals(cur.ToDisplayString(), fullName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
