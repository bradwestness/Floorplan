using System.Collections.Immutable;
using System.Text;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Quote- and escape-aware Markdown pipe-table row splitter used by <see cref="SpecMarkdownParser"/>.
/// </summary>
internal static class SpecTableRowSplitter
{
    public static ImmutableArray<string> SplitRow(string trimmed)
    {
        string inner = StripOuterPipes(trimmed);
        ImmutableArray<string>.Builder cells = ImmutableArray.CreateBuilder<string>();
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

            activeQuote = UpdateQuoteState(activeQuote, ch);
            current.Append(ch);
        }

        if (escaped)
        {
            current.Append('\\');
        }

        cells.Add(current.ToString().Trim());
        return cells.ToImmutable();
    }

    public static ImmutableArray<string> SplitTopLevelParams(string rawParams)
    {
        ImmutableArray<string>.Builder parts = ImmutableArray.CreateBuilder<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < rawParams.Length; i++)
        {
            char c = rawParams[i];
            if (c is '<' or '(' or '[')
            {
                depth++;
            }
            else if (c is '>' or ')' or ']' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(rawParams.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }

        parts.Add(rawParams.Substring(start).Trim());
        return parts.ToImmutable();
    }

    public static bool IsSeparatorCell(string cell)
    {
        string stripped = cell.Trim(':', ' ');
        if (stripped.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < stripped.Length; i++)
        {
            if (stripped[i] != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static string StripOuterPipes(string trimmed)
    {
        string inner = trimmed;
        if (inner.Length > 0 && inner[0] == '|')
        {
            inner = inner.Substring(1);
        }

        if (inner.Length > 0 && inner[inner.Length - 1] == '|' && !IsEscapedAt(inner, inner.Length - 1))
        {
            inner = inner.Substring(0, inner.Length - 1);
        }

        return inner;
    }

    private static char UpdateQuoteState(char activeQuote, char ch)
    {
        if (activeQuote != '\0')
        {
            return ch == activeQuote ? '\0' : activeQuote;
        }

        return ch is '"' or '\'' or '`' ? ch : '\0';
    }

    private static bool IsEscapedAt(string text, int index)
    {
        int slashes = 0;
        for (int i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return (slashes & 1) == 1;
    }
}
