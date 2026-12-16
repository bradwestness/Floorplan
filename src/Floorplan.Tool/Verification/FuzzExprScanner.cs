using System.Globalization;
using System.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lexical character scanner and literal reader for <see cref="FuzzExprEvaluator"/>.
/// </summary>
internal sealed class FuzzExprScanner(string src)
{
    public string Source { get; } = src;

    public int Position { get; set; }

    public bool IsAtEnd => Position >= Source.Length;

    public char Peek(int offset = 0) => Position + offset < Source.Length ? Source[Position + offset] : '\0';

    public void SkipWs()
    {
        while (Position < Source.Length && char.IsWhiteSpace(Source[Position]))
        {
            Position++;
        }
    }

    public bool MatchKeyword(string keyword)
    {
        if (Position + keyword.Length > Source.Length
            || !string.Equals(Source.Substring(Position, keyword.Length), keyword, StringComparison.Ordinal))
        {
            return false;
        }

        int after = Position + keyword.Length;
        if (after < Source.Length && (char.IsLetterOrDigit(Source[after]) || Source[after] == '_'))
        {
            return false;
        }

        Position = after;
        return true;
    }

    public bool MatchOperator(string op)
    {
        if (Position + op.Length <= Source.Length
            && string.Equals(Source.Substring(Position, op.Length), op, StringComparison.Ordinal))
        {
            Position += op.Length;
            return true;
        }

        return false;
    }

    public bool MatchChar(char expected)
    {
        if (Position < Source.Length && Source[Position] == expected)
        {
            Position++;
            return true;
        }

        return false;
    }

    public void ExpectChar(char expected)
    {
        SkipWs();
        if (!MatchChar(expected))
        {
            throw new FormatException($"Expected '{expected}' at position {Position} in '{Source}'.");
        }
    }

    public string? TryReadOrderingOp()
    {
        if (MatchOperator("<="))
        {
            return "<=";
        }

        if (MatchOperator(">="))
        {
            return ">=";
        }

        if (MatchChar('<'))
        {
            return "<";
        }

        return MatchChar('>') ? ">" : null;
    }

    public string ReadIdentifier()
    {
        int start = Position;
        while (Position < Source.Length && (char.IsLetterOrDigit(Source[Position]) || Source[Position] == '_'))
        {
            Position++;
        }

        if (Position == start)
        {
            throw new FormatException($"Expected identifier at position {Position} in '{Source}'.");
        }

        return Source[start..Position];
    }

    public object ReadNumberLiteral()
    {
        int start = Position;
        bool isDecimal = false;
        while (Position < Source.Length && (char.IsDigit(Source[Position]) || Source[Position] == '.' || Source[Position] == '_'))
        {
            if (Source[Position] == '.')
            {
                if (Position + 1 >= Source.Length || !char.IsDigit(Source[Position + 1]))
                {
                    break;
                }

                isDecimal = true;
            }

            Position++;
        }

        string token = Source[start..Position].Replace("_", string.Empty, StringComparison.Ordinal);
        return isDecimal
            ? decimal.Parse(token, NumberStyles.Number, CultureInfo.InvariantCulture)
            : long.Parse(token, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    public string ReadStringLiteral(char quote)
    {
        Position++;
        var sb = new StringBuilder();
        while (Position < Source.Length && Source[Position] != quote)
        {
            if (Source[Position] == '\\' && Position + 1 < Source.Length)
            {
                Position++;
                sb.Append(Source[Position] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '0' => '\0',
                    '\\' => '\\',
                    '"' => '"',
                    '\'' => '\'',
                    char other => other,
                });
                Position++;
                continue;
            }

            sb.Append(Source[Position]);
            Position++;
        }

        if (Position >= Source.Length)
        {
            throw new FormatException("Unterminated string literal in fuzz expression.");
        }

        Position++;
        return sb.ToString();
    }

    public bool TryMatchInt64MinMagnitude()
    {
        if (Position + 19 <= Source.Length
            && string.Equals(Source.Substring(Position, 19), "9223372036854775808", StringComparison.Ordinal)
            && (Position + 19 == Source.Length || !char.IsDigit(Source[Position + 19])))
        {
            Position += 19;
            return true;
        }

        return false;
    }
}
