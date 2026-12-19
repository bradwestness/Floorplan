using System.Globalization;
using System.Reflection;
using System.Text;
using Floorplan.Spec;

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
        bool isNullableReference = false,
        string? specDirectory = null,
        bool isRawFence = false)
    {
        if (isRawFence && TryParseRawFence(raw, targetType, out object? fenceValue))
        {
            return fenceValue;
        }

        string trimmed = UnwrapOuterBackticks(raw.Trim());
        if (TryLoadAtFile(trimmed, targetType, specDirectory, out object? fileValue))
        {
            return fileValue;
        }

        if (targetType == typeof(void) && string.Equals(trimmed, "unit", StringComparison.Ordinal))
        {
            return null;
        }

        Type? nullableUnderlying = Nullable.GetUnderlyingType(targetType);
        if (nullableUnderlying is not null)
        {
            return string.Equals(trimmed, "null", StringComparison.Ordinal)
                ? null
                : ParseValue(trimmed, nullableUnderlying, constants, false, specDirectory);
        }

        if (!targetType.IsEnum && constants.TryGetValue(trimmed, out string? constRaw))
        {
            trimmed = constRaw.Trim();
        }

        if (targetType == typeof(string))
        {
            return ParseString(trimmed, isNullableReference);
        }

        if (TryParseByteSequence(trimmed, targetType, isNullableReference, out object? byteSeq))
        {
            return byteSeq;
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

    private static bool TryParseRawFence(string raw, Type targetType, out object? value)
    {
        if (targetType == typeof(string))
        {
            value = raw;
            return true;
        }

        if (targetType == typeof(byte[]) || targetType == typeof(ReadOnlySpan<byte>))
        {
            value = Encoding.UTF8.GetBytes(raw);
            return true;
        }

        if (targetType == typeof(ReadOnlyMemory<byte>))
        {
            value = new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(raw));
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryParseByteSequence(string trimmed, Type targetType, bool isNullableReference, out object? value)
    {
        if (targetType == typeof(byte[]) || targetType == typeof(ReadOnlySpan<byte>))
        {
            value = ParseBytes(trimmed, isNullableReference);
            return true;
        }

        if (targetType == typeof(ReadOnlyMemory<byte>))
        {
            byte[]? parsedBytes = ParseBytes(trimmed, isNullableReference: false);
            value = new ReadOnlyMemory<byte>(parsedBytes ?? []);
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryLoadAtFile(string trimmed, Type targetType, string? specDirectory, out object? value)
    {
        value = null;
        if (!trimmed.StartsWith("@file(", StringComparison.Ordinal) || !trimmed.EndsWith(')'))
        {
            return false;
        }

        string inner = trimmed[6..^1].Trim();
        if (inner.Length < 2 || inner[0] != '"' || inner[^1] != '"')
        {
            throw new FormatException($"Invalid '@file(...)' fixture reference '{trimmed}'.");
        }

        string relPath = inner[1..^1];
        if (!SpecTextHelper.IsSafeRelativePath(relPath, allowParentTraversal: false))
        {
            throw new FormatException($"Unsafe '@file(\"{relPath}\")' fixture path.");
        }

        if (string.IsNullOrWhiteSpace(specDirectory))
        {
            throw new InvalidOperationException($"Cannot resolve '@file(\"{relPath}\")' without a specification directory.");
        }

        string fullBase = Path.GetFullPath(specDirectory);
        string candidate = Path.GetFullPath(Path.Combine(fullBase, relPath));
        if (!SpecDiscovery.IsPathWithinDirectory(candidate, fullBase))
        {
            throw new FormatException($"Fixture path '@file(\"{relPath}\")' escapes specification directory.");
        }

        if (!File.Exists(candidate))
        {
            throw new FormatException($"Fixture file '{relPath}' was not found.");
        }

        string? realBase = FederationVerifier.ResolveRealPath(fullBase);
        string? realCandidate = FederationVerifier.ResolveRealPath(candidate);
        if (realBase is null || realCandidate is null || !SpecDiscovery.IsPathWithinDirectory(realCandidate, realBase))
        {
            throw new FormatException($"Fixture path '@file(\"{relPath}\")' escapes specification directory via symbolic link.");
        }

        if (targetType == typeof(byte[]) || targetType == typeof(ReadOnlySpan<byte>))
        {
            value = File.ReadAllBytes(realCandidate);
            return true;
        }

        if (targetType == typeof(ReadOnlyMemory<byte>))
        {
            value = new ReadOnlyMemory<byte>(File.ReadAllBytes(realCandidate));
            return true;
        }

        if (targetType == typeof(string))
        {
            value = File.ReadAllText(realCandidate, Encoding.UTF8);
            return true;
        }

        throw new NotSupportedException($"'@file(...)' fixtures are only supported for 'string', 'byte[]', 'ReadOnlyMemory<byte>', and 'ReadOnlySpan<byte>' targets (got '{targetType.Name}').");
    }

    private static byte[]? ParseBytes(string trimmed, bool isNullableReference)
    {
        if (isNullableReference && string.Equals(trimmed, "null", StringComparison.Ordinal))
        {
            return null;
        }

        if (trimmed.Length >= 3 && trimmed[0] == 'b' && trimmed[1] is '"' or '\'')
        {
            char quote = trimmed[1];
            if (trimmed[^1] != quote || SpecTextHelper.IsEscapedAt(trimmed, trimmed.Length - 1))
            {
                throw new FormatException($"Unterminated byte literal '{trimmed}'.");
            }

            return Encoding.UTF8.GetBytes(SpecTextHelper.Unescape(trimmed[2..^1]));
        }

        string? text = ParseString(trimmed, isNullableReference);
        return text is null ? null : Encoding.UTF8.GetBytes(text);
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

        if (trimmed.Length >= 2 && trimmed[0] is '"' or '\'')
        {
            char quote = trimmed[0];
            if (trimmed[^1] != quote || SpecTextHelper.IsEscapedAt(trimmed, trimmed.Length - 1))
            {
                throw new FormatException($"Unterminated string literal '{trimmed}'.");
            }

            return SpecTextHelper.Unescape(trimmed[1..^1]);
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

            string decoded = SpecTextHelper.Unescape(body);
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
