using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Uses Z3 to prove whether a surviving mutant is semantically equivalent to the original
/// pure <c>[FloorplanSpec]</c> method across all inputs satisfying the spec's <c>Given</c>
/// preconditions and <c>## Invariants</c>.
/// </summary>
internal static class MutationEquivalenceProver
{
    public static bool IsSemanticallyEquivalent(
        Compilation originalCompilation,
        Compilation mutatedCompilation,
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol originalMethod,
        SemanticModel originalModel,
        MethodDeclarationSyntax originalSyntax,
        IMethodSymbol mutatedMethod,
        SemanticModel mutatedModel,
        MethodDeclarationSyntax mutatedSyntax,
        OverflowMode overflowMode,
        Z3Solver solver,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlyList<ResolvedInvariant> invariants)
    {
        OverflowMode effectiveMode = overflowMode == OverflowMode.Unbounded
            ? OverflowMode.Checked
            : overflowMode;

        IOperation? origOp = originalModel.GetOperation(originalSyntax);
        IOperation? mutOp = mutatedModel.GetOperation(mutatedSyntax);
        if (origOp is null || mutOp is null)
        {
            return false;
        }

        var origContext = new LoweringContext(originalCompilation, effectiveMode);
        origContext.ActiveCallStack.Add(originalMethod.OriginalDefinition);
        var mutContext = new LoweringContext(mutatedCompilation, effectiveMode);
        mutContext.ActiveCallStack.Add(mutatedMethod.OriginalDefinition);
        LoweredValue origBody;
        LoweredValue mutBody;
        try
        {
            origBody = CSharpBodyLowerer.LowerMethodBody(originalMethod, origOp, origContext);
            mutBody = CSharpBodyLowerer.LowerMethodBody(mutatedMethod, mutOp, mutContext);
        }
        catch (NotSupportedException)
        {
            return false;
        }

        string? eqAssertion = BuildEquivalenceAssertion(originalMethod.ReturnType, origBody, mutBody);
        if (eqAssertion is null)
        {
            return false;
        }

        if (!TryBuildPreconditions(specFileName, specFn, originalMethod, effectiveMode, constants, invariants, out List<string> preconditions))
        {
            return false;
        }

        try
        {
            foreach (SafetyObligation safety in origContext.SafetyObligations)
            {
                string safetyQuery = SmtQueryBuilder.BuildQuery(specFn, originalMethod, origBody, effectiveMode, preconditions, safety.AssertionSmt);
                if (solver.Check(safetyQuery).Status != Z3Status.Proved)
                {
                    return false;
                }
            }

            foreach (SafetyObligation safety in mutContext.SafetyObligations)
            {
                string safetyQuery = SmtQueryBuilder.BuildQuery(specFn, originalMethod, origBody, effectiveMode, preconditions, safety.AssertionSmt);
                if (solver.Check(safetyQuery).Status != Z3Status.Proved)
                {
                    return false;
                }
            }

            string query = SmtQueryBuilder.BuildQuery(specFn, originalMethod, origBody, effectiveMode, preconditions, eqAssertion);
            return solver.Check(query).Status == Z3Status.Proved;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryBuildPreconditions(
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol originalMethod,
        OverflowMode overflowMode,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlyList<ResolvedInvariant> invariants,
        out List<string> preconditions)
    {
        preconditions = [];
        List<string> ignoredPosts = [];
        List<VerifyIssue> ignoredIssues = [];
        Func<string, long?> enumResolver = SmtQueryBuilder.BuildEnumResolver(originalMethod);
        HashSet<string> realIdentifiers = SmtQueryBuilder.CollectRealIdentifiers(originalMethod);
        HashSet<string> stringIdentifiers = SmtQueryBuilder.CollectStringIdentifiers(originalMethod);
        Dictionary<string, int> bitVecWidths = SmtQueryBuilder.CollectBitVecWidths(originalMethod, overflowMode);
        Dictionary<string, string> nullableUnderlyingTypes = SmtQueryBuilder.CollectNullableUnderlyingTypes(originalMethod);
        int defaultBitVecWidth = BitVecSmt.IsBitVec(overflowMode) ? 32 : 0;

        if (!InvariantContractHelper.TryAppendInvariantClauses(
            specFileName,
            originalMethod,
            invariants,
            constants,
            enumResolver,
            realIdentifiers,
            defaultBitVecWidth,
            bitVecWidths,
            preconditions,
            ignoredPosts,
            ignoredIssues,
            stringIdentifiers: stringIdentifiers))
        {
            return false;
        }

        HashSet<string> shadowedIdentifiers = ["result"];
        foreach (IParameterSymbol param in originalMethod.Parameters)
        {
            shadowedIdentifiers.Add(param.Name);
        }

        try
        {
            foreach (SpecContract contract in specFn.Contracts)
            {
                if (contract.Kind == SpecContractKind.Given)
                {
                    ContractExpr expr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
                    preconditions.Add(SmtEncoder.Encode(expr, enumResolver, realIdentifiers, defaultBitVecWidth, null, nullableUnderlyingTypes, bitVecWidths, stringIdentifiers: stringIdentifiers));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? BuildEquivalenceAssertion(ITypeSymbol returnType, LoweredValue origBody, LoweredValue mutBody)
    {
        if (origBody.Scalar is not null && mutBody.Scalar is not null)
        {
            return $"(= result {mutBody.Scalar})";
        }

        if (origBody.Fields.Count == 0 || origBody.Fields.Count != mutBody.Fields.Count)
        {
            return null;
        }

        if (NullableSmtHelper.IsProvableNullable(returnType)
            && origBody.Fields.Count == 2
            && origBody.Fields.ContainsKey("HasValue")
            && origBody.Fields.ContainsKey("Value")
            && mutBody.Fields.TryGetValue("HasValue", out string? mutHas)
            && mutBody.Fields.TryGetValue("Value", out string? mutVal))
        {
            return $"(and (= result.HasValue {mutHas}) (=> result.HasValue (= result.Value {mutVal})))";
        }

        var parts = new List<string>(origBody.Fields.Count);
        foreach (string key in origBody.Fields.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            if (!mutBody.Fields.TryGetValue(key, out string? mutField))
            {
                return null;
            }

            parts.Add($"(= result.{key} {mutField})");
        }

        return parts.Count == 1 ? parts[0] : $"(and {string.Join(" ", parts)})";
    }
}
