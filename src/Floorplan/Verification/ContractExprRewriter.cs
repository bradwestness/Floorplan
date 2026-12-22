using Floorplan.Spec;

namespace Floorplan.Verification;

/// <summary>
/// Rewrites parsed <see cref="ContractExpr"/> ASTs to substitute <c>## Constants</c> literals
/// and strictly validate &amp; qualify struct field identifiers inside <c>## Invariants</c> predicates.
/// </summary>
public static class ContractExprRewriter
{
    /// <summary>
    /// Parses a list of <see cref="SpecConstant"/> declarations into literal <see cref="ContractExpr"/> values.
    /// </summary>
    /// <param name="constants">Declared module constants.</param>
    /// <returns>Map from constant identifier to parsed literal expression.</returns>
    /// <exception cref="FormatException">Thrown when a constant value is not a valid literal expression.</exception>
    public static Dictionary<string, ContractExpr> ParseConstants(IReadOnlyList<SpecConstant> constants)
    {
        ArgumentNullException.ThrowIfNull(constants);
        var map = new Dictionary<string, ContractExpr>(StringComparer.Ordinal);
        foreach (SpecConstant constant in constants)
        {
            if (string.Equals(constant.Name, "result", StringComparison.Ordinal))
            {
                throw new FormatException($"Constant on line {constant.LineNumber} cannot be named 'result'.");
            }

            ContractExpr expr = ContractExprParser.Parse(constant.RawValue);
            if (!IsConstantLiteral(expr))
            {
                throw new FormatException(
                    $"Constant '{constant.Name}' on line {constant.LineNumber} must evaluate to a literal value (got '{constant.RawValue}').");
            }

            map[constant.Name] = expr;
        }

        return map;
    }

    /// <summary>
    /// Substitutes any <see cref="IdentifierExpr"/> matching a key in <paramref name="constants"/>,
    /// skipping any identifier present in <paramref name="shadowedIdentifiers"/> (such as method
    /// parameters, struct fields, or <c>result</c>).
    /// </summary>
    public static ContractExpr SubstituteConstants(
        ContractExpr expr,
        IReadOnlyDictionary<string, ContractExpr> constants,
        IReadOnlySet<string>? shadowedIdentifiers = null)
    {
        ArgumentNullException.ThrowIfNull(expr);
        ArgumentNullException.ThrowIfNull(constants);
        if (constants.Count == 0)
        {
            return expr;
        }

        return Rewrite(expr, id =>
            (shadowedIdentifiers is null || !shadowedIdentifiers.Contains(id.Name))
            && constants.TryGetValue(id.Name, out ContractExpr? replacement)
                ? replacement
                : id);
    }

    /// <summary>
    /// Qualifies struct field identifiers inside a <c>## Invariants</c> expression with <paramref name="prefix"/>
    /// (for example, <c>Value</c> becomes <c>c.Value</c> or <c>result.Value</c>), substitutes non-field
    /// <paramref name="constants"/>, and rejects any unknown identifier to prevent vacuous proofs.
    /// </summary>
    public static ContractExpr ValidateAndQualifyInvariant(
        ContractExpr expr,
        string typeName,
        string prefix,
        IReadOnlySet<string> fieldNames,
        IReadOnlyDictionary<string, ContractExpr> constants,
        Func<string, long?>? enumResolver = null)
    {
        ArgumentNullException.ThrowIfNull(expr);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(fieldNames);
        ArgumentNullException.ThrowIfNull(constants);

        if (fieldNames.Count == 0)
        {
            throw new FormatException($"Invariant target struct '{typeName}' declares no provable scalar fields.");
        }

        return Rewrite(expr, id =>
        {
            if (fieldNames.Contains(id.Name))
            {
                return new IdentifierExpr($"{prefix}.{id.Name}");
            }

            if (constants.TryGetValue(id.Name, out ContractExpr? constantValue))
            {
                return constantValue;
            }

            if (enumResolver is not null && enumResolver(id.Name).HasValue)
            {
                return id;
            }

            throw new FormatException(
                $"Invariant on '{typeName}' references unknown identifier '{id.Name}' (expected one of: {string.Join(", ", fieldNames.OrderBy(static f => f, StringComparer.Ordinal))}).");
        });
    }

    private static ContractExpr Rewrite(ContractExpr expr, Func<IdentifierExpr, ContractExpr> mapIdentifier)
    {
        return expr switch
        {
            IdentifierExpr id => mapIdentifier(id),
            UnaryContractExpr unary => new UnaryContractExpr(unary.Operator, Rewrite(unary.Operand, mapIdentifier)),
            BinaryContractExpr binary => new BinaryContractExpr(
                binary.Operator,
                Rewrite(binary.Left, mapIdentifier),
                Rewrite(binary.Right, mapIdentifier)),
            CallContractExpr call => RewriteCall(call, mapIdentifier),
            _ => expr,
        };
    }

    private static CallContractExpr RewriteCall(CallContractExpr call, Func<IdentifierExpr, ContractExpr> mapIdentifier)
    {
        if (call.Name is "forall" or "exists" or "count"
            && call.Arguments.Count == 4
            && call.Arguments[0] is IdentifierExpr binder)
        {
            ContractExpr lo = Rewrite(call.Arguments[1], mapIdentifier);
            ContractExpr hi = Rewrite(call.Arguments[2], mapIdentifier);
            ContractExpr body = Rewrite(call.Arguments[3], id =>
                string.Equals(id.Name, binder.Name, StringComparison.Ordinal) ? id : mapIdentifier(id));
            return new CallContractExpr(call.Name, [binder, lo, hi, body]);
        }

        return new CallContractExpr(
            call.Name,
            call.Arguments.Select(arg => Rewrite(arg, mapIdentifier)).ToList());
    }

    private static bool IsConstantLiteral(ContractExpr expr)
    {
        return expr is IntLiteralExpr or HexLiteralExpr or DecimalLiteralExpr or BoolLiteralExpr or StringLiteralExpr or CharLiteralExpr
            || expr is UnaryContractExpr { Operator: ContractUnaryOp.Negate, Operand: IntLiteralExpr or DecimalLiteralExpr };
    }
}
