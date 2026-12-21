using System.Globalization;
using System.Reflection;
using Floorplan.Spec;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="ExampleTableRunner"/> including concrete row inputs and expected/actual outputs.
/// </summary>
internal sealed record ExampleFailure(
    string Message,
    IReadOnlyDictionary<string, string>? Inputs = null,
    string? Expected = null,
    string? Actual = null,
    ulong? Seed = null,
    int? Line = null);

/// <summary>
/// Compiles pure <c>[FloorplanSpec]</c> types into an in-memory collectible assembly and executes
/// every inline Markdown example table row and <c>#### Case:</c> fixture declared in their <c>*.cs.v.md</c> specifications.
/// </summary>
internal static class ExampleTableRunner
{
    public static IReadOnlyList<ExampleFailure> RunExamples(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        out int rowsExecuted,
        IReadOnlyList<SpecConstant>? constants = null,
        bool suppressExecution = false,
        EmittedCoreAssembly? emittedAssembly = null,
        ulong? seedOverride = null,
        string? specDirectory = null)
    {
        rowsExecuted = 0;
        SpecExampleTable? table = specFunction.Examples is { Rows.Count: > 0 } nonEmptyTable ? nonEmptyTable : null;
        bool hasCases = specFunction.Cases.Count > 0;
        if (table is null && !hasCases)
        {
            return [];
        }

        if (table is not null && FindColumnIndex(table.Headers, "returns") < 0)
        {
            return [new ExampleFailure("Example table is missing required 'returns' column.")];
        }

        if (suppressExecution)
        {
            return [];
        }

        Dictionary<string, string> constantMap = BuildConstantMap(constants);

        EmittedCoreAssembly? ownedAssembly = null;
        try
        {
            EmittedCoreAssembly targetAssembly = emittedAssembly ?? (ownedAssembly = new EmittedCoreAssembly(compilation));
            if (!targetAssembly.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
            {
                return [new ExampleFailure($"Failed to emit in-memory assembly for example execution: {emitError}")];
            }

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

            var failures = new List<ExampleFailure>();
            if (table is not null)
            {
                failures.AddRange(EvaluateTable(method, table, constantMap, seedOverride, specDirectory, out int tableRows));
                rowsExecuted += tableRows;
            }

            if (hasCases)
            {
                failures.AddRange(CaseFixtureRunner.EvaluateCases(method, specFunction.Cases, constantMap, specDirectory, seedOverride, ref rowsExecuted));
            }

            return failures;
        }
        finally
        {
            ownedAssembly?.Dispose();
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
            List<MethodInfo> typeMatches = arityMatches
                .Where(m => CalleeOverloadMatcher.ParametersMatchTypes(specFunction, m.GetParameters()))
                .ToList();
            if (typeMatches.Count == 1)
            {
                resolved = typeMatches[0];
                return true;
            }

            List<MethodInfo> candidatePool = typeMatches.Count > 1 ? typeMatches : arityMatches;
            List<MethodInfo> nameMatches = [];
            foreach (MethodInfo candidate in candidatePool)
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
        ulong? seedOverride,
        string? specDirectory,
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

        int seedCol = FindColumnIndex(table.Headers, "seed");
        int stderrCol = FindColumnIndex(table.Headers, "stderr");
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
            ExampleFailure? failure = EvaluateRow(method, parameters, paramCols, returnsCol, seedCol, stderrCol, row, rowIndex + 1, constants, seedOverride, specDirectory);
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
        int seedCol,
        int stderrCol,
        IReadOnlyList<string> row,
        int oneBasedRow,
        Dictionary<string, string> constants,
        ulong? seedOverride,
        string? specDirectory)
    {
        var rowInputs = new Dictionary<string, string>(StringComparer.Ordinal);
        int maxCol = Math.Max(returnsCol, Math.Max(seedCol, stderrCol));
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

        ulong rowSeed = ResolveRowSeed(seedOverride, seedCol, row);
        string? expectedRaw = returnsCol < row.Count ? row[returnsCol] : null;
        IReadOnlyDictionary<string, string>? recordedInputs = rowInputs.Count > 0 ? rowInputs : null;
        if (maxCol >= row.Count)
        {
            return new ExampleFailure(
                $"Example row {oneBasedRow} has {row.Count} column(s) but table requires at least {maxCol + 1}.",
                recordedInputs,
                Expected: expectedRaw,
                Seed: rowSeed);
        }

        try
        {
            object?[] args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                bool nullableRef = ExampleValueParser.IsNullableParam(parameters[i]);
                args[i] = ExampleValueParser.ParseValue(row[paramCols[i]], parameters[i].ParameterType, constants, nullableRef, specDirectory);
            }

            bool returnNullable = ExampleValueParser.IsNullableParam(method.ReturnParameter);
            object? expected = ExampleValueParser.ParseValue(row[returnsCol], method.ReturnType, constants, returnNullable, specDirectory);
            object? actual = CaseFixtureRunner.InvokeStaticMethod(method, args);

            if (!CaseFixtureRunner.ValuesEqual(expected, actual))
            {
                string expectedText = CaseFixtureRunner.FormatValue(expected);
                string actualText = CaseFixtureRunner.FormatValue(actual);
                return new ExampleFailure(
                    $"Example row {oneBasedRow} failed: expected '{expectedText}', got '{actualText}'.",
                    recordedInputs,
                    expectedText,
                    actualText,
                    rowSeed);
            }

            if (stderrCol >= 0)
            {
                string expectedStderr = (string)(ExampleValueParser.ParseValue(row[stderrCol], typeof(string), constants, false, specDirectory) ?? string.Empty);
                if (!string.Equals(expectedStderr, string.Empty, StringComparison.Ordinal))
                {
                    return new ExampleFailure(
                        $"Example row {oneBasedRow} failed: expected stderr '{expectedStderr}', got ''.",
                        recordedInputs,
                        expectedStderr,
                        string.Empty,
                        rowSeed);
                }
            }

            return null;
        }
        catch (TargetInvocationException ex)
        {
            string innerMsg = ex.InnerException?.Message ?? ex.Message;
            return new ExampleFailure(
                $"Example row {oneBasedRow} threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}: {innerMsg}",
                recordedInputs,
                Expected: expectedRaw,
                Seed: rowSeed);
        }
        catch (Exception ex) when (ex is FormatException
            or OverflowException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException
            or AmbiguousMatchException
            or IOException
            or UnauthorizedAccessException)
        {
            return new ExampleFailure(
                $"Example row {oneBasedRow} failed: {ex.Message}",
                recordedInputs,
                Expected: expectedRaw,
                Seed: rowSeed);
        }
    }

    private static ulong ResolveRowSeed(ulong? seedOverride, int seedCol, IReadOnlyList<string> row)
    {
        if (seedOverride is ulong ov)
        {
            return ov;
        }

        if (seedCol >= 0 && seedCol < row.Count)
        {
            string raw = row[seedCol].Trim().Trim('`').Replace("_", string.Empty, StringComparison.Ordinal);
            if (ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed))
            {
                return parsed;
            }
        }

        return 1UL;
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
}
