using System.Globalization;
using System.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Evaluates <c>- Then</c> post-state assertions for <see cref="ScenarioRunner"/> against
/// the virtual host's return value, stdout, KV store, filesystem, and outbound HTTP call log.
/// </summary>
internal static class ScenarioAssertions
{
    public static ScenarioFailure? Evaluate(ScenarioExecutionState state, int lineNumber, ParsedScenarioClause clause)
    {
        return clause switch
        {
            ThenReturnsEqualsClause retEq => CheckReturnsEquals(state, lineNumber, retEq.ExpectedRaw),
            ThenReturnsContainsClause retContains => CheckReturnsContains(state, lineNumber, retContains.Substring),
            ThenStdoutEqualsClause stdoutEq => CheckStdout(state, lineNumber, stdoutEq.Expected, isContains: false),
            ThenStdoutContainsClause stdoutContains => CheckStdout(state, lineNumber, stdoutContains.Substring, isContains: true),
            ThenStderrEqualsClause stderrEq => CheckStderr(state, lineNumber, stderrEq.Expected, isContains: false),
            ThenStderrContainsClause stderrContains => CheckStderr(state, lineNumber, stderrContains.Substring, isContains: true),
            ThenDbEqualsClause dbEq => CheckStoreEquals(state, lineNumber, "db", dbEq.Key, dbEq.Expected, state.Host.Db.GetString(dbEq.Key)),
            ThenDbAbsentClause dbAbsent => CheckStoreAbsent(state, lineNumber, "db", dbAbsent.Key, state.Host.Db.ContainsKey(dbAbsent.Key), state.Host.Db.GetString(dbAbsent.Key)),
            ThenFsEqualsClause fsEq => CheckStoreEquals(state, lineNumber, "fs", fsEq.Path, fsEq.Expected, state.Host.Fs.ReadAllText(fsEq.Path)),
            ThenFsAbsentClause fsAbsent => CheckStoreAbsent(state, lineNumber, "fs", fsAbsent.Path, state.Host.Fs.Exists(fsAbsent.Path), state.Host.Fs.ReadAllText(fsAbsent.Path)),
            ThenHttpCalledClause httpCalled => CheckHttpCall(state, lineNumber, httpCalled.Method, httpCalled.Url, expectedBody: null, expectCalled: true),
            ThenHttpCalledWithClause httpWith => CheckHttpCall(state, lineNumber, httpWith.Method, httpWith.Url, httpWith.ExpectedBody, expectCalled: true),
            ThenHttpNotCalledClause httpNotCalled => CheckHttpCall(state, lineNumber, httpNotCalled.Method, httpNotCalled.Url, expectedBody: null, expectCalled: false),
            ThenHttpCalledCountClause httpCount => CheckHttpCallCount(state, lineNumber, httpCount),
            ThenFailsWithClause failsWith => CheckFailsWith(state, lineNumber, failsWith.FaultName),
            _ => new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): unsupported Then clause.", state.WitnessSeed),
        };
    }

    private static ScenarioFailure? CheckStdout(ScenarioExecutionState state, int lineNumber, string expected, bool isContains)
    {
        if (!state.HasInvoked)
        {
            string op = isContains ? "contains" : "==";
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): 'Then stdout {op}' requires a preceding 'When' step.", state.WitnessSeed);
        }

        bool matched = isContains
            ? state.Host.StepStdout.Contains(expected, StringComparison.Ordinal)
            : string.Equals(state.Host.StepStdout, expected, StringComparison.Ordinal);
        if (matched)
        {
            return null;
        }

        string msg = isContains
            ? $"Scenario '{state.Label}' (line {lineNumber}): stdout did not contain expected substring."
            : $"Scenario '{state.Label}' (line {lineNumber}): stdout mismatch.";
        return new ScenarioFailure(msg, state.WitnessSeed, expected, state.Host.StepStdout);
    }

    private static ScenarioFailure? CheckStderr(ScenarioExecutionState state, int lineNumber, string expected, bool isContains)
    {
        if (!state.HasInvoked)
        {
            string op = isContains ? "contains" : "==";
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): 'Then stderr {op}' requires a preceding 'When' step.", state.WitnessSeed);
        }

        const string actualStderr = "";
        bool matched = isContains
            ? actualStderr.Contains(expected, StringComparison.Ordinal)
            : string.Equals(actualStderr, expected, StringComparison.Ordinal);
        if (matched)
        {
            return null;
        }

        string msg = isContains
            ? $"Scenario '{state.Label}' (line {lineNumber}): stderr did not contain expected substring."
            : $"Scenario '{state.Label}' (line {lineNumber}): stderr mismatch.";
        return new ScenarioFailure(msg, state.WitnessSeed, expected, actualStderr);
    }

    private static ScenarioFailure? CheckStoreAbsent(
        ScenarioExecutionState state,
        int lineNumber,
        string storeName,
        string key,
        bool exists,
        string? actual)
    {
        return !exists
            ? null
            : new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): expected {storeName}[\"{key}\"] to be absent.", state.WitnessSeed, "<absent>", actual);
    }

    private static ScenarioFailure? CheckHttpCall(
        ScenarioExecutionState state,
        int lineNumber,
        string method,
        string url,
        string? expectedBody,
        bool expectCalled)
    {
        bool matched = HasMatchingHttpCall(state.Host.HttpCalls, method, url, expectedBody);
        if (matched == expectCalled)
        {
            return null;
        }

        string actual = FormatHttpCalls(state.Host.HttpCalls);
        if (!expectCalled)
        {
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): expected HTTP {method} \"{url}\" not to be called.", state.WitnessSeed, "<not called>", actual);
        }

        return expectedBody is null
            ? new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): expected HTTP {method} \"{url}\" to be called.", state.WitnessSeed, $"{method} {url}", actual)
            : new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): expected HTTP {method} \"{url}\" to be called with matching body.", state.WitnessSeed, expectedBody, actual);
    }

    private static ScenarioFailure? CheckHttpCallCount(
        ScenarioExecutionState state,
        int lineNumber,
        ThenHttpCalledCountClause clause)
    {
        if (clause.LastCallOnly && !state.HasInvoked)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): 'was called {clause.ExpectedCount} times in last call' requires a preceding 'When' function invocation.",
                state.WitnessSeed);
        }

        IReadOnlyList<VirtualHttpCall> calls = clause.LastCallOnly ? state.Host.StepHttpCalls : state.Host.HttpCalls;
        int actualCount = calls.Count(c =>
            string.Equals(c.Method, clause.Method, StringComparison.Ordinal)
            && string.Equals(c.Url, clause.Url, StringComparison.Ordinal));
        if (actualCount == clause.ExpectedCount)
        {
            return null;
        }

        string scope = clause.LastCallOnly ? " in last call" : string.Empty;
        return new ScenarioFailure(
            $"Scenario '{state.Label}' (line {lineNumber}): expected HTTP {clause.Method} \"{clause.Url}\" to be called {clause.ExpectedCount} times{scope}, but was called {actualCount} times.",
            state.WitnessSeed,
            clause.ExpectedCount.ToString(CultureInfo.InvariantCulture),
            actualCount.ToString(CultureInfo.InvariantCulture));
    }

    private static ScenarioFailure? CheckFailsWith(ScenarioExecutionState state, int lineNumber, string expectedFault)
    {
        if (!state.HasInvoked)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): 'Then fails with \"{expectedFault}\"' requires a preceding 'When' step.",
                state.WitnessSeed);
        }

        if (state.LastException is null)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): expected modeled failure '{expectedFault}', but invocation succeeded.",
                state.WitnessSeed,
                expectedFault,
                state.LastReturnType == typeof(void) ? "unit" : FormatValue(state.LastReturn));
        }

        if (state.LastFailureSettled)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): invocation failure was already settled by an earlier 'Then fails with' assertion.",
                state.WitnessSeed);
        }

        if (!ScenarioFaultClassifier.MatchesFault(state.LastException, expectedFault))
        {
            string actualFault = ScenarioFaultClassifier.GetCanonicalFaultName(state.LastException.GetType());
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): expected modeled failure '{expectedFault}', but invocation failed with '{actualFault}' ({state.LastException.GetType().Name}).",
                state.WitnessSeed,
                expectedFault,
                actualFault);
        }

        state.LastFailureSettled = true;
        return null;
    }

    public static object? ParseTypedValue(string raw, Type targetType, Dictionary<string, string> constants)
    {
        string trimmed = raw.Trim();
        if (targetType == typeof(string))
        {
            if (string.Equals(trimmed, "null", StringComparison.Ordinal))
            {
                return null;
            }

            if (trimmed.Length > 0 && trimmed[0] is '"' or '\'')
            {
                if (!ScenarioClauseParser.TryParseQuotedString(trimmed, out string strVal))
                {
                    throw new FormatException($"Invalid quoted string literal '{trimmed}'.");
                }

                return strVal;
            }
        }

        if (targetType == typeof(byte[]))
        {
            if (string.Equals(trimmed, "null", StringComparison.Ordinal))
            {
                return null;
            }

            string bytesRaw = trimmed.StartsWith("b\"", StringComparison.Ordinal) || trimmed.StartsWith("b'", StringComparison.Ordinal)
                ? trimmed[1..]
                : trimmed;
            if (ScenarioClauseParser.TryParseQuotedString(bytesRaw, out string bytesStr))
            {
                return Encoding.UTF8.GetBytes(bytesStr);
            }

            throw new FormatException($"Expected quoted string or byte literal for byte[] value, got '{trimmed}'.");
        }

        return ExampleValueParser.ParseValue(trimmed, targetType, constants, isNullableReference: !targetType.IsValueType);
    }

    private static bool HasMatchingHttpCall(
        IReadOnlyList<VirtualHttpCall> calls,
        string method,
        string url,
        string? expectedBody)
    {
        return calls.Any(c =>
            string.Equals(c.Method, method, StringComparison.Ordinal)
            && string.Equals(c.Url, url, StringComparison.Ordinal)
            && (expectedBody is null || string.Equals(c.Body, expectedBody, StringComparison.Ordinal)));
    }

    private static ScenarioFailure? CheckReturnsEquals(ScenarioExecutionState state, int lineNumber, string expectedRaw)
    {
        if (!state.HasInvoked)
        {
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): 'Then returns ==' requires a preceding 'When' step.", state.WitnessSeed);
        }

        if (state.LastException is not null)
        {
            string actualFault = ScenarioFaultClassifier.GetCanonicalFaultName(state.LastException.GetType());
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): 'Then returns ==' cannot match a failed invocation ({state.LastException.GetType().Name}: {state.LastException.Message}).",
                state.WitnessSeed,
                expectedRaw,
                actualFault);
        }

        if (state.LastReturnType == typeof(void))
        {
            string trimmedExpected = expectedRaw.Trim();
            if (string.Equals(trimmedExpected, "unit", StringComparison.Ordinal))
            {
                return null;
            }

            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): void method return only matches 'unit'.", state.WitnessSeed, trimmedExpected, "unit");
        }

        object? expected;
        try
        {
            expected = ParseTypedValue(expectedRaw, state.LastReturnType, state.Constants);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or NotSupportedException)
        {
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): invalid expected return literal '{expectedRaw}': {ex.Message}", state.WitnessSeed);
        }

        return ValuesEqual(expected, state.LastReturn)
            ? null
            : new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): return value mismatch.", state.WitnessSeed, FormatValue(expected), FormatValue(state.LastReturn));
    }

    private static ScenarioFailure? CheckReturnsContains(ScenarioExecutionState state, int lineNumber, string substring)
    {
        if (!state.HasInvoked)
        {
            return new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): 'Then returns contains' requires a preceding 'When' step.", state.WitnessSeed);
        }

        if (state.LastException is not null)
        {
            string actualFault = ScenarioFaultClassifier.GetCanonicalFaultName(state.LastException.GetType());
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): 'Then returns contains' cannot match a failed invocation ({state.LastException.GetType().Name}: {state.LastException.Message}).",
                state.WitnessSeed,
                substring,
                actualFault);
        }

        if (state.LastReturnType == typeof(void) || state.LastReturn is null)
        {
            return new ScenarioFailure(
                $"Scenario '{state.Label}' (line {lineNumber}): cannot evaluate 'returns contains' on {(state.LastReturnType == typeof(void) ? "void" : "null")} return value.",
                state.WitnessSeed,
                substring,
                state.LastReturnType == typeof(void) ? "unit" : "null");
        }

        string actualText = state.LastReturn switch
        {
            string s => s,
            byte[] b => Encoding.UTF8.GetString(b),
            _ => FormatValue(state.LastReturn),
        };

        return actualText.Contains(substring, StringComparison.Ordinal)
            ? null
            : new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): return value did not contain expected substring.", state.WitnessSeed, substring, actualText);
    }

    private static ScenarioFailure? CheckStoreEquals(
        ScenarioExecutionState state,
        int lineNumber,
        string storeName,
        string key,
        string expected,
        string? actual)
    {
        return string.Equals(actual, expected, StringComparison.Ordinal)
            ? null
            : new ScenarioFailure($"Scenario '{state.Label}' (line {lineNumber}): {storeName}[\"{key}\"] mismatch.", state.WitnessSeed, expected, actual ?? "<absent>");
    }

    private static bool ValuesEqual(object? expected, object? actual)
    {
        if (expected is byte[] eb && actual is byte[] ab)
        {
            return eb.AsSpan().SequenceEqual(ab);
        }

        return Equals(expected, actual);
    }

    private static string FormatValue(object? value)
    {
        return value switch
        {
            null => "null",
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    private static string FormatHttpCalls(IReadOnlyList<VirtualHttpCall> calls)
    {
        return calls.Count == 0
            ? "<no HTTP calls>"
            : string.Join("; ", calls.Select(static c => $"{c.Method} {c.Url} ({c.Body})"));
    }
}
