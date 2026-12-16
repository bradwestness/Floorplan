using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Generates checked C# signed integer overflow, negation, and division-by-zero SMT-LIB2 obligations
/// and parameter range assumptions.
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
        if (context.OverflowMode != OverflowMode.Checked)
        {
            return;
        }

        if (binary.OperatorKind is BinaryOperatorKind.Divide or BinaryOperatorKind.Remainder)
        {
            bool isDecimal = IsDecimalType(binary.Type) || IsDecimalType(binary.LeftOperand.Type);
            string zeroLit = isDecimal ? "0.0" : "0";
            string nonZero = WrapWithPath(pathCondition, $"(not (= {rightSmt} {zeroLit}))");
            context.SafetyObligations.Add(new SafetyObligation(
                $"Division by zero check on '{binary.Syntax}'",
                nonZero));

            if (!isDecimal
                && binary.OperatorKind == BinaryOperatorKind.Divide
                && TryGetSignedIntBounds(binary.Type, out long divMin, out _))
            {
                string noMinDivNegOne = WrapWithPath(
                    pathCondition,
                    $"(not (and (= {leftSmt} {SmtEncoder.FormatInt(divMin)}) (= {rightSmt} (- 1))))");
                context.SafetyObligations.Add(new SafetyObligation(
                    $"Signed division overflow check on '{binary.Syntax}'",
                    noMinDivNegOne));
            }

            return;
        }

        if (binary.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract or BinaryOperatorKind.Multiply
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

    public static void RecordUnaryObligations(
        LoweringContext context,
        IUnaryOperation unary,
        string operandSmt,
        string pathCondition)
    {
        if (context.OverflowMode != OverflowMode.Checked
            || unary.OperatorKind != UnaryOperatorKind.Minus
            || !TryGetSignedIntBounds(unary.Type, out long min, out _))
        {
            return;
        }

        string noNegMin = WrapWithPath(pathCondition, $"(not (= {operandSmt} {SmtEncoder.FormatInt(min)}))");
        context.SafetyObligations.Add(new SafetyObligation(
            $"Checked unary negation overflow on '{unary.Syntax}'",
            noNegMin));
    }

    public static bool IsDecimalType(ITypeSymbol? type)
    {
        return type?.SpecialType == SpecialType.System_Decimal;
    }

    private static string WrapWithPath(string pathCondition, string assertion)
    {
        return string.Equals(pathCondition, "true", StringComparison.Ordinal)
            ? assertion
            : $"(=> {pathCondition} {assertion})";
    }
}
