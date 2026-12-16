using System.Globalization;
using System.Text;

namespace Floorplan.Verification;

/// <summary>
/// Encodes <see cref="ContractExpr"/> AST nodes and C# truncating integer arithmetic helpers into SMT-LIB2.
/// </summary>
public static class SmtEncoder
{
    /// <summary>
    /// Standard SMT-LIB2 helper definitions matching C# truncating signed integer division and remainder.
    /// </summary>
    public const string CSharpArithmeticPrelude = """
        (define-fun fp_div ((a Int) (b Int)) Int
          (ite (>= a 0)
               (ite (>= b 0) (div a b) (- (div a (- b))))
               (ite (>= b 0) (- (div (- a) b)) (div (- a) (- b)))))
        (define-fun fp_rem ((a Int) (b Int)) Int
          (- a (* b (fp_div a b))))
        """;

    /// <summary>
    /// Maps a Floorplan spec or C# type name to its SMT-LIB2 sort (<c>Int</c>, <c>Bool</c>, or <c>String</c>).
    /// </summary>
    /// <param name="typeName">Logical or C# type name.</param>
    /// <returns>The SMT-LIB2 sort string.</returns>
    /// <exception cref="NotSupportedException">Thrown when the type is not yet supported by the SMT encoder.</exception>
    public static string MapSort(string typeName)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        string sort = SmtSortRules.MapTypeNameToSort(typeName.Trim());
        if (sort.Length == 0)
        {
            throw new NotSupportedException($"Type '{typeName}' is not yet supported by the Floorplan SMT encoder.");
        }

        return sort;
    }

    /// <summary>
    /// Encodes a <see cref="ContractExpr"/> as an SMT-LIB2 s-expression.
    /// </summary>
    /// <param name="expr">Contract expression AST.</param>
    /// <param name="enumResolver">Optional resolver mapping <c>EnumType.Member</c> names to integer values.</param>
    /// <param name="realIdentifiers">Optional set of identifier names whose SMT sort is <c>Real</c> (<c>decimal</c>).</param>
    /// <param name="bitVecWidth">Optional bit-vector width (<c>32</c> or <c>64</c>) for two's-complement wrapping mode, or <c>0</c> for mathematical <c>Int</c>.</param>
    /// <param name="bitVecIdentifiers">Optional set of identifier names whose SMT sort is <c>(_ BitVec bitVecWidth)</c>.</param>
    /// <param name="nullableUnderlyingTypes">Optional map of <c>Nullable&lt;T&gt;</c> identifier names to their canonical underlying type key (for strict equality sort checking).</param>
    /// <returns>Valid SMT-LIB2 expression text.</returns>
    public static string Encode(
        ContractExpr expr,
        Func<string, long?>? enumResolver = null,
        IReadOnlySet<string>? realIdentifiers = null,
        int bitVecWidth = 0,
        IReadOnlySet<string>? bitVecIdentifiers = null,
        IReadOnlyDictionary<string, string>? nullableUnderlyingTypes = null)
    {
        ArgumentNullException.ThrowIfNull(expr);
        var ctx = new EncodeContext(enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes);
        return EncodeNode(expr, ctx, expectBitVec: false);
    }

    /// <summary>
    /// Formats a C# <see cref="decimal"/> as an exact SMT-LIB2 <c>Real</c> decimal literal.
    /// </summary>
    /// <param name="value">Decimal value.</param>
    /// <returns>Exact SMT-LIB2 <c>Real</c> literal (e.g. <c>19.99</c> or <c>(- 0.05)</c>).</returns>
    public static string FormatDecimal(decimal value)
    {
        bool negative = value < 0m;
        decimal abs = negative ? -value : value;
        string raw = abs.ToString(CultureInfo.InvariantCulture);
        if (!raw.Contains('.', StringComparison.Ordinal))
        {
            raw += ".0";
        }

        return negative ? $"(- {raw})" : raw;
    }

    /// <summary>
    /// Formats a signed 64-bit integer as a valid SMT-LIB2 integer term.
    /// </summary>
    /// <param name="value">Integer value.</param>
    /// <returns>SMT-LIB2 literal (using unary <c>(- n)</c> for negative values).</returns>
    public static string FormatInt(long value)
    {
        if (value < 0)
        {
            string magnitude = value == long.MinValue
                ? "9223372036854775808"
                : (-value).ToString(CultureInfo.InvariantCulture);
            return $"(- {magnitude})";
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats a C# string as a valid SMT-LIB2 string literal (escaping quotes as <c>""</c>,
    /// backslashes as <c>\u{5c}</c>, and non-printable/non-ASCII characters as <c>\u{...}</c>).
    /// </summary>
    /// <param name="value">String literal value.</param>
    /// <returns>SMT-LIB2 quoted string literal.</returns>
    public static string FormatString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char ch in value)
        {
            if (ch == '"')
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

    private readonly record struct EncodeContext(
        Func<string, long?>? EnumResolver,
        IReadOnlySet<string>? RealIdentifiers,
        int BitVecWidth,
        IReadOnlySet<string>? BitVecIdentifiers,
        IReadOnlyDictionary<string, string>? NullableUnderlyingTypes);

    private static string EncodeNode(ContractExpr expr, EncodeContext ctx, bool expectBitVec)
    {
        if (expectBitVec && ctx.BitVecWidth > 0)
        {
            return EncodeBitVecNode(expr, ctx);
        }

        return expr switch
        {
            IntLiteralExpr intLit => FormatInt(intLit.Value),
            HexLiteralExpr hexLit => hexLit.Value.ToString(CultureInfo.InvariantCulture),
            DecimalLiteralExpr decLit => FormatDecimal(decLit.Value),
            BoolLiteralExpr boolLit => boolLit.Value ? "true" : "false",
            StringLiteralExpr strLit => FormatString(strLit.Value),
            IdentifierExpr id => EncodeIdentifier(id.Name, ctx, expectBitVec: false),
            CallContractExpr call => EncodeCall(call, ctx),
            UnaryContractExpr unary => EncodeUnary(unary, ctx, expectBitVec: false),
            BinaryContractExpr binary => EncodeBinary(binary, ctx, expectBitVec: false),
            _ => throw new NotSupportedException($"Unsupported contract expression node '{expr.GetType().Name}'."),
        };
    }

    private static string EncodeBitVecNode(ContractExpr expr, EncodeContext ctx)
    {
        return expr switch
        {
            IntLiteralExpr intLit => BitVecSmt.FormatLiteral(intLit.Value, ctx.BitVecWidth),
            HexLiteralExpr hexLit => BitVecSmt.FormatHexLiteral(hexLit.Value, ctx.BitVecWidth),
            IdentifierExpr id => EncodeIdentifier(id.Name, ctx, expectBitVec: true),
            UnaryContractExpr unary when unary.Operator is ContractUnaryOp.Negate or ContractUnaryOp.BitNot =>
                EncodeUnary(unary, ctx, expectBitVec: true),
            BinaryContractExpr binary when IsBitVecArithmeticOrBitwiseOp(binary.Operator) =>
                EncodeBinary(binary, ctx, expectBitVec: true),
            _ => throw new NotSupportedException(
                $"Cannot mix non-bit-vector expression '{expr.GetType().Name}' into a {ctx.BitVecWidth}-bit bit-vector expression."),
        };
    }

    private static string EncodeIdentifier(string name, EncodeContext ctx, bool expectBitVec)
    {
        if (ctx.EnumResolver is not null && ctx.EnumResolver(name) is long enumValue)
        {
            return expectBitVec && ctx.BitVecWidth > 0
                ? BitVecSmt.FormatLiteral(enumValue, ctx.BitVecWidth)
                : FormatInt(enumValue);
        }

        if (ctx.NullableUnderlyingTypes is not null && ctx.NullableUnderlyingTypes.ContainsKey(name))
        {
            throw new NotSupportedException(
                $"Nullable identifier '{name}' cannot be used directly as a scalar; use '{name}.HasValue', '{name}.Value', '{name} == null', or '{name} != null'.");
        }

        if (expectBitVec && ctx.BitVecIdentifiers is not null && !ctx.BitVecIdentifiers.Contains(name))
        {
            throw new NotSupportedException(
                $"Identifier '{name}' is not a {ctx.BitVecWidth}-bit bit-vector and cannot be mixed into a bit-vector expression.");
        }

        return name;
    }

    private static string EncodeCall(CallContractExpr call, EncodeContext ctx)
    {
        return (call.Name, call.Arguments.Count) switch
        {
            ("len", 1) => $"(str.len {EncodeNode(call.Arguments[0], ctx, expectBitVec: false)})",
            ("starts_with", 2) => $"(str.prefixof {EncodeNode(call.Arguments[1], ctx, expectBitVec: false)} {EncodeNode(call.Arguments[0], ctx, expectBitVec: false)})",
            ("ends_with", 2) => $"(str.suffixof {EncodeNode(call.Arguments[1], ctx, expectBitVec: false)} {EncodeNode(call.Arguments[0], ctx, expectBitVec: false)})",
            ("contains", 2) => $"(str.contains {EncodeNode(call.Arguments[0], ctx, expectBitVec: false)} {EncodeNode(call.Arguments[1], ctx, expectBitVec: false)})",
            _ => throw new NotSupportedException($"Unsupported contract function '{call.Name}/{call.Arguments.Count}'."),
        };
    }

    private static string EncodeUnary(UnaryContractExpr unary, EncodeContext ctx, bool expectBitVec)
    {
        if (unary.Operator == ContractUnaryOp.Not)
        {
            return $"(not {EncodeNode(unary.Operand, ctx, expectBitVec: false)})";
        }

        bool useBitVec = ctx.BitVecWidth > 0
            && (unary.Operator == ContractUnaryOp.BitNot || expectBitVec || IsBitVecExpr(unary.Operand, ctx));

        if (useBitVec)
        {
            if (unary.Operator == ContractUnaryOp.Negate && unary.Operand is IntLiteralExpr intLit)
            {
                if (ctx.BitVecWidth == 32 && intLit.Value == 2147483648L)
                {
                    return BitVecSmt.SignedMinValue(32);
                }

                if (intLit.Value == long.MinValue)
                {
                    return ctx.BitVecWidth == 64
                        ? BitVecSmt.SignedMinValue(64)
                        : throw new NotSupportedException("Integer literal '-(-9223372036854775808)' exceeds signed 32-bit range.");
                }

                return BitVecSmt.FormatLiteral(checked(-intLit.Value), ctx.BitVecWidth);
            }

            string bvInner = EncodeNode(unary.Operand, ctx, expectBitVec: true);
            return BitVecSmt.EncodeUnary(unary.Operator, bvInner);
        }

        if (unary.Operator == ContractUnaryOp.BitNot)
        {
            throw new NotSupportedException("Bitwise complement '~' requires bit-vector mode ('Overflow: bv32' or 'Overflow: bv64').");
        }

        string inner = EncodeNode(unary.Operand, ctx, expectBitVec: false);
        string opName = SmtSortRules.UnaryOperatorSymbol(unary.Operator);
        return $"({opName} {inner})";
    }

    private static string EncodeBinary(BinaryContractExpr binary, EncodeContext ctx, bool expectBitVec)
    {
        if (TryEncodeNullableEquality(binary, ctx) is string nullableEq)
        {
            return nullableEq;
        }

        if (binary.Operator is ContractBinaryOp.And or ContractBinaryOp.Or or ContractBinaryOp.Implies)
        {
            string lBool = EncodeNode(binary.Left, ctx, expectBitVec: false);
            string rBool = EncodeNode(binary.Right, ctx, expectBitVec: false);
            return $"({SmtSortRules.BinaryOperatorSymbol(binary.Operator)} {lBool} {rBool})";
        }

        bool isBitwiseOp = IsBitwiseBinaryOp(binary.Operator);
        bool useBitVec = ctx.BitVecWidth > 0
            && (isBitwiseOp || expectBitVec || IsBitVecExpr(binary.Left, ctx) || IsBitVecExpr(binary.Right, ctx));

        if (useBitVec)
        {
            string bvLeft = EncodeNode(binary.Left, ctx, expectBitVec: true);
            string bvRight = EncodeNode(binary.Right, ctx, expectBitVec: true);
            return BitVecSmt.EncodeBinary(binary.Operator, bvLeft, bvRight, ctx.BitVecWidth);
        }

        if (isBitwiseOp)
        {
            throw new NotSupportedException($"Bitwise operator '{binary.Operator}' requires bit-vector mode ('Overflow: bv32' or 'Overflow: bv64').");
        }

        bool leftIsReal = IsRealExpr(binary.Left, ctx.RealIdentifiers);
        bool rightIsReal = IsRealExpr(binary.Right, ctx.RealIdentifiers);
        bool useReal = leftIsReal || rightIsReal;

        string left = EncodeNode(binary.Left, ctx, expectBitVec: false);
        string right = EncodeNode(binary.Right, ctx, expectBitVec: false);

        if (useReal && !leftIsReal)
        {
            left = $"(to_real {left})";
        }

        if (useReal && !rightIsReal)
        {
            right = $"(to_real {right})";
        }

        if (binary.Operator == ContractBinaryOp.NotEqual)
        {
            return $"(not (= {left} {right}))";
        }

        if (binary.Operator == ContractBinaryOp.Divide && useReal)
        {
            return $"(/ {left} {right})";
        }

        string opName = SmtSortRules.BinaryOperatorSymbol(binary.Operator);
        return $"({opName} {left} {right})";
    }

    private static bool TryGetNullable(ContractExpr expr, EncodeContext ctx, out string name, out string underlyingType)
    {
        if (expr is IdentifierExpr id
            && ctx.NullableUnderlyingTypes is not null
            && ctx.NullableUnderlyingTypes.TryGetValue(id.Name, out string? found))
        {
            name = id.Name;
            underlyingType = found;
            return true;
        }

        name = string.Empty;
        underlyingType = string.Empty;
        return false;
    }

    private static string? TryEncodeNullableEquality(BinaryContractExpr binary, EncodeContext ctx)
    {
        bool leftIsNull = binary.Left is NullLiteralExpr;
        bool rightIsNull = binary.Right is NullLiteralExpr;
        bool leftIsNullable = TryGetNullable(binary.Left, ctx, out string leftName, out string leftType);
        bool rightIsNullable = TryGetNullable(binary.Right, ctx, out string rightName, out string rightType);

        if (!leftIsNull && !rightIsNull && !leftIsNullable && !rightIsNullable)
        {
            return null;
        }

        if (binary.Operator is not (ContractBinaryOp.Equal or ContractBinaryOp.NotEqual))
        {
            throw new NotSupportedException(
                $"Operator '{binary.Operator}' is not supported directly on 'null' or Nullable<T>; use '.HasValue' and '.Value'.");
        }

        bool isEq = binary.Operator == ContractBinaryOp.Equal;
        if (leftIsNull && rightIsNull)
        {
            return isEq ? "true" : "false";
        }

        if (leftIsNullable && rightIsNull)
        {
            return isEq ? $"(not {leftName}.HasValue)" : $"{leftName}.HasValue";
        }

        if (rightIsNullable && leftIsNull)
        {
            return isEq ? $"(not {rightName}.HasValue)" : $"{rightName}.HasValue";
        }

        if (leftIsNullable && rightIsNullable && string.Equals(leftType, rightType, StringComparison.Ordinal))
        {
            string eq = $"(or (and (not {leftName}.HasValue) (not {rightName}.HasValue)) (and {leftName}.HasValue {rightName}.HasValue (= {leftName}.Value {rightName}.Value)))";
            return isEq ? eq : $"(not {eq})";
        }

        throw new NotSupportedException(
            "Nullable<T> equality only supports comparing against 'null' or another Nullable<T> of the same underlying type; use '.HasValue' and '.Value' for scalar comparisons.");
    }

    private static bool IsBitVecArithmeticOrBitwiseOp(ContractBinaryOp op)
    {
        return IsBitwiseBinaryOp(op)
            || op is ContractBinaryOp.Add
                or ContractBinaryOp.Subtract
                or ContractBinaryOp.Multiply
                or ContractBinaryOp.Divide
                or ContractBinaryOp.Modulo;
    }

    private static bool IsBitwiseBinaryOp(ContractBinaryOp op)
    {
        return op is ContractBinaryOp.BitAnd
            or ContractBinaryOp.BitOr
            or ContractBinaryOp.BitXor
            or ContractBinaryOp.ShiftLeft
            or ContractBinaryOp.ShiftRight
            or ContractBinaryOp.UnsignedShiftRight;
    }

    private static bool IsBitVecExpr(ContractExpr expr, EncodeContext ctx)
    {
        if (ctx.BitVecWidth == 0)
        {
            return false;
        }

        return expr switch
        {
            IdentifierExpr id => ctx.BitVecIdentifiers is not null && ctx.BitVecIdentifiers.Contains(id.Name),
            UnaryContractExpr { Operator: ContractUnaryOp.BitNot } => true,
            UnaryContractExpr { Operator: ContractUnaryOp.Negate } u => IsBitVecExpr(u.Operand, ctx),
            BinaryContractExpr b when IsBitwiseBinaryOp(b.Operator) => true,
            BinaryContractExpr
            {
                Operator: ContractBinaryOp.Add or ContractBinaryOp.Subtract or ContractBinaryOp.Multiply
                    or ContractBinaryOp.Divide or ContractBinaryOp.Modulo,
            } b => IsBitVecExpr(b.Left, ctx) || IsBitVecExpr(b.Right, ctx),
            _ => false,
        };
    }

    private static bool IsRealExpr(ContractExpr expr, IReadOnlySet<string>? realIdentifiers)
    {
        return expr switch
        {
            DecimalLiteralExpr => true,
            IdentifierExpr id => realIdentifiers is not null && realIdentifiers.Contains(id.Name),
            UnaryContractExpr { Operator: ContractUnaryOp.Negate } u => IsRealExpr(u.Operand, realIdentifiers),
            BinaryContractExpr
            {
                Operator: ContractBinaryOp.Add or ContractBinaryOp.Subtract or ContractBinaryOp.Multiply or ContractBinaryOp.Divide,
            } b => IsRealExpr(b.Left, realIdentifiers) || IsRealExpr(b.Right, realIdentifiers),
            _ => false,
        };
    }
}
