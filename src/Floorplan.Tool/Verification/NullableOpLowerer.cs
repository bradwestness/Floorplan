using System.Globalization;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers lifted C# unary/binary operators (including 3-valued <c>bool?</c> <c>&amp;</c>/<c>|</c>,
/// nullable equality, lifted relational comparisons, lifted 64-bit shifts, and <c>??</c> coalescing)
/// into SMT-LIB2 terms.
/// </summary>
internal static class NullableOpLowerer
{
    public static LoweredValue? TryLowerUnary(
        IUnaryOperation unary,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        bool anyNullable = NullableSmtHelper.IsAnyNullableType(unary.Operand.Type)
            || NullableSmtHelper.IsAnyNullableType(unary.Type);
        if (!anyNullable && !unary.IsLifted)
        {
            return null;
        }

        ITypeSymbol operandUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(unary.Operand.Type)
            ?? throw new NotSupportedException($"Lifted unary operand type '{unary.Operand.Type?.ToDisplayString()}' is not supported in SMT.");
        ITypeSymbol targetUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(unary.Type)
            ?? throw new NotSupportedException($"Lifted unary result type '{unary.Type?.ToDisplayString()}' is not supported in SMT.");

        if (BitVecSmt.IsBitVec(context.OverflowMode)
            && (operandUnderlying.TypeKind == TypeKind.Enum || targetUnderlying.TypeKind == TypeKind.Enum))
        {
            throw new NotSupportedException($"Lifted unary operator '{unary.OperatorKind}' on enum is not supported in '{context.OverflowMode}' mode.");
        }

        StructSmtHelper.ValidateBitVecIntegerType(targetUnderlying, context.OverflowMode);
        bool isBitVec = StructSmtHelper.IsBitVecScalarType(targetUnderlying, context.OverflowMode);

        (string hasValue, string val) = NullableSmtHelper.RequireNullableFields(
            lowerExprWithPath(unary.Operand, pathCondition),
            $"lifted unary '{unary.OperatorKind}'");

        string hasPath = ScalarOpLowerer.ConjoinPath(pathCondition, hasValue);
        OverflowObligations.RecordUnaryObligationsForType(
            context,
            unary.OperatorKind,
            targetUnderlying,
            unary.IsChecked,
            unary.Syntax,
            val,
            hasPath);

        string resVal = unary.OperatorKind switch
        {
            UnaryOperatorKind.Minus => isBitVec ? $"(bvneg {val})" : $"(- {val})",
            UnaryOperatorKind.Plus => val,
            UnaryOperatorKind.Not => $"(not {val})",
            UnaryOperatorKind.BitwiseNegation when isBitVec => $"(bvnot {val})",
            UnaryOperatorKind.BitwiseNegation => throw new NotSupportedException(
                "Bitwise complement '~' requires bit-vector mode ('Overflow: bv')."),
            _ => throw new NotSupportedException($"Lifted unary operator '{unary.OperatorKind}' is not supported in SMT."),
        };

        return NullableSmtHelper.CreateNullable(hasValue, resVal);
    }

    public static LoweredValue? TryLowerBinary(
        IBinaryOperation binary,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        bool anyNullable = NullableSmtHelper.IsAnyNullableType(binary.LeftOperand.Type)
            || NullableSmtHelper.IsAnyNullableType(binary.RightOperand.Type)
            || NullableSmtHelper.IsAnyNullableType(binary.Type);
        if (!anyNullable && !binary.IsLifted)
        {
            return null;
        }

        ITypeSymbol? leftUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(binary.LeftOperand.Type);
        ITypeSymbol? rightUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(binary.RightOperand.Type);
        bool leftNull = NullableSmtHelper.IsNullLiteral(binary.LeftOperand);
        bool rightNull = NullableSmtHelper.IsNullLiteral(binary.RightOperand);

        if ((leftUnderlying is null && !leftNull) || (rightUnderlying is null && !rightNull))
        {
            throw new NotSupportedException(
                $"Lifted binary operator '{binary.OperatorKind}' on '{binary.LeftOperand.Type?.ToDisplayString()}' and '{binary.RightOperand.Type?.ToDisplayString()}' is not supported in SMT.");
        }

        if (binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
        {
            return LowerNullableEquality(binary, leftNull, rightNull, lowerExprWithPath, pathCondition);
        }

        if (binary.OperatorKind is BinaryOperatorKind.LessThan
            or BinaryOperatorKind.LessThanOrEqual
            or BinaryOperatorKind.GreaterThan
            or BinaryOperatorKind.GreaterThanOrEqual)
        {
            if (leftNull || rightNull)
            {
                if (!leftNull)
                {
                    _ = lowerExprWithPath(binary.LeftOperand, pathCondition);
                }

                if (!rightNull)
                {
                    _ = lowerExprWithPath(binary.RightOperand, pathCondition);
                }

                return LoweredValue.FromScalar("false");
            }

            return LowerLiftedRelational(binary, leftUnderlying ?? rightUnderlying, lowerExprWithPath, context, pathCondition);
        }

        return LowerLiftedValueBinary(binary, leftUnderlying, rightUnderlying, lowerExprWithPath, context, pathCondition);
    }

    public static LoweredValue LowerCoalesce(
        ICoalesceOperation coalesce,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        string pathCondition,
        OverflowMode overflowMode)
    {
        if (coalesce.ValueConversion.IsUserDefined)
        {
            throw new NotSupportedException("User-defined conversion in null-coalescing '??' is not supported in SMT.");
        }

        ITypeSymbol leftUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(coalesce.Value.Type)
            ?? throw new NotSupportedException("Null-coalescing '??' is only supported on provable Nullable<T> in SMT.");

        ITypeSymbol? targetUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(coalesce.Type);
        ITypeSymbol? targetScalar = targetUnderlying ?? coalesce.Type;
        if (targetScalar is null)
        {
            throw new NotSupportedException("Null-coalescing '??' has an unknown target type.");
        }

        NullableSmtHelper.ValidateScalarConversion(leftUnderlying, targetScalar, overflowMode);

        LoweredValue left = lowerExprWithPath(coalesce.Value, pathCondition);
        (string hasValue, string val) = NullableSmtHelper.RequireNullableFields(left, "null-coalescing '??'");
        if (OverflowObligations.IsDecimalType(targetScalar) && !OverflowObligations.IsDecimalType(leftUnderlying))
        {
            val = $"(to_real {val})";
            left = NullableSmtHelper.CreateNullable(hasValue, val);
        }

        string whenNullPath = ScalarOpLowerer.ConjoinPath(pathCondition, $"(not {hasValue})");
        LoweredValue right = lowerExprWithPath(coalesce.WhenNull, whenNullPath);

        if (targetUnderlying is not null)
        {
            return StructSmtHelper.MergeConditional(hasValue, left, right);
        }

        return LoweredValue.FromScalar($"(ite {hasValue} {val} {right.RequireScalar()})");
    }

    internal static string FormatRelational(BinaryOperatorKind op, string left, string right, bool isBitVec)
    {
        return op switch
        {
            BinaryOperatorKind.LessThan => isBitVec ? $"(bvslt {left} {right})" : $"(< {left} {right})",
            BinaryOperatorKind.LessThanOrEqual => isBitVec ? $"(bvsle {left} {right})" : $"(<= {left} {right})",
            BinaryOperatorKind.GreaterThan => isBitVec ? $"(bvsgt {left} {right})" : $"(> {left} {right})",
            BinaryOperatorKind.GreaterThanOrEqual => isBitVec ? $"(bvsge {left} {right})" : $"(>= {left} {right})",
            _ => throw new NotSupportedException($"Relational operator '{op}' is not supported in SMT."),
        };
    }

    private static LoweredValue LowerNullableEquality(
        IBinaryOperation binary,
        bool leftNull,
        bool rightNull,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        string pathCondition)
    {
        bool isEq = binary.OperatorKind == BinaryOperatorKind.Equals;
        if (leftNull && rightNull)
        {
            return LoweredValue.FromScalar(isEq ? "true" : "false");
        }

        if (rightNull)
        {
            (string lHas, _) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.LeftOperand, pathCondition), "nullable equality");
            return LoweredValue.FromScalar(isEq ? $"(not {lHas})" : lHas);
        }

        if (leftNull)
        {
            (string rHas, _) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.RightOperand, pathCondition), "nullable equality");
            return LoweredValue.FromScalar(isEq ? $"(not {rHas})" : rHas);
        }

        (string leftHas, string leftVal) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.LeftOperand, pathCondition), "nullable equality");
        (string rightHas, string rightVal) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.RightOperand, pathCondition), "nullable equality");
        string eq = $"(or (and (not {leftHas}) (not {rightHas})) (and {leftHas} {rightHas} (= {leftVal} {rightVal})))";
        return LoweredValue.FromScalar(isEq ? eq : $"(not {eq})");
    }

    private static LoweredValue LowerLiftedRelational(
        IBinaryOperation binary,
        ITypeSymbol? operandUnderlying,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        StructSmtHelper.ValidateBitVecIntegerType(operandUnderlying, context.OverflowMode);
        bool isBitVec = StructSmtHelper.IsBitVecScalarType(operandUnderlying, context.OverflowMode);

        (string lHas, string lVal) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.LeftOperand, pathCondition), "lifted relational");
        (string rHas, string rVal) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.RightOperand, pathCondition), "lifted relational");
        string cmp = FormatRelational(binary.OperatorKind, lVal, rVal, isBitVec);
        return LoweredValue.FromScalar($"(and {lHas} {rHas} {cmp})");
    }

    private static LoweredValue LowerLiftedValueBinary(
        IBinaryOperation binary,
        ITypeSymbol? leftUnderlying,
        ITypeSymbol? rightUnderlying,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        ITypeSymbol targetUnderlying = NullableSmtHelper.TryGetProvableUnderlyingType(binary.Type)
            ?? throw new NotSupportedException($"Lifted binary result type '{binary.Type?.ToDisplayString()}' is not supported in SMT.");

        bool isShift = binary.OperatorKind is BinaryOperatorKind.LeftShift
            or BinaryOperatorKind.RightShift
            or BinaryOperatorKind.UnsignedRightShift;

        int bvWidth = StructSmtHelper.GetBitVecWidth(leftUnderlying, context.OverflowMode);
        if (bvWidth == 0)
        {
            bvWidth = StructSmtHelper.GetBitVecWidth(targetUnderlying, context.OverflowMode);
        }

        if (BitVecSmt.IsBitVec(context.OverflowMode)
            && (leftUnderlying?.TypeKind == TypeKind.Enum
                || rightUnderlying?.TypeKind == TypeKind.Enum
                || targetUnderlying.TypeKind == TypeKind.Enum))
        {
            throw new NotSupportedException(
                $"Lifted operator '{binary.OperatorKind}' on enum is not supported in '{context.OverflowMode}' bit-vector mode.");
        }

        StructSmtHelper.ValidateBitVecIntegerType(leftUnderlying, context.OverflowMode);
        if (!isShift)
        {
            StructSmtHelper.ValidateBitVecIntegerType(rightUnderlying, context.OverflowMode);
            StructSmtHelper.ValidateBitVecIntegerType(targetUnderlying, context.OverflowMode);
        }

        (string lHas, string lVal) = NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.LeftOperand, pathCondition), "lifted binary left");
        (string rHas, string rVal) = isShift && bvWidth == 64
            ? LowerLiftedShift64Count(binary.RightOperand, lHas, lowerExprWithPath, context, pathCondition)
            : NullableSmtHelper.RequireNullableFields(lowerExprWithPath(binary.RightOperand, pathCondition), "lifted binary right");

        if (targetUnderlying.SpecialType == SpecialType.System_Boolean)
        {
            if (binary.OperatorKind == BinaryOperatorKind.And)
            {
                string resHas = $"(or (and {lHas} {rHas}) (and {lHas} (not {lVal})) (and {rHas} (not {rVal})))";
                string resVal = $"(and {lHas} {lVal} {rHas} {rVal})";
                return NullableSmtHelper.CreateNullable(resHas, resVal);
            }

            if (binary.OperatorKind == BinaryOperatorKind.Or)
            {
                string resHas = $"(or (and {lHas} {rHas}) (and {lHas} {lVal}) (and {rHas} {rVal}))";
                string resVal = $"(or (and {lHas} {lVal}) (and {rHas} {rVal}))";
                return NullableSmtHelper.CreateNullable(resHas, resVal);
            }
        }

        bool isBitVec = StructSmtHelper.IsBitVecScalarType(leftUnderlying, context.OverflowMode)
            || StructSmtHelper.IsBitVecScalarType(targetUnderlying, context.OverflowMode);

        string bothHas = $"(and {lHas} {rHas})";
        string bothPath = ScalarOpLowerer.ConjoinPath(pathCondition, bothHas);

        string resScalar = isBitVec
            ? ScalarOpLowerer.LowerBitVecBinary(binary.OperatorKind, lVal, rVal, bvWidth)
            : ScalarOpLowerer.LowerNonBitVecBinaryForType(binary.OperatorKind, targetUnderlying, leftUnderlying, lVal, rVal);

        OverflowObligations.RecordBinaryObligationsForType(
            context,
            binary.OperatorKind,
            targetUnderlying,
            leftUnderlying,
            binary.IsChecked,
            binary.Syntax,
            lVal,
            rVal,
            resScalar,
            bothPath);

        return NullableSmtHelper.CreateNullable(bothHas, resScalar);
    }

    private static (string HasValue, string Value) LowerLiftedShift64Count(
        IOperation rightOperand,
        string leftHasValue,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        LoweringContext context,
        string pathCondition)
    {
        IOperation unwrapped = rightOperand;
        while (unwrapped is IParenthesizedOperation paren)
        {
            unwrapped = paren.Operand;
        }

        if (NullableSmtHelper.IsNullLiteral(unwrapped))
        {
            return ("false", BitVecSmt.Zero(64));
        }

        if (unwrapped is IConversionOperation liftConv
            && liftConv.Operand.ConstantValue is { HasValue: true, Value: not null } constVal)
        {
            return ("true", BitVecSmt.FormatLiteral(Convert.ToInt64(constVal.Value, CultureInfo.InvariantCulture), 64));
        }

        if (unwrapped is IConversionOperation narrowConv
            && NullableSmtHelper.TryGetProvableUnderlyingType(narrowConv.Operand.Type)?.SpecialType == SpecialType.System_Int64)
        {
            (string rHas, string inner64) = NullableSmtHelper.RequireNullableFields(
                lowerExprWithPath(narrowConv.Operand, pathCondition),
                "lifted 64-bit shift count");
            if (narrowConv.IsChecked)
            {
                string shiftPath = ScalarOpLowerer.ConjoinPath(pathCondition, $"(and {leftHasValue} {rHas})");
                OverflowObligations.RecordCheckedShiftNarrowingObligation(context, inner64, narrowConv.Syntax, shiftPath);
            }

            return (rHas, inner64);
        }

        if (NullableSmtHelper.TryGetProvableUnderlyingType(unwrapped.Type)?.SpecialType == SpecialType.System_Int32)
        {
            (string rHas, string inner32) = NullableSmtHelper.RequireNullableFields(
                lowerExprWithPath(unwrapped, pathCondition),
                "lifted 64-bit shift count");
            return (rHas, $"((_ zero_extend 32) {inner32})");
        }

        throw new NotSupportedException("Lifted 64-bit shift requires a constant shift count, 'int?', or lifted '(int?)long' conversion in 'bv' mode.");
    }
}
