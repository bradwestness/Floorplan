using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Executes VerifiedMark Core §8.2 <c>#### Case: &lt;label&gt;</c> concrete fixtures (including
/// fenced multi-line payloads and spec-local <c>@file(...)</c> fixtures) against compiled methods.
/// </summary>
internal static class CaseFixtureRunner
{
    public static List<ExampleFailure> EvaluateCases(
        MethodInfo method,
        IReadOnlyList<SpecCaseFixture> cases,
        Dictionary<string, string> constants,
        string? specDirectory,
        ulong? seedOverride,
        ref int rowsExecuted)
    {
        var failures = new List<ExampleFailure>();
        ParameterInfo[] parameters = method.GetParameters();
        foreach (SpecCaseFixture caseFixture in cases)
        {
            rowsExecuted++;
            ExampleFailure? failure = EvaluateSingleCase(method, parameters, caseFixture, constants, specDirectory, seedOverride);
            if (failure is not null)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }

    public static object? InvokeStaticMethod(MethodInfo method, object?[] args)
    {
        ParameterInfo[] parameters = method.GetParameters();
        bool hasReadOnlyByteSpan = false;
        foreach (ParameterInfo p in parameters)
        {
            if (p.ParameterType == typeof(ReadOnlySpan<byte>))
            {
                hasReadOnlyByteSpan = true;
                break;
            }
        }

        if (!hasReadOnlyByteSpan)
        {
            return method.Invoke(null, args);
        }

        MethodInfo toSpan = typeof(ReadOnlySpan<byte>).GetMethod(
            "op_Implicit",
            BindingFlags.Public | BindingFlags.Static,
            [typeof(byte[])])
            ?? throw new NotSupportedException("Unable to resolve implicit byte[] to ReadOnlySpan<byte> conversion.");

        var dm = new DynamicMethod(
            $"fp_span_invoke_{method.Name}",
            typeof(object),
            [typeof(object?[])],
            typeof(CaseFixtureRunner).Module,
            skipVisibility: true);
        ILGenerator il = dm.GetILGenerator();

        for (int i = 0; i < parameters.Length; i++)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            Type paramType = parameters[i].ParameterType;
            if (paramType == typeof(ReadOnlySpan<byte>))
            {
                il.Emit(OpCodes.Castclass, typeof(byte[]));
                il.Emit(OpCodes.Call, toSpan);
            }
            else if (paramType.IsValueType)
            {
                il.Emit(OpCodes.Unbox_Any, paramType);
            }
            else
            {
                il.Emit(OpCodes.Castclass, paramType);
            }
        }

        il.Emit(OpCodes.Call, method);
        if (method.ReturnType == typeof(void))
        {
            il.Emit(OpCodes.Ldnull);
        }
        else if (method.ReturnType.IsValueType)
        {
            il.Emit(OpCodes.Box, method.ReturnType);
        }

        il.Emit(OpCodes.Ret);

        var invoker = dm.CreateDelegate<Func<object?[], object?>>();
        try
        {
            return invoker(args);
        }
        catch (Exception ex)
        {
            throw new TargetInvocationException(ex);
        }
    }

    public static bool ValuesEqual(object? expected, object? actual)
    {
        if (expected is byte[] expBytes && actual is byte[] actBytes)
        {
            return expBytes.AsSpan().SequenceEqual(actBytes);
        }

        if (expected is ReadOnlyMemory<byte> expMem && actual is ReadOnlyMemory<byte> actMem)
        {
            return expMem.Span.SequenceEqual(actMem.Span);
        }

        return Equals(expected, actual);
    }

    public static string FormatValue(object? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (value is byte[] bytes)
        {
            return Convert.ToHexStringLower(bytes);
        }

        if (value is ReadOnlyMemory<byte> mem)
        {
            return Convert.ToHexStringLower(mem.Span);
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null";
    }

    private static ExampleFailure? EvaluateSingleCase(
        MethodInfo method,
        ParameterInfo[] parameters,
        SpecCaseFixture caseFixture,
        Dictionary<string, string> constants,
        string? specDirectory,
        ulong? seedOverride)
    {
        var fenceSet = new HashSet<string>(caseFixture.FenceKeys, StringComparer.Ordinal);
        ulong seed = ResolveCaseSeed(seedOverride, caseFixture.Bindings);
        var recordedInputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ParameterInfo p in parameters)
        {
            string name = p.Name ?? string.Empty;
            if (caseFixture.Bindings.TryGetValue(name, out string? rawVal))
            {
                recordedInputs[name] = rawVal;
            }
        }

        IReadOnlyDictionary<string, string>? inputsMap = recordedInputs.Count > 0 ? recordedInputs : null;
        string? expectedRaw = caseFixture.Bindings.TryGetValue("returns", out string? rawRet) ? rawRet : null;

        try
        {
            object?[] args = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                string paramName = parameters[i].Name ?? string.Empty;
                if (!caseFixture.Bindings.TryGetValue(paramName, out string? rawArg))
                {
                    return new ExampleFailure(
                        $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) is missing binding for parameter '{paramName}'.",
                        inputsMap,
                        Expected: expectedRaw,
                        Seed: seed,
                        Line: caseFixture.LineNumber);
                }

                bool nullableRef = ExampleValueParser.IsNullableParam(parameters[i]);
                args[i] = ExampleValueParser.ParseValue(
                    rawArg,
                    parameters[i].ParameterType,
                    constants,
                    nullableRef,
                    specDirectory,
                    isRawFence: fenceSet.Contains(paramName));
            }

            if (method.ReturnType != typeof(void) && expectedRaw is null)
            {
                return new ExampleFailure(
                    $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) is missing required 'returns' binding.",
                    inputsMap,
                    Seed: seed,
                    Line: caseFixture.LineNumber);
            }

            object? expected = expectedRaw is null
                ? null
                : ExampleValueParser.ParseValue(
                    expectedRaw,
                    method.ReturnType,
                    constants,
                    ExampleValueParser.IsNullableParam(method.ReturnParameter),
                    specDirectory,
                    isRawFence: fenceSet.Contains("returns"));
            object? actual = InvokeStaticMethod(method, args);

            if (method.ReturnType != typeof(void) && !ValuesEqual(expected, actual))
            {
                string expectedText = FormatValue(expected);
                string actualText = FormatValue(actual);
                return new ExampleFailure(
                    $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) failed: expected '{expectedText}', got '{actualText}'.",
                    inputsMap,
                    expectedText,
                    actualText,
                    seed,
                    caseFixture.LineNumber);
            }

            if (caseFixture.Bindings.TryGetValue("stderr", out string? rawStderr))
            {
                string expectedStderr = (string)(ExampleValueParser.ParseValue(
                    rawStderr,
                    typeof(string),
                    constants,
                    false,
                    specDirectory,
                    isRawFence: fenceSet.Contains("stderr")) ?? string.Empty);
                if (!string.Equals(expectedStderr, string.Empty, StringComparison.Ordinal))
                {
                    return new ExampleFailure(
                        $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) failed: expected stderr '{expectedStderr}', got ''.",
                        inputsMap,
                        expectedStderr,
                        string.Empty,
                        seed,
                        caseFixture.LineNumber);
                }
            }

            return null;
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            return new ExampleFailure(
                $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) threw {inner.GetType().Name}: {inner.Message}",
                inputsMap,
                Expected: expectedRaw,
                Seed: seed,
                Line: caseFixture.LineNumber);
        }
        catch (Exception ex) when (ex is FormatException
            or OverflowException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException)
        {
            return new ExampleFailure(
                $"Case '{caseFixture.Label}' (line {caseFixture.LineNumber}) failed: {ex.Message}",
                inputsMap,
                Expected: expectedRaw,
                Seed: seed,
                Line: caseFixture.LineNumber);
        }
    }

    private static ulong ResolveCaseSeed(ulong? seedOverride, IReadOnlyDictionary<string, string> bindings)
    {
        if (seedOverride is ulong ov)
        {
            return ov;
        }

        if (bindings.TryGetValue("seed", out string? rawSeed))
        {
            string cleaned = rawSeed.Trim().Trim('`').Replace("_", string.Empty, StringComparison.Ordinal);
            if (ulong.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed))
            {
                return parsed;
            }
        }

        return 1UL;
    }
}
