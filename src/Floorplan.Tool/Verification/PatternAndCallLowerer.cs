using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers Roslyn <c>switch</c> expressions, C# patterns, struct property reads,
/// pure <c>string</c> member operations, and cross-<c>[FloorplanCore]</c> calls to SMT-LIB2.
/// </summary>
internal static class PatternAndCallLowerer
{
    private const string CoreAttributeName = "Floorplan.FloorplanCoreAttribute";

    public static LoweredValue LowerPropertyReference(
        IPropertyReferenceOperation propRef,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (propRef.Property.ContainingType?.SpecialType == SpecialType.System_String
            && propRef.Property.Name == "Length"
            && propRef.Instance is not null)
        {
            return LoweredValue.FromScalar($"(str.len {lowerExpr(propRef.Instance).RequireScalar()})");
        }

        if (propRef.Instance is not null)
        {
            LoweredValue instance = lowerExpr(propRef.Instance);
            if (instance.Fields.TryGetValue(propRef.Property.Name, out string? fieldSmt))
            {
                return LoweredValue.FromScalar(fieldSmt);
            }
        }

        throw new NotSupportedException($"Property '{propRef.Property.ContainingType?.Name}.{propRef.Property.Name}' is not supported in SMT.");
    }

    public static LoweredValue LowerInvocation(
        IInvocationOperation invocation,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        IMethodSymbol target = invocation.TargetMethod;
        if (target.ContainingType?.SpecialType == SpecialType.System_String)
        {
            return LowerStringInvocation(invocation, target, lowerExpr);
        }

        if (target.IsStatic && HasFloorplanCoreAttribute(target.ContainingType))
        {
            return InlineFloorplanCoreCall(invocation, target, lowerExpr, context, pathCondition);
        }

        throw new NotSupportedException($"Method call '{target.ContainingType?.Name}.{target.Name}' is not yet supported in SMT.");
    }

    public static LoweredValue LowerSwitchExpression(
        ISwitchExpressionOperation switchExpr,
        Func<IOperation, string, LoweredValue> lowerExprWithPath,
        string pathCondition)
    {
        string scrutinee = lowerExprWithPath(switchExpr.Value, pathCondition).RequireScalar();
        ImmutableArray<ISwitchExpressionArmOperation> arms = switchExpr.Arms;

        if (arms.Length == 0)
        {
            throw new NotSupportedException("Switch expression must contain at least one arm.");
        }

        var loweredArms = new List<(string Condition, LoweredValue Value)>(arms.Length);
        string remainingPath = pathCondition;

        foreach (ISwitchExpressionArmOperation arm in arms)
        {
            string cond = LowerPattern(arm.Pattern, scrutinee, op => lowerExprWithPath(op, remainingPath).RequireScalar());
            if (arm.Guard is not null)
            {
                string guardSmt = lowerExprWithPath(arm.Guard, ScalarOpLowerer.ConjoinPath(remainingPath, cond)).RequireScalar();
                cond = $"(and {cond} {guardSmt})";
            }

            string armPath = ScalarOpLowerer.ConjoinPath(remainingPath, cond);
            LoweredValue armVal = lowerExprWithPath(arm.Value, armPath);
            loweredArms.Add((cond, armVal));
            remainingPath = ScalarOpLowerer.ConjoinPath(remainingPath, $"(not {cond})");
        }

        LoweredValue current = loweredArms[^1].Value;
        for (int i = loweredArms.Count - 2; i >= 0; i--)
        {
            current = StructSmtHelper.MergeConditional(loweredArms[i].Condition, loweredArms[i].Value, current);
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

    private static LoweredValue LowerStringInvocation(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (target.Name == "Equals" && invocation.Arguments.Length >= 2 && target.IsStatic)
        {
            string left = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string right = lowerExpr(invocation.Arguments[1].Value).RequireScalar();
            return LoweredValue.FromScalar($"(= {left} {right})");
        }

        if (invocation.Instance is not null && invocation.Arguments.Length >= 1)
        {
            string instance = lowerExpr(invocation.Instance).RequireScalar();
            string arg0 = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string smt = target.Name switch
            {
                "StartsWith" => $"(str.prefixof {arg0} {instance})",
                "EndsWith" => $"(str.suffixof {arg0} {instance})",
                "Contains" => $"(str.contains {instance} {arg0})",
                _ => throw new NotSupportedException($"String method '{target.Name}' is not supported in SMT."),
            };
            return LoweredValue.FromScalar(smt);
        }

        throw new NotSupportedException($"String call '{target.Name}' is not supported in SMT.");
    }

    private static LoweredValue InlineFloorplanCoreCall(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (target.DeclaringSyntaxReferences.Length == 0)
        {
            throw new NotSupportedException($"Cross-core callee '{target.ContainingType.Name}.{target.Name}' has no available source body in this compilation.");
        }

        if (!context.ActiveCallStack.Add(target))
        {
            throw new NotSupportedException($"Recursive call to '{target.ContainingType.Name}.{target.Name}' is not supported without a termination measure.");
        }

        try
        {
            SyntaxNode syntax = target.DeclaringSyntaxReferences[0].GetSyntax();
            SemanticModel model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
            IOperation? calleeOp = model.GetOperation(syntax);
            if (calleeOp is null)
            {
                throw new NotSupportedException($"Unable to inspect Roslyn IOperation for cross-core callee '{target.Name}'.");
            }

            ImmutableDictionary<string, LoweredValue>.Builder calleeEnv =
                ImmutableDictionary.CreateBuilder<string, LoweredValue>(StringComparer.Ordinal);
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (arg.Parameter is not null)
                {
                    calleeEnv[arg.Parameter.Name] = lowerExpr(arg.Value);
                }
            }

            return CSharpBodyLowerer.LowerMethodBody(target, calleeOp, context, calleeEnv.ToImmutable(), pathCondition);
        }
        finally
        {
            context.ActiveCallStack.Remove(target);
        }
    }

    private static bool HasFloorplanCoreAttribute(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        foreach (AttributeData attr in type.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), CoreAttributeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
