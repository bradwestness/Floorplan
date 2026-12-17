using System.Globalization;
using System.Text;

namespace Floorplan.Verification;

/// <summary>
/// SMT-LIB2 2.6 string literal formatting (with UTF-16 surrogate pair decoding and alphabet bounds)
/// and VerifiedMark Core v0.2 portable string predicate encodings.
/// </summary>
public static class SmtStringHelper
{
    private const int MaxSmtLib2CodePoint = 0x2FFFF;

    /// <summary>
    /// Formats a C# string as a valid SMT-LIB2 2.6 string literal, decoding valid UTF-16 surrogate pairs
    /// and failing closed on lone surrogates or code points exceeding <c>U+2FFFF</c>.
    /// </summary>
    /// <param name="value">String literal value.</param>
    /// <returns>SMT-LIB2 quoted string literal.</returns>
    public static string FormatString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    throw new NotSupportedException(
                        "String literal contains a lone UTF-16 high surrogate, which cannot be represented as a Unicode scalar value in SMT-LIB2.");
                }

                int codePoint = char.ConvertToUtf32(ch, value[++i]);
                if (codePoint > MaxSmtLib2CodePoint)
                {
                    throw new NotSupportedException(
                        $"String literal contains Unicode code point U+{codePoint:X} exceeding the SMT-LIB2 2.6 alphabet limit (U+2FFFF).");
                }

                sb.Append("\\u{").Append(codePoint.ToString("x", CultureInfo.InvariantCulture)).Append('}');
            }
            else if (char.IsLowSurrogate(ch))
            {
                throw new NotSupportedException(
                    "String literal contains a lone UTF-16 low surrogate, which cannot be represented as a Unicode scalar value in SMT-LIB2.");
            }
            else if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else if (ch == '\\' || ch is < ' ' or > '~')
            {
                sb.Append("\\u{").Append(((int)ch).ToString("x", CultureInfo.InvariantCulture)).Append('}');
            }
            else
            {
                sb.Append(ch);
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    private const string BmpPrefix = "(not (str.in_re ";
    private const string BmpSuffix = " (re.++ re.all (re.union (re.range \"\\u{d800}\" \"\\u{dfff}\") (re.range \"\\u{10000}\" \"\\u{2ffff}\")) re.all)))";

    /// <summary>
    /// Returns the SMT-LIB2 assertion stating that every scalar value in <paramref name="smtString"/>
    /// lies in the non-surrogate Basic Multilingual Plane (<c>U+0000..U+D7FF</c> or <c>U+E000..U+FFFF</c>),
    /// so UTF-16 <c>string.Length</c> matches SMT-LIB2 <c>(str.len s)</c>.
    /// </summary>
    /// <param name="smtString">Encoded SMT-LIB2 string term.</param>
    /// <returns>SMT-LIB2 boolean assertion.</returns>
    public static string BuildBmpOnlyAssertion(string smtString) => $"{BmpPrefix}{smtString}{BmpSuffix}";

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="assertionSmt"/> is a BMP-only obligation
    /// (bare or guarded by <c>(=&gt; path bmp)</c>) directly implied by a top-level ASCII or BMP-only
    /// precondition in <paramref name="preconditions"/>. Avoids redundant Kleene-star regex queries on older Z3 releases.
    /// </summary>
    /// <param name="assertionSmt">Encoded safety-obligation SMT-LIB2 assertion.</param>
    /// <param name="preconditions">Encoded top-level preconditions.</param>
    /// <returns><see langword="true"/> if syntactically discharged; otherwise <see langword="false"/>.</returns>
    public static bool IsDischargedBmpObligation(string assertionSmt, IReadOnlyList<string> preconditions)
    {
        ArgumentNullException.ThrowIfNull(assertionSmt);
        ArgumentNullException.ThrowIfNull(preconditions);
        string core = UnwrapImplicationConsequent(assertionSmt);
        if (!TryExtractBmpOperand(core, out string operand))
        {
            return false;
        }

        string bmp = BuildBmpOnlyAssertion(operand);
        string ascii = BuildIsAscii(operand);
        string printable = BuildIsAsciiPrintable(operand);
        string alnum = BuildIsAsciiAlphanumeric(operand);
        var facts = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pre in preconditions)
        {
            CollectTopLevelConjuncts(pre, facts);
        }

        return facts.Contains(bmp) || facts.Contains(ascii) || facts.Contains(printable) || facts.Contains(alnum);
    }

    private static bool TryExtractBmpOperand(string expr, out string operand)
    {
        operand = string.Empty;
        if (expr.Length <= BmpPrefix.Length + BmpSuffix.Length
            || !expr.StartsWith(BmpPrefix, StringComparison.Ordinal)
            || !expr.EndsWith(BmpSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        operand = expr[BmpPrefix.Length..^BmpSuffix.Length];
        return operand.Length > 0;
    }

    private static string UnwrapImplicationConsequent(string expr)
    {
        string current = expr;
        while (current.StartsWith("(=> ", StringComparison.Ordinal) && current.EndsWith(')'))
        {
            List<string> args = SplitSExprArgs(current, 4);
            if (args.Count != 2)
            {
                break;
            }

            current = args[1];
        }

        return current;
    }

    private static void CollectTopLevelConjuncts(string expr, HashSet<string> facts)
    {
        facts.Add(expr);
        if (expr.StartsWith("(and ", StringComparison.Ordinal) && expr.EndsWith(')'))
        {
            foreach (string arg in SplitSExprArgs(expr, 5))
            {
                CollectTopLevelConjuncts(arg, facts);
            }
        }
    }

    private static List<string> SplitSExprArgs(string expr, int start)
    {
        List<string> args = [];
        int end = expr.Length - 1;
        int i = start;
        while (i < end)
        {
            while (i < end && expr[i] == ' ')
            {
                i++;
            }

            if (i >= end)
            {
                break;
            }

            int tokenStart = i;
            i = AdvanceSExprToken(expr, i, end);
            args.Add(expr[tokenStart..i]);
        }

        return args;
    }

    private static int AdvanceSExprToken(string expr, int i, int end)
    {
        int depth = 0;
        bool inString = false;
        while (i < end)
        {
            char ch = expr[i];
            if (inString)
            {
                if (ch == '"')
                {
                    if (i + 1 < end && expr[i + 1] == '"')
                    {
                        i++;
                    }
                    else
                    {
                        inString = false;
                    }
                }
            }
            else if (ch == '"')
            {
                inString = true;
            }
            else if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
            else if (ch == ' ' && depth == 0)
            {
                return i;
            }

            i++;
        }

        return end;
    }

    /// <summary>
    /// Returns the SMT-LIB2 assertion for <c>is_empty(s)</c>.
    /// </summary>
    public static string BuildIsEmpty(string s) => $"(= {s} \"\")";

    /// <summary>
    /// Returns the SMT-LIB2 assertion for <c>is_ascii(s)</c> (<c>0x00..=0x7F</c>).
    /// </summary>
    public static string BuildIsAscii(string s) => $"(str.in_re {s} (re.* (re.range \"\\u{{0}}\" \"\\u{{7f}}\")))";

    /// <summary>
    /// Returns the SMT-LIB2 assertion for <c>is_ascii_printable(s)</c> (<c>0x20..=0x7E</c>).
    /// </summary>
    public static string BuildIsAsciiPrintable(string s) => $"(str.in_re {s} (re.* (re.range \"\\u{{20}}\" \"\\u{{7e}}\")))";

    /// <summary>
    /// Returns the SMT-LIB2 assertion for <c>is_ascii_alphanumeric(s)</c> (<c>[A-Za-z0-9]</c>).
    /// </summary>
    public static string BuildIsAsciiAlphanumeric(string s)
    {
        return $"(str.in_re {s} (re.* (re.union (re.range \"0\" \"9\") (re.range \"A\" \"Z\") (re.range \"a\" \"z\"))))";
    }

    /// <summary>
    /// Returns the SMT-LIB2 assertion for <c>has_control_chars(s)</c> (contains <c>0x00..=0x1F</c> or <c>0x7F</c>).
    /// </summary>
    public static string BuildHasControlChars(string s)
    {
        return $"(str.in_re {s} (re.++ re.all (re.union (re.range \"\\u{{0}}\" \"\\u{{1f}}\") (str.to_re \"\\u{{7f}}\")) re.all))";
    }

    /// <summary>
    /// Returns <see langword="true"/> when a C# string contains only non-surrogate BMP characters.
    /// </summary>
    public static bool IsBmpOnly(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsSurrogate(ch))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> when comparing a string length with <paramref name="op"/> against
    /// <paramref name="constant"/> is invariant between UTF-16 code-unit length and Unicode scalar length
    /// (emptiness checks: <c>== 0</c>, <c>!= 0</c>, <c>&gt; 0</c>, <c>&lt;= 0</c>, <c>&gt;= 0</c>, <c>&lt; 1</c>, <c>&gt;= 1</c>).
    /// </summary>
    public static bool IsLengthEmptinessInvariant(ContractBinaryOp op, long constant, bool lengthOnLeft)
    {
        if (!lengthOnLeft)
        {
            op = op switch
            {
                ContractBinaryOp.LessThan => ContractBinaryOp.GreaterThan,
                ContractBinaryOp.LessOrEqual => ContractBinaryOp.GreaterOrEqual,
                ContractBinaryOp.GreaterThan => ContractBinaryOp.LessThan,
                ContractBinaryOp.GreaterOrEqual => ContractBinaryOp.LessOrEqual,
                _ => op,
            };
        }

        return (op, constant) switch
        {
            (ContractBinaryOp.Equal or ContractBinaryOp.NotEqual or ContractBinaryOp.GreaterThan or ContractBinaryOp.LessOrEqual or ContractBinaryOp.GreaterOrEqual or ContractBinaryOp.LessThan, 0) => true,
            (ContractBinaryOp.LessThan or ContractBinaryOp.GreaterOrEqual, 1) => true,
            _ => false,
        };
    }
}
