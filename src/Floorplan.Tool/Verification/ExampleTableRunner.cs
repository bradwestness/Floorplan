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
/// every inline Markdown example table row declared in their <c>*.cs.v.md</c> specifications.
/// </summary>
internal static class ExampleTableRunner
{
    public static IReadOnlyList<string> RunExamples(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        IReadOnlyList<SpecConstant>? constants = null,
        bool suppressExecution = false)
    {
        if (specFunction.Examples is null || specFunction.Examples.Rows.Count == 0)
        {
            return [];
        }

        if (!specFunction.Examples.Headers.Any(static h => string.Equals(h, "returns", StringComparison.OrdinalIgnoreCase)))
        {
            return ["Example table is missing required 'returns' column."];
        }

        if (suppressExecution)
        {
            return [];
        }

        Dictionary<string, string> constantMap = BuildConstantMap(constants);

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

            return EvaluateTable(method, specFunction.Examples, constantMap);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static List<string> EvaluateTable(MethodInfo method, SpecExampleTable table, Dictionary<string, string> constants)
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
            string? failure = EvaluateRow(method, parameters, paramCols, returnsCol, row, rowIndex + 1, constants);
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
        int oneBasedRow,
        Dictionary<string, string> constants)
    {
        try
        {
            object?[] args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                bool nullableRef = ExampleValueParser.IsNullableParam(parameters[i]);
                args[i] = ExampleValueParser.ParseValue(row[paramCols[i]], parameters[i].ParameterType, constants, nullableRef);
            }

            bool returnNullable = ExampleValueParser.IsNullableParam(method.ReturnParameter);
            object? expected = ExampleValueParser.ParseValue(row[returnsCol], method.ReturnType, constants, returnNullable);
            object? actual = method.Invoke(null, args);

            if (!Equals(expected, actual))
            {
                return $"Example row {oneBasedRow} failed: expected '{expected}', got '{actual}'.";
            }

            return null;
        }
        catch (TargetInvocationException ex)
        {
            string innerMsg = ex.InnerException?.Message ?? ex.Message;
            return $"Example row {oneBasedRow} threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}: {innerMsg}";
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return $"Example row {oneBasedRow} failed: {ex.Message}";
        }
    }

    private static Dictionary<string, string> BuildConstantMap(IReadOnlyList<SpecConstant>? constants)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (constants is null)
        {
            return map;
        }

        foreach (SpecConstant c in constants)
        {
            map[c.Name] = c.RawValue;
        }

        return map;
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

    private sealed class CollectibleContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
