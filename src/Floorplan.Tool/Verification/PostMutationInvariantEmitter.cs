using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Emits post-mutation <c>## Invariants</c> proof obligations for mutated reference-type
/// and <c>ref</c>/<c>out</c> parameters at method exit paths.
/// </summary>
internal static class PostMutationInvariantEmitter
{
    public static void Emit(
        IMethodSymbol method,
        IReadOnlyDictionary<string, LoweredValue> finalEnv,
        LoweringContext context,
        string pathCondition)
    {
        if (context.Invariants is not { Count: > 0 } invariants)
        {
            return;
        }

        Func<string, long?> enumResolver = SmtQueryBuilder.BuildEnumResolver(method);
        HashSet<string> realIds = SmtQueryBuilder.CollectRealIdentifiers(method);
        HashSet<string> stringIds = SmtQueryBuilder.CollectStringIdentifiers(method);
        Dictionary<string, int> bvWidths = SmtQueryBuilder.CollectBitVecWidths(method, context.OverflowMode);
        int defaultBv = BitVecSmt.IsBitVec(context.OverflowMode) ? 32 : 0;
        IReadOnlyDictionary<string, ContractExpr> constants = context.Constants ?? new Dictionary<string, ContractExpr>(StringComparer.Ordinal);

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (!param.Type.IsReferenceType && param.RefKind is not (RefKind.Ref or RefKind.Out))
            {
                continue;
            }

            if (!finalEnv.TryGetValue(param.Name, out LoweredValue? finalVal) || finalVal.Fields.Count == 0)
            {
                continue;
            }

            bool mutated = finalVal.Fields.Any(kv => !string.Equals(kv.Value, $"{param.Name}.{kv.Key}", StringComparison.Ordinal));
            if (!mutated)
            {
                continue;
            }

            List<string> bindings = [.. finalVal.Fields
                .OrderBy(static kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"({param.Name}.{kv.Key} {kv.Value})")];
            string letPrefix = $"(let ({string.Join(' ', bindings)}) ";

            foreach (ResolvedInvariant inv in invariants)
            {
                if (!SymbolEqualityComparer.Default.Equals(inv.TargetType, param.Type))
                {
                    continue;
                }

                ContractExpr parsed = ContractExprParser.Parse(inv.Spec.Expression);
                ContractExpr qualified = ContractExprRewriter.ValidateAndQualifyInvariant(
                    parsed,
                    inv.TargetType.Name,
                    param.Name,
                    inv.FieldNames,
                    constants,
                    enumResolver);
                string encoded = SmtEncoder.Encode(qualified, enumResolver, realIds, defaultBv, null, null, bvWidths, null, stringIds);
                context.SafetyObligations.Add(new SafetyObligation(
                    $"Post-mutation invariant '{inv.Spec.Expression}' on '{param.Name}' ({inv.TargetType.Name})",
                    OverflowObligations.WrapWithPath(pathCondition, $"{letPrefix}{encoded})"),
                    context.ForeignAxioms.Count));
            }
        }
    }
}
