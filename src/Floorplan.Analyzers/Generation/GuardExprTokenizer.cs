using System.Globalization;
using System.Text;

namespace Floorplan.Analyzers.Generation;

internal enum GuardTokenKind
{
    Number,
    DecimalNumber,
    StringLiteral,
    CharLiteral,
    Identifier,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    LParen,
    RParen,
    Comma,
    Eq,
    Neq,
    Lt,
    Le,
    Gt,
    Ge,
    And,
    Or,
    NotKeyword,
    Implies,
    True,
    False,
    Null,
    End,
}

internal readonly struct GuardToken
{
    public GuardToken(GuardTokenKind kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    public GuardTokenKind Kind { get; }

    public string Text { get; }
}

/// <summary>
/// Lexer for <c>- Given</c> precondition contract expressions.
/// </summary>
internal static class GuardExprTokenizer
{
    public static List<GuardToken> Tokenize(string text)
    {
        var tokens = new List<GuardToken>();
        int i = 0;

        while (i < text.Length)
        {
            char ch = text[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == '"')
            {
                tokens.Add(ReadStringLiteral(text, ref i));
                continue;
            }

            if (ch == '\'')
            {
                tokens.Add(ReadCharLiteral(text, ref i));
                continue;
            }

            if (IsAsciiDigit(ch))
            {
                tokens.Add(ReadNumber(text, ref i));
                continue;
            }

            if (IsAsciiIdentStart(ch))
            {
                tokens.Add(ReadIdentifierOrKeyword(text, ref i));
                continue;
            }

            tokens.Add(ReadOperator(text, ref i));
        }

        tokens.Add(new GuardToken(GuardTokenKind.End, string.Empty));
        return tokens;
    }

    private static GuardToken ReadStringLiteral(string text, ref int index)
    {
        index++;
        var sb = new StringBuilder();
        while (index < text.Length && text[index] != '"')
        {
            sb.Append(ReadEscapedChar(text, ref index));
        }

        if (index >= text.Length)
        {
            throw new FormatException("Unterminated string literal in Given clause.");
        }

        index++;
        return new GuardToken(GuardTokenKind.StringLiteral, sb.ToString());
    }

    private static GuardToken ReadCharLiteral(string text, ref int index)
    {
        index++;
        var sb = new StringBuilder();
        while (index < text.Length && text[index] != '\'')
        {
            sb.Append(ReadEscapedChar(text, ref index));
        }

        if (index >= text.Length)
        {
            throw new FormatException("Unterminated single-quoted literal in Given clause.");
        }

        index++;
        string value = sb.ToString();
        return value.Length == 1
            ? new GuardToken(GuardTokenKind.CharLiteral, value)
            : new GuardToken(GuardTokenKind.StringLiteral, value);
    }

    internal static char ReadEscapedChar(string text, ref int index)
    {
        if (text[index] != '\\')
        {
            return text[index++];
        }

        if (index + 1 >= text.Length)
        {
            throw new FormatException("Trailing backslash in literal escape.");
        }

        index++;
        char escaped = text[index++];
        return escaped switch
        {
            'n' => '\n',
            'r' => '\r',
            't' => '\t',
            '0' => '\0',
            'a' => '\a',
            'b' => '\b',
            'f' => '\f',
            'v' => '\v',
            '"' => '"',
            '\'' => '\'',
            '\\' => '\\',
            '|' => '|',
            'x' => ReadHexEscape(text, ref index, 2),
            'u' => ReadHexEscape(text, ref index, 4),
            _ => throw new FormatException($"Unsupported escape sequence '\\{escaped}'."),
        };
    }

    private static char ReadHexEscape(string text, ref int index, int digits)
    {
        if (index + digits > text.Length)
        {
            throw new FormatException($"Incomplete \\{(digits == 2 ? "xNN" : "uXXXX")} escape sequence.");
        }

        string hex = text.Substring(index, digits);
        if (!ushort.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
        {
            throw new FormatException($"Invalid \\{(digits == 2 ? "x" : "u")}{hex} escape sequence.");
        }

        index += digits;
        return (char)code;
    }

    private static GuardToken ReadNumber(string text, ref int index)
    {
        int start = index;
        bool hasDot = false;
        while (index < text.Length)
        {
            char ch = text[index];
            if (IsAsciiDigit(ch))
            {
                index++;
            }
            else if (ch == '_' && index + 1 < text.Length && IsAsciiDigit(text[index + 1]))
            {
                index++;
            }
            else if (ch == '.' && !hasDot && index + 1 < text.Length && IsAsciiDigit(text[index + 1]))
            {
                hasDot = true;
                index++;
            }
            else
            {
                break;
            }
        }

        string cleaned = text.Substring(start, index - start).Replace("_", string.Empty);
        if (hasDot && !decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
        {
            throw new FormatException($"Decimal literal '{cleaned}' is out of range in Given clause.");
        }

        return new GuardToken(hasDot ? GuardTokenKind.DecimalNumber : GuardTokenKind.Number, cleaned);
    }

    private static GuardToken ReadIdentifierOrKeyword(string text, ref int index)
    {
        int start = index;
        while (index < text.Length)
        {
            char ch = text[index];
            if (IsAsciiIdentPart(ch))
            {
                index++;
            }
            else if (ch == '.' && index + 1 < text.Length && IsAsciiIdentStart(text[index + 1]))
            {
                index++;
            }
            else
            {
                break;
            }
        }

        string word = text.Substring(start, index - start);
        GuardTokenKind kind = word switch
        {
            "and" => GuardTokenKind.And,
            "or" => GuardTokenKind.Or,
            "not" => GuardTokenKind.NotKeyword,
            "implies" => GuardTokenKind.Implies,
            "true" => GuardTokenKind.True,
            "false" => GuardTokenKind.False,
            "null" => GuardTokenKind.Null,
            _ => GuardTokenKind.Identifier,
        };
        return new GuardToken(kind, word);
    }

    private static GuardToken ReadOperator(string text, ref int index)
    {
        if (index + 1 < text.Length)
        {
            string two = text.Substring(index, 2);
            GuardTokenKind? twoKind = two switch
            {
                "==" => GuardTokenKind.Eq,
                "!=" => GuardTokenKind.Neq,
                "<=" => GuardTokenKind.Le,
                ">=" => GuardTokenKind.Ge,
                _ => null,
            };

            if (twoKind is GuardTokenKind matched)
            {
                index += 2;
                return new GuardToken(matched, two);
            }
        }

        char ch = text[index++];
        GuardTokenKind single = ch switch
        {
            '+' => GuardTokenKind.Plus,
            '-' => GuardTokenKind.Minus,
            '*' => GuardTokenKind.Star,
            '/' => GuardTokenKind.Slash,
            '%' => GuardTokenKind.Percent,
            '(' => GuardTokenKind.LParen,
            ')' => GuardTokenKind.RParen,
            ',' => GuardTokenKind.Comma,
            '<' => GuardTokenKind.Lt,
            '>' => GuardTokenKind.Gt,
            _ => throw new FormatException($"Unexpected character '{ch}' in Given clause."),
        };
        return new GuardToken(single, ch.ToString());
    }

    private static bool IsAsciiDigit(char ch) => ch >= '0' && ch <= '9';

    private static bool IsAsciiIdentStart(char ch) => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_';

    private static bool IsAsciiIdentPart(char ch) => IsAsciiIdentStart(ch) || IsAsciiDigit(ch);
}
