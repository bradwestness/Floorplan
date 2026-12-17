namespace Floorplan.Verification;

/// <summary>
/// Encodes <c>Nullable&lt;T&gt;</c> equality and inequality comparisons into SMT-LIB2.
/// </summary>
internal static class SmtNullableEncoder
{
    public static string? TryEncodeEquality(
        BinaryContractExpr binary,
        IReadOnlyDictionary<string, string>? nullableUnderlyingTypes)
    {
        bool leftIsNull = binary.Left is NullLiteralExpr;
        bool rightIsNull = binary.Right is NullLiteralExpr;
        bool leftIsNullable = TryGetNullable(binary.Left, nullableUnderlyingTypes, out string leftName, out string leftType);
        bool rightIsNullable = TryGetNullable(binary.Right, nullableUnderlyingTypes, out string rightName, out string rightType);

        if (!leftIsNull && !rightIsNull && !leftIsNullable && !rightIsNullable)
        {
            return null;
        }

        if (binary.Operator is not (ContractBinaryOp.Equal or ContractBinaryOp.NotEqual))
        {
            throw new NotSupportedException(
                $"Operator '{binary.Operator}' is not supported directly on 'null' or Nullable<T>; use '.HasValue' and '.Value'.");
        }

        bool isEq = binary.Operator == ContractBinaryOp.Equal;
        if (leftIsNull && rightIsNull)
        {
            return isEq ? "true" : "false";
        }

        if (leftIsNullable && rightIsNull)
        {
            return isEq ? $"(not {leftName}.HasValue)" : $"{leftName}.HasValue";
        }

        if (rightIsNullable && leftIsNull)
        {
            return isEq ? $"(not {rightName}.HasValue)" : $"{rightName}.HasValue";
        }

        if (leftIsNullable && rightIsNullable && string.Equals(leftType, rightType, StringComparison.Ordinal))
        {
            string eq = $"(or (and (not {leftName}.HasValue) (not {rightName}.HasValue)) (and {leftName}.HasValue {rightName}.HasValue (= {leftName}.Value {rightName}.Value)))";
            return isEq ? eq : $"(not {eq})";
        }

        throw new NotSupportedException(
            "Nullable<T> equality only supports comparing against 'null' or another Nullable<T> of the same underlying type; use '.HasValue' and '.Value' for scalar comparisons.");
    }

    private static bool TryGetNullable(
        ContractExpr expr,
        IReadOnlyDictionary<string, string>? nullableUnderlyingTypes,
        out string name,
        out string underlyingType)
    {
        if (expr is IdentifierExpr id
            && nullableUnderlyingTypes is not null
            && nullableUnderlyingTypes.TryGetValue(id.Name, out string? found))
        {
            name = id.Name;
            underlyingType = found;
            return true;
        }

        name = string.Empty;
        underlyingType = string.Empty;
        return false;
    }
}
