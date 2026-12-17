using System.Globalization;

namespace Floorplan.Spec;

/// <summary>
/// Parses VerifiedMark Core v0.1 Level 2 <c>#### Simulate (N seeds, seed_start: M)</c> headers
/// and property assertion lines.
/// </summary>
internal static class SpecSimulateParser
{
    public static SpecSimulationBuilder ParseHeader(string heading, int lineNumber)
    {
        int open = heading.IndexOf('(', StringComparison.Ordinal);
        int close = heading.LastIndexOf(')');
        if (open < 0
            || close != heading.Length - 1
            || close <= open
            || !string.Equals(heading[..open].Trim(), "Simulate", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                $"Invalid '#### Simulate' heading '{heading}'. Expected 'Simulate (N seeds)' or 'Simulate (N seeds, seed_start: M)'.",
                lineNumber);
        }

        string inside = heading[(open + 1)..close];
        string[] parts = inside.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || parts.Any(static p => p.Length == 0))
        {
            throw new SpecParseException(
                $"Invalid '#### Simulate' header '{heading}'. Expected '<N> seeds' with optional 'seed_start: <M>'.",
                lineNumber);
        }

        int seeds = ParseSeedCount(parts[0], heading, lineNumber);
        long seedStart = 1;
        if (parts.Length == 2)
        {
            seedStart = ParseSeedStart(parts[1], lineNumber);
        }

        if (!SpecSyntaxRules.IsValidSimulationBounds(seeds, seedStart))
        {
            throw new SpecParseException(
                $"Invalid simulation bounds (seeds={seeds}, seed_start={seedStart}): seeds must be 1..=10000 and seed_start >= 0.",
                lineNumber);
        }

        return new SpecSimulationBuilder(seeds, checked((ulong)seedStart), lineNumber);
    }

    public static void ParsePropertyLine(SpecSimulationBuilder simulation, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (body.StartsWith("Given ", StringComparison.Ordinal))
        {
            if (simulation.Expressions.Count > 0)
            {
                throw new SpecParseException(
                    "'#### Simulate' '- Given' directives must appear before property bullets.",
                    lineNumber);
            }

            if (!SpecParser.TryUnwrapBackticks(body[6..].Trim(), out string givenExpr))
            {
                throw new SpecParseException(
                    $"Invalid simulation Given directive '{trimmed}'. Expected '- Given `...`'.",
                    lineNumber);
            }

            string trimmedGiven = givenExpr.Trim();
            if (trimmedGiven.StartsWith("seed", StringComparison.Ordinal)
                && trimmedGiven[4..].TrimStart().StartsWith('='))
            {
                throw new SpecParseException(
                    "'#### Simulate' '- Given' must not declare 'seed = ...'; seed range is controlled by the Simulate header.",
                    lineNumber);
            }

            SpecLevel2Parser.ValidateAtFileValue(givenExpr, lineNumber);
            simulation.GivenClauses.Add(givenExpr);
            return;
        }

        if (body.StartsWith("Fault ", StringComparison.Ordinal))
        {
            if (simulation.Expressions.Count > 0)
            {
                throw new SpecParseException(
                    "'#### Simulate' '- Fault' directives must appear before property bullets.",
                    lineNumber);
            }

            if (!SpecParser.TryUnwrapBackticks(body[6..].Trim(), out string faultExpr))
            {
                throw new SpecParseException(
                    $"Invalid simulation Fault directive '{trimmed}'. Expected '- Fault `...`'.",
                    lineNumber);
            }

            simulation.FaultClauses.Add(faultExpr);
            return;
        }

        if (!SpecParser.TryUnwrapBackticks(body, out string expr))
        {
            throw new SpecParseException(
                $"Invalid simulation property '{trimmed}'. Expected '- `expr`'.",
                lineNumber);
        }

        simulation.Expressions.Add(expr);
    }

    private static int ParseSeedCount(string token, string heading, int lineNumber)
    {
        string rawCount;
        if (token.EndsWith(" seeds", StringComparison.Ordinal))
        {
            rawCount = token[..^6].Trim();
        }
        else if (token.EndsWith(" seed", StringComparison.Ordinal))
        {
            rawCount = token[..^5].Trim();
        }
        else
        {
            throw new SpecParseException(
                $"Invalid '#### Simulate' header '{heading}'. Expected '<N> seeds'.",
                lineNumber);
        }

        if (!int.TryParse(rawCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seeds))
        {
            throw new SpecParseException($"Invalid simulation seed count '{rawCount}' (must be 1..10000).", lineNumber);
        }

        return seeds;
    }

    private static long ParseSeedStart(string part, int lineNumber)
    {
        int sep = part.IndexOf(':', StringComparison.Ordinal);
        if (sep <= 0)
        {
            sep = part.IndexOf('=', StringComparison.Ordinal);
        }

        if (sep <= 0 || sep >= part.Length - 1)
        {
            throw new SpecParseException(
                $"Invalid simulation option '{part}'. Expected 'seed_start: <M>'.",
                lineNumber);
        }

        string key = part[..sep].Trim('`', ' ');
        if (!string.Equals(key, "seed_start", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                $"Unknown simulation option '{key}'. Expected 'seed_start: <M>'.",
                lineNumber);
        }

        string rawValue = part[(sep + 1)..].Trim('`', ' ');
        if (!long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seedStart))
        {
            throw new SpecParseException($"Invalid 'seed_start' value '{rawValue}'.", lineNumber);
        }

        return seedStart;
    }
}
