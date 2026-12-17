using System.Reflection;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Evaluates VerifiedMark Level 2 <c>#### Fuzz</c> boolean expressions with short-circuiting
/// <c>implies</c>/<c>and</c>/<c>or</c>, standard equality-vs-comparison precedence, core method
/// calls, struct literals (<c>Counter { value: v }</c>), and member access.
/// </summary>
internal sealed class FuzzExprEvaluator
{
    public static readonly object UnhandledCustomMethod = new();
    private readonly FuzzExprScanner _scan;
    private readonly Assembly _assembly;
    private readonly Type _coreType;
    private readonly IReadOnlyDictionary<string, object?> _env;
    private readonly Func<string, List<object?>, object?>? _customMethodInvoker;

    private FuzzExprEvaluator(
        string src,
        Assembly assembly,
        Type coreType,
        IReadOnlyDictionary<string, object?> env,
        Func<string, List<object?>, object?>? customMethodInvoker)
    {
        _scan = new FuzzExprScanner(src);
        _assembly = assembly;
        _coreType = coreType;
        _env = env;
        _customMethodInvoker = customMethodInvoker;
    }

    public static object? Evaluate(
        string expression,
        Assembly assembly,
        Type coreType,
        IReadOnlyDictionary<string, object?> env,
        Func<string, List<object?>, object?>? customMethodInvoker = null)
    {
        var eval = new FuzzExprEvaluator(expression, assembly, coreType, env, customMethodInvoker);
        object? value = eval.ParseImplies(evaluate: true);
        eval._scan.SkipWs();
        if (!eval._scan.IsAtEnd)
        {
            throw new FormatException($"Unexpected trailing text '{eval._scan.Source[eval._scan.Position..]}' in fuzz expression.");
        }

        return value;
    }

    private object? ParseImplies(bool evaluate)
    {
        object? left = ParseOr(evaluate);
        _scan.SkipWs();
        if (_scan.MatchKeyword("implies") || _scan.MatchOperator("=>"))
        {
            bool evalRight = evaluate && FuzzValueOps.ToBool(left);
            object? right = ParseImplies(evalRight);
            return !evaluate ? null : !FuzzValueOps.ToBool(left) || FuzzValueOps.ToBool(right);
        }

        return left;
    }

    private object? ParseOr(bool evaluate)
    {
        object? left = ParseAnd(evaluate);
        while (true)
        {
            _scan.SkipWs();
            if (_scan.MatchKeyword("or") || _scan.MatchOperator("||"))
            {
                bool leftTrue = evaluate && FuzzValueOps.ToBool(left);
                object? right = ParseAnd(evaluate && !leftTrue);
                left = !evaluate ? null : leftTrue || FuzzValueOps.ToBool(right);
            }
            else
            {
                return left;
            }
        }
    }

    private object? ParseAnd(bool evaluate)
    {
        object? left = ParseEquality(evaluate);
        while (true)
        {
            _scan.SkipWs();
            if (_scan.MatchKeyword("and") || _scan.MatchOperator("&&"))
            {
                bool leftTrue = evaluate && FuzzValueOps.ToBool(left);
                object? right = ParseEquality(evaluate && leftTrue);
                left = !evaluate ? null : leftTrue && FuzzValueOps.ToBool(right);
            }
            else
            {
                return left;
            }
        }
    }

    private object? ParseEquality(bool evaluate)
    {
        object? left = ParseComparison(evaluate);
        _scan.SkipWs();
        if (_scan.MatchOperator("=="))
        {
            object? right = ParseComparison(evaluate);
            return !evaluate ? null : FuzzValueOps.CompareValues(left, right, "==");
        }

        if (_scan.MatchOperator("!="))
        {
            object? right = ParseComparison(evaluate);
            return !evaluate ? null : FuzzValueOps.CompareValues(left, right, "!=");
        }

        return left;
    }

    private object? ParseComparison(bool evaluate)
    {
        object? left = ParseAdditive(evaluate);
        _scan.SkipWs();
        string? op = _scan.TryReadOrderingOp();
        if (op is null)
        {
            return left;
        }

        bool result = true;
        object? prev = left;
        while (op is not null)
        {
            object? next = ParseAdditive(evaluate);
            if (evaluate)
            {
                result = result && FuzzValueOps.CompareValues(prev, next, op);
            }

            prev = next;
            _scan.SkipWs();
            op = _scan.TryReadOrderingOp();
        }

        return evaluate ? result : null;
    }

    private object? ParseAdditive(bool evaluate)
    {
        object? left = ParseMultiplicative(evaluate);
        while (true)
        {
            _scan.SkipWs();
            if (_scan.MatchChar('+'))
            {
                object? right = ParseMultiplicative(evaluate);
                left = evaluate ? FuzzValueOps.ApplyArithmetic(left, right, '+') : null;
            }
            else if (_scan.MatchChar('-'))
            {
                object? right = ParseMultiplicative(evaluate);
                left = evaluate ? FuzzValueOps.ApplyArithmetic(left, right, '-') : null;
            }
            else
            {
                return left;
            }
        }
    }

    private object? ParseMultiplicative(bool evaluate)
    {
        object? left = ParseUnary(evaluate);
        while (true)
        {
            _scan.SkipWs();
            if (_scan.MatchChar('*'))
            {
                object? right = ParseUnary(evaluate);
                left = evaluate ? FuzzValueOps.ApplyArithmetic(left, right, '*') : null;
            }
            else if (_scan.MatchChar('/'))
            {
                object? right = ParseUnary(evaluate);
                left = evaluate ? FuzzValueOps.ApplyArithmetic(left, right, '/') : null;
            }
            else if (_scan.MatchChar('%'))
            {
                object? right = ParseUnary(evaluate);
                left = evaluate ? FuzzValueOps.ApplyArithmetic(left, right, '%') : null;
            }
            else
            {
                return left;
            }
        }
    }

    private object? ParseUnary(bool evaluate)
    {
        _scan.SkipWs();
        if (_scan.MatchKeyword("not"))
        {
            object? operand = ParseUnary(evaluate);
            return evaluate ? !FuzzValueOps.ToBool(operand) : null;
        }

        if (_scan.Peek() == '!' && _scan.Peek(1) != '=')
        {
            _scan.Position++;
            object? operand = ParseUnary(evaluate);
            return evaluate ? !FuzzValueOps.ToBool(operand) : null;
        }

        if (_scan.MatchChar('-'))
        {
            _scan.SkipWs();
            if (_scan.TryMatchInt64MinMagnitude())
            {
                return evaluate ? long.MinValue : null;
            }

            object? inner = ParseUnary(evaluate);
            return !evaluate ? null : FuzzValueOps.Negate(inner);
        }

        return ParsePostfix(evaluate);
    }

    private object? ParsePostfix(bool evaluate)
    {
        object? value = ParsePrimary(evaluate);
        while (true)
        {
            _scan.SkipWs();
            if (!_scan.MatchChar('.'))
            {
                return value;
            }

            _scan.SkipWs();
            string memberName = _scan.ReadIdentifier();
            if (evaluate)
            {
                value = FuzzValueOps.ReadMember(value, memberName);
            }
        }
    }

    private object? ParsePrimary(bool evaluate)
    {
        _scan.SkipWs();
        if (_scan.IsAtEnd)
        {
            throw new FormatException("Unexpected end of fuzz expression.");
        }

        if (_scan.MatchChar('('))
        {
            object? inner = ParseImplies(evaluate);
            _scan.ExpectChar(')');
            return inner;
        }

        char ch = _scan.Peek();
        if (ch is '"' or '\'')
        {
            return _scan.ReadStringLiteral(ch);
        }

        if (char.IsDigit(ch))
        {
            return _scan.ReadNumberLiteral();
        }

        string ident = _scan.ReadIdentifier();
        return ResolveIdentifierOrConstruct(ident, evaluate);
    }

    private object? ResolveIdentifierOrConstruct(string ident, bool evaluate)
    {
        if (string.Equals(ident, "true", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(ident, "false", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(ident, "null", StringComparison.Ordinal))
        {
            return null;
        }

        _scan.SkipWs();
        if (_scan.Peek() == '{')
        {
            return ParseNamedStructLiteral(ident, evaluate);
        }

        if (_scan.Peek() == '(')
        {
            return ParseCallOrPositionalStruct(ident, evaluate);
        }

        if (_env.TryGetValue(ident, out object? envVal))
        {
            return envVal;
        }

        Type? enumType = FuzzValueOps.FindAssemblyType(_assembly, ident);
        if (enumType is { IsEnum: true } && _scan.Peek() == '.')
        {
            _scan.Position++;
            _scan.SkipWs();
            string memberName = _scan.ReadIdentifier();
            return evaluate ? Enum.Parse(enumType, memberName, ignoreCase: false) : null;
        }

        if (!evaluate)
        {
            return null;
        }

        throw new InvalidOperationException($"Unknown identifier '{ident}' in fuzz expression.");
    }

    private object? ParseCallOrPositionalStruct(string name, bool evaluate)
    {
        _scan.ExpectChar('(');
        var args = new List<object?>();
        _scan.SkipWs();
        if (_scan.Peek() != ')')
        {
            while (true)
            {
                args.Add(ParseImplies(evaluate));
                _scan.SkipWs();
                if (!_scan.MatchChar(','))
                {
                    break;
                }
            }
        }

        _scan.ExpectChar(')');
        if (!evaluate)
        {
            return null;
        }

        if (string.Equals(name, "len", StringComparison.Ordinal) && args.Count == 1)
        {
            return args[0] switch
            {
                string s => s.Length,
                byte[] b => b.Length,
                _ => throw new NotSupportedException("len() expects a string or byte[]."),
            };
        }

        if (_customMethodInvoker is not null)
        {
            object? invoked = _customMethodInvoker(name, args);
            if (!ReferenceEquals(invoked, UnhandledCustomMethod))
            {
                return invoked;
            }
        }

        MethodInfo? method = FuzzValueOps.ResolveStaticMethod(_coreType, name, args.Count);
        if (method is not null)
        {
            return FuzzValueOps.InvokeStaticMethod(method, args);
        }

        Type? structType = FuzzValueOps.FindAssemblyType(_assembly, name);
        if (structType is { IsValueType: true })
        {
            return FuzzValueOps.ConstructPositionalStruct(structType, args);
        }

        throw new InvalidOperationException($"Method or struct '{name}' with {args.Count} argument(s) was not found on '{_coreType.Name}'.");
    }

    private object? ParseNamedStructLiteral(string typeName, bool evaluate)
    {
        _scan.ExpectChar('{');
        var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        _scan.SkipWs();
        while (_scan.Peek() != '}' && !_scan.IsAtEnd)
        {
            string fieldName = _scan.ReadIdentifier();
            _scan.SkipWs();
            _scan.ExpectChar(':');
            fields[fieldName] = ParseImplies(evaluate);
            _scan.SkipWs();
            if (!_scan.MatchChar(','))
            {
                break;
            }

            _scan.SkipWs();
        }

        _scan.ExpectChar('}');
        if (!evaluate)
        {
            return null;
        }

        Type? structType = FuzzValueOps.FindAssemblyType(_assembly, typeName)
            ?? throw new InvalidOperationException($"Struct type '{typeName}' was not found in compiled assembly.");
        return FuzzValueOps.ConstructNamedStruct(structType, fields);
    }
}
