using System.Globalization;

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

    /// <summary><c>and</c></summary>
    And,

    /// <summary><c>or</c></summary>
    Or,

    /// <summary><c>not</c></summary>
    Not,

    /// <summary><c>implies</c></summary>
    Implies,

    /// <summary><c>true</c></summary>
    True,

    /// <summary><c>false</c></summary>
    False,

    /// <summary>End of input.</summary>
    End,

    /// <summary>Hexadecimal integer literal (<c>0x...</c>).</summary>
    HexNumber,

    /// <summary>Bitwise AND (<c>&amp;</c>).</summary>
    BitAnd,

    /// <summary>Bitwise OR (<c>|</c>).</summary>
    BitOr,

    /// <summary>Bitwise XOR (<c>^</c>).</summary>
    BitXor,

    /// <summary>Bitwise complement (<c>~</c>).</summary>
    BitNot,

    /// <summary>Left shift (<c>&lt;&lt;</c>).</summary>
    ShiftLeft,

    /// <summary>Arithmetic right shift (<c>&gt;&gt;</c>).</summary>
    ShiftRight,

    /// <summary>Unsigned logical right shift (<c>&gt;&gt;&gt;</c>).</summary>
    UnsignedShiftRight,

    /// <summary><c>null</c></summary>
    Null,

    /// <summary>Single-quoted 1-character literal (e.g. <c>'a'</c>).</summary>
    CharLiteral,
}

/// <summary>
/// Parses <c>*.cs.v.md</c> contract expressions (supporting arithmetic, bitwise/shift ops,
/// comparisons, chained comparisons, boolean operators, <c>implies</c>, hex/decimal/string literals,
/// built-in calls, parentheses, and identifiers).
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
        List<ContractToken> tokens = ContractExprTokenizer.Tokenize(text);
        var parser = new Parser(tokens);
        ContractExpr expr = parser.ParseImplies();
        parser.ExpectEnd();
        return expr;
    }

    private sealed class Parser(List<ContractToken> tokens)
    {
        private int _pos;

        private ContractToken Current => tokens[_pos];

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
            if (Current.Kind is ContractTokenKind.Eq or ContractTokenKind.Neq)
            {
                ContractBinaryOp op = Current.Kind == ContractTokenKind.Eq
                    ? ContractBinaryOp.Equal
                    : ContractBinaryOp.NotEqual;
                _pos++;
                left = new BinaryContractExpr(op, left, ParseComparison());
                if (Current.Kind is ContractTokenKind.Eq or ContractTokenKind.Neq)
                {
                    throw new FormatException($"Equality operator '{Current.Text}' cannot be chained in contract expressions.");
                }
            }

            return left;
        }

        private ContractExpr ParseComparison()
        {
            ContractExpr left = ParseBitOr();
            if (!TryMapComparison(Current.Kind, out ContractBinaryOp firstOp))
            {
                return left;
            }

            _pos++;
            ContractExpr right = ParseBitOr();
            ContractExpr combined = new BinaryContractExpr(firstOp, left, right);
            ContractExpr prevRight = right;

            while (TryMapComparison(Current.Kind, out ContractBinaryOp nextOp))
            {
                _pos++;
                ContractExpr nextRight = ParseBitOr();
                combined = new BinaryContractExpr(
                    ContractBinaryOp.And,
                    combined,
                    new BinaryContractExpr(nextOp, prevRight, nextRight));
                prevRight = nextRight;
            }

            return combined;
        }

        private ContractExpr ParseBitOr()
        {
            ContractExpr left = ParseBitXor();
            while (Match(ContractTokenKind.BitOr))
            {
                left = new BinaryContractExpr(ContractBinaryOp.BitOr, left, ParseBitXor());
            }

            return left;
        }

        private ContractExpr ParseBitXor()
        {
            ContractExpr left = ParseBitAnd();
            while (Match(ContractTokenKind.BitXor))
            {
                left = new BinaryContractExpr(ContractBinaryOp.BitXor, left, ParseBitAnd());
            }

            return left;
        }

        private ContractExpr ParseBitAnd()
        {
            ContractExpr left = ParseShift();
            while (Match(ContractTokenKind.BitAnd))
            {
                left = new BinaryContractExpr(ContractBinaryOp.BitAnd, left, ParseShift());
            }

            return left;
        }

        private ContractExpr ParseShift()
        {
            ContractExpr left = ParseAdditive();
            while (Current.Kind is ContractTokenKind.ShiftLeft or ContractTokenKind.ShiftRight or ContractTokenKind.UnsignedShiftRight)
            {
                ContractBinaryOp op = Current.Kind switch
                {
                    ContractTokenKind.ShiftLeft => ContractBinaryOp.ShiftLeft,
                    ContractTokenKind.ShiftRight => ContractBinaryOp.ShiftRight,
                    _ => ContractBinaryOp.UnsignedShiftRight,
                };
                _pos++;
                left = new BinaryContractExpr(op, left, ParseAdditive());
            }

            return left;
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
                if (Current.Kind == ContractTokenKind.Number
                    && string.Equals(Current.Text.TrimStart('0'), "9223372036854775808", StringComparison.Ordinal))
                {
                    _pos++;
                    return new IntLiteralExpr(long.MinValue);
                }

                return new UnaryContractExpr(ContractUnaryOp.Negate, ParseUnary());
            }

            if (Match(ContractTokenKind.Not))
            {
                return new UnaryContractExpr(ContractUnaryOp.Not, ParseUnary());
            }

            if (Match(ContractTokenKind.BitNot))
            {
                return new UnaryContractExpr(ContractUnaryOp.BitNot, ParseUnary());
            }

            return ParsePrimary();
        }

        private ContractExpr ParsePrimary()
        {
            ContractToken tok = Current;
            if (Match(ContractTokenKind.Number))
            {
                if (!long.TryParse(tok.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long intVal))
                {
                    throw new FormatException($"Integer literal '{tok.Text}' is out of range in contract expression.");
                }

                return new IntLiteralExpr(intVal);
            }

            if (Match(ContractTokenKind.HexNumber))
            {
                if (!ulong.TryParse(tok.Text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong unsignedVal))
                {
                    throw new FormatException($"Hexadecimal literal '0x{tok.Text}' is out of range in contract expression.");
                }

                return new HexLiteralExpr(unsignedVal);
            }

            if (Match(ContractTokenKind.DecimalNumber))
            {
                if (!decimal.TryParse(tok.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal decVal))
                {
                    throw new FormatException($"Decimal literal '{tok.Text}' is out of range in contract expression.");
                }

                return new DecimalLiteralExpr(decVal);
            }

            if (Match(ContractTokenKind.StringLiteral))
            {
                return new StringLiteralExpr(tok.Text);
            }

            if (Match(ContractTokenKind.CharLiteral))
            {
                return new CharLiteralExpr(tok.Text[0]);
            }

            if (Match(ContractTokenKind.True))
            {
                return new BoolLiteralExpr(true);
            }

            if (Match(ContractTokenKind.False))
            {
                return new BoolLiteralExpr(false);
            }

            if (Match(ContractTokenKind.Null))
            {
                return new NullLiteralExpr();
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

            SmtQuantifierHelper.ValidateCall(name, args);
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
