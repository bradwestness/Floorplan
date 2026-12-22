using System.Globalization;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Checks whether a trivial constant stub is already refuted by declared concrete checks
/// (inline example tables, <c>#### Case:</c>, <c>#### Scenario:</c>, closed-world
/// <c>State Machine</c> diagrams, or <c>Sequence</c> return assertions).
/// </summary>
internal static class VacuityConcreteRefuter
{
    public static bool IsRefutedByConcreteChecks(
        FloorplanSpec spec,
        SpecFunction fn,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants,
        string? specDirectory)
    {
        return IsRefutedByExamples(fn, stub, constants, specDirectory)
            || IsRefutedByCases(fn, stub, constants, specDirectory)
            || IsRefutedByScenarios(spec, fn, stub, constants)
            || IsRefutedByStateMachines(spec, fn)
            || IsRefutedBySequences(spec, fn, stub, constants);
    }

    private static bool IsRefutedByExamples(
        SpecFunction fn,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants,
        string? specDirectory)
    {
        if (fn.Examples is not { Rows.Count: > 0 } table)
        {
            return false;
        }

        int retCol = FindColumn(table.Headers, "returns");
        int stdoutCol = FindColumn(table.Headers, "stdout");
        int stderrCol = FindColumn(table.Headers, "stderr");

        foreach (IReadOnlyList<string> row in table.Rows)
        {
            if (retCol >= 0 && retCol < row.Count && ValueDiffersFromStub(row[retCol], stub, constants, specDirectory))
            {
                return true;
            }

            if (stdoutCol >= 0 && stdoutCol < row.Count && IsNonEmptyStringLiteral(row[stdoutCol], constants, specDirectory))
            {
                return true;
            }

            if (stderrCol >= 0 && stderrCol < row.Count && IsNonEmptyStringLiteral(row[stderrCol], constants, specDirectory))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRefutedByCases(
        SpecFunction fn,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants,
        string? specDirectory)
    {
        foreach (SpecCaseFixture c in fn.Cases)
        {
            if (c.Bindings.TryGetValue("returns", out string? rawRet)
                && ValueDiffersFromStub(rawRet, stub, constants, specDirectory, isRawFence: c.FenceKeys.Contains("returns")))
            {
                return true;
            }

            if (c.Bindings.TryGetValue("stdout", out string? rawOut)
                && IsNonEmptyStringLiteral(rawOut, constants, specDirectory, isRawFence: c.FenceKeys.Contains("stdout")))
            {
                return true;
            }

            if (c.Bindings.TryGetValue("stderr", out string? rawErr)
                && IsNonEmptyStringLiteral(rawErr, constants, specDirectory, isRawFence: c.FenceKeys.Contains("stderr")))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRefutedByScenarios(
        FloorplanSpec spec,
        SpecFunction fn,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants)
    {
        foreach (SpecFunction owner in spec.Functions)
        {
            foreach (SpecScenario scenario in owner.Scenarios)
            {
                if (ScenarioRefutesStub(scenario, fn.Name, stub, constants))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ScenarioRefutesStub(
        SpecScenario scenario,
        string fnName,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants)
    {
        bool lastCallIsTarget = false;
        var seededDb = new Dictionary<string, string>(StringComparer.Ordinal);
        var seededFs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SpecScenarioStep step in scenario.Steps)
        {
            if (string.Equals(step.Kind, "Given", StringComparison.OrdinalIgnoreCase))
            {
                RecordSeededHostState(step.Expression.Trim(), seededDb, seededFs);
                continue;
            }

            if (string.Equals(step.Kind, "When", StringComparison.OrdinalIgnoreCase))
            {
                string expr = step.Expression.Trim();
                if (expr.StartsWith("advance_clock(", StringComparison.Ordinal)
                    || string.Equals(expr, "crash", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                lastCallIsTarget = IsDirectCallTo(expr, fnName);
                continue;
            }

            if (!lastCallIsTarget || !string.Equals(step.Kind, "Then", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ThenStepRefutesStub(step.Expression.Trim(), stub, constants, seededDb, seededFs))
            {
                return true;
            }
        }

        return false;
    }

    private static void RecordSeededHostState(string expr, Dictionary<string, string> seededDb, Dictionary<string, string> seededFs)
    {
        if (TrySplitIndexedAssignment(expr, "db[", "=", out string dbKey, out string dbVal))
        {
            seededDb[dbKey] = dbVal;
        }
        else if (TrySplitIndexedAssignment(expr, "fs[", "=", out string fsKey, out string fsVal))
        {
            seededFs[fsKey] = fsVal;
        }
    }

    private static bool ThenStepRefutesStub(
        string expr,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants,
        Dictionary<string, string> seededDb,
        Dictionary<string, string> seededFs)
    {
        if (expr.StartsWith("fails with ", StringComparison.Ordinal))
        {
            return true;
        }

        if (expr.StartsWith("returns ==", StringComparison.Ordinal))
        {
            return ValueDiffersFromStub(expr[10..].Trim(), stub, constants, specDirectory: null);
        }

        if (expr.StartsWith("returns contains ", StringComparison.Ordinal))
        {
            return stub.Kind is VacuityStubKind.EmptyString or VacuityStubKind.EmptyBytes
                && IsNonEmptyStringLiteral(expr[17..].Trim(), constants, specDirectory: null);
        }

        if (expr.StartsWith("stdout ==", StringComparison.Ordinal) || expr.StartsWith("stderr ==", StringComparison.Ordinal))
        {
            return IsNonEmptyStringLiteral(expr[9..].Trim(), constants, specDirectory: null);
        }

        if (expr.StartsWith("stdout contains ", StringComparison.Ordinal) || expr.StartsWith("stderr contains ", StringComparison.Ordinal))
        {
            return IsNonEmptyStringLiteral(expr[16..].Trim(), constants, specDirectory: null);
        }

        if (TrySplitIndexedAssignment(expr, "db[", "==", out string dbKey, out string dbExpected)
            && (!seededDb.TryGetValue(dbKey, out string? prevDb) || !string.Equals(prevDb, dbExpected, StringComparison.Ordinal)))
        {
            return true;
        }

        if (TrySplitIndexedAssignment(expr, "fs[", "==", out string fsKey, out string fsExpected)
            && (!seededFs.TryGetValue(fsKey, out string? prevFs) || !string.Equals(prevFs, fsExpected, StringComparison.Ordinal)))
        {
            return true;
        }

        if ((expr.StartsWith("http ", StringComparison.Ordinal) || expr.StartsWith("proc ", StringComparison.Ordinal))
            && expr.Contains(" was called", StringComparison.Ordinal)
            && !expr.Contains(" was not called", StringComparison.Ordinal)
            && !expr.Contains(" was called 0 times", StringComparison.Ordinal))
        {
            return true;
        }

        return expr.StartsWith("http response ", StringComparison.Ordinal);
    }

    private static bool TrySplitIndexedAssignment(string expr, string prefix, string op, out string key, out string val)
    {
        key = string.Empty;
        val = string.Empty;
        if (!expr.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        int close = expr.IndexOf(']', prefix.Length);
        if (close <= prefix.Length)
        {
            return false;
        }

        string rest = expr[(close + 1)..].TrimStart();
        if (!rest.StartsWith(op, StringComparison.Ordinal))
        {
            return false;
        }

        if (op.Length == 1 && rest.Length > 1 && rest[1] == '=')
        {
            return false;
        }

        key = expr[prefix.Length..close].Trim();
        val = rest[op.Length..].Trim();
        return key.Length > 0 && val.Length > 0;
    }

    private static bool IsRefutedByStateMachines(FloorplanSpec spec, SpecFunction fn)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            bool isTarget = string.Equals(fsm.TargetMethod, fn.Name, StringComparison.Ordinal)
                || (fsm.TargetMethod is null && fn.Parameters.Count == 2);
            if (isTarget && fsm.Transitions.Count > 0)
            {
                int stateCount = fsm.States.Count;
                int labelCount = fsm.Transitions
                    .Select(static t => t.Label)
                    .Where(static l => !string.IsNullOrWhiteSpace(l))
                    .Distinct(StringComparer.Ordinal)
                    .Count();
                int totalPairs = labelCount > 0 ? stateCount * labelCount : stateCount * stateCount;
                if (fsm.Transitions.Count < totalPairs)
                {
                    return true;
                }
            }

            if (string.Equals(fsm.TerminalCheckMethod, fn.Name, StringComparison.Ordinal)
                && fsm.TerminalStates.Count > 0
                && fsm.TerminalStates.Count < fsm.States.Count)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRefutedBySequences(
        FloorplanSpec spec,
        SpecFunction fn,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants)
    {
        foreach (SpecSequence seq in spec.Sequences)
        {
            var pendingCalls = new Stack<string>();
            string? lastReturnedMethod = null;
            foreach (string rawLine in seq.Lines)
            {
                string trimmed = rawLine.Trim();
                if (TryExtractSequenceCallMethod(trimmed, out string called))
                {
                    pendingCalls.Push(called);
                    lastReturnedMethod = called;
                    continue;
                }

                if (trimmed.StartsWith("Note ", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(lastReturnedMethod, fn.Name, StringComparison.Ordinal))
                {
                    int noteColon = trimmed.IndexOf(':', StringComparison.Ordinal);
                    if (noteColon > 0)
                    {
                        string notePayload = trimmed[(noteColon + 1)..].Trim();
                        if (notePayload.StartsWith("stdout ", StringComparison.OrdinalIgnoreCase)
                            && IsNonEmptyStringLiteral(notePayload[7..].Trim(), constants, specDirectory: null))
                        {
                            return true;
                        }
                    }

                    continue;
                }

                int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && trimmed[..colon].Contains("--", StringComparison.Ordinal) && pendingCalls.Count > 0)
                {
                    string returnedMethod = pendingCalls.Pop();
                    lastReturnedMethod = returnedMethod;
                    string retVal = trimmed[(colon + 1)..].Trim();
                    if (string.Equals(returnedMethod, fn.Name, StringComparison.Ordinal)
                        && !string.Equals(retVal, "_", StringComparison.Ordinal)
                        && !string.Equals(retVal, "any", StringComparison.Ordinal)
                        && ValueDiffersFromStub(retVal, stub, constants, specDirectory: null))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool ValueDiffersFromStub(
        string raw,
        VacuityStubCandidate stub,
        Dictionary<string, string> constants,
        string? specDirectory,
        bool isRawFence = false)
    {
        if (isRawFence)
        {
            return stub.Kind is VacuityStubKind.EmptyString or VacuityStubKind.EmptyBytes && raw.Length > 0;
        }

        string token = UnwrapConstantToken(raw, constants);
        return stub.Kind switch
        {
            VacuityStubKind.BoolTrue => string.Equals(token, "false", StringComparison.Ordinal),
            VacuityStubKind.BoolFalse => string.Equals(token, "true", StringComparison.Ordinal),
            VacuityStubKind.Zero => TryParseLongLiteral(token, out long num) && num != 0,
            VacuityStubKind.EmptyString or VacuityStubKind.EmptyBytes => IsNonEmptyStringLiteral(token, constants, specDirectory),
            _ => false,
        };
    }

    private static bool IsNonEmptyStringLiteral(
        string raw,
        Dictionary<string, string> constants,
        string? specDirectory,
        bool isRawFence = false)
    {
        if (isRawFence)
        {
            return raw.Length > 0;
        }

        string token = UnwrapConstantToken(raw, constants);
        if (token.StartsWith("@file(", StringComparison.Ordinal))
        {
            return IsNonEmptyFileFixture(token, constants, specDirectory);
        }

        if (token.StartsWith("b\"", StringComparison.Ordinal) && token.EndsWith('"') && token.Length >= 3)
        {
            return token.Length > 3;
        }

        return token.Length > 2 && ((token[0] == '"' && token[^1] == '"') || (token[0] == '\'' && token[^1] == '\''));
    }

    private static bool IsNonEmptyFileFixture(string token, Dictionary<string, string> constants, string? specDirectory)
    {
        if (specDirectory is null)
        {
            return true;
        }

        try
        {
            return ExampleValueParser.ParseValue(token, typeof(byte[]), constants, false, specDirectory) is byte[] { Length: > 0 };
        }
        catch (Exception ex) when (ex is IOException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string UnwrapConstantToken(string raw, Dictionary<string, string> constants)
    {
        string value = raw.Trim();
        if (value.Length >= 2 && value[0] == '`' && value[^1] == '`')
        {
            value = value.Trim('`').Trim();
        }

        if (constants.TryGetValue(value, out string? resolved))
        {
            value = resolved.Trim();
        }

        return value;
    }

    private static bool TryExtractSequenceCallMethod(string trimmed, out string methodName)
    {
        methodName = string.Empty;
        if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal)
            || trimmed.StartsWith("participant ", StringComparison.Ordinal)
            || trimmed.StartsWith("actor ", StringComparison.Ordinal)
            || trimmed.StartsWith("Note ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || trimmed[..colon].Contains("--", StringComparison.Ordinal) || !trimmed[..colon].Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        string payload = trimmed[(colon + 1)..].Trim();
        int open = payload.IndexOf('(', StringComparison.Ordinal);
        string candidate = open > 0 ? payload[..open].Trim() : string.Empty;
        methodName = candidate;
        return candidate.Length > 0;
    }

    private static bool TryParseLongLiteral(string token, out long value)
    {
        string cleaned = token.Replace("_", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal);
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            bool ok = ulong.TryParse(cleaned[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex);
            value = unchecked((long)hex);
            return ok;
        }

        if (cleaned.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
        {
            bool ok = ulong.TryParse(cleaned[3..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex);
            value = hex == 0 ? 0 : -unchecked((long)hex);
            return ok;
        }

        return long.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsDirectCallTo(string expr, string fnName)
    {
        int open = expr.IndexOf('(', StringComparison.Ordinal);
        return open > 0 && string.Equals(expr[..open].Trim(), fnName, StringComparison.Ordinal);
    }

    private static int FindColumn(IReadOnlyList<string> headers, string name)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i].Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
