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
        SpecScenarioAnalyzerValidator.ValidateScenarioLine(trimmed, lineNumber, errors);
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

    internal static bool TryUnwrapBackticks(string value, out string inner)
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
}
