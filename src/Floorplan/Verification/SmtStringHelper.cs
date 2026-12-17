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

    /// <summary>
    /// Returns the SMT-LIB2 assertion stating that every scalar value in <paramref name="smtString"/>
    /// lies in the non-surrogate Basic Multilingual Plane (<c>U+0000..U+D7FF</c> or <c>U+E000..U+FFFF</c>),
    /// so UTF-16 <c>string.Length</c> matches SMT-LIB2 <c>(str.len s)</c>.
    /// </summary>
    /// <param name="smtString">Encoded SMT-LIB2 string term.</param>
    /// <returns>SMT-LIB2 boolean assertion.</returns>
    public static string BuildBmpOnlyAssertion(string smtString)
    {
        return $"(str.in_re {smtString} (re.* (re.union (re.range \"\\u{{0}}\" \"\\u{{d7ff}}\") (re.range \"\\u{{e000}}\" \"\\u{{ffff}}\"))))";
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
