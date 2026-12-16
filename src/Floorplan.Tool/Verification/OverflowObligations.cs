using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Generates checked C# signed integer overflow, negation, and division-by-zero SMT-LIB2 obligations
/// (including division/remainder traps in bit-vector mode) and parameter range assumptions.
/// </summary>
internal static class OverflowObligations
{
    public static bool TryGetSignedIntBounds(ITypeSymbol? type, out long min, out long max)
    {
        switch (type?.SpecialType)
        {
            case SpecialType.System_Int32:
                min = int.MinValue;
                max = int.MaxValue;
                return true;
            case SpecialType.System_Int64:
                min = long.MinValue;
                max = long.MaxValue;
                return true;
            default:
                min = 0;
                max = 0;
                return false;
        }
    }

    public static string? BuildParameterBoundAssumption(string smtName, ITypeSymbol type)
    {
        if (!TryGetSignedIntBounds(type, out long min, out long max))
        {
            return null;
        }

        return $"(and (<= {SmtEncoder.FormatInt(min)} {smtName}) (<= {smtName} {SmtEncoder.FormatInt(max)}))";
    }

    public static void RecordBinaryObligations(
        LoweringContext context,
        IBinaryOperation binary,
        string leftSmt,
        string rightSmt,
        string resultSmt,
        string pathCondition)
    {
        if (context.OverflowMode == OverflowMode.Unbounded)
        {
            return;
        }

        if (binary.OperatorKind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            RecordDivisionObligations(context, binary, leftSmt, rightSmt, pathCondition);
            return;
        }

        if (binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply)
        {
            int bvWidth = BitVecSmt.GetBitWidth(context.OverflowMode);
            if (bvWidth > 0 && binary.IsChecked && StructSmtHelper.IsBitVecScalarType(binary.Type, context.OverflowMode))
            {
                RecordCheckedBitVecBinaryObligation(context, binary, leftSmt, rightSmt, resultSmt, bvWidth, pathCondition);
                return;
            }

            if (context.OverflowMode == OverflowMode.Checked
                && TryGetSignedIntBounds(binary.Type, out long min, out long max))
            {
                string inRange = WrapWithPath(
                    pathCondition,
                    $"(and (<= {SmtEncoder.FormatInt(min)} {resultSmt}) (<= {resultSmt} {SmtEncoder.FormatInt(max)}))");
                context.SafetyObligations.Add(new SafetyObligation(
                    $"Checked arithmetic overflow on '{binary.Syntax}'",
                    inRange));
            }
        }
    }

    public static void RecordUnaryObligations(
        LoweringContext context,
        IUnaryOperation unary,
        string operandSmt,
        string pathCondition)
    {
        if (unary.OperatorKind != UnaryOperatorKind.Minus)
        {
            return;
        }

        int bvWidth = BitVecSmt.GetBitWidth(context.OverflowMode);
        if (bvWidth > 0 && unary.IsChecked && StructSmtHelper.IsBitVecScalarType(unary.Type, context.OverflowMode))
        {
            string noNegMinBv = WrapWithPath(pathCondition, $"(not (= {operandSmt} {BitVecSmt.SignedMinValue(bvWidth)}))");
            context.SafetyObligations.Add(new SafetyObligation(
                $"Checked unary negation overflow on '{unary.Syntax}'",
                noNegMinBv));
            return;
        }

        if (context.OverflowMode != OverflowMode.Checked
            || !TryGetSignedIntBounds(unary.Type, out long min, out _))
        {
            return;
        }

        string noNegMin = WrapWithPath(pathCondition, $"(not (= {operandSmt} {SmtEncoder.FormatInt(min)}))");
        context.SafetyObligations.Add(new SafetyObligation(
            $"Checked unary negation overflow on '{unary.Syntax}'",
            noNegMin));
    }

    public static void RecordCheckedShiftNarrowingObligation(
        LoweringContext context,
        string inner64Smt,
        SyntaxNode syntax,
        string pathCondition)
    {
        string inInt32Range = WrapWithPath(
            pathCondition,
            $"(and (bvsge {inner64Smt} {BitVecSmt.FormatLiteral(int.MinValue, 64)}) (bvsle {inner64Smt} {BitVecSmt.FormatLiteral(int.MaxValue, 64)}))");
        context.SafetyObligations.Add(new SafetyObligation(
            $"Checked shift-count narrowing overflow on '{syntax}'",
            inInt32Range));
    }

    public static bool IsDecimalType(ITypeSymbol? type)
    {
        return type?.SpecialType == SpecialType.System_Decimal;
    }

    private static void RecordDivisionObligations(
        LoweringContext context,
        IBinaryOperation binary,
        string leftSmt,
        string rightSmt,
        string pathCondition)
    {
        bool isDecimal = IsDecimalType(binary.Type) || IsDecimalType(binary.LeftOperand.Type);
        int bvWidth = isDecimal ? 0 : BitVecSmt.GetBitWidth(context.OverflowMode);

        string zeroLit = isDecimal
            ? "0.0"
            : (bvWidth > 0 ? BitVecSmt.Zero(bvWidth) : "0");
        string nonZero = WrapWithPath(pathCondition, $"(not (= {rightSmt} {zeroLit}))");
        context.SafetyObligations.Add(new SafetyObligation(
            $"Division by zero check on '{binary.Syntax}'",
            nonZero));

        if (isDecimal)
        {
            return;
        }

        string opKind = binary.OperatorKind == BinaryOperatorKind.Remainder ? "remainder" : "division";
        if (bvWidth > 0)
        {
            string noMinDivNegOne = WrapWithPath(
                pathCondition,
                $"(not (and (= {leftSmt} {BitVecSmt.SignedMinValue(bvWidth)}) (= {rightSmt} {BitVecSmt.MinusOne(bvWidth)})))");
            context.SafetyObligations.Add(new SafetyObligation(
                $"Signed {opKind} overflow check on '{binary.Syntax}'",
                noMinDivNegOne));
            return;
        }

        if (TryGetSignedIntBounds(binary.Type, out long divMin, out _))
        {
            string noMinDivNegOne = WrapWithPath(
                pathCondition,
                $"(not (and (= {leftSmt} {SmtEncoder.FormatInt(divMin)}) (= {rightSmt} (- 1))))");
            context.SafetyObligations.Add(new SafetyObligation(
                $"Signed {opKind} overflow check on '{binary.Syntax}'",
                noMinDivNegOne));
        }
    }

    private static void RecordCheckedBitVecBinaryObligation(
        LoweringContext context,
        IBinaryOperation binary,
        string leftSmt,
        string rightSmt,
        string resultSmt,
        int bvWidth,
        string pathCondition)
    {
        int ext = binary.OperatorKind == BinaryOperatorKind.Multiply ? bvWidth : 1;
        string bvOp = binary.OperatorKind switch
        {
            BinaryOperatorKind.Add => "bvadd",
            BinaryOperatorKind.Subtract => "bvsub",
            _ => "bvmul",
        };

        string wideOp = $"({bvOp} ((_ sign_extend {ext}) {leftSmt}) ((_ sign_extend {ext}) {rightSmt}))";
        string wideRes = $"((_ sign_extend {ext}) {resultSmt})";
        string assertion = WrapWithPath(pathCondition, $"(= {wideOp} {wideRes})");
        context.SafetyObligations.Add(new SafetyObligation(
            $"Checked arithmetic overflow on '{binary.Syntax}'",
            assertion));
    }

    private static string WrapWithPath(string pathCondition, string assertion)
    {
        return string.Equals(pathCondition, "true", StringComparison.Ordinal)
            ? assertion
            : $"(=> {pathCondition} {assertion})";
    }
}
