using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Analyzers.Generation;

internal enum GuardExprKind
{
    Bool,
    Numeric,
    String,
    Char,
    Enum,
    Null,
    Other,
}

/// <summary>
/// Roslyn symbol resolution, type classification, and integer literal helpers for <see cref="GuardExprLowerer"/>.
/// </summary>
internal static class GuardTypeHelper
{
    public static string FormatIdentifier(string name)
    {
        return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None
            ? "@" + name
            : name;
    }

    public static bool IsNullableValueType(ITypeSymbol? type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 };
    }

    public static void ValidateSupportedType(ITypeSymbol type, string name)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable)
        {
            ValidateSupportedType(nullable.TypeArguments[0], name);
            return;
        }

        if (type.SpecialType is SpecialType.System_Single or SpecialType.System_Double)
        {
            throw new InvalidOperationException($"Floating-point type on '{name}' is not supported in Given clauses.");
        }
    }

    public static GuardExprKind ClassifyType(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return GuardExprKind.Enum;
        }

        return type.SpecialType switch
        {
            SpecialType.System_Boolean => GuardExprKind.Bool,
            SpecialType.System_String => GuardExprKind.String,
            SpecialType.System_Char => GuardExprKind.Char,
            SpecialType.System_Byte
            or SpecialType.System_SByte
            or SpecialType.System_Int16
            or SpecialType.System_UInt16
            or SpecialType.System_Int32
            or SpecialType.System_UInt32
            or SpecialType.System_Int64
            or SpecialType.System_UInt64
            or SpecialType.System_Decimal => GuardExprKind.Numeric,
            _ => GuardExprKind.Other,
        };
    }

    public static bool TryResolveQualifiedEnum(
        string typeName,
        string memberName,
        ITypeSymbol? expectedEnumType,
        IEnumerable<IParameterSymbol> parameters,
        out string resolved,
        out ITypeSymbol? resolvedType)
    {
        if (expectedEnumType is not null
            && string.Equals(expectedEnumType.Name, typeName, StringComparison.Ordinal)
            && TryResolveEnumMember(expectedEnumType, memberName, out resolved))
        {
            resolvedType = expectedEnumType;
            return true;
        }

        foreach (IParameterSymbol param in parameters)
        {
            if (param.Type.TypeKind == TypeKind.Enum
                && string.Equals(param.Type.Name, typeName, StringComparison.Ordinal)
                && TryResolveEnumMember(param.Type, memberName, out resolved))
            {
                resolvedType = param.Type;
                return true;
            }
        }

        resolved = string.Empty;
        resolvedType = null;
        return false;
    }

    public static bool TryResolveEnumMember(ITypeSymbol enumType, string memberName, out string resolved)
    {
        foreach (ISymbol member in enumType.GetMembers(memberName))
        {
            if (member is IFieldSymbol field && field.HasConstantValue)
            {
                string fullType = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                resolved = $"{fullType}.{FormatIdentifier(field.Name)}";
                return true;
            }
        }

        resolved = string.Empty;
        return false;
    }

    public static ISymbol? FindAccessibleMember(Compilation compilation, ITypeSymbol type, string name)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            ISymbol? found = FindDirectAccessibleMember(compilation, current, name);
            if (found is not null)
            {
                return found;
            }
        }

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            ISymbol? found = FindDirectAccessibleMember(compilation, iface, name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static string FormatIntLiteral(string rawDigits, bool isNegated)
    {
        if (isNegated)
        {
            if (string.Equals(rawDigits, "9223372036854775808", StringComparison.Ordinal))
            {
                return "long.MinValue";
            }

            if (string.Equals(rawDigits, "2147483648", StringComparison.Ordinal))
            {
                return "int.MinValue";
            }

            if (int.TryParse("-" + rawDigits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int negInt))
            {
                return $"({negInt.ToString(CultureInfo.InvariantCulture)})";
            }

            if (long.TryParse("-" + rawDigits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long negLong))
            {
                return $"({negLong.ToString(CultureInfo.InvariantCulture)}L)";
            }

            throw new InvalidOperationException($"Integer literal '-{rawDigits}' is outside Int64 range in Given clause.");
        }

        if (int.TryParse(rawDigits, NumberStyles.None, CultureInfo.InvariantCulture, out int posInt))
        {
            return posInt.ToString(CultureInfo.InvariantCulture);
        }

        if (long.TryParse(rawDigits, NumberStyles.None, CultureInfo.InvariantCulture, out long posLong))
        {
            return posLong.ToString(CultureInfo.InvariantCulture) + "L";
        }

        throw new InvalidOperationException($"Integer literal '{rawDigits}' is outside Int64 range in Given clause.");
    }

    public static string MapBinaryOperator(GuardBinaryOp op)
    {
        return op switch
        {
            GuardBinaryOp.Add => "+",
            GuardBinaryOp.Subtract => "-",
            GuardBinaryOp.Multiply => "*",
            GuardBinaryOp.Divide => "/",
            GuardBinaryOp.Modulo => "%",
            GuardBinaryOp.Equal => "==",
            GuardBinaryOp.NotEqual => "!=",
            GuardBinaryOp.LessThan => "<",
            GuardBinaryOp.LessOrEqual => "<=",
            GuardBinaryOp.GreaterThan => ">",
            GuardBinaryOp.GreaterOrEqual => ">=",
            GuardBinaryOp.And => "&&",
            GuardBinaryOp.Or => "||",
            _ => throw new InvalidOperationException($"Unsupported binary operator '{op}' in Given clause."),
        };
    }

    private static ISymbol? FindDirectAccessibleMember(Compilation compilation, ITypeSymbol type, string name)
    {
        foreach (ISymbol member in type.GetMembers(name))
        {
            if (member.IsStatic)
            {
                continue;
            }

            if (member is IPropertySymbol prop
                && prop.GetMethod is not null
                && compilation.IsSymbolAccessibleWithin(prop, compilation.Assembly)
                && compilation.IsSymbolAccessibleWithin(prop.GetMethod, compilation.Assembly))
            {
                return prop;
            }

            if (member is IFieldSymbol field
                && compilation.IsSymbolAccessibleWithin(field, compilation.Assembly))
            {
                return field;
            }
        }

        return null;
    }
}
