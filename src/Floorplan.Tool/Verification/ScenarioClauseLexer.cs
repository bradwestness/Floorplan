using System.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Tokenization and quoted-literal helpers shared by <see cref="ScenarioClauseParser"/>.
/// </summary>
internal static class ScenarioClauseLexer
{
    public static bool TryParseQuotedString(string raw, out string value)
    {
        int pos = 0;
        string trimmed = raw.Trim();
        if (!TryReadQuotedString(trimmed, ref pos, out value))
        {
            return false;
        }

        return pos == trimmed.Length;
    }

    public static string ReadRequiredString(string raw, string original)
    {
        if (!TryParseQuotedString(raw, out string value))
        {
            throw new FormatException($"Expected quoted string literal in '{original}', got '{raw}'.");
        }

        return value;
    }

    public static bool TryReadQuotedString(string text, ref int pos, out string value)
    {
        value = string.Empty;
        if (pos >= text.Length || text[pos] is not ('"' or '\''))
        {
            return false;
        }

        char delimiter = text[pos++];
        var sb = new StringBuilder();
        while (pos < text.Length)
        {
            char c = text[pos++];
            if (c == delimiter)
            {
                value = sb.ToString();
                return true;
            }

            if (c == '\\')
            {
                if (pos >= text.Length)
                {
                    throw new FormatException($"Unterminated escape sequence in '{text}'.");
                }

                sb.Append(ScenarioFaultParser.ReadEscapeChar(text, ref pos));
            }
            else
            {
                sb.Append(c);
            }
        }

        throw new FormatException($"Unterminated string literal in '{text}'.");
    }

    public static List<string> SplitBalancedArguments(string inside, string original)
    {
        var args = new List<string>();
        if (string.IsNullOrWhiteSpace(inside))
        {
            return args;
        }

        int start = 0;
        int depth = 0;
        char quote = '\0';
        for (int i = 0; i < inside.Length; i++)
        {
            char c = inside[i];
            if (quote != '\0')
            {
                if (c == '\\')
                {
                    if (i + 1 >= inside.Length)
                    {
                        throw new FormatException($"Unterminated escape in scenario arguments: '{original}'.");
                    }

                    i++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth < 0)
                {
                    throw new FormatException($"Unbalanced closing '{c}' in scenario arguments: '{original}'.");
                }
            }
            else if (c == ',' && depth == 0)
            {
                string part = inside[start..i].Trim();
                if (part.Length == 0)
                {
                    throw new FormatException($"Empty argument in scenario When invocation: '{original}'.");
                }

                args.Add(part);
                start = i + 1;
            }
        }

        if (quote != '\0' || depth != 0)
        {
            throw new FormatException($"Unterminated string or unbalanced delimiter in scenario When invocation: '{original}'.");
        }

        string tail = inside[start..].Trim();
        if (tail.Length == 0)
        {
            throw new FormatException($"Trailing comma with empty argument in scenario When invocation: '{original}'.");
        }

        args.Add(tail);
        return args;
    }

    public static string ReadWord(string text, ref int pos, string original)
    {
        int start = pos;
        while (pos < text.Length && !char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }

        if (pos == start)
        {
            throw new FormatException($"Unexpected end of scenario clause: '{original}'.");
        }

        return text[start..pos];
    }

    public static void SkipWs(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }
    }
}
