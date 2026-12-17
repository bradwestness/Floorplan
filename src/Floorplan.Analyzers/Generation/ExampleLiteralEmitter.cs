using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Converts Markdown example table cell strings into strongly typed C# literal expressions
/// matching a target Roslyn <see cref="ITypeSymbol"/>.
/// </summary>
internal static class ExampleLiteralEmitter
{
    public static bool TryEmitLiteral(
        string raw,
        ITypeSymbol targetType,
        out string expression,
        out string? error,
        IReadOnlyDictionary<string, string>? constants = null)
    {
        string trimmed = UnwrapOuterBackticks(raw.Trim());
        error = null;

        if (targetType.IsRefLikeType)
        {
            expression = string.Empty;
            error = $"Ref-like type '{targetType.Name}' is not supported in generated xUnit example tests.";
            return false;
        }

        if (targetType is INamedTypeSymbol nullableNamed
            && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            if (string.Equals(trimmed, "null", StringComparison.Ordinal))
            {
                expression = "null";
                return true;
            }

            return TryEmitLiteral(trimmed, nullableNamed.TypeArguments[0], out expression, out error, constants);
        }

        if (constants is not null
            && targetType.TypeKind != TypeKind.Enum
            && constants.TryGetValue(trimmed, out string? constRaw))
        {
            trimmed = constRaw.Trim();
        }

        if (targetType.SpecialType == SpecialType.System_String)
        {
            return TryEmitString(trimmed, targetType, out expression, out error);
        }

        if (TryEmitPrimitive(trimmed, targetType, out expression))
        {
            return true;
        }

        if (targetType.TypeKind == TypeKind.Enum)
        {
            return TryEmitEnum(trimmed, targetType, out expression, out error);
        }

        if (targetType.IsValueType && targetType is INamedTypeSymbol structType)
        {
            return StructLiteralEmitter.TryEmitStruct(trimmed, structType, out expression, out error, constants);
        }

        expression = string.Empty;
        error = $"Unsupported example literal '{trimmed}' for type '{targetType.Name}'.";
        return false;
    }

    private static bool TryEmitPrimitive(string trimmed, ITypeSymbol targetType, out string expression)
    {
        expression = string.Empty;
        string num = trimmed.Replace("_", string.Empty);

        switch (targetType.SpecialType)
        {
            case SpecialType.System_Boolean:
                if (bool.TryParse(trimmed, out bool b))
                {
                    expression = b ? "true" : "false";
                    return true;
                }

                return false;

            case SpecialType.System_Int32:
                if (TryParseInt32(num, out int i))
                {
                    expression = i == int.MinValue ? "int.MinValue" : i.ToString(CultureInfo.InvariantCulture);
                    return true;
                }

                return false;

            case SpecialType.System_Int64:
                if (num.EndsWith("L", StringComparison.OrdinalIgnoreCase))
                {
                    num = num.Substring(0, num.Length - 1);
                }

                if (TryParseInt64(num, out long l))
                {
                    expression = l == long.MinValue ? "long.MinValue" : l.ToString(CultureInfo.InvariantCulture) + "L";
                    return true;
                }

                return false;

            case SpecialType.System_Decimal:
                if (num.EndsWith("m", StringComparison.OrdinalIgnoreCase))
                {
                    num = num.Substring(0, num.Length - 1);
                }

                if (decimal.TryParse(num, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d))
                {
                    expression = d.ToString(CultureInfo.InvariantCulture) + "m";
                    return true;
                }

                return false;

            case SpecialType.System_Char:
                if (TryParseChar(trimmed, out char ch))
                {
                    expression = SymbolDisplay.FormatLiteral(ch, quote: true);
                    return true;
                }

                return false;

            default:
                return TryEmitOtherInteger(num, targetType.SpecialType, out expression);
        }
    }

    private static bool TryEmitOtherInteger(string num, SpecialType specialType, out string expression)
    {
        expression = string.Empty;
        switch (specialType)
        {
            case SpecialType.System_Byte:
                if (TryParseUInt64(num, out ulong rawU8) && rawU8 <= byte.MaxValue)
                {
                    expression = $"(byte){rawU8.ToString(CultureInfo.InvariantCulture)}";
                    return true;
                }

                return false;
            case SpecialType.System_SByte:
                if (TryParseInt64(num, out long rawI8) && rawI8 is >= sbyte.MinValue and <= sbyte.MaxValue)
                {
                    expression = $"(sbyte)({rawI8.ToString(CultureInfo.InvariantCulture)})";
                    return true;
                }

                return false;
            case SpecialType.System_Int16:
                if (TryParseInt64(num, out long rawI16) && rawI16 is >= short.MinValue and <= short.MaxValue)
                {
                    expression = $"(short)({rawI16.ToString(CultureInfo.InvariantCulture)})";
                    return true;
                }

                return false;
            case SpecialType.System_UInt16:
                if (TryParseUInt64(num, out ulong rawU16) && rawU16 <= ushort.MaxValue)
                {
                    expression = $"(ushort){rawU16.ToString(CultureInfo.InvariantCulture)}";
                    return true;
                }

                return false;
            case SpecialType.System_UInt32:
                if (TryParseUInt64(num, out ulong rawU32) && rawU32 <= uint.MaxValue)
                {
                    expression = rawU32.ToString(CultureInfo.InvariantCulture) + "u";
                    return true;
                }

                return false;
            case SpecialType.System_UInt64:
                if (TryParseUInt64(num, out ulong u64))
                {
                    expression = u64.ToString(CultureInfo.InvariantCulture) + "ul";
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static string UnwrapOuterBackticks(string trimmed)
    {
        if (trimmed.Length >= 2 && trimmed[0] == '`' && trimmed[trimmed.Length - 1] == '`')
        {
            string inner = trimmed.Substring(1, trimmed.Length - 2);
            if (inner.IndexOf('`') < 0)
            {
                return inner.Trim();
            }
        }

        return trimmed;
    }

    private static bool TryParseInt32(string num, out int value)
    {
        if (num.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(num.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        return int.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseInt64(string num, out long value)
    {
        if (num.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return long.TryParse(num.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        return long.TryParse(num, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseUInt64(string num, out ulong value)
    {
        if (num.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(num.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }

        return ulong.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseChar(string trimmed, out char value)
    {
        if (trimmed.Length == 1)
        {
            value = trimmed[0];
            return true;
        }

        if (trimmed.Length >= 3 && trimmed[0] == '\'' && trimmed[trimmed.Length - 1] == '\'')
        {
            string body = trimmed.Substring(1, trimmed.Length - 2);
            if (body.Length == 1 && body[0] == '\'')
            {
                value = default;
                return false;
            }

            if (TryUnescape(body, out string inner) && inner.Length == 1)
            {
                value = inner[0];
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryEmitString(string trimmed, ITypeSymbol targetType, out string expression, out string? error)
    {
        error = null;
        if (string.Equals(trimmed, "null", StringComparison.Ordinal)
            && targetType.NullableAnnotation == NullableAnnotation.Annotated)
        {
            expression = "null";
            return true;
        }

        if (trimmed.Length >= 2 && trimmed[0] is '"' or '\'')
        {
            char quote = trimmed[0];
            if (trimmed[trimmed.Length - 1] != quote || IsEscapedQuoteAt(trimmed, trimmed.Length - 1))
            {
                expression = string.Empty;
                error = $"Unterminated string literal '{trimmed}'.";
                return false;
            }

            if (!TryUnescape(trimmed.Substring(1, trimmed.Length - 2), out string decoded))
            {
                expression = string.Empty;
                error = $"Invalid escape sequence in string literal '{trimmed}'.";
                return false;
            }

            expression = SymbolDisplay.FormatLiteral(decoded, quote: true);
            return true;
        }

        expression = SymbolDisplay.FormatLiteral(trimmed, quote: true);
        return true;
    }

    private static bool TryEmitEnum(string trimmed, ITypeSymbol enumType, out string expression, out string? error)
    {
        int dot = trimmed.LastIndexOf('.');
        string memberName = trimmed;
        if (dot >= 0)
        {
            string qualifier = trimmed.Substring(0, dot);
            if (qualifier.Length == 0 || !QualifierMatchesEnum(qualifier, enumType))
            {
                expression = string.Empty;
                error = $"Enum qualifier '{qualifier}' does not match '{enumType.Name}'.";
                return false;
            }

            memberName = trimmed.Substring(dot + 1);
        }

        string fullType = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        foreach (ISymbol member in enumType.GetMembers(memberName))
        {
            if (member is IFieldSymbol field && field.HasConstantValue)
            {
                expression = $"{fullType}.{GuardTypeHelper.FormatIdentifier(field.Name)}";
                error = null;
                return true;
            }
        }

        if (dot < 0
            && enumType is INamedTypeSymbol namedEnum
            && namedEnum.EnumUnderlyingType is not null
            && TryEmitPrimitive(trimmed, namedEnum.EnumUnderlyingType, out string numericExpr))
        {
            expression = $"(({fullType})({numericExpr}))";
            error = null;
            return true;
        }

        expression = string.Empty;
        error = $"Enum member '{trimmed}' not found on '{enumType.Name}'.";
        return false;
    }

    private static bool QualifierMatchesEnum(string qualifier, ITypeSymbol enumType)
    {
        if (string.Equals(qualifier, enumType.Name, StringComparison.Ordinal))
        {
            return true;
        }

        string fullDisplay = enumType.ToDisplayString();
        return string.Equals(qualifier, fullDisplay, StringComparison.Ordinal)
            || fullDisplay.EndsWith("." + qualifier, StringComparison.Ordinal);
    }

    private static bool IsEscapedQuoteAt(string text, int index)
    {
        int slashes = 0;
        for (int i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return (slashes & 1) == 1;
    }

    private static bool TryUnescape(string text, out string decoded)
    {
        try
        {
            var sb = new StringBuilder(text.Length);
            int i = 0;
            while (i < text.Length)
            {
                sb.Append(GuardExprTokenizer.ReadEscapedChar(text, ref i));
            }

            decoded = sb.ToString();
            return true;
        }
        catch (FormatException)
        {
            decoded = string.Empty;
            return false;
        }
    }
}
