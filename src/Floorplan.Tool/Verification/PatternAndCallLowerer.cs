using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers Roslyn <c>switch</c> expressions, C# patterns, and pure <c>string</c> member operations to SMT-LIB2.
/// </summary>
internal static class PatternAndCallLowerer
{
    public static string LowerPropertyReference(
        IPropertyReferenceOperation propRef,
        Func<IOperation, string> lowerExpr)
    {
        if (propRef.Property.ContainingType?.SpecialType == SpecialType.System_String
            && propRef.Property.Name == "Length"
            && propRef.Instance is not null)
        {
            return $"(str.len {lowerExpr(propRef.Instance)})";
        }

        throw new NotSupportedException($"Property '{propRef.Property.ContainingType?.Name}.{propRef.Property.Name}' is not supported in SMT.");
    }

    public static string LowerInvocation(
        IInvocationOperation invocation,
        Func<IOperation, string> lowerExpr)
    {
        IMethodSymbol target = invocation.TargetMethod;
        if (target.ContainingType?.SpecialType != SpecialType.System_String)
        {
            throw new NotSupportedException($"Method call '{target.ContainingType?.Name}.{target.Name}' is not yet supported in SMT.");
        }

        if (target.Name == "Equals" && invocation.Arguments.Length >= 2 && target.IsStatic)
        {
            return $"(= {lowerExpr(invocation.Arguments[0].Value)} {lowerExpr(invocation.Arguments[1].Value)})";
        }

        if (invocation.Instance is not null && invocation.Arguments.Length >= 1)
        {
            string instance = lowerExpr(invocation.Instance);
            string arg0 = lowerExpr(invocation.Arguments[0].Value);
            return target.Name switch
            {
                "StartsWith" => $"(str.prefixof {arg0} {instance})",
                "EndsWith" => $"(str.suffixof {arg0} {instance})",
                "Contains" => $"(str.contains {instance} {arg0})",
                _ => throw new NotSupportedException($"String method '{target.Name}' is not supported in SMT."),
            };
        }

        throw new NotSupportedException($"String call '{target.Name}' is not supported in SMT.");
    }

    public static string LowerSwitchExpression(
        ISwitchExpressionOperation switchExpr,
        Func<IOperation, string> lowerExpr)
    {
        string scrutinee = lowerExpr(switchExpr.Value);
        ImmutableArray<ISwitchExpressionArmOperation> arms = switchExpr.Arms;

        if (arms.Length == 0)
        {
            throw new NotSupportedException("Switch expression must contain at least one arm.");
        }

        string current = lowerExpr(arms[^1].Value);
        for (int i = arms.Length - 2; i >= 0; i--)
        {
            ISwitchExpressionArmOperation arm = arms[i];
            string cond = LowerPattern(arm.Pattern, scrutinee, lowerExpr);
            if (arm.Guard is not null)
            {
                cond = $"(and {cond} {lowerExpr(arm.Guard)})";
            }

            current = $"(ite {cond} {lowerExpr(arm.Value)} {current})";
        }

        return current;
    }

    public static string LowerPattern(
        IPatternOperation pattern,
        string scrutinee,
        Func<IOperation, string> lowerExpr)
    {
        return pattern switch
        {
            IDiscardPatternOperation => "true",
            IConstantPatternOperation constPat => $"(= {scrutinee} {lowerExpr(constPat.Value)})",
            IBinaryPatternOperation binPat when binPat.OperatorKind == BinaryOperatorKind.Or =>
                $"(or {LowerPattern(binPat.LeftPattern, scrutinee, lowerExpr)} {LowerPattern(binPat.RightPattern, scrutinee, lowerExpr)})",
            IBinaryPatternOperation binPat when binPat.OperatorKind == BinaryOperatorKind.And =>
                $"(and {LowerPattern(binPat.LeftPattern, scrutinee, lowerExpr)} {LowerPattern(binPat.RightPattern, scrutinee, lowerExpr)})",
            INegatedPatternOperation negPat => $"(not {LowerPattern(negPat.Pattern, scrutinee, lowerExpr)})",
            IRelationalPatternOperation relPat => LowerRelationalPattern(relPat, scrutinee, lowerExpr),
            _ => throw new NotSupportedException($"Pattern kind '{pattern.Kind}' is not supported in SMT."),
        };
    }

    private static string LowerRelationalPattern(
        IRelationalPatternOperation relPat,
        string scrutinee,
        Func<IOperation, string> lowerExpr)
    {
        string value = lowerExpr(relPat.Value);
        return relPat.OperatorKind switch
        {
            BinaryOperatorKind.LessThan => $"(< {scrutinee} {value})",
            BinaryOperatorKind.LessThanOrEqual => $"(<= {scrutinee} {value})",
            BinaryOperatorKind.GreaterThan => $"(> {scrutinee} {value})",
            BinaryOperatorKind.GreaterThanOrEqual => $"(>= {scrutinee} {value})",
            _ => throw new NotSupportedException($"Relational pattern operator '{relPat.OperatorKind}' is not supported in SMT."),
        };
    }
}
