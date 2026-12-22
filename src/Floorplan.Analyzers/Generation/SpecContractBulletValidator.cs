using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates contract bullets (<c>- Given</c>, <c>- Returns</c>, <c>- When</c>, <c>- Unchecked:</c>)
/// and <c>result</c> scope inside the <c>netstandard2.0</c> Roslyn analyzer.
/// </summary>
internal static class SpecContractBulletValidator
{
    public static bool ContainsBareResult(string expr)
    {
        int i = 0;
        while (i < expr.Length)
        {
            char ch = expr[i];
            if (ch is '"' or '\'')
            {
                i++;
                while (i < expr.Length && expr[i] != ch)
                {
                    i += expr[i] == '\\' && i + 1 < expr.Length ? 2 : 1;
                }

                if (i < expr.Length)
                {
                    i++;
                }

                continue;
            }

            if (SpecMarkdownParser.IsIdentStart(ch))
            {
                int start = i;
                i++;
                while (i < expr.Length && SpecMarkdownParser.IsIdentPart(expr[i]))
                {
                    i++;
                }

                if (i - start == 6
                    && string.Equals(expr.Substring(start, 6), "result", StringComparison.Ordinal)
                    && (start == 0 || expr[start - 1] != '.'))
                {
                    return true;
                }

                continue;
            }

            i++;
        }

        return false;
    }

    public static void ValidateContractBullet(
        string trimmed,
        int lineNumber,
        ImmutableArray<string>.Builder? givenClauses,
        ImmutableArray<string>.Builder errors,
        bool isBehaviorSection = true,
        SpecMarkdownFunctionBuilder? fn = null)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        if (SpecV05AnalyzerValidator.TryValidateUncheckedBullet(isBehaviorSection, fn, trimmed, lineNumber, errors))
        {
            return;
        }

        string afterDash = trimmed.Substring(2).TrimStart();
        if (afterDash.StartsWith("Param ", StringComparison.Ordinal))
        {
            return;
        }

        if (afterDash.StartsWith("Given ", StringComparison.Ordinal) || string.Equals(afterDash, "Given", StringComparison.Ordinal))
        {
            ValidateGivenBullet(afterDash, trimmed, lineNumber, givenClauses, errors);
            return;
        }

        if (afterDash.StartsWith("Returns ", StringComparison.Ordinal) || string.Equals(afterDash, "Returns", StringComparison.Ordinal))
        {
            ValidateReturnsBullet(afterDash, trimmed, lineNumber, fn, errors);
            return;
        }

        if (afterDash.StartsWith("When ", StringComparison.Ordinal) || string.Equals(afterDash, "When", StringComparison.Ordinal))
        {
            ValidateWhenBullet(afterDash, trimmed, lineNumber, fn, errors);
            return;
        }

        if (afterDash.StartsWith("Then ", StringComparison.Ordinal) || string.Equals(afterDash, "Then", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: '- Then' shorthand in contract clauses was removed in VerifiedMark v0.2; use '- Returns `<expr>`'.");
            return;
        }

        errors.Add($"Line {lineNumber}: Unrecognized contract bullet '{trimmed}'. Expected '- Given', '- Returns', '- When', '- Unchecked:', or '- Param'.");
    }

    private static void ValidateGivenBullet(
        string afterDash,
        string trimmed,
        int lineNumber,
        ImmutableArray<string>.Builder? givenClauses,
        ImmutableArray<string>.Builder errors)
    {
        string body = afterDash.Length > 6 ? afterDash.Substring(6).Trim() : string.Empty;
        if (!SpecFederationValidator.TryUnwrapSingleBackticks(body, out string expr))
        {
            errors.Add($"Line {lineNumber}: Malformed Given clause '{trimmed}'. Expected backtick-wrapped expression.");
            return;
        }

        if (ContainsBareResult(expr))
        {
            errors.Add($"Line {lineNumber}: 'result' is out of scope inside a '- Given' precondition.");
            return;
        }

        SpecQuantifierAnalyzerValidator.ValidateQuantifierAndPermutationCalls(expr, lineNumber, errors);
        givenClauses?.Add(expr);
    }

    private static void ValidateReturnsBullet(
        string afterDash,
        string trimmed,
        int lineNumber,
        SpecMarkdownFunctionBuilder? fn,
        ImmutableArray<string>.Builder errors)
    {
        string body = afterDash.Length > 8 ? afterDash.Substring(8).Trim() : string.Empty;
        if (!SpecFederationValidator.TryUnwrapSingleBackticks(body, out string returnsExpr))
        {
            errors.Add($"Line {lineNumber}: Malformed Returns clause '{trimmed}'. Expected backtick-wrapped expression.");
            return;
        }

        SpecQuantifierAnalyzerValidator.ValidateQuantifierAndPermutationCalls(returnsExpr, lineNumber, errors);
        if (fn is not null)
        {
            fn.HasPostcondition = true;
        }
    }

    private static void ValidateWhenBullet(
        string afterDash,
        string trimmed,
        int lineNumber,
        SpecMarkdownFunctionBuilder? fn,
        ImmutableArray<string>.Builder errors)
    {
        string body = afterDash.Length > 5 ? afterDash.Substring(5).Trim() : string.Empty;
        if (!TryParseWhenReturns(body, out string cond, out string post))
        {
            errors.Add($"Line {lineNumber}: Invalid '- When' clause '{trimmed}'. Expected '- When `<cond>`, returns `<post>`'.");
            return;
        }

        if (ContainsBareResult(cond))
        {
            errors.Add($"Line {lineNumber}: 'result' is out of scope inside a '- When' condition.");
            return;
        }

        SpecQuantifierAnalyzerValidator.ValidateQuantifierAndPermutationCalls(cond, lineNumber, errors);
        SpecQuantifierAnalyzerValidator.ValidateQuantifierAndPermutationCalls(post, lineNumber, errors);
        if (fn is not null)
        {
            fn.HasPostcondition = true;
        }
    }

    private static bool TryParseWhenReturns(string body, out string condition, out string postcondition)
    {
        condition = string.Empty;
        postcondition = string.Empty;
        if (!SpecFederationValidator.TryReadBacktickSpan(body, 0, out string cond, out int endCond))
        {
            return false;
        }

        string afterCond = body.Substring(endCond).TrimStart();
        if (!afterCond.StartsWith(",", StringComparison.Ordinal))
        {
            return false;
        }

        string afterComma = afterCond.Substring(1).TrimStart();
        if (!afterComma.StartsWith("returns ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterKeyword = afterComma.Substring(8).Trim();
        if (!SpecFederationValidator.TryUnwrapSingleBackticks(afterKeyword, out postcondition))
        {
            return false;
        }

        condition = cond;
        return true;
    }
}
