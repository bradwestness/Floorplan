using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Emits C# constructor or object-initializer expressions for positional and named struct literals
/// inside Markdown example tables.
/// </summary>
internal static class StructLiteralEmitter
{
    public static bool TryEmitStruct(
        string trimmed,
        INamedTypeSymbol structType,
        out string expression,
        out string? error,
        IReadOnlyDictionary<string, string>? constants = null)
    {
        if (string.Equals(trimmed, "default", StringComparison.Ordinal))
        {
            expression = $"default({structType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})";
            error = null;
            return true;
        }

        int delimiterIndex = FindOuterStructDelimiter(trimmed);
        if (delimiterIndex >= 0)
        {
            char open = trimmed[delimiterIndex];
            char expectedClose = open == '(' ? ')' : '}';
            if (trimmed[trimmed.Length - 1] == expectedClose)
            {
                string inner = trimmed.Substring(delimiterIndex + 1, trimmed.Length - delimiterIndex - 2);
                return open == '('
                    ? TryEmitPositionalStruct(structType, SplitTopLevelArgs(inner), constants, out expression, out error)
                    : TryEmitNamedStruct(structType, inner, constants, out expression, out error);
            }
        }

        expression = string.Empty;
        error = $"Could not parse struct literal '{trimmed}' for type '{structType.Name}'.";
        return false;
    }

    private static int FindOuterStructDelimiter(string trimmed)
    {
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (ch == '(' || ch == '{')
            {
                return i;
            }

            if (ch == '"' || ch == '\'')
            {
                return -1;
            }
        }

        return -1;
    }

    private static bool TryEmitPositionalStruct(
        INamedTypeSymbol structType,
        List<string> parts,
        IReadOnlyDictionary<string, string>? constants,
        out string expression,
        out string? error)
    {
        string? lastError = null;
        string fullType = structType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        foreach (IMethodSymbol ctor in structType.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility != Accessibility.Public || ctor.Parameters.Length != parts.Count)
            {
                continue;
            }

            var args = new string[parts.Count];
            bool allMatched = true;
            for (int i = 0; i < parts.Count; i++)
            {
                if (!ExampleLiteralEmitter.TryEmitLiteral(parts[i], ctor.Parameters[i].Type, out args[i], out lastError, constants))
                {
                    allMatched = false;
                    break;
                }
            }

            if (allMatched)
            {
                expression = $"new {fullType}({string.Join(", ", args)})";
                error = null;
                return true;
            }
        }

        expression = string.Empty;
        error = lastError ?? $"No public constructor on '{structType.Name}' accepts {parts.Count} argument(s).";
        return false;
    }

    private static bool TryEmitNamedStruct(
        INamedTypeSymbol structType,
        string inner,
        IReadOnlyDictionary<string, string>? constants,
        out string expression,
        out string? error)
    {
        if (!TryParseNamedEntries(inner, out Dictionary<string, string> namedValues, out error))
        {
            expression = string.Empty;
            return false;
        }

        string fullType = structType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (TryEmitNamedConstructor(structType, fullType, namedValues, constants, out expression, out string? ctorError))
        {
            error = null;
            return true;
        }

        if (TryEmitObjectInitializer(structType, fullType, namedValues, constants, out expression, out error))
        {
            return true;
        }

        error = ctorError ?? error;
        return false;
    }

    private static bool TryParseNamedEntries(string inner, out Dictionary<string, string> namedValues, out string? error)
    {
        namedValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;
        foreach (string entry in SplitTopLevelArgs(inner))
        {
            int colon = FindTopLevelColon(entry);
            if (colon <= 0 || colon >= entry.Length - 1)
            {
                error = $"Malformed named struct entry '{entry}'. Expected 'Field: value'.";
                return false;
            }

            string key = entry.Substring(0, colon).Trim();
            string val = entry.Substring(colon + 1).Trim();
            if (namedValues.ContainsKey(key))
            {
                error = $"Duplicate field '{key}' in struct literal.";
                return false;
            }

            namedValues[key] = val;
        }

        return true;
    }

    private static bool TryEmitNamedConstructor(
        INamedTypeSymbol structType,
        string fullType,
        Dictionary<string, string> namedValues,
        IReadOnlyDictionary<string, string>? constants,
        out string expression,
        out string? error)
    {
        error = null;
        foreach (IMethodSymbol ctor in structType.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility != Accessibility.Public || ctor.Parameters.Length != namedValues.Count)
            {
                continue;
            }

            var args = new string[ctor.Parameters.Length];
            bool allMatched = true;
            for (int i = 0; i < ctor.Parameters.Length; i++)
            {
                IParameterSymbol param = ctor.Parameters[i];
                if (!namedValues.TryGetValue(param.Name, out string? rawField)
                    || !ExampleLiteralEmitter.TryEmitLiteral(rawField, param.Type, out args[i], out error, constants))
                {
                    allMatched = false;
                    break;
                }
            }

            if (allMatched)
            {
                expression = $"new {fullType}({string.Join(", ", args)})";
                error = null;
                return true;
            }
        }

        expression = string.Empty;
        return false;
    }

    private static bool TryEmitObjectInitializer(
        INamedTypeSymbol structType,
        string fullType,
        Dictionary<string, string> namedValues,
        IReadOnlyDictionary<string, string>? constants,
        out string expression,
        out string? error)
    {
        var assignments = new List<string>(namedValues.Count);
        foreach (KeyValuePair<string, string> kvp in namedValues)
        {
            ITypeSymbol? memberType = FindWritablePublicMemberType(structType, kvp.Key, out string? memberName);
            if (memberType is null || memberName is null)
            {
                expression = string.Empty;
                error = $"No public constructor or writable member '{kvp.Key}' found on '{structType.Name}'.";
                return false;
            }

            if (!ExampleLiteralEmitter.TryEmitLiteral(kvp.Value, memberType, out string valExpr, out error, constants))
            {
                expression = string.Empty;
                return false;
            }

            assignments.Add($"{GuardTypeHelper.FormatIdentifier(memberName)} = {valExpr}");
        }

        expression = $"new {fullType} {{ {string.Join(", ", assignments)} }}";
        error = null;
        return true;
    }

    private static ITypeSymbol? FindWritablePublicMemberType(INamedTypeSymbol type, string name, out string? actualName)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public
                || !string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (member is IPropertySymbol prop && prop.SetMethod is not null && prop.SetMethod.DeclaredAccessibility == Accessibility.Public)
            {
                actualName = prop.Name;
                return prop.Type;
            }

            if (member is IFieldSymbol field && !field.IsReadOnly && !field.IsConst)
            {
                actualName = field.Name;
                return field.Type;
            }
        }

        actualName = null;
        return null;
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
                if (ch == '(' || ch == '{')
                {
                    depth++;
                }
                else if (ch == ')' || ch == '}')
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
                if (ch == '(' || ch == '{')
                {
                    depth++;
                }
                else if (ch == ')' || ch == '}')
                {
                    depth--;
                }
                else if (ch == ',' && depth == 0)
                {
                    items.Add(text.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }
        }

        string tail = text.Substring(start).Trim();
        if (tail.Length > 0)
        {
            items.Add(tail);
        }

        return items;
    }
}
