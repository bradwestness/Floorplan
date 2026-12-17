using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Lowers a parsed <see cref="GuardExpr"/> AST into a type-checked, overflow-safe, null-safe C# boolean expression
/// against a resolved <see cref="IMethodSymbol"/> signature.
/// </summary>
internal sealed class GuardExprLowerer
{
    private readonly struct LoweredExpr
    {
        public LoweredExpr(string code, GuardExprKind kind, ITypeSymbol? type, char? charLiteralValue = null)
        {
            Code = code;
            Kind = kind;
            Type = type;
            CharLiteralValue = charLiteralValue;
        }

        public string Code { get; }

        public GuardExprKind Kind { get; }

        public ITypeSymbol? Type { get; }

        public char? CharLiteralValue { get; }
    }

    private readonly Compilation _compilation;
    private readonly Dictionary<string, IParameterSymbol> _parameters;
    private readonly Dictionary<string, string> _constants;

    public GuardExprLowerer(
        Compilation compilation,
        IMethodSymbol method,
        ImmutableArray<KeyValuePair<string, string>> constants = default)
    {
        _compilation = compilation;
        _parameters = new Dictionary<string, IParameterSymbol>(StringComparer.Ordinal);
        foreach (IParameterSymbol param in method.Parameters)
        {
            _parameters[param.Name] = param;
        }

        _constants = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!constants.IsDefault)
        {
            foreach (KeyValuePair<string, string> pair in constants)
            {
                _constants[pair.Key] = pair.Value;
            }
        }
    }

    public bool UsedNotNullHelper { get; private set; }

    public bool UsedStringHelpers { get; private set; }

    internal static string FormatIdentifier(string name) => GuardTypeHelper.FormatIdentifier(name);

    public bool TryLowerBoolean(GuardExpr expr, out string csharpExpr, out string? error)
    {
        try
        {
            LoweredExpr lowered = Lower(expr, expectedEnumType: null);
            if (lowered.Kind != GuardExprKind.Bool)
            {
                csharpExpr = string.Empty;
                error = "Top-level Given expression must evaluate to a boolean.";
                return false;
            }

            csharpExpr = lowered.Code;
            error = null;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            csharpExpr = string.Empty;
            error = ex.Message;
            return false;
        }
    }

    private LoweredExpr Lower(GuardExpr expr, ITypeSymbol? expectedEnumType)
    {
        return expr switch
        {
            GuardIntLiteralExpr i => new LoweredExpr(GuardTypeHelper.FormatIntLiteral(i.RawDigits, isNegated: false), GuardExprKind.Numeric, null),
            GuardDecimalLiteralExpr d => new LoweredExpr(d.RawDigits + "m", GuardExprKind.Numeric, null),
            GuardBoolLiteralExpr b => new LoweredExpr(b.Value ? "true" : "false", GuardExprKind.Bool, null),
            GuardNullLiteralExpr => new LoweredExpr("null", GuardExprKind.Null, null),
            GuardCharLiteralExpr c => new LoweredExpr(SymbolDisplay.FormatLiteral(c.Value, quote: true), GuardExprKind.Char, null, c.Value),
            GuardStringLiteralExpr s => new LoweredExpr(SymbolDisplay.FormatLiteral(s.Value, quote: true), GuardExprKind.String, null),
            GuardIdentifierExpr id => LowerIdentifier(id.Name, expectedEnumType),
            GuardUnaryExpr u => LowerUnary(u),
            GuardBinaryExpr bin => LowerBinary(bin),
            GuardCallExpr call => LowerCall(call),
            _ => throw new InvalidOperationException("Unsupported expression in Given clause."),
        };
    }

    private LoweredExpr LowerUnary(GuardUnaryExpr expr)
    {
        if (expr.Op == GuardUnaryOp.Negate)
        {
            if (expr.Operand is GuardIntLiteralExpr intLit)
            {
                return new LoweredExpr(GuardTypeHelper.FormatIntLiteral(intLit.RawDigits, isNegated: true), GuardExprKind.Numeric, null);
            }

            if (expr.Operand is GuardDecimalLiteralExpr decLit)
            {
                return new LoweredExpr($"(-{decLit.RawDigits}m)", GuardExprKind.Numeric, null);
            }

            LoweredExpr operand = Lower(expr.Operand, expectedEnumType: null);
            if (operand.Kind != GuardExprKind.Numeric)
            {
                throw new InvalidOperationException("Unary '-' requires a numeric operand in Given clause.");
            }

            return new LoweredExpr($"(-({operand.Code}))", GuardExprKind.Numeric, operand.Type);
        }

        LoweredExpr inner = Lower(expr.Operand, expectedEnumType: null);
        if (inner.Kind != GuardExprKind.Bool)
        {
            throw new InvalidOperationException("Logical negation requires a boolean operand in Given clause.");
        }

        return new LoweredExpr($"(!({inner.Code}))", GuardExprKind.Bool, null);
    }

    private LoweredExpr LowerBinary(GuardBinaryExpr expr)
    {
        if (expr.Op is GuardBinaryOp.And or GuardBinaryOp.Or or GuardBinaryOp.Implies)
        {
            LoweredExpr left = Lower(expr.Left, expectedEnumType: null);
            LoweredExpr right = Lower(expr.Right, expectedEnumType: null);
            if (left.Kind != GuardExprKind.Bool || right.Kind != GuardExprKind.Bool)
            {
                throw new InvalidOperationException($"Logical operator '{expr.Op}' requires boolean operands in Given clause.");
            }

            string code = expr.Op == GuardBinaryOp.Implies
                ? $"(!({left.Code}) || ({right.Code}))"
                : $"({left.Code} {GuardTypeHelper.MapBinaryOperator(expr.Op)} {right.Code})";
            return new LoweredExpr(code, GuardExprKind.Bool, null);
        }

        ITypeSymbol? leftType = InferIdentifierType(expr.Left);
        ITypeSymbol? rightType = InferIdentifierType(expr.Right);
        ITypeSymbol? enumHintForRight = leftType?.TypeKind == TypeKind.Enum ? leftType : null;
        ITypeSymbol? enumHintForLeft = rightType?.TypeKind == TypeKind.Enum ? rightType : null;

        LoweredExpr lhs = Lower(expr.Left, enumHintForLeft);
        LoweredExpr rhs = Lower(expr.Right, enumHintForRight);

        if (expr.Op is GuardBinaryOp.Add or GuardBinaryOp.Subtract or GuardBinaryOp.Multiply or GuardBinaryOp.Divide or GuardBinaryOp.Modulo)
        {
            if (lhs.Kind != GuardExprKind.Numeric || rhs.Kind != GuardExprKind.Numeric)
            {
                throw new InvalidOperationException($"Arithmetic operator '{expr.Op}' requires numeric operands in Given clause.");
            }

            return new LoweredExpr($"({lhs.Code} {GuardTypeHelper.MapBinaryOperator(expr.Op)} {rhs.Code})", GuardExprKind.Numeric, null);
        }

        if (expr.Op is GuardBinaryOp.LessThan or GuardBinaryOp.LessOrEqual or GuardBinaryOp.GreaterThan or GuardBinaryOp.GreaterOrEqual)
        {
            if ((lhs.Kind != GuardExprKind.Numeric && lhs.Kind != GuardExprKind.Char)
                || (rhs.Kind != GuardExprKind.Numeric && rhs.Kind != GuardExprKind.Char))
            {
                throw new InvalidOperationException($"Ordering operator '{expr.Op}' requires numeric or char operands in Given clause.");
            }
        }

        if (expr.Op is GuardBinaryOp.Equal or GuardBinaryOp.NotEqual)
        {
            AlignStringAndCharLiterals(ref lhs, ref rhs);
            ValidateNullableEquality(lhs, rhs);
        }

        return new LoweredExpr($"({lhs.Code} {GuardTypeHelper.MapBinaryOperator(expr.Op)} {rhs.Code})", GuardExprKind.Bool, null);
    }

    private static void ValidateNullableEquality(LoweredExpr lhs, LoweredExpr rhs)
    {
        bool leftNull = lhs.Kind == GuardExprKind.Null;
        bool rightNull = rhs.Kind == GuardExprKind.Null;
        bool leftNullable = GuardTypeHelper.IsNullableValueType(lhs.Type);
        bool rightNullable = GuardTypeHelper.IsNullableValueType(rhs.Type);
        if (!leftNull && !rightNull && !leftNullable && !rightNullable)
        {
            return;
        }

        bool valid = (leftNull && rightNull)
            || (leftNullable && rightNull)
            || (rightNullable && leftNull)
            || (leftNullable && rightNullable && SymbolEqualityComparer.Default.Equals(lhs.Type, rhs.Type));
        if (!valid)
        {
            throw new InvalidOperationException(
                "Nullable<T> equality in Given clauses only supports comparing against 'null' or another Nullable<T> of the same type; use '.HasValue' and '.Value'.");
        }
    }

    private LoweredExpr LowerCall(GuardCallExpr call)
    {
        if (call.Arguments.Length == 1)
        {
            if (string.Equals(call.Name, "len", StringComparison.Ordinal)
                || string.Equals(call.Name, "is_empty", StringComparison.Ordinal))
            {
                LoweredExpr target = CoerceCharLiteralToString(Lower(call.Arguments[0], expectedEnumType: null));
                if (target.Kind != GuardExprKind.String && target.Type is not IArrayTypeSymbol)
                {
                    throw new InvalidOperationException($"{call.Name}(...) requires a string or array operand in Given clause.");
                }

                return string.Equals(call.Name, "len", StringComparison.Ordinal)
                    ? new LoweredExpr($"((long)({target.Code}).Length)", GuardExprKind.Numeric, null)
                    : new LoweredExpr($"(({target.Code}).Length == 0)", GuardExprKind.Bool, null);
            }

            string? helperName = call.Name switch
            {
                "is_ascii" => "__FpIsAscii",
                "is_ascii_printable" => "__FpIsAsciiPrintable",
                "is_ascii_alphanumeric" => "__FpIsAsciiAlphanumeric",
                "has_control_chars" => "__FpHasControlChars",
                _ => null,
            };
            if (helperName is not null)
            {
                LoweredExpr target = CoerceCharLiteralToString(Lower(call.Arguments[0], expectedEnumType: null));
                if (target.Kind != GuardExprKind.String)
                {
                    throw new InvalidOperationException($"{call.Name}(...) requires a string operand in Given clause.");
                }

                UsedStringHelpers = true;
                return new LoweredExpr($"{helperName}({target.Code})", GuardExprKind.Bool, null);
            }
        }

        if (call.Arguments.Length == 2
            && (string.Equals(call.Name, "starts_with", StringComparison.Ordinal)
                || string.Equals(call.Name, "ends_with", StringComparison.Ordinal)
                || string.Equals(call.Name, "contains", StringComparison.Ordinal)))
        {
            LoweredExpr target = CoerceCharLiteralToString(Lower(call.Arguments[0], expectedEnumType: null));
            LoweredExpr arg = CoerceCharLiteralToString(Lower(call.Arguments[1], expectedEnumType: null));
            if (target.Kind != GuardExprKind.String || arg.Kind != GuardExprKind.String)
            {
                throw new InvalidOperationException($"{call.Name}(...) requires string operands in Given clause.");
            }

            string code = call.Name switch
            {
                "starts_with" => $"({target.Code}).StartsWith({arg.Code}, global::System.StringComparison.Ordinal)",
                "ends_with" => $"({target.Code}).EndsWith({arg.Code}, global::System.StringComparison.Ordinal)",
                _ => $"(({target.Code}).IndexOf({arg.Code}, global::System.StringComparison.Ordinal) >= 0)",
            };
            return new LoweredExpr(code, GuardExprKind.Bool, null);
        }

        throw new InvalidOperationException($"Unsupported function '{call.Name}' with {call.Arguments.Length} argument(s) in Given clause.");
    }

    private LoweredExpr LowerIdentifier(string name, ITypeSymbol? expectedEnumType)
    {
        if (_parameters.TryGetValue(name, out IParameterSymbol? param))
        {
            GuardTypeHelper.ValidateSupportedType(param.Type, name);
            string code = WrapReferenceNotNull(GuardTypeHelper.FormatIdentifier(param.Name), param.Type);
            return new LoweredExpr(code, GuardTypeHelper.ClassifyType(param.Type), param.Type);
        }

        if (_constants.TryGetValue(name, out string? rawConstant))
        {
            if (!GuardExprParser.TryParse(rawConstant, out GuardExpr? constAst, out string? parseErr) || constAst is null)
            {
                throw new InvalidOperationException($"Invalid constant '{name}' value '{rawConstant}': {parseErr}");
            }

            if (constAst is GuardIdentifierExpr)
            {
                throw new InvalidOperationException($"Constant '{name}' must be a literal value.");
            }

            return Lower(constAst, expectedEnumType);
        }

        int dot = name.IndexOf('.');
        if (dot > 0)
        {
            string root = name.Substring(0, dot);
            string rest = name.Substring(dot + 1);
            if (_parameters.TryGetValue(root, out IParameterSymbol? owner))
            {
                return LowerMemberChain(owner, rest);
            }

            if (GuardTypeHelper.TryResolveQualifiedEnum(root, rest, expectedEnumType, _parameters.Values, out string qualifiedEnum, out ITypeSymbol? enumType))
            {
                return new LoweredExpr(qualifiedEnum, GuardExprKind.Enum, enumType);
            }
        }
        else if (expectedEnumType is not null && GuardTypeHelper.TryResolveEnumMember(expectedEnumType, name, out string unqualifiedEnum))
        {
            return new LoweredExpr(unqualifiedEnum, GuardExprKind.Enum, expectedEnumType);
        }

        throw new InvalidOperationException($"Unknown identifier '{name}' in Given clause.");
    }

    private LoweredExpr LowerMemberChain(IParameterSymbol owner, string memberPath)
    {
        GuardTypeHelper.ValidateSupportedType(owner.Type, owner.Name);
        ITypeSymbol currentType = owner.Type;
        string expression = WrapReferenceNotNull(GuardTypeHelper.FormatIdentifier(owner.Name), currentType);

        foreach (string segment in memberPath.Split('.'))
        {
            ISymbol? member = GuardTypeHelper.FindAccessibleMember(_compilation, currentType, segment);
            if (member is IPropertySymbol prop)
            {
                currentType = prop.Type;
                GuardTypeHelper.ValidateSupportedType(currentType, segment);
                expression = WrapReferenceNotNull($"{expression}.{GuardTypeHelper.FormatIdentifier(prop.Name)}", currentType);
            }
            else if (member is IFieldSymbol field)
            {
                currentType = field.Type;
                GuardTypeHelper.ValidateSupportedType(currentType, segment);
                expression = WrapReferenceNotNull($"{expression}.{GuardTypeHelper.FormatIdentifier(field.Name)}", currentType);
            }
            else
            {
                throw new InvalidOperationException($"Accessible member '{segment}' not found on type '{currentType.Name}' in Given clause.");
            }
        }

        return new LoweredExpr(expression, GuardTypeHelper.ClassifyType(currentType), currentType);
    }

    private string WrapReferenceNotNull(string expression, ITypeSymbol type)
    {
        if (!type.IsReferenceType)
        {
            return expression;
        }

        UsedNotNullHelper = true;
        return $"__FpNotNull({expression})";
    }

    private ITypeSymbol? InferIdentifierType(GuardExpr expr)
    {
        if (expr is not GuardIdentifierExpr id)
        {
            return null;
        }

        if (_parameters.TryGetValue(id.Name, out IParameterSymbol? param))
        {
            return param.Type;
        }

        int dot = id.Name.IndexOf('.');
        if (dot <= 0)
        {
            return null;
        }

        string root = id.Name.Substring(0, dot);
        if (!_parameters.TryGetValue(root, out IParameterSymbol? owner))
        {
            return null;
        }

        ITypeSymbol currentType = owner.Type;
        foreach (string segment in id.Name.Substring(dot + 1).Split('.'))
        {
            ISymbol? member = GuardTypeHelper.FindAccessibleMember(_compilation, currentType, segment);
            if (member is IPropertySymbol prop)
            {
                currentType = prop.Type;
            }
            else if (member is IFieldSymbol field)
            {
                currentType = field.Type;
            }
            else
            {
                return null;
            }
        }

        return currentType;
    }

    private static void AlignStringAndCharLiterals(ref LoweredExpr lhs, ref LoweredExpr rhs)
    {
        if (lhs.Kind == GuardExprKind.String && rhs.CharLiteralValue is not null)
        {
            rhs = CoerceCharLiteralToString(rhs);
        }
        else if (rhs.Kind == GuardExprKind.String && lhs.CharLiteralValue is not null)
        {
            lhs = CoerceCharLiteralToString(lhs);
        }
    }

    private static LoweredExpr CoerceCharLiteralToString(LoweredExpr lowered)
    {
        return lowered.CharLiteralValue is char ch
            ? new LoweredExpr(SymbolDisplay.FormatLiteral(ch.ToString(), quote: true), GuardExprKind.String, null)
            : lowered;
    }
}
