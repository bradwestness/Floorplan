using System.Collections.Immutable;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Enforces VerifiedMark Core v0.2 modular-call soundness (SPEC §6.4): <c>## Limits</c>
/// monotonicity and callee <c>- Given</c> precondition obligations on cross-spec calls.
/// </summary>
internal static class CalleeContractChecker
{
    public static void EnforceCalleeSpecContracts(
        IMethodSymbol callee,
        string sourceFilePath,
        ImmutableDictionary<string, LoweredValue> calleeEnv,
        LoweringContext context,
        string pathCondition)
    {
        FloorplanSpec? calleeSpec = context.TryResolveSpecForType(callee.ContainingType, sourceFilePath);
        if (calleeSpec is null)
        {
            if (LoweringContext.HasSpecAttribute(callee.ContainingType))
            {
                throw new NotSupportedException(
                    $"Unable to resolve governing Floorplan specification for cross-spec callee '{callee.ContainingType.Name}.{callee.Name}'.");
            }

            return;
        }

        CheckLimitsMonotonicity(callee, calleeSpec.Overflow, context.OverflowMode);

        SpecFunction? specFn = CalleeOverloadMatcher.FindMatchingSpecFunction(calleeSpec, callee);
        if (specFn is null)
        {
            bool isCrossTypeCall = context.CallerType is not null
                && !SymbolEqualityComparer.Default.Equals(callee.ContainingType, context.CallerType);
            if (isCrossTypeCall && calleeSpec.HasBehaviorSection)
            {
                throw new NotSupportedException(
                    $"Cross-spec callee '{callee.ContainingType.Name}.{callee.Name}' is not declared in '## Behavior' of specification '{calleeSpec.Name}'.");
            }

            return;
        }

        if (specFn.Contracts.Count == 0 && calleeSpec.Invariants.Count == 0)
        {
            return;
        }

        Dictionary<string, ContractExpr> constants = ParseCalleeConstants(calleeSpec, callee);
        List<string> bindings = BuildLetBindings(callee, calleeEnv);
        EmitGivenObligations(callee, calleeSpec, specFn, constants, bindings, context, pathCondition);
    }

    private static Dictionary<string, ContractExpr> ParseCalleeConstants(FloorplanSpec calleeSpec, IMethodSymbol callee)
    {
        if (calleeSpec.Constants.Count == 0)
        {
            return [];
        }

        try
        {
            return ContractExprRewriter.ParseConstants(calleeSpec.Constants);
        }
        catch (FormatException ex)
        {
            throw new NotSupportedException(
                $"Unable to parse constants on cross-spec callee '{callee.ContainingType.Name}.{callee.Name}': {ex.Message}",
                ex);
        }
    }

    private static void CheckLimitsMonotonicity(IMethodSymbol callee, OverflowMode calleeOverflow, OverflowMode callerOverflow)
    {
        bool violates = callerOverflow != calleeOverflow
            && !(callerOverflow == OverflowMode.Checked && calleeOverflow == OverflowMode.Unbounded);
        if (violates)
        {
            throw new NotSupportedException(
                $"Cross-spec call to '{callee.ContainingType.Name}.{callee.Name}' (Overflow: {calleeOverflow}) from '{callerOverflow}' mode violates Limits monotonicity.");
        }
    }

    private static List<string> BuildLetBindings(IMethodSymbol callee, ImmutableDictionary<string, LoweredValue> calleeEnv)
    {
        var bindings = new List<string>();
        foreach (IParameterSymbol param in callee.Parameters)
        {
            if (!calleeEnv.TryGetValue(param.Name, out LoweredValue? val))
            {
                continue;
            }

            if (val.Scalar is not null)
            {
                bindings.Add($"({param.Name} {val.Scalar})");
                continue;
            }

            foreach ((string fieldName, string fieldSmt) in val.Fields.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
            {
                bindings.Add($"({param.Name}.{fieldName} {fieldSmt})");
            }
        }

        return bindings;
    }

    private static void EmitGivenObligations(
        IMethodSymbol callee,
        FloorplanSpec calleeSpec,
        SpecFunction specFn,
        Dictionary<string, ContractExpr> constants,
        List<string> bindings,
        LoweringContext context,
        string pathCondition)
    {
        Func<string, long?> enumResolver = SmtQueryBuilder.BuildEnumResolver(callee);
        HashSet<string> realIds = SmtQueryBuilder.CollectRealIdentifiers(callee);
        HashSet<string> stringIds = SmtQueryBuilder.CollectStringIdentifiers(callee);
        Dictionary<string, int> bvWidths = SmtQueryBuilder.CollectBitVecWidths(callee, context.OverflowMode);
        Dictionary<string, string> nullables = SmtQueryBuilder.CollectNullableUnderlyingTypes(callee);
        int defaultBv = BitVecSmt.IsBitVec(context.OverflowMode) ? 32 : 0;
        var shadowed = new HashSet<string>(callee.Parameters.Select(static p => p.Name), StringComparer.Ordinal);
        string? letPrefix = bindings.Count > 0 ? $"(let ({string.Join(' ', bindings)}) " : null;
        var lengthOperands = new SortedSet<string>(StringComparer.Ordinal);

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (contract.Kind != SpecContractKind.Given)
            {
                continue;
            }

            ContractExpr parsed;
            try
            {
                parsed = ContractExprParser.Parse(contract.Expression);
                if (constants.Count > 0)
                {
                    parsed = ContractExprRewriter.SubstituteConstants(parsed, constants, shadowed);
                }
            }
            catch (FormatException ex)
            {
                throw new NotSupportedException(
                    $"Unable to parse callee precondition '{contract.Expression}' on '{callee.ContainingType.Name}.{callee.Name}': {ex.Message}",
                    ex);
            }

            string givenSmt = SmtEncoder.Encode(parsed, enumResolver, realIds, defaultBv, null, nullables, bvWidths, lengthOperands, stringIds);
            string bound = letPrefix is not null ? $"{letPrefix}{givenSmt})" : givenSmt;
            context.SafetyObligations.Add(new SafetyObligation(
                $"Callee precondition '{contract.Expression}' on '{callee.ContainingType.Name}.{callee.Name}'",
                OverflowObligations.WrapWithPath(pathCondition, bound)));
        }

        EmitCalleeParameterInvariants(
            callee,
            calleeSpec,
            constants,
            enumResolver,
            realIds,
            defaultBv,
            bvWidths,
            letPrefix,
            pathCondition,
            lengthOperands,
            stringIds,
            context);

        foreach (string operand in lengthOperands)
        {
            string bmp = SmtStringHelper.BuildBmpOnlyAssertion(operand);
            string boundBmp = letPrefix is not null ? $"{letPrefix}{bmp})" : bmp;
            context.SafetyObligations.Add(new SafetyObligation(
                $"UTF-16/BMP string length equivalence for '{operand}' in callee '{callee.ContainingType.Name}.{callee.Name}'",
                OverflowObligations.WrapWithPath(pathCondition, boundBmp)));
        }
    }

    private static void EmitCalleeParameterInvariants(
        IMethodSymbol callee,
        FloorplanSpec calleeSpec,
        Dictionary<string, ContractExpr> constants,
        Func<string, long?> enumResolver,
        HashSet<string> realIds,
        int defaultBv,
        Dictionary<string, int> bvWidths,
        string? letPrefix,
        string pathCondition,
        SortedSet<string> lengthOperands,
        IReadOnlySet<string> stringIds,
        LoweringContext context)
    {
        if (calleeSpec.Invariants.Count == 0)
        {
            return;
        }

        var invPreconditions = new List<string>();
        if (!InvariantContractHelper.TryEncodeCalleeParameterInvariants(
            context.Compilation,
            callee,
            calleeSpec,
            constants,
            enumResolver,
            realIds,
            defaultBv,
            bvWidths,
            invPreconditions,
            lengthOperands,
            out string? invError,
            stringIds))
        {
            throw new NotSupportedException(
                $"Unable to verify invariants on cross-spec callee '{callee.ContainingType.Name}.{callee.Name}': {invError}");
        }

        foreach (string invSmt in invPreconditions)
        {
            string bound = letPrefix is not null ? $"{letPrefix}{invSmt})" : invSmt;
            context.SafetyObligations.Add(new SafetyObligation(
                $"Callee parameter invariant on '{callee.ContainingType.Name}.{callee.Name}'",
                OverflowObligations.WrapWithPath(pathCondition, bound)));
        }
    }
}
