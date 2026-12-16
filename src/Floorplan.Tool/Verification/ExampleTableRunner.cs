using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Compiles pure <c>[FloorplanCore]</c> types into an in-memory collectible assembly and executes
/// every inline Markdown example table row declared in their <c>*.cs.md</c> specifications.
/// </summary>
internal static class ExampleTableRunner
{
    public static IReadOnlyList<string> RunExamples(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction)
    {
        if (specFunction.Examples is null || specFunction.Examples.Rows.Count == 0)
        {
            return [];
        }

        using var peStream = new MemoryStream();
        EmitResult emitResult = compilation.Emit(peStream);
        if (!emitResult.Success)
        {
            string errors = string.Join("; ", emitResult.Diagnostics
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .Select(static d => d.GetMessage(CultureInfo.InvariantCulture)));
            return [$"Failed to emit in-memory assembly for example execution: {errors}"];
        }

        peStream.Position = 0;
        var loadContext = new CollectibleContext();
        try
        {
            Assembly assembly = loadContext.LoadFromStream(peStream);
            Type? targetType = assembly.GetType(typeFullName);
            if (targetType is null)
            {
                return [$"Compiled type '{typeFullName}' not found for example execution."];
            }

            MethodInfo? method = targetType.GetMethod(specFunction.Name, BindingFlags.Public | BindingFlags.Static);
            if (method is null)
            {
                return [$"Public static method '{typeFullName}.{specFunction.Name}' not found for example execution."];
            }

            return EvaluateTable(method, specFunction.Examples);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static List<string> EvaluateTable(MethodInfo method, SpecExampleTable table)
    {
        var failures = new List<string>();
        ParameterInfo[] parameters = method.GetParameters();
        int returnsCol = FindColumnIndex(table.Headers, "returns");
        if (returnsCol < 0)
        {
            failures.Add("Example table is missing required 'returns' column.");
            return failures;
        }

        int[] paramCols = new int[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            string paramName = parameters[i].Name ?? string.Empty;
            int col = FindColumnIndex(table.Headers, paramName);
            if (col < 0)
            {
                failures.Add($"Example table is missing column for parameter '{paramName}'.");
                return failures;
            }

            paramCols[i] = col;
        }

        for (int rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            IReadOnlyList<string> row = table.Rows[rowIndex];
            string? failure = EvaluateRow(method, parameters, paramCols, returnsCol, row, rowIndex + 1);
            if (failure is not null)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }

    private static string? EvaluateRow(
        MethodInfo method,
        ParameterInfo[] parameters,
        int[] paramCols,
        int returnsCol,
        IReadOnlyList<string> row,
        int oneBasedRow)
    {
        object?[] args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            args[i] = ParseValue(row[paramCols[i]], parameters[i].ParameterType);
        }

        object? expected = ParseValue(row[returnsCol], method.ReturnType);
        object? actual = method.Invoke(null, args);

        if (!Equals(expected, actual))
        {
            return $"Example row {oneBasedRow} failed: expected '{expected}', got '{actual}'.";
        }

        return null;
    }

    private static int FindColumnIndex(IReadOnlyList<string> headers, string name)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i], name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static object ParseValue(string raw, Type targetType)
    {
        string trimmed = raw.Trim();
        if (targetType == typeof(bool))
        {
            return bool.Parse(trimmed);
        }

        string numeric = trimmed.Replace("_", string.Empty, StringComparison.Ordinal);
        if (targetType == typeof(int))
        {
            return int.Parse(numeric, CultureInfo.InvariantCulture);
        }

        if (targetType == typeof(long))
        {
            return long.Parse(numeric, CultureInfo.InvariantCulture);
        }

        if (targetType == typeof(decimal))
        {
            string decText = numeric.EndsWith('m') || numeric.EndsWith('M') ? numeric[..^1] : numeric;
            return decimal.Parse(decText, CultureInfo.InvariantCulture);
        }

        if (targetType.IsEnum)
        {
            int dot = trimmed.LastIndexOf('.');
            string memberName = dot >= 0 ? trimmed[(dot + 1)..] : trimmed;
            return Enum.Parse(targetType, memberName, ignoreCase: false);
        }

        if (targetType == typeof(string))
        {
            return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
                ? trimmed[1..^1]
                : trimmed;
        }

        if (targetType.IsValueType && !targetType.IsPrimitive)
        {
            return ParseStructValue(trimmed, targetType);
        }

        throw new NotSupportedException($"Example table value parsing for type '{targetType.Name}' is not supported.");
    }

    private static object ParseStructValue(string raw, Type structType)
    {
        int openParen = raw.IndexOf('(', StringComparison.Ordinal);
        int closeParen = raw.LastIndexOf(')');
        if (openParen >= 0 && closeParen > openParen)
        {
            string inner = raw[(openParen + 1)..closeParen];
            string[] parts = SplitTopLevelArgs(inner);
            ConstructorInfo? ctor = structType
                .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(c => c.GetParameters().Length == parts.Length);

            if (ctor is not null)
            {
                ParameterInfo[] ctorParams = ctor.GetParameters();
                object?[] ctorArgs = new object?[ctorParams.Length];
                for (int i = 0; i < ctorParams.Length; i++)
                {
                    ctorArgs[i] = ParseValue(parts[i], ctorParams[i].ParameterType);
                }

                return ctor.Invoke(ctorArgs);
            }
        }

        int openBrace = raw.IndexOf('{', StringComparison.Ordinal);
        int closeBrace = raw.LastIndexOf('}');
        if (openBrace >= 0 && closeBrace > openBrace)
        {
            string inner = raw[(openBrace + 1)..closeBrace];
            var namedValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in SplitTopLevelArgs(inner))
            {
                int colon = entry.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    namedValues[entry[..colon].Trim()] = entry[(colon + 1)..].Trim();
                }
            }

            ConstructorInfo? ctor = structType
                .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(c => c.GetParameters().Length == namedValues.Count);

            if (ctor is not null)
            {
                ParameterInfo[] ctorParams = ctor.GetParameters();
                object?[] ctorArgs = new object?[ctorParams.Length];
                for (int i = 0; i < ctorParams.Length; i++)
                {
                    string key = ctorParams[i].Name ?? string.Empty;
                    if (!namedValues.TryGetValue(key, out string? rawField))
                    {
                        throw new FormatException($"Struct literal '{raw}' for '{structType.Name}' is missing field '{key}'.");
                    }

                    ctorArgs[i] = ParseValue(rawField, ctorParams[i].ParameterType);
                }

                return ctor.Invoke(ctorArgs);
            }
        }

        throw new FormatException($"Could not parse struct literal '{raw}' for type '{structType.Name}'.");
    }

    private static string[] SplitTopLevelArgs(string text)
    {
        var items = new List<string>();
        int start = 0;
        int depth = 0;
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes)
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

        return [.. items];
    }

    private sealed class CollectibleContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
