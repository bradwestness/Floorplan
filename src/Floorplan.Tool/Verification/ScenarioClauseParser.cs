using System.Globalization;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Parses VerifiedMark Core v0.2 <c>#### Scenario:</c> <c>Given</c>, <c>When</c>, and <c>Then</c> clauses,
/// supporting both double-quoted (<c>"..."</c>) and single-quoted (<c>'...'</c>) string literals.
/// </summary>
internal static class ScenarioClauseParser
{
    public static ParsedScenarioClause ParseGiven(string expr)
    {
        string trimmed = expr.Trim();
        if (trimmed.StartsWith("seed", StringComparison.Ordinal))
        {
            string rest = trimmed[4..].TrimStart();
            if (rest.StartsWith('='))
            {
                string rawSeed = rest[1..].Trim();
                if (!ulong.TryParse(rawSeed, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed))
                {
                    throw new FormatException($"Invalid scenario seed value '{rawSeed}'.");
                }

                return new GivenSeedClause(seed);
            }
        }

        if (ScenarioFaultParser.TryParseGivenClock(trimmed, out GivenClockClause? clockClause) && clockClause is not null)
        {
            return clockClause;
        }

        if (TryParseIndexedTarget(trimmed, "db", out string dbKey, out string dbRest))
        {
            return ParseGivenStoreTarget(isDb: true, dbKey, dbRest, trimmed);
        }

        if (TryParseIndexedTarget(trimmed, "fs", out string fsPath, out string fsRest))
        {
            return ParseGivenStoreTarget(isDb: false, fsPath, fsRest, trimmed);
        }

        if (HasKeywordPrefix(trimmed, "stdin", out string stdinRest)
            && stdinRest.StartsWith('=')
            && !stdinRest.StartsWith("==", StringComparison.Ordinal))
        {
            return new GivenStdinClause(ScenarioClauseLexer.ReadRequiredString(stdinRest[1..].Trim(), trimmed));
        }

        if (trimmed.StartsWith("http ", StringComparison.Ordinal))
        {
            return ParseGivenHttp(trimmed[5..].TrimStart(), trimmed);
        }

        throw new FormatException($"Unsupported scenario Given clause: '{trimmed}'.");
    }

    public static ParsedScenarioClause ParseWhen(string expr)
    {
        string trimmed = expr.Trim();
        if (ScenarioFaultParser.TryParseSpecialWhen(trimmed, out ParsedScenarioClause? special) && special is not null)
        {
            return special;
        }

        int open = trimmed.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !trimmed.EndsWith(')'))
        {
            throw new FormatException($"Invalid scenario When invocation '{trimmed}'. Expected 'MethodName(arg1, ...)'.");
        }

        string methodName = trimmed[..open].Trim();
        if (!IsValidIdentifier(methodName))
        {
            throw new FormatException($"Invalid method identifier '{methodName}' in scenario When invocation '{trimmed}'.");
        }

        string inside = trimmed[(open + 1)..^1];
        List<string> rawArgs = ScenarioClauseLexer.SplitBalancedArguments(inside, trimmed);
        return new WhenInvokeClause(methodName, rawArgs);
    }

    private static bool IsValidIdentifier(string name)
    {
        if (name.Length == 0 || !Floorplan.Spec.SpecSyntaxRules.IsAsciiIdentStart(name[0]))
        {
            return false;
        }

        for (int i = 1; i < name.Length; i++)
        {
            if (!Floorplan.Spec.SpecSyntaxRules.IsAsciiIdentPart(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static ParsedScenarioClause ParseThen(string expr)
    {
        string trimmed = expr.Trim();
        if (ScenarioFaultParser.TryParseThenFailsWith(trimmed, out ThenFailsWithClause? failsClause) && failsClause is not null)
        {
            return failsClause;
        }

        if (HasKeywordPrefix(trimmed, "returns", out string returnsRest))
        {
            return ParseThenReturns(returnsRest, trimmed);
        }

        if (HasKeywordPrefix(trimmed, "stdout", out string stdoutRest))
        {
            return ParseThenStdout(stdoutRest, trimmed);
        }

        if (HasKeywordPrefix(trimmed, "stderr", out string stderrRest))
        {
            return ParseThenStderr(stderrRest, trimmed);
        }

        if (ScenarioFaultParser.TryParseGivenClock(trimmed, out GivenClockClause? clockClause) && clockClause is not null)
        {
            return clockClause;
        }

        if (TryParseIndexedTarget(trimmed, "db", out string dbKey, out string dbRest))
        {
            return ParseThenStoreTarget(isDb: true, dbKey, dbRest, trimmed);
        }

        if (TryParseIndexedTarget(trimmed, "fs", out string fsPath, out string fsRest))
        {
            return ParseThenStoreTarget(isDb: false, fsPath, fsRest, trimmed);
        }

        if (trimmed.StartsWith("http ", StringComparison.Ordinal))
        {
            return ParseThenHttp(trimmed[5..].TrimStart(), trimmed);
        }

        throw new FormatException($"Unsupported scenario Then clause: '{trimmed}'.");
    }

    public static bool TryParseQuotedString(string raw, out string value)
    {
        return ScenarioClauseLexer.TryParseQuotedString(raw, out value);
    }

    private static ParsedScenarioClause ParseGivenStoreTarget(bool isDb, string key, string rest, string original)
    {
        if (string.Equals(rest, "is absent", StringComparison.Ordinal))
        {
            return isDb ? new GivenDbAbsentClause(key) : new GivenFsAbsentClause(key);
        }

        if (rest.StartsWith('=') && !rest.StartsWith("==", StringComparison.Ordinal))
        {
            string value = ScenarioClauseLexer.ReadRequiredString(rest[1..].Trim(), original);
            return isDb ? new GivenDbSetClause(key, value) : new GivenFsSetClause(key, value);
        }

        throw new FormatException($"Invalid scenario Given store clause: '{original}'.");
    }

    private static ParsedScenarioClause ParseGivenHttp(string rest, string original)
    {
        int pos = 0;
        string method = ScenarioClauseLexer.ReadWord(rest, ref pos, original);
        ScenarioClauseLexer.SkipWs(rest, ref pos);
        if (!ScenarioClauseLexer.TryReadQuotedString(rest, ref pos, out string url))
        {
            throw new FormatException($"Expected quoted URL in scenario HTTP stub: '{original}'.");
        }

        ScenarioClauseLexer.SkipWs(rest, ref pos);
        if (!rest.AsSpan(pos).StartsWith("->", StringComparison.Ordinal))
        {
            throw new FormatException($"Expected '-> <status> <body>' in scenario HTTP stub: '{original}'.");
        }

        pos += 2;
        ScenarioClauseLexer.SkipWs(rest, ref pos);
        string statusToken = ScenarioClauseLexer.ReadWord(rest, ref pos, original);
        if (string.Equals(statusToken, "timeout", StringComparison.Ordinal))
        {
            ScenarioClauseLexer.SkipWs(rest, ref pos);
            if (pos < rest.Length)
            {
                throw new FormatException($"Unexpected trailing text after 'timeout' in '{original}'.");
            }

            return new GivenHttpTimeoutClause(method.ToUpperInvariant(), url);
        }

        if (!int.TryParse(statusToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int statusCode))
        {
            throw new FormatException($"Invalid HTTP status code '{statusToken}' in '{original}'.");
        }

        ScenarioClauseLexer.SkipWs(rest, ref pos);
        string body = pos < rest.Length ? ScenarioClauseLexer.ReadRequiredString(rest[pos..].Trim(), original) : string.Empty;
        return new GivenHttpStubClause(method.ToUpperInvariant(), url, statusCode, body);
    }

    private static ParsedScenarioClause ParseThenReturns(string rest, string original)
    {
        if (rest.StartsWith("==", StringComparison.Ordinal))
        {
            return new ThenReturnsEqualsClause(rest[2..].Trim());
        }

        if (rest.StartsWith("contains ", StringComparison.Ordinal))
        {
            return new ThenReturnsContainsClause(ScenarioClauseLexer.ReadRequiredString(rest[9..].Trim(), original));
        }

        throw new FormatException($"Invalid scenario Then returns clause: '{original}'.");
    }

    private static ParsedScenarioClause ParseThenStdout(string rest, string original)
    {
        if (rest.StartsWith("==", StringComparison.Ordinal))
        {
            return new ThenStdoutEqualsClause(ScenarioClauseLexer.ReadRequiredString(rest[2..].Trim(), original));
        }

        if (rest.StartsWith("contains ", StringComparison.Ordinal))
        {
            return new ThenStdoutContainsClause(ScenarioClauseLexer.ReadRequiredString(rest[9..].Trim(), original));
        }

        throw new FormatException($"Invalid scenario Then stdout clause: '{original}'.");
    }

    private static ParsedScenarioClause ParseThenStderr(string rest, string original)
    {
        if (rest.StartsWith("==", StringComparison.Ordinal))
        {
            return new ThenStderrEqualsClause(ScenarioClauseLexer.ReadRequiredString(rest[2..].Trim(), original));
        }

        if (rest.StartsWith("contains ", StringComparison.Ordinal))
        {
            return new ThenStderrContainsClause(ScenarioClauseLexer.ReadRequiredString(rest[9..].Trim(), original));
        }

        throw new FormatException($"Invalid scenario Then stderr clause: '{original}'.");
    }

    private static ParsedScenarioClause ParseThenStoreTarget(bool isDb, string key, string rest, string original)
    {
        if (string.Equals(rest, "is absent", StringComparison.Ordinal))
        {
            return isDb ? new ThenDbAbsentClause(key) : new ThenFsAbsentClause(key);
        }

        if (rest.StartsWith("==", StringComparison.Ordinal))
        {
            string expected = ScenarioClauseLexer.ReadRequiredString(rest[2..].Trim(), original);
            return isDb ? new ThenDbEqualsClause(key, expected) : new ThenFsEqualsClause(key, expected);
        }

        throw new FormatException($"Invalid scenario Then store clause: '{original}'.");
    }

    private static ParsedScenarioClause ParseThenHttp(string rest, string original)
    {
        int pos = 0;
        string method = ScenarioClauseLexer.ReadWord(rest, ref pos, original).ToUpperInvariant();
        ScenarioClauseLexer.SkipWs(rest, ref pos);
        if (!ScenarioClauseLexer.TryReadQuotedString(rest, ref pos, out string url))
        {
            throw new FormatException($"Expected quoted URL in scenario HTTP assertion: '{original}'.");
        }

        string tail = rest[pos..].Trim();
        if (string.Equals(tail, "was called", StringComparison.Ordinal))
        {
            return new ThenHttpCalledClause(method, url);
        }

        if (string.Equals(tail, "was not called", StringComparison.Ordinal))
        {
            return new ThenHttpNotCalledClause(method, url);
        }

        if (tail.StartsWith("was called with ", StringComparison.Ordinal))
        {
            string expectedBody = ScenarioClauseLexer.ReadRequiredString(tail[16..].Trim(), original);
            return new ThenHttpCalledWithClause(method, url, expectedBody);
        }

        if (ScenarioFaultParser.TryParseThenHttpCount(method, url, tail, original, out ThenHttpCalledCountClause? countClause) && countClause is not null)
        {
            return countClause;
        }

        throw new FormatException($"Invalid scenario HTTP assertion: '{original}'.");
    }

    private static bool TryParseIndexedTarget(string input, string prefix, out string key, out string rest)
    {
        key = string.Empty;
        rest = string.Empty;
        if (!input.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        int pos = prefix.Length;
        ScenarioClauseLexer.SkipWs(input, ref pos);
        if (pos >= input.Length || input[pos] != '[')
        {
            return false;
        }

        pos++;
        ScenarioClauseLexer.SkipWs(input, ref pos);
        if (!ScenarioClauseLexer.TryReadQuotedString(input, ref pos, out key))
        {
            throw new FormatException($"Expected quoted key in '{input}'.");
        }

        ScenarioClauseLexer.SkipWs(input, ref pos);
        if (pos >= input.Length || input[pos] != ']')
        {
            throw new FormatException($"Missing closing ']' in '{input}'.");
        }

        pos++;
        rest = input[pos..].Trim();
        return true;
    }

    private static bool HasKeywordPrefix(string input, string keyword, out string rest)
    {
        rest = string.Empty;
        if (!input.StartsWith(keyword, StringComparison.Ordinal))
        {
            return false;
        }

        if (input.Length == keyword.Length)
        {
            return false;
        }

        char next = input[keyword.Length];
        if (!char.IsWhiteSpace(next) && next != '=')
        {
            return false;
        }

        rest = input[keyword.Length..].TrimStart();
        return true;
    }
}
