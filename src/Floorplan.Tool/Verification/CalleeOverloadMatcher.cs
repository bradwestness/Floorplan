using System.Reflection;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Resolves a cross-spec callee <see cref="IMethodSymbol"/> to its matching <see cref="SpecFunction"/>
/// overload using canonical VerifiedMark and BCL type-name normalization, failing closed on ambiguity.
/// </summary>
internal static class CalleeOverloadMatcher
{
    private static readonly Dictionary<string, string> TypeAliases = new(StringComparer.Ordinal)
    {
        ["bool"] = "bool",
        ["Boolean"] = "bool",
        ["byte"] = "byte",
        ["Byte"] = "byte",
        ["u8"] = "byte",
        ["sbyte"] = "sbyte",
        ["SByte"] = "sbyte",
        ["i8"] = "sbyte",
        ["short"] = "short",
        ["Int16"] = "short",
        ["i16"] = "short",
        ["ushort"] = "ushort",
        ["UInt16"] = "ushort",
        ["u16"] = "ushort",
        ["int"] = "int",
        ["Int32"] = "int",
        ["i32"] = "int",
        ["uint"] = "uint",
        ["UInt32"] = "uint",
        ["u32"] = "uint",
        ["long"] = "long",
        ["Int64"] = "long",
        ["i64"] = "long",
        ["ulong"] = "ulong",
        ["UInt64"] = "ulong",
        ["u64"] = "ulong",
        ["float"] = "float",
        ["Single"] = "float",
        ["f32"] = "float",
        ["double"] = "double",
        ["Double"] = "double",
        ["f64"] = "double",
        ["decimal"] = "decimal",
        ["Decimal"] = "decimal",
        ["char"] = "char",
        ["Char"] = "char",
        ["string"] = "string",
        ["String"] = "string",
        ["str"] = "string",
        ["byte[]"] = "byte[]",
        ["Byte[]"] = "byte[]",
        ["bytes"] = "byte[]",
        ["object"] = "object",
        ["Object"] = "object",
        ["void"] = "void",
        ["Void"] = "void",
        ["unit"] = "void",
    };

    public static bool ParametersMatchTypes(SpecFunction fn, ParameterInfo[] parameters)
    {
        if (fn.Parameters.Count != parameters.Length)
        {
            return false;
        }

        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (!TypeMatchesSpecName(fn.Parameters[i].TypeName, parameters[i].ParameterType))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TypeMatchesSpecName(string specTypeName, Type clrType)
    {
        string normSpec = NormalizeTypeName(specTypeName);
        string normClr = NormalizeClrTypeName(clrType);
        if (string.Equals(normSpec, normClr, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(normSpec, "byte[]", StringComparison.OrdinalIgnoreCase)
            && (clrType == typeof(ReadOnlySpan<byte>) || clrType == typeof(ReadOnlyMemory<byte>)))
        {
            return true;
        }

        string? fullName = clrType.FullName;
        return fullName is not null && string.Equals(normSpec, NormalizeTypeName(fullName), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeClrTypeName(Type clrType)
    {
        if (Nullable.GetUnderlyingType(clrType) is Type underlying)
        {
            return NormalizeClrTypeName(underlying) + "?";
        }

        if (clrType.IsArray && clrType.GetElementType() is Type elem)
        {
            return NormalizeClrTypeName(elem) + "[]";
        }

        if (clrType.IsGenericType)
        {
            string baseName = clrType.Name;
            int tick = baseName.IndexOf('`', StringComparison.Ordinal);
            if (tick > 0)
            {
                baseName = baseName[..tick];
            }

            string args = string.Join(", ", clrType.GetGenericArguments().Select(NormalizeClrTypeName));
            return $"{baseName}<{args}>";
        }

        return NormalizeTypeName(clrType.Name);
    }

    public static SpecFunction? FindMatchingSpecFunction(FloorplanSpec spec, IMethodSymbol callee)
    {
        List<SpecFunction> candidates = [];
        foreach (SpecFunction fn in spec.Functions)
        {
            if (string.Equals(fn.Name, callee.Name, StringComparison.Ordinal)
                && fn.Parameters.Count == callee.Parameters.Length)
            {
                candidates.Add(fn);
            }
        }

        if (candidates.Count <= 1)
        {
            return candidates.Count == 1 ? candidates[0] : null;
        }

        SpecFunction? matched = FindSingleMatchingOverload(candidates, callee, matchTypes: true)
            ?? FindSingleMatchingOverload(candidates, callee, matchTypes: false);
        if (matched is null)
        {
            throw new NotSupportedException(
                $"Unable to uniquely match overloaded cross-spec callee '{callee.ContainingType.Name}.{callee.Name}' against specification '{spec.Name}'.");
        }

        return matched;
    }

    private static SpecFunction? FindSingleMatchingOverload(List<SpecFunction> candidates, IMethodSymbol callee, bool matchTypes)
    {
        SpecFunction? matched = null;
        foreach (SpecFunction fn in candidates)
        {
            bool ok = matchTypes ? ParametersMatchTypes(fn, callee) : ParametersMatchNames(fn, callee);
            if (!ok)
            {
                continue;
            }

            if (matched is not null)
            {
                return null;
            }

            matched = fn;
        }

        return matched;
    }

    public static bool ParametersMatchTypes(SpecFunction fn, IMethodSymbol callee)
    {
        if (fn.Parameters.Count != callee.Parameters.Length)
        {
            return false;
        }

        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (!TypeMatchesSpecName(fn.Parameters[i].TypeName, callee.Parameters[i].Type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ParametersMatchNames(SpecFunction fn, IMethodSymbol callee)
    {
        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (!string.Equals(fn.Parameters[i].Name, callee.Parameters[i].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TypeMatchesSpecName(string specTypeName, ITypeSymbol csType)
    {
        string normSpec = NormalizeTypeName(specTypeName);
        string minimal = NormalizeTypeName(csType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        if (string.Equals(normSpec, minimal, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string unqualified = NormalizeSymbolName(csType);
        if (string.Equals(normSpec, unqualified, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(normSpec, "byte[]", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(unqualified, "ReadOnlySpan<byte>", StringComparison.OrdinalIgnoreCase)
                || string.Equals(unqualified, "ReadOnlyMemory<byte>", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return string.Equals(normSpec, NormalizeTypeName(csType.Name), StringComparison.OrdinalIgnoreCase)
            || string.Equals(normSpec, NormalizeTypeName(csType.ToDisplayString()), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSymbolName(ITypeSymbol csType)
    {
        if (csType is IArrayTypeSymbol arrayType)
        {
            return NormalizeSymbolName(arrayType.ElementType) + "[]";
        }

        if (csType is INamedTypeSymbol named && named.IsGenericType)
        {
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && named.TypeArguments.Length == 1)
            {
                return NormalizeSymbolName(named.TypeArguments[0]) + "?";
            }

            string args = string.Join(", ", named.TypeArguments.Select(NormalizeSymbolName));
            return $"{named.Name}<{args}>";
        }

        string baseName = NormalizeTypeName(csType.Name);
        if (csType.NullableAnnotation == NullableAnnotation.Annotated && !baseName.EndsWith('?'))
        {
            return baseName + "?";
        }

        return baseName;
    }

    private static string NormalizeTypeName(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("global::", StringComparison.Ordinal))
        {
            trimmed = trimmed["global::".Length..];
        }

        if (trimmed.EndsWith('?'))
        {
            return NormalizeTypeName(trimmed[..^1]) + "?";
        }

        if (trimmed.EndsWith("[]", StringComparison.Ordinal))
        {
            string elemNorm = NormalizeTypeName(trimmed[..^2]);
            return elemNorm == "byte" ? "byte[]" : elemNorm + "[]";
        }

        if (trimmed.StartsWith("System.Nullable<", StringComparison.Ordinal) && trimmed.EndsWith('>'))
        {
            return NormalizeTypeName(trimmed["System.Nullable<".Length..^1]) + "?";
        }

        if (trimmed.StartsWith("Nullable<", StringComparison.Ordinal) && trimmed.EndsWith('>'))
        {
            return NormalizeTypeName(trimmed["Nullable<".Length..^1]) + "?";
        }

        int lt = trimmed.IndexOf('<', StringComparison.Ordinal);
        if (lt > 0 && trimmed.EndsWith('>'))
        {
            string outer = trimmed[..lt].Trim();
            int lastDot = outer.LastIndexOf('.');
            if (lastDot >= 0)
            {
                outer = outer[(lastDot + 1)..];
            }

            string inner = trimmed[(lt + 1)..^1];
            string[] parts = SplitTopLevelGenericArgs(inner);
            string normArgs = string.Join(", ", parts.Select(NormalizeTypeName));
            return $"{outer}<{normArgs}>";
        }

        if (trimmed.StartsWith("System.", StringComparison.Ordinal))
        {
            string withoutSys = trimmed["System.".Length..];
            if (TypeAliases.TryGetValue(withoutSys, out string? sysAlias))
            {
                return sysAlias;
            }
        }

        return TypeAliases.TryGetValue(trimmed, out string? alias) ? alias : trimmed;
    }

    private static string[] SplitTopLevelGenericArgs(string inner)
    {
        var args = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c == '<')
            {
                depth++;
            }
            else if (c == '>')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                args.Add(inner[start..i].Trim());
                start = i + 1;
            }
        }

        args.Add(inner[start..].Trim());
        return [.. args];
    }
}
