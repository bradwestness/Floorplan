using System.Globalization;
using System.Text;
using Floorplan.Spec;

namespace Floorplan.Verification;

/// <summary>
/// Validates and lowers VerifiedMark Core v0.5 §6.3 bounded quantifiers (<c>forall</c>, <c>exists</c>),
/// bounded counts (<c>count</c>), collection element access (<c>load</c>, <c>load_u8</c>), and
/// multiset equivalence (<c>permutation</c>) into SMT-LIB2.
/// </summary>
public static class SmtQuantifierHelper
{
    private const int MaxUnrolledCountRange = 32;

    /// <summary>
    /// Recursive SMT-LIB2 helper defining bounded predicate counting over <c>(Array Int Bool)</c>.
    /// Appended conditionally when a verification query references <c>fp_count</c>.
    /// </summary>
    public const string CountFunctionPrelude = """
        (define-fun-rec fp_count ((p (Array Int Bool)) (lo Int) (hi Int)) Int
          (ite (>= lo hi) 0 (+ (ite (select p lo) 1 0) (fp_count p (+ lo 1) hi))))
        """;

    /// <summary>
    /// Validates arity and binder constraints for Core v0.5 quantifier and permutation primitives.
    /// </summary>
    /// <param name="name">Primitive function name.</param>
    /// <param name="arguments">Parsed argument expressions.</param>
    /// <exception cref="FormatException">Thrown when arity or binder constraints are violated.</exception>
    public static void ValidateCall(string name, IReadOnlyList<ContractExpr> arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);

        if (string.Equals(name, "permutation", StringComparison.Ordinal))
        {
            if (arguments.Count != 2)
            {
                throw new FormatException($"'permutation' requires exactly 2 arguments (got {arguments.Count}).");
            }

            return;
        }

        if (name is not ("forall" or "exists" or "count"))
        {
            return;
        }

        if (arguments.Count != 4)
        {
            throw new FormatException($"'{name}' requires exactly 4 arguments '(i, lo, hi, body)' (got {arguments.Count}).");
        }

        if (arguments[0] is not IdentifierExpr binder
            || !SpecParser.IsValidIdentifier(binder.Name)
            || string.Equals(binder.Name, "result", StringComparison.Ordinal))
        {
            throw new FormatException($"'{name}' first argument must be a simple identifier binder and cannot be 'result'.");
        }
    }

    internal static bool IsQuantifierOrCollectionPrimitive(string name)
    {
        return name is "forall" or "exists" or "count" or "permutation" or "load" or "load_u8";
    }

    internal static string EncodeCall(
        CallContractExpr call,
        Func<ContractExpr, string> encodeNormal,
        Func<ContractExpr, string, string> encodeWithBoundInt,
        Func<ContractExpr, string> encodeStringArg,
        ICollection<string>? stringLengthOperands,
        Func<ContractExpr, bool> isBmpLiteral)
    {
        if (call.Name is "load" or "load_u8")
        {
            if (call.Arguments.Count != 2)
            {
                throw new NotSupportedException($"'{call.Name}' requires exactly 2 arguments (got {call.Arguments.Count}).");
            }

            string seqSmt = encodeStringArg(call.Arguments[0]);
            string idxSmt = encodeNormal(call.Arguments[1]);
            if (stringLengthOperands is not null && !isBmpLiteral(call.Arguments[0]))
            {
                stringLengthOperands.Add(seqSmt);
            }

            return $"(str.to_code (str.at {seqSmt} {idxSmt}))";
        }

        if (string.Equals(call.Name, "permutation", StringComparison.Ordinal))
        {
            ValidateCall(call.Name, call.Arguments);
            string aSmt = encodeStringArg(call.Arguments[0]);
            string bSmt = encodeStringArg(call.Arguments[1]);
            if (stringLengthOperands is not null)
            {
                if (!isBmpLiteral(call.Arguments[0]))
                {
                    stringLengthOperands.Add(aSmt);
                }

                if (!isBmpLiteral(call.Arguments[1]))
                {
                    stringLengthOperands.Add(bSmt);
                }
            }

            return $"(and (= (str.len {aSmt}) (str.len {bSmt})) "
                + $"(forall ((|fp$v| Int)) (= "
                + $"(fp_count (lambda ((|fp$i| Int)) (= (str.to_code (str.at {aSmt} |fp$i|)) |fp$v|)) 0 (str.len {aSmt})) "
                + $"(fp_count (lambda ((|fp$j| Int)) (= (str.to_code (str.at {bSmt} |fp$j|)) |fp$v|)) 0 (str.len {bSmt})))))";
        }

        ValidateCall(call.Name, call.Arguments);
        string binderName = ((IdentifierExpr)call.Arguments[0]).Name;
        string loSmt = encodeNormal(call.Arguments[1]);
        string hiSmt = encodeNormal(call.Arguments[2]);

        if (string.Equals(call.Name, "forall", StringComparison.Ordinal))
        {
            string bodySmt = encodeWithBoundInt(call.Arguments[3], binderName);
            return $"(forall (({binderName} Int)) (=> (and (<= {loSmt} {binderName}) (< {binderName} {hiSmt})) {bodySmt}))";
        }

        if (string.Equals(call.Name, "exists", StringComparison.Ordinal))
        {
            string bodySmt = encodeWithBoundInt(call.Arguments[3], binderName);
            return $"(exists (({binderName} Int)) (and (<= {loSmt} {binderName}) (< {binderName} {hiSmt}) {bodySmt}))";
        }

        return EncodeCount(binderName, call.Arguments[1], call.Arguments[2], loSmt, hiSmt, call.Arguments[3], encodeNormal, encodeWithBoundInt);
    }

    private static string EncodeCount(
        string binderName,
        ContractExpr loExpr,
        ContractExpr hiExpr,
        string loSmt,
        string hiSmt,
        ContractExpr bodyExpr,
        Func<ContractExpr, string> encodeNormal,
        Func<ContractExpr, string, string> encodeWithBoundInt)
    {
        if (TryEvalConstantInt(loExpr, out long loVal) && TryEvalConstantInt(hiExpr, out long hiVal))
        {
            if (hiVal <= loVal)
            {
                return "0";
            }

            if (hiVal - loVal <= MaxUnrolledCountRange)
            {
                int count = checked((int)(hiVal - loVal));
                if (count == 1)
                {
                    ContractExpr instantiated = SubstituteBoundInt(bodyExpr, binderName, loVal);
                    return $"(ite {encodeNormal(instantiated)} 1 0)";
                }

                var sb = new StringBuilder("(+");
                for (long k = loVal; k < hiVal; k++)
                {
                    ContractExpr instantiated = SubstituteBoundInt(bodyExpr, binderName, k);
                    sb.Append(" (ite ").Append(encodeNormal(instantiated)).Append(" 1 0)");
                }

                sb.Append(')');
                return sb.ToString();
            }
        }

        string bodySmt = encodeWithBoundInt(bodyExpr, binderName);
        return $"(fp_count (lambda (({binderName} Int)) {bodySmt}) {loSmt} {hiSmt})";
    }

    private static bool TryEvalConstantInt(ContractExpr expr, out long value)
    {
        switch (expr)
        {
            case IntLiteralExpr lit:
                value = lit.Value;
                return true;
            case UnaryContractExpr { Operator: ContractUnaryOp.Negate } u
                when TryEvalConstantInt(u.Operand, out long inner) && inner != long.MinValue:
                value = -inner;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    private static ContractExpr SubstituteBoundInt(ContractExpr expr, string binderName, long value)
    {
        return expr switch
        {
            IdentifierExpr id when string.Equals(id.Name, binderName, StringComparison.Ordinal) => new IntLiteralExpr(value),
            UnaryContractExpr unary => new UnaryContractExpr(unary.Operator, SubstituteBoundInt(unary.Operand, binderName, value)),
            BinaryContractExpr binary => new BinaryContractExpr(
                binary.Operator,
                SubstituteBoundInt(binary.Left, binderName, value),
                SubstituteBoundInt(binary.Right, binderName, value)),
            CallContractExpr call => SubstituteInCall(call, binderName, value),
            _ => expr,
        };
    }

    private static CallContractExpr SubstituteInCall(CallContractExpr call, string binderName, long value)
    {
        if (call.Name is "forall" or "exists" or "count"
            && call.Arguments.Count == 4
            && call.Arguments[0] is IdentifierExpr innerBinder)
        {
            ContractExpr lo = SubstituteBoundInt(call.Arguments[1], binderName, value);
            ContractExpr hi = SubstituteBoundInt(call.Arguments[2], binderName, value);
            ContractExpr body = string.Equals(innerBinder.Name, binderName, StringComparison.Ordinal)
                ? call.Arguments[3]
                : SubstituteBoundInt(call.Arguments[3], binderName, value);
            return new CallContractExpr(call.Name, [innerBinder, lo, hi, body]);
        }

        return new CallContractExpr(
            call.Name,
            call.Arguments.Select(a => SubstituteBoundInt(a, binderName, value)).ToList());
    }
}
