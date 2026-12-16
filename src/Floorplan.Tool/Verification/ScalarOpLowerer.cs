using System.Globalization;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers scalar C# literals, conversions, unary operators, and binary/bitwise operators to SMT-LIB2 terms
/// while supporting unbounded, checked, and fixed-width bit-vector (<c>bv32</c>/<c>bv64</c>) modes.
/// </summary>
internal static class ScalarOpLowerer
{
    public static LoweredValue? TryLowerScalarExpression(
        IOperation expr,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        return expr switch
        {
            IConversionOperation conv => LowerConversion(conv, op => lowerExprWithPath(op, pathCondition), context, pathCondition),
            ILiteralOperation lit => LoweredValue.FromScalar(LowerLiteralValue(lit.ConstantValue.Value, lit.Type, context.OverflowMode)),
            IFieldReferenceOperation fieldRef => LowerFieldReference(fieldRef, op => lowerExprWithPath(op, pathCondition), context.OverflowMode),
            IUnaryOperation unary => LowerUnary(unary, lowerExprWithPath, context, pathCondition),
            IBinaryOperation binary => LowerBinary(binary, lowerExprWithPath, context, pathCondition),
            _ => null,
        };
    }

    public static string LowerLiteralValue(
        object? value,
        ITypeSymbol? targetType = null,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        int bvWidth = BitVecSmt.GetBitWidth(overflowMode);
        if (bvWidth > 0 && targetType?.TypeKind != TypeKind.Enum)
        {
            if (StructSmtHelper.IsBitVecScalarType(targetType, overflowMode)
                || (targetType is null && ((bvWidth == 32 && value is int) || (bvWidth == 64 && value is long))))
            {
                return BitVecSmt.FormatLiteral(Convert.ToInt64(value, CultureInfo.InvariantCulture), bvWidth);
            }
        }

        return value switch
        {
            bool b => b ? "true" : "false",
            char c => SmtEncoder.FormatInt(c),
            string s => SmtEncoder.FormatString(s),
            decimal d => SmtEncoder.FormatDecimal(d),
            sbyte v => SmtEncoder.FormatInt(v),
            byte v => SmtEncoder.FormatInt(v),
            short v => SmtEncoder.FormatInt(v),
            ushort v => SmtEncoder.FormatInt(v),
            int v => SmtEncoder.FormatInt(v),
            uint v => SmtEncoder.FormatInt(v),
            long v => SmtEncoder.FormatInt(v),
            _ => throw new NotSupportedException($"Literal value '{value}' is not yet supported in SMT."),
        };
    }

    public static LoweredValue LowerConversion(
        IConversionOperation conv,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (NullableSmtHelper.TryLowerConversion(conv, lowerExpr, context, pathCondition) is LoweredValue nullableConv)
        {
            return nullableConv;
        }

        OverflowMode overflowMode = context.OverflowMode;
        if (OverflowObligations.IsDecimalType(conv.Operand.Type) && !OverflowObligations.IsDecimalType(conv.Type))
        {
            throw new NotSupportedException(
                $"Converting 'decimal' to '{conv.Type?.Name}' is not supported in SMT.");
        }

        int bvWidth = BitVecSmt.GetBitWidth(overflowMode);
        if (bvWidth > 0)
        {
            if (conv.ConstantValue.HasValue && StructSmtHelper.IsBitVecScalarType(conv.Type, overflowMode))
            {
                return LoweredValue.FromScalar(
                    BitVecSmt.FormatLiteral(Convert.ToInt64(conv.ConstantValue.Value, CultureInfo.InvariantCulture), bvWidth));
            }

            ValidateBitVecConversion(conv, overflowMode);
        }

        LoweredValue inner = lowerExpr(conv.Operand);
        if (OverflowObligations.IsDecimalType(conv.Type) && !OverflowObligations.IsDecimalType(conv.Operand.Type))
        {
            return LoweredValue.FromScalar($"(to_real {inner.RequireScalar()})");
        }

        return inner;
    }

    private static void ValidateBitVecConversion(IConversionOperation conv, OverflowMode overflowMode)
    {
        if (OverflowObligations.IsDecimalType(conv.Type) && StructSmtHelper.IsBitVecScalarType(conv.Operand.Type, overflowMode))
        {
            throw new NotSupportedException(
                $"Converting bit-vector integer '{conv.Operand.Type?.Name}' to 'decimal' is not supported in '{overflowMode}' mode.");
        }

        bool targetIsEnum = conv.Type?.TypeKind == TypeKind.Enum;
        bool operandIsEnum = conv.Operand.Type?.TypeKind == TypeKind.Enum;
        if (!targetIsEnum)
        {
            StructSmtHelper.ValidateBitVecIntegerType(conv.Type, overflowMode);
        }

        if (!operandIsEnum)
        {
            StructSmtHelper.ValidateBitVecIntegerType(conv.Operand.Type, overflowMode);
        }

        if (targetIsEnum != operandIsEnum)
        {
            throw new NotSupportedException(
                $"Converting between enum and bit-vector integer ('{conv.Operand.Type?.Name}' -> '{conv.Type?.Name}') is not supported in '{overflowMode}' mode.");
        }

        if (conv.IsChecked && !SymbolEqualityComparer.Default.Equals(conv.Type, conv.Operand.Type))
        {
            throw new NotSupportedException(
                $"Checked conversion '{conv.Operand.Type?.Name}' -> '{conv.Type?.Name}' is not supported in '{overflowMode}' mode.");
        }
    }

    public static LoweredValue LowerFieldReference(
        IFieldReferenceOperation fieldRef,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (fieldRef.ConstantValue.HasValue)
        {
            return LoweredValue.FromScalar(LowerLiteralValue(fieldRef.ConstantValue.Value, fieldRef.Type, overflowMode));
        }

        if (fieldRef.Instance is not null)
        {
            LoweredValue instance = lowerExpr(fieldRef.Instance);
            if (instance.Fields.TryGetValue(fieldRef.Field.Name, out string? fieldSmt))
            {
                return LoweredValue.FromScalar(fieldSmt);
            }
        }

        throw new NotSupportedException($"Field reference '{fieldRef.Field.Name}' is not supported in SMT.");
    }

    public static LoweredValue LowerUnary(
        IUnaryOperation unary,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        if (NullableOpLowerer.TryLowerUnary(unary, lowerExprWithPath, context, pathCondition) is LoweredValue nullableUnary)
        {
            return nullableUnary;
        }

        StructSmtHelper.ValidateBitVecIntegerType(unary.Type, context.OverflowMode);
        bool isBitVec = StructSmtHelper.IsBitVecScalarType(unary.Type, context.OverflowMode);

        string inner = lowerExprWithPath(unary.Operand, pathCondition).RequireScalar();
        OverflowObligations.RecordUnaryObligations(context, unary, inner, pathCondition);

        string result = unary.OperatorKind switch
        {
            UnaryOperatorKind.Minus => isBitVec ? $"(bvneg {inner})" : $"(- {inner})",
            UnaryOperatorKind.Plus => inner,
            UnaryOperatorKind.Not => $"(not {inner})",
            UnaryOperatorKind.BitwiseNegation when isBitVec => $"(bvnot {inner})",
            UnaryOperatorKind.BitwiseNegation => throw new NotSupportedException(
                "Bitwise complement '~' requires bit-vector mode ('Overflow: bv32' or 'Overflow: bv64')."),
            _ => throw new NotSupportedException($"Unary operator '{unary.OperatorKind}' is not supported in SMT."),
        };

        return LoweredValue.FromScalar(result);
    }

    public static LoweredValue LowerBinary(
        IBinaryOperation binary,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        if (NullableOpLowerer.TryLowerBinary(binary, lowerExprWithPath, context, pathCondition) is LoweredValue nullableBinary)
        {
            return nullableBinary;
        }

        bool isShift = binary.OperatorKind is BinaryOperatorKind.LeftShift
            or BinaryOperatorKind.RightShift
            or BinaryOperatorKind.UnsignedRightShift;

        StructSmtHelper.ValidateBitVecIntegerType(binary.LeftOperand.Type, context.OverflowMode);
        if (!isShift)
        {
            StructSmtHelper.ValidateBitVecIntegerType(binary.RightOperand.Type, context.OverflowMode);
            StructSmtHelper.ValidateBitVecIntegerType(binary.Type, context.OverflowMode);
        }

        bool isBitVec = StructSmtHelper.IsBitVecScalarType(binary.LeftOperand.Type, context.OverflowMode)
            || StructSmtHelper.IsBitVecScalarType(binary.Type, context.OverflowMode);

        string left = lowerExprWithPath(binary.LeftOperand, pathCondition).RequireScalar();
        string rightPath = binary.OperatorKind switch
        {
            BinaryOperatorKind.ConditionalAnd => ConjoinPath(pathCondition, left),
            BinaryOperatorKind.ConditionalOr => ConjoinPath(pathCondition, $"(not {left})"),
            _ => pathCondition,
        };
        string right = isShift
            ? LowerShiftCount(binary.RightOperand, lowerExprWithPath, context, rightPath)
            : lowerExprWithPath(binary.RightOperand, rightPath).RequireScalar();

        string result = isBitVec
            ? LowerBitVecBinary(binary.OperatorKind, left, right, BitVecSmt.GetBitWidth(context.OverflowMode))
            : LowerNonBitVecBinary(binary, left, right);

        OverflowObligations.RecordBinaryObligations(context, binary, left, right, result, pathCondition);
        return LoweredValue.FromScalar(result);
    }

    public static string ConjoinPath(string currentPath, string branchCondition)
    {
        return string.Equals(currentPath, "true", StringComparison.Ordinal)
            ? branchCondition
            : $"(and {currentPath} {branchCondition})";
    }

    private static string LowerShiftCount(
        IOperation rightOperand,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        int width = BitVecSmt.GetBitWidth(context.OverflowMode);
        if (width == 0)
        {
            throw new NotSupportedException("Bitwise shift operators require bit-vector mode ('Overflow: bv32' or 'Overflow: bv64').");
        }

        IOperation unwrapped = rightOperand;
        while (unwrapped is IParenthesizedOperation paren)
        {
            unwrapped = paren.Operand;
        }

        if (unwrapped.ConstantValue.HasValue)
        {
            return BitVecSmt.FormatLiteral(Convert.ToInt64(unwrapped.ConstantValue.Value, CultureInfo.InvariantCulture), width);
        }

        if (width == 64 && unwrapped is IConversionOperation conv && conv.Operand.Type?.SpecialType == SpecialType.System_Int64)
        {
            string inner64 = lowerExprWithPath(conv.Operand, pathCondition).RequireScalar();
            if (conv.IsChecked)
            {
                OverflowObligations.RecordCheckedShiftNarrowingObligation(context, inner64, conv.Syntax, pathCondition);
            }

            return inner64;
        }

        StructSmtHelper.ValidateBitVecIntegerType(unwrapped.Type, context.OverflowMode);
        return lowerExprWithPath(unwrapped, pathCondition).RequireScalar();
    }

    internal static string LowerBitVecBinary(BinaryOperatorKind op, string left, string right, int width)
    {
        string mask = BitVecSmt.ShiftMask(width);
        return op switch
        {
            BinaryOperatorKind.Add => $"(bvadd {left} {right})",
            BinaryOperatorKind.Subtract => $"(bvsub {left} {right})",
            BinaryOperatorKind.Multiply => $"(bvmul {left} {right})",
            BinaryOperatorKind.Divide => $"(bvsdiv {left} {right})",
            BinaryOperatorKind.Remainder => $"(bvsrem {left} {right})",
            BinaryOperatorKind.And => $"(bvand {left} {right})",
            BinaryOperatorKind.Or => $"(bvor {left} {right})",
            BinaryOperatorKind.ExclusiveOr => $"(bvxor {left} {right})",
            BinaryOperatorKind.LeftShift => $"(bvshl {left} (bvand {right} {mask}))",
            BinaryOperatorKind.RightShift => $"(bvashr {left} (bvand {right} {mask}))",
            BinaryOperatorKind.UnsignedRightShift => $"(bvlshr {left} (bvand {right} {mask}))",
            BinaryOperatorKind.Equals => $"(= {left} {right})",
            BinaryOperatorKind.NotEquals => $"(not (= {left} {right}))",
            BinaryOperatorKind.LessThan => $"(bvslt {left} {right})",
            BinaryOperatorKind.LessThanOrEqual => $"(bvsle {left} {right})",
            BinaryOperatorKind.GreaterThan => $"(bvsgt {left} {right})",
            BinaryOperatorKind.GreaterThanOrEqual => $"(bvsge {left} {right})",
            _ => throw new NotSupportedException($"Binary operator '{op}' is not supported on bit-vectors in SMT."),
        };
    }

    private static string LowerNonBitVecBinary(IBinaryOperation binary, string left, string right)
    {
        return LowerNonBitVecBinaryForType(binary.OperatorKind, binary.Type, binary.LeftOperand.Type, left, right);
    }

    internal static string LowerNonBitVecBinaryForType(
        BinaryOperatorKind operatorKind,
        ITypeSymbol? resultType,
        ITypeSymbol? leftType,
        string left,
        string right)
    {
        bool isDecimal = OverflowObligations.IsDecimalType(resultType)
            || OverflowObligations.IsDecimalType(leftType);
        bool isBool = resultType?.SpecialType == SpecialType.System_Boolean;

        return operatorKind switch
        {
            BinaryOperatorKind.Add => $"(+ {left} {right})",
            BinaryOperatorKind.Subtract => $"(- {left} {right})",
            BinaryOperatorKind.Multiply => $"(* {left} {right})",
            BinaryOperatorKind.Divide => isDecimal ? $"(/ {left} {right})" : $"(fp_div {left} {right})",
            BinaryOperatorKind.Remainder => isDecimal
                ? throw new NotSupportedException("Decimal remainder '%' is not supported in SMT.")
                : $"(fp_rem {left} {right})",
            BinaryOperatorKind.Equals => $"(= {left} {right})",
            BinaryOperatorKind.NotEquals => $"(not (= {left} {right}))",
            BinaryOperatorKind.LessThan => $"(< {left} {right})",
            BinaryOperatorKind.LessThanOrEqual => $"(<= {left} {right})",
            BinaryOperatorKind.GreaterThan => $"(> {left} {right})",
            BinaryOperatorKind.GreaterThanOrEqual => $"(>= {left} {right})",
            BinaryOperatorKind.ConditionalAnd => $"(and {left} {right})",
            BinaryOperatorKind.ConditionalOr => $"(or {left} {right})",
            BinaryOperatorKind.And when isBool => $"(and {left} {right})",
            BinaryOperatorKind.Or when isBool => $"(or {left} {right})",
            BinaryOperatorKind.ExclusiveOr when isBool => $"(xor {left} {right})",
            BinaryOperatorKind.And or BinaryOperatorKind.Or or BinaryOperatorKind.ExclusiveOr =>
                throw new NotSupportedException($"Bitwise operator '{operatorKind}' requires bit-vector mode ('Overflow: bv32' or 'Overflow: bv64')."),
            _ => throw new NotSupportedException($"Binary operator '{operatorKind}' is not supported in SMT."),
        };
    }
}
