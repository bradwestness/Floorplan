using System.Collections.Immutable;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers Roslyn <c>switch</c> expressions and C# patterns (constant, discard, relational,
/// logical combinators, positional tuple/record deconstruction, and property subpatterns) to SMT-LIB2.
/// </summary>
internal static class PatternLowerer
{
    public static LoweredValue LowerSwitchExpression(
        ISwitchExpressionOperation switchExpr,
        ImmutableDictionary<string, LoweredValue> env,
        EnvExprLowerer lowerExprWithEnv,
        LoweringContext context,
        string pathCondition)
    {
        LoweredValue scrutinee = lowerExprWithEnv(switchExpr.Value, env, pathCondition);
        ImmutableArray<ISwitchExpressionArmOperation> arms = switchExpr.Arms;

        if (arms.Length == 0)
        {
            throw new NotSupportedException("Switch expression must contain at least one arm.");
        }

        var loweredArms = new List<(string Condition, LoweredValue Value)>(arms.Length);
        string remainingPath = pathCondition;
        bool hasUnconditionalCatchAll = false;

        foreach (ISwitchExpressionArmOperation arm in arms)
        {
            var armBindings = new Dictionary<string, LoweredValue>(StringComparer.Ordinal);
            string cond = LowerPattern(
                arm.Pattern,
                scrutinee,
                op => lowerExprWithEnv(op, env, remainingPath).RequireScalar(),
                context.OverflowMode,
                armBindings);
            ImmutableDictionary<string, LoweredValue> armEnv = armBindings.Count == 0 ? env : env.SetItems(armBindings);
            if (arm.Guard is not null)
            {
                string guardSmt = lowerExprWithEnv(arm.Guard, armEnv, ScalarOpLowerer.ConjoinPath(remainingPath, cond)).RequireScalar();
                cond = $"(and {cond} {guardSmt})";
            }
            else if (string.Equals(cond, "true", StringComparison.Ordinal))
            {
                hasUnconditionalCatchAll = true;
            }

            string armPath = ScalarOpLowerer.ConjoinPath(remainingPath, cond);
            LoweredValue armVal = lowerExprWithEnv(arm.Value, armEnv, armPath);
            loweredArms.Add((cond, armVal));
            remainingPath = ScalarOpLowerer.ConjoinPath(remainingPath, $"(not {cond})");
        }

        if (!hasUnconditionalCatchAll)
        {
            context.SafetyObligations.Add(new SafetyObligation(
                "switch expression exhaustiveness",
                $"(not {remainingPath})"));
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
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode = OverflowMode.Unbounded,
        Dictionary<string, LoweredValue>? patternBindings = null)
    {
        if (NullablePatternLowerer.TryLowerNullablePattern(pattern, scrutinee, lowerExpr, overflowMode, patternBindings) is string nullablePattern)
        {
            return nullablePattern;
        }

        return pattern switch
        {
            IDiscardPatternOperation => "true",
            IConstantPatternOperation constPat => LowerConstantPattern(constPat, scrutinee, lowerExpr),
            IBinaryPatternOperation binPat when binPat.OperatorKind == BinaryOperatorKind.Or =>
                $"(or {LowerPattern(binPat.LeftPattern, scrutinee, lowerExpr, overflowMode)} {LowerPattern(binPat.RightPattern, scrutinee, lowerExpr, overflowMode)})",
            IBinaryPatternOperation binPat when binPat.OperatorKind == BinaryOperatorKind.And =>
                LowerAndPattern(binPat, scrutinee, lowerExpr, overflowMode, patternBindings),
            INegatedPatternOperation negPat => $"(not {LowerPattern(negPat.Pattern, scrutinee, lowerExpr, overflowMode)})",
            IRelationalPatternOperation relPat => LowerRelationalPattern(relPat, scrutinee, lowerExpr, overflowMode),
            IRecursivePatternOperation recPat => LowerRecursivePattern(recPat, scrutinee, lowerExpr, overflowMode),
            _ => throw new NotSupportedException($"Pattern kind '{pattern.Kind}' is not supported in SMT."),
        };
    }

    private static string LowerAndPattern(
        IBinaryPatternOperation binPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode,
        Dictionary<string, LoweredValue>? patternBindings)
    {
        string left = LowerPattern(binPat.LeftPattern, scrutinee, lowerExpr, overflowMode, patternBindings);
        LoweredValue rightScrutinee = scrutinee;
        if (NullableSmtHelper.TryGetProvableUnderlyingType(binPat.LeftPattern.InputType) is ITypeSymbol underlying
            && SymbolEqualityComparer.Default.Equals(binPat.RightPattern.InputType, underlying))
        {
            (_, string val) = NullableSmtHelper.RequireNullableFields(scrutinee, "narrowed 'and' pattern");
            rightScrutinee = LoweredValue.FromScalar(val);
        }

        string right = LowerPattern(binPat.RightPattern, rightScrutinee, lowerExpr, overflowMode, patternBindings);
        return $"(and {left} {right})";
    }

    private static string LowerRecursivePattern(
        IRecursivePatternOperation recPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode)
    {
        ValidateRecursivePattern(recPat);

        var clauses = new List<string>();
        LowerDeconstructionSubpatterns(recPat, scrutinee, lowerExpr, overflowMode, clauses);
        LowerPropertySubpatterns(recPat, scrutinee, lowerExpr, overflowMode, clauses);

        return clauses.Count switch
        {
            0 => "true",
            1 => clauses[0],
            _ => $"(and {string.Join(' ', clauses)})",
        };
    }

    private static void ValidateRecursivePattern(IRecursivePatternOperation recPat)
    {
        if (recPat.DeclaredSymbol is not null)
        {
            throw new NotSupportedException($"Recursive pattern variable designation '{recPat.DeclaredSymbol.Name}' is not supported in SMT.");
        }

        if (!SymbolEqualityComparer.Default.Equals(recPat.InputType, recPat.MatchedType))
        {
            throw new NotSupportedException(
                $"Narrowing recursive pattern from '{recPat.InputType.ToDisplayString()}' to '{recPat.MatchedType.ToDisplayString()}' is not supported in SMT.");
        }

        if (!recPat.InputType.IsValueType
            || recPat.InputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            throw new NotSupportedException(
                $"Null-testing recursive pattern on '{recPat.InputType.ToDisplayString()}' is not supported in SMT.");
        }
    }

    private static void LowerDeconstructionSubpatterns(
        IRecursivePatternOperation recPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode,
        List<string> clauses)
    {
        if (recPat.DeconstructionSubpatterns.Length == 0)
        {
            return;
        }

        if (recPat.DeconstructSymbol is null
            && recPat.InputType is INamedTypeSymbol { IsTupleType: true } tupleType
            && tupleType.TupleElements.Length == recPat.DeconstructionSubpatterns.Length)
        {
            for (int i = 0; i < recPat.DeconstructionSubpatterns.Length; i++)
            {
                string fieldKey = $"Item{i + 1}";
                if (!scrutinee.Fields.TryGetValue(fieldKey, out string? elemSmt))
                {
                    throw new NotSupportedException($"Unable to resolve positional tuple element {i + 1} for '{recPat.InputType.Name}'.");
                }

                AddSubpatternClause(recPat.DeconstructionSubpatterns[i], elemSmt, lowerExpr, overflowMode, clauses);
            }

            return;
        }

        if (recPat.DeconstructSymbol is not IMethodSymbol { IsImplicitlyDeclared: true } deconstruct
            || !recPat.InputType.IsRecord
            || deconstruct.Parameters.Length != recPat.DeconstructionSubpatterns.Length)
        {
            throw new NotSupportedException($"Custom positional deconstruction on '{recPat.InputType.Name}' is not supported in SMT.");
        }

        for (int i = 0; i < recPat.DeconstructionSubpatterns.Length; i++)
        {
            string paramName = deconstruct.Parameters[i].Name;
            if (!scrutinee.Fields.TryGetValue(paramName, out string? elemSmt))
            {
                throw new NotSupportedException($"Unable to resolve record positional member '{paramName}' for '{recPat.InputType.Name}'.");
            }

            AddSubpatternClause(recPat.DeconstructionSubpatterns[i], elemSmt, lowerExpr, overflowMode, clauses);
        }
    }

    private static void LowerPropertySubpatterns(
        IRecursivePatternOperation recPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode,
        List<string> clauses)
    {
        foreach (IPropertySubpatternOperation propSub in recPat.PropertySubpatterns)
        {
            string? memberName = TryResolveDirectMemberName(propSub.Member, recPat.MatchedType);
            if (memberName is null || !scrutinee.Fields.TryGetValue(memberName, out string? fieldSmt))
            {
                throw new NotSupportedException($"Unable to resolve property subpattern member '{memberName ?? "<nested-or-unknown>"}' in SMT.");
            }

            AddSubpatternClause(propSub.Pattern, fieldSmt, lowerExpr, overflowMode, clauses);
        }
    }

    private static string? TryResolveDirectMemberName(IOperation? memberOp, ITypeSymbol matchedType)
    {
        if (memberOp is IPropertyReferenceOperation propRef
            && propRef.Instance is null or IInstanceReferenceOperation
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, matchedType))
        {
            return propRef.Property.Name;
        }

        if (memberOp is IFieldReferenceOperation fieldRef
            && fieldRef.Instance is null or IInstanceReferenceOperation
            && SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, matchedType))
        {
            return fieldRef.Field.CorrespondingTupleField?.Name ?? fieldRef.Field.Name;
        }

        return null;
    }

    private static void AddSubpatternClause(
        IPatternOperation subpattern,
        string elementSmt,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode,
        List<string> clauses)
    {
        string sub = LowerPattern(subpattern, LoweredValue.FromScalar(elementSmt), lowerExpr, overflowMode);
        if (sub != "true")
        {
            clauses.Add(sub);
        }
    }

    private static string LowerConstantPattern(
        IConstantPatternOperation constPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr)
    {
        ValidateScalarPattern(constPat);
        return $"(= {scrutinee.RequireScalar()} {lowerExpr(constPat.Value)})";
    }

    private static string LowerRelationalPattern(
        IRelationalPatternOperation relPat,
        LoweredValue scrutinee,
        Func<IOperation, string> lowerExpr,
        OverflowMode overflowMode)
    {
        ValidateScalarPattern(relPat);
        string scrutineeSmt = scrutinee.RequireScalar();
        string value = lowerExpr(relPat.Value);
        bool isBitVec = StructSmtHelper.IsBitVecScalarType(relPat.InputType, overflowMode);
        return relPat.OperatorKind switch
        {
            BinaryOperatorKind.LessThan => isBitVec ? $"(bvslt {scrutineeSmt} {value})" : $"(< {scrutineeSmt} {value})",
            BinaryOperatorKind.LessThanOrEqual => isBitVec ? $"(bvsle {scrutineeSmt} {value})" : $"(<= {scrutineeSmt} {value})",
            BinaryOperatorKind.GreaterThan => isBitVec ? $"(bvsgt {scrutineeSmt} {value})" : $"(> {scrutineeSmt} {value})",
            BinaryOperatorKind.GreaterThanOrEqual => isBitVec ? $"(bvsge {scrutineeSmt} {value})" : $"(>= {scrutineeSmt} {value})",
            _ => throw new NotSupportedException($"Relational pattern operator '{relPat.OperatorKind}' is not supported in SMT."),
        };
    }

    private static void ValidateScalarPattern(IPatternOperation pattern)
    {
        if (pattern.InputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || pattern.InputType.NullableAnnotation == NullableAnnotation.Annotated
            || HasAnnotatedNullableInput(pattern))
        {
            throw new NotSupportedException(
                $"Null-testing pattern on '{pattern.InputType.ToDisplayString()}' is not supported in SMT.");
        }

        if (!SymbolEqualityComparer.Default.Equals(pattern.InputType, pattern.NarrowedType))
        {
            throw new NotSupportedException(
                $"Narrowing pattern from '{pattern.InputType.ToDisplayString()}' to '{pattern.NarrowedType.ToDisplayString()}' is not supported in SMT.");
        }
    }

    private static bool HasAnnotatedNullableInput(IPatternOperation pattern)
    {
        return TryGetPatternSourceType(pattern)?.NullableAnnotation == NullableAnnotation.Annotated;
    }

    private static ITypeSymbol? TryGetPatternSourceType(IPatternOperation pattern)
    {
        IOperation? current = pattern;
        while (current?.Parent is IBinaryPatternOperation or INegatedPatternOperation)
        {
            current = current.Parent;
        }

        return current?.Parent switch
        {
            IIsPatternOperation isPat => isPat.Value.Type,
            ISwitchExpressionArmOperation { Parent: ISwitchExpressionOperation switchExpr } => switchExpr.Value.Type,
            IPropertySubpatternOperation propSub => propSub.Member.Type,
            IRecursivePatternOperation recPat when current is not null => TryGetDeconstructionElementType(recPat, current),
            _ => null,
        };
    }

    private static ITypeSymbol? TryGetDeconstructionElementType(IRecursivePatternOperation recPat, IOperation subpattern)
    {
        ITypeSymbol recSourceType = TryGetPatternSourceType(recPat) ?? recPat.InputType;
        for (int i = 0; i < recPat.DeconstructionSubpatterns.Length; i++)
        {
            if (!ReferenceEquals(recPat.DeconstructionSubpatterns[i], subpattern))
            {
                continue;
            }

            if (recSourceType is INamedTypeSymbol { IsTupleType: true } tupleType && i < tupleType.TupleElements.Length)
            {
                return tupleType.TupleElements[i].Type;
            }

            if (recPat.DeconstructSymbol is IMethodSymbol deconstruct && i < deconstruct.Parameters.Length)
            {
                return deconstruct.Parameters[i].Type;
            }
        }

        return null;
    }
}
