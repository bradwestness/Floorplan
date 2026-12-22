using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.5 §6.3 quantifier (<c>forall</c>, <c>exists</c>, <c>count</c>)
/// and <c>permutation</c> call arity/binders and <c>#### Case:</c> bindings inside the
/// <c>netstandard2.0</c> Roslyn source generator (<c>FP0001</c>).
/// </summary>
internal static class SpecQuantifierAnalyzerValidator
{
    public static void TrackCaseLine(SpecMarkdownFunctionBuilder fn, string trimmed, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (body.Length == 0 || body[0] != '`')
        {
            return;
        }

        int endKey = body.IndexOf('`', 1);
        if (endKey <= 1)
        {
            return;
        }

        string key = body.Substring(1, endKey - 1).Trim();
        string rest = body.Substring(endKey + 1).TrimStart();
        if (!rest.StartsWith(":", StringComparison.Ordinal))
        {
            return;
        }

        if (string.Equals(key, "returns", StringComparison.Ordinal))
        {
            if (fn.CurrentCaseHasReturnsField)
            {
                errors.Add($"Line {lineNumber}: Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.");
            }

            fn.CurrentCaseHasBareReturns = true;
            string valuePart = rest.Substring(1).Trim();
            if (valuePart.Length > 0)
            {
                string val = SpecFederationValidator.TryUnwrapSingleBackticks(valuePart, out string inner) ? inner : valuePart;
                fn.CaseReturnsValues.Add(val);
            }

            return;
        }

        if (key.StartsWith("returns.", StringComparison.Ordinal))
        {
            if (fn.CurrentCaseHasBareReturns)
            {
                errors.Add($"Line {lineNumber}: Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.");
            }

            fn.CurrentCaseHasReturnsField = true;
            return;
        }

        if (key.StartsWith("after ", StringComparison.Ordinal))
        {
            ValidateCaseAfterTarget(fn, key, lineNumber, errors);
        }
    }

    public static void ValidateQuantifierAndPermutationCalls(
        string expression,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        int i = 0;
        while (i < expression.Length)
        {
            char ch = expression[i];
            if (ch == '"' || ch == '\'')
            {
                i = SkipQuotedString(expression, i);
                continue;
            }

            if (SpecMarkdownParser.IsIdentStart(ch))
            {
                int start = i;
                i++;
                while (i < expression.Length && SpecMarkdownParser.IsIdentPart(expression[i]))
                {
                    i++;
                }

                bool isMember = start > 0 && expression[start - 1] == '.';
                string name = expression.Substring(start, i - start);
                if (!isMember && name is "forall" or "exists" or "count" or "permutation")
                {
                    int open = i;
                    while (open < expression.Length && char.IsWhiteSpace(expression[open]))
                    {
                        open++;
                    }

                    if (open < expression.Length && expression[open] == '(')
                    {
                        ValidateCallSyntax(name, expression, open, lineNumber, errors);
                    }
                }

                continue;
            }

            i++;
        }
    }

    private static void ValidateCaseAfterTarget(
        SpecMarkdownFunctionBuilder fn,
        string key,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        string target = key.Substring(6).Trim();
        string[] parts = target.Split('.');
        if (parts.Length == 0 || !parts.All(SpecMarkdownParser.IsValidIdentifier))
        {
            errors.Add($"Line {lineNumber}: Invalid post-call assertion target '{key}' in '#### Case:' binding.");
            return;
        }

        for (int i = 0; i < fn.Parameters.Length; i++)
        {
            if (string.Equals(fn.Parameters[i].Name, parts[0], StringComparison.Ordinal))
            {
                return;
            }
        }

        errors.Add($"Line {lineNumber}: Unknown parameter '{parts[0]}' in '#### Case:' binding '{key}'.");
    }

    private static void ValidateCallSyntax(
        string name,
        string expression,
        int openParenIndex,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        int closeParen = FindMatchingParen(expression, openParenIndex);
        if (closeParen < 0)
        {
            errors.Add($"Line {lineNumber}: Unclosed '(' in '{name}(...)' call.");
            return;
        }

        string inside = expression.Substring(openParenIndex + 1, closeParen - openParenIndex - 1);
        List<string>? args = SplitCallArguments(inside, lineNumber, name, errors);
        if (args is null)
        {
            return;
        }

        if (string.Equals(name, "permutation", StringComparison.Ordinal))
        {
            if (args.Count != 2)
            {
                errors.Add($"Line {lineNumber}: 'permutation' requires exactly 2 arguments (got {args.Count}).");
            }

            return;
        }

        if (args.Count != 4)
        {
            errors.Add($"Line {lineNumber}: '{name}' requires exactly 4 arguments '(i, lo, hi, body)' (got {args.Count}).");
            return;
        }

        string binder = args[0].Trim();
        if (!SpecMarkdownParser.IsValidIdentifier(binder) || string.Equals(binder, "result", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: '{name}' binder '{binder}' must be a valid identifier and cannot be 'result'.");
        }
    }

    private static List<string>? SplitCallArguments(
        string inside,
        int lineNumber,
        string fnName,
        ImmutableArray<string>.Builder errors)
    {
        if (string.IsNullOrWhiteSpace(inside))
        {
            return [];
        }

        var args = new List<string>();
        int depth = 0;
        int start = 0;
        int i = 0;
        while (i < inside.Length)
        {
            char ch = inside[i];
            if (ch == '"' || ch == '\'')
            {
                i = SkipQuotedString(inside, i);
                continue;
            }

            if (ch == '(' || ch == '[' || ch == '{')
            {
                depth++;
            }
            else if ((ch == ')' || ch == ']' || ch == '}') && depth > 0)
            {
                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                string part = inside.Substring(start, i - start).Trim();
                if (part.Length == 0)
                {
                    errors.Add($"Line {lineNumber}: Empty argument in '{fnName}(...)' call.");
                    return null;
                }

                args.Add(part);
                start = i + 1;
            }

            i++;
        }

        string tail = inside.Substring(start).Trim();
        if (tail.Length == 0)
        {
            errors.Add($"Line {lineNumber}: Empty trailing argument in '{fnName}(...)' call.");
            return null;
        }

        args.Add(tail);
        return args;
    }

    private static int FindMatchingParen(string text, int openIndex)
    {
        int depth = 0;
        int i = openIndex;
        while (i < text.Length)
        {
            char ch = text[i];
            if (ch == '"' || ch == '\'')
            {
                i = SkipQuotedString(text, i);
                continue;
            }

            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }

            i++;
        }

        return -1;
    }

    private static int SkipQuotedString(string text, int start)
    {
        char quote = text[start];
        int i = start + 1;
        while (i < text.Length && text[i] != quote)
        {
            i += text[i] == '\\' && i + 1 < text.Length ? 2 : 1;
        }

        return i < text.Length ? i + 1 : i;
    }
}
