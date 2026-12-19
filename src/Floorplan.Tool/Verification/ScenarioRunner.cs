using System.Reflection;
using Floorplan.Spec;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="ScenarioRunner"/> for a <c>#### Scenario:</c> step.
/// </summary>
internal sealed record ScenarioFailure(
    string Message,
    ulong? Seed = null,
    string? Expected = null,
    string? Actual = null);

/// <summary>
/// Mutable execution state shared across steps of a single <c>#### Scenario:</c> run.
/// </summary>
internal sealed class ScenarioExecutionState(
    Assembly assembly,
    Type targetType,
    object? instance,
    FaultlineVirtualHost host,
    string label,
    Dictionary<string, string> constants,
    IReadOnlyList<SpecFunction> specFunctions,
    ulong? witnessSeed)
{
    public Assembly Assembly { get; } = assembly;

    public Type TargetType { get; } = targetType;

    public object? Instance { get; set; } = instance;

    public FaultlineVirtualHost Host { get; } = host;

    public string Label { get; } = label;

    public Dictionary<string, string> Constants { get; } = constants;

    public IReadOnlyList<SpecFunction> SpecFunctions { get; } = specFunctions;

    public ulong? WitnessSeed { get; } = witnessSeed;

    public bool HasInvoked { get; set; }

    public object? LastReturn { get; set; }

    public Type LastReturnType { get; set; } = typeof(object);

    public Exception? LastException { get; set; }

    public string? LastExceptionMethod { get; set; }

    public int LastExceptionLine { get; set; }

    public bool LastFailureSettled { get; set; }
}

/// <summary>
/// Executes VerifiedMark Core v0.2 <c>#### Scenario:</c> blocks against compiled
/// <c>[FloorplanSpec]</c> types inside isolated Faultline
/// <see cref="FaultlineVirtualHost"/> instances.
/// </summary>
internal static class ScenarioRunner
{
    public static IReadOnlyList<ScenarioFailure> RunScenarios(
        CSharpCompilation compilation,
        string typeFullName,
        SpecFunction specFunction,
        IReadOnlyList<SpecConstant> constants,
        out int scenariosExecuted,
        EmittedCoreAssembly? emittedAssembly = null,
        IReadOnlyList<SpecFunction>? allSpecFunctions = null)
    {
        scenariosExecuted = 0;
        if (specFunction.Scenarios.Count == 0)
        {
            return [];
        }

        EmittedCoreAssembly? ownedAssembly = null;
        try
        {
            EmittedCoreAssembly targetAssembly = emittedAssembly ?? (ownedAssembly = new EmittedCoreAssembly(compilation));
            if (!targetAssembly.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
            {
                return [new ScenarioFailure($"Failed to emit in-memory assembly for scenario execution: {emitError}")];
            }

            Type? targetType = assembly.GetType(typeFullName);
            if (targetType is null)
            {
                return [new ScenarioFailure($"Compiled type '{typeFullName}' not found for scenario execution.")];
            }

            Dictionary<string, string> constantMap = BuildConstantMap(constants);
            IReadOnlyList<SpecFunction> specFunctions = allSpecFunctions ?? [specFunction];
            var failures = new List<ScenarioFailure>();
            foreach (SpecScenario scenario in specFunction.Scenarios)
            {
                scenariosExecuted++;
                ScenarioFailure? failure = ExecuteScenario(assembly, targetType, scenario, constantMap, specFunctions);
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

    private static ScenarioFailure? ExecuteScenario(
        Assembly assembly,
        Type targetType,
        SpecScenario scenario,
        Dictionary<string, string> constants,
        IReadOnlyList<SpecFunction> specFunctions)
    {
        if (scenario.Steps.Count == 0)
        {
            return new ScenarioFailure($"Scenario '{scenario.Label}' declared no Given/When/Then steps.");
        }

        if (!TryParseSteps(scenario, out List<(SpecScenarioStep Raw, ParsedScenarioClause Parsed)> parsedSteps, out ulong seed, out bool hasSeed, out DateTimeOffset? startTime, out ScenarioFailure? parseError))
        {
            return parseError;
        }

        using FaultlineVirtualHost host = FaultlineVirtualHost.Create(seed, startTime);
        object? instance;
        try
        {
            instance = host.CreateTargetInstance(targetType);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ScenarioFailure(
                $"Scenario '{scenario.Label}': failed to construct '{targetType.Name}': {ex.Message}",
                Seed: hasSeed ? seed : null);
        }

        var state = new ScenarioExecutionState(assembly, targetType, instance, host, scenario.Label, constants, specFunctions, hasSeed ? seed : null);
        foreach ((SpecScenarioStep raw, ParsedScenarioClause clause) in parsedSteps)
        {
            if (raw.Kind is "Given" or "When" or "Fault")
            {
                ScenarioFailure? unsettled = EnsurePreviousFailureSettled(state);
                if (unsettled is not null)
                {
                    return unsettled;
                }
            }

            ScenarioFailure? stepFailure = ExecuteStep(state, raw.LineNumber, clause);
            if (stepFailure is not null)
            {
                return stepFailure;
            }
        }

        return EnsurePreviousFailureSettled(state);
    }

    private static ScenarioFailure? EnsurePreviousFailureSettled(ScenarioExecutionState state)
    {
        if (state.LastException is null || state.LastFailureSettled)
        {
            return null;
        }

        Exception ex = state.LastException;
        return new ScenarioFailure(
            $"Scenario '{state.Label}' (line {state.LastExceptionLine}): '{state.LastExceptionMethod}' threw {ex.GetType().Name}: {ex.Message}",
            Seed: state.WitnessSeed,
            Actual: $"{ex.GetType().Name}: {ex.Message}");
    }

    private static bool TryParseSteps(
        SpecScenario scenario,
        out List<(SpecScenarioStep Raw, ParsedScenarioClause Parsed)> parsedSteps,
        out ulong seed,
        out bool hasSeed,
        out DateTimeOffset? startTime,
        out ScenarioFailure? error)
    {
        parsedSteps = [];
        seed = 1;
        hasSeed = false;
        startTime = null;
        error = null;

        bool seenWhenOrThen = false;
        foreach (SpecScenarioStep step in scenario.Steps)
        {
            try
            {
                ParsedScenarioClause clause = step.Kind switch
                {
                    "Given" => ScenarioClauseParser.ParseGiven(step.Expression),
                    "When" => ScenarioClauseParser.ParseWhen(step.Expression),
                    "Then" => ScenarioClauseParser.ParseThen(step.Expression),
                    "Fault" => ScenarioFaultParser.ParseFault(step.Expression),
                    _ => throw new FormatException($"Unknown scenario step kind '{step.Kind}'."),
                };
                if (!ValidateHeaderOrder(scenario.Label, step.LineNumber, clause, seenWhenOrThen, ref seed, ref hasSeed, ref startTime, out error))
                {
                    return false;
                }

                if (step.Kind is "When" or "Then")
                {
                    seenWhenOrThen = true;
                }

                parsedSteps.Add((step, clause));
            }
            catch (FormatException ex)
            {
                error = new ScenarioFailure($"Scenario '{scenario.Label}' (line {step.LineNumber}): {ex.Message}");
                return false;
            }
        }

        return true;
    }

    private static bool ValidateHeaderOrder(
        string label,
        int lineNumber,
        ParsedScenarioClause clause,
        bool seenWhenOrThen,
        ref ulong seed,
        ref bool hasSeed,
        ref DateTimeOffset? startTime,
        out ScenarioFailure? error)
    {
        error = null;
        if (clause is GivenSeedClause seedClause)
        {
            if (seenWhenOrThen)
            {
                error = new ScenarioFailure($"Scenario '{label}' (line {lineNumber}): 'Given seed = ...' must appear before any 'When' or 'Then' step.");
                return false;
            }

            if (hasSeed)
            {
                error = new ScenarioFailure($"Scenario '{label}' (line {lineNumber}): duplicate 'Given seed = ...' directive in scenario.");
                return false;
            }

            seed = seedClause.Seed;
            hasSeed = true;
        }
        else if (clause is GivenClockClause clockClause)
        {
            if (seenWhenOrThen)
            {
                error = new ScenarioFailure($"Scenario '{label}' (line {lineNumber}): 'Given clock = ...' must appear before any 'When' or 'Then' step.");
                return false;
            }

            if (startTime is not null)
            {
                error = new ScenarioFailure($"Scenario '{label}' (line {lineNumber}): duplicate 'Given clock = ...' directive in scenario.");
                return false;
            }

            startTime = clockClause.StartTime;
        }

        return true;
    }

    private static ScenarioFailure? ExecuteStep(ScenarioExecutionState state, int lineNumber, ParsedScenarioClause clause)
    {
        if (ScenarioFaultParser.TryApplySetupOrFault(state.Host, clause))
        {
            return null;
        }

        switch (clause)
        {
            case WhenAdvanceClockClause advance:
                state.Host.AdvanceClock(advance.Duration);
                return null;
            case WhenCrashClause:
                return ExecuteCrash(state, lineNumber);
            case WhenInvokeClause whenClause:
                return ExecuteWhen(state, lineNumber, whenClause);
            default:
                return ScenarioAssertions.Evaluate(state, lineNumber, clause);
        }
    }

    private static ScenarioFailure? ExecuteCrash(ScenarioExecutionState state, int lineNumber)
    {
        try
        {
            state.Host.CrashAndRestart();
            state.Instance = state.Host.CreateTargetInstance(state.TargetType);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): failed to restart '{state.TargetType.Name}' after crash: {ex.Message}",
                Seed: state.WitnessSeed);
        }
    }

    private static ScenarioFailure? ExecuteWhen(ScenarioExecutionState state, int lineNumber, WhenInvokeClause whenClause)
    {
        MethodInfo? method = ResolveMethod(state.TargetType, whenClause.MethodName, whenClause.RawArguments.Count);
        if (method is null)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): method '{whenClause.MethodName}' with {whenClause.RawArguments.Count} parameter(s) was not found on '{state.TargetType.Name}'.",
                Seed: state.WitnessSeed);
        }

        ParameterInfo[] parameters = method.GetParameters();
        object?[] args = new object?[parameters.Length];
        try
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                args[i] = ScenarioAssertions.ParseTypedValue(whenClause.RawArguments[i], parameters[i].ParameterType, state.Constants);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): failed to parse argument for '{whenClause.MethodName}': {ex.Message}",
                Seed: state.WitnessSeed);
        }

        if (!ScenarioFaultClassifier.TryCheckPreconditions(
                state.SpecFunctions,
                method,
                args,
                state.Assembly,
                state.TargetType,
                state.Constants,
                out string? violatedPrecondition))
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): precondition violated for '{whenClause.MethodName}' ('Given {violatedPrecondition}'); violated preconditions cannot satisfy 'fails with'.",
                Seed: state.WitnessSeed);
        }

        state.LastException = null;
        state.LastExceptionMethod = null;
        state.LastExceptionLine = 0;
        state.LastFailureSettled = false;

        try
        {
            state.Host.BeginInvocationStep();
            state.LastReturn = state.Host.ExecuteMethod(method.IsStatic ? null : state.Instance, method, args);
            state.LastReturnType = VirtualHostInvoker.UnwrapAsyncReturnType(method.ReturnType);
            state.HasInvoked = true;
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ScenarioFaultClassifier.IsModeledFailure(ex, state.Host, out _))
            {
                state.LastReturn = null;
                state.LastReturnType = typeof(void);
                state.LastException = ex;
                state.LastExceptionMethod = whenClause.MethodName;
                state.LastExceptionLine = lineNumber;
                state.LastFailureSettled = false;
                state.HasInvoked = true;
                return null;
            }

            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): '{whenClause.MethodName}' threw non-modeled {ex.GetType().Name}: {ex.Message}",
                Seed: state.WitnessSeed,
                Actual: $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static MethodInfo? ResolveMethod(Type targetType, string name, int argCount)
    {
        return targetType
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal) && m.GetParameters().Length == argCount);
    }

    private static Dictionary<string, string> BuildConstantMap(IReadOnlyList<SpecConstant> constants)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SpecConstant constant in constants)
        {
            map[constant.Name] = constant.RawValue;
        }

        return map;
    }
}
