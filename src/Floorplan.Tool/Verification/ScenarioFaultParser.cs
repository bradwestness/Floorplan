using System.Globalization;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Parses VerifiedMark Core v0.3 clock/duration clauses (<c>Given clock = "..."</c>,
/// <c>When advance_clock(&lt;duration&gt;)</c>), HTTP count &amp; modeled failure assertions,
/// and <c>verifiedmark-dotnet/0.3</c> Faultline crash and fault-injection directives.
/// </summary>
internal static class ScenarioFaultParser
{
    public static bool TryParseGivenClock(string trimmed, out GivenClockClause? clause)
    {
        clause = null;
        if (!trimmed.StartsWith("clock", StringComparison.Ordinal))
        {
            return false;
        }

        string rest = trimmed[5..].TrimStart();
        if (!rest.StartsWith('='))
        {
            return false;
        }

        string rawClock = rest[1..].Trim();
        if (!ScenarioClauseParser.TryParseQuotedString(rawClock, out string timestamp))
        {
            throw new FormatException($"Expected quoted RFC 3339 UTC timestamp in 'Given clock = ...', got '{rawClock}'.");
        }

        if (!DateTimeOffset.TryParse(
                timestamp,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsed))
        {
            throw new FormatException($"Invalid RFC 3339 UTC timestamp '{timestamp}' in 'Given clock = ...'.");
        }

        clause = new GivenClockClause(parsed.ToUniversalTime());
        return true;
    }

    public static bool TryParseSpecialWhen(string trimmed, out ParsedScenarioClause? clause)
    {
        clause = null;
        if (string.Equals(trimmed, "crash", StringComparison.Ordinal))
        {
            clause = new WhenCrashClause();
            return true;
        }

        if (trimmed.StartsWith("advance_clock", StringComparison.Ordinal))
        {
            string rest = trimmed[13..].TrimStart();
            if (rest.StartsWith('(') && rest.EndsWith(')'))
            {
                string rawDuration = rest[1..^1].Trim();
                TimeSpan duration = ParseDuration(rawDuration, trimmed);
                clause = new WhenAdvanceClockClause(duration);
                return true;
            }
        }

        return false;
    }

    public static bool TryParseThenFailsWith(string trimmed, out ThenFailsWithClause? clause)
    {
        clause = null;
        if (!string.Equals(trimmed, "fails", StringComparison.Ordinal)
            && !trimmed.StartsWith("fails ", StringComparison.Ordinal)
            && !trimmed.StartsWith("fails\t", StringComparison.Ordinal))
        {
            return false;
        }

        string afterFails = trimmed[5..].TrimStart();
        if (!afterFails.StartsWith("with", StringComparison.Ordinal)
            || afterFails.Length <= 4
            || !char.IsWhiteSpace(afterFails[4]))
        {
            throw new FormatException($"Invalid scenario failure assertion '{trimmed}'. Expected 'fails with \"<fault>\"'.");
        }

        string rawFault = afterFails[4..].Trim();
        if (!ScenarioClauseParser.TryParseQuotedString(rawFault, out string faultName) || faultName.Length == 0)
        {
            throw new FormatException($"Expected non-empty quoted fault name in '{trimmed}'.");
        }

        clause = new ThenFailsWithClause(faultName);
        return true;
    }

    public static bool TryParseThenHttpCount(
        string method,
        string url,
        string tail,
        string original,
        out ThenHttpCalledCountClause? clause)
    {
        clause = null;
        if (!tail.StartsWith("was called ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterCalled = tail[11..].TrimStart();
        int countEnd = afterCalled.IndexOfAny([' ', '\t']);
        if (countEnd <= 0)
        {
            return false;
        }

        string countToken = afterCalled[..countEnd];
        string suffix = afterCalled[countEnd..].Trim();
        bool lastCallOnly;
        if (string.Equals(suffix, "times", StringComparison.Ordinal))
        {
            lastCallOnly = false;
        }
        else if (string.Equals(suffix, "times in last call", StringComparison.Ordinal))
        {
            lastCallOnly = true;
        }
        else
        {
            return false;
        }

        if (countToken.Any(static c => c is < '0' or > '9')
            || !int.TryParse(countToken, NumberStyles.None, CultureInfo.InvariantCulture, out int expectedCount))
        {
            throw new FormatException($"Invalid HTTP call count '{countToken}' in '{original}'; expected a non-negative integer.");
        }

        clause = new ThenHttpCalledCountClause(method, url, expectedCount, lastCallOnly);
        return true;
    }

    public static ParsedScenarioClause ParseFault(string expr)
    {
        string trimmed = expr.Trim();
        if (trimmed.StartsWith("http ", StringComparison.Ordinal))
        {
            return ParseHttpFault(trimmed[5..].TrimStart(), trimmed);
        }

        if (trimmed.StartsWith("fs ", StringComparison.Ordinal))
        {
            return ParseFsFault(trimmed[3..].TrimStart(), trimmed);
        }

        throw new FormatException($"Unsupported Fault directive '{trimmed}'. Expected 'http fail_rate|latency' or 'fs disk_full|torn_write_rate|latency'.");
    }

    public static bool TryApplySetupOrFault(FaultlineVirtualHost host, ParsedScenarioClause clause)
    {
        switch (clause)
        {
            case GivenSeedClause or GivenClockClause or GivenStdinClause:
                return true;
            case GivenDbSetClause dbSet:
                host.Db.SetString(dbSet.Key, dbSet.Value);
                return true;
            case GivenDbAbsentClause dbAbsent:
                host.Db.Delete(dbAbsent.Key);
                return true;
            case GivenFsSetClause fsSet:
                host.SeedFileDurable(fsSet.Path, fsSet.Value);
                return true;
            case GivenFsAbsentClause fsAbsent:
                host.Fs.Delete(fsAbsent.Path);
                return true;
            case GivenHttpStubClause httpStub:
                host.RegisterHttpStub(httpStub.Method, httpStub.Url, httpStub.StatusCode, httpStub.Body);
                return true;
            case GivenHttpTimeoutClause httpTimeout:
                host.RegisterHttpTimeout(httpTimeout.Method, httpTimeout.Url);
                return true;
            case FaultHttpFailRateClause failRate:
                host.ConfigureHttpFailRate(failRate.Rate);
                return true;
            case FaultHttpLatencyClause httpLat:
                host.ConfigureHttpLatency(httpLat.Min, httpLat.Max);
                return true;
            case FaultFsDiskFullClause diskFull:
                host.ConfigureFsDiskFull(diskFull.IsDiskFull);
                return true;
            case FaultFsTornWriteRateClause tornRate:
                host.ConfigureFsTornWriteRate(tornRate.Rate);
                return true;
            case FaultFsLatencyClause fsLat:
                host.ConfigureFsLatency(fsLat.Min, fsLat.Max);
                return true;
            default:
                return false;
        }
    }

    public static TimeSpan ParseDuration(string raw, string original)
    {
        string token = raw.Trim();
        long scaleTicks;
        string digits;
        if (token.EndsWith("ms", StringComparison.Ordinal))
        {
            scaleTicks = TimeSpan.TicksPerMillisecond;
            digits = token[..^2].Trim();
        }
        else if (token.EndsWith('s'))
        {
            scaleTicks = TimeSpan.TicksPerSecond;
            digits = token[..^1].Trim();
        }
        else if (token.EndsWith('m'))
        {
            scaleTicks = TimeSpan.TicksPerMinute;
            digits = token[..^1].Trim();
        }
        else if (token.EndsWith('h'))
        {
            scaleTicks = TimeSpan.TicksPerHour;
            digits = token[..^1].Trim();
        }
        else
        {
            throw new FormatException($"Invalid duration literal '{raw}' in '{original}'. Expected '<int>(ms|s|m|h)'.");
        }

        if (!long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out long amount) || amount < 0)
        {
            throw new FormatException($"Invalid non-negative duration '{raw}' in '{original}'.");
        }

        try
        {
            long ticks = checked(amount * scaleTicks);
            return TimeSpan.FromTicks(ticks);
        }
        catch (OverflowException)
        {
            throw new FormatException($"Duration '{raw}' overflows TimeSpan in '{original}'.");
        }
    }

    private static ParsedScenarioClause ParseHttpFault(string rest, string original)
    {
        (string key, string value) = SplitAssignment(rest, original);
        if (string.Equals(key, "fail_rate", StringComparison.Ordinal))
        {
            return new FaultHttpFailRateClause(ParseProbability(value, original));
        }

        if (string.Equals(key, "latency", StringComparison.Ordinal))
        {
            (TimeSpan min, TimeSpan max) = ParseDurationRange(value, original);
            return new FaultHttpLatencyClause(min, max);
        }

        throw new FormatException($"Unsupported HTTP fault directive '{key}' in '{original}'.");
    }

    private static ParsedScenarioClause ParseFsFault(string rest, string original)
    {
        (string key, string value) = SplitAssignment(rest, original);
        if (string.Equals(key, "disk_full", StringComparison.Ordinal))
        {
            if (!bool.TryParse(value, out bool diskFull))
            {
                throw new FormatException($"Invalid boolean value '{value}' in '{original}'.");
            }

            return new FaultFsDiskFullClause(diskFull);
        }

        if (string.Equals(key, "torn_write_rate", StringComparison.Ordinal))
        {
            return new FaultFsTornWriteRateClause(ParseProbability(value, original));
        }

        if (string.Equals(key, "latency", StringComparison.Ordinal))
        {
            (TimeSpan min, TimeSpan max) = ParseDurationRange(value, original);
            return new FaultFsLatencyClause(min, max);
        }

        throw new FormatException($"Unsupported filesystem fault directive '{key}' in '{original}'.");
    }

    private static (string Key, string Value) SplitAssignment(string rest, string original)
    {
        int eq = rest.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0 || eq >= rest.Length - 1)
        {
            throw new FormatException($"Invalid Fault assignment '{original}'. Expected '<key> = <value>'.");
        }

        return (rest[..eq].Trim(), rest[(eq + 1)..].Trim());
    }

    private static double ParseProbability(string raw, string original)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double rate)
            || double.IsNaN(rate)
            || rate < 0.0
            || rate > 1.0)
        {
            throw new FormatException($"Invalid probability '{raw}' in '{original}'; expected a value in 0.0..=1.0.");
        }

        return rate;
    }

    private static (TimeSpan Min, TimeSpan Max) ParseDurationRange(string raw, string original)
    {
        int sep = raw.IndexOf("..", StringComparison.Ordinal);
        if (sep < 0)
        {
            TimeSpan single = ParseDuration(raw, original);
            return (single, single);
        }

        TimeSpan min = ParseDuration(raw[..sep].Trim(), original);
        TimeSpan max = ParseDuration(raw[(sep + 2)..].Trim(), original);
        if (max < min)
        {
            throw new FormatException($"Invalid latency range '{raw}' in '{original}': max must be >= min.");
        }

        return (min, max);
    }

    public static char ReadEscapeChar(string text, ref int pos)
    {
        char next = text[pos++];
        return next switch
        {
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            '0' => '\0',
            '\\' => '\\',
            '"' => '"',
            '\'' => '\'',
            '|' => '|',
            'x' => ReadHexEscape(text, ref pos, digits: 2),
            'u' => ReadHexEscape(text, ref pos, digits: 4),
            _ => throw new FormatException($"Unsupported escape sequence '\\{next}' in '{text}'."),
        };
    }

    private static char ReadHexEscape(string text, ref int pos, int digits)
    {
        if (pos + digits > text.Length)
        {
            throw new FormatException($"Incomplete hex escape sequence in '{text}'.");
        }

        string hex = text[pos..(pos + digits)];
        if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
        {
            throw new FormatException($"Invalid hex escape '\\{(digits == 2 ? 'x' : 'u')}{hex}' in '{text}'.");
        }

        pos += digits;
        return (char)code;
    }
}
