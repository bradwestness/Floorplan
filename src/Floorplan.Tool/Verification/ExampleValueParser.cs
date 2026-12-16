using System.Globalization;
using System.Reflection;
using System.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Parses Markdown example table scalar, enum, string, and nullable values into typed .NET runtime objects
/// with parity to <c>ExampleLiteralEmitter</c>.
/// </summary>
internal static class ExampleValueParser
{
    public static object? ParseValue(
        string raw,
        Type targetType,
        Dictionary<string, string> constants,
        bool isNullableReference = false)
    {
        string trimmed = UnwrapOuterBackticks(raw.Trim());
        Type? nullableUnderlying = Nullable.GetUnderlyingType(targetType);
        if (nullableUnderlying is not null)
        {
            return string.Equals(trimmed, "null", StringComparison.Ordinal)
                ? null
                : ParseValue(trimmed, nullableUnderlying, constants);
        }

        if (!targetType.IsEnum && constants.TryGetValue(trimmed, out string? constRaw))
        {
            trimmed = constRaw.Trim();
        }

        if (targetType == typeof(string))
        {
            return ParseString(trimmed, isNullableReference);
        }

        if (targetType.IsEnum)
        {
            return ParseEnum(trimmed, targetType);
        }

        if (TryParsePrimitive(trimmed, targetType, out object? primitive))
        {
            return primitive;
        }

        if (targetType.IsValueType && !targetType.IsPrimitive)
        {
            return ExampleStructParser.ParseStructValue(trimmed, targetType, constants);
        }

        throw new NotSupportedException($"Example table value parsing for type '{targetType.Name}' is not supported.");
    }

    internal static bool IsNullableParam(ParameterInfo parameter)
    {
        if (parameter.ParameterType.IsValueType)
        {
            return false;
        }

        NullabilityInfo info = new NullabilityInfoContext().Create(parameter);
        return info.ReadState == NullabilityState.Nullable;
    }

    internal static bool IsNullableProperty(PropertyInfo prop)
    {
        if (prop.PropertyType.IsValueType)
        {
            return false;
        }

        NullabilityInfo info = new NullabilityInfoContext().Create(prop);
        return info.WriteState == NullabilityState.Nullable;
    }

    internal static bool IsNullableField(FieldInfo field)
    {
        if (field.FieldType.IsValueType)
        {
            return false;
        }

        NullabilityInfo info = new NullabilityInfoContext().Create(field);
        return info.WriteState == NullabilityState.Nullable;
    }

    private static bool TryParsePrimitive(string trimmed, Type targetType, out object? value)
    {
        if (targetType == typeof(bool))
        {
            value = bool.Parse(trimmed);
            return true;
        }

        if (targetType == typeof(char))
        {
            value = ParseChar(trimmed);
            return true;
        }

        string numeric = trimmed.Replace("_", string.Empty, StringComparison.Ordinal);
        if (targetType == typeof(decimal))
        {
            string decText = numeric.EndsWith('m') || numeric.EndsWith('M') ? numeric[..^1] : numeric;
            value = decimal.Parse(decText, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            return true;
        }

        return TryParseInteger(numeric, targetType, out value);
    }

    private static bool TryParseInteger(string numeric, Type targetType, out object? value)
    {
        if (targetType == typeof(int))
        {
            value = ParseInt32(numeric);
            return true;
        }

        if (targetType == typeof(long))
        {
            string text = numeric.EndsWith('L') || numeric.EndsWith('l') ? numeric[..^1] : numeric;
            value = ParseInt64(text);
            return true;
        }

        if (targetType == typeof(byte))
        {
            value = checked((byte)ParseUInt64(numeric));
            return true;
        }

        if (targetType == typeof(sbyte))
        {
            value = checked((sbyte)ParseInt64(numeric));
            return true;
        }

        if (targetType == typeof(short))
        {
            value = checked((short)ParseInt64(numeric));
            return true;
        }

        if (targetType == typeof(ushort))
        {
            value = checked((ushort)ParseUInt64(numeric));
            return true;
        }

        if (targetType == typeof(uint))
        {
            value = checked((uint)ParseUInt64(numeric));
            return true;
        }

        if (targetType == typeof(ulong))
        {
            value = ParseUInt64(numeric);
            return true;
        }

        value = null;
        return false;
    }

    private static string? ParseString(string trimmed, bool isNullableReference)
    {
        if (isNullableReference && string.Equals(trimmed, "null", StringComparison.Ordinal))
        {
            return null;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '"')
        {
            if (trimmed[^1] != '"' || IsEscapedQuoteAt(trimmed, trimmed.Length - 1))
            {
                throw new FormatException($"Unterminated string literal '{trimmed}'.");
            }

            return Unescape(trimmed[1..^1]);
        }

        return trimmed;
    }

    private static char ParseChar(string trimmed)
    {
        if (trimmed.Length == 1)
        {
            return trimmed[0];
        }

        if (trimmed.Length >= 3 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            string body = trimmed[1..^1];
            if (body.Length == 1 && body[0] == '\'')
            {
                throw new FormatException($"Invalid char literal '{trimmed}'.");
            }

            string decoded = Unescape(body);
            if (decoded.Length == 1)
            {
                return decoded[0];
            }
        }

        throw new FormatException($"Invalid char literal '{trimmed}'.");
    }

    private static object ParseEnum(string trimmed, Type enumType)
    {
        if (trimmed.Contains(',', StringComparison.Ordinal))
        {
            throw new FormatException($"Unsupported composite enum value '{trimmed}' for '{enumType.Name}'.");
        }

        int dot = trimmed.LastIndexOf('.');
        string memberName = trimmed;
        if (dot >= 0)
        {
            string qualifier = trimmed[..dot];
            string fullName = (enumType.FullName ?? enumType.Name).Replace('+', '.');
            bool validQualifier = qualifier.Length > 0
                && (string.Equals(qualifier, enumType.Name, StringComparison.Ordinal)
                    || string.Equals(qualifier, fullName, StringComparison.Ordinal)
                    || fullName.EndsWith("." + qualifier, StringComparison.Ordinal));
            if (!validQualifier)
            {
                throw new FormatException($"Enum qualifier '{qualifier}' does not match '{enumType.Name}'.");
            }

            memberName = trimmed[(dot + 1)..];
        }

        return Enum.Parse(enumType, memberName, ignoreCase: false);
    }

    private static string UnwrapOuterBackticks(string trimmed)
    {
        if (trimmed.Length >= 2 && trimmed[0] == '`' && trimmed[^1] == '`')
        {
            string inner = trimmed[1..^1];
            if (!inner.Contains('`', StringComparison.Ordinal))
            {
                return inner.Trim();
            }
        }

        return trimmed;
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

    private static string Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i++];
            if (ch != '\\')
            {
                sb.Append(ch);
                continue;
            }

            if (i >= text.Length)
            {
                throw new FormatException("Trailing backslash in literal.");
            }

            char esc = text[i++];
            sb.Append(esc switch
            {
                '\\' => '\\',
                '"' => '"',
                '\'' => '\'',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                '0' => '\0',
                'u' => ReadUnicodeEscape(text, ref i),
                _ => throw new FormatException($"Unsupported escape sequence '\\{esc}'."),
            });
        }

        return sb.ToString();
    }

    private static char ReadUnicodeEscape(string text, ref int index)
    {
        if (index + 4 > text.Length)
        {
            throw new FormatException("Incomplete \\uXXXX escape sequence.");
        }

        string hex = text.Substring(index, 4);
        index += 4;
        return checked((char)ushort.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
    }

    private static int ParseInt32(string numeric)
    {
        if (numeric.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.Parse(numeric[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return int.Parse(numeric, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    private static long ParseInt64(string numeric)
    {
        if (numeric.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return long.Parse(numeric[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return long.Parse(numeric, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    private static ulong ParseUInt64(string numeric)
    {
        if (numeric.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.Parse(numeric[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        }

        return ulong.Parse(numeric, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}
