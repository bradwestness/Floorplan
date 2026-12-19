using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Propagates verified cross-profile foreign <c>## Imports</c> contracts (<c>Given</c>, <c>Returns</c>,
/// <c>When</c>) as assume-guarantee SMT axioms during Z3 verification of C# consumers.
/// </summary>
internal static class ForeignAxiomLowerer
{
    public static LoweredValue? TryLowerForeignCall(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (!target.IsStatic || target.ContainingType is null)
        {
            return null;
        }

        VerifiedForeignImport? foreignImport = ForeignFunctionMatcher.ResolveForeignImportOrThrow(target, context);
        if (foreignImport is null)
        {
            return null;
        }

        ForeignFunctionMatcher.CheckOverflowCompatibility(target, foreignImport.Spec, context.OverflowMode);
        SpecFunction specFn = ForeignFunctionMatcher.MatchForeignFunction(target, foreignImport.Spec, context.OverflowMode);
        ForeignFunctionMatcher.ValidatePortableReturnType(target, specFn, context.OverflowMode);

        List<(string ParamName, string ArgSmt)> loweredArgs = LowerArguments(invocation, specFn, lowerExpr);
        Dictionary<string, ContractExpr> constants = ParseForeignConstants(foreignImport.Spec, target);

        HashSet<string> realIds = ForeignFunctionMatcher.CollectForeignRealIds(target, specFn);
        HashSet<string> stringIds = ForeignFunctionMatcher.CollectForeignStringIds(target, specFn);
        Dictionary<string, int> bvWidths = ForeignFunctionMatcher.CollectForeignBitVecWidths(target, specFn, context.OverflowMode);
        int defaultBv = BitVecSmt.IsBitVec(context.OverflowMode) ? 32 : 0;

        int priorAxiomCount = context.ForeignAxioms.Count;
        EmitForeignGivenObligations(
            target,
            specFn,
            constants,
            loweredArgs,
            realIds,
            stringIds,
            bvWidths,
            defaultBv,
            context,
            pathCondition,
            priorAxiomCount);

        string resultSymbol = $"fp_foreign_{priorAxiomCount}";
        string resultSort = StructSmtHelper.ResolveScalarSort(target.ReturnType, specFn.ReturnType, context.OverflowMode);
        List<string> assertions = BuildForeignPostconditionAssertions(
            target,
            specFn,
            constants,
            loweredArgs,
            resultSymbol,
            realIds,
            stringIds,
            bvWidths,
            defaultBv,
            context,
            pathCondition);

        string fnKey = $"{foreignImport.ResolvedPath}::{specFn.Name}/{specFn.Parameters.Count}";
        List<string> argTerms = [.. loweredArgs.Select(static a => a.ArgSmt)];
        if (foreignImport.Spec.IsPure)
        {
            AddPureCongruenceAssertions(context.ForeignAxioms, fnKey, argTerms, resultSymbol, assertions);
        }

        context.ForeignAxioms.Add(new ForeignCallAxiom(
            resultSymbol,
            resultSort,
            fnKey,
            foreignImport.Spec.IsPure,
            argTerms,
            assertions));

        return LoweredValue.FromScalar(resultSymbol);
    }

    private static List<(string ParamName, string ArgSmt)> LowerArguments(
        IInvocationOperation invocation,
        SpecFunction specFn,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        var result = new List<(string ParamName, string ArgSmt)>(specFn.Parameters.Count);
        IArgumentOperation?[] ordered = new IArgumentOperation?[specFn.Parameters.Count];
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is not null && arg.Parameter.Ordinal < ordered.Length)
            {
                ordered[arg.Parameter.Ordinal] = arg;
            }
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            IArgumentOperation argOp = ordered[i]
                ?? throw new NotSupportedException($"Missing argument {i + 1} for foreign call '{specFn.Name}'.");
            result.Add((specFn.Parameters[i].Name, lowerExpr(argOp.Value).RequireScalar()));
        }

        return result;
    }

    private static void EmitForeignGivenObligations(
        IMethodSymbol target,
        SpecFunction specFn,
        Dictionary<string, ContractExpr> constants,
        List<(string ParamName, string ArgSmt)> loweredArgs,
        HashSet<string> realIds,
        HashSet<string> stringIds,
        Dictionary<string, int> bvWidths,
        int defaultBv,
        LoweringContext context,
        string pathCondition,
        int priorAxiomCount)
    {
        var shadowed = new HashSet<string>(specFn.Parameters.Select(static p => p.Name), StringComparer.Ordinal);
        string? letPrefix = loweredArgs.Count > 0
            ? $"(let ({string.Join(' ', loweredArgs.Select(static a => $"({a.ParamName} {a.ArgSmt})"))}) "
            : null;
        var lengthOperands = new SortedSet<string>(StringComparer.Ordinal);

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (contract.Kind != SpecContractKind.Given)
            {
                continue;
            }

            ContractExpr parsed = ParseAndSubstitute(contract.Expression, constants, shadowed, target);
            string encoded = SmtEncoder.Encode(parsed, null, realIds, defaultBv, null, null, bvWidths, lengthOperands, stringIds);
            string bound = letPrefix is not null ? $"{letPrefix}{encoded})" : encoded;
            context.SafetyObligations.Add(new SafetyObligation(
                $"Foreign precondition '{contract.Expression}' on '{target.ContainingType.Name}.{target.Name}'",
                OverflowObligations.WrapWithPath(pathCondition, bound),
                priorAxiomCount));
        }

        foreach (string operand in lengthOperands)
        {
            string bmp = SmtStringHelper.BuildBmpOnlyAssertion(operand);
            string boundBmp = letPrefix is not null ? $"{letPrefix}{bmp})" : bmp;
            context.SafetyObligations.Add(new SafetyObligation(
                $"UTF-16/BMP string length equivalence for '{operand}' in foreign call '{target.ContainingType.Name}.{target.Name}'",
                OverflowObligations.WrapWithPath(pathCondition, boundBmp),
                priorAxiomCount));
        }
    }

    private static List<string> BuildForeignPostconditionAssertions(
        IMethodSymbol target,
        SpecFunction specFn,
        Dictionary<string, ContractExpr> constants,
        List<(string ParamName, string ArgSmt)> loweredArgs,
        string resultSymbol,
        HashSet<string> realIds,
        HashSet<string> stringIds,
        Dictionary<string, int> bvWidths,
        int defaultBv,
        LoweringContext context,
        string pathCondition)
    {
        var assertions = new List<string>();
        if (context.OverflowMode == OverflowMode.Checked
            && OverflowObligations.BuildParameterBoundAssumption(resultSymbol, target.ReturnType) is string bound)
        {
            assertions.Add(bound);
        }

        var shadowed = new HashSet<string>(specFn.Parameters.Select(static p => p.Name), StringComparer.Ordinal) { "result" };
        List<string> bindings = [.. loweredArgs.Select(static a => $"({a.ParamName} {a.ArgSmt})"), $"(result {resultSymbol})"];
        string letPrefix = $"(let ({string.Join(' ', bindings)}) ";

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (contract.Kind == SpecContractKind.Given)
            {
                continue;
            }

            string formula;
            if (contract.Kind == SpecContractKind.Returns)
            {
                ContractExpr expr = ParseAndSubstitute(contract.Expression, constants, shadowed, target);
                formula = SmtEncoder.Encode(expr, null, realIds, defaultBv, null, null, bvWidths, null, stringIds);
            }
            else
            {
                ContractExpr cond = ParseAndSubstitute(contract.Condition ?? "true", constants, shadowed, target);
                ContractExpr post = ParseAndSubstitute(contract.Expression, constants, shadowed, target);
                string condSmt = SmtEncoder.Encode(cond, null, realIds, defaultBv, null, null, bvWidths, null, stringIds);
                string postSmt = SmtEncoder.Encode(post, null, realIds, defaultBv, null, null, bvWidths, null, stringIds);
                formula = $"(=> {condSmt} {postSmt})";
            }

            assertions.Add(OverflowObligations.WrapWithPath(pathCondition, $"{letPrefix}{formula})"));
        }

        return assertions;
    }

    private static void AddPureCongruenceAssertions(
        IReadOnlyList<ForeignCallAxiom> previousAxioms,
        string fnKey,
        List<string> argTerms,
        string resultSymbol,
        List<string> assertions)
    {
        foreach (ForeignCallAxiom prev in previousAxioms)
        {
            if (!prev.IsPure || !string.Equals(prev.FunctionKey, fnKey, StringComparison.Ordinal) || prev.ArgumentTerms.Count != argTerms.Count)
            {
                continue;
            }

            if (argTerms.Count == 0)
            {
                assertions.Add($"(= {resultSymbol} {prev.SymbolName})");
                continue;
            }

            List<string> eqs = [];
            for (int i = 0; i < argTerms.Count; i++)
            {
                eqs.Add($"(= {argTerms[i]} {prev.ArgumentTerms[i]})");
            }

            string premise = eqs.Count == 1 ? eqs[0] : $"(and {string.Join(' ', eqs)})";
            assertions.Add($"(=> {premise} (= {resultSymbol} {prev.SymbolName}))");
        }
    }

    private static Dictionary<string, ContractExpr> ParseForeignConstants(FloorplanSpec foreignSpec, IMethodSymbol target)
    {
        if (foreignSpec.Constants.Count == 0)
        {
            return [];
        }

        try
        {
            return ContractExprRewriter.ParseConstants(foreignSpec.Constants);
        }
        catch (FormatException ex)
        {
            throw new NotSupportedException(
                $"Unable to parse constants on foreign spec '{foreignSpec.Name}' for '{target.ContainingType.Name}.{target.Name}': {ex.Message}",
                ex);
        }
    }

    private static ContractExpr ParseAndSubstitute(
        string expression,
        Dictionary<string, ContractExpr> constants,
        HashSet<string> shadowed,
        IMethodSymbol target)
    {
        try
        {
            ContractExpr parsed = ContractExprParser.Parse(expression);
            return constants.Count > 0
                ? ContractExprRewriter.SubstituteConstants(parsed, constants, shadowed)
                : parsed;
        }
        catch (FormatException ex)
        {
            throw new NotSupportedException(
                $"Unable to parse foreign contract '{expression}' on '{target.ContainingType.Name}.{target.Name}': {ex.Message}",
                ex);
        }
    }
}
