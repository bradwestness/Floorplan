using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Checks spec-to-C# signature parity and discharges <c>*.cs.v.md</c> contract and checked-overflow obligations via Z3.
/// </summary>
internal static class ContractProver
{
    public static bool CheckSignatureParity(
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol method,
        List<VerifyIssue> issues)
    {
        if (method.Parameters.Length != specFn.Parameters.Count)
        {
            issues.Add(new VerifyIssue(
                "signature",
                specFileName,
                specFn.Name,
                $"Arity mismatch for '{specFn.Name}': spec declares {specFn.Parameters.Count} parameter(s), C# has {method.Parameters.Length}."));
            return false;
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            if (!string.Equals(method.Parameters[i].Name, specFn.Parameters[i].Name, StringComparison.Ordinal))
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    specFileName,
                    specFn.Name,
                    $"Parameter {i + 1} mismatch: spec names it '{specFn.Parameters[i].Name}', C# names it '{method.Parameters[i].Name}'."));
                return false;
            }
        }

        return true;
    }

    public static int ProveContracts(
        Compilation compilation,
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol method,
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int cachedCount,
        IReadOnlyDictionary<string, ContractExpr>? constants = null,
        IReadOnlyList<ResolvedInvariant>? invariants = null)
    {
        IReadOnlyDictionary<string, ContractExpr> effectiveConstants = constants ?? new Dictionary<string, ContractExpr>(StringComparer.Ordinal);
        IReadOnlyList<ResolvedInvariant> effectiveInvariants = invariants ?? [];

        IOperation? bodyOp = model.GetOperation(syntax);
        if (specFn.Contracts.Count == 0
            && overflowMode == OverflowMode.Unbounded
            && !InvariantContractHelper.HasReturnInvariant(method.ReturnType, effectiveInvariants)
            && !UsesNullableValueType(method, bodyOp))
        {
            return 0;
        }

        if (bodyOp is null)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, $"Unable to inspect Roslyn IOperation tree for '{specFn.Name}'."));
            return 0;
        }

        var context = new LoweringContext(compilation, overflowMode);
        LoweredValue loweredBody;
        try
        {
            loweredBody = CSharpBodyLowerer.LowerMethodBody(method, bodyOp, context);
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, ex.Message));
            return 0;
        }

        List<string> preconditions = [];
        List<string> postconditions = [];
        Func<string, long?> enumResolver = SmtQueryBuilder.BuildEnumResolver(method);
        HashSet<string> realIdentifiers = SmtQueryBuilder.CollectRealIdentifiers(method);
        HashSet<string> bitVecIdentifiers = SmtQueryBuilder.CollectBitVecIdentifiers(method, overflowMode);
        Dictionary<string, string> nullableUnderlyingTypes = SmtQueryBuilder.CollectNullableUnderlyingTypes(method);
        int bitVecWidth = BitVecSmt.GetBitWidth(overflowMode);

        if (!InvariantContractHelper.TryAppendInvariantClauses(
            specFileName,
            method,
            effectiveInvariants,
            effectiveConstants,
            enumResolver,
            realIdentifiers,
            bitVecWidth,
            bitVecIdentifiers,
            preconditions,
            postconditions,
            issues))
        {
            return 0;
        }

        HashSet<string> shadowedIdentifiers = ["result"];
        foreach (IParameterSymbol param in method.Parameters)
        {
            shadowedIdentifiers.Add(param.Name);
        }

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (!TryEncodeContract(specFileName, specFn.Name, contract, effectiveConstants, shadowedIdentifiers, enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes, preconditions, postconditions, issues))
            {
                return 0;
            }
        }

        int proved = 0;
        try
        {
            foreach (SafetyObligation safety in context.SafetyObligations)
            {
                string query = SmtQueryBuilder.BuildQuery(specFn, method, loweredBody, overflowMode, preconditions, safety.AssertionSmt);
                proved += EvaluateVerdict(solver.Check(query), specFileName, specFn.Name, safety.Description, issues, ref cachedCount);
            }

            foreach (string postcondition in postconditions)
            {
                string query = SmtQueryBuilder.BuildQuery(specFn, method, loweredBody, overflowMode, preconditions, postcondition);
                proved += EvaluateVerdict(solver.Check(query), specFileName, specFn.Name, $"postcondition: {postcondition}", issues, ref cachedCount);
            }
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, ex.Message));
            return 0;
        }

        return proved;
    }

    private static int EvaluateVerdict(
        Z3Verdict verdict,
        string specFileName,
        string fnName,
        string label,
        List<VerifyIssue> issues,
        ref int cachedCount)
    {
        if (verdict.Status == Z3Status.Proved)
        {
            if (verdict.FromCache)
            {
                cachedCount++;
            }

            return 1;
        }

        if (verdict.Status == Z3Status.Counterexample)
        {
            issues.Add(new VerifyIssue(
                "proof",
                specFileName,
                fnName,
                $"Z3 found a counterexample violating {label}",
                verdict.Counterexample));
            return 0;
        }

        issues.Add(new VerifyIssue("proof", specFileName, fnName, $"Z3 returned unknown for {label}: {verdict.RawOutput}"));
        return 0;
    }

    private static bool TryEncodeContract(
        string specFileName,
        string fnName,
        SpecContract contract,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlySet<string> shadowedIdentifiers,
        Func<string, long?> enumResolver,
        HashSet<string> realIdentifiers,
        int bitVecWidth,
        HashSet<string> bitVecIdentifiers,
        Dictionary<string, string> nullableUnderlyingTypes,
        List<string> preconditions,
        List<string> postconditions,
        List<VerifyIssue> issues)
    {
        try
        {
            if (contract.Kind == SpecContractKind.Given)
            {
                ContractExpr expr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
                preconditions.Add(SmtEncoder.Encode(expr, enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes));
                return true;
            }

            if (contract.Kind == SpecContractKind.Returns)
            {
                ContractExpr expr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
                postconditions.Add(SmtEncoder.Encode(expr, enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes));
                return true;
            }

            ContractExpr condExpr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Condition ?? "true"), constants, shadowedIdentifiers);
            ContractExpr postExpr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
            string condSmt = SmtEncoder.Encode(condExpr, enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes);
            string postSmt = SmtEncoder.Encode(postExpr, enumResolver, realIdentifiers, bitVecWidth, bitVecIdentifiers, nullableUnderlyingTypes);
            postconditions.Add($"(=> {condSmt} {postSmt})");
            return true;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            issues.Add(new VerifyIssue("contract", specFileName, fnName, ex.Message));
            return false;
        }
    }

    private static bool UsesNullableValueType(IMethodSymbol method, IOperation? bodyOp)
    {
        if (NullableSmtHelper.IsAnyNullableType(method.ReturnType)
            || method.Parameters.Any(static p => NullableSmtHelper.IsAnyNullableType(p.Type)))
        {
            return true;
        }

        if (bodyOp is null)
        {
            return false;
        }

        foreach (IOperation op in bodyOp.DescendantsAndSelf())
        {
            if (NullableSmtHelper.IsAnyNullableType(op.Type))
            {
                return true;
            }
        }

        return false;
    }
}
