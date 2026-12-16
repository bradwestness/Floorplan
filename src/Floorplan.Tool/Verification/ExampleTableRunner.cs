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
            return decimal.Parse(numeric, CultureInfo.InvariantCulture);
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

        throw new NotSupportedException($"Example table value parsing for type '{targetType.Name}' is not supported.");
    }

    private sealed class CollectibleContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
