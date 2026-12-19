using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers composite field/property mutation statements (<c>=</c>, compound assignments, <c>++</c>/<c>--</c>)
/// and guards against unsound mutable reference-type aliasing.
/// </summary>
internal static class MemberMutationLowerer
{
    public static bool TryApplyMutationStatement(
        IOperation statement,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExpr,
        LoweringContext context,
        string pathCondition,
        out ImmutableDictionary<string, LoweredValue> updatedEnv)
    {
        if (statement is IExpressionStatementOperation { Operation: ISimpleAssignmentOperation assign })
        {
            updatedEnv = ApplyAssignment(assign, env, lowerExpr, pathCondition);
            return true;
        }

        if (statement is IExpressionStatementOperation { Operation: ICompoundAssignmentOperation compound })
        {
            updatedEnv = ApplyCompoundAssignment(compound, env, lowerExpr, context, pathCondition);
            return true;
        }

        if (statement is IExpressionStatementOperation { Operation: IIncrementOrDecrementOperation incDec })
        {
            updatedEnv = ApplyIncrementOrDecrement(incDec, env, lowerExpr, context, pathCondition);
            return true;
        }

        updatedEnv = env;
        return false;
    }

    public static void EmitPostMutationParameterInvariants(
        IMethodSymbol method,
        IReadOnlyDictionary<string, LoweredValue> finalEnv,
        LoweringContext context,
        string pathCondition)
    {
        PostMutationInvariantEmitter.Emit(method, finalEnv, context, pathCondition);
    }
    public static void RejectMutableReferenceAlias(IOperation valueOp, ITypeSymbol? targetType, string targetName)
    {
        IOperation unwrapped = valueOp;
        while (unwrapped is IParenthesizedOperation or IConversionOperation)
        {
            unwrapped = unwrapped is IParenthesizedOperation p ? p.Operand : ((IConversionOperation)unwrapped).Operand;
        }

        if (targetType is { IsReferenceType: true }
            && StructSmtHelper.IsProvableCompositeType(targetType)
            && unwrapped is IParameterReferenceOperation or ILocalReferenceOperation)
        {
            throw new NotSupportedException(
                $"Aliasing mutable reference type '{targetType.Name}' into '{targetName}' is not supported in SMT.");
        }
    }

    private static ImmutableDictionary<string, LoweredValue> ApplyAssignment(
        ISimpleAssignmentOperation assignment,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExpr,
        string pathCondition)
    {
        if (assignment.Target is ILocalReferenceOperation localRef)
        {
            RejectMutableReferenceAlias(assignment.Value, localRef.Type, localRef.Local.Name);
            return env.SetItem(localRef.Local.Name, lowerExpr(assignment.Value, env, pathCondition));
        }

        if (TryGetMemberMutationTarget(assignment.Target, out string ownerName, out string memberName))
        {
            LoweredValue rhs = lowerExpr(assignment.Value, env, pathCondition);
            return UpdateCompositeMember(env, ownerName, memberName, rhs.RequireScalar());
        }

        throw new NotSupportedException("Only local variable and composite field/property assignments are supported in a verified core.");
    }

    private static ImmutableDictionary<string, LoweredValue> ApplyCompoundAssignment(
        ICompoundAssignmentOperation compound,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        string leftSmt = lowerExpr(compound.Target, env, pathCondition).RequireScalar();
        string rightSmt = lowerExpr(compound.Value, env, pathCondition).RequireScalar();
        string resultSmt = LowerArithmeticPair(
            compound.OperatorKind,
            compound.Type,
            compound.Target.Type,
            compound.IsChecked,
            compound.Syntax,
            leftSmt,
            rightSmt,
            context,
            pathCondition);

        return AssignTargetSmt(compound.Target, resultSmt, env);
    }

    private static ImmutableDictionary<string, LoweredValue> ApplyIncrementOrDecrement(
        IIncrementOrDecrementOperation incDec,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        string leftSmt = lowerExpr(incDec.Target, env, pathCondition).RequireScalar();
        string oneSmt = ScalarOpLowerer.LowerLiteralValue(1, incDec.Type, context.OverflowMode);
        BinaryOperatorKind op = incDec.Kind == OperationKind.Increment ? BinaryOperatorKind.Add : BinaryOperatorKind.Subtract;
        string resultSmt = LowerArithmeticPair(
            op,
            incDec.Type,
            incDec.Target.Type,
            incDec.IsChecked,
            incDec.Syntax,
            leftSmt,
            oneSmt,
            context,
            pathCondition);

        return AssignTargetSmt(incDec.Target, resultSmt, env);
    }

    private static string LowerArithmeticPair(
        BinaryOperatorKind op,
        ITypeSymbol? resultType,
        ITypeSymbol? leftType,
        bool isChecked,
        SyntaxNode syntax,
        string leftSmt,
        string rightSmt,
        LoweringContext context,
        string pathCondition)
    {
        int bvWidth = StructSmtHelper.GetBitVecWidth(resultType, context.OverflowMode);
        bool isReal = OverflowObligations.IsDecimalType(resultType);
        string resultSmt = bvWidth > 0
            ? op switch
            {
                BinaryOperatorKind.Add => $"(bvadd {leftSmt} {rightSmt})",
                BinaryOperatorKind.Subtract => $"(bvsub {leftSmt} {rightSmt})",
                BinaryOperatorKind.Multiply => $"(bvmul {leftSmt} {rightSmt})",
                BinaryOperatorKind.Divide => $"(bvsdiv {leftSmt} {rightSmt})",
                BinaryOperatorKind.Remainder => $"(bvsrem {leftSmt} {rightSmt})",
                _ => throw new NotSupportedException($"Compound operator '{op}' is not supported in SMT."),
            }
            : op switch
            {
                BinaryOperatorKind.Add => $"(+ {leftSmt} {rightSmt})",
                BinaryOperatorKind.Subtract => $"(- {leftSmt} {rightSmt})",
                BinaryOperatorKind.Multiply => $"(* {leftSmt} {rightSmt})",
                BinaryOperatorKind.Divide => isReal ? $"(/ {leftSmt} {rightSmt})" : $"(fp_div {leftSmt} {rightSmt})",
                BinaryOperatorKind.Remainder => $"(fp_rem {leftSmt} {rightSmt})",
                _ => throw new NotSupportedException($"Compound operator '{op}' is not supported in SMT."),
            };

        OverflowObligations.RecordBinaryObligationsForType(
            context,
            op,
            resultType,
            leftType,
            isChecked,
            syntax,
            leftSmt,
            rightSmt,
            resultSmt,
            pathCondition);
        return resultSmt;
    }

    private static ImmutableDictionary<string, LoweredValue> AssignTargetSmt(
        IOperation target,
        string resultSmt,
        ImmutableDictionary<string, LoweredValue> env)
    {
        if (target is ILocalReferenceOperation localRef)
        {
            return env.SetItem(localRef.Local.Name, LoweredValue.FromScalar(resultSmt));
        }

        if (TryGetMemberMutationTarget(target, out string ownerName, out string memberName))
        {
            return UpdateCompositeMember(env, ownerName, memberName, resultSmt);
        }

        throw new NotSupportedException("Only local variable and composite field/property mutations are supported in a verified core.");
    }

    private static bool TryGetMemberMutationTarget(IOperation target, out string ownerName, out string memberName)
    {
        if (target is IPropertyReferenceOperation { Instance: not null } propRef
            && TryGetVariableName(propRef.Instance, out ownerName))
        {
            memberName = propRef.Property.Name;
            return true;
        }

        if (target is IFieldReferenceOperation { Instance: not null } fieldRef
            && TryGetVariableName(fieldRef.Instance, out ownerName))
        {
            memberName = fieldRef.Field.Name;
            return true;
        }

        ownerName = string.Empty;
        memberName = string.Empty;
        return false;
    }

    private static bool TryGetVariableName(IOperation instance, out string name)
    {
        if (instance is IParameterReferenceOperation paramRef)
        {
            name = paramRef.Parameter.Name;
            return true;
        }

        if (instance is ILocalReferenceOperation localRef)
        {
            name = localRef.Local.Name;
            return true;
        }

        name = string.Empty;
        return false;
    }

    private static ImmutableDictionary<string, LoweredValue> UpdateCompositeMember(
        ImmutableDictionary<string, LoweredValue> env,
        string ownerName,
        string memberName,
        string newValueSmt)
    {
        if (!env.TryGetValue(ownerName, out LoweredValue? ownerVal) || ownerVal.Fields.Count == 0)
        {
            throw new NotSupportedException($"Cannot mutate member '{ownerName}.{memberName}' because '{ownerName}' is not a scalarized composite value.");
        }

        return env.SetItem(ownerName, LoweredValue.FromStruct(ownerVal.Fields.SetItem(memberName, newValueSmt)));
    }
}
