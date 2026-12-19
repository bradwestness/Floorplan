using System.Collections.Immutable;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A flattened scalar field belonging to a <c>readonly record struct</c>.
/// </summary>
/// <param name="Name">Property or field name.</param>
/// <param name="Type">Roslyn type symbol of the member.</param>
internal sealed record StructMemberInfo(string Name, ITypeSymbol Type);

/// <summary>
/// Scalarizes <c>readonly record struct</c> values into flattened SMT-LIB2 fields,
/// resolves constructor calls, and merges conditional struct branches.
/// </summary>
internal static class StructSmtHelper
{
    public static bool IsScalarizedType(ITypeSymbol type)
    {
        return IsProvableCompositeType(type) || NullableSmtHelper.IsProvableNullable(type);
    }

    public static bool IsProvableReadOnlyStruct(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || !named.IsValueType || !named.IsReadOnly)
        {
            return false;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        return named.SpecialType == SpecialType.None && named.TypeKind == TypeKind.Struct;
    }

    public static bool IsProvableCompositeType(ITypeSymbol type)
    {
        if (IsProvableReadOnlyStruct(type))
        {
            return true;
        }

        if (type is not INamedTypeSymbol named
            || named.SpecialType != SpecialType.None
            || named.IsStatic
            || named.IsAbstract
            || named.TypeKind is not (TypeKind.Struct or TypeKind.Class)
            || named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || IsSystemNamespace(named.ContainingNamespace))
        {
            return false;
        }

        return TryCollectCompositeScalarMembers(named, out List<StructMemberInfo> members) && members.Count > 0;
    }

    public static int GetBitVecWidth(ITypeSymbol? type, OverflowMode overflowMode)
    {
        if (overflowMode != OverflowMode.BitVec || type is null)
        {
            return 0;
        }

        return type.SpecialType switch
        {
            SpecialType.System_Int32 => 32,
            SpecialType.System_Int64 => 64,
            _ => 0,
        };
    }

    public static bool IsBitVecScalarType(ITypeSymbol? type, OverflowMode overflowMode)
    {
        return GetBitVecWidth(type, overflowMode) > 0;
    }

    public static void ValidateBitVecIntegerType(ITypeSymbol? type, OverflowMode overflowMode)
    {
        if (overflowMode != OverflowMode.BitVec || type is null || type.TypeKind == TypeKind.Enum)
        {
            return;
        }

        if (IsIntegerSpecialType(type.SpecialType)
            && type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64))
        {
            throw new NotSupportedException(
                $"Integer type '{type.Name}' is incompatible with 'Overflow: bv'; only 'int' (32-bit) and 'long' (64-bit) are supported.");
        }
    }

    public static IReadOnlyList<StructMemberInfo> GetScalarMembers(ITypeSymbol type)
    {
        if (NullableSmtHelper.IsProvableNullable(type) && type is INamedTypeSymbol nullableNamed)
        {
            return NullableSmtHelper.GetNullableMembers(nullableNamed);
        }

        if (type is not INamedTypeSymbol named || !IsProvableCompositeType(named))
        {
            return [];
        }

        if (IsProvableReadOnlyStruct(named))
        {
            return CollectReadOnlyStructMembers(named);
        }

        return TryCollectCompositeScalarMembers(named, out List<StructMemberInfo> members) ? members : [];
    }

    private static List<StructMemberInfo> CollectReadOnlyStructMembers(INamedTypeSymbol named)
    {
        var members = new List<StructMemberInfo>();
        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, GetMethod: not null } prop
                && !prop.IsImplicitlyDeclared)
            {
                members.Add(new StructMemberInfo(prop.Name, prop.Type));
            }
        }

        if (members.Count > 0)
        {
            return members;
        }

        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: false } field && !field.IsImplicitlyDeclared)
            {
                members.Add(new StructMemberInfo(field.Name, field.Type));
            }
        }

        return members;
    }

    private static bool TryCollectCompositeScalarMembers(INamedTypeSymbol named, out List<StructMemberInfo> members)
    {
        members = [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var chain = new Stack<INamedTypeSymbol>();
        for (INamedTypeSymbol? cur = named; cur is not null && cur.SpecialType == SpecialType.None; cur = cur.BaseType)
        {
            chain.Push(cur);
        }

        while (chain.Count > 0)
        {
            INamedTypeSymbol cur = chain.Pop();
            foreach (ISymbol member in cur.GetMembers())
            {
                if (member.IsImplicitlyDeclared)
                {
                    continue;
                }

                if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, GetMethod: not null } prop)
                {
                    if (!IsSupportedCompositeScalarMember(prop.Type))
                    {
                        return false;
                    }

                    if (seen.Add(prop.Name))
                    {
                        members.Add(new StructMemberInfo(prop.Name, prop.Type));
                    }
                }
                else if (member is IFieldSymbol { IsStatic: false } field)
                {
                    if (!IsSupportedCompositeScalarMember(field.Type))
                    {
                        return false;
                    }

                    if (seen.Add(field.Name))
                    {
                        members.Add(new StructMemberInfo(field.Name, field.Type));
                    }
                }
            }
        }

        return true;
    }

    private static bool IsSupportedCompositeScalarMember(ITypeSymbol type)
    {
        return type.TypeKind == TypeKind.Enum
            || type.SpecialType is SpecialType.System_Boolean
                or SpecialType.System_Decimal
                or SpecialType.System_String
                or SpecialType.System_Char
            || IsIntegerSpecialType(type.SpecialType);
    }

    private static bool IsSystemNamespace(INamespaceSymbol? ns)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        INamespaceSymbol current = ns;
        while (current.ContainingNamespace is { IsGlobalNamespace: false } parent)
        {
            current = parent;
        }

        return string.Equals(current.Name, "System", StringComparison.Ordinal);
    }

    public static LoweredValue CreateParameterValue(string paramName, ITypeSymbol type)
    {
        if (!IsScalarizedType(type))
        {
            return LoweredValue.FromScalar(paramName);
        }

        ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (StructMemberInfo member in GetScalarMembers(type))
        {
            fields[member.Name] = $"{paramName}.{member.Name}";
        }

        return LoweredValue.FromStruct(fields.ToImmutable());
    }

    public static LoweredValue CreateDefaultValue(ITypeSymbol type, OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (NullableSmtHelper.IsAnyNullableType(type))
        {
            return NullableSmtHelper.CreateNullValue(type, overflowMode);
        }

        if (IsProvableCompositeType(type))
        {
            ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
            foreach (StructMemberInfo member in GetScalarMembers(type))
            {
                fields[member.Name] = DefaultScalarSmt(member.Type, overflowMode);
            }

            return LoweredValue.FromStruct(fields.ToImmutable());
        }

        return LoweredValue.FromScalar(DefaultScalarSmt(type, overflowMode));
    }

    public static LoweredValue? TryLowerCompositeExpression(
        IOperation expr,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        string pathCondition,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        return expr switch
        {
            IDefaultValueOperation defOp when defOp.Type is not null => CreateDefaultValue(defOp.Type, overflowMode),
            IObjectCreationOperation creation => LowerObjectCreation(creation, op => lowerExprWithPath(op, pathCondition), overflowMode),
            IWithOperation withOp => LowerWithExpression(withOp, op => lowerExprWithPath(op, pathCondition)),
            ITupleOperation tuple => LowerTuple(tuple, op => lowerExprWithPath(op, pathCondition)),
            ICoalesceOperation coalesce => NullableOpLowerer.LowerCoalesce(coalesce, lowerExprWithPath, pathCondition, overflowMode),
            ILiteralOperation lit when lit.ConstantValue.Value is null && lit.Type is { } litType && NullableSmtHelper.IsAnyNullableType(litType) =>
                NullableSmtHelper.CreateNullValue(litType, overflowMode),
            _ => null,
        };
    }

    public static LoweredValue LowerObjectCreation(
        IObjectCreationOperation creation,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (NullableSmtHelper.TryLowerObjectCreation(creation, lowerExpr, overflowMode) is LoweredValue nullableCreated)
        {
            return nullableCreated;
        }

        if (creation.Type is null || !IsProvableCompositeType(creation.Type))
        {
            throw new NotSupportedException($"Object creation of '{creation.Type?.ToDisplayString()}' is not supported in SMT.");
        }

        IReadOnlyList<StructMemberInfo> members = GetScalarMembers(creation.Type);
        ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (StructMemberInfo member in members)
        {
            fields[member.Name] = DefaultScalarSmt(member.Type, overflowMode);
        }

        foreach (IArgumentOperation arg in creation.Arguments)
        {
            string? paramName = arg.Parameter?.Name;
            if (paramName is null)
            {
                continue;
            }

            StructMemberInfo? matched = members.FirstOrDefault(
                m => string.Equals(m.Name, paramName, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                fields[matched.Name] = lowerExpr(arg.Value).RequireScalar();
            }
        }

        if (creation.Initializer is not null)
        {
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } propAssign)
                {
                    fields[propRef.Property.Name] = lowerExpr(propAssign.Value).RequireScalar();
                }
                else if (init is ISimpleAssignmentOperation { Target: IFieldReferenceOperation fieldRef } fieldAssign)
                {
                    fields[fieldRef.Field.Name] = lowerExpr(fieldAssign.Value).RequireScalar();
                }
            }
        }

        return LoweredValue.FromStruct(fields.ToImmutable());
    }

    public static LoweredValue LowerWithExpression(
        IWithOperation withOp,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (withOp.Type is null || !IsProvableCompositeType(withOp.Type))
        {
            throw new NotSupportedException($"'with' expression on '{withOp.Type?.ToDisplayString()}' is not supported in SMT.");
        }

        LoweredValue baseVal = lowerExpr(withOp.Operand);
        ImmutableDictionary<string, string>.Builder fields = baseVal.Fields.ToBuilder();
        foreach (IOperation init in withOp.Initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } propAssign)
            {
                fields[propRef.Property.Name] = lowerExpr(propAssign.Value).RequireScalar();
            }
            else if (init is ISimpleAssignmentOperation { Target: IFieldReferenceOperation fieldRef } fieldAssign)
            {
                fields[fieldRef.Field.Name] = lowerExpr(fieldAssign.Value).RequireScalar();
            }
        }

        return LoweredValue.FromStruct(fields.ToImmutable());
    }

    public static LoweredValue LowerTuple(
        ITupleOperation tuple,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        ImmutableDictionary<string, string>.Builder elements =
            ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < tuple.Elements.Length; i++)
        {
            elements[$"Item{i + 1}"] = lowerExpr(tuple.Elements[i]).RequireScalar();
        }

        return LoweredValue.FromStruct(elements.ToImmutable());
    }

    public static LoweredValue MergeConditional(string condition, LoweredValue whenTrue, LoweredValue whenFalse)
    {
        if (whenTrue.Scalar is not null && whenFalse.Scalar is not null)
        {
            return LoweredValue.FromScalar($"(ite {condition} {whenTrue.Scalar} {whenFalse.Scalar})");
        }

        ImmutableDictionary<string, string>.Builder merged = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach ((string fieldName, string trueTerm) in whenTrue.Fields)
        {
            if (whenFalse.Fields.TryGetValue(fieldName, out string? falseTerm))
            {
                merged[fieldName] = $"(ite {condition} {trueTerm} {falseTerm})";
            }
        }

        return LoweredValue.FromStruct(merged.ToImmutable());
    }

    public static string DefaultScalarSmt(ITypeSymbol type, OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (NullableSmtHelper.IsAnyNullableType(type))
        {
            throw new NotSupportedException($"Nullable type '{type.ToDisplayString()}' is not supported as a scalar in SMT.");
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return "0";
        }

        ValidateBitVecIntegerType(type, overflowMode);
        int bvWidth = GetBitVecWidth(type, overflowMode);
        if (bvWidth > 0)
        {
            return BitVecSmt.Zero(bvWidth);
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => "false",
            SpecialType.System_Decimal => "0.0",
            SpecialType.System_String => "\"\"",
            _ => "0",
        };
    }

    public static string ResolveScalarSort(
        ITypeSymbol type,
        string fallbackSpecTypeName,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return "Int";
        }

        ValidateBitVecIntegerType(type, overflowMode);
        int bvWidth = GetBitVecWidth(type, overflowMode);
        if (bvWidth > 0)
        {
            return BitVecSmt.SortName(bvWidth);
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => "Bool",
            SpecialType.System_Decimal => "Real",
            SpecialType.System_String => "String",
            SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Int16
                or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_UInt16
                or SpecialType.System_UInt32 or SpecialType.System_UInt64 or SpecialType.System_Char => "Int",
            _ => SmtEncoder.MapSort(fallbackSpecTypeName),
        };
    }

    private static bool IsIntegerSpecialType(SpecialType specialType)
    {
        return specialType is SpecialType.System_Int32
            or SpecialType.System_Int64
            or SpecialType.System_Int16
            or SpecialType.System_SByte
            or SpecialType.System_Byte
            or SpecialType.System_UInt16
            or SpecialType.System_UInt32
            or SpecialType.System_UInt64
            or SpecialType.System_Char;
    }
}
