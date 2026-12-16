using System.Globalization;

namespace Floorplan.Verification;

/// <summary>
/// Unary operator in a <c>*.cs.md</c> contract expression.
/// </summary>
public enum ContractUnaryOp
{
    /// <summary>Arithmetic negation (<c>-</c>).</summary>
    Negate,

    /// <summary>Logical negation (<c>not</c> / <c>!</c>).</summary>
    Not,
}

/// <summary>
/// Binary operator in a <c>*.cs.md</c> contract expression.
/// </summary>
public enum ContractBinaryOp
{
    /// <summary>Addition (<c>+</c>).</summary>
    Add,

    /// <summary>Subtraction (<c>-</c>).</summary>
    Subtract,

    /// <summary>Multiplication (<c>*</c>).</summary>
    Multiply,

    /// <summary>Truncating division (<c>/</c>).</summary>
    Divide,

    /// <summary>Truncating remainder (<c>%</c>).</summary>
    Modulo,

    /// <summary>Equality (<c>==</c>).</summary>
    Equal,

    /// <summary>Inequality (<c>!=</c>).</summary>
    NotEqual,

    /// <summary>Less than (<c>&lt;</c>).</summary>
    LessThan,

    /// <summary>Less than or equal (<c>&lt;=</c>).</summary>
    LessOrEqual,

    /// <summary>Greater than (<c>&gt;</c>).</summary>
    GreaterThan,

    /// <summary>Greater than or equal (<c>&gt;=</c>).</summary>
    GreaterOrEqual,

    /// <summary>Logical conjunction (<c>and</c> / <c>&amp;&amp;</c>).</summary>
    And,

    /// <summary>Logical disjunction (<c>or</c> / <c>||</c>).</summary>
    Or,

    /// <summary>Logical implication (<c>implies</c> / <c>=&gt;</c>).</summary>
    Implies,
}

/// <summary>
/// Base AST node for parsed <c>*.cs.md</c> contract expressions.
/// </summary>
public abstract record ContractExpr;

/// <summary>Integer literal contract expression.</summary>
/// <param name="Value">Signed 64-bit integer value.</param>
public sealed record IntLiteralExpr(long Value) : ContractExpr;

/// <summary>Boolean literal contract expression.</summary>
/// <param name="Value">Boolean value.</param>
public sealed record BoolLiteralExpr(bool Value) : ContractExpr;

/// <summary>Identifier reference (parameter name or <c>result</c>).</summary>
/// <param name="Name">Identifier name.</param>
public sealed record IdentifierExpr(string Name) : ContractExpr;

/// <summary>Unary operator contract expression.</summary>
/// <param name="Operator">Unary operator.</param>
/// <param name="Operand">Inner expression.</param>
public sealed record UnaryContractExpr(ContractUnaryOp Operator, ContractExpr Operand) : ContractExpr;

/// <summary>Binary operator contract expression.</summary>
/// <param name="Operator">Binary operator.</param>
/// <param name="Left">Left operand.</param>
/// <param name="Right">Right operand.</param>
public sealed record BinaryContractExpr(ContractBinaryOp Operator, ContractExpr Left, ContractExpr Right) : ContractExpr;

/// <summary>
/// Parses <c>*.cs.md</c> contract expressions (supporting arithmetic, comparisons, chained comparisons,
/// boolean operators, <c>implies</c>, parentheses, literals, and identifiers).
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

    private enum TokenKind
    {
        Number,
        Identifier,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
        LParen,
        RParen,
        Eq,
        Neq,
        Lt,
        Le,
        Gt,
        Ge,
        And,
        Or,
        Not,
        Implies,
        True,
        False,
        End,
    }

    private readonly record struct Token(TokenKind Kind, string Text);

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

        tokens.Add(new Token(TokenKind.End, string.Empty));
        return tokens;
    }

    private static Token ReadNumber(string text, ref int index)
    {
        int start = index;
        while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '_'))
        {
            index++;
        }

        return new Token(TokenKind.Number, text[start..index].Replace("_", string.Empty, StringComparison.Ordinal));
    }

    private static Token ReadIdentifierOrKeyword(string text, ref int index)
    {
        int start = index;
        while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_'))
        {
            index++;
        }

        string word = text[start..index];
        TokenKind kind = word switch
        {
            "and" => TokenKind.And,
            "or" => TokenKind.Or,
            "not" => TokenKind.Not,
            "implies" => TokenKind.Implies,
            "true" => TokenKind.True,
            "false" => TokenKind.False,
            _ => TokenKind.Identifier,
        };
        return new Token(kind, word);
    }

    private static Token ReadOperator(string text, ref int index)
    {
        string two = index + 1 < text.Length ? text.Substring(index, 2) : string.Empty;
        TokenKind? twoCharKind = two switch
        {
            "==" => TokenKind.Eq,
            "!=" => TokenKind.Neq,
            "<=" => TokenKind.Le,
            ">=" => TokenKind.Ge,
            "&&" => TokenKind.And,
            "||" => TokenKind.Or,
            "=>" => TokenKind.Implies,
            _ => null,
        };

        if (twoCharKind is TokenKind matchedTwo)
        {
            index += 2;
            return new Token(matchedTwo, two);
        }

        char ch = text[index++];
        TokenKind singleKind = ch switch
        {
            '+' => TokenKind.Plus,
            '-' => TokenKind.Minus,
            '*' => TokenKind.Star,
            '/' => TokenKind.Slash,
            '%' => TokenKind.Percent,
            '(' => TokenKind.LParen,
            ')' => TokenKind.RParen,
            '<' => TokenKind.Lt,
            '>' => TokenKind.Gt,
            '!' => TokenKind.Not,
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
            if (Current.Kind != TokenKind.End)
            {
                throw new FormatException($"Unexpected token '{Current.Text}' in contract expression.");
            }
        }

        public ContractExpr ParseImplies()
        {
            ContractExpr left = ParseOr();
            if (Match(TokenKind.Implies))
            {
                ContractExpr right = ParseImplies();
                return new BinaryContractExpr(ContractBinaryOp.Implies, left, right);
            }

            return left;
        }

        private ContractExpr ParseOr()
        {
            ContractExpr left = ParseAnd();
            while (Match(TokenKind.Or))
            {
                left = new BinaryContractExpr(ContractBinaryOp.Or, left, ParseAnd());
            }

            return left;
        }

        private ContractExpr ParseAnd()
        {
            ContractExpr left = ParseEquality();
            while (Match(TokenKind.And))
            {
                left = new BinaryContractExpr(ContractBinaryOp.And, left, ParseEquality());
            }

            return left;
        }

        private ContractExpr ParseEquality()
        {
            ContractExpr left = ParseComparison();
            while (Current.Kind is TokenKind.Eq or TokenKind.Neq)
            {
                ContractBinaryOp op = Current.Kind == TokenKind.Eq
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
            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                ContractBinaryOp op = Current.Kind == TokenKind.Plus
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
            while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
            {
                ContractBinaryOp op = Current.Kind switch
                {
                    TokenKind.Star => ContractBinaryOp.Multiply,
                    TokenKind.Slash => ContractBinaryOp.Divide,
                    _ => ContractBinaryOp.Modulo,
                };
                _pos++;
                left = new BinaryContractExpr(op, left, ParseUnary());
            }

            return left;
        }

        private ContractExpr ParseUnary()
        {
            if (Match(TokenKind.Minus))
            {
                return new UnaryContractExpr(ContractUnaryOp.Negate, ParseUnary());
            }

            if (Match(TokenKind.Not))
            {
                return new UnaryContractExpr(ContractUnaryOp.Not, ParseUnary());
            }

            return ParsePrimary();
        }

        private ContractExpr ParsePrimary()
        {
            Token tok = Current;
            if (Match(TokenKind.Number))
            {
                return new IntLiteralExpr(long.Parse(tok.Text, CultureInfo.InvariantCulture));
            }

            if (Match(TokenKind.True))
            {
                return new BoolLiteralExpr(true);
            }

            if (Match(TokenKind.False))
            {
                return new BoolLiteralExpr(false);
            }

            if (Match(TokenKind.Identifier))
            {
                return new IdentifierExpr(tok.Text);
            }

            if (Match(TokenKind.LParen))
            {
                ContractExpr inner = ParseImplies();
                if (!Match(TokenKind.RParen))
                {
                    throw new FormatException("Missing closing ')' in contract expression.");
                }

                return inner;
            }

            throw new FormatException($"Unexpected token '{tok.Text}' in contract expression.");
        }

        private bool Match(TokenKind kind)
        {
            if (Current.Kind != kind)
            {
                return false;
            }

            _pos++;
            return true;
        }

        private static bool TryMapComparison(TokenKind kind, out ContractBinaryOp op)
        {
            switch (kind)
            {
                case TokenKind.Lt:
                    op = ContractBinaryOp.LessThan;
                    return true;
                case TokenKind.Le:
                    op = ContractBinaryOp.LessOrEqual;
                    return true;
                case TokenKind.Gt:
                    op = ContractBinaryOp.GreaterThan;
                    return true;
                case TokenKind.Ge:
                    op = ContractBinaryOp.GreaterOrEqual;
                    return true;
                default:
                    op = default;
                    return false;
            }
        }
    }
}
