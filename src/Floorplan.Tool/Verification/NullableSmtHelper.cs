using System.Collections.Immutable;
using System.Globalization;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Scalarizes C# <see cref="Nullable{T}"/> values (where <c>T</c> is a faithfully modeled scalar
/// value type: <c>bool</c>, <c>int</c>, <c>long</c>, <c>decimal</c>, or <c>enum</c>) into two SMT-LIB2
/// fields (<c>HasValue: Bool</c> and <c>Value: Sort(T)</c>) and lowers <c>.HasValue</c>, <c>.Value</c>
/// (with path-sensitive non-null safety obligations), <c>.GetValueOrDefault</c>, <c>new T?(v)</c>,
/// lossless conversions, and <c>??</c> coalescing.
/// </summary>
internal static class NullableSmtHelper
{
    public const string HasValueField = "HasValue";
    public const string ValueField = "Value";

    public static bool IsAnyNullableType(ITypeSymbol? type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
    }

    public static bool IsProvableScalarUnderlying(ITypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        return type.SpecialType is SpecialType.System_Boolean
            or SpecialType.System_Int32
            or SpecialType.System_Int64
            or SpecialType.System_Decimal;
    }

    public static ITypeSymbol? TryGetProvableUnderlyingType(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } named
            || named.TypeArguments.Length != 1)
        {
            return null;
        }

        ITypeSymbol underlying = named.TypeArguments[0];
        return IsProvableScalarUnderlying(underlying) ? underlying : null;
    }

    public static bool IsProvableNullable(ITypeSymbol? type) => TryGetProvableUnderlyingType(type) is not null;

    public static IReadOnlyList<StructMemberInfo> GetNullableMembers(INamedTypeSymbol nullableType)
    {
        IPropertySymbol? hasValueProp = nullableType.GetMembers(HasValueField).OfType<IPropertySymbol>().FirstOrDefault();
        IPropertySymbol? valueProp = nullableType.GetMembers(ValueField).OfType<IPropertySymbol>().FirstOrDefault();
        if (hasValueProp is null || valueProp is null)
        {
            return [];
        }

        return [new StructMemberInfo(HasValueField, hasValueProp.Type), new StructMemberInfo(ValueField, valueProp.Type)];
    }

    public static LoweredValue CreateNullValue(ITypeSymbol nullableType, OverflowMode overflowMode)
    {
        ITypeSymbol underlying = TryGetProvableUnderlyingType(nullableType)
            ?? throw new NotSupportedException($"Nullable type '{nullableType.ToDisplayString()}' is not supported in SMT.");
        return CreateNullable(hasValueSmt: "false", valueSmt: StructSmtHelper.DefaultScalarSmt(underlying, overflowMode));
    }

    public static LoweredValue CreateSomeValue(string scalarValueSmt)
    {
        return CreateNullable(hasValueSmt: "true", valueSmt: scalarValueSmt);
    }

    public static LoweredValue CreateNullable(string hasValueSmt, string valueSmt)
    {
        ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        fields[HasValueField] = hasValueSmt;
        fields[ValueField] = valueSmt;
        return LoweredValue.FromStruct(fields.ToImmutable());
    }

    public static (string HasValue, string Value) RequireNullableFields(LoweredValue lowered, string contextLabel)
    {
        if (!lowered.Fields.TryGetValue(HasValueField, out string? hasValue)
            || !lowered.Fields.TryGetValue(ValueField, out string? val))
        {
            throw new NotSupportedException($"Expected lowered Nullable<T> fields for {contextLabel}.");
        }

        return (hasValue, val);
    }

    public static bool IsNullLiteral(IOperation op)
    {
        IOperation current = op;
        while (current is IParenthesizedOperation paren)
        {
            current = paren.Operand;
        }

        if (current is ILiteralOperation lit && lit.ConstantValue is { HasValue: true, Value: null })
        {
            return true;
        }

        if (current is IDefaultValueOperation { Type: { } defType } && IsAnyNullableType(defType))
        {
            return true;
        }

        if (current is IConversionOperation conv
            && !conv.Conversion.IsUserDefined
            && (conv.Type is null || IsAnyNullableType(conv.Type))
            && (conv.Operand.Type is null || IsAnyNullableType(conv.Operand.Type)))
        {
            return IsNullLiteral(conv.Operand);
        }

        return false;
    }

    public static void RecordValueAccessObligation(
        LoweringContext context,
        string hasValueSmt,
        SyntaxNode syntax,
        string pathCondition)
    {
        string assertion = OverflowObligations.WrapWithPath(pathCondition, hasValueSmt);
        context.SafetyObligations.Add(new SafetyObligation(
            $"Nullable<T>.Value access safety on '{syntax}'",
            assertion));
    }

    public static LoweredValue? TryLowerObjectCreation(
        IObjectCreationOperation creation,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode)
    {
        if (creation.Type is null || !IsAnyNullableType(creation.Type))
        {
            return null;
        }

        if (!IsProvableNullable(creation.Type))
        {
            throw new NotSupportedException($"Nullable type '{creation.Type.ToDisplayString()}' is not supported in SMT.");
        }

        if (creation.Arguments.Length == 0)
        {
            return CreateNullValue(creation.Type, overflowMode);
        }

        if (creation.Arguments.Length == 1)
        {
            return CreateSomeValue(lowerExpr(creation.Arguments[0].Value).RequireScalar());
        }

        throw new NotSupportedException($"Unsupported Nullable<T> constructor arity {creation.Arguments.Length}.");
    }

    public static LoweredValue? TryLowerPropertyReference(
        IPropertyReferenceOperation propRef,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (propRef.Instance is null || !IsAnyNullableType(propRef.Property.ContainingType))
        {
            return null;
        }

        if (!IsProvableNullable(propRef.Property.ContainingType))
        {
            throw new NotSupportedException(
                $"Nullable property '{propRef.Property.ContainingType?.ToDisplayString()}.{propRef.Property.Name}' is not supported in SMT.");
        }

        (string hasValue, string val) = RequireNullableFields(lowerExpr(propRef.Instance), propRef.Property.Name);
        if (string.Equals(propRef.Property.Name, HasValueField, StringComparison.Ordinal))
        {
            return LoweredValue.FromScalar(hasValue);
        }

        if (string.Equals(propRef.Property.Name, ValueField, StringComparison.Ordinal))
        {
            RecordValueAccessObligation(context, hasValue, propRef.Syntax, pathCondition);
            return LoweredValue.FromScalar(val);
        }

        throw new NotSupportedException($"Nullable<T> property '{propRef.Property.Name}' is not supported in SMT.");
    }

    public static LoweredValue? TryLowerInvocation(
        IInvocationOperation invocation,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode)
    {
        if (invocation.Instance is null || !IsAnyNullableType(invocation.TargetMethod.ContainingType))
        {
            return null;
        }

        ITypeSymbol underlying = TryGetProvableUnderlyingType(invocation.TargetMethod.ContainingType)
            ?? throw new NotSupportedException(
                $"Nullable method '{invocation.TargetMethod.ContainingType?.ToDisplayString()}.{invocation.TargetMethod.Name}' is not supported in SMT.");

        if (string.Equals(invocation.TargetMethod.Name, "GetValueOrDefault", StringComparison.Ordinal))
        {
            (string hasValue, string val) = RequireNullableFields(lowerExpr(invocation.Instance), "GetValueOrDefault");
            if (invocation.Arguments.Length == 0)
            {
                string defaultVal = StructSmtHelper.DefaultScalarSmt(underlying, overflowMode);
                return LoweredValue.FromScalar($"(ite {hasValue} {val} {defaultVal})");
            }

            if (invocation.Arguments.Length == 1)
            {
                string fallback = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
                return LoweredValue.FromScalar($"(ite {hasValue} {val} {fallback})");
            }
        }

        throw new NotSupportedException($"Nullable<T> method '{invocation.TargetMethod.Name}' is not supported in SMT.");
    }

    public static LoweredValue? TryLowerConversion(
        IConversionOperation conv,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (!TryResolveConversionUnderlyingTypes(conv, out ITypeSymbol? targetUnderlying, out ITypeSymbol? operandUnderlying))
        {
            return null;
        }

        if (targetUnderlying is not null && conv.Type is not null && IsNullLiteral(conv.Operand))
        {
            return CreateNullValue(conv.Type, context.OverflowMode);
        }

        if (targetUnderlying is not null && operandUnderlying is null)
        {
            return CreateSomeValue(LowerConvertedScalar(conv.Operand, conv.Operand.Type, targetUnderlying, lowerExpr, context.OverflowMode));
        }

        if (targetUnderlying is null && operandUnderlying is not null && conv.Type is not null)
        {
            return LowerNullableUnwrap(conv, operandUnderlying, conv.Type, lowerExpr, context, pathCondition);
        }

        if (targetUnderlying is not null && operandUnderlying is not null)
        {
            return LowerLiftedConversion(conv.Operand, operandUnderlying, targetUnderlying, lowerExpr, context.OverflowMode);
        }

        throw new NotSupportedException(
            $"Nullable conversion '{conv.Operand.Type?.ToDisplayString()}' -> '{conv.Type?.ToDisplayString()}' is not supported in SMT.");
    }

    private static bool TryResolveConversionUnderlyingTypes(
        IConversionOperation conv,
        out ITypeSymbol? targetUnderlying,
        out ITypeSymbol? operandUnderlying)
    {
        bool targetIsAnyNullable = IsAnyNullableType(conv.Type);
        bool operandIsAnyNullable = IsAnyNullableType(conv.Operand.Type);
        if (!targetIsAnyNullable && !operandIsAnyNullable)
        {
            targetUnderlying = null;
            operandUnderlying = null;
            return false;
        }

        targetUnderlying = TryGetProvableUnderlyingType(conv.Type);
        operandUnderlying = TryGetProvableUnderlyingType(conv.Operand.Type);
        if ((targetIsAnyNullable && targetUnderlying is null)
            || (operandIsAnyNullable && operandUnderlying is null)
            || conv.Conversion.IsUserDefined)
        {
            throw new NotSupportedException(
                $"Nullable conversion '{conv.Operand.Type?.ToDisplayString()}' -> '{conv.Type?.ToDisplayString()}' is not supported in SMT.");
        }

        return true;
    }

    private static LoweredValue LowerNullableUnwrap(
        IConversionOperation conv,
        ITypeSymbol operandUnderlying,
        ITypeSymbol targetType,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        ValidateScalarConversion(operandUnderlying, targetType, context.OverflowMode);
        (string hasValue, string val) = RequireNullableFields(lowerExpr(conv.Operand), "nullable cast");
        RecordValueAccessObligation(context, hasValue, conv.Syntax, pathCondition);
        if (OverflowObligations.IsDecimalType(targetType) && !OverflowObligations.IsDecimalType(operandUnderlying))
        {
            val = $"(to_real {val})";
        }

        return LoweredValue.FromScalar(val);
    }

    private static LoweredValue LowerLiftedConversion(
        IOperation operand,
        ITypeSymbol operandUnderlying,
        ITypeSymbol targetUnderlying,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode)
    {
        ValidateScalarConversion(operandUnderlying, targetUnderlying, overflowMode);
        (string hasValue, string val) = RequireNullableFields(lowerExpr(operand), "lifted nullable conversion");
        if (OverflowObligations.IsDecimalType(targetUnderlying) && !OverflowObligations.IsDecimalType(operandUnderlying))
        {
            val = $"(to_real {val})";
        }

        return CreateNullable(hasValue, val);
    }

    private static string LowerConvertedScalar(
        IOperation operand,
        ITypeSymbol? sourceType,
        ITypeSymbol targetType,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode)
    {
        ValidateScalarConversion(sourceType, targetType, overflowMode);

        if (operand.ConstantValue.HasValue && operand.ConstantValue.Value is not null)
        {
            if (OverflowObligations.IsDecimalType(targetType))
            {
                return SmtEncoder.FormatDecimal(Convert.ToDecimal(operand.ConstantValue.Value, CultureInfo.InvariantCulture));
            }

            return ScalarOpLowerer.LowerLiteralValue(operand.ConstantValue.Value, targetType, overflowMode);
        }

        string inner = lowerExpr(operand).RequireScalar();
        if (OverflowObligations.IsDecimalType(targetType) && !OverflowObligations.IsDecimalType(sourceType))
        {
            return $"(to_real {inner})";
        }

        return inner;
    }

    internal static void ValidateScalarConversion(
        ITypeSymbol? sourceType,
        ITypeSymbol targetType,
        OverflowMode overflowMode)
    {
        if (!IsProvableScalarUnderlying(sourceType) || !IsProvableScalarUnderlying(targetType) || sourceType is null)
        {
            throw new NotSupportedException(
                $"Nullable conversion '{sourceType?.ToDisplayString()}' -> '{targetType.ToDisplayString()}' is not supported in SMT.");
        }

        if (SymbolEqualityComparer.Default.Equals(sourceType, targetType))
        {
            StructSmtHelper.ValidateBitVecIntegerType(targetType, overflowMode);
            return;
        }

        if (BitVecSmt.GetBitWidth(overflowMode) > 0)
        {
            throw new NotSupportedException(
                $"Converting '{sourceType.Name}' -> '{targetType.Name}' inside Nullable<T> is not supported in '{overflowMode}' bit-vector mode.");
        }

        bool isLosslessWidening =
            (sourceType.SpecialType == SpecialType.System_Int32 && targetType.SpecialType == SpecialType.System_Int64)
            || (sourceType.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64
                && targetType.SpecialType == SpecialType.System_Decimal);

        if (!isLosslessWidening)
        {
            throw new NotSupportedException(
                $"Narrowing or non-lossless nullable conversion '{sourceType.ToDisplayString()}' -> '{targetType.ToDisplayString()}' is not supported in SMT.");
        }
    }
}
