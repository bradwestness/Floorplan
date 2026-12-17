namespace Floorplan.Verification;

/// <summary>
/// Unary operator in a <c>*.cs.v.md</c> contract expression.
/// </summary>
public enum ContractUnaryOp
{
    /// <summary>Arithmetic negation (<c>-</c>).</summary>
    Negate,

    /// <summary>Logical negation (<c>not</c>).</summary>
    Not,

    /// <summary>Bitwise complement (<c>~</c>).</summary>
    BitNot,
}

/// <summary>
/// Binary operator in a <c>*.cs.v.md</c> contract expression.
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

    /// <summary>Logical conjunction (<c>and</c>).</summary>
    And,

    /// <summary>Logical disjunction (<c>or</c>).</summary>
    Or,

    /// <summary>Logical implication (<c>implies</c>).</summary>
    Implies,

    /// <summary>Bitwise AND (<c>&amp;</c>).</summary>
    BitAnd,

    /// <summary>Bitwise OR (<c>|</c>).</summary>
    BitOr,

    /// <summary>Bitwise XOR (<c>^</c>).</summary>
    BitXor,

    /// <summary>Left shift (<c>&lt;&lt;</c>).</summary>
    ShiftLeft,

    /// <summary>Signed arithmetic right shift (<c>&gt;&gt;</c>).</summary>
    ShiftRight,

    /// <summary>Unsigned logical right shift (<c>&gt;&gt;&gt;</c>).</summary>
    UnsignedShiftRight,
}

/// <summary>
/// Base AST node for parsed <c>*.cs.v.md</c> contract expressions.
/// </summary>
public abstract record ContractExpr;

/// <summary>Integer literal contract expression.</summary>
/// <param name="Value">Signed 64-bit integer value.</param>
public sealed record IntLiteralExpr(long Value) : ContractExpr;

/// <summary>Unsigned hexadecimal bit-pattern literal contract expression (e.g. <c>0xFF</c>, <c>0x80000000</c>).</summary>
/// <param name="Value">Unsigned 64-bit bit-pattern value.</param>
public sealed record HexLiteralExpr(ulong Value) : ContractExpr;

/// <summary>Exact base-10 decimal literal contract expression.</summary>
/// <param name="Value">Decimal value.</param>
public sealed record DecimalLiteralExpr(decimal Value) : ContractExpr;

/// <summary>Boolean literal contract expression.</summary>
/// <param name="Value">Boolean value.</param>
public sealed record BoolLiteralExpr(bool Value) : ContractExpr;

/// <summary>Null literal contract expression (<c>null</c>) used with <c>Nullable&lt;T&gt;</c> equality checks.</summary>
public sealed record NullLiteralExpr : ContractExpr;

/// <summary>String literal contract expression.</summary>
/// <param name="Value">Unescaped string value.</param>
public sealed record StringLiteralExpr(string Value) : ContractExpr;

/// <summary>Single-quoted 1-character literal contract expression (e.g. <c>'a'</c>), coerced to <c>string</c> in string contexts.</summary>
/// <param name="Value">Unescaped UTF-16 character value.</param>
public sealed record CharLiteralExpr(char Value) : ContractExpr;

/// <summary>Identifier or qualified enum member reference (e.g. <c>result</c> or <c>Z3Status.Proved</c>).</summary>
/// <param name="Name">Identifier or dotted name.</param>
public sealed record IdentifierExpr(string Name) : ContractExpr;

/// <summary>Built-in contract function invocation (e.g. <c>len(s)</c>, <c>starts_with(s, "fp_")</c>).</summary>
/// <param name="Name">Function name.</param>
/// <param name="Arguments">Ordered argument expressions.</param>
public sealed record CallContractExpr(string Name, IReadOnlyList<ContractExpr> Arguments) : ContractExpr;

/// <summary>Unary operator contract expression.</summary>
/// <param name="Operator">Unary operator.</param>
/// <param name="Operand">Inner expression.</param>
public sealed record UnaryContractExpr(ContractUnaryOp Operator, ContractExpr Operand) : ContractExpr;

/// <summary>Binary operator contract expression.</summary>
/// <param name="Operator">Binary operator.</param>
/// <param name="Left">Left operand.</param>
/// <param name="Right">Right operand.</param>
public sealed record BinaryContractExpr(ContractBinaryOp Operator, ContractExpr Left, ContractExpr Right) : ContractExpr;
