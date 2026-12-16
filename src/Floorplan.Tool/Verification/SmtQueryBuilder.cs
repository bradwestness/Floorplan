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
        var sb = new StringBuilder();
        sb.AppendLine("(set-logic ALL)");
        sb.AppendLine(SmtEncoder.CSharpArithmeticPrelude);

        List<string> boundAssumptions = [];
        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            DeclareValueSymbol(sb, specFn.Parameters[i].Name, method.Parameters[i].Type, specFn.Parameters[i].TypeName, overflowMode, boundAssumptions);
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

        sb.Append("(assert (not ").Append(targetAssertion).AppendLine("))");
        sb.AppendLine("(check-sat)");
        sb.AppendLine("(get-model)");
        return sb.ToString();
    }

    public static HashSet<string> CollectRealIdentifiers(IMethodSymbol method)
    {
        var reals = new HashSet<string>(StringComparer.Ordinal);
        AddRealIdentifiersForType("result", method.ReturnType, reals);
        foreach (IParameterSymbol param in method.Parameters)
        {
            AddRealIdentifiersForType(param.Name, param.Type, reals);
        }

        return reals;
    }

    public static HashSet<string> CollectBitVecIdentifiers(IMethodSymbol method, OverflowMode overflowMode)
    {
        var bitVecs = new HashSet<string>(StringComparer.Ordinal);
        if (BitVecSmt.GetBitWidth(overflowMode) == 0)
        {
            return bitVecs;
        }

        AddBitVecIdentifiersForType("result", method.ReturnType, overflowMode, bitVecs);
        foreach (IParameterSymbol param in method.Parameters)
        {
            AddBitVecIdentifiersForType(param.Name, param.Type, overflowMode, bitVecs);
        }

        return bitVecs;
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

    private static void AddRealIdentifiersForType(string name, ITypeSymbol type, HashSet<string> reals)
    {
        if (OverflowObligations.IsDecimalType(type))
        {
            reals.Add(name);
            return;
        }

        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                if (OverflowObligations.IsDecimalType(member.Type))
                {
                    reals.Add($"{name}.{member.Name}");
                }
            }
        }
    }

    private static void AddBitVecIdentifiersForType(
        string name,
        ITypeSymbol type,
        OverflowMode overflowMode,
        HashSet<string> bitVecs)
    {
        if (StructSmtHelper.IsBitVecScalarType(type, overflowMode))
        {
            bitVecs.Add(name);
            return;
        }

        if (StructSmtHelper.IsScalarizedType(type))
        {
            foreach (StructMemberInfo member in StructSmtHelper.GetScalarMembers(type))
            {
                if (StructSmtHelper.IsBitVecScalarType(member.Type, overflowMode))
                {
                    bitVecs.Add($"{name}.{member.Name}");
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
