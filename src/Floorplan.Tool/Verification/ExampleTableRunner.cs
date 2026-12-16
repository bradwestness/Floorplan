using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="ExampleTableRunner"/> including concrete row inputs and expected/actual outputs.
/// </summary>
internal sealed record ExampleFailure(
    string Message,
    IReadOnlyDictionary<string, string>? Inputs = null,
    string? Expected = null,
    string? Actual = null);

/// <summary>
/// Compiles pure <c>[FloorplanCore]</c> types into an in-memory collectible assembly and executes
/// every inline Markdown example table row declared in their <c>*.cs.v.md</c> specifications.
/// </summary>
internal static class ExampleTableRunner
{
    public static IReadOnlyList<ExampleFailure> RunExamples(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        out int rowsExecuted,
        IReadOnlyList<SpecConstant>? constants = null,
        bool suppressExecution = false)
    {
        rowsExecuted = 0;
        if (specFunction.Examples is null || specFunction.Examples.Rows.Count == 0)
        {
            return [];
        }

        if (FindColumnIndex(specFunction.Examples.Headers, "returns") < 0)
        {
            return [new ExampleFailure("Example table is missing required 'returns' column.")];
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
            List<string> errorMessages = [];
            foreach (Diagnostic diagnostic in emitResult.Diagnostics)
            {
                if (diagnostic.Severity == DiagnosticSeverity.Error)
                {
                    errorMessages.Add(diagnostic.GetMessage(CultureInfo.InvariantCulture));
                }
            }

            string errors = string.Join("; ", errorMessages);
            return [new ExampleFailure($"Failed to emit in-memory assembly for example execution: {errors}")];
        }

        peStream.Position = 0;
        var loadContext = new CollectibleContext();
        try
        {
            Assembly assembly = loadContext.LoadFromStream(peStream);
            Type? targetType = assembly.GetType(typeFullName);
            if (targetType is null)
            {
                return [new ExampleFailure($"Compiled type '{typeFullName}' not found for example execution.")];
            }

            if (!TryResolveTargetMethod(targetType, specFunction, out MethodInfo? method, out string? resolveError)
                || method is null)
            {
                return [new ExampleFailure(resolveError ?? $"Public static method '{typeFullName}.{specFunction.Name}' not found for example execution.")];
            }

            return EvaluateTable(method, specFunction.Examples, constantMap, out rowsExecuted);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static bool TryResolveTargetMethod(
        Type targetType,
        SpecFunction specFunction,
        out MethodInfo? resolved,
        out string? error)
    {
        resolved = null;
        error = null;
        List<MethodInfo> arityMatches = [];
        bool sawGenericMatch = false;

        foreach (MethodInfo candidate in targetType.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (!string.Equals(candidate.Name, specFunction.Name, StringComparison.Ordinal))
            {
                continue;
            }

            if (candidate.GetParameters().Length != specFunction.Parameters.Count)
            {
                continue;
            }

            if (candidate.ContainsGenericParameters)
            {
                sawGenericMatch = true;
                continue;
            }

            arityMatches.Add(candidate);
        }

        if (arityMatches.Count == 1)
        {
            resolved = arityMatches[0];
            return true;
        }

        if (arityMatches.Count > 1)
        {
            List<MethodInfo> nameMatches = [];
            foreach (MethodInfo candidate in arityMatches)
            {
                ParameterInfo[] candidateParams = candidate.GetParameters();
                bool namesMatch = true;
                for (int i = 0; i < candidateParams.Length; i++)
                {
                    if (!string.Equals(candidateParams[i].Name, specFunction.Parameters[i].Name, StringComparison.Ordinal))
                    {
                        namesMatch = false;
                        break;
                    }
                }

                if (namesMatch)
                {
                    nameMatches.Add(candidate);
                }
            }

            if (nameMatches.Count == 1)
            {
                resolved = nameMatches[0];
                return true;
            }

            error = $"Ambiguous public static overloads for '{targetType.FullName}.{specFunction.Name}' with {specFunction.Parameters.Count} parameter(s) during example execution.";
            return false;
        }

        error = sawGenericMatch
            ? $"Open generic method '{targetType.FullName}.{specFunction.Name}' cannot be invoked for example execution."
            : $"Public static method '{targetType.FullName}.{specFunction.Name}' not found for example execution.";
        return false;
    }

    private static List<ExampleFailure> EvaluateTable(
        MethodInfo method,
        SpecExampleTable table,
        Dictionary<string, string> constants,
        out int rowsExecuted)
    {
        rowsExecuted = 0;
        var failures = new List<ExampleFailure>();
        ParameterInfo[] parameters = method.GetParameters();
        int returnsCol = FindColumnIndex(table.Headers, "returns");
        if (returnsCol < 0)
        {
            failures.Add(new ExampleFailure("Example table is missing required 'returns' column."));
            return failures;
        }

        int[] paramCols = new int[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            string paramName = parameters[i].Name ?? string.Empty;
            int col = FindColumnIndex(table.Headers, paramName);
            if (col < 0)
            {
                failures.Add(new ExampleFailure($"Example table is missing column for parameter '{paramName}'."));
                return failures;
            }

            paramCols[i] = col;
        }

        for (int rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            rowsExecuted++;
            IReadOnlyList<string> row = table.Rows[rowIndex];
            ExampleFailure? failure = EvaluateRow(method, parameters, paramCols, returnsCol, row, rowIndex + 1, constants);
            if (failure is not null)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }

    private static ExampleFailure? EvaluateRow(
        MethodInfo method,
        ParameterInfo[] parameters,
        int[] paramCols,
        int returnsCol,
        IReadOnlyList<string> row,
        int oneBasedRow,
        Dictionary<string, string> constants)
    {
        var rowInputs = new Dictionary<string, string>(StringComparer.Ordinal);
        int maxCol = returnsCol;
        for (int i = 0; i < parameters.Length; i++)
        {
            if (paramCols[i] > maxCol)
            {
                maxCol = paramCols[i];
            }

            if (paramCols[i] < row.Count)
            {
                string paramName = parameters[i].Name ?? $"arg{i}";
                rowInputs[paramName] = row[paramCols[i]];
            }
        }

        string? expectedRaw = returnsCol < row.Count ? row[returnsCol] : null;
        IReadOnlyDictionary<string, string>? recordedInputs = rowInputs.Count > 0 ? rowInputs : null;
        if (maxCol >= row.Count)
        {
            return new ExampleFailure(
                $"Example row {oneBasedRow} has {row.Count} column(s) but table requires at least {maxCol + 1}.",
                recordedInputs,
                Expected: expectedRaw);
        }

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
                string expectedText = FormatValue(expected);
                string actualText = FormatValue(actual);
                return new ExampleFailure(
                    $"Example row {oneBasedRow} failed: expected '{expectedText}', got '{actualText}'.",
                    recordedInputs,
                    expectedText,
                    actualText);
            }

            return null;
        }
        catch (TargetInvocationException ex)
        {
            string innerMsg = ex.InnerException?.Message ?? ex.Message;
            return new ExampleFailure(
                $"Example row {oneBasedRow} threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}: {innerMsg}",
                recordedInputs,
                Expected: expectedRaw);
        }
        catch (Exception ex) when (ex is FormatException
            or OverflowException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException
            or AmbiguousMatchException)
        {
            return new ExampleFailure(
                $"Example row {oneBasedRow} failed: {ex.Message}",
                recordedInputs,
                Expected: expectedRaw);
        }
    }

    private static string FormatValue(object? value)
    {
        return value is null ? "null" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null";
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
