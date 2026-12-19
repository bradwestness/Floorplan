using System.Globalization;
using System.Reflection;
using System.Text;
using Floorplan.Spec;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="SimulateRunner"/> including the deterministic replay seed.
/// </summary>
internal sealed record SimulateFailure(
    string Message,
    ulong? Seed = null,
    string? Expected = null,
    string? Actual = null);

/// <summary>
/// Executes VerifiedMark Core v0.2 <c>#### Simulate (N seeds, seed_start: M)</c> blocks
/// across sequential Faultline <see cref="FaultlineVirtualHost"/> worlds, enforcing the normative
/// two-run Replay Determinism Gate on the first seed.
/// </summary>
internal static class SimulateRunner
{
    public static IReadOnlyList<SimulateFailure> RunSimulations(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        IReadOnlyList<SpecConstant> constants,
        out int seedsExecuted,
        EmittedCoreAssembly? emittedAssembly = null,
        ulong? seedOverride = null)
    {
        seedsExecuted = 0;
        if (specFunction.Simulations.Count == 0)
        {
            return [];
        }

        EmittedCoreAssembly? ownedAssembly = null;
        try
        {
            EmittedCoreAssembly targetAssembly = emittedAssembly ?? (ownedAssembly = new EmittedCoreAssembly(compilation));
            if (!targetAssembly.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
            {
                return [new SimulateFailure($"Failed to emit in-memory assembly for simulation execution: {emitError}")];
            }

            Type? targetType = assembly.GetType(typeFullName);
            if (targetType is null)
            {
                return [new SimulateFailure($"Compiled type '{typeFullName}' not found for simulation execution.")];
            }

            Dictionary<string, object?> baseEnv = BuildConstantEnvironment(constants);
            var failures = new List<SimulateFailure>();
            foreach (SpecSimulation sim in specFunction.Simulations)
            {
                SpecSimulation effectiveSim = seedOverride is ulong ov ? sim with { SeedStart = ov } : sim;
                SimulateFailure? failure = ExecuteSimulationBlock(assembly, targetType, effectiveSim, baseEnv, ref seedsExecuted);
                if (failure is not null)
                {
                    failures.Add(failure);
                }
            }

            return failures;
        }
        finally
        {
            ownedAssembly?.Dispose();
        }
    }

    private static SimulateFailure? ExecuteSimulationBlock(
        Assembly assembly,
        Type targetType,
        SpecSimulation sim,
        Dictionary<string, object?> baseEnv,
        ref int seedsExecuted)
    {
        if (!TryParsePreState(sim, out List<ParsedScenarioClause> setupClauses, out DateTimeOffset? startTime, out SimulateFailure? parseFailure))
        {
            return parseFailure;
        }

        // Normative Replay Determinism Gate (VerifiedMark Core v0.2 §8.5):
        // Execute the first seed twice in isolated Faultline worlds and assert identical outcomes and state.
        seedsExecuted++;
        SeedRunResult firstRun = ExecuteSeed(assembly, targetType, sim, sim.SeedStart, baseEnv, setupClauses, startTime);
        if (firstRun.Failure is not null)
        {
            return firstRun.Failure;
        }

        SeedRunResult replayRun = ExecuteSeed(assembly, targetType, sim, sim.SeedStart, baseEnv, setupClauses, startTime);
        if (replayRun.Failure is not null)
        {
            return new SimulateFailure(
                $"Replay determinism gate failed on seed {sim.SeedStart}: first run passed but replay failed ({replayRun.Failure.Message}).",
                Seed: sim.SeedStart,
                Expected: "deterministic replay",
                Actual: replayRun.Failure.Actual);
        }

        if (!string.Equals(firstRun.Fingerprint, replayRun.Fingerprint, StringComparison.Ordinal))
        {
            return new SimulateFailure(
                $"Replay determinism gate failed on seed {sim.SeedStart} (line {sim.LineNumber}): two runs with identical seed produced divergent results or virtual host state.",
                Seed: sim.SeedStart,
                Expected: firstRun.Fingerprint,
                Actual: replayRun.Fingerprint);
        }

        // Sweep remaining sequential seeds.
        for (int offset = 1; offset < sim.Seeds; offset++)
        {
            ulong seed;
            try
            {
                seed = checked(sim.SeedStart + (ulong)offset);
            }
            catch (OverflowException)
            {
                return new SimulateFailure(
                    $"Simulation seed sweep overflowed UInt64 starting at seed_start={sim.SeedStart} (line {sim.LineNumber}).",
                    Seed: sim.SeedStart);
            }

            seedsExecuted++;
            SeedRunResult result = ExecuteSeed(assembly, targetType, sim, seed, baseEnv, setupClauses, startTime);
            if (result.Failure is not null)
            {
                return result.Failure;
            }
        }

        return null;
    }

    private static bool TryParsePreState(
        SpecSimulation sim,
        out List<ParsedScenarioClause> setupClauses,
        out DateTimeOffset? startTime,
        out SimulateFailure? failure)
    {
        setupClauses = [];
        startTime = null;
        failure = null;

        try
        {
            foreach (string rawGiven in sim.Given)
            {
                ParsedScenarioClause clause = ScenarioClauseParser.ParseGiven(rawGiven);
                if (clause is GivenClockClause clock)
                {
                    if (startTime is not null)
                    {
                        failure = new SimulateFailure($"Simulation (line {sim.LineNumber}): duplicate 'Given clock = ...' directive.");
                        return false;
                    }

                    startTime = clock.StartTime;
                }

                setupClauses.Add(clause);
            }

            foreach (string rawFault in sim.Faults)
            {
                setupClauses.Add(ScenarioFaultParser.ParseFault(rawFault));
            }

            return true;
        }
        catch (FormatException ex)
        {
            failure = new SimulateFailure($"Simulation (line {sim.LineNumber}): {ex.Message}");
            return false;
        }
    }

    private static SeedRunResult ExecuteSeed(
        Assembly assembly,
        Type targetType,
        SpecSimulation sim,
        ulong seed,
        Dictionary<string, object?> baseEnv,
        IReadOnlyList<ParsedScenarioClause> setupClauses,
        DateTimeOffset? startTime)
    {
        using FaultlineVirtualHost host = FaultlineVirtualHost.Create(seed, startTime);
        foreach (ParsedScenarioClause setup in setupClauses)
        {
            _ = ScenarioFaultParser.TryApplySetupOrFault(host, setup);
        }
        object? instance;
        try
        {
            instance = host.CreateTargetInstance(targetType);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new SeedRunResult(
                new SimulateFailure($"Simulation (line {sim.LineNumber}, seed {seed}): failed to construct '{targetType.Name}': {ex.Message}", Seed: seed),
                Fingerprint: string.Empty);
        }

        var env = new Dictionary<string, object?>(baseEnv, StringComparer.Ordinal)
        {
            ["seed"] = seed <= (ulong)long.MaxValue ? checked((long)seed) : (object)seed,
        };

        var invokedResults = new StringBuilder();
        object? InvokeOnHost(string methodName, List<object?> args)
        {
            MethodInfo? method = targetType
                .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                .FirstOrDefault(m => string.Equals(m.Name, methodName, StringComparison.Ordinal) && m.GetParameters().Length == args.Count);
            if (method is null)
            {
                return FuzzExprEvaluator.UnhandledCustomMethod;
            }

            ParameterInfo[] parameters = method.GetParameters();
            object?[] converted = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                converted[i] = FuzzValueOps.CoerceArgument(args[i], parameters[i].ParameterType);
            }

            object? result = host.ExecuteMethod(method.IsStatic ? null : instance, method, converted);
            string formatted = FormatFingerprintValue(result, depth: 0);
            invokedResults.Append(methodName).Append('#').Append(formatted.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(formatted).Append('|');
            return result;
        }

        foreach (SpecSimulateStatement stmt in sim.Statements)
        {
            try
            {
                if (stmt.IsBinding && stmt.BindingName is not null)
                {
                    object? boundValue = FuzzExprEvaluator.Evaluate(stmt.Expression, assembly, targetType, env, InvokeOnHost);
                    env[stmt.BindingName] = boundValue;
                    continue;
                }

                object? outcome = FuzzExprEvaluator.Evaluate(stmt.Expression, assembly, targetType, env, InvokeOnHost);
                if (!FuzzValueOps.ToBool(outcome))
                {
                    return new SeedRunResult(
                        new SimulateFailure(
                            $"Simulation property `{stmt.Expression}` failed on seed {seed} (line {stmt.LineNumber}).",
                            Seed: seed,
                            Expected: "true",
                            Actual: FormatValue(outcome)),
                        Fingerprint: string.Empty);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                string kindLabel = stmt.IsBinding ? $"binding `let {stmt.BindingName} = {stmt.Expression}`" : $"property `{stmt.Expression}`";
                return new SeedRunResult(
                    new SimulateFailure(
                        $"Simulation {kindLabel} threw {ex.GetType().Name} on seed {seed} (line {stmt.LineNumber}): {ex.Message}",
                        Seed: seed,
                        Actual: $"{ex.GetType().Name}: {ex.Message}"),
                    Fingerprint: string.Empty);
            }
        }

        string fingerprint = $"{invokedResults}|{host.CaptureStateDigest()}";
        return new SeedRunResult(Failure: null, Fingerprint: fingerprint);
    }

    private static Dictionary<string, object?> BuildConstantEnvironment(IReadOnlyList<SpecConstant> constants)
    {
        var env = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (SpecConstant c in constants)
        {
            string raw = c.RawValue.Trim();
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
            {
                env[c.Name] = l;
            }
            else if (bool.TryParse(raw, out bool b))
            {
                env[c.Name] = b;
            }
            else if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d))
            {
                env[c.Name] = d;
            }
        }

        return env;
    }

    private static string FormatFingerprintValue(object? value, int depth)
    {
        if (value is null)
        {
            return "<null>";
        }

        if (depth >= 4)
        {
            return "<depth>";
        }

        if (value is string s)
        {
            return $"str#{s.Length}:{s}";
        }

        if (value is byte[] bytes)
        {
            return $"bytes#{bytes.Length}:{Convert.ToHexString(bytes)}";
        }

        if (value is IFormattable f)
        {
            return $"{value.GetType().Name}:{f.ToString(null, CultureInfo.InvariantCulture)}";
        }

        if (value is System.Collections.IEnumerable seq)
        {
            var sb = new StringBuilder("[");
            foreach (object? item in seq)
            {
                string part = FormatFingerprintValue(item, depth + 1);
                sb.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append(',');
            }

            sb.Append(']');
            return sb.ToString();
        }

        Type type = value.GetType();
        MethodInfo? toStringMethod = type.GetMethod("ToString", Type.EmptyTypes);
        if (toStringMethod is not null && toStringMethod.DeclaringType != typeof(object))
        {
            return $"{type.Name}:{value}";
        }

        var objSb = new StringBuilder(type.Name).Append('{');
        foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(static p => p.Name, StringComparer.Ordinal))
        {
            if (prop.CanRead && prop.GetIndexParameters().Length == 0)
            {
                string pv = FormatFingerprintValue(prop.GetValue(value), depth + 1);
                objSb.Append(prop.Name).Append('=').Append(pv.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(pv).Append(';');
            }
        }

        objSb.Append('}');
        return objSb.ToString();
    }

    private static string FormatValue(object? value)
    {
        return value switch
        {
            null => "null",
            byte[] bytes => Convert.ToHexString(bytes),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    private readonly record struct SeedRunResult(SimulateFailure? Failure, string Fingerprint);
}
