using System.Globalization;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A validated <c>## Invariants</c> entry bound to its resolved <see cref="INamedTypeSymbol"/>.
/// </summary>
internal sealed record ResolvedInvariant(
    INamedTypeSymbol TargetType,
    SpecInvariant Spec,
    IReadOnlySet<string> FieldNames);

/// <summary>
/// Validates <c>## Constants</c> and <c>## Invariants</c> declarations and injects type-bound
/// structural invariants as entry preconditions and exit postconditions for Z3 verification.
/// </summary>
internal static class InvariantContractHelper
{
    public static Dictionary<string, ContractExpr>? TryParseConstants(
        string specFileName,
        FloorplanSpec spec,
        List<VerifyIssue> issues)
    {
        if (spec.Constants.Count == 0)
        {
            return [];
        }

        try
        {
            return ContractExprRewriter.ParseConstants(spec.Constants);
        }
        catch (FormatException ex)
        {
            issues.Add(new VerifyIssue("constants", specFileName, spec.Name, ex.Message));
            return null;
        }
    }

    public static List<ResolvedInvariant> ResolveAndValidateInvariants(
        Compilation compilation,
        INamedTypeSymbol? coreType,
        string specFileName,
        FloorplanSpec spec,
        IReadOnlyDictionary<string, ContractExpr> constants,
        List<VerifyIssue> issues)
    {
        var resolved = new List<ResolvedInvariant>();
        if (spec.Invariants.Count == 0)
        {
            return resolved;
        }

        foreach (SpecInvariant invariant in spec.Invariants)
        {
            INamedTypeSymbol? targetType = ResolveUniqueStructType(compilation, coreType, invariant, specFileName, issues);
            if (targetType is null)
            {
                continue;
            }

            HashSet<string> fieldNames = StructSmtHelper.GetScalarMembers(targetType)
                .Select(static m => m.Name)
                .ToHashSet(StringComparer.Ordinal);
            Func<string, long?> enumResolver = BuildStructEnumResolver(targetType);

            try
            {
                ContractExpr parsed = ContractExprParser.Parse(invariant.Expression);
                _ = ContractExprRewriter.ValidateAndQualifyInvariant(parsed, targetType.Name, "self", fieldNames, constants, enumResolver);
                resolved.Add(new ResolvedInvariant(targetType, invariant, fieldNames));
            }
            catch (FormatException ex)
            {
                issues.Add(new VerifyIssue("invariants", specFileName, invariant.TypeName, ex.Message));
            }
        }

        return resolved;
    }

    public static bool HasReturnInvariant(ITypeSymbol returnType, IReadOnlyList<ResolvedInvariant> invariants)
    {
        return invariants.Any(inv => SymbolEqualityComparer.Default.Equals(inv.TargetType, returnType));
    }

    public static bool HasApplicableInvariant(IMethodSymbol method, IReadOnlyList<ResolvedInvariant> invariants)
    {
        if (HasReturnInvariant(method.ReturnType, invariants))
        {
            return true;
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if ((param.Type.IsReferenceType || param.RefKind is RefKind.Ref or RefKind.Out)
                && invariants.Any(inv => SymbolEqualityComparer.Default.Equals(inv.TargetType, param.Type)))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryAppendInvariantClauses(
        string specFileName,
        IMethodSymbol method,
        IReadOnlyList<ResolvedInvariant> invariants,
        IReadOnlyDictionary<string, ContractExpr> constants,
        Func<string, long?> enumResolver,
        HashSet<string> realIdentifiers,
        int defaultBitVecWidth,
        IReadOnlyDictionary<string, int> bitVecWidths,
        List<string> preconditions,
        List<string> postconditions,
        List<VerifyIssue> issues,
        ICollection<string>? stringLengthOperands = null,
        IReadOnlySet<string>? stringIdentifiers = null)
    {
        if (invariants.Count == 0)
        {
            return true;
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (!TryEncodeInvariantsForValue(
                specFileName,
                method.Name,
                param.Name,
                param.Type,
                invariants,
                constants,
                enumResolver,
                realIdentifiers,
                defaultBitVecWidth,
                bitVecWidths,
                preconditions,
                issues,
                stringLengthOperands,
                stringIdentifiers))
            {
                return false;
            }
        }

        return TryEncodeInvariantsForValue(
            specFileName,
            method.Name,
            "result",
            method.ReturnType,
            invariants,
            constants,
            enumResolver,
            realIdentifiers,
            defaultBitVecWidth,
            bitVecWidths,
            postconditions,
            issues,
            stringLengthOperands,
            stringIdentifiers);
    }

    public static bool TryEncodeCalleeParameterInvariants(
        Compilation compilation,
        IMethodSymbol callee,
        FloorplanSpec calleeSpec,
        IReadOnlyDictionary<string, ContractExpr> constants,
        Func<string, long?> enumResolver,
        HashSet<string> realIdentifiers,
        int defaultBitVecWidth,
        IReadOnlyDictionary<string, int> bitVecWidths,
        List<string> parameterClauses,
        ICollection<string>? stringLengthOperands,
        out string? error,
        IReadOnlySet<string>? stringIdentifiers = null)
    {
        error = null;
        if (calleeSpec.Invariants.Count == 0)
        {
            return true;
        }

        var issues = new List<VerifyIssue>();
        List<ResolvedInvariant> resolved = ResolveAndValidateInvariants(
            compilation,
            callee.ContainingType,
            calleeSpec.Name,
            calleeSpec,
            constants,
            issues);
        if (issues.Count > 0)
        {
            error = issues[0].Message;
            return false;
        }

        foreach (IParameterSymbol param in callee.Parameters)
        {
            if (!TryEncodeInvariantsForValue(
                calleeSpec.Name,
                callee.Name,
                param.Name,
                param.Type,
                resolved,
                constants,
                enumResolver,
                realIdentifiers,
                defaultBitVecWidth,
                bitVecWidths,
                parameterClauses,
                issues,
                stringLengthOperands,
                stringIdentifiers))
            {
                error = issues.Count > 0 ? issues[0].Message : $"Failed to encode invariant for parameter '{param.Name}'.";
                return false;
            }
        }

        return true;
    }

    private static bool TryEncodeInvariantsForValue(
        string specFileName,
        string fnName,
        string valueName,
        ITypeSymbol type,
        IReadOnlyList<ResolvedInvariant> invariants,
        IReadOnlyDictionary<string, ContractExpr> constants,
        Func<string, long?> enumResolver,
        HashSet<string> realIdentifiers,
        int defaultBitVecWidth,
        IReadOnlyDictionary<string, int> bitVecWidths,
        List<string> targetClauses,
        List<VerifyIssue> issues,
        ICollection<string>? stringLengthOperands,
        IReadOnlySet<string>? stringIdentifiers)
    {
        foreach (ResolvedInvariant invariant in invariants)
        {
            if (!SymbolEqualityComparer.Default.Equals(invariant.TargetType, type))
            {
                continue;
            }

            try
            {
                ContractExpr parsed = ContractExprParser.Parse(invariant.Spec.Expression);
                ContractExpr qualified = ContractExprRewriter.ValidateAndQualifyInvariant(
                    parsed,
                    invariant.TargetType.Name,
                    valueName,
                    invariant.FieldNames,
                    constants,
                    enumResolver);
                targetClauses.Add(SmtEncoder.Encode(qualified, enumResolver, realIdentifiers, defaultBitVecWidth, null, null, bitVecWidths, stringLengthOperands, stringIdentifiers));
            }
            catch (Exception ex) when (ex is FormatException or NotSupportedException)
            {
                issues.Add(new VerifyIssue("invariants", specFileName, fnName, $"Failed to encode invariant for '{type.Name}': {ex.Message}"));
                return false;
            }
        }

        return true;
    }

    private static INamedTypeSymbol? ResolveUniqueStructType(
        Compilation compilation,
        INamedTypeSymbol? coreType,
        SpecInvariant invariant,
        string specFileName,
        List<VerifyIssue> issues)
    {
        List<INamedTypeSymbol> matches = FindMatchingTypes(compilation, coreType, invariant.TypeName);
        if (matches.Count == 0)
        {
            issues.Add(new VerifyIssue(
                "invariants",
                specFileName,
                invariant.TypeName,
                $"Invariant on line {invariant.LineNumber} references unknown type '{invariant.TypeName}'."));
            return null;
        }

        if (matches.Count > 1)
        {
            string names = string.Join(", ", matches.Select(static t => t.ToDisplayString()));
            issues.Add(new VerifyIssue(
                "invariants",
                specFileName,
                invariant.TypeName,
                $"Invariant target type '{invariant.TypeName}' is ambiguous across: {names}."));
            return null;
        }

        INamedTypeSymbol target = matches[0];
        if (!StructSmtHelper.IsProvableCompositeType(target) || StructSmtHelper.GetScalarMembers(target).Count == 0)
        {
            issues.Add(new VerifyIssue(
                "invariants",
                specFileName,
                invariant.TypeName,
                $"Invariant target type '{target.ToDisplayString()}' must be a non-vacuous provable struct, record, or class with declared scalar fields or properties."));
            return null;
        }

        return target;
    }

    private static List<INamedTypeSymbol> FindMatchingTypes(Compilation compilation, INamedTypeSymbol? coreType, string simpleName)
    {
        if (coreType is not null)
        {
            INamedTypeSymbol? nested = coreType.GetTypeMembers(simpleName).FirstOrDefault();
            if (nested is not null)
            {
                return [nested];
            }

            if (coreType.ContainingNamespace is not null)
            {
                var localMatches = new List<INamedTypeSymbol>();
                CollectTypesInNamespace(coreType.ContainingNamespace, simpleName, recurseChildren: false, localMatches);
                if (localMatches.Count > 0)
                {
                    return localMatches;
                }
            }
        }

        var assemblyMatches = new List<INamedTypeSymbol>();
        CollectTypesInNamespace(compilation.Assembly.GlobalNamespace, simpleName, recurseChildren: true, assemblyMatches);
        if (assemblyMatches.Count > 0)
        {
            return assemblyMatches;
        }

        var globalMatches = new List<INamedTypeSymbol>();
        CollectTypesInNamespace(compilation.GlobalNamespace, simpleName, recurseChildren: true, globalMatches);
        return globalMatches;
    }

    private static void CollectTypesInNamespace(
        INamespaceSymbol ns,
        string simpleName,
        bool recurseChildren,
        List<INamedTypeSymbol> results)
    {
        foreach (INamedTypeSymbol type in ns.GetTypeMembers())
        {
            CollectTypesInType(type, simpleName, results);
        }

        if (!recurseChildren)
        {
            return;
        }

        foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
        {
            CollectTypesInNamespace(child, simpleName, recurseChildren: true, results);
        }
    }

    private static void CollectTypesInType(INamedTypeSymbol type, string simpleName, List<INamedTypeSymbol> results)
    {
        if (string.Equals(type.Name, simpleName, StringComparison.Ordinal))
        {
            results.Add(type);
        }

        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            CollectTypesInType(nested, simpleName, results);
        }
    }

    private static Func<string, long?> BuildStructEnumResolver(INamedTypeSymbol structType)
    {
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(structType))
        {
            if (member.Type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                foreach (ISymbol sym in enumType.GetMembers())
                {
                    if (sym is IFieldSymbol { HasConstantValue: true, ConstantValue: not null } field)
                    {
                        values[$"{enumType.Name}.{field.Name}"] = Convert.ToInt64(field.ConstantValue, CultureInfo.InvariantCulture);
                    }
                }
            }
        }

        return name => values.TryGetValue(name, out long v) ? v : null;
    }
}
