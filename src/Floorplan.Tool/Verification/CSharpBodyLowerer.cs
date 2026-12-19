using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers a pure <c>[FloorplanSpec]</c> C# method's Roslyn <see cref="IOperation"/> body
/// (integers, <c>decimal</c>, booleans, strings, enums, <c>readonly record struct</c> values,
/// cross-core helper calls, <c>if</c>/<c>else</c>, and <c>switch</c> expressions) into SMT-LIB2.
/// </summary>
internal static class CSharpBodyLowerer
{
    public static LoweredValue LowerMethodBody(
        IMethodSymbol method,
        IOperation bodyOperation,
        LoweringContext context,
        ImmutableDictionary<string, LoweredValue>? initialEnv = null,
        string pathCondition = "true")
    {
        ImmutableDictionary<string, LoweredValue> env = initialEnv ?? BuildInitialEnvironment(method);

        if (bodyOperation is IBlockOperation block)
        {
            return LowerStatements(method, block.Operations, 0, env, context, pathCondition);
        }

        if (bodyOperation is IMethodBodyOperation methodBody)
        {
            if (methodBody.BlockBody is not null)
            {
                return LowerStatements(method, methodBody.BlockBody.Operations, 0, env, context, pathCondition);
            }

            if (methodBody.ExpressionBody is not null)
            {
                return LowerStatements(method, methodBody.ExpressionBody.Operations, 0, env, context, pathCondition);
            }
        }

        throw new NotSupportedException($"Unsupported method body shape '{bodyOperation.Kind}' on '{method.Name}'.");
    }

    private static ImmutableDictionary<string, LoweredValue> BuildInitialEnvironment(IMethodSymbol method)
    {
        ImmutableDictionary<string, LoweredValue>.Builder builder =
            ImmutableDictionary.CreateBuilder<string, LoweredValue>(StringComparer.Ordinal);
        foreach (IParameterSymbol param in method.Parameters)
        {
            builder[param.Name] = StructSmtHelper.CreateParameterValue(param.Name, param.Type);
        }

        return builder.ToImmutable();
    }

    private static LoweredValue LowerStatements(
        IMethodSymbol method,
        ImmutableArray<IOperation> statements,
        int index,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        if (index >= statements.Length)
        {
            if (method.ReturnsVoid)
            {
                MemberMutationLowerer.EmitPostMutationParameterInvariants(method, env, context, pathCondition);
                return LoweredValue.FromScalar("0");
            }

            throw new NotSupportedException("Verified method path reached end of block without returning a value.");
        }

        IOperation current = statements[index];

        if (MemberMutationLowerer.TryApplyMutationStatement(
            current,
            env,
            (op, e, p) => LowerExpression(op, e, context, p),
            context,
            pathCondition,
            out ImmutableDictionary<string, LoweredValue> mutatedEnv))
        {
            return LowerStatements(method, statements, index + 1, mutatedEnv, context, pathCondition);
        }

        switch (current)
        {
            case IReturnOperation ret when ret.ReturnedValue is not null:
                MemberMutationLowerer.EmitPostMutationParameterInvariants(method, env, context, pathCondition);
                return LowerExpression(ret.ReturnedValue, env, context, pathCondition);

            case IReturnOperation when method.ReturnsVoid:
                MemberMutationLowerer.EmitPostMutationParameterInvariants(method, env, context, pathCondition);
                return LoweredValue.FromScalar("0");

            case IVariableDeclarationGroupOperation declGroup:
                ImmutableDictionary<string, LoweredValue> nextEnv = ApplyDeclarations(declGroup, env, context, pathCondition);
                return LowerStatements(method, statements, index + 1, nextEnv, context, pathCondition);

            case IConditionalOperation conditional:
                return LowerConditionalStatement(method, conditional, statements, index + 1, env, context, pathCondition);

            case IBlockOperation nestedBlock:
                return LowerSequenceWithContinuation(method, nestedBlock.Operations, statements, index + 1, env, context, pathCondition);

            default:
                throw new NotSupportedException($"Statement kind '{current.Kind}' is not yet supported by the Floorplan Z3 lowerer.");
        }
    }

    private static LoweredValue LowerConditionalStatement(
        IMethodSymbol method,
        IConditionalOperation conditional,
        ImmutableArray<IOperation> outerStatements,
        int nextIndex,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        string condition = NullablePatternLowerer.LowerConditionWithBindings(
            conditional.Condition,
            env,
            (op, e, p) => LowerExpression(op, e, context, p),
            context.OverflowMode,
            pathCondition,
            out ImmutableDictionary<string, LoweredValue> trueEnv,
            out ImmutableDictionary<string, LoweredValue> falseEnv);
        string truePath = ScalarOpLowerer.ConjoinPath(pathCondition, condition);
        string falsePath = ScalarOpLowerer.ConjoinPath(pathCondition, $"(not {condition})");

        LoweredValue whenTrue = LowerBranch(method, conditional.WhenTrue, outerStatements, nextIndex, trueEnv, context, truePath);
        LoweredValue whenFalse = conditional.WhenFalse is not null
            ? LowerBranch(method, conditional.WhenFalse, outerStatements, nextIndex, falseEnv, context, falsePath)
            : LowerStatements(method, outerStatements, nextIndex, falseEnv, context, falsePath);

        return StructSmtHelper.MergeConditional(condition, whenTrue, whenFalse);
    }

    private static LoweredValue LowerBranch(
        IMethodSymbol method,
        IOperation branch,
        ImmutableArray<IOperation> continuation,
        int nextIndex,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        ImmutableArray<IOperation> branchOps = branch is IBlockOperation block
            ? block.Operations
            : ImmutableArray.Create(branch);

        return LowerSequenceWithContinuation(method, branchOps, continuation, nextIndex, env, context, pathCondition);
    }

    private static LoweredValue LowerSequenceWithContinuation(
        IMethodSymbol method,
        ImmutableArray<IOperation> prefix,
        ImmutableArray<IOperation> continuation,
        int continuationStart,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        ImmutableArray<IOperation>.Builder combined = ImmutableArray.CreateBuilder<IOperation>(
            prefix.Length + Math.Max(0, continuation.Length - continuationStart));
        combined.AddRange(prefix);
        for (int i = continuationStart; i < continuation.Length; i++)
        {
            combined.Add(continuation[i]);
        }

        return LowerStatements(method, combined.MoveToImmutable(), 0, env, context, pathCondition);
    }

    private static ImmutableDictionary<string, LoweredValue> ApplyDeclarations(
        IVariableDeclarationGroupOperation group,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        ImmutableDictionary<string, LoweredValue> updated = env;
        foreach (IVariableDeclarationOperation decl in group.Declarations)
        {
            foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
            {
                IOperation? initValue = declarator.Initializer?.Value ?? decl.Initializer?.Value;
                if (initValue is null)
                {
                    throw new NotSupportedException($"Local variable '{declarator.Symbol.Name}' must be initialized in a verified core.");
                }

                MemberMutationLowerer.RejectMutableReferenceAlias(initValue, declarator.Symbol.Type, declarator.Symbol.Name);
                updated = updated.SetItem(declarator.Symbol.Name, LowerExpression(initValue, updated, context, pathCondition));
            }
        }

        return updated;
    }

    private static LoweredValue LowerExpression(
        IOperation expr,
        ImmutableDictionary<string, LoweredValue> env,
        LoweringContext context,
        string pathCondition)
    {
        if (expr is IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr })
        {
            string condSmt = NullablePatternLowerer.LowerConditionWithBindings(
                expr,
                env,
                (op, e, p) => LowerExpression(op, e, context, p),
                context.OverflowMode,
                pathCondition,
                out _,
                out _);
            return LoweredValue.FromScalar(condSmt);
        }

        if (StructSmtHelper.TryLowerCompositeExpression(expr, (op, p) => LowerExpression(op, env, context, p), pathCondition, context.OverflowMode) is LoweredValue composite)
        {
            return composite;
        }

        if (ScalarOpLowerer.TryLowerScalarExpression(expr, (op, p) => LowerExpression(op, env, context, p), context, pathCondition) is LoweredValue scalar)
        {
            return scalar;
        }

        return expr switch
        {
            IParenthesizedOperation paren => LowerExpression(paren.Operand, env, context, pathCondition),
            IParameterReferenceOperation paramRef => env[paramRef.Parameter.Name],
            ILocalReferenceOperation localRef => env.TryGetValue(localRef.Local.Name, out LoweredValue? localVal)
                ? localVal
                : throw new NotSupportedException($"Local variable '{localRef.Local.Name}' is not bound in this flow scope in SMT."),
            IPropertyReferenceOperation propRef => PatternAndCallLowerer.LowerPropertyReference(
                propRef,
                op => LowerExpression(op, env, context, pathCondition),
                context,
                pathCondition),
            IInvocationOperation invocation => PatternAndCallLowerer.LowerInvocation(
                invocation,
                op => LowerExpression(op, env, context, pathCondition),
                context,
                pathCondition),
            ISwitchExpressionOperation switchExpr => PatternLowerer.LowerSwitchExpression(
                switchExpr,
                env,
                (op, armEnv, p) => LowerExpression(op, armEnv, context, p),
                context,
                pathCondition),
            IIsPatternOperation isPattern => LoweredValue.FromScalar(PatternLowerer.LowerPattern(
                isPattern.Pattern,
                LowerExpression(isPattern.Value, env, context, pathCondition),
                op => LowerExpression(op, env, context, pathCondition).RequireScalar(),
                context.OverflowMode)),
            IConditionalOperation { WhenFalse: { } falseBranch } ternary =>
                NullablePatternLowerer.LowerTernary(
                    ternary,
                    falseBranch,
                    env,
                    (op, e, p) => LowerExpression(op, e, context, p),
                    context.OverflowMode,
                    pathCondition),
            _ => throw new NotSupportedException($"Expression kind '{expr.Kind}' is not yet supported by the Floorplan Z3 lowerer."),
        };
    }
}
