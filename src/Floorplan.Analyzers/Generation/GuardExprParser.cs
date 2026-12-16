using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Parses <c>- Given</c> contract expressions into a <see cref="GuardExpr"/> AST for C# guard emission.
/// </summary>
internal static class GuardExprParser
{
    private const int MaxRecursionDepth = 128;

    public static bool TryParse(string text, out GuardExpr? expr, out string? error)
    {
        try
        {
            List<GuardToken> tokens = GuardExprTokenizer.Tokenize(text);
            var parser = new Parser(tokens);
            expr = parser.ParseImplies();
            parser.ExpectEnd();
            error = null;
            return true;
        }
        catch (FormatException ex)
        {
            expr = null;
            error = ex.Message;
            return false;
        }
    }

    private sealed class Parser
    {
        private readonly List<GuardToken> _tokens;
        private int _pos;
        private int _depth;

        public Parser(List<GuardToken> tokens)
        {
            _tokens = tokens;
        }

        private GuardToken Current => _tokens[_pos];

        public void ExpectEnd()
        {
            if (Current.Kind != GuardTokenKind.End)
            {
                throw new FormatException($"Unexpected token '{Current.Text}' in Given clause.");
            }
        }

        public GuardExpr ParseImplies()
        {
            EnterDepth();
            try
            {
                var chain = new List<GuardExpr> { ParseOr() };
                while (Match(GuardTokenKind.Implies))
                {
                    chain.Add(ParseOr());
                }

                GuardExpr result = chain[chain.Count - 1];
                for (int i = chain.Count - 2; i >= 0; i--)
                {
                    result = new GuardBinaryExpr(GuardBinaryOp.Implies, chain[i], result);
                }

                return result;
            }
            finally
            {
                _depth--;
            }
        }

        private GuardExpr ParseOr()
        {
            GuardExpr left = ParseAnd();
            while (Match(GuardTokenKind.Or))
            {
                left = new GuardBinaryExpr(GuardBinaryOp.Or, left, ParseAnd());
            }

            return left;
        }

        private GuardExpr ParseAnd()
        {
            GuardExpr left = ParseNot();
            while (Match(GuardTokenKind.And))
            {
                left = new GuardBinaryExpr(GuardBinaryOp.And, left, ParseNot());
            }

            return left;
        }

        private GuardExpr ParseNot()
        {
            int notCount = 0;
            while (Match(GuardTokenKind.NotKeyword))
            {
                notCount++;
            }

            GuardExpr inner = ParseEquality();
            for (int i = 0; i < notCount; i++)
            {
                inner = new GuardUnaryExpr(GuardUnaryOp.Not, inner);
            }

            return inner;
        }

        private GuardExpr ParseEquality()
        {
            GuardExpr left = ParseComparison();
            while (Current.Kind == GuardTokenKind.Eq || Current.Kind == GuardTokenKind.Neq)
            {
                GuardBinaryOp op = Current.Kind == GuardTokenKind.Eq ? GuardBinaryOp.Equal : GuardBinaryOp.NotEqual;
                _pos++;
                left = new GuardBinaryExpr(op, left, ParseComparison());
            }

            return left;
        }

        private GuardExpr ParseComparison()
        {
            GuardExpr left = ParseAdditive();
            if (!TryMapComparison(Current.Kind, out GuardBinaryOp firstOp))
            {
                return left;
            }

            _pos++;
            GuardExpr right = ParseAdditive();
            GuardExpr combined = new GuardBinaryExpr(firstOp, left, right);
            GuardExpr prevRight = right;

            while (TryMapComparison(Current.Kind, out GuardBinaryOp nextOp))
            {
                _pos++;
                GuardExpr nextRight = ParseAdditive();
                combined = new GuardBinaryExpr(
                    GuardBinaryOp.And,
                    combined,
                    new GuardBinaryExpr(nextOp, prevRight, nextRight));
                prevRight = nextRight;
            }

            return combined;
        }

        private GuardExpr ParseAdditive()
        {
            GuardExpr left = ParseMultiplicative();
            while (Current.Kind == GuardTokenKind.Plus || Current.Kind == GuardTokenKind.Minus)
            {
                GuardBinaryOp op = Current.Kind == GuardTokenKind.Plus ? GuardBinaryOp.Add : GuardBinaryOp.Subtract;
                _pos++;
                left = new GuardBinaryExpr(op, left, ParseMultiplicative());
            }

            return left;
        }

        private GuardExpr ParseMultiplicative()
        {
            GuardExpr left = ParseUnary();
            while (Current.Kind == GuardTokenKind.Star || Current.Kind == GuardTokenKind.Slash || Current.Kind == GuardTokenKind.Percent)
            {
                GuardBinaryOp op = Current.Kind switch
                {
                    GuardTokenKind.Star => GuardBinaryOp.Multiply,
                    GuardTokenKind.Slash => GuardBinaryOp.Divide,
                    _ => GuardBinaryOp.Modulo,
                };
                _pos++;
                left = new GuardBinaryExpr(op, left, ParseUnary());
            }

            return left;
        }

        private GuardExpr ParseUnary()
        {
            var ops = new List<GuardUnaryOp>();
            while (true)
            {
                if (Match(GuardTokenKind.Minus))
                {
                    ops.Add(GuardUnaryOp.Negate);
                }
                else if (Match(GuardTokenKind.Bang))
                {
                    ops.Add(GuardUnaryOp.Not);
                }
                else if (Match(GuardTokenKind.Plus))
                {
                    continue;
                }
                else
                {
                    break;
                }
            }

            GuardExpr expr = ParsePrimary();
            for (int i = ops.Count - 1; i >= 0; i--)
            {
                expr = new GuardUnaryExpr(ops[i], expr);
            }

            return expr;
        }

        private GuardExpr ParsePrimary()
        {
            GuardToken tok = Current;
            if (Match(GuardTokenKind.Number))
            {
                return new GuardIntLiteralExpr(tok.Text);
            }

            if (Match(GuardTokenKind.DecimalNumber))
            {
                return new GuardDecimalLiteralExpr(tok.Text);
            }

            if (Match(GuardTokenKind.StringLiteral))
            {
                return new GuardStringLiteralExpr(tok.Text);
            }

            if (Match(GuardTokenKind.CharLiteral))
            {
                return new GuardCharLiteralExpr(tok.Text[0]);
            }

            if (Match(GuardTokenKind.True))
            {
                return new GuardBoolLiteralExpr(true);
            }

            if (Match(GuardTokenKind.False))
            {
                return new GuardBoolLiteralExpr(false);
            }

            if (Match(GuardTokenKind.Null))
            {
                return new GuardNullLiteralExpr();
            }

            if (Match(GuardTokenKind.Identifier))
            {
                return Match(GuardTokenKind.LParen)
                    ? ParseCallArguments(tok.Text)
                    : new GuardIdentifierExpr(tok.Text);
            }

            if (Match(GuardTokenKind.LParen))
            {
                GuardExpr inner = ParseImplies();
                if (!Match(GuardTokenKind.RParen))
                {
                    throw new FormatException("Missing closing ')' in Given clause.");
                }

                return inner;
            }

            throw new FormatException($"Unexpected token '{tok.Text}' in Given clause.");
        }

        private GuardCallExpr ParseCallArguments(string name)
        {
            ImmutableArray<GuardExpr>.Builder args = ImmutableArray.CreateBuilder<GuardExpr>();
            if (!Match(GuardTokenKind.RParen))
            {
                do
                {
                    args.Add(ParseImplies());
                }
                while (Match(GuardTokenKind.Comma));

                if (!Match(GuardTokenKind.RParen))
                {
                    throw new FormatException($"Missing closing ')' in call to '{name}'.");
                }
            }

            return new GuardCallExpr(name, args.ToImmutable());
        }

        private void EnterDepth()
        {
            _depth++;
            if (_depth > MaxRecursionDepth)
            {
                throw new FormatException("Given clause exceeds maximum nesting depth.");
            }
        }

        private bool Match(GuardTokenKind kind)
        {
            if (Current.Kind != kind)
            {
                return false;
            }

            _pos++;
            return true;
        }

        private static bool TryMapComparison(GuardTokenKind kind, out GuardBinaryOp op)
        {
            switch (kind)
            {
                case GuardTokenKind.Lt:
                    op = GuardBinaryOp.LessThan;
                    return true;
                case GuardTokenKind.Le:
                    op = GuardBinaryOp.LessOrEqual;
                    return true;
                case GuardTokenKind.Gt:
                    op = GuardBinaryOp.GreaterThan;
                    return true;
                case GuardTokenKind.Ge:
                    op = GuardBinaryOp.GreaterOrEqual;
                    return true;
                default:
                    op = default;
                    return false;
            }
        }
    }
}
