using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers scalar C# literals, unary operators, and binary operators to SMT-LIB2 terms
/// while recording checked overflow obligations on <see cref="LoweringContext"/>.
/// </summary>
internal static class ScalarOpLowerer
{
    public static string LowerLiteralValue(object? value)
    {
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
        Func<IOperation, LoweredValue> lowerExpr)
    {
        LoweredValue inner = lowerExpr(conv.Operand);
        if (OverflowObligations.IsDecimalType(conv.Type) && !OverflowObligations.IsDecimalType(conv.Operand.Type))
        {
            return LoweredValue.FromScalar($"(to_real {inner.RequireScalar()})");
        }

        return inner;
    }

    public static LoweredValue LowerFieldReference(
        IFieldReferenceOperation fieldRef,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (fieldRef.ConstantValue.HasValue)
        {
            return LoweredValue.FromScalar(LowerLiteralValue(fieldRef.ConstantValue.Value));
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
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        string inner = lowerExpr(unary.Operand).RequireScalar();
        OverflowObligations.RecordUnaryObligations(context, unary, inner, pathCondition);

        string result = unary.OperatorKind switch
        {
            UnaryOperatorKind.Minus => $"(- {inner})",
            UnaryOperatorKind.Plus => inner,
            UnaryOperatorKind.Not => $"(not {inner})",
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
        string left = lowerExprWithPath(binary.LeftOperand, pathCondition).RequireScalar();
        string rightPath = binary.OperatorKind switch
        {
            BinaryOperatorKind.ConditionalAnd => ConjoinPath(pathCondition, left),
            BinaryOperatorKind.ConditionalOr => ConjoinPath(pathCondition, $"(not {left})"),
            _ => pathCondition,
        };
        string right = lowerExprWithPath(binary.RightOperand, rightPath).RequireScalar();
        bool isDecimal = OverflowObligations.IsDecimalType(binary.Type)
            || OverflowObligations.IsDecimalType(binary.LeftOperand.Type);

        string result = binary.OperatorKind switch
        {
            BinaryOperatorKind.Add => $"(+ {left} {right})",
            BinaryOperatorKind.Subtract => $"(- {left} {right})",
            BinaryOperatorKind.Multiply => $"(* {left} {right})",
            BinaryOperatorKind.Divide => isDecimal ? $"(/ {left} {right})" : $"(fp_div {left} {right})",
            BinaryOperatorKind.Remainder => $"(fp_rem {left} {right})",
            BinaryOperatorKind.Equals => $"(= {left} {right})",
            BinaryOperatorKind.NotEquals => $"(not (= {left} {right}))",
            BinaryOperatorKind.LessThan => $"(< {left} {right})",
            BinaryOperatorKind.LessThanOrEqual => $"(<= {left} {right})",
            BinaryOperatorKind.GreaterThan => $"(> {left} {right})",
            BinaryOperatorKind.GreaterThanOrEqual => $"(>= {left} {right})",
            BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.And => $"(and {left} {right})",
            BinaryOperatorKind.ConditionalOr or BinaryOperatorKind.Or => $"(or {left} {right})",
            _ => throw new NotSupportedException($"Binary operator '{binary.OperatorKind}' is not supported in SMT."),
        };

        OverflowObligations.RecordBinaryObligations(context, binary, left, right, result, pathCondition);
        return LoweredValue.FromScalar(result);
    }

    public static LoweredValue LowerTernary(
        IConditionalOperation ternary,
        IOperation falseBranch,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        string pathCondition)
    {
        string cond = lowerExprWithPath(ternary.Condition, pathCondition).RequireScalar();
        LoweredValue whenTrue = lowerExprWithPath(ternary.WhenTrue, ConjoinPath(pathCondition, cond));
        LoweredValue whenFalse = lowerExprWithPath(falseBranch, ConjoinPath(pathCondition, $"(not {cond})"));
        return StructSmtHelper.MergeConditional(cond, whenTrue, whenFalse);
    }

    public static string ConjoinPath(string currentPath, string branchCondition)
    {
        return string.Equals(currentPath, "true", StringComparison.Ordinal)
            ? branchCondition
            : $"(and {currentPath} {branchCondition})";
    }
}
