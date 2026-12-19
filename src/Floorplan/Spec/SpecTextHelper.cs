using System.Globalization;
using System.Text;

namespace Floorplan.Spec;

/// <summary>
/// Shared lexical helpers for VerifiedMark Core v0.2 string escapes, quote-aware pipe-table row splitting,
/// <c>result</c> scope checking, and safe relative path validation.
/// </summary>
public static class SpecTextHelper
{
    /// <summary>
    /// Reads a single VerifiedMark Core v0.2 escape sequence after a leading backslash
    /// (<c>\n</c>, <c>\r</c>, <c>\t</c>, <c>\0</c>, <c>\"</c>, <c>\'</c>, <c>\\</c>, <c>\|</c>, <c>\xNN</c>, <c>\uXXXX</c>).
    /// </summary>
    /// <param name="text">Source string containing the escape.</param>
    /// <param name="pos">Index immediately following the backslash; advanced past the escape.</param>
    /// <returns>The decoded UTF-16 character.</returns>
    /// <exception cref="FormatException">Thrown when the escape sequence is truncated or unsupported.</exception>
    public static char ReadEscapeChar(string text, ref int pos)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (pos >= text.Length)
        {
            throw new FormatException("Unterminated escape sequence in literal.");
        }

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
            _ => throw new FormatException($"Unsupported escape sequence '\\{next}'."),
        };
    }

    /// <summary>
    /// Decodes all VerifiedMark Core v0.2 escape sequences within a literal body.
    /// </summary>
    /// <param name="text">Unquoted literal interior.</param>
    /// <returns>Unescaped string.</returns>
    public static string Unescape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i++];
            sb.Append(ch == '\\' ? ReadEscapeChar(text, ref i) : ch);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="expr"/> contains a bare identifier <c>result</c>
    /// outside single- and double-quoted string literals and not preceded by a member-access dot (<c>.</c>).
    /// </summary>
    /// <param name="expr">Contract expression text.</param>
    /// <returns><see langword="true"/> if bare <c>result</c> appears; otherwise <see langword="false"/>.</returns>
    public static bool ContainsBareResult(string expr)
    {
        ArgumentNullException.ThrowIfNull(expr);
        int i = 0;
        while (i < expr.Length)
        {
            char ch = expr[i];
            if (ch is '"' or '\'')
            {
                i++;
                while (i < expr.Length && expr[i] != ch)
                {
                    i += expr[i] == '\\' && i + 1 < expr.Length ? 2 : 1;
                }

                if (i < expr.Length)
                {
                    i++;
                }

                continue;
            }

            if (SpecSyntaxRules.IsAsciiIdentStart(ch))
            {
                int start = i;
                i++;
                while (i < expr.Length && SpecSyntaxRules.IsAsciiIdentPart(expr[i]))
                {
                    i++;
                }

                if (i - start == 6
                    && string.Equals(expr.Substring(start, 6), "result", StringComparison.Ordinal)
                    && (start == 0 || expr[start - 1] != '.'))
                {
                    return true;
                }

                continue;
            }

            i++;
        }

        return false;
    }

    /// <summary>
    /// Splits a trimmed GFM pipe-table row into trimmed cells while honoring quoted spans
    /// (<c>"..."</c>, <c>'...'</c>, <c>`...`</c>) and escaped pipes (<c>\|</c>).
    /// </summary>
    /// <param name="trimmed">Trimmed Markdown table row starting with <c>|</c>.</param>
    /// <returns>Array of trimmed cell strings.</returns>
    public static string[] SplitTableRow(string trimmed)
    {
        ArgumentNullException.ThrowIfNull(trimmed);
        string inner = StripOuterPipes(trimmed);
        var cells = new List<string>();
        var current = new StringBuilder();
        char activeQuote = '\0';
        bool escaped = false;

        for (int i = 0; i < inner.Length; i++)
        {
            char ch = inner[i];
            if (escaped)
            {
                if (ch != '|')
                {
                    current.Append('\\');
                }

                current.Append(ch);
                escaped = false;
                continue;
            }

            if (ch == '\\' && activeQuote != '`')
            {
                escaped = true;
                continue;
            }

            if (activeQuote == '\0' && ch == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            activeQuote = activeQuote != '\0'
                ? (ch == activeQuote ? '\0' : activeQuote)
                : (ch is '"' or '\'' or '`' ? ch : '\0');
            current.Append(ch);
        }

        if (escaped)
        {
            current.Append('\\');
        }

        cells.Add(current.ToString().Trim());
        return cells.ToArray();
    }

    /// <summary>
    /// Validates a VerifiedMark Core v0.2 Safe Relative Path (spec-local when
    /// <paramref name="allowParentTraversal"/> is <see langword="false"/>; workspace-confined when <see langword="true"/>).
    /// </summary>
    /// <param name="path">Raw path text.</param>
    /// <param name="allowParentTraversal">Whether <c>..</c> segments are permitted.</param>
    /// <returns><see langword="true"/> if safe; otherwise <see langword="false"/>.</returns>
    public static bool IsSafeRelativePath(string path, bool allowParentTraversal)
    {
        ArgumentNullException.ThrowIfNull(path);
        bool syntaxOk = allowParentTraversal
            ? SpecSyntaxRules.IsSafeRelativeImportPath(path)
            : SpecSyntaxRules.IsSafeRelativeFixturePath(path);
        if (!syntaxOk || char.IsWhiteSpace(path[0]) || char.IsWhiteSpace(path[^1]))
        {
            return false;
        }

        foreach (char ch in path)
        {
            if (ch < 0x20 || char.IsControl(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if the character at <paramref name="index"/> is preceded by an odd number of backslashes.
    /// </summary>
    /// <param name="text">Source string.</param>
    /// <param name="index">Index to inspect.</param>
    /// <returns><see langword="true"/> when escaped; otherwise <see langword="false"/>.</returns>
    public static bool IsEscapedAt(string text, int index)
    {
        int slashes = 0;
        for (int i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return (slashes & 1) == 1;
    }

    private static string StripOuterPipes(string trimmed)
    {
        string inner = trimmed.Length > 0 && trimmed[0] == '|' ? trimmed[1..] : trimmed;
        if (inner.Length > 0 && inner[^1] == '|' && !IsEscapedAt(inner, inner.Length - 1))
        {
            inner = inner[..^1];
        }

        return inner;
    }

    private static char ReadHexEscape(string text, ref int pos, int digits)
    {
        if (pos + digits > text.Length)
        {
            throw new FormatException($"Incomplete \\{(digits == 2 ? "xNN" : "uXXXX")} escape sequence.");
        }

        string hex = text.Substring(pos, digits);
        if (!ushort.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
        {
            throw new FormatException($"Invalid \\{(digits == 2 ? "x" : "u")}{hex} escape sequence.");
        }

        pos += digits;
        return (char)code;
    }

    internal static int CountLeadingBackticks(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] == '`')
        {
            count++;
        }

        return count;
    }

    internal static bool IsSeparatorCell(string cell)
    {
        string stripped = cell.Trim(':', ' ');
        return stripped.Length > 0 && stripped.All(static ch => ch == '-');
    }
}
