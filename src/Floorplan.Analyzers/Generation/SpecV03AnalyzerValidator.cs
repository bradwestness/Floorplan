using System.Collections.Immutable;
using System.Globalization;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.3 parse-time rules inside the <c>netstandard2.0</c>
/// Roslyn source generator (<c>FP0001</c>): 1-run fuzz endpoint checks (#43), Simulate <c>let</c>
/// bindings (#70), Scenario HTTP count &amp; <c>fails with</c> clauses (#67/#68), and duplicate
/// Mermaid <c>sequenceDiagram</c> participant aliases (#45).
/// </summary>
internal static class SpecV03AnalyzerValidator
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

    public static void ValidateFuzzBlock(
        string heading,
        int lineNumber,
        Dictionary<string, string> constants,
        ImmutableArray<string>.Builder errors)
    {
        int open = heading.IndexOf('(');
        int close = heading.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return;
        }

        List<string> parts = SplitTopLevelCommas(heading.Substring(open + 1, close - open - 1));
        if (parts.Count < 2 || !parts[0].EndsWith(" runs", StringComparison.Ordinal))
        {
            return;
        }

        string runsToken = parts[0].Substring(0, parts[0].Length - 5).Trim();
        if (!int.TryParse(runsToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int runs) || runs != 1)
        {
            return;
        }

        for (int i = 1; i < parts.Count; i++)
        {
            int colon = parts[i].IndexOf(':');
            if (colon <= 0 || colon >= parts[i].Length - 1)
            {
                continue;
            }

            string genName = parts[i].Substring(0, colon).Trim('`', ' ');
            string spec = parts[i].Substring(colon + 1).Trim();
            int gOpen = spec.IndexOf('(');
            int gClose = spec.LastIndexOf(')');
            if (gOpen <= 0 || gClose != spec.Length - 1)
            {
                continue;
            }

            string kind = spec.Substring(0, gOpen).Trim();
            if (kind is not ("int" or "long" or "bytes" or "ascii" or "string" or "buf"))
            {
                continue;
            }

            string args = spec.Substring(gOpen + 1, gClose - gOpen - 1);
            foreach (string range in SplitTopLevelCommas(args))
            {
                int dots = range.IndexOf("..=", StringComparison.Ordinal);
                if (dots <= 0 || dots + 3 >= range.Length)
                {
                    continue;
                }

                string loRaw = range.Substring(0, dots).Trim();
                string hiRaw = range.Substring(dots + 3).Trim();
                if (TryResolveInteger(loRaw, constants, out long lo)
                    && TryResolveInteger(hiRaw, constants, out long hi)
                    && lo != hi)
                {
                    errors.Add($"Line {lineNumber}: Fuzz block with 1 run cannot cover distinct endpoints for generator '{genName}' ({kind}).");
                    return;
                }
            }
        }
    }

    public static void ValidateSimulateBullet(
        string trimmed,
        int lineNumber,
        ref bool hasProperty,
        ref bool hasBinding,
        HashSet<string> bindingNames,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (body.StartsWith("Given ", StringComparison.Ordinal))
        {
            if (hasProperty || hasBinding)
            {
                errors.Add($"Line {lineNumber}: '#### Simulate' '- Given' directives must appear before bindings and property bullets.");
            }

            return;
        }

        if (body.StartsWith("Fault ", StringComparison.Ordinal))
        {
            if (hasProperty || hasBinding)
            {
                errors.Add($"Line {lineNumber}: '#### Simulate' '- Fault' directives must appear before bindings and property bullets.");
            }

            return;
        }

        if (!TryUnwrapBackticks(body, out string expr))
        {
            return;
        }

        string trimmedExpr = expr.Trim();
        if (string.Equals(trimmedExpr, "let", StringComparison.Ordinal)
            || trimmedExpr.StartsWith("let ", StringComparison.Ordinal)
            || trimmedExpr.StartsWith("let\t", StringComparison.Ordinal))
        {
            string rest = trimmedExpr.Length > 3 ? trimmedExpr.Substring(3).TrimStart() : string.Empty;
            int eq = rest.IndexOf('=');
            if (eq <= 0 || eq + 1 >= rest.Length || rest[eq + 1] == '=')
            {
                errors.Add($"Line {lineNumber}: Malformed Simulate 'let' binding '{trimmedExpr}'.");
                return;
            }

            string name = rest.Substring(0, eq).Trim();
            string rhs = rest.Substring(eq + 1).Trim();
            if (!SpecMarkdownParser.IsValidIdentifier(name) || rhs.Length == 0)
            {
                errors.Add($"Line {lineNumber}: Malformed Simulate 'let' binding '{trimmedExpr}'.");
                return;
            }

            if (string.Equals(name, "result", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Line {lineNumber}: Simulate 'let' binding must not use reserved name 'result'.");
                return;
            }

            if (!bindingNames.Add(name))
            {
                errors.Add($"Line {lineNumber}: Duplicate Simulate 'let' binding '{name}'.");
                return;
            }

            hasBinding = true;
            return;
        }

        hasProperty = true;
    }

    public static void ValidateScenarioLine(string trimmed, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        if (!body.StartsWith("Then ", StringComparison.Ordinal))
        {
            return;
        }

        string rawExpr = body.Substring(5).Trim();
        if (!TryUnwrapBackticks(rawExpr, out string expr))
        {
            return;
        }

        string t = expr.Trim();
        if (string.Equals(t, "fails", StringComparison.Ordinal)
            || t.StartsWith("fails ", StringComparison.Ordinal)
            || t.StartsWith("fails\t", StringComparison.Ordinal))
        {
            if (!IsValidFailsWith(t))
            {
                errors.Add($"Line {lineNumber}: Malformed scenario failure assertion '{t}'.");
            }

            return;
        }

        if (t.StartsWith("http response status ", StringComparison.Ordinal))
        {
            string rest = t.Substring(21).TrimStart();
            if (!rest.StartsWith("==", StringComparison.Ordinal)
                || !int.TryParse(rest.Substring(2).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int statusCode)
                || statusCode < 100
                || statusCode > 599)
            {
                errors.Add($"Line {lineNumber}: Invalid HTTP response status assertion '{t}'.");
            }

            return;
        }

        if (t.StartsWith("proc ", StringComparison.Ordinal) && t.IndexOf(" times", StringComparison.Ordinal) >= 0)
        {
            if (!IsValidProcCount(t))
            {
                errors.Add($"Line {lineNumber}: Malformed proc call-count assertion '{t}'.");
            }

            return;
        }

        if (t.StartsWith("http ", StringComparison.Ordinal) && t.IndexOf(" times", StringComparison.Ordinal) >= 0)
        {
            if (!IsValidHttpCount(t))
            {
                errors.Add($"Line {lineNumber}: Malformed HTTP request-count assertion '{t}'.");
            }
        }
    }

    private static bool IsValidProcCount(string t)
    {
        int idx = t.IndexOf(" was called ", StringComparison.Ordinal);
        if (idx < 5)
        {
            return false;
        }

        string tail = t.Substring(idx + 12).Trim();
        string countToken;
        if (tail.EndsWith(" times in last call", StringComparison.Ordinal))
        {
            countToken = tail.Substring(0, tail.Length - 19).Trim();
        }
        else if (tail.EndsWith(" times", StringComparison.Ordinal))
        {
            countToken = tail.Substring(0, tail.Length - 6).Trim();
        }
        else
        {
            return false;
        }

        if (countToken.Length == 0)
        {
            return false;
        }

        foreach (char c in countToken)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return true;
    }

    public static void ValidateSequenceDiagram(List<(string Line, int LineNumber)> fenceLines, ImmutableArray<string>.Builder errors)
    {
        int headerIdx = -1;
        for (int i = 0; i < fenceLines.Count; i++)
        {
            if (fenceLines[i].Line.Length > 0)
            {
                headerIdx = i;
                break;
            }
        }

        if (headerIdx < 0 || !string.Equals(fenceLines[headerIdx].Line, "sequenceDiagram", StringComparison.Ordinal))
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = headerIdx + 1; i < fenceLines.Count; i++)
        {
            string line = fenceLines[i].Line;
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

            string rest = line.Substring(prefix.Length).Trim();
            int asIdx = rest.IndexOf(" as ", StringComparison.Ordinal);
            string alias = asIdx >= 0 ? rest.Substring(0, asIdx).Trim() : rest;
            if (asIdx >= 0 && rest.Substring(asIdx + 4).Trim().Length == 0)
            {
                errors.Add($"Line {lineNumber}: Malformed sequence participant declaration '{line}'.");
                continue;
            }

            if (!SpecMarkdownParser.IsValidIdentifier(alias))
            {
                errors.Add($"Line {lineNumber}: Malformed sequence participant alias '{alias}'.");
                continue;
            }

            if (!seen.Add(alias))
            {
                errors.Add($"Line {lineNumber}: Duplicate sequence participant alias '{alias}'.");
            }
        }
    }

    private static List<string> SplitTopLevelCommas(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(' || c == '<' || c == '[')
            {
                depth++;
            }
            else if ((c == ')' || c == '>' || c == ']') && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string part = text.Substring(start, i - start).Trim();
                if (part.Length > 0)
                {
                    parts.Add(part);
                }

                start = i + 1;
            }
        }

        string tail = text.Substring(start).Trim();
        if (tail.Length > 0)
        {
            parts.Add(tail);
        }

        return parts;
    }

    private static bool TryResolveInteger(string raw, Dictionary<string, string> constants, out long value)
    {
        string token = raw.Trim();
        if (constants.TryGetValue(token, out string? constantVal))
        {
            token = constantVal.Trim();
        }

        string cleaned = token.Replace("_", string.Empty).Replace(",", string.Empty);
        if (cleaned.Length == 0)
        {
            value = 0;
            return false;
        }

        bool negative = false;
        if (cleaned[0] == '-')
        {
            negative = true;
            cleaned = cleaned.Substring(1);
        }
        else if (cleaned[0] == '+')
        {
            cleaned = cleaned.Substring(1);
        }

        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(cleaned.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex))
            {
                value = 0;
                return false;
            }

            if (negative && hex == 0x8000_0000_0000_0000UL)
            {
                value = long.MinValue;
                return true;
            }

            if (hex > long.MaxValue)
            {
                value = 0;
                return false;
            }

            value = negative ? -checked((long)hex) : checked((long)hex);
            return true;
        }

        string signed = negative ? "-" + cleaned : cleaned;
        return long.TryParse(signed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryUnwrapBackticks(string value, out string inner)
    {
        inner = string.Empty;
        string s = value.Trim();
        if (s.Length < 3 || s[0] != '`' || s[s.Length - 1] != '`')
        {
            return false;
        }

        string candidate = s.Substring(1, s.Length - 2);
        if (candidate.IndexOf('`') >= 0 || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        inner = candidate;
        return true;
    }

    private static bool IsValidFailsWith(string trimmed)
    {
        string afterFails = trimmed.Substring(5).TrimStart();
        if (!afterFails.StartsWith("with", StringComparison.Ordinal) || afterFails.Length <= 4 || !char.IsWhiteSpace(afterFails[4]))
        {
            return false;
        }

        string literal = afterFails.Substring(4).Trim();
        return TryValidateNonEmptyQuotedString(literal, out int endPos) && endPos == literal.Length;
    }

    private static bool IsValidHttpCount(string trimmed)
    {
        string rest = trimmed.Substring(5).TrimStart();
        int space = IndexOfSpaceOrTab(rest);
        if (space <= 0 || !StandardHttpMethods.Contains(rest.Substring(0, space)))
        {
            return false;
        }

        string afterMethod = rest.Substring(space).TrimStart();
        if (!TryValidateNonEmptyQuotedString(afterMethod, out int urlEnd))
        {
            return false;
        }

        string tail = afterMethod.Substring(urlEnd).Trim();
        if (!tail.StartsWith("was called ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterCalled = tail.Substring(11).TrimStart();
        int countEnd = IndexOfSpaceOrTab(afterCalled);
        if (countEnd <= 0)
        {
            return false;
        }

        string countToken = afterCalled.Substring(0, countEnd);
        for (int i = 0; i < countToken.Length; i++)
        {
            if (countToken[i] < '0' || countToken[i] > '9')
            {
                return false;
            }
        }

        if (!int.TryParse(countToken, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        string suffix = afterCalled.Substring(countEnd).Trim();
        return string.Equals(suffix, "times", StringComparison.Ordinal)
            || string.Equals(suffix, "times in last call", StringComparison.Ordinal);
    }

    private static int IndexOfSpaceOrTab(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ' || text[i] == '\t')
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TryValidateNonEmptyQuotedString(string text, out int endPos)
    {
        endPos = 0;
        if (text.Length < 3 || (text[0] != '"' && text[0] != '\''))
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
