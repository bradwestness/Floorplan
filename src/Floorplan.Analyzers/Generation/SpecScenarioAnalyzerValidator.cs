using System.Collections.Immutable;
using System.Globalization;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.3/v0.4 <c>#### Scenario:</c> <c>- Then</c> clauses inside the
/// <c>netstandard2.0</c> Roslyn source generator (<c>FP0001</c>): <c>fails with</c>, HTTP request
/// counts, inbound <c>http response status</c>, and <c>proc</c> invocation counts.
/// </summary>
internal static class SpecScenarioAnalyzerValidator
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
        if (!SpecV03AnalyzerValidator.TryUnwrapBackticks(rawExpr, out string expr))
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
