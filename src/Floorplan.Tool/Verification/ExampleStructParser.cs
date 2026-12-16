using System.Reflection;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Parses positional, named, <c>default</c>, and object-initializer struct literals inside
/// Markdown example tables with parity to <c>StructLiteralEmitter</c>.
/// </summary>
internal static class ExampleStructParser
{
    public static object ParseStructValue(string raw, Type structType, Dictionary<string, string> constants)
    {
        if (string.Equals(raw, "default", StringComparison.Ordinal))
        {
            return Activator.CreateInstance(structType)
                ?? throw new FormatException($"Could not create default instance of '{structType.Name}'.");
        }

        int delimiterIndex = FindOuterStructDelimiter(raw);
        if (delimiterIndex >= 0)
        {
            char open = raw[delimiterIndex];
            char expectedClose = open == '(' ? ')' : '}';
            if (raw[^1] == expectedClose)
            {
                string inner = raw[(delimiterIndex + 1)..^1];
                return open == '('
                    ? ParsePositionalStruct(structType, SplitTopLevelArgs(inner), constants)
                    : ParseNamedStruct(structType, inner, constants);
            }
        }

        throw new FormatException($"Could not parse struct literal '{raw}' for type '{structType.Name}'.");
    }

    private static object ParsePositionalStruct(Type structType, List<string> parts, Dictionary<string, string> constants)
    {
        Exception? lastError = null;
        foreach (ConstructorInfo ctor in structType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            ParameterInfo[] ctorParams = ctor.GetParameters();
            if (ctorParams.Length != parts.Count)
            {
                continue;
            }

            try
            {
                object?[] ctorArgs = new object?[ctorParams.Length];
                for (int i = 0; i < ctorParams.Length; i++)
                {
                    bool nullable = ExampleValueParser.IsNullableParam(ctorParams[i]);
                    ctorArgs[i] = ExampleValueParser.ParseValue(parts[i], ctorParams[i].ParameterType, constants, nullable);
                }

                return ctor.Invoke(ctorArgs);
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
            {
                lastError = ex;
            }
        }

        if (lastError is not null)
        {
            throw new FormatException($"Could not construct '{structType.Name}': {lastError.Message}", lastError);
        }

        throw new FormatException($"No public constructor on '{structType.Name}' accepts {parts.Count} argument(s).");
    }

    private static object ParseNamedStruct(Type structType, string inner, Dictionary<string, string> constants)
    {
        var namedValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in SplitTopLevelArgs(inner))
        {
            int colon = FindTopLevelColon(entry);
            if (colon <= 0 || colon >= entry.Length - 1)
            {
                throw new FormatException($"Malformed named struct entry '{entry}'. Expected 'Field: value'.");
            }

            string key = entry[..colon].Trim();
            string val = entry[(colon + 1)..].Trim();
            if (!namedValues.TryAdd(key, val))
            {
                throw new FormatException($"Duplicate field '{key}' in struct literal.");
            }
        }

        if (TryInvokeNamedConstructor(structType, namedValues, constants, out object? constructed, out Exception? ctorError) && constructed is not null)
        {
            return constructed;
        }

        try
        {
            return CreateViaObjectInitializer(structType, namedValues, constants);
        }
        catch (FormatException) when (ctorError is not null)
        {
            throw new FormatException($"Could not construct '{structType.Name}': {ctorError.Message}", ctorError);
        }
    }

    private static bool TryInvokeNamedConstructor(
        Type structType,
        Dictionary<string, string> namedValues,
        Dictionary<string, string> constants,
        out object? constructed,
        out Exception? lastError)
    {
        lastError = null;
        foreach (ConstructorInfo ctor in structType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            ParameterInfo[] ctorParams = ctor.GetParameters();
            if (ctorParams.Length != namedValues.Count)
            {
                continue;
            }

            try
            {
                object?[] ctorArgs = new object?[ctorParams.Length];
                bool allFound = true;
                for (int i = 0; i < ctorParams.Length; i++)
                {
                    string key = ctorParams[i].Name ?? string.Empty;
                    if (!namedValues.TryGetValue(key, out string? rawField))
                    {
                        allFound = false;
                        break;
                    }

                    bool nullable = ExampleValueParser.IsNullableParam(ctorParams[i]);
                    ctorArgs[i] = ExampleValueParser.ParseValue(rawField, ctorParams[i].ParameterType, constants, nullable);
                }

                if (allFound)
                {
                    constructed = ctor.Invoke(ctorArgs);
                    return true;
                }
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
            {
                lastError = ex;
            }
        }

        constructed = null;
        return false;
    }

    private static object CreateViaObjectInitializer(
        Type structType,
        Dictionary<string, string> namedValues,
        Dictionary<string, string> constants)
    {
        object instance = Activator.CreateInstance(structType)
            ?? throw new FormatException($"Could not create instance of '{structType.Name}'.");

        foreach (KeyValuePair<string, string> kvp in namedValues)
        {
            PropertyInfo? prop = structType.GetProperty(kvp.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is not null && prop.CanWrite && prop.SetMethod is { IsPublic: true })
            {
                bool nullable = ExampleValueParser.IsNullableProperty(prop);
                prop.SetValue(instance, ExampleValueParser.ParseValue(kvp.Value, prop.PropertyType, constants, nullable));
                continue;
            }

            FieldInfo? field = structType.GetField(kvp.Key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field is not null && !field.IsInitOnly && !field.IsLiteral)
            {
                bool nullable = ExampleValueParser.IsNullableField(field);
                field.SetValue(instance, ExampleValueParser.ParseValue(kvp.Value, field.FieldType, constants, nullable));
                continue;
            }

            throw new FormatException($"No public constructor or writable member '{kvp.Key}' found on '{structType.Name}'.");
        }

        return instance;
    }

    private static int FindOuterStructDelimiter(string trimmed)
    {
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (ch is '(' or '{')
            {
                return i;
            }

            if (ch is '"' or '\'')
            {
                return -1;
            }
        }

        return -1;
    }

    private static int FindTopLevelColon(string entry)
    {
        bool inDouble = false;
        bool inSingle = false;
        bool escaped = false;
        int depth = 0;

        for (int i = 0; i < entry.Length; i++)
        {
            char ch = entry[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (ch == '\\' && (inDouble || inSingle))
            {
                escaped = true;
                continue;
            }

            if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (!inDouble && !inSingle)
            {
                if (ch is '(' or '{')
                {
                    depth++;
                }
                else if (ch is ')' or '}')
                {
                    depth--;
                }
                else if (ch == ':' && depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static List<string> SplitTopLevelArgs(string text)
    {
        var items = new List<string>();
        int start = 0;
        int depth = 0;
        bool inDouble = false;
        bool inSingle = false;
        bool escaped = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (ch == '\\' && (inDouble || inSingle))
            {
                escaped = true;
                continue;
            }

            if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
            }
            else if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
            }
            else if (!inDouble && !inSingle)
            {
                if (ch is '(' or '{')
                {
                    depth++;
                }
                else if (ch is ')' or '}')
                {
                    depth--;
                }
                else if (ch == ',' && depth == 0)
                {
                    items.Add(text[start..i].Trim());
                    start = i + 1;
                }
            }
        }

        string tail = text[start..].Trim();
        if (tail.Length > 0)
        {
            items.Add(tail);
        }

        return items;
    }
}
