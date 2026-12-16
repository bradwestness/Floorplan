using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Unary operator inside a parsed <c>- Given</c> precondition expression.
/// </summary>
internal enum GuardUnaryOp
{
    Negate,
    Not,
}

/// <summary>
/// Binary operator inside a parsed <c>- Given</c> precondition expression.
/// </summary>
internal enum GuardBinaryOp
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    Equal,
    NotEqual,
    LessThan,
    LessOrEqual,
    GreaterThan,
    GreaterOrEqual,
    And,
    Or,
    Implies,
}

/// <summary>
/// Base AST node for <c>- Given</c> precondition expressions lowered to C# guard code.
/// </summary>
internal abstract class GuardExpr;

internal sealed class GuardIntLiteralExpr : GuardExpr
{
    public GuardIntLiteralExpr(string rawDigits)
    {
        RawDigits = rawDigits;
    }

    /// <summary>Unsigned decimal digits (without leading sign or underscores).</summary>
    public string RawDigits { get; }
}

internal sealed class GuardDecimalLiteralExpr : GuardExpr
{
    public GuardDecimalLiteralExpr(string rawDigits)
    {
        RawDigits = rawDigits;
    }

    public string RawDigits { get; }
}

internal sealed class GuardBoolLiteralExpr : GuardExpr
{
    public GuardBoolLiteralExpr(bool value)
    {
        Value = value;
    }

    public bool Value { get; }
}

internal sealed class GuardNullLiteralExpr : GuardExpr;

internal sealed class GuardCharLiteralExpr : GuardExpr
{
    public GuardCharLiteralExpr(char value)
    {
        Value = value;
    }

    public char Value { get; }
}

internal sealed class GuardStringLiteralExpr : GuardExpr
{
    public GuardStringLiteralExpr(string value)
    {
        Value = value;
    }

    public string Value { get; }
}

internal sealed class GuardIdentifierExpr : GuardExpr
{
    public GuardIdentifierExpr(string name)
    {
        Name = name;
    }

    public string Name { get; }
}

internal sealed class GuardCallExpr : GuardExpr
{
    public GuardCallExpr(string name, ImmutableArray<GuardExpr> arguments)
    {
        Name = name;
        Arguments = arguments;
    }

    public string Name { get; }

    public ImmutableArray<GuardExpr> Arguments { get; }
}

internal sealed class GuardUnaryExpr : GuardExpr
{
    public GuardUnaryExpr(GuardUnaryOp op, GuardExpr operand)
    {
        Op = op;
        Operand = operand;
    }

    public GuardUnaryOp Op { get; }

    public GuardExpr Operand { get; }
}

internal sealed class GuardBinaryExpr : GuardExpr
{
    public GuardBinaryExpr(GuardBinaryOp op, GuardExpr left, GuardExpr right)
    {
        Op = op;
        Left = left;
        Right = right;
    }

    public GuardBinaryOp Op { get; }

    public GuardExpr Left { get; }

    public GuardExpr Right { get; }
}
