using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Encodes <see cref="SpecFunction"/> contracts and type-bound invariants into SMT-LIB2
/// preconditions, postconditions, and UTF-16 BMP-only length equivalence obligations.
/// </summary>
internal static class ContractEncoderHelper
{
    public static bool TryEncodeAll(
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol method,
        OverflowMode overflowMode,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlyList<ResolvedInvariant> invariants,
        List<SafetyObligation> safetyObligations,
        out List<string> preconditions,
        out List<string> postconditions,
        List<VerifyIssue> issues)
    {
        preconditions = [];
        postconditions = [];
        var stringLengthOperands = new HashSet<string>(StringComparer.Ordinal);
        Func<string, long?> enumResolver = SmtQueryBuilder.BuildEnumResolver(method);
        HashSet<string> realIdentifiers = SmtQueryBuilder.CollectRealIdentifiers(method);
        HashSet<string> stringIdentifiers = SmtQueryBuilder.CollectStringIdentifiers(method);
        Dictionary<string, int> bitVecWidths = SmtQueryBuilder.CollectBitVecWidths(method, overflowMode);
        Dictionary<string, string> nullableUnderlyingTypes = SmtQueryBuilder.CollectNullableUnderlyingTypes(method);
        int defaultBitVecWidth = BitVecSmt.IsBitVec(overflowMode) ? 32 : 0;

        if (!InvariantContractHelper.TryAppendInvariantClauses(
            specFileName,
            method,
            invariants,
            constants,
            enumResolver,
            realIdentifiers,
            defaultBitVecWidth,
            bitVecWidths,
            preconditions,
            postconditions,
            issues,
            stringLengthOperands,
            stringIdentifiers))
        {
            return false;
        }

        HashSet<string> shadowedIdentifiers = ["result"];
        foreach (IParameterSymbol param in method.Parameters)
        {
            shadowedIdentifiers.Add(param.Name);
        }

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (!TryEncodeContract(
                specFileName,
                specFn.Name,
                contract,
                constants,
                shadowedIdentifiers,
                enumResolver,
                realIdentifiers,
                defaultBitVecWidth,
                bitVecWidths,
                nullableUnderlyingTypes,
                stringLengthOperands,
                stringIdentifiers,
                preconditions,
                postconditions,
                issues))
            {
                return false;
            }
        }

        foreach (string strOp in stringLengthOperands.OrderBy(static s => s, StringComparer.Ordinal))
        {
            safetyObligations.Add(new SafetyObligation(
                $"UTF-16 / Unicode scalar length equivalence (BMP-only) for 'len({strOp})'",
                SmtStringHelper.BuildBmpOnlyAssertion(strOp)));
        }

        return true;
    }

    private static bool TryEncodeContract(
        string specFileName,
        string fnName,
        SpecContract contract,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlySet<string> shadowedIdentifiers,
        Func<string, long?> enumResolver,
        HashSet<string> realIdentifiers,
        int defaultBitVecWidth,
        IReadOnlyDictionary<string, int> bitVecWidths,
        Dictionary<string, string> nullableUnderlyingTypes,
        ICollection<string> stringLengthOperands,
        IReadOnlySet<string> stringIdentifiers,
        List<string> preconditions,
        List<string> postconditions,
        List<VerifyIssue> issues)
    {
        try
        {
            if (contract.Kind == SpecContractKind.Given)
            {
                ContractExpr expr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
                preconditions.Add(SmtEncoder.Encode(expr, enumResolver, realIdentifiers, defaultBitVecWidth, null, nullableUnderlyingTypes, bitVecWidths, stringLengthOperands, stringIdentifiers));
                return true;
            }

            if (contract.Kind == SpecContractKind.Returns)
            {
                ContractExpr expr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
                postconditions.Add(SmtEncoder.Encode(expr, enumResolver, realIdentifiers, defaultBitVecWidth, null, nullableUnderlyingTypes, bitVecWidths, stringLengthOperands, stringIdentifiers));
                return true;
            }

            ContractExpr condExpr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Condition ?? "true"), constants, shadowedIdentifiers);
            ContractExpr postExpr = ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse(contract.Expression), constants, shadowedIdentifiers);
            string condSmt = SmtEncoder.Encode(condExpr, enumResolver, realIdentifiers, defaultBitVecWidth, null, nullableUnderlyingTypes, bitVecWidths, stringLengthOperands, stringIdentifiers);
            string postSmt = SmtEncoder.Encode(postExpr, enumResolver, realIdentifiers, defaultBitVecWidth, null, nullableUnderlyingTypes, bitVecWidths, stringLengthOperands, stringIdentifiers);
            postconditions.Add($"(=> {condSmt} {postSmt})");
            return true;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            issues.Add(new VerifyIssue("contract", specFileName, fnName, ex.Message));
            return false;
        }
    }
}
