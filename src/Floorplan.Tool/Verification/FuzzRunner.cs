using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="FuzzRunner"/> including its replay seed and concrete generated inputs.
/// </summary>
internal sealed record FuzzFailure(
    string Message,
    ulong? Seed = null,
    IReadOnlyDictionary<string, string>? Inputs = null);

/// <summary>
/// Executes VerifiedMark Level 2 <c>#### Fuzz (N runs, ...)</c> properties deterministically
/// against compiled <c>[FloorplanCore]</c> types with endpoint coverage and concrete witness reporting.
/// </summary>
internal static class FuzzRunner
{
    public static IReadOnlyList<FuzzFailure> RunFuzzProperties(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        IReadOnlyList<SpecConstant> constants,
        out int runsExecuted)
    {
        runsExecuted = 0;
        if (specFunction.FuzzProperties.Count == 0)
        {
            return [];
        }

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
            return [new FuzzFailure($"Failed to emit in-memory assembly for fuzz execution: {errors}")];
        }

        peStream.Position = 0;
        var loadContext = new FuzzLoadContext();
        try
        {
            Assembly assembly = loadContext.LoadFromStream(peStream);
            Type? targetType = assembly.GetType(typeFullName);
            if (targetType is null)
            {
                return [new FuzzFailure($"Compiled type '{typeFullName}' not found for fuzz execution.")];
            }

            return EvaluateAllProperties(assembly, targetType, specFunction, constants, out runsExecuted);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static List<FuzzFailure> EvaluateAllProperties(
        Assembly assembly,
        Type targetType,
        SpecFunction specFunction,
        IReadOnlyList<SpecConstant> constants,
        out int runsExecuted)
    {
        var failures = new List<FuzzFailure>();
        runsExecuted = 0;
        Dictionary<string, object?> baseEnv = BuildConstantEnvironment(constants);

        for (int propIdx = 0; propIdx < specFunction.FuzzProperties.Count; propIdx++)
        {
            SpecFuzzProperty prop = specFunction.FuzzProperties[propIdx];
            ulong rawSeed = ComputeDeterministicSeed($"{targetType.FullName}.{specFunction.Name}#{propIdx}");
            ulong seed = rawSeed == 0 ? 0x9E3779B97F4A7C15UL : rawSeed;
            ulong prng = seed;

            for (int run = 0; run < prop.Runs; run++)
            {
                runsExecuted++;
                var env = new Dictionary<string, object?>(baseEnv, StringComparer.Ordinal);
                var witnessInputs = new Dictionary<string, string>(StringComparer.Ordinal);
                var witnessParts = new List<string>(prop.Generators.Count);

                foreach (SpecFuzzGenerator gen in prop.Generators)
                {
                    object value = GenerateValue(gen, run, ref prng);
                    env[gen.Name] = value;
                    string formatted = FormatWitness(value);
                    witnessInputs[gen.Name] = formatted;
                    witnessParts.Add($"{gen.Name}={formatted}");
                }

                FuzzFailure? failure = EvaluatePropertyExpressions(assembly, targetType, prop, env, run, seed, witnessInputs, witnessParts);
                if (failure is not null)
                {
                    failures.Add(failure);
                    break;
                }
            }
        }

        return failures;
    }

    private static FuzzFailure? EvaluatePropertyExpressions(
        Assembly assembly,
        Type targetType,
        SpecFuzzProperty prop,
        Dictionary<string, object?> env,
        int run,
        ulong seed,
        Dictionary<string, string> witnessInputs,
        List<string> witnessParts)
    {
        foreach (string exprText in prop.Expressions)
        {
            try
            {
                object? result = FuzzExprEvaluator.Evaluate(exprText, assembly, targetType, env);
                if (result is not true)
                {
                    return new FuzzFailure(
                        $"Fuzz property '{exprText}' falsified on run {run + 1}/{prop.Runs} (seed={seed}, witness: {string.Join(", ", witnessParts)}).",
                        seed,
                        witnessInputs);
                }
            }
            catch (TargetInvocationException ex)
            {
                string inner = ex.InnerException?.Message ?? ex.Message;
                return new FuzzFailure(
                    $"Fuzz property '{exprText}' threw on run {run + 1}/{prop.Runs} (seed={seed}, witness: {string.Join(", ", witnessParts)}): {inner}",
                    seed,
                    witnessInputs);
            }
            catch (Exception ex) when (ex is FormatException
                or InvalidOperationException
                or InvalidCastException
                or NotSupportedException
                or DivideByZeroException
                or OverflowException
                or ArgumentException
                or AmbiguousMatchException)
            {
                return new FuzzFailure(
                    $"Fuzz property '{exprText}' failed on run {run + 1}/{prop.Runs} (seed={seed}, witness: {string.Join(", ", witnessParts)}): {ex.Message}",
                    seed,
                    witnessInputs);
            }
        }

        return null;
    }

    private static Dictionary<string, object?> BuildConstantEnvironment(IReadOnlyList<SpecConstant> constants)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (constants.Count == 0)
        {
            return map;
        }

        Dictionary<string, ContractExpr> parsed = ContractExprRewriter.ParseConstants(constants);
        foreach ((string name, ContractExpr expr) in parsed)
        {
            map[name] = expr switch
            {
                IntLiteralExpr i => i.Value,
                HexLiteralExpr h => unchecked((long)h.Value),
                DecimalLiteralExpr d => d.Value,
                BoolLiteralExpr b => b.Value,
                StringLiteralExpr s => s.Value,
                UnaryContractExpr { Operator: ContractUnaryOp.Negate, Operand: IntLiteralExpr i } => checked(-i.Value),
                UnaryContractExpr { Operator: ContractUnaryOp.Negate, Operand: DecimalLiteralExpr d } => -d.Value,
                _ => null,
            };
        }

        return map;
    }

    private static object GenerateValue(SpecFuzzGenerator gen, int run, ref ulong state)
    {
        if (gen.Kind is "int" or "long")
        {
            long val = run switch
            {
                0 => gen.Min,
                1 => gen.Max,
                _ => NextInRange(gen.Min, gen.Max, ref state),
            };
            return gen.Kind == "int" ? checked((int)val) : val;
        }

        int len = checked((int)(run switch
        {
            0 => gen.Min,
            1 => gen.Max,
            _ => NextInRange(gen.Min, gen.Max, ref state),
        }));

        if (string.Equals(gen.Kind, "bytes", StringComparison.Ordinal))
        {
            byte[] buffer = new byte[len];
            for (int i = 0; i < len; i++)
            {
                buffer[i] = (byte)(NextUInt64(ref state) & 0xFFUL);
            }

            return buffer;
        }

        var sb = new StringBuilder(len);
        for (int i = 0; i < len; i++)
        {
            int ch = checked((int)NextInRange(32, 126, ref state));
            sb.Append((char)ch);
        }

        return sb.ToString();
    }

    private static long NextInRange(long min, long max, ref ulong state)
    {
        if (min >= max)
        {
            return min;
        }

        ulong span = unchecked((ulong)(max - min) + 1UL);
        ulong next = NextUInt64(ref state);
        ulong offset = span == 0 ? next : next % span;
        return unchecked(min + (long)offset);
    }

    private static ulong NextUInt64(ref ulong state)
    {
        state ^= state >> 12;
        state ^= state << 25;
        state ^= state >> 27;
        return unchecked(state * 2685821657736338717UL);
    }

    private static ulong ComputeDeterministicSeed(string key)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in key)
        {
            hash ^= ch;
            hash = unchecked(hash * 1099511628211UL);
        }

        return hash;
    }

    private static string FormatWitness(object value)
    {
        return value switch
        {
            string s => $"\"{s}\"",
            byte[] bytes => $"bytes[{bytes.Length}]",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
        };
    }

    private sealed class FuzzLoadContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
