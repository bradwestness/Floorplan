using System.Collections.Immutable;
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
    public static bool IsProvableReadOnlyStruct(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || !named.IsValueType || !named.IsReadOnly)
        {
            return false;
        }

        return named.SpecialType == SpecialType.None && named.TypeKind == TypeKind.Struct;
    }

    public static IReadOnlyList<StructMemberInfo> GetScalarMembers(ITypeSymbol type)
    {
        if (!IsProvableReadOnlyStruct(type) || type is not INamedTypeSymbol named)
        {
            return [];
        }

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

    public static LoweredValue CreateParameterValue(string paramName, ITypeSymbol type)
    {
        if (!IsProvableReadOnlyStruct(type))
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

    public static LoweredValue CreateDefaultValue(ITypeSymbol type)
    {
        if (IsProvableReadOnlyStruct(type))
        {
            ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
            foreach (StructMemberInfo member in GetScalarMembers(type))
            {
                fields[member.Name] = DefaultScalarSmt(member.Type);
            }

            return LoweredValue.FromStruct(fields.ToImmutable());
        }

        return LoweredValue.FromScalar(DefaultScalarSmt(type));
    }

    public static LoweredValue? TryLowerCompositeExpression(
        IOperation expr,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        return expr switch
        {
            IDefaultValueOperation defOp when defOp.Type is not null => CreateDefaultValue(defOp.Type),
            IObjectCreationOperation creation => LowerObjectCreation(creation, lowerExpr),
            ITupleOperation tuple => LowerTuple(tuple, lowerExpr),
            _ => null,
        };
    }

    public static LoweredValue LowerObjectCreation(
        IObjectCreationOperation creation,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (creation.Type is null || !IsProvableReadOnlyStruct(creation.Type))
        {
            throw new NotSupportedException($"Object creation of '{creation.Type?.ToDisplayString()}' is not supported in SMT.");
        }

        IReadOnlyList<StructMemberInfo> members = GetScalarMembers(creation.Type);
        ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (StructMemberInfo member in members)
        {
            fields[member.Name] = DefaultScalarSmt(member.Type);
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
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
                {
                    fields[propRef.Property.Name] = lowerExpr(assign.Value).RequireScalar();
                }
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

    public static string DefaultScalarSmt(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return "0";
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => "false",
            SpecialType.System_Decimal => "0.0",
            SpecialType.System_String => "\"\"",
            _ => "0",
        };
    }

    public static string ResolveScalarSort(ITypeSymbol type, string fallbackSpecTypeName)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return "Int";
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
}
