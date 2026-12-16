using System.Globalization;

namespace Floorplan.Verification;

/// <summary>
/// Encodes <see cref="ContractExpr"/> AST nodes and C# truncating integer arithmetic helpers into SMT-LIB2.
/// </summary>
public static class SmtEncoder
{
    /// <summary>
    /// Standard SMT-LIB2 helper definitions matching C# truncating signed integer division and remainder.
    /// </summary>
    public const string CSharpArithmeticPrelude = """
        (define-fun fp_div ((a Int) (b Int)) Int
          (ite (>= a 0)
               (ite (>= b 0) (div a b) (- (div a (- b))))
               (ite (>= b 0) (- (div (- a) b)) (div (- a) (- b)))))
        (define-fun fp_rem ((a Int) (b Int)) Int
          (- a (* b (fp_div a b))))
        """;

    /// <summary>
    /// Maps a Floorplan spec or C# type name to its SMT-LIB2 sort (<c>Int</c> or <c>Bool</c>).
    /// </summary>
    /// <param name="typeName">Logical or C# type name.</param>
    /// <returns>The SMT-LIB2 sort string.</returns>
    /// <exception cref="NotSupportedException">Thrown when the type is not yet supported by the SMT encoder.</exception>
    public static string MapSort(string typeName)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        return typeName.Trim() switch
        {
            "bool" or "Boolean" or "System.Boolean" => "Bool",
            "int" or "long" or "short" or "sbyte" or "byte" or "uint" or "ulong" or "ushort"
                or "Int32" or "Int64" or "System.Int32" or "System.Int64" => "Int",
            _ => throw new NotSupportedException($"Type '{typeName}' is not yet supported by the Floorplan SMT encoder."),
        };
    }

    /// <summary>
    /// Encodes a <see cref="ContractExpr"/> as an SMT-LIB2 s-expression.
    /// </summary>
    /// <param name="expr">Contract expression AST.</param>
    /// <returns>Valid SMT-LIB2 expression text.</returns>
    public static string Encode(ContractExpr expr)
    {
        ArgumentNullException.ThrowIfNull(expr);
        return expr switch
        {
            IntLiteralExpr intLit => FormatInt(intLit.Value),
            BoolLiteralExpr boolLit => boolLit.Value ? "true" : "false",
            IdentifierExpr id => id.Name,
            UnaryContractExpr unary => EncodeUnary(unary),
            BinaryContractExpr binary => EncodeBinary(binary),
            _ => throw new NotSupportedException($"Unsupported contract expression node '{expr.GetType().Name}'."),
        };
    }

    /// <summary>
    /// Formats a signed 64-bit integer as a valid SMT-LIB2 integer term.
    /// </summary>
    /// <param name="value">Integer value.</param>
    /// <returns>SMT-LIB2 literal (using unary <c>(- n)</c> for negative values).</returns>
    public static string FormatInt(long value)
    {
        if (value < 0)
        {
            string magnitude = value == long.MinValue
                ? "9223372036854775808"
                : (-value).ToString(CultureInfo.InvariantCulture);
            return $"(- {magnitude})";
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string EncodeUnary(UnaryContractExpr unary)
    {
        string inner = Encode(unary.Operand);
        return unary.Operator switch
        {
            ContractUnaryOp.Negate => $"(- {inner})",
            ContractUnaryOp.Not => $"(not {inner})",
            _ => throw new NotSupportedException($"Unsupported unary operator '{unary.Operator}'."),
        };
    }

    private static string EncodeBinary(BinaryContractExpr binary)
    {
        string left = Encode(binary.Left);
        string right = Encode(binary.Right);

        return binary.Operator switch
        {
            ContractBinaryOp.Add => $"(+ {left} {right})",
            ContractBinaryOp.Subtract => $"(- {left} {right})",
            ContractBinaryOp.Multiply => $"(* {left} {right})",
            ContractBinaryOp.Divide => $"(fp_div {left} {right})",
            ContractBinaryOp.Modulo => $"(fp_rem {left} {right})",
            ContractBinaryOp.Equal => $"(= {left} {right})",
            ContractBinaryOp.NotEqual => $"(not (= {left} {right}))",
            ContractBinaryOp.LessThan => $"(< {left} {right})",
            ContractBinaryOp.LessOrEqual => $"(<= {left} {right})",
            ContractBinaryOp.GreaterThan => $"(> {left} {right})",
            ContractBinaryOp.GreaterOrEqual => $"(>= {left} {right})",
            ContractBinaryOp.And => $"(and {left} {right})",
            ContractBinaryOp.Or => $"(or {left} {right})",
            ContractBinaryOp.Implies => $"(=> {left} {right})",
            _ => throw new NotSupportedException($"Unsupported binary operator '{binary.Operator}'."),
        };
    }
}
