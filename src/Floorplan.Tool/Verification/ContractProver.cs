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
        IReadOnlyList<ResolvedInvariant>? invariants = null,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs = null,
        IReadOnlySet<string>? violatedTrees = null,
        IReadOnlySet<string>? rejectedSpecPaths = null,
        IReadOnlyList<VerifiedForeignImport>? foreignImports = null)
    {
        IReadOnlyDictionary<string, ContractExpr> effectiveConstants = constants ?? new Dictionary<string, ContractExpr>(StringComparer.Ordinal);
        IReadOnlyList<ResolvedInvariant> effectiveInvariants = invariants ?? [];

        IOperation? bodyOp = model.GetOperation(syntax);
        if (specFn.Contracts.Count == 0
            && overflowMode == OverflowMode.Unbounded
            && !InvariantContractHelper.HasApplicableInvariant(method, effectiveInvariants)
            && !UsesNullableValueType(method, bodyOp)
            && !CallsFloorplanSpec(bodyOp, foreignImports is { Count: > 0 }))
        {
            return 0;
        }

        if (bodyOp is null)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, $"Unable to inspect Roslyn IOperation tree for '{specFn.Name}'."));
            return 0;
        }

        LoweringContext context = new LoweringContext(
            compilation,
            overflowMode,
            workspaceSpecs,
            violatedTrees,
            rejectedSpecPaths,
            method.ContainingType)
            .WithProofScope(effectiveInvariants, effectiveConstants, foreignImports);
        context.ActiveCallStack.Add(method.OriginalDefinition);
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

        if (!ContractEncoderHelper.TryEncodeAll(
            specFileName,
            specFn,
            method,
            overflowMode,
            effectiveConstants,
            effectiveInvariants,
            context.SafetyObligations,
            out List<string> preconditions,
            out List<string> postconditions,
            issues))
        {
            return 0;
        }

        int proved = 0;
        try
        {
            foreach (SafetyObligation safety in context.SafetyObligations)
            {
                if (SmtStringHelper.IsDischargedBmpObligation(safety.AssertionSmt, preconditions))
                {
                    proved++;
                    continue;
                }

                string query = SmtQueryBuilder.BuildQuery(
                    specFn,
                    method,
                    loweredBody,
                    overflowMode,
                    preconditions,
                    safety.AssertionSmt,
                    context,
                    safety.AvailableAxiomCount);
                proved += EvaluateVerdict(solver.Check(query), specFileName, specFn.Name, safety.Description, issues, ref cachedCount);
            }

            foreach (string postcondition in postconditions)
            {
                string query = SmtQueryBuilder.BuildQuery(
                    specFn,
                    method,
                    loweredBody,
                    overflowMode,
                    preconditions,
                    postcondition,
                    context);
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

        issues.Add(new VerifyIssue("proof", specFileName, fnName, $"Z3 returned unknown for {label}: {verdict.RawOutput}", IsInconclusive: true));
        return 0;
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

    private static bool CallsFloorplanSpec(IOperation? bodyOp, bool hasForeignImports)
    {
        if (bodyOp is null)
        {
            return false;
        }

        foreach (IOperation op in bodyOp.DescendantsAndSelf())
        {
            if (op is IInvocationOperation inv
                && inv.TargetMethod.IsStatic
                && (hasForeignImports || CoreDiscovery.IsPureFloorplanSpecType(inv.TargetMethod.ContainingType)))
            {
                return true;
            }
        }

        return false;
    }
}
