using System.Globalization;
using System.Text;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Builds complete SMT-LIB2 verification queries, scalarized parameter/result declarations,
/// enum resolvers, bit-vector identifier sets, and real-identifier sets for <see cref="ContractProver"/>.
/// </summary>
internal static class SmtQueryBuilder
{
    public static string BuildQuery(
        SpecFunction specFn,
        IMethodSymbol method,
        LoweredValue loweredBody,
        OverflowMode overflowMode,
        List<string> preconditions,
        string targetAssertion)
    {
        return BuildQueryWithAxioms(specFn, method, loweredBody, overflowMode, preconditions, targetAssertion, null, int.MaxValue);
    }

    public static string BuildQuery(
        SpecFunction specFn,
        IMethodSymbol method,
        LoweredValue loweredBody,
        OverflowMode overflowMode,
        List<string> preconditions,
        string targetAssertion,
        LoweringContext context,
        int maxAxiomAssertions = int.MaxValue)
    {
        return BuildQueryWithAxioms(specFn, method, loweredBody, overflowMode, preconditions, targetAssertion, context.ForeignAxioms, maxAxiomAssertions);
    }

    private static string BuildQueryWithAxioms(
        SpecFunction specFn,
        IMethodSymbol method,
        LoweredValue loweredBody,
        OverflowMode overflowMode,
        List<string> preconditions,
        string targetAssertion,
        List<ForeignCallAxiom>? foreignAxioms,
        int maxAxiomAssertions)
    {
        var sb = new StringBuilder();
        sb.AppendLine("(set-logic ALL)");
        sb.AppendLine(SmtEncoder.CSharpArithmeticPrelude);
        if (QueryUsesCountHelper(preconditions, targetAssertion, foreignAxioms, maxAxiomAssertions))
        {
            sb.AppendLine(SmtQuantifierHelper.CountFunctionPrelude);
        }

        List<string> boundAssumptions = [];
        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            DeclareValueSymbol(sb, specFn.Parameters[i].Name, method.Parameters[i].Type, specFn.Parameters[i].TypeName, overflowMode, boundAssumptions);
        }

        if (foreignAxioms is { Count: > 0 })
        {
            foreach (ForeignCallAxiom axiom in foreignAxioms)
            {
                sb.Append("(declare-const ").Append(axiom.SymbolName).Append(' ').Append(axiom.Sort).AppendLine(")");
            }
        }

        DeclareAndBindResult(sb, method.ReturnType, specFn.ReturnType, loweredBody, overflowMode);

        foreach (string bound in boundAssumptions)
        {
            sb.Append("(assert ").Append(bound).AppendLine(")");
        }

        foreach (string pre in preconditions)
        {
            sb.Append("(assert ").Append(pre).AppendLine(")");
        }

        if (foreignAxioms is { Count: > 0 })
        {
            int limit = Math.Min(foreignAxioms.Count, maxAxiomAssertions);
            for (int i = 0; i < limit; i++)
            {
                foreach (string assertion in foreignAxioms[i].Assertions)
                {
                    sb.Append("(assert ").Append(assertion).AppendLine(")");
                }
            }
        }

        sb.Append("(assert (not ").Append(targetAssertion).AppendLine("))");
        sb.AppendLine("(check-sat)");
        sb.AppendLine("(get-model)");
        return sb.ToString();
    }

    private static bool QueryUsesCountHelper(
        List<string> preconditions,
        string targetAssertion,
        List<ForeignCallAxiom>? foreignAxioms,
        int maxAxiomAssertions)
    {
        if (targetAssertion.Contains("fp_count", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string pre in preconditions)
        {
            if (pre.Contains("fp_count", StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (foreignAxioms is { Count: > 0 })
        {
            int limit = Math.Min(foreignAxioms.Count, maxAxiomAssertions);
            for (int i = 0; i < limit; i++)
            {
                foreach (string assertion in foreignAxioms[i].Assertions)
                {
                    if (assertion.Contains("fp_count", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public static HashSet<string> CollectRealIdentifiers(IMethodSymbol method)
    {
        return CollectIdentifiersByType(method, OverflowObligations.IsDecimalType);
    }

    public static HashSet<string> CollectStringIdentifiers(IMethodSymbol method)
    {
        return CollectIdentifiersByType(method, static t => t.SpecialType == SpecialType.System_String);
    }

    public static Dictionary<string, int> CollectBitVecWidths(IMethodSymbol method, OverflowMode overflowMode)
    {
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!BitVecSmt.IsBitVec(overflowMode))
        {
            return widths;
        }

        AddBitVecWidthsForType("result", method.ReturnType, overflowMode, widths);
        foreach (IParameterSymbol param in method.Parameters)
        {
            AddBitVecWidthsForType(param.Name, param.Type, overflowMode, widths);
        }

        return widths;
    }

    public static Dictionary<string, string> CollectNullableUnderlyingTypes(IMethodSymbol method)
    {
        var nullables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (NullableSmtHelper.TryGetProvableUnderlyingType(method.ReturnType) is ITypeSymbol retUnderlying)
        {
            nullables["result"] = retUnderlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (NullableSmtHelper.TryGetProvableUnderlyingType(param.Type) is ITypeSymbol paramUnderlying)
            {
                nullables[param.Name] = paramUnderlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }
        }

        return nullables;
    }

    public static Func<string, long?> BuildEnumResolver(IMethodSymbol method)
    {
        var enumValues = new Dictionary<string, long>(StringComparer.Ordinal);
        CollectEnumMembers(method.ReturnType, enumValues);
        foreach (IParameterSymbol param in method.Parameters)
        {
            CollectEnumMembers(param.Type, enumValues);
        }

        return name => enumValues.TryGetValue(name, out long val) ? val : null;
    }

    private static void DeclareValueSymbol(
        StringBuilder sb,
        string name,
        ITypeSymbol type,
        string specTypeName,
        OverflowMode overflowMode,
        List<string> boundAssumptions)
    {
        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                string memberName = $"{name}.{member.Name}";
                string memberSort = StructSmtHelper.ResolveScalarSort(member.Type, member.Type.Name, overflowMode);
                sb.Append("(declare-const ").Append(memberName).Append(' ').Append(memberSort).AppendLine(")");
                if (overflowMode == OverflowMode.Checked
                    && OverflowObligations.BuildParameterBoundAssumption(memberName, member.Type) is string memberBound)
                {
                    boundAssumptions.Add(memberBound);
                }
            }

            return;
        }

        string sort = StructSmtHelper.ResolveScalarSort(type, specTypeName, overflowMode);
        sb.Append("(declare-const ").Append(name).Append(' ').Append(sort).AppendLine(")");
        if (overflowMode == OverflowMode.Checked
            && OverflowObligations.BuildParameterBoundAssumption(name, type) is string bound)
        {
            boundAssumptions.Add(bound);
        }
    }

    private static void DeclareAndBindResult(
        StringBuilder sb,
        ITypeSymbol returnType,
        string specReturnType,
        LoweredValue loweredBody,
        OverflowMode overflowMode)
    {
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            return;
        }

        if (StructSmtHelper.IsScalarizedType(returnType))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(returnType))
            {
                string resultMember = $"result.{member.Name}";
                string memberSort = StructSmtHelper.ResolveScalarSort(member.Type, member.Type.Name, overflowMode);
                sb.Append("(declare-const ").Append(resultMember).Append(' ').Append(memberSort).AppendLine(")");
                if (!loweredBody.Fields.TryGetValue(member.Name, out string? fieldSmt))
                {
                    throw new NotSupportedException($"Return struct '{returnType.Name}' is missing lowered value for member '{member.Name}'.");
                }

                sb.Append("(assert (= ").Append(resultMember).Append(' ').Append(fieldSmt).AppendLine("))");
            }

            return;
        }

        string retSort = StructSmtHelper.ResolveScalarSort(returnType, specReturnType, overflowMode);
        sb.Append("(declare-const result ").Append(retSort).AppendLine(")");
        sb.Append("(assert (= result ").Append(loweredBody.RequireScalar()).AppendLine("))");
    }

    private static HashSet<string> CollectIdentifiersByType(IMethodSymbol method, Func<ITypeSymbol, bool> predicate)
    {
        var matches = new HashSet<string>(StringComparer.Ordinal);
        AddMatchingIdentifiersForType("result", method.ReturnType, predicate, matches);
        foreach (IParameterSymbol param in method.Parameters)
        {
            AddMatchingIdentifiersForType(param.Name, param.Type, predicate, matches);
        }

        return matches;
    }

    private static void AddMatchingIdentifiersForType(string name, ITypeSymbol type, Func<ITypeSymbol, bool> predicate, HashSet<string> matches)
    {
        if (predicate(type))
        {
            matches.Add(name);
            return;
        }

        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                if (predicate(member.Type))
                {
                    matches.Add($"{name}.{member.Name}");
                }
            }
        }
    }

    private static void AddBitVecWidthsForType(
        string name,
        ITypeSymbol type,
        OverflowMode overflowMode,
        Dictionary<string, int> widths)
    {
        int width = StructSmtHelper.GetBitVecWidth(type, overflowMode);
        if (width > 0)
        {
            widths[name] = width;
            return;
        }

        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                int memberWidth = StructSmtHelper.GetBitVecWidth(member.Type, overflowMode);
                if (memberWidth > 0)
                {
                    widths[$"{name}.{member.Name}"] = memberWidth;
                }
            }
        }
    }

    private static void CollectEnumMembers(ITypeSymbol type, Dictionary<string, long> values)
    {
        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                CollectEnumMembers(member.Type, values);
            }

            return;
        }

        if (type.TypeKind != TypeKind.Enum || type is not INamedTypeSymbol enumType)
        {
            return;
        }

        foreach (ISymbol member in enumType.GetMembers())
        {
            if (member is IFieldSymbol { HasConstantValue: true } field && field.ConstantValue is not null)
            {
                long numeric = Convert.ToInt64(field.ConstantValue, CultureInfo.InvariantCulture);
                values[$"{enumType.Name}.{field.Name}"] = numeric;
            }
        }
    }
}
