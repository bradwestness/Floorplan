using System.Globalization;

namespace Floorplan.Spec;

/// <summary>
/// Unresolved <c>#### Fuzz</c> generator bounds deferred until <c>## Constants</c> have been parsed.
/// </summary>
internal sealed record SpecFuzzGeneratorDraft(
    string Name,
    string Kind,
    string MinToken,
    string MaxToken,
    string? ElementMinToken,
    string? ElementMaxToken,
    int LineNumber);

/// <summary>
/// Unresolved <c>#### Fuzz</c> block deferred until all document constants are available.
/// </summary>
internal sealed record PendingFuzzBlock(
    int FunctionIndex,
    int FuzzIndex,
    int Runs,
    IReadOnlyList<SpecFuzzGeneratorDraft> Drafts,
    int LineNumber);

/// <summary>
/// Validates VerifiedMark Core v0.3 parse-time rules: constant-resolved 1-run fuzz endpoint checks (#43),
/// scoped HTTP count &amp; modeled failure scenario assertions (#67/#68), and sequence participant declarations (#45).
/// </summary>
internal static class SpecV03Validator
{
    private static readonly HashSet<string> StandardHttpMethods = new(StringComparer.Ordinal)
    {
        "GET",
        "POST",
        "PUT",
        "PATCH",
        "DELETE",
        "HEAD",
        "OPTIONS",
    };

    public static void ResolveAndValidateFuzzBlocks(SpecParseState state)
    {
        if (state.PendingFuzzBlocks.Count == 0)
        {
            return;
        }

        Dictionary<string, string> constantMap = new(StringComparer.Ordinal);
        foreach (SpecConstant c in state.Constants)
        {
            constantMap[c.Name] = c.RawValue;
        }

        foreach (PendingFuzzBlock pending in state.PendingFuzzBlocks)
        {
            var resolved = new List<SpecFuzzGenerator>(pending.Drafts.Count);
            foreach (SpecFuzzGeneratorDraft draft in pending.Drafts)
            {
                SpecFuzzGenerator gen = ResolveGenerator(draft, constantMap);
                if (pending.Runs == 1 && HasDistinctEndpoints(gen))
                {
                    throw new SpecParseException(
                        $"Fuzz block with 1 run cannot cover distinct endpoints for generator '{gen.Name}' ({gen.Kind}); use at least 2 runs or singleton bounds.",
                        pending.LineNumber);
                }

                resolved.Add(gen);
            }

            SpecFunction fn = state.Functions[pending.FunctionIndex];
            var updatedFuzz = new List<SpecFuzzProperty>(fn.FuzzProperties);
            SpecFuzzProperty oldProp = updatedFuzz[pending.FuzzIndex];
            updatedFuzz[pending.FuzzIndex] = oldProp with { Generators = resolved };
            state.Functions[pending.FunctionIndex] = fn with { FuzzProperties = updatedFuzz };
        }
    }

    public static void ValidateScenarioThenClause(string expr, int lineNumber)
    {
        string trimmed = expr.Trim();
        if (string.Equals(trimmed, "fails", StringComparison.Ordinal)
            || trimmed.StartsWith("fails ", StringComparison.Ordinal)
            || trimmed.StartsWith("fails\t", StringComparison.Ordinal))
        {
            if (!IsValidFailsWithClause(trimmed))
            {
                throw new SpecParseException(
                    $"Malformed scenario failure assertion '{trimmed}'. Expected 'fails with \"<fault>\"' or 'fails with '<fault>''.",
                    lineNumber);
            }

            return;
        }

        if (trimmed.StartsWith("http response status ", StringComparison.Ordinal))
        {
            string rest = trimmed[21..].TrimStart();
            if (!rest.StartsWith("==", StringComparison.Ordinal)
                || !int.TryParse(rest[2..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int statusCode)
                || statusCode is < 100 or > 599)
            {
                throw new SpecParseException(
                    $"Invalid HTTP response status assertion '{trimmed}'. Expected 'http response status == <100..599>'.",
                    lineNumber);
            }

            return;
        }

        if (trimmed.StartsWith("proc ", StringComparison.Ordinal)
            && trimmed.Contains(" times", StringComparison.Ordinal))
        {
            if (!IsValidProcCountClause(trimmed))
            {
                throw new SpecParseException(
                    $"Malformed proc call-count assertion '{trimmed}'. Expected 'proc \"<cmd>\" ... was called <N> times [in last call]' with non-negative integer N.",
                    lineNumber);
            }

            return;
        }

        if (trimmed.StartsWith("http ", StringComparison.Ordinal)
            && trimmed.Contains(" times", StringComparison.Ordinal))
        {
            if (!IsValidHttpCountClause(trimmed))
            {
                throw new SpecParseException(
                    $"Malformed HTTP request-count assertion '{trimmed}'. Expected 'http <METHOD> \"<url>\" was called <N> times [in last call]' with non-negative integer N.",
                    lineNumber);
            }
        }
    }

    private static bool IsValidProcCountClause(string trimmed)
    {
        int idx = trimmed.IndexOf(" was called ", StringComparison.Ordinal);
        if (idx < 5)
        {
            return false;
        }

        string tail = trimmed[(idx + 12)..].Trim();
        string countToken;
        if (tail.EndsWith(" times in last call", StringComparison.Ordinal))
        {
            countToken = tail[..^19].Trim();
        }
        else if (tail.EndsWith(" times", StringComparison.Ordinal))
        {
            countToken = tail[..^6].Trim();
        }
        else
        {
            return false;
        }

        return countToken.Length > 0 && countToken.All(char.IsAsciiDigit);
    }

    public static List<SpecSequenceParticipant> ParseSequenceParticipants(IReadOnlyList<(string Line, int LineNumber)> fenceLines)
    {
        var participants = new List<SpecSequenceParticipant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < fenceLines.Count; i++)
        {
            string line = fenceLines[i].Line.Trim();
            int lineNumber = fenceLines[i].LineNumber;
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            string prefix;
            if (line.StartsWith("participant ", StringComparison.Ordinal))
            {
                prefix = "participant ";
            }
            else if (line.StartsWith("actor ", StringComparison.Ordinal))
            {
                prefix = "actor ";
            }
            else
            {
                continue;
            }

            string rest = line[prefix.Length..].Trim();
            string alias;
            string? target = null;
            int asIdx = rest.IndexOf(" as ", StringComparison.Ordinal);
            if (asIdx >= 0)
            {
                alias = rest[..asIdx].Trim();
                target = rest[(asIdx + 4)..].Trim();
                if (target.Length == 0)
                {
                    throw new SpecParseException($"Malformed sequence participant declaration '{line}': expected module target after 'as'.", lineNumber);
                }
            }
            else
            {
                alias = rest;
            }

            if (!SpecParser.IsValidIdentifier(alias))
            {
                throw new SpecParseException($"Malformed sequence participant alias '{alias}' in '{line}'.", lineNumber);
            }

            if (!seen.Add(alias))
            {
                throw new SpecParseException($"Duplicate sequence participant alias '{alias}'.", lineNumber);
            }

            participants.Add(new SpecSequenceParticipant(alias, target, lineNumber));
        }

        return participants;
    }

    internal static List<string> SplitTopLevelCommas(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '(' or '<' or '[')
            {
                depth++;
            }
            else if (c is ')' or '>' or ']' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string part = text[start..i].Trim();
                if (part.Length > 0)
                {
                    parts.Add(part);
                }

                start = i + 1;
            }
        }

        string tail = text[start..].Trim();
        if (tail.Length > 0)
        {
            parts.Add(tail);
        }

        return parts;
    }

    private static SpecFuzzGenerator ResolveGenerator(SpecFuzzGeneratorDraft draft, Dictionary<string, string> constants)
    {
        if (!TryResolveInteger(draft.MinToken, constants, out long min)
            || !TryResolveInteger(draft.MaxToken, constants, out long max)
            || min > max)
        {
            throw new SpecParseException(
                $"Invalid fuzz bounds '{draft.MinToken}..={draft.MaxToken}' for generator '{draft.Name}'.",
                draft.LineNumber);
        }

        if (string.Equals(draft.Kind, "int", StringComparison.Ordinal) && (min < int.MinValue || max > int.MaxValue))
        {
            throw new SpecParseException(
                $"Fuzz 'int' generator bounds '{draft.MinToken}..={draft.MaxToken}' exceed Int32 range.",
                draft.LineNumber);
        }

        if (draft.Kind is "bytes" or "ascii" or "string" or "buf" && (min < 0 || max > 65_536))
        {
            throw new SpecParseException(
                $"Fuzz '{draft.Kind}' generator length bounds '{draft.MinToken}..={draft.MaxToken}' must be within 0..=65536.",
                draft.LineNumber);
        }

        long? elemMin = null;
        long? elemMax = null;
        if (string.Equals(draft.Kind, "buf", StringComparison.Ordinal))
        {
            if (draft.ElementMinToken is null
                || draft.ElementMaxToken is null
                || !TryResolveInteger(draft.ElementMinToken, constants, out long eMin)
                || !TryResolveInteger(draft.ElementMaxToken, constants, out long eMax)
                || eMin > eMax)
            {
                throw new SpecParseException(
                    $"Invalid fuzz 'buf' element bounds '{draft.ElementMinToken}..={draft.ElementMaxToken}' for generator '{draft.Name}'.",
                    draft.LineNumber);
            }

            elemMin = eMin;
            elemMax = eMax;
        }

        return new SpecFuzzGenerator(draft.Name, draft.Kind, min, max, elemMin, elemMax);
    }

    private static bool HasDistinctEndpoints(SpecFuzzGenerator gen)
    {
        return gen.Min != gen.Max
            || (gen.ElementMin.HasValue && gen.ElementMax.HasValue && gen.ElementMin.Value != gen.ElementMax.Value);
    }

    private static bool TryResolveInteger(string raw, Dictionary<string, string> constants, out long value)
    {
        string token = raw.Trim();
        if (constants.TryGetValue(token, out string? constantVal))
        {
            token = constantVal.Trim();
        }

        string cleaned = token.Replace("_", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal);
        if (cleaned.Length == 0)
        {
            value = 0;
            return false;
        }

        bool negative = false;
        if (cleaned[0] == '-')
        {
            negative = true;
            cleaned = cleaned[1..];
        }
        else if (cleaned[0] == '+')
        {
            cleaned = cleaned[1..];
        }

        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(cleaned[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex))
            {
                value = 0;
                return false;
            }

            if (negative)
            {
                if (hex == 0x8000_0000_0000_0000UL)
                {
                    value = long.MinValue;
                    return true;
                }

                if (hex > long.MaxValue)
                {
                    value = 0;
                    return false;
                }

                value = -checked((long)hex);
                return true;
            }

            if (hex > long.MaxValue)
            {
                value = 0;
                return false;
            }

            value = checked((long)hex);
            return true;
        }

        string signed = negative ? "-" + cleaned : cleaned;
        return long.TryParse(signed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsValidFailsWithClause(string trimmed)
    {
        if (!trimmed.StartsWith("fails", StringComparison.Ordinal))
        {
            return false;
        }

        string afterFails = trimmed[5..].TrimStart();
        if (!afterFails.StartsWith("with", StringComparison.Ordinal) || afterFails.Length <= 4 || !char.IsWhiteSpace(afterFails[4]))
        {
            return false;
        }

        string literal = afterFails[4..].Trim();
        return TryValidateNonEmptyQuotedString(literal, out int endPos) && endPos == literal.Length;
    }

    private static bool IsValidHttpCountClause(string trimmed)
    {
        string rest = trimmed[5..].TrimStart();
        int space = rest.IndexOfAny([' ', '\t']);
        if (space <= 0)
        {
            return false;
        }

        string method = rest[..space];
        if (!StandardHttpMethods.Contains(method))
        {
            return false;
        }

        string afterMethod = rest[space..].TrimStart();
        if (!TryValidateNonEmptyQuotedString(afterMethod, out int urlEnd))
        {
            return false;
        }

        string tail = afterMethod[urlEnd..].Trim();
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
        if (!IsNonNegativeDigits(countToken)
            || !int.TryParse(countToken, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        string suffix = afterCalled[countEnd..].Trim();
        return string.Equals(suffix, "times", StringComparison.Ordinal)
            || string.Equals(suffix, "times in last call", StringComparison.Ordinal);
    }

    private static bool IsNonNegativeDigits(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        foreach (char c in token)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryValidateNonEmptyQuotedString(string text, out int endPos)
    {
        endPos = 0;
        if (text.Length < 3 || text[0] is not ('"' or '\''))
        {
            return false;
        }

        char quote = text[0];
        int contentLen = 0;
        for (int i = 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                if (i + 1 >= text.Length)
                {
                    return false;
                }

                i++;
                contentLen++;
                continue;
            }

            if (c == quote)
            {
                endPos = i + 1;
                return contentLen > 0;
            }

            contentLen++;
        }

        return false;
    }
}
