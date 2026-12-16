using System.Text;

namespace Floorplan.Verification;

internal readonly record struct ContractToken(ContractTokenKind Kind, string Text);

/// <summary>
/// Lexer for <c>*.cs.v.md</c> contract expressions.
/// </summary>
internal static class ContractExprTokenizer
{
    public static List<ContractToken> Tokenize(string text)
    {
        var tokens = new List<ContractToken>();
        int i = 0;

        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            if (text[i] == '"')
            {
                tokens.Add(ReadStringLiteral(text, ref i));
                continue;
            }

            if (char.IsDigit(text[i]))
            {
                tokens.Add(ReadNumber(text, ref i));
                continue;
            }

            if (char.IsLetter(text[i]) || text[i] == '_')
            {
                tokens.Add(ReadIdentifierOrKeyword(text, ref i));
                continue;
            }

            tokens.Add(ReadOperator(text, ref i));
        }

        tokens.Add(new ContractToken(ContractTokenKind.End, string.Empty));
        return tokens;
    }

    private static ContractToken ReadStringLiteral(string text, ref int index)
    {
        index++;
        var sb = new StringBuilder();
        while (index < text.Length && text[index] != '"')
        {
            if (text[index] == '\\' && index + 1 < text.Length)
            {
                index++;
                sb.Append(text[index] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    _ => text[index],
                });
                index++;
                continue;
            }

            sb.Append(text[index++]);
        }

        if (index >= text.Length)
        {
            throw new FormatException("Unterminated string literal in contract expression.");
        }

        index++;
        return new ContractToken(ContractTokenKind.StringLiteral, sb.ToString());
    }

    private static ContractToken ReadNumber(string text, ref int index)
    {
        if (text[index] == '0' && index + 1 < text.Length && text[index + 1] is 'x' or 'X')
        {
            index += 2;
            int hexStart = index;
            while (index < text.Length && (IsHexDigit(text[index]) || text[index] == '_'))
            {
                index++;
            }

            string hexDigits = text[hexStart..index].Replace("_", string.Empty, StringComparison.Ordinal);
            if (hexDigits.Length == 0)
            {
                throw new FormatException("Expected hexadecimal digits after '0x' in contract expression.");
            }

            return new ContractToken(ContractTokenKind.HexNumber, hexDigits);
        }

        int start = index;
        bool hasDot = false;
        while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '_' || (text[index] == '.' && !hasDot && index + 1 < text.Length && char.IsDigit(text[index + 1]))))
        {
            if (text[index] == '.')
            {
                hasDot = true;
            }

            index++;
        }

        string cleaned = text[start..index].Replace("_", string.Empty, StringComparison.Ordinal);
        return new ContractToken(hasDot ? ContractTokenKind.DecimalNumber : ContractTokenKind.Number, cleaned);
    }

    private static ContractToken ReadIdentifierOrKeyword(string text, ref int index)
    {
        int start = index;
        while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] is '_' or '.'))
        {
            index++;
        }

        string word = text[start..index];
        return new ContractToken(Spec.SpecSyntaxRules.ClassifyKeyword(word), word);
    }

    private static ContractToken ReadOperator(string text, ref int index)
    {
        if (index + 2 < text.Length && text.Substring(index, 3) == ">>>")
        {
            index += 3;
            return new ContractToken(ContractTokenKind.UnsignedShiftRight, ">>>");
        }

        string two = index + 1 < text.Length ? text.Substring(index, 2) : string.Empty;
        ContractTokenKind? twoCharKind = two switch
        {
            "==" => ContractTokenKind.Eq,
            "!=" => ContractTokenKind.Neq,
            "<=" => ContractTokenKind.Le,
            ">=" => ContractTokenKind.Ge,
            "&&" => ContractTokenKind.And,
            "||" => ContractTokenKind.Or,
            "=>" => ContractTokenKind.Implies,
            "<<" => ContractTokenKind.ShiftLeft,
            ">>" => ContractTokenKind.ShiftRight,
            _ => null,
        };

        if (twoCharKind is ContractTokenKind matchedTwo)
        {
            index += 2;
            return new ContractToken(matchedTwo, two);
        }

        char ch = text[index++];
        ContractTokenKind singleKind = ch switch
        {
            '+' => ContractTokenKind.Plus,
            '-' => ContractTokenKind.Minus,
            '*' => ContractTokenKind.Star,
            '/' => ContractTokenKind.Slash,
            '%' => ContractTokenKind.Percent,
            '(' => ContractTokenKind.LParen,
            ')' => ContractTokenKind.RParen,
            ',' => ContractTokenKind.Comma,
            '<' => ContractTokenKind.Lt,
            '>' => ContractTokenKind.Gt,
            '!' => ContractTokenKind.Not,
            '~' => ContractTokenKind.BitNot,
            '&' => ContractTokenKind.BitAnd,
            '|' => ContractTokenKind.BitOr,
            '^' => ContractTokenKind.BitXor,
            _ => throw new FormatException($"Unexpected character '{ch}' in contract expression."),
        };
        return new ContractToken(singleKind, ch.ToString());
    }

    private static bool IsHexDigit(char ch)
    {
        return (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
    }
}
