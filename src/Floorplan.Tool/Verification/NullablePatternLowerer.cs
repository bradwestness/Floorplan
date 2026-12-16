using System.Collections.Immutable;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers C# pattern matching on <see cref="Nullable{T}"/>, identity declaration/type patterns,
/// and flow-scoped boolean condition bindings (<c>is T v</c>, <c>is not T v</c>, <c>&amp;&amp;</c>, <c>||</c>, <c>!</c>, ternary).
/// </summary>
internal static class NullablePatternLowerer
{
    public static string LowerConditionWithBindings(
        IOperation conditionOp,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExprWithEnv,
        OverflowMode overflowMode,
        string pathCondition,
        out ImmutableDictionary<string, LoweredValue> trueEnv,
        out ImmutableDictionary<string, LoweredValue> falseEnv)
    {
        while (conditionOp is IParenthesizedOperation paren)
        {
            conditionOp = paren.Operand;
        }

        if (conditionOp is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } notOp)
        {
            string inner = LowerConditionWithBindings(notOp.Operand, env, lowerExprWithEnv, overflowMode, pathCondition, out ImmutableDictionary<string, LoweredValue> innerTrue, out ImmutableDictionary<string, LoweredValue> innerFalse);
            trueEnv = innerFalse;
            falseEnv = innerTrue;
            return $"(not {inner})";
        }

        if (conditionOp is IIsPatternOperation isPattern)
        {
            LoweredValue scrutinee = lowerExprWithEnv(isPattern.Value, env, pathCondition);
            if (isPattern.Pattern is INegatedPatternOperation negPat)
            {
                var negBindings = new Dictionary<string, LoweredValue>(StringComparer.Ordinal);
                string posSmt = PatternLowerer.LowerPattern(
                    negPat.Pattern,
                    scrutinee,
                    op => lowerExprWithEnv(op, env, pathCondition).RequireScalar(),
                    overflowMode,
                    negBindings);
                trueEnv = env;
                falseEnv = negBindings.Count == 0 ? env : env.SetItems(negBindings);
                return $"(not {posSmt})";
            }

            var bindings = new Dictionary<string, LoweredValue>(StringComparer.Ordinal);
            string smt = PatternLowerer.LowerPattern(
                isPattern.Pattern,
                scrutinee,
                op => lowerExprWithEnv(op, env, pathCondition).RequireScalar(),
                overflowMode,
                bindings);
            trueEnv = bindings.Count == 0 ? env : env.SetItems(bindings);
            falseEnv = env;
            return smt;
        }

        if (conditionOp is IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } condAnd)
        {
            string left = LowerConditionWithBindings(condAnd.LeftOperand, env, lowerExprWithEnv, overflowMode, pathCondition, out ImmutableDictionary<string, LoweredValue> midTrue, out _);
            string rightPath = ScalarOpLowerer.ConjoinPath(pathCondition, left);
            string right = LowerConditionWithBindings(condAnd.RightOperand, midTrue, lowerExprWithEnv, overflowMode, rightPath, out trueEnv, out _);
            falseEnv = env;
            return $"(and {left} {right})";
        }

        if (conditionOp is IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalOr } condOr)
        {
            string left = LowerConditionWithBindings(condOr.LeftOperand, env, lowerExprWithEnv, overflowMode, pathCondition, out _, out ImmutableDictionary<string, LoweredValue> midFalse);
            string rightPath = ScalarOpLowerer.ConjoinPath(pathCondition, $"(not {left})");
            string right = LowerConditionWithBindings(condOr.RightOperand, midFalse, lowerExprWithEnv, overflowMode, rightPath, out _, out falseEnv);
            trueEnv = env;
            return $"(or {left} {right})";
        }

        trueEnv = env;
        falseEnv = env;
        return lowerExprWithEnv(conditionOp, env, pathCondition).RequireScalar();
    }

    public static LoweredValue LowerTernary(
        IConditionalOperation ternary,
        IOperation falseBranch,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExprWithEnv,
        OverflowMode overflowMode,
        string pathCondition)
    {
        string cond = LowerConditionWithBindings(
            ternary.Condition,
            env,
            lowerExprWithEnv,
            overflowMode,
            pathCondition,
            out ImmutableDictionary<string, LoweredValue> trueEnv,
            out ImmutableDictionary<string, LoweredValue> falseEnv);
        LoweredValue whenTrue = lowerExprWithEnv(ternary.WhenTrue, trueEnv, ScalarOpLowerer.ConjoinPath(pathCondition, cond));
        LoweredValue whenFalse = lowerExprWithEnv(falseBranch, falseEnv, ScalarOpLowerer.ConjoinPath(pathCondition, $"(not {cond})"));
        return StructSmtHelper.MergeConditional(cond, whenTrue, whenFalse);
    }

    public static string? TryLowerNullablePattern(
        IPatternOperation pattern,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode,
        Dictionary<string, LoweredValue>? patternBindings)
    {
        ITypeSymbol? underlying = NullableSmtHelper.TryGetProvableUnderlyingType(pattern.InputType);
        if (underlying is null)
        {
            return TryLowerIdentityDeclarationOrTypePattern(pattern, scrutinee, patternBindings);
        }

        (string hasValue, string val) = NullableSmtHelper.RequireNullableFields(scrutinee, $"pattern '{pattern.Kind}'");

        if (pattern is IConstantPatternOperation constPat)
        {
            if (NullableSmtHelper.IsNullLiteral(constPat.Value))
            {
                return $"(not {hasValue})";
            }

            if (!SymbolEqualityComparer.Default.Equals(constPat.NarrowedType, underlying))
            {
                throw new NotSupportedException(
                    $"Narrowing pattern from '{pattern.InputType.ToDisplayString()}' to '{constPat.NarrowedType.ToDisplayString()}' is not supported in SMT.");
            }

            return $"(and {hasValue} (= {val} {lowerExpr(constPat.Value)}))";
        }

        if (pattern is IRelationalPatternOperation relPat)
        {
            if (!SymbolEqualityComparer.Default.Equals(relPat.NarrowedType, underlying))
            {
                throw new NotSupportedException(
                    $"Narrowing relational pattern from '{pattern.InputType.ToDisplayString()}' to '{relPat.NarrowedType.ToDisplayString()}' is not supported in SMT.");
            }

            StructSmtHelper.ValidateBitVecIntegerType(underlying, overflowMode);
            string rhs = lowerExpr(relPat.Value);
            bool isBitVec = StructSmtHelper.IsBitVecScalarType(underlying, overflowMode);
            string cmp = NullableOpLowerer.FormatRelational(relPat.OperatorKind, val, rhs, isBitVec);
            return $"(and {hasValue} {cmp})";
        }

        if (pattern is IDeclarationPatternOperation declPat)
        {
            if (declPat.MatchesNull)
            {
                if (declPat.DeclaredSymbol is ILocalSymbol varLocal && patternBindings is not null)
                {
                    patternBindings[varLocal.Name] = scrutinee;
                }

                return "true";
            }

            if (SymbolEqualityComparer.Default.Equals(declPat.MatchedType, underlying))
            {
                if (declPat.DeclaredSymbol is ILocalSymbol local && patternBindings is not null)
                {
                    patternBindings[local.Name] = LoweredValue.FromScalar(val);
                }

                return hasValue;
            }

            throw new NotSupportedException(
                $"Declaration pattern from '{pattern.InputType.ToDisplayString()}' to '{declPat.MatchedType?.ToDisplayString()}' is not supported in SMT.");
        }

        if (pattern is ITypePatternOperation typePat)
        {
            if (SymbolEqualityComparer.Default.Equals(typePat.MatchedType, underlying))
            {
                return hasValue;
            }

            throw new NotSupportedException(
                $"Type pattern from '{pattern.InputType.ToDisplayString()}' to '{typePat.MatchedType?.ToDisplayString()}' is not supported in SMT.");
        }

        return null;
    }

    private static string? TryLowerIdentityDeclarationOrTypePattern(
        IPatternOperation pattern,
        LoweredValue scrutinee,
        Dictionary<string, LoweredValue>? patternBindings)
    {
        if (pattern is IDeclarationPatternOperation declPat)
        {
            if (declPat.MatchesNull
                || (declPat.InputType.IsValueType
                    && !NullableSmtHelper.IsAnyNullableType(declPat.InputType)
                    && SymbolEqualityComparer.Default.Equals(declPat.InputType, declPat.MatchedType)))
            {
                if (declPat.DeclaredSymbol is ILocalSymbol local && patternBindings is not null)
                {
                    patternBindings[local.Name] = scrutinee;
                }

                return "true";
            }

            throw new NotSupportedException(
                $"Declaration pattern from '{declPat.InputType.ToDisplayString()}' to '{declPat.MatchedType?.ToDisplayString()}' is not supported in SMT.");
        }

        if (pattern is ITypePatternOperation typePat)
        {
            if (typePat.InputType.IsValueType
                && !NullableSmtHelper.IsAnyNullableType(typePat.InputType)
                && SymbolEqualityComparer.Default.Equals(typePat.InputType, typePat.MatchedType))
            {
                return "true";
            }

            throw new NotSupportedException(
                $"Type pattern from '{typePat.InputType.ToDisplayString()}' to '{typePat.MatchedType?.ToDisplayString()}' is not supported in SMT.");
        }

        return null;
    }
}
