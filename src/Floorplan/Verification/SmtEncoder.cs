using System.Globalization;
using System.Text;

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
    /// Maps a Floorplan spec or C# type name to its SMT-LIB2 sort (<c>Int</c>, <c>Bool</c>, or <c>String</c>).
    /// </summary>
    /// <param name="typeName">Logical or C# type name.</param>
    /// <returns>The SMT-LIB2 sort string.</returns>
    /// <exception cref="NotSupportedException">Thrown when the type is not yet supported by the SMT encoder.</exception>
    public static string MapSort(string typeName)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        string sort = SmtSortRules.MapTypeNameToSort(typeName.Trim());
        if (sort.Length == 0)
        {
            throw new NotSupportedException($"Type '{typeName}' is not yet supported by the Floorplan SMT encoder.");
        }

        return sort;
    }

    /// <summary>
    /// Encodes a <see cref="ContractExpr"/> as an SMT-LIB2 s-expression.
    /// </summary>
    /// <param name="expr">Contract expression AST.</param>
    /// <param name="enumResolver">Optional resolver mapping <c>EnumType.Member</c> names to integer values.</param>
    /// <param name="realIdentifiers">Optional set of identifier names whose SMT sort is <c>Real</c> (<c>decimal</c>).</param>
    /// <returns>Valid SMT-LIB2 expression text.</returns>
    public static string Encode(
        ContractExpr expr,
        Func<string, long?>? enumResolver = null,
        IReadOnlySet<string>? realIdentifiers = null)
    {
        ArgumentNullException.ThrowIfNull(expr);
        return expr switch
        {
            IntLiteralExpr intLit => FormatInt(intLit.Value),
            DecimalLiteralExpr decLit => FormatDecimal(decLit.Value),
            BoolLiteralExpr boolLit => boolLit.Value ? "true" : "false",
            StringLiteralExpr strLit => FormatString(strLit.Value),
            IdentifierExpr id => EncodeIdentifier(id.Name, enumResolver),
            CallContractExpr call => EncodeCall(call, enumResolver, realIdentifiers),
            UnaryContractExpr unary => EncodeUnary(unary, enumResolver, realIdentifiers),
            BinaryContractExpr binary => EncodeBinary(binary, enumResolver, realIdentifiers),
            _ => throw new NotSupportedException($"Unsupported contract expression node '{expr.GetType().Name}'."),
        };
    }

    /// <summary>
    /// Formats a C# <see cref="decimal"/> as an exact SMT-LIB2 <c>Real</c> decimal literal.
    /// </summary>
    /// <param name="value">Decimal value.</param>
    /// <returns>Exact SMT-LIB2 <c>Real</c> literal (e.g. <c>19.99</c> or <c>(- 0.05)</c>).</returns>
    public static string FormatDecimal(decimal value)
    {
        bool negative = value < 0m;
        decimal abs = negative ? -value : value;
        string raw = abs.ToString(CultureInfo.InvariantCulture);
        if (!raw.Contains('.', StringComparison.Ordinal))
        {
            raw += ".0";
        }

        return negative ? $"(- {raw})" : raw;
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

    /// <summary>
    /// Formats a C# string as a valid SMT-LIB2 string literal (escaping quotes as <c>""</c>).
    /// </summary>
    /// <param name="value">String literal value.</param>
    /// <returns>SMT-LIB2 quoted string literal.</returns>
    public static string FormatString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char ch in value)
        {
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else if (ch is < ' ' or > '~')
            {
                sb.Append("\\u{").Append(((int)ch).ToString("x", CultureInfo.InvariantCulture)).Append('}');
            }
            else
            {
                sb.Append(ch);
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static string EncodeIdentifier(string name, Func<string, long?>? enumResolver)
    {
        if (enumResolver is not null && enumResolver(name) is long enumValue)
        {
            return FormatInt(enumValue);
        }

        return name;
    }

    private static string EncodeCall(
        CallContractExpr call,
        Func<string, long?>? enumResolver,
        IReadOnlySet<string>? realIdentifiers)
    {
        return (call.Name, call.Arguments.Count) switch
        {
            ("len", 1) => $"(str.len {Encode(call.Arguments[0], enumResolver, realIdentifiers)})",
            ("starts_with", 2) => $"(str.prefixof {Encode(call.Arguments[1], enumResolver, realIdentifiers)} {Encode(call.Arguments[0], enumResolver, realIdentifiers)})",
            ("ends_with", 2) => $"(str.suffixof {Encode(call.Arguments[1], enumResolver, realIdentifiers)} {Encode(call.Arguments[0], enumResolver, realIdentifiers)})",
            ("contains", 2) => $"(str.contains {Encode(call.Arguments[0], enumResolver, realIdentifiers)} {Encode(call.Arguments[1], enumResolver, realIdentifiers)})",
            _ => throw new NotSupportedException($"Unsupported contract function '{call.Name}/{call.Arguments.Count}'."),
        };
    }

    private static string EncodeUnary(
        UnaryContractExpr unary,
        Func<string, long?>? enumResolver,
        IReadOnlySet<string>? realIdentifiers)
    {
        string inner = Encode(unary.Operand, enumResolver, realIdentifiers);
        string opName = SmtSortRules.UnaryOperatorSymbol(unary.Operator);
        return $"({opName} {inner})";
    }

    private static string EncodeBinary(
        BinaryContractExpr binary,
        Func<string, long?>? enumResolver,
        IReadOnlySet<string>? realIdentifiers)
    {
        bool leftIsReal = IsRealExpr(binary.Left, realIdentifiers);
        bool rightIsReal = IsRealExpr(binary.Right, realIdentifiers);
        bool useReal = leftIsReal || rightIsReal;

        string left = Encode(binary.Left, enumResolver, realIdentifiers);
        string right = Encode(binary.Right, enumResolver, realIdentifiers);

        if (useReal && !leftIsReal)
        {
            left = $"(to_real {left})";
        }

        if (useReal && !rightIsReal)
        {
            right = $"(to_real {right})";
        }

        if (binary.Operator == ContractBinaryOp.NotEqual)
        {
            return $"(not (= {left} {right}))";
        }

        if (binary.Operator == ContractBinaryOp.Divide && useReal)
        {
            return $"(/ {left} {right})";
        }

        string opName = SmtSortRules.BinaryOperatorSymbol(binary.Operator);
        return $"({opName} {left} {right})";
    }

    private static bool IsRealExpr(ContractExpr expr, IReadOnlySet<string>? realIdentifiers)
    {
        return expr switch
        {
            DecimalLiteralExpr => true,
            IdentifierExpr id => realIdentifiers is not null && realIdentifiers.Contains(id.Name),
            UnaryContractExpr { Operator: ContractUnaryOp.Negate } u => IsRealExpr(u.Operand, realIdentifiers),
            BinaryContractExpr
            {
                Operator: ContractBinaryOp.Add or ContractBinaryOp.Subtract or ContractBinaryOp.Multiply or ContractBinaryOp.Divide,
            } b => IsRealExpr(b.Left, realIdentifiers) || IsRealExpr(b.Right, realIdentifiers),
            _ => false,
        };
    }
}
