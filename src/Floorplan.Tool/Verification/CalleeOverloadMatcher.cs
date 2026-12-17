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
        ["byte[]"] = "byte[]",
        ["Byte[]"] = "byte[]",
        ["bytes"] = "byte[]",
        ["object"] = "object",
        ["Object"] = "object",
    };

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

    private static bool ParametersMatchTypes(SpecFunction fn, IMethodSymbol callee)
    {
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

    private static bool TypeMatchesSpecName(string specTypeName, ITypeSymbol csType)
    {
        string normSpec = NormalizeTypeName(specTypeName);
        string minimal = NormalizeTypeName(csType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        if (string.Equals(normSpec, minimal, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(normSpec, NormalizeTypeName(csType.Name), StringComparison.OrdinalIgnoreCase)
            || string.Equals(normSpec, NormalizeTypeName(csType.ToDisplayString()), StringComparison.OrdinalIgnoreCase);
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

        if (trimmed.StartsWith("System.Nullable<", StringComparison.Ordinal) && trimmed.EndsWith('>'))
        {
            return NormalizeTypeName(trimmed["System.Nullable<".Length..^1]) + "?";
        }

        if (trimmed.StartsWith("Nullable<", StringComparison.Ordinal) && trimmed.EndsWith('>'))
        {
            return NormalizeTypeName(trimmed["Nullable<".Length..^1]) + "?";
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
}
