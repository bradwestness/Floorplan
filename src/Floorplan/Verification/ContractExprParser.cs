using System.Globalization;
using System.Text;

namespace Floorplan.Verification;

/// <summary>
/// Lexical token classification for contract expressions.
/// </summary>
public enum ContractTokenKind
{
    /// <summary>Integer literal.</summary>
    Number,

    /// <summary>Base-10 decimal literal (e.g. <c>19.99</c>).</summary>
    DecimalNumber,

    /// <summary>String literal.</summary>
    StringLiteral,

    /// <summary>Identifier or dotted enum member.</summary>
    Identifier,

    /// <summary><c>+</c></summary>
    Plus,

    /// <summary><c>-</c></summary>
    Minus,

    /// <summary><c>*</c></summary>
    Star,

    /// <summary><c>/</c></summary>
    Slash,

    /// <summary><c>%</c></summary>
    Percent,

    /// <summary><c>(</c></summary>
    LParen,

    /// <summary><c>)</c></summary>
    RParen,

    /// <summary><c>,</c></summary>
    Comma,

    /// <summary><c>==</c></summary>
    Eq,

    /// <summary><c>!=</c></summary>
    Neq,

    /// <summary><c>&lt;</c></summary>
    Lt,

    /// <summary><c>&lt;=</c></summary>
    Le,

    /// <summary><c>&gt;</c></summary>
    Gt,

    /// <summary><c>&gt;=</c></summary>
    Ge,

    /// <summary><c>and</c> / <c>&amp;&amp;</c></summary>
    And,

    /// <summary><c>or</c> / <c>||</c></summary>
    Or,

    /// <summary><c>not</c> / <c>!</c></summary>
    Not,

    /// <summary><c>implies</c> / <c>=&gt;</c></summary>
    Implies,

    /// <summary><c>true</c></summary>
    True,

    /// <summary><c>false</c></summary>
    False,

    /// <summary>End of input.</summary>
    End,
}

/// <summary>
/// Parses <c>*.cs.md</c> contract expressions (supporting arithmetic, comparisons, chained comparisons,
/// boolean operators, <c>implies</c>, string literals, built-in calls, parentheses, and identifiers).
/// </summary>
public static class ContractExprParser
{
    /// <summary>
    /// Parses a contract expression string into a <see cref="ContractExpr"/> AST.
    /// </summary>
    /// <param name="text">Expression text.</param>
    /// <returns>The parsed AST node.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">Thrown when the expression contains invalid syntax.</exception>
    public static ContractExpr Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<Token> tokens = Tokenize(text);
        var parser = new Parser(tokens);
        ContractExpr expr = parser.ParseImplies();
        parser.ExpectEnd();
        return expr;
    }

    private readonly record struct Token(ContractTokenKind Kind, string Text);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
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

        tokens.Add(new Token(ContractTokenKind.End, string.Empty));
        return tokens;
    }

    private static Token ReadStringLiteral(string text, ref int index)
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
        return new Token(ContractTokenKind.StringLiteral, sb.ToString());
    }

    private static Token ReadNumber(string text, ref int index)
    {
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
        return new Token(hasDot ? ContractTokenKind.DecimalNumber : ContractTokenKind.Number, cleaned);
    }

    private static Token ReadIdentifierOrKeyword(string text, ref int index)
    {
        int start = index;
        while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] is '_' or '.'))
        {
            index++;
        }

        string word = text[start..index];
        return new Token(Spec.SpecSyntaxRules.ClassifyKeyword(word), word);
    }

    private static Token ReadOperator(string text, ref int index)
    {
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
            _ => null,
        };

        if (twoCharKind is ContractTokenKind matchedTwo)
        {
            index += 2;
            return new Token(matchedTwo, two);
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
            _ => throw new FormatException($"Unexpected character '{ch}' in contract expression."),
        };
        return new Token(singleKind, ch.ToString());
    }

    private sealed class Parser(List<Token> tokens)
    {
        private int _pos;

        private Token Current => tokens[_pos];

        public void ExpectEnd()
        {
            if (Current.Kind != ContractTokenKind.End)
            {
                throw new FormatException($"Unexpected token '{Current.Text}' in contract expression.");
            }
        }

        public ContractExpr ParseImplies()
        {
            ContractExpr left = ParseOr();
            if (Match(ContractTokenKind.Implies))
            {
                return new BinaryContractExpr(ContractBinaryOp.Implies, left, ParseImplies());
            }

            return left;
        }

        private ContractExpr ParseOr()
        {
            ContractExpr left = ParseAnd();
            while (Match(ContractTokenKind.Or))
            {
                left = new BinaryContractExpr(ContractBinaryOp.Or, left, ParseAnd());
            }

            return left;
        }

        private ContractExpr ParseAnd()
        {
            ContractExpr left = ParseEquality();
            while (Match(ContractTokenKind.And))
            {
                left = new BinaryContractExpr(ContractBinaryOp.And, left, ParseEquality());
            }

            return left;
        }

        private ContractExpr ParseEquality()
        {
            ContractExpr left = ParseComparison();
            while (Current.Kind is ContractTokenKind.Eq or ContractTokenKind.Neq)
            {
                ContractBinaryOp op = Current.Kind == ContractTokenKind.Eq
                    ? ContractBinaryOp.Equal
                    : ContractBinaryOp.NotEqual;
                _pos++;
                left = new BinaryContractExpr(op, left, ParseComparison());
            }

            return left;
        }

        private ContractExpr ParseComparison()
        {
            ContractExpr left = ParseAdditive();
            if (!TryMapComparison(Current.Kind, out ContractBinaryOp firstOp))
            {
                return left;
            }

            _pos++;
            ContractExpr right = ParseAdditive();
            ContractExpr combined = new BinaryContractExpr(firstOp, left, right);
            ContractExpr prevRight = right;

            while (TryMapComparison(Current.Kind, out ContractBinaryOp nextOp))
            {
                _pos++;
                ContractExpr nextRight = ParseAdditive();
                combined = new BinaryContractExpr(
                    ContractBinaryOp.And,
                    combined,
                    new BinaryContractExpr(nextOp, prevRight, nextRight));
                prevRight = nextRight;
            }

            return combined;
        }

        private ContractExpr ParseAdditive()
        {
            ContractExpr left = ParseMultiplicative();
            while (Current.Kind is ContractTokenKind.Plus or ContractTokenKind.Minus)
            {
                ContractBinaryOp op = Current.Kind == ContractTokenKind.Plus
                    ? ContractBinaryOp.Add
                    : ContractBinaryOp.Subtract;
                _pos++;
                left = new BinaryContractExpr(op, left, ParseMultiplicative());
            }

            return left;
        }

        private ContractExpr ParseMultiplicative()
        {
            ContractExpr left = ParseUnary();
            while (Current.Kind is ContractTokenKind.Star or ContractTokenKind.Slash or ContractTokenKind.Percent)
            {
                ContractBinaryOp op = Current.Kind switch
                {
                    ContractTokenKind.Star => ContractBinaryOp.Multiply,
                    ContractTokenKind.Slash => ContractBinaryOp.Divide,
                    _ => ContractBinaryOp.Modulo,
                };
                _pos++;
                left = new BinaryContractExpr(op, left, ParseUnary());
            }

            return left;
        }

        private ContractExpr ParseUnary()
        {
            if (Match(ContractTokenKind.Minus))
            {
                return new UnaryContractExpr(ContractUnaryOp.Negate, ParseUnary());
            }

            if (Match(ContractTokenKind.Not))
            {
                return new UnaryContractExpr(ContractUnaryOp.Not, ParseUnary());
            }

            return ParsePrimary();
        }

        private ContractExpr ParsePrimary()
        {
            Token tok = Current;
            if (Match(ContractTokenKind.Number))
            {
                return new IntLiteralExpr(long.Parse(tok.Text, CultureInfo.InvariantCulture));
            }

            if (Match(ContractTokenKind.DecimalNumber))
            {
                return new DecimalLiteralExpr(decimal.Parse(tok.Text, CultureInfo.InvariantCulture));
            }

            if (Match(ContractTokenKind.StringLiteral))
            {
                return new StringLiteralExpr(tok.Text);
            }

            if (Match(ContractTokenKind.True))
            {
                return new BoolLiteralExpr(true);
            }

            if (Match(ContractTokenKind.False))
            {
                return new BoolLiteralExpr(false);
            }

            if (Match(ContractTokenKind.Identifier))
            {
                return Match(ContractTokenKind.LParen)
                    ? ParseCallArguments(tok.Text)
                    : new IdentifierExpr(tok.Text);
            }

            if (Match(ContractTokenKind.LParen))
            {
                ContractExpr inner = ParseImplies();
                if (!Match(ContractTokenKind.RParen))
                {
                    throw new FormatException("Missing closing ')' in contract expression.");
                }

                return inner;
            }

            throw new FormatException($"Unexpected token '{tok.Text}' in contract expression.");
        }

        private CallContractExpr ParseCallArguments(string name)
        {
            var args = new List<ContractExpr>();
            if (!Match(ContractTokenKind.RParen))
            {
                do
                {
                    args.Add(ParseImplies());
                }
                while (Match(ContractTokenKind.Comma));

                if (!Match(ContractTokenKind.RParen))
                {
                    throw new FormatException($"Missing closing ')' in call to '{name}'.");
                }
            }

            return new CallContractExpr(name, args);
        }

        private bool Match(ContractTokenKind kind)
        {
            if (Current.Kind != kind)
            {
                return false;
            }

            _pos++;
            return true;
        }

        private static bool TryMapComparison(ContractTokenKind kind, out ContractBinaryOp op)
        {
            switch (kind)
            {
                case ContractTokenKind.Lt:
                    op = ContractBinaryOp.LessThan;
                    return true;
                case ContractTokenKind.Le:
                    op = ContractBinaryOp.LessOrEqual;
                    return true;
                case ContractTokenKind.Gt:
                    op = ContractBinaryOp.GreaterThan;
                    return true;
                case ContractTokenKind.Ge:
                    op = ContractBinaryOp.GreaterOrEqual;
                    return true;
                default:
                    op = default;
                    return false;
            }
        }
    }
}
