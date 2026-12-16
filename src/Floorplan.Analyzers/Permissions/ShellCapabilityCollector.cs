using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Recursively collects required capabilities from types, generic wrappers, arrays, type constraints,
/// inherited capability interfaces, and transitive <c>[FloorplanShell]</c> dependencies.
/// </summary>
internal static class ShellCapabilityCollector
{
    public static void CollectFromType(
        ITypeSymbol type,
        SpecPermissionIndex index,
        SpecPermissionPolicy parentPolicy,
        List<(string Display, List<string> Tokens, string? CustomViolation)> required,
        HashSet<ITypeSymbol> visitedTypes,
        HashSet<INamedTypeSymbol> visitedShells)
    {
        if (!visitedTypes.Add(type))
        {
            return;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            CollectFromType(arrayType.ElementType, index, parentPolicy, required, visitedTypes, visitedShells);
            return;
        }

        if (type is ITypeParameterSymbol typeParam)
        {
            foreach (ITypeSymbol constraint in typeParam.ConstraintTypes)
            {
                CollectFromType(constraint, index, parentPolicy, required, visitedTypes, visitedShells);
            }

            return;
        }

        if (type is not INamedTypeSymbol named)
        {
            return;
        }

        if (string.Equals(named.ToDisplayString(), "System.TimeProvider", StringComparison.Ordinal))
        {
            required.Add(("TimeProvider (clock)", ["clock", "TimeProvider"], null));
            return;
        }

        if (SpecPermissionIndex.HasAttribute(named, SpecPermissionIndex.CapabilityAttributeName))
        {
            AddCapabilityEntry(named, required);
        }

        foreach (INamedTypeSymbol iface in named.AllInterfaces)
        {
            if (SpecPermissionIndex.HasAttribute(iface, SpecPermissionIndex.CapabilityAttributeName))
            {
                AddCapabilityEntry(iface, required);
            }
        }

        if (named.IsTupleType)
        {
            foreach (IFieldSymbol element in named.TupleElements)
            {
                CollectFromType(element.Type, index, parentPolicy, required, visitedTypes, visitedShells);
            }
        }
        else if (named.TypeArguments.Length > 0)
        {
            foreach (ITypeSymbol arg in named.TypeArguments)
            {
                CollectFromType(arg, index, parentPolicy, required, visitedTypes, visitedShells);
            }
        }

        INamedTypeSymbol? shellTarget = SpecPermissionIndex.FindAttributedShellType(named);
        if (shellTarget is not null && visitedShells.Add(named))
        {
            CollectFromTransitiveShell(named, index, parentPolicy, required, visitedTypes, visitedShells);
        }
    }

    public static void CollectShellMemberDependencyTypes(
        INamedTypeSymbol shellType,
        List<(ISymbol Site, ITypeSymbol Type)> results)
    {
        for (INamedTypeSymbol? current = shellType;
            current is not null && current.SpecialType != SpecialType.System_Object;
            current = current.BaseType)
        {
            foreach (ISymbol member in current.GetMembers())
            {
                if (member.IsImplicitlyDeclared)
                {
                    continue;
                }

                switch (member)
                {
                    case IFieldSymbol field:
                        results.Add((field, field.Type));
                        break;
                    case IPropertySymbol prop:
                        results.Add((prop, prop.Type));
                        foreach (IParameterSymbol idxParam in prop.Parameters)
                        {
                            results.Add((idxParam, idxParam.Type));
                        }

                        break;
                    case IMethodSymbol method when method.MethodKind is MethodKind.Constructor
                        or MethodKind.Ordinary
                        or MethodKind.ExplicitInterfaceImplementation:
                        foreach (IParameterSymbol param in method.Parameters)
                        {
                            results.Add((param, param.Type));
                        }

                        break;
                }
            }
        }
    }

    private static void AddCapabilityEntry(
        INamedTypeSymbol capabilityInterface,
        List<(string Display, List<string> Tokens, string? CustomViolation)> required)
    {
        var tokens = new List<string> { capabilityInterface.Name };
        string? category = SpecPermissionIndex.GetCapabilityCategory(capabilityInterface);
        if (category is not null)
        {
            tokens.Add(category);
        }

        string label = category is null ? capabilityInterface.Name : $"{capabilityInterface.Name} ({category})";
        required.Add((label, tokens, null));
    }

    private static void CollectFromTransitiveShell(
        INamedTypeSymbol childShell,
        SpecPermissionIndex index,
        SpecPermissionPolicy parentPolicy,
        List<(string Display, List<string> Tokens, string? CustomViolation)> required,
        HashSet<ITypeSymbol> visitedTypes,
        HashSet<INamedTypeSymbol> visitedShells)
    {
        bool parentIsRestricted = string.Equals(parentPolicy.Mode, "only", StringComparison.Ordinal)
            || string.Equals(parentPolicy.Mode, "allow", StringComparison.Ordinal);

        if (index.TryResolveForShell(childShell, out SpecPermissionPolicy? childPolicy, out _, out _)
            && childPolicy is not null)
        {
            bool childIsAllowlisted = string.Equals(childPolicy.Mode, "only", StringComparison.Ordinal)
                || string.Equals(childPolicy.Mode, "allow", StringComparison.Ordinal);

            if (childIsAllowlisted)
            {
                foreach (string childAllowedCap in childPolicy.Allowed)
                {
                    required.Add(($"{childShell.Name} -> {childAllowedCap}", [childAllowedCap], null));
                }
            }
            else if (parentIsRestricted)
            {
                required.Add((
                    childShell.Name,
                    [],
                    $"transitive [FloorplanShell] '{childShell.Name}' has unrestricted '{childPolicy.Mode}' permissions in '{childPolicy.SpecFileName}'"));
            }
        }
        else if (parentIsRestricted)
        {
            // Check direct injected dependencies on the unspecced child shell first
            int beforeCount = required.Count;
            var childMembers = new List<(ISymbol Site, ITypeSymbol Type)>();
            CollectShellMemberDependencyTypes(childShell, childMembers);
            foreach ((_, ITypeSymbol memberType) in childMembers)
            {
                CollectFromType(memberType, index, parentPolicy, required, visitedTypes, visitedShells);
            }

            if (required.Count == beforeCount)
            {
                required.Add((
                    childShell.Name,
                    [],
                    $"transitive [FloorplanShell] '{childShell.Name}' has no governing specification to bound its capabilities"));
            }

            return;
        }

        var members = new List<(ISymbol Site, ITypeSymbol Type)>();
        CollectShellMemberDependencyTypes(childShell, members);
        foreach ((_, ITypeSymbol memberType) in members)
        {
            CollectFromType(memberType, index, parentPolicy, required, visitedTypes, visitedShells);
        }
    }
}
