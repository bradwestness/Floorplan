using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers struct property reads, pure <c>string</c> member operations,
/// and cross-<c>[FloorplanSpec]</c> calls to SMT-LIB2.
/// </summary>
internal static class PatternAndCallLowerer
{

    public static LoweredValue LowerPropertyReference(
        IPropertyReferenceOperation propRef,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (NullableSmtHelper.TryLowerPropertyReference(propRef, lowerExpr, context, pathCondition) is LoweredValue nullableProp)
        {
            return nullableProp;
        }

        OverflowMode overflowMode = context.OverflowMode;
        if (propRef.Property.ContainingType?.SpecialType == SpecialType.System_String
            && propRef.Property.Name == "Length"
            && propRef.Instance is not null)
        {
            if (BitVecSmt.IsBitVec(overflowMode))
            {
                throw new NotSupportedException(
                    "string.Length is not supported in 'Overflow: bv' bit-vector mode.");
            }

            string instanceSmt = lowerExpr(propRef.Instance).RequireScalar();
            bool isConstantBmp = propRef.Instance.ConstantValue is { HasValue: true, Value: string lit }
                && SmtStringHelper.IsBmpOnly(lit);
            if (!isConstantBmp && !IsEmptinessComparisonParent(propRef))
            {
                context.SafetyObligations.Add(new SafetyObligation(
                    $"UTF-16 / Unicode scalar length equivalence (BMP-only) for '{propRef.Syntax}'",
                    OverflowObligations.WrapWithPath(pathCondition, SmtStringHelper.BuildBmpOnlyAssertion(instanceSmt))));
            }

            return LoweredValue.FromScalar($"(str.len {instanceSmt})");
        }

        if (propRef.Instance is not null)
        {
            LoweredValue instance = lowerExpr(propRef.Instance);
            if (instance.Fields.TryGetValue(propRef.Property.Name, out string? fieldSmt))
            {
                return LoweredValue.FromScalar(fieldSmt);
            }
        }

        throw new NotSupportedException($"Property '{propRef.Property.ContainingType?.Name}.{propRef.Property.Name}' is not supported in SMT.");
    }

    public static LoweredValue LowerInvocation(
        IInvocationOperation invocation,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        IMethodSymbol target = invocation.TargetMethod;
        if (NullableSmtHelper.TryLowerInvocation(invocation, lowerExpr, context.OverflowMode) is LoweredValue nullableCall)
        {
            return nullableCall;
        }

        if (target.ContainingType?.SpecialType == SpecialType.System_String)
        {
            return LowerStringInvocation(invocation, target, lowerExpr);
        }

        if (DecimalRoundLowerer.IsDecimalRoundCall(target))
        {
            return DecimalRoundLowerer.Lower(invocation, lowerExpr);
        }

        if (ForeignAxiomLowerer.TryLowerForeignCall(invocation, target, lowerExpr, context, pathCondition) is LoweredValue foreignCall)
        {
            return foreignCall;
        }

        if (target.IsStatic && CoreDiscovery.IsPureFloorplanSpecType(target.ContainingType))
        {
            return CrossSpecCallInliner.InlineFloorplanCoreCall(invocation, target, lowerExpr, context, pathCondition);
        }

        throw new NotSupportedException($"Method call '{target.ContainingType?.Name}.{target.Name}' is not yet supported in SMT.");
    }

    private static LoweredValue LowerStringInvocation(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (target.Name == "Equals" && target.IsStatic && invocation.Arguments.Length is 2 or 3)
        {
            if (invocation.Arguments.Length == 3)
            {
                ValidateOrdinalComparison(invocation.Arguments[2].Value, target.Name);
            }

            string left = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string right = lowerExpr(invocation.Arguments[1].Value).RequireScalar();
            return LoweredValue.FromScalar($"(= {left} {right})");
        }

        if (invocation.Instance is not null && invocation.Arguments.Length is 1 or 2)
        {
            IOperation arg0Op = invocation.Arguments[0].Value;
            if (invocation.Arguments.Length == 2)
            {
                ValidateOrdinalComparison(invocation.Arguments[1].Value, target.Name);
            }
            else if (target.Name is "StartsWith" or "EndsWith" && arg0Op.Type?.SpecialType != SpecialType.System_Char)
            {
                throw new NotSupportedException(
                    $"string.{target.Name}(string) uses CurrentCulture in .NET; pass StringComparison.Ordinal explicitly for SMT verification.");
            }

            string instance = lowerExpr(invocation.Instance).RequireScalar();
            string arg0 = LowerStringOrCharArg(arg0Op, lowerExpr);
            string smt = target.Name switch
            {
                "StartsWith" => $"(str.prefixof {arg0} {instance})",
                "EndsWith" => $"(str.suffixof {arg0} {instance})",
                "Contains" => $"(str.contains {instance} {arg0})",
                _ => throw new NotSupportedException($"String method '{target.Name}' is not supported in SMT."),
            };
            return LoweredValue.FromScalar(smt);
        }

        throw new NotSupportedException($"String call '{target.Name}' is not supported in SMT.");
    }

    private static void ValidateOrdinalComparison(IOperation comparisonOp, string methodName)
    {
        if (!string.Equals(comparisonOp.Type?.ToDisplayString(), "System.StringComparison", StringComparison.Ordinal)
            || comparisonOp.ConstantValue is not { HasValue: true, Value: int rawComparison }
            || rawComparison != (int)StringComparison.Ordinal)
        {
            throw new NotSupportedException(
                $"string.{methodName} only supports compile-time constant StringComparison.Ordinal in SMT.");
        }
    }

    private static string LowerStringOrCharArg(IOperation argOp, Func<IOperation, LoweredValue> lowerExpr)
    {
        if (argOp.Type?.SpecialType == SpecialType.System_Char)
        {
            if (argOp.ConstantValue is { HasValue: true, Value: char ch })
            {
                return SmtEncoder.FormatString(ch.ToString());
            }

            throw new NotSupportedException("Non-constant char arguments to string.Contains/StartsWith/EndsWith are not supported in SMT.");
        }

        return lowerExpr(argOp).RequireScalar();
    }

    private static bool IsEmptinessComparisonParent(IOperation lengthOp)
    {
        IOperation current = lengthOp;
        while (current.Parent is IParenthesizedOperation or IConversionOperation)
        {
            current = current.Parent;
        }

        if (current.Parent is not IBinaryOperation bin)
        {
            return false;
        }

        bool isLeft = ReferenceEquals(bin.LeftOperand, current);
        IOperation other = isLeft ? bin.RightOperand : bin.LeftOperand;
        if (other.ConstantValue is not { HasValue: true, Value: not null } constVal)
        {
            return false;
        }

        if (constVal.Value is not (int or long or short or sbyte or byte or ushort or uint))
        {
            return false;
        }

        long number = Convert.ToInt64(constVal.Value, System.Globalization.CultureInfo.InvariantCulture);
        ContractBinaryOp? op = bin.OperatorKind switch
        {
            BinaryOperatorKind.Equals => ContractBinaryOp.Equal,
            BinaryOperatorKind.NotEquals => ContractBinaryOp.NotEqual,
            BinaryOperatorKind.LessThan => ContractBinaryOp.LessThan,
            BinaryOperatorKind.LessThanOrEqual => ContractBinaryOp.LessOrEqual,
            BinaryOperatorKind.GreaterThan => ContractBinaryOp.GreaterThan,
            BinaryOperatorKind.GreaterThanOrEqual => ContractBinaryOp.GreaterOrEqual,
            _ => null,
        };
        return op is ContractBinaryOp mapped && SmtStringHelper.IsLengthEmptinessInvariant(mapped, number, isLeft);
    }
}
