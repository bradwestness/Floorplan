using System.Collections.Immutable;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers a pure <c>[FloorplanCore]</c> C# method's Roslyn <see cref="IOperation"/> body
/// (arithmetic, boolean ops, string ops, enum/char literals, <c>if</c>/<c>else</c>, and <c>switch</c> expressions)
/// into an exact SMT-LIB2 term over its parameter names.
/// </summary>
internal static class CSharpBodyLowerer
{
    public static string LowerMethodBody(IMethodSymbol method, IOperation bodyOperation)
    {
        ImmutableDictionary<string, string> env = method.Parameters
            .ToImmutableDictionary(static p => p.Name, static p => p.Name, StringComparer.Ordinal);

        if (bodyOperation is IBlockOperation block)
        {
            return LowerStatements(block.Operations, 0, env);
        }

        if (bodyOperation is IMethodBodyOperation methodBody)
        {
            if (methodBody.BlockBody is not null)
            {
                return LowerStatements(methodBody.BlockBody.Operations, 0, env);
            }

            if (methodBody.ExpressionBody is not null)
            {
                return LowerStatements(methodBody.ExpressionBody.Operations, 0, env);
            }
        }

        throw new NotSupportedException($"Unsupported method body shape '{bodyOperation.Kind}' on '{method.Name}'.");
    }

    private static string LowerStatements(
        ImmutableArray<IOperation> statements,
        int index,
        ImmutableDictionary<string, string> env)
    {
        if (index >= statements.Length)
        {
            throw new NotSupportedException("Verified method path reached end of block without returning a value.");
        }

        IOperation current = statements[index];

        switch (current)
        {
            case IReturnOperation ret when ret.ReturnedValue is not null:
                return LowerExpression(ret.ReturnedValue, env);

            case IVariableDeclarationGroupOperation declGroup:
                ImmutableDictionary<string, string> nextEnv = ApplyDeclarations(declGroup, env);
                return LowerStatements(statements, index + 1, nextEnv);

            case IExpressionStatementOperation { Operation: ISimpleAssignmentOperation assign }:
                ImmutableDictionary<string, string> assignedEnv = ApplyAssignment(assign, env);
                return LowerStatements(statements, index + 1, assignedEnv);

            case IConditionalOperation conditional:
                return LowerConditionalStatement(conditional, statements, index + 1, env);

            case IBlockOperation nestedBlock:
                return LowerSequenceWithContinuation(nestedBlock.Operations, statements, index + 1, env);

            default:
                throw new NotSupportedException($"Statement kind '{current.Kind}' is not yet supported by the Floorplan Z3 lowerer.");
        }
    }

    private static string LowerConditionalStatement(
        IConditionalOperation conditional,
        ImmutableArray<IOperation> outerStatements,
        int nextIndex,
        ImmutableDictionary<string, string> env)
    {
        string condition = LowerExpression(conditional.Condition, env);
        string whenTrue = LowerBranch(conditional.WhenTrue, outerStatements, nextIndex, env);
        string whenFalse = conditional.WhenFalse is not null
            ? LowerBranch(conditional.WhenFalse, outerStatements, nextIndex, env)
            : LowerStatements(outerStatements, nextIndex, env);

        return $"(ite {condition} {whenTrue} {whenFalse})";
    }

    private static string LowerBranch(
        IOperation branch,
        ImmutableArray<IOperation> continuation,
        int nextIndex,
        ImmutableDictionary<string, string> env)
    {
        ImmutableArray<IOperation> branchOps = branch is IBlockOperation block
            ? block.Operations
            : ImmutableArray.Create(branch);

        return LowerSequenceWithContinuation(branchOps, continuation, nextIndex, env);
    }

    private static string LowerSequenceWithContinuation(
        ImmutableArray<IOperation> prefix,
        ImmutableArray<IOperation> continuation,
        int continuationStart,
        ImmutableDictionary<string, string> env)
    {
        ImmutableArray<IOperation>.Builder combined = ImmutableArray.CreateBuilder<IOperation>(
            prefix.Length + Math.Max(0, continuation.Length - continuationStart));
        combined.AddRange(prefix);
        for (int i = continuationStart; i < continuation.Length; i++)
        {
            combined.Add(continuation[i]);
        }

        return LowerStatements(combined.MoveToImmutable(), 0, env);
    }

    private static ImmutableDictionary<string, string> ApplyDeclarations(
        IVariableDeclarationGroupOperation group,
        ImmutableDictionary<string, string> env)
    {
        ImmutableDictionary<string, string> updated = env;
        foreach (IVariableDeclarationOperation decl in group.Declarations)
        {
            foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
            {
                IOperation? initValue = declarator.Initializer?.Value ?? decl.Initializer?.Value;
                if (initValue is null)
                {
                    throw new NotSupportedException($"Local variable '{declarator.Symbol.Name}' must be initialized in a verified core.");
                }

                updated = updated.SetItem(declarator.Symbol.Name, LowerExpression(initValue, updated));
            }
        }

        return updated;
    }

    private static ImmutableDictionary<string, string> ApplyAssignment(
        ISimpleAssignmentOperation assignment,
        ImmutableDictionary<string, string> env)
    {
        if (assignment.Target is not ILocalReferenceOperation localRef)
        {
            throw new NotSupportedException("Only local variable assignments are supported in a verified core.");
        }

        return env.SetItem(localRef.Local.Name, LowerExpression(assignment.Value, env));
    }

    private static string LowerExpression(IOperation expr, ImmutableDictionary<string, string> env)
    {
        return expr switch
        {
            IConversionOperation conv => LowerExpression(conv.Operand, env),
            IParenthesizedOperation paren => LowerExpression(paren.Operand, env),
            ILiteralOperation lit => LowerLiteralValue(lit.ConstantValue.Value),
            IFieldReferenceOperation fieldRef when fieldRef.ConstantValue.HasValue => LowerLiteralValue(fieldRef.ConstantValue.Value),
            IParameterReferenceOperation paramRef => env[paramRef.Parameter.Name],
            ILocalReferenceOperation localRef => env[localRef.Local.Name],
            IUnaryOperation unary => LowerUnary(unary, env),
            IBinaryOperation binary => LowerBinary(binary, env),
            IPropertyReferenceOperation propRef => PatternAndCallLowerer.LowerPropertyReference(propRef, op => LowerExpression(op, env)),
            IInvocationOperation invocation => PatternAndCallLowerer.LowerInvocation(invocation, op => LowerExpression(op, env)),
            ISwitchExpressionOperation switchExpr => PatternAndCallLowerer.LowerSwitchExpression(switchExpr, op => LowerExpression(op, env)),
            IIsPatternOperation isPattern => PatternAndCallLowerer.LowerPattern(isPattern.Pattern, LowerExpression(isPattern.Value, env), op => LowerExpression(op, env)),
            IConditionalOperation ternary when ternary.WhenFalse is not null =>
                $"(ite {LowerExpression(ternary.Condition, env)} {LowerExpression(ternary.WhenTrue, env)} {LowerExpression(ternary.WhenFalse, env)})",
            _ => throw new NotSupportedException($"Expression kind '{expr.Kind}' is not yet supported by the Floorplan Z3 lowerer."),
        };
    }

    private static string LowerLiteralValue(object? value)
    {
        return value switch
        {
            bool b => b ? "true" : "false",
            char c => SmtEncoder.FormatInt(c),
            string s => SmtEncoder.FormatString(s),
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

    private static string LowerUnary(IUnaryOperation unary, ImmutableDictionary<string, string> env)
    {
        string inner = LowerExpression(unary.Operand, env);
        return unary.OperatorKind switch
        {
            UnaryOperatorKind.Minus => $"(- {inner})",
            UnaryOperatorKind.Plus => inner,
            UnaryOperatorKind.Not => $"(not {inner})",
            _ => throw new NotSupportedException($"Unary operator '{unary.OperatorKind}' is not supported in SMT."),
        };
    }

    private static string LowerBinary(IBinaryOperation binary, ImmutableDictionary<string, string> env)
    {
        string left = LowerExpression(binary.LeftOperand, env);
        string right = LowerExpression(binary.RightOperand, env);

        return binary.OperatorKind switch
        {
            BinaryOperatorKind.Add => $"(+ {left} {right})",
            BinaryOperatorKind.Subtract => $"(- {left} {right})",
            BinaryOperatorKind.Multiply => $"(* {left} {right})",
            BinaryOperatorKind.Divide => $"(fp_div {left} {right})",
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
    }
}
