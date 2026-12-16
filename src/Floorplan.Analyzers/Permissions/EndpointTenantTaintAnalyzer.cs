using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Bounded fixed-point taint analyzer detecting untrusted request parameter or DTO
/// <c>*TenantId*</c> values flowing into <c>[FloorplanShell]</c> method invocations.
/// </summary>
internal static class EndpointTenantTaintAnalyzer
{
    private const string FromServicesAttributeName = "Microsoft.AspNetCore.Mvc.FromServicesAttribute";

    public static bool TryFindUntrustedTenantSpoofing(IOperation handlerBody, out string? spoofedAccess)
    {
        spoofedAccess = null;
        var taintedLocals = new Dictionary<ILocalSymbol, string>(SymbolEqualityComparer.Default);
        var untrustedParamAliases = new Dictionary<ILocalSymbol, IParameterSymbol>(SymbolEqualityComparer.Default);

        for (int pass = 0; pass < 4; pass++)
        {
            bool changed = false;
            foreach (IOperation op in handlerBody.Descendants())
            {
                changed |= UpdateTaintForOperation(op, taintedLocals, untrustedParamAliases);
            }

            if (!changed)
            {
                break;
            }
        }

        foreach (IOperation op in handlerBody.Descendants())
        {
            if (op is IInvocationOperation invocation
                && invocation.TargetMethod.ContainingType is INamedTypeSymbol targetType
                && SpecPermissionIndex.FindAttributedShellType(targetType) is not null)
            {
                foreach (IArgumentOperation arg in invocation.Arguments)
                {
                    if (TryFindTaintInSubtree(arg.Value, taintedLocals, untrustedParamAliases, out string? access)
                        && access is not null)
                    {
                        spoofedAccess = access;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool UpdateTaintForOperation(
        IOperation op,
        Dictionary<ILocalSymbol, string> taintedLocals,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases)
    {
        switch (op)
        {
            case IVariableDeclaratorOperation { Initializer: not null } declarator:
                return ApplyAssignmentTaint(declarator.Symbol, declarator.Initializer.Value, taintedLocals, untrustedParamAliases);

            case ISimpleAssignmentOperation assignment
                when Unwrap(assignment.Target) is ILocalReferenceOperation targetLocal:
                return ApplyAssignmentTaint(targetLocal.Local, assignment.Value, taintedLocals, untrustedParamAliases);

            case IPropertySubpatternOperation { Member: IPropertyReferenceOperation propRef } subpattern
                when propRef.Property.Name.IndexOf("TenantId", StringComparison.OrdinalIgnoreCase) >= 0
                    && subpattern.Pattern is IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol patLocal }:
                return SetTaint(taintedLocals, patLocal, propRef.Property.Name);

            case IInvocationOperation inv:
                return UpdateOutArgumentTaint(inv, taintedLocals, untrustedParamAliases);
        }

        return false;
    }

    private static bool UpdateOutArgumentTaint(
        IInvocationOperation inv,
        Dictionary<ILocalSymbol, string> taintedLocals,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases)
    {
        string? argTaint = null;
        foreach (IArgumentOperation arg in inv.Arguments)
        {
            if (arg.Parameter?.RefKind != RefKind.Out
                && TryFindTaintInSubtree(arg.Value, taintedLocals, untrustedParamAliases, out string? found)
                && found is not null)
            {
                argTaint = found;
                break;
            }
        }

        if (argTaint is null)
        {
            return false;
        }

        bool changed = false;
        foreach (IArgumentOperation arg in inv.Arguments)
        {
            if (arg.Parameter?.RefKind == RefKind.Out
                && Unwrap(arg.Value) is ILocalReferenceOperation outLocal)
            {
                changed |= SetTaint(taintedLocals, outLocal.Local, argTaint);
            }
        }

        return changed;
    }

    private static bool ApplyAssignmentTaint(
        ILocalSymbol local,
        IOperation value,
        Dictionary<ILocalSymbol, string> taintedLocals,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases)
    {
        bool changed = false;
        IOperation unwrapped = Unwrap(value);

        if (unwrapped is IParameterReferenceOperation paramRef && IsUntrustedRequestParam(paramRef.Parameter))
        {
            if (!untrustedParamAliases.ContainsKey(local))
            {
                untrustedParamAliases[local] = paramRef.Parameter;
                changed = true;
            }
        }
        else if (unwrapped is ILocalReferenceOperation srcLocal
            && untrustedParamAliases.TryGetValue(srcLocal.Local, out IParameterSymbol? aliased))
        {
            if (!untrustedParamAliases.ContainsKey(local))
            {
                untrustedParamAliases[local] = aliased;
                changed = true;
            }
        }

        if (TryFindTaintInSubtree(value, taintedLocals, untrustedParamAliases, out string? access) && access is not null)
        {
            changed |= SetTaint(taintedLocals, local, access);
        }

        return changed;
    }

    private static bool SetTaint(Dictionary<ILocalSymbol, string> taintedLocals, ILocalSymbol local, string source)
    {
        if (taintedLocals.ContainsKey(local))
        {
            return false;
        }

        taintedLocals[local] = source;
        return true;
    }

    private static bool TryFindTaintInSubtree(
        IOperation root,
        Dictionary<ILocalSymbol, string> taintedLocals,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases,
        out string? spoofedAccess)
    {
        spoofedAccess = null;
        if (IsDirectUntrustedTenantRead(root, taintedLocals, untrustedParamAliases, out spoofedAccess))
        {
            return true;
        }

        foreach (IOperation child in root.Descendants())
        {
            if (IsDirectUntrustedTenantRead(child, taintedLocals, untrustedParamAliases, out spoofedAccess))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDirectUntrustedTenantRead(
        IOperation op,
        Dictionary<ILocalSymbol, string> taintedLocals,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases,
        out string? spoofedAccess)
    {
        spoofedAccess = null;
        if (op is ILocalReferenceOperation localRef && taintedLocals.TryGetValue(localRef.Local, out string? inherited))
        {
            spoofedAccess = inherited;
            return true;
        }

        if (op is IParameterReferenceOperation directParam
            && directParam.Parameter.Name.IndexOf("TenantId", StringComparison.OrdinalIgnoreCase) >= 0
            && IsUntrustedRequestParam(directParam.Parameter))
        {
            spoofedAccess = directParam.Parameter.Name;
            return true;
        }

        if (op is IPropertyReferenceOperation propRef
            && propRef.Property.Name.IndexOf("TenantId", StringComparison.OrdinalIgnoreCase) >= 0
            && TryResolveUntrustedRootParameter(propRef.Instance, untrustedParamAliases, out IParameterSymbol? rootParam)
            && rootParam is not null)
        {
            spoofedAccess = $"{rootParam.Name}.{propRef.Property.Name}";
            return true;
        }

        if (op is IFieldReferenceOperation fieldRef
            && fieldRef.Field.Name.IndexOf("TenantId", StringComparison.OrdinalIgnoreCase) >= 0
            && TryResolveUntrustedRootParameter(fieldRef.Instance, untrustedParamAliases, out IParameterSymbol? fieldRoot)
            && fieldRoot is not null)
        {
            spoofedAccess = $"{fieldRoot.Name}.{fieldRef.Field.Name}";
            return true;
        }

        return false;
    }

    private static bool TryResolveUntrustedRootParameter(
        IOperation? instance,
        Dictionary<ILocalSymbol, IParameterSymbol> untrustedParamAliases,
        out IParameterSymbol? rootParam)
    {
        rootParam = null;
        IOperation? current = instance;
        while (current is not null)
        {
            current = Unwrap(current);
            switch (current)
            {
                case IParameterReferenceOperation paramRef:
                    if (IsUntrustedRequestParam(paramRef.Parameter))
                    {
                        rootParam = paramRef.Parameter;
                        return true;
                    }

                    return false;
                case ILocalReferenceOperation localRef:
                    return untrustedParamAliases.TryGetValue(localRef.Local, out rootParam);
                case IPropertyReferenceOperation nestedProp:
                    current = nestedProp.Instance;
                    break;
                case IFieldReferenceOperation nestedField:
                    current = nestedField.Instance;
                    break;
                case IConditionalAccessInstanceOperation condInst:
                    current = FindConditionalAccessReceiver(condInst);
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    private static IOperation? FindConditionalAccessReceiver(IConditionalAccessInstanceOperation condInst)
    {
        IOperation? cur = condInst.Parent;
        while (cur is not null)
        {
            if (cur is IConditionalAccessOperation condAccess)
            {
                return condAccess.Operation;
            }

            cur = cur.Parent;
        }

        return null;
    }

    private static bool IsUntrustedRequestParam(IParameterSymbol parameter)
    {
        if (EndpointTenantInspector.IsTrustedTenantType(parameter.Type) || HasFromServicesAttribute(parameter))
        {
            return false;
        }

        if (parameter.Type is INamedTypeSymbol named
            && (SpecPermissionIndex.HasAttribute(named, SpecPermissionIndex.CapabilityAttributeName)
                || SpecPermissionIndex.FindAttributedShellType(named) is not null))
        {
            return false;
        }

        return true;
    }

    private static bool HasFromServicesAttribute(IParameterSymbol parameter)
    {
        foreach (AttributeData attr in parameter.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), FromServicesAttributeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IOperation Unwrap(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation or IDeclarationExpressionOperation)
        {
            current = current is IConversionOperation conv
                ? conv.Operand
                : ((IDeclarationExpressionOperation)current).Expression;
        }

        return current;
    }
}
