using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers pure <c>decimal.Round</c> and <c>Math.Round(decimal, ...)</c> calls with constant
/// fractional digit counts (<c>0..6</c>) into exact SMT-LIB2 <c>Real</c>/<c>Int</c> expressions.
/// </summary>
internal static class DecimalRoundLowerer
{
    public static bool IsDecimalRoundCall(IMethodSymbol target)
    {
        if (!string.Equals(target.Name, "Round", StringComparison.Ordinal) || !target.IsStatic)
        {
            return false;
        }

        string? containing = target.ContainingType?.ToDisplayString();
        return (string.Equals(containing, "decimal", StringComparison.Ordinal)
                || string.Equals(containing, "System.Decimal", StringComparison.Ordinal)
                || string.Equals(containing, "System.Math", StringComparison.Ordinal))
            && target.ReturnType.SpecialType == SpecialType.System_Decimal
            && target.Parameters.Length is >= 1 and <= 3
            && target.Parameters[0].Type.SpecialType == SpecialType.System_Decimal;
    }

    public static LoweredValue Lower(IInvocationOperation invocation, Func<IOperation, LoweredValue> lowerExpr)
    {
        IOperation? valueOp = null;
        int digits = 0;
        MidpointRounding mode = MidpointRounding.ToEven;

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            IOperation argVal = arg.Value;
            IParameterSymbol? param = arg.Parameter;
            ITypeSymbol? paramType = param?.Type;

            if (param?.Ordinal == 0)
            {
                valueOp = argVal;
            }
            else if (paramType?.SpecialType == SpecialType.System_Int32)
            {
                if (argVal.ConstantValue is not { HasValue: true, Value: int d } || d is < 0 or > 6)
                {
                    throw new NotSupportedException("decimal.Round requires a compile-time constant digits argument in 0..6 for SMT lowering.");
                }

                digits = d;
            }
            else if (string.Equals(paramType?.ToDisplayString(), "System.MidpointRounding", StringComparison.Ordinal))
            {
                if (argVal.ConstantValue is not { HasValue: true, Value: int rawMode })
                {
                    throw new NotSupportedException("decimal.Round requires a compile-time constant MidpointRounding mode for SMT lowering.");
                }

                mode = ParseMidpointRounding(rawMode);
            }
            else
            {
                throw new NotSupportedException($"Unsupported decimal.Round parameter type '{paramType?.ToDisplayString()}'.");
            }
        }

        if (valueOp is null)
        {
            throw new NotSupportedException("decimal.Round is missing its value argument.");
        }

        string valueSmt = lowerExpr(valueOp).RequireScalar();
        string scale = FormatScale(digits);
        string scaled = digits == 0 ? valueSmt : $"(* {valueSmt} {scale})";
        string roundedInt = BuildRoundedIntExpr(scaled, mode);
        string resultReal = digits == 0 ? $"(to_real {roundedInt})" : $"(/ (to_real {roundedInt}) {scale})";
        return LoweredValue.FromScalar(resultReal);
    }

    private static MidpointRounding ParseMidpointRounding(int rawMode)
    {
        return rawMode switch
        {
            (int)MidpointRounding.ToEven => MidpointRounding.ToEven,
            (int)MidpointRounding.AwayFromZero => MidpointRounding.AwayFromZero,
            (int)MidpointRounding.ToZero => MidpointRounding.ToZero,
            (int)MidpointRounding.ToNegativeInfinity => MidpointRounding.ToNegativeInfinity,
            (int)MidpointRounding.ToPositiveInfinity => MidpointRounding.ToPositiveInfinity,
            _ => throw new NotSupportedException($"MidpointRounding value '{rawMode}' is not supported in SMT."),
        };
    }

    private static string BuildRoundedIntExpr(string scaled, MidpointRounding mode)
    {
        return mode switch
        {
            MidpointRounding.AwayFromZero =>
                $"(let ((__r {scaled})) (ite (>= __r 0.0) (to_int (+ __r 0.5)) (- (to_int (+ (- __r) 0.5)))))",
            MidpointRounding.ToZero =>
                $"(let ((__r {scaled})) (ite (>= __r 0.0) (to_int __r) (- (to_int (- __r)))))",
            MidpointRounding.ToNegativeInfinity =>
                $"(to_int {scaled})",
            MidpointRounding.ToPositiveInfinity =>
                $"(- (to_int (- {scaled})))",
            MidpointRounding.ToEven =>
                $"(let ((__r {scaled})) (let ((__fl (to_int __r))) (let ((__fr (- __r (to_real __fl)))) (ite (< __fr 0.5) __fl (ite (> __fr 0.5) (+ __fl 1) (ite (= (mod __fl 2) 0) __fl (+ __fl 1)))))))",
            _ => throw new NotSupportedException($"MidpointRounding.{mode} is not supported in SMT."),
        };
    }

    private static string FormatScale(int digits)
    {
        long factor = 1;
        for (int i = 0; i < digits; i++)
        {
            factor *= 10;
        }

        return $"{factor.ToString(CultureInfo.InvariantCulture)}.0";
    }
}
