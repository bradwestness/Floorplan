using System.Globalization;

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
    /// <param name="bitVecWidths">Optional per-identifier bit-vector width map (<c>32</c> or <c>64</c>) for unified <c>Overflow: bv</c> mode.</param>
    /// <param name="stringLengthOperands">Optional collector receiving encoded SMT-LIB2 string operands passed to non-emptiness <c>len(s)</c> calls.</param>
    /// <param name="stringIdentifiers">Optional set of identifier names whose SMT sort is <c>String</c> (used to coerce single-quoted 1-character literals in equality checks).</param>
    /// <returns>Valid SMT-LIB2 expression text.</returns>
    public static string Encode(
        ContractExpr expr,
        Func<string, long?>? enumResolver = null,
        IReadOnlySet<string>? realIdentifiers = null,
        int bitVecWidth = 0,
        IReadOnlySet<string>? bitVecIdentifiers = null,
        IReadOnlyDictionary<string, string>? nullableUnderlyingTypes = null,
        IReadOnlyDictionary<string, int>? bitVecWidths = null,
        ICollection<string>? stringLengthOperands = null,
        IReadOnlySet<string>? stringIdentifiers = null)
    {
        ArgumentNullException.ThrowIfNull(expr);
        var ctx = new EncodeContext(
            enumResolver,
            realIdentifiers,
            bitVecWidth,
            bitVecIdentifiers,
            nullableUnderlyingTypes,
            bitVecWidths,
            stringLengthOperands,
            stringIdentifiers);
        return EncodeNode(expr, ctx, expectBitVecWidth: 0);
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
    public static string FormatString(string value) => SmtStringHelper.FormatString(value);

    private readonly record struct EncodeContext(
        Func<string, long?>? EnumResolver,
        IReadOnlySet<string>? RealIdentifiers,
        int BitVecWidth,
        IReadOnlySet<string>? BitVecIdentifiers,
        IReadOnlyDictionary<string, string>? NullableUnderlyingTypes,
        IReadOnlyDictionary<string, int>? BitVecWidths,
        ICollection<string>? StringLengthOperands,
        IReadOnlySet<string>? StringIdentifiers,
        HashSet<string>? BoundIntIdentifiers = null)
    {
        public bool HasBitVecMode => BitVecWidth > 0 || BitVecWidths is { Count: > 0 };

        public int DefaultBitVecWidth => BitVecWidth > 0 ? BitVecWidth : 32;

        public bool IsBoundInt(string name) => BoundIntIdentifiers is not null && BoundIntIdentifiers.Contains(name);

        public EncodeContext WithBoundInt(string name)
        {
            var next = BoundIntIdentifiers is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(BoundIntIdentifiers, StringComparer.Ordinal);
            next.Add(name);
            return this with { BoundIntIdentifiers = next };
        }

        public int GetIdentifierBitVecWidth(string name)
        {
            if (IsBoundInt(name))
            {
                return 0;
            }
            if (BitVecWidths is not null && BitVecWidths.TryGetValue(name, out int mapped))
            {
                return mapped;
            }

            if (BitVecWidth > 0 && BitVecIdentifiers is not null && BitVecIdentifiers.Contains(name))
            {
                return BitVecWidth;
            }

            return 0;
        }
    }

    private static string EncodeNode(ContractExpr expr, EncodeContext ctx, int expectBitVecWidth)
    {
        if (expectBitVecWidth > 0)
        {
            return EncodeBitVecNode(expr, ctx, expectBitVecWidth);
        }

        return expr switch
        {
            IntLiteralExpr intLit => FormatInt(intLit.Value),
            HexLiteralExpr hexLit => hexLit.Value.ToString(CultureInfo.InvariantCulture),
            DecimalLiteralExpr decLit => FormatDecimal(decLit.Value),
            BoolLiteralExpr boolLit => boolLit.Value ? "true" : "false",
            StringLiteralExpr strLit => FormatString(strLit.Value),
            CharLiteralExpr charLit => FormatInt(charLit.Value),
            IdentifierExpr id => EncodeIdentifier(id.Name, ctx, expectBitVecWidth: 0),
            CallContractExpr call => EncodeCall(call, ctx, skipLengthObligation: false),
            UnaryContractExpr unary => EncodeUnary(unary, ctx, expectBitVecWidth: 0),
            BinaryContractExpr binary => EncodeBinary(binary, ctx, expectBitVecWidth: 0),
            _ => throw new NotSupportedException($"Unsupported contract expression node '{expr.GetType().Name}'."),
        };
    }

    private static string EncodeBitVecNode(ContractExpr expr, EncodeContext ctx, int targetWidth)
    {
        return expr switch
        {
            IntLiteralExpr intLit => BitVecSmt.FormatLiteral(intLit.Value, targetWidth),
            HexLiteralExpr hexLit => BitVecSmt.FormatHexLiteral(hexLit.Value, targetWidth),
            CharLiteralExpr charLit => BitVecSmt.FormatLiteral(charLit.Value, targetWidth),
            IdentifierExpr id => EncodeIdentifier(id.Name, ctx, expectBitVecWidth: targetWidth),
            UnaryContractExpr unary when unary.Operator is ContractUnaryOp.Negate or ContractUnaryOp.BitNot =>
                EncodeUnary(unary, ctx, expectBitVecWidth: targetWidth),
            BinaryContractExpr binary when BitVecSmt.IsBitVecArithmeticOrBitwiseOp(binary.Operator) =>
                EncodeBinary(binary, ctx, expectBitVecWidth: targetWidth),
            _ => throw new NotSupportedException(
                $"Cannot mix non-bit-vector expression '{expr.GetType().Name}' into a {targetWidth}-bit bit-vector expression."),
        };
    }

    private static string EncodeIdentifier(string name, EncodeContext ctx, int expectBitVecWidth)
    {
        if (ctx.IsBoundInt(name))
        {
            if (expectBitVecWidth > 0)
            {
                throw new NotSupportedException(
                    $"Bound quantifier variable '{name}' has mathematical Int sort and cannot be mixed into a {expectBitVecWidth}-bit bit-vector expression.");
            }

            return name;
        }

        if (ctx.EnumResolver is not null && ctx.EnumResolver(name) is long enumValue)
        {
            return expectBitVecWidth > 0
                ? BitVecSmt.FormatLiteral(enumValue, expectBitVecWidth)
                : FormatInt(enumValue);
        }

        if (ctx.NullableUnderlyingTypes is not null && ctx.NullableUnderlyingTypes.ContainsKey(name))
        {
            throw new NotSupportedException(
                $"Nullable identifier '{name}' cannot be used directly as a scalar; use '{name}.HasValue', '{name}.Value', '{name} == null', or '{name} != null'.");
        }

        if (expectBitVecWidth > 0)
        {
            return BitVecSmt.AdjustIdentifierWidth(
                name,
                ctx.GetIdentifierBitVecWidth(name),
                expectBitVecWidth,
                ctx.BitVecIdentifiers is not null || ctx.BitVecWidths is not null);
        }

        return name;
    }

    private static string EncodeCall(CallContractExpr call, EncodeContext ctx, bool skipLengthObligation)
    {
        if (SmtQuantifierHelper.IsQuantifierOrCollectionPrimitive(call.Name))
        {
            return SmtQuantifierHelper.EncodeCall(
                call,
                e => EncodeIntArg(e, ctx),
                (e, binder) => EncodeNode(e, ctx.WithBoundInt(binder), expectBitVecWidth: 0),
                e => EncodeStringArg(e, ctx),
                ctx.StringLengthOperands,
                IsBmpStringOrCharLiteral);
        }

        if (string.Equals(call.Name, "len", StringComparison.Ordinal) && call.Arguments.Count == 1)
        {
            string argSmt = EncodeStringArg(call.Arguments[0], ctx);
            if (!skipLengthObligation && ctx.StringLengthOperands is not null && !IsBmpStringOrCharLiteral(call.Arguments[0]))
            {
                ctx.StringLengthOperands.Add(argSmt);
            }

            return $"(str.len {argSmt})";
        }

        return (call.Name, call.Arguments.Count) switch
        {
            ("is_empty", 1) => SmtStringHelper.BuildIsEmpty(EncodeStringArg(call.Arguments[0], ctx)),
            ("starts_with", 2) => $"(str.prefixof {EncodeStringArg(call.Arguments[1], ctx)} {EncodeStringArg(call.Arguments[0], ctx)})",
            ("ends_with", 2) => $"(str.suffixof {EncodeStringArg(call.Arguments[1], ctx)} {EncodeStringArg(call.Arguments[0], ctx)})",
            ("contains", 2) => $"(str.contains {EncodeStringArg(call.Arguments[0], ctx)} {EncodeStringArg(call.Arguments[1], ctx)})",
            ("is_ascii", 1) => SmtStringHelper.BuildIsAscii(EncodeStringArg(call.Arguments[0], ctx)),
            ("is_ascii_printable", 1) => SmtStringHelper.BuildIsAsciiPrintable(EncodeStringArg(call.Arguments[0], ctx)),
            ("is_ascii_alphanumeric", 1) => SmtStringHelper.BuildIsAsciiAlphanumeric(EncodeStringArg(call.Arguments[0], ctx)),
            ("has_control_chars", 1) => SmtStringHelper.BuildHasControlChars(EncodeStringArg(call.Arguments[0], ctx)),
            _ => throw new NotSupportedException($"Unsupported contract function '{call.Name}/{call.Arguments.Count}'."),
        };
    }

    private static string EncodeUnary(UnaryContractExpr unary, EncodeContext ctx, int expectBitVecWidth)
    {
        if (unary.Operator == ContractUnaryOp.Not)
        {
            return $"(not {EncodeNode(unary.Operand, ctx, expectBitVecWidth: 0)})";
        }

        int inferredWidth = InferBitVecWidth(unary.Operand, ctx);
        int width = expectBitVecWidth > 0 ? expectBitVecWidth : inferredWidth;
        if (width == 0 && unary.Operator == ContractUnaryOp.BitNot && ctx.HasBitVecMode)
        {
            width = ctx.DefaultBitVecWidth;
        }

        if (width > 0)
        {
            if (inferredWidth == 32 && width == 64)
            {
                string narrow = EncodeNode(unary.Operand, ctx, expectBitVecWidth: 32);
                return $"((_ sign_extend 32) {BitVecSmt.EncodeUnary(unary.Operator, narrow)})";
            }

            if (unary.Operator == ContractUnaryOp.Negate && unary.Operand is IntLiteralExpr intLit)
            {
                return BitVecSmt.FormatNegatedLiteral(intLit.Value, width);
            }

            string bvInner = EncodeNode(unary.Operand, ctx, expectBitVecWidth: width);
            return BitVecSmt.EncodeUnary(unary.Operator, bvInner);
        }

        if (unary.Operator == ContractUnaryOp.BitNot)
        {
            throw new NotSupportedException("Bitwise complement '~' requires bit-vector mode ('Overflow: bv').");
        }

        string inner = EncodeNode(unary.Operand, ctx, expectBitVecWidth: 0);
        string opName = SmtSortRules.UnaryOperatorSymbol(unary.Operator);
        return $"({opName} {inner})";
    }

    private static string EncodeBinary(BinaryContractExpr binary, EncodeContext ctx, int expectBitVecWidth)
    {
        if (SmtNullableEncoder.TryEncodeEquality(binary, ctx.NullableUnderlyingTypes) is string nullableEq)
        {
            return nullableEq;
        }

        if (binary.Operator is ContractBinaryOp.And or ContractBinaryOp.Or or ContractBinaryOp.Implies)
        {
            string lBool = EncodeNode(binary.Left, ctx, expectBitVecWidth: 0);
            string rBool = EncodeNode(binary.Right, ctx, expectBitVecWidth: 0);
            return $"({SmtSortRules.BinaryOperatorSymbol(binary.Operator)} {lBool} {rBool})";
        }

        if (TryEncodeBitVecBinary(binary, ctx, expectBitVecWidth) is string bvEncoded)
        {
            return bvEncoded;
        }

        if (BitVecSmt.IsBitwiseBinaryOp(binary.Operator))
        {
            throw new NotSupportedException($"Bitwise operator '{binary.Operator}' requires bit-vector mode ('Overflow: bv').");
        }

        bool leftIsReal = IsRealExpr(binary.Left, ctx);
        bool rightIsReal = IsRealExpr(binary.Right, ctx);
        bool useReal = leftIsReal || rightIsReal;

        string left = EncodeBinaryOperand(binary.Left, binary.Right, binary.Operator, lengthOnLeft: true, ctx);
        string right = EncodeBinaryOperand(binary.Right, binary.Left, binary.Operator, lengthOnLeft: false, ctx);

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

        return $"({SmtSortRules.BinaryOperatorSymbol(binary.Operator)} {left} {right})";
    }

    private static string EncodeBinaryOperand(ContractExpr operand, ContractExpr other, ContractBinaryOp op, bool lengthOnLeft, EncodeContext ctx)
    {
        if (operand is CharLiteralExpr charLit
            && op is ContractBinaryOp.Equal or ContractBinaryOp.NotEqual
            && IsStringExpr(other, ctx.StringIdentifiers))
        {
            return FormatString(charLit.Value.ToString());
        }

        return operand is CallContractExpr { Name: "len", Arguments.Count: 1 } lenCall
            && other is IntLiteralExpr intLit
            && SmtStringHelper.IsLengthEmptinessInvariant(op, intLit.Value, lengthOnLeft)
            ? EncodeCall(lenCall, ctx, skipLengthObligation: true)
            : EncodeNode(operand, ctx, expectBitVecWidth: 0);
    }

    private static string? TryEncodeBitVecBinary(BinaryContractExpr binary, EncodeContext ctx, int expectBitVecWidth)
    {
        bool isShift = binary.Operator is ContractBinaryOp.ShiftLeft or ContractBinaryOp.ShiftRight or ContractBinaryOp.UnsignedShiftRight;
        int leftWidth = InferBitVecWidth(binary.Left, ctx);
        int rightWidth = InferBitVecWidth(binary.Right, ctx);
        int naturalWidth = (leftWidth > 0 || rightWidth > 0)
            ? (isShift && leftWidth > 0 ? leftWidth : Math.Max(leftWidth, rightWidth))
            : 0;
        int width = naturalWidth == 32 && expectBitVecWidth == 64 && BitVecSmt.IsBitVecArithmeticOrBitwiseOp(binary.Operator)
            ? 32
            : (expectBitVecWidth > 0 ? expectBitVecWidth : naturalWidth);

        if (width == 0 && BitVecSmt.IsBitwiseBinaryOp(binary.Operator) && ctx.HasBitVecMode)
        {
            width = ctx.DefaultBitVecWidth;
        }

        if (width == 0)
        {
            return null;
        }

        string bvLeft = EncodeNode(binary.Left, ctx, expectBitVecWidth: width);
        string bvRight = isShift && width == 64 && rightWidth == 32
            ? $"((_ zero_extend 32) {EncodeNode(binary.Right, ctx, expectBitVecWidth: 32)})"
            : EncodeNode(binary.Right, ctx, expectBitVecWidth: width);
        string encoded = BitVecSmt.EncodeBinary(binary.Operator, bvLeft, bvRight, width);
        return width == 32 && expectBitVecWidth == 64 && BitVecSmt.IsBitVecArithmeticOrBitwiseOp(binary.Operator)
            ? $"((_ sign_extend 32) {encoded})"
            : encoded;
    }

    private static int InferBitVecWidth(ContractExpr expr, EncodeContext ctx)
    {
        if (!ctx.HasBitVecMode)
        {
            return 0;
        }

        return expr switch
        {
            IdentifierExpr id => ctx.GetIdentifierBitVecWidth(id.Name),
            UnaryContractExpr { Operator: ContractUnaryOp.BitNot } u => WithDefaultWidth(InferBitVecWidth(u.Operand, ctx), ctx),
            UnaryContractExpr { Operator: ContractUnaryOp.Negate } u => InferBitVecWidth(u.Operand, ctx),
            BinaryContractExpr b when b.Operator is ContractBinaryOp.ShiftLeft or ContractBinaryOp.ShiftRight or ContractBinaryOp.UnsignedShiftRight =>
                WithDefaultWidth(InferBitVecWidth(b.Left, ctx) is int lw and > 0 ? lw : InferBitVecWidth(b.Right, ctx), ctx),
            BinaryContractExpr b when BitVecSmt.IsBitwiseBinaryOp(b.Operator) =>
                WithDefaultWidth(Math.Max(InferBitVecWidth(b.Left, ctx), InferBitVecWidth(b.Right, ctx)), ctx),
            BinaryContractExpr b when BitVecSmt.IsBitVecArithmeticOrBitwiseOp(b.Operator) =>
                Math.Max(InferBitVecWidth(b.Left, ctx), InferBitVecWidth(b.Right, ctx)),
            _ => 0,
        };
    }

    private static int WithDefaultWidth(int width, EncodeContext ctx) => width > 0 ? width : ctx.DefaultBitVecWidth;

    private static string EncodeIntArg(ContractExpr expr, EncodeContext ctx)
    {
        if (InferBitVecWidth(expr, ctx) > 0)
        {
            throw new NotSupportedException(
                "Quantifier bounds and sequence indices require mathematical Int sort and cannot use bit-vector operands in 'Overflow: bv' mode.");
        }

        return EncodeNode(expr, ctx, expectBitVecWidth: 0);
    }

    private static string EncodeStringArg(ContractExpr expr, EncodeContext ctx)
    {
        return expr is CharLiteralExpr charLit ? FormatString(charLit.Value.ToString()) : EncodeNode(expr, ctx, expectBitVecWidth: 0);
    }

    private static bool IsBmpStringOrCharLiteral(ContractExpr expr)
    {
        return (expr is StringLiteralExpr lit && SmtStringHelper.IsBmpOnly(lit.Value))
            || (expr is CharLiteralExpr charLit && !char.IsSurrogate(charLit.Value));
    }

    private static bool IsStringExpr(ContractExpr expr, IReadOnlySet<string>? stringIdentifiers)
    {
        return expr is StringLiteralExpr
            || (expr is IdentifierExpr id && stringIdentifiers is not null && stringIdentifiers.Contains(id.Name));
    }

    private static bool IsRealExpr(ContractExpr expr, EncodeContext ctx)
    {
        return expr switch
        {
            DecimalLiteralExpr => true,
            IdentifierExpr id => !ctx.IsBoundInt(id.Name) && ctx.RealIdentifiers is not null && ctx.RealIdentifiers.Contains(id.Name),
            UnaryContractExpr { Operator: ContractUnaryOp.Negate } u => IsRealExpr(u.Operand, ctx),
            BinaryContractExpr { Operator: ContractBinaryOp.Add or ContractBinaryOp.Subtract or ContractBinaryOp.Multiply or ContractBinaryOp.Divide } b =>
                IsRealExpr(b.Left, ctx) || IsRealExpr(b.Right, ctx),
            _ => false,
        };
    }
}
