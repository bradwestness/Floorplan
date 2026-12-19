using System.Reflection;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured failure reported by <see cref="SequenceRunner"/> when a Mermaid
/// <c>sequenceDiagram</c> interaction check fails.
/// </summary>
internal sealed record SequenceFailure(
    string Target,
    string Message,
    ulong Seed,
    string? Expected = null,
    string? Actual = null,
    int? Line = null);

/// <summary>
/// Executes VerifiedMark Core §9.2 Mermaid <c>sequenceDiagram</c> blocks (<c>## Sequence</c> and
/// <c>#### Sequence</c>), resolving participants, rejecting ambiguous duplicate exports,
/// verifying call return values and <c>Note ...: stdout "..."</c> assertions under deterministic seeds.
/// </summary>
internal static class SequenceRunner
{
    public static void RunAndRecordSequences(
        string specPath,
        string specFileName,
        FloorplanSpec spec,
        IReadOnlyDictionary<string, FloorplanSpec> workspaceSpecs,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        EmittedCoreAssembly emittedAssembly,
        ulong? seedOverride,
        List<VerifyIssue> issues,
        ref int scenariosPassed,
        string? workspaceRoot = null)
    {
        IReadOnlyList<SequenceFailure> failures = RunSequences(
            specPath,
            spec,
            workspaceSpecs,
            coreMap,
            shellMap,
            emittedAssembly,
            seedOverride,
            out int executed,
            workspaceRoot);
        foreach (SequenceFailure failure in failures)
        {
            issues.Add(new VerifyIssue(
                "scenario",
                specFileName,
                failure.Target,
                failure.Message,
                WitnessSeed: failure.Seed,
                Expected: failure.Expected,
                Actual: failure.Actual,
                Line: failure.Line));
        }

        scenariosPassed += Math.Max(0, executed - failures.Count);
    }

    public static IReadOnlyList<SequenceFailure> RunSequences(
        string specPath,
        FloorplanSpec spec,
        IReadOnlyDictionary<string, FloorplanSpec> parsedSpecs,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        EmittedCoreAssembly emittedAssembly,
        ulong? seedOverride,
        out int sequencesExecuted,
        string? workspaceRoot = null)
    {
        sequencesExecuted = 0;
        if (spec.Sequences.Count == 0)
        {
            return [];
        }

        if (!emittedAssembly.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
        {
            return [new SequenceFailure(spec.Name, $"Failed to emit in-memory assembly for sequence execution: {emitError}", seedOverride ?? 1UL)];
        }

        string fullSpecPath = Path.GetFullPath(specPath);
        string? specDirectory = Path.GetDirectoryName(fullSpecPath);
        Dictionary<string, string> constants = BuildConstantMap(spec.Constants);
        List<SequenceParticipantCandidate> candidates = CollectCandidates(assembly, parsedSpecs, coreMap, shellMap, workspaceRoot);
        var failures = new List<SequenceFailure>();

        foreach (SpecSequence seq in spec.Sequences)
        {
            sequencesExecuted++;
            ulong seed = seedOverride ?? seq.Seed ?? 1UL;
            SequenceFailure? failure = ExecuteSingleSequence(seq, spec.Name, fullSpecPath, candidates, constants, specDirectory, seed);
            if (failure is not null)
            {
                failures.Add(failure);
            }
        }

        return failures;
    }

    private static SequenceFailure? ExecuteSingleSequence(
        SpecSequence seq,
        string specName,
        string localSpecPath,
        List<SequenceParticipantCandidate> candidates,
        Dictionary<string, string> constants,
        string? specDirectory,
        ulong seed)
    {
        string label = string.IsNullOrWhiteSpace(seq.Label) ? specName : seq.Label;
        using FaultlineVirtualHost host = FaultlineVirtualHost.Create(seed, startTime: null);
        var state = new SequenceExecutionState(label, localSpecPath, candidates, constants, specDirectory, seed, host);

        foreach (string rawLine in seq.Lines)
        {
            if (!SequenceDiagramParser.TryParseLine(rawLine, out SequenceStep? step, out string? parseError))
            {
                return new SequenceFailure(label, $"Sequence '{label}': {parseError}", seed, Line: seq.LineNumber);
            }

            if (step is null)
            {
                continue;
            }

            SequenceFailure? stepFailure = ExecuteStep(state, step, seq.LineNumber);
            if (stepFailure is not null)
            {
                return stepFailure;
            }
        }

        return null;
    }

    private static SequenceFailure? ExecuteStep(SequenceExecutionState state, SequenceStep step, int lineNumber)
    {
        return step switch
        {
            SequenceParticipantStep p => RegisterParticipant(state, p),
            SequenceStdoutNoteStep n => VerifyStdoutNote(state, n, lineNumber),
            SequenceReturnStep r => VerifyReturn(state, r, lineNumber),
            SequenceCallStep c => ExecuteCall(state, c, lineNumber),
            _ => new SequenceFailure(state.Label, $"Sequence '{state.Label}': unsupported sequence step.", state.Seed, Line: lineNumber),
        };
    }

    private static SequenceFailure? RegisterParticipant(SequenceExecutionState state, SequenceParticipantStep p)
    {
        state.Aliases[p.Alias] = p.Target;
        return null;
    }

    private static SequenceFailure? VerifyStdoutNote(SequenceExecutionState state, SequenceStdoutNoteStep note, int lineNumber)
    {
        if (state.LastCall is null)
        {
            return new SequenceFailure(state.Label, $"Sequence '{state.Label}': stdout note requires a preceding call.", state.Seed, Line: lineNumber);
        }

        if (!string.Equals(state.LastCall.Stdout, note.ExpectedStdout, StringComparison.Ordinal))
        {
            return new SequenceFailure(
                state.LastCall.FnName,
                $"Sequence '{state.Label}': stdout mismatch after '{state.LastCall.FnName}': expected '{note.ExpectedStdout}', got '{state.LastCall.Stdout}'.",
                state.Seed,
                note.ExpectedStdout,
                state.LastCall.Stdout,
                lineNumber);
        }

        return null;
    }

    private static SequenceFailure? ExecuteCall(SequenceExecutionState state, SequenceCallStep call, int lineNumber)
    {
        if (!TryResolveParticipantAndMethod(state, call.Callee, call.FunctionName, call.RawArguments.Count, out SequenceParticipantCandidate? candidate, out MethodInfo? method, out string? resolveError)
            || candidate is null
            || method is null)
        {
            return new SequenceFailure(call.FunctionName, $"Sequence '{state.Label}': {resolveError}", state.Seed, Line: lineNumber);
        }

        ParameterInfo[] parameters = method.GetParameters();
        object?[] args = new object?[parameters.Length];
        try
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                bool nullableRef = ExampleValueParser.IsNullableParam(parameters[i]);
                args[i] = ExampleValueParser.ParseValue(call.RawArguments[i], parameters[i].ParameterType, state.Constants, nullableRef, state.SpecDirectory);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException or InvalidOperationException or IOException)
        {
            return new SequenceFailure(call.FunctionName, $"Sequence '{state.Label}': failed to parse arguments for '{call.FunctionName}': {ex.Message}", state.Seed, Line: lineNumber);
        }

        object? instance = null;
        if (!method.IsStatic && !state.Instances.TryGetValue(candidate.ClrType, out instance))
        {
            try
            {
                instance = VirtualHostInvoker.CreateTargetInstance(state.Host, candidate.ClrType);
                state.Instances[candidate.ClrType] = instance;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TargetInvocationException)
            {
                return new SequenceFailure(call.FunctionName, $"Sequence '{state.Label}': failed to instantiate '{candidate.ClrType.Name}': {ex.Message}", state.Seed, Line: lineNumber);
            }
        }

        state.Host.BeginInvocationStep();
        try
        {
            object? actual = state.Host.ExecuteMethod(instance, method, args);
            string stdoutDelta = state.Host.StepStdout;
            Type effectiveReturn = VirtualHostInvoker.UnwrapAsyncReturnType(method.ReturnType);
            state.LastCall = new PendingCall(call.Caller, call.Callee, call.FunctionName, effectiveReturn, method.ReturnParameter, actual, stdoutDelta);
            return null;
        }
        catch (Exception ex)
        {
            return new SequenceFailure(call.FunctionName, $"Sequence '{state.Label}': call '{call.FunctionName}' threw {ex.GetType().Name}: {ex.Message}", state.Seed, Line: lineNumber);
        }
    }

    private static SequenceFailure? VerifyReturn(SequenceExecutionState state, SequenceReturnStep ret, int lineNumber)
    {
        if (state.LastCall is not PendingCall lastCall)
        {
            return new SequenceFailure(state.Label, $"Sequence '{state.Label}': return assertion '{ret.From}-->>{ret.To}: {ret.ExpectedExpression}' has no preceding call.", state.Seed, Line: lineNumber);
        }

        if (!string.Equals(lastCall.Callee, ret.From, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(lastCall.Caller, ret.To, StringComparison.OrdinalIgnoreCase))
        {
            return new SequenceFailure(
                lastCall.FnName,
                $"Sequence '{state.Label}': expected return from '{lastCall.Callee}' to '{lastCall.Caller}', found '{ret.From}-->>{ret.To}'.",
                state.Seed,
                Line: lineNumber);
        }

        string trimmed = ret.ExpectedExpression.Trim();
        if (string.Equals(trimmed, "_", StringComparison.Ordinal) || string.Equals(trimmed, "any", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (lastCall.ReturnType == typeof(void))
        {
            if (string.Equals(trimmed, "unit", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "void", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new SequenceFailure(
                lastCall.FnName,
                $"Sequence '{state.Label}': expected void/unit return for '{lastCall.FnName}', got assertion '{trimmed}'.",
                state.Seed,
                trimmed,
                "unit",
                lineNumber);
        }

        try
        {
            bool nullable = ExampleValueParser.IsNullableParam(lastCall.ReturnParameter);
            object? expected = ExampleValueParser.ParseValue(trimmed, lastCall.ReturnType, state.Constants, nullable, state.SpecDirectory);
            if (!CaseFixtureRunner.ValuesEqual(expected, lastCall.ReturnValue))
            {
                string expText = CaseFixtureRunner.FormatValue(expected);
                string actText = CaseFixtureRunner.FormatValue(lastCall.ReturnValue);
                return new SequenceFailure(
                    lastCall.FnName,
                    $"Sequence '{state.Label}': call '{lastCall.FnName}' returned '{actText}', expected '{expText}'.",
                    state.Seed,
                    expText,
                    actText,
                    lineNumber);
            }

            return null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException or InvalidOperationException or IOException)
        {
            return new SequenceFailure(lastCall.FnName, $"Sequence '{state.Label}': invalid expected return '{trimmed}': {ex.Message}", state.Seed, Line: lineNumber);
        }
    }

    private static bool TryResolveParticipantAndMethod(
        SequenceExecutionState state,
        string callee,
        string fnName,
        int arity,
        out SequenceParticipantCandidate? matchedCandidate,
        out MethodInfo? matchedMethod,
        out string? error)
    {
        matchedCandidate = null;
        matchedMethod = null;
        error = null;

        if (state.BoundTypes.TryGetValue(callee, out SequenceParticipantCandidate? alreadyBound))
        {
            return BindAndResolveMethod(state, callee, alreadyBound, fnName, arity, out matchedCandidate, out matchedMethod, out error);
        }

        if (state.Aliases.TryGetValue(callee, out string? explicitTarget) && !string.IsNullOrWhiteSpace(explicitTarget))
        {
            List<SequenceParticipantCandidate> boundMatches = state.Candidates.Where(c => c.MatchesName(explicitTarget)).ToList();
            if (boundMatches.Count == 1)
            {
                return BindAndResolveMethod(state, callee, boundMatches[0], fnName, arity, out matchedCandidate, out matchedMethod, out error);
            }

            error = boundMatches.Count > 1
                ? $"Ambiguous participant '{callee}' binding '{explicitTarget}' matches multiple spec types ({string.Join(", ", boundMatches.Select(static c => c.ClrType.Name))})."
                : $"Participant '{callee}' binding '{explicitTarget}' was not found in verified workspace modules.";
            return false;
        }

        List<SequenceParticipantCandidate> localMatches = state.Candidates
            .Where(c => string.Equals(c.SpecPath, state.LocalSpecPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (localMatches.Count == 1)
        {
            return BindAndResolveMethod(state, callee, localMatches[0], fnName, arity, out matchedCandidate, out matchedMethod, out error);
        }

        List<SequenceParticipantCandidate> nameMatches = state.Candidates.Where(c => c.MatchesName(callee)).ToList();
        if (nameMatches.Count == 1)
        {
            return BindAndResolveMethod(state, callee, nameMatches[0], fnName, arity, out matchedCandidate, out matchedMethod, out error);
        }

        error = nameMatches.Count > 1
            ? $"Ambiguous participant '{callee}' matches multiple spec types ({string.Join(", ", nameMatches.Select(static c => c.ClrType.Name))})."
            : $"Participant '{callee}' / exported method '{fnName}' with {arity} argument(s) was not found.";
        return false;
    }

    private static bool BindAndResolveMethod(
        SequenceExecutionState state,
        string callee,
        SequenceParticipantCandidate candidate,
        string fnName,
        int arity,
        out SequenceParticipantCandidate? matchedCandidate,
        out MethodInfo? matchedMethod,
        out string? error)
    {
        state.BoundTypes[callee] = candidate;
        if (TryFindExportedMethod(candidate, fnName, arity, out matchedMethod, out error))
        {
            matchedCandidate = candidate;
            return true;
        }

        matchedCandidate = null;
        return false;
    }

    private static bool TryFindExportedMethod(
        SequenceParticipantCandidate candidate,
        string fnName,
        int arity,
        out MethodInfo? method,
        out string? error)
    {
        method = null;
        error = null;
        if (candidate.Spec.HasBehaviorSection
            && !candidate.Spec.Functions.Any(f => string.Equals(f.Name, fnName, StringComparison.Ordinal) && f.Parameters.Count == arity))
        {
            error = $"Method '{fnName}' with {arity} argument(s) is not exported in '## Behavior' of '{candidate.Spec.Name}'.";
            return false;
        }

        List<MethodInfo> matches = candidate.ClrType
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Where(m => !m.ContainsGenericParameters
                && string.Equals(m.Name, fnName, StringComparison.Ordinal)
                && m.GetParameters().Length == arity)
            .ToList();

        if (matches.Count == 1)
        {
            method = matches[0];
            return true;
        }

        error = matches.Count > 1
            ? $"Ambiguous overloaded method '{candidate.ClrType.Name}.{fnName}' with {arity} argument(s)."
            : $"Exported method '{candidate.ClrType.Name}.{fnName}' with {arity} argument(s) was not found.";
        return false;
    }

    private static List<SequenceParticipantCandidate> CollectCandidates(
        Assembly assembly,
        IReadOnlyDictionary<string, FloorplanSpec> parsedSpecs,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        string? workspaceRoot)
    {
        var result = new List<SequenceParticipantCandidate>();
        var seenTypes = new HashSet<Type>();

        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            IEnumerable<INamedTypeSymbol> symbols = coreMap.TryGetValue(specPath, out CoreBinding? core)
                ? [core.Type]
                : shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shells) ? shells : [];
            foreach (INamedTypeSymbol symbol in symbols)
            {
                string clrName = CompletenessMethodResolver.GetClrMetadataName(symbol);
                if (assembly.GetType(clrName) is Type clrType && seenTypes.Add(clrType))
                {
                    result.Add(new SequenceParticipantCandidate(clrType, spec, specPath, workspaceRoot));
                }
            }
        }

        return result;
    }

    private static Dictionary<string, string> BuildConstantMap(IReadOnlyList<SpecConstant> constants)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SpecConstant c in constants)
        {
            map[c.Name] = c.RawValue;
        }

        return map;
    }

    private sealed class SequenceExecutionState(
        string label,
        string localSpecPath,
        List<SequenceParticipantCandidate> candidates,
        Dictionary<string, string> constants,
        string? specDirectory,
        ulong seed,
        FaultlineVirtualHost host)
    {
        public string Label { get; } = label;

        public string LocalSpecPath { get; } = localSpecPath;

        public List<SequenceParticipantCandidate> Candidates { get; } = candidates;

        public Dictionary<string, string> Constants { get; } = constants;

        public string? SpecDirectory { get; } = specDirectory;

        public ulong Seed { get; } = seed;

        public FaultlineVirtualHost Host { get; } = host;

        public Dictionary<string, string?> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, SequenceParticipantCandidate> BoundTypes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<Type, object?> Instances { get; } = [];

        public PendingCall? LastCall { get; set; }
    }

    private sealed record PendingCall(
        string Caller,
        string Callee,
        string FnName,
        Type ReturnType,
        ParameterInfo ReturnParameter,
        object? ReturnValue,
        string Stdout);
}
