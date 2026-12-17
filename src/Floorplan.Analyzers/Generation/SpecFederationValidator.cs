using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.2 headings, <c>## Implements</c>, <c>## Bindings</c>,
/// <c>## Imports</c>, contract bullets, <c>result</c> scope, removed capability aliases,
/// and safe relative paths inside the <c>netstandard2.0</c> Roslyn analyzer.
/// </summary>
internal static class SpecFederationValidator
{
    public static bool IsRemovedCapabilityAlias(string token)
    {
        return token.Trim().ToLowerInvariant() is "none" or "memory" or "i/o" or "console"
            or "time" or "random" or "filesystem" or "database" or "network" or "sockets";
    }

    public static bool IsSafeRelativePath(string path, bool allowParentTraversal)
    {
        if (path.Length == 0
            || char.IsWhiteSpace(path[0])
            || char.IsWhiteSpace(path[path.Length - 1])
            || path[0] == '/'
            || path[0] == '\\'
            || path.IndexOf(':') >= 0)
        {
            return false;
        }

        if (!allowParentTraversal && path.IndexOf("..", StringComparison.Ordinal) >= 0)
        {
            return false;
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] < 0x20 || char.IsControl(path[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsKnownSectionHeading(string section)
    {
        if (string.Equals(section, "Sequence", StringComparison.Ordinal)
            || section.StartsWith("Sequence:", StringComparison.Ordinal))
        {
            return true;
        }

        return section is "Permissions" or "Constants" or "Invariants" or "Limits"
            or "State Machine" or "Implements" or "Imports" or "Bindings"
            or "Topology" or "Behavior" or "Interface" or "Tests" or "Expect Failure";
    }

    public static bool AllowsDuplicateSection(string section)
    {
        return string.Equals(section, "State Machine", StringComparison.Ordinal)
            || string.Equals(section, "Sequence", StringComparison.Ordinal)
            || section.StartsWith("Sequence:", StringComparison.Ordinal);
    }

    public static void ValidateSectionHeading(
        string section,
        ref string? declaredRole,
        ref bool hasImplements,
        HashSet<string> seenSections,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        if (!IsKnownSectionHeading(section))
        {
            if (string.Equals(section, "States", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: The '## States' heading was removed in VerifiedMark v0.2; use '## State Machine'.");
            }
            else
            {
                errors.Add($"Line {lineNumber}: Unrecognized top-level section heading '## {section}'.");
            }

            return;
        }

        if (section is "Behavior" or "Interface" or "Tests")
        {
            if (declaredRole is not null)
            {
                errors.Add(string.Equals(declaredRole, section, StringComparison.Ordinal)
                    ? $"Line {lineNumber}: Duplicate '## {section}' section."
                    : $"Line {lineNumber}: Conflicting top-level sections '## {declaredRole}' and '## {section}'.");
            }
            else
            {
                declaredRole = section;
            }

            if (hasImplements && section is "Interface" or "Tests")
            {
                errors.Add($"Line {lineNumber}: '## Implements' cannot appear on a '## {section}' specification.");
            }
        }
        else if (string.Equals(section, "Implements", StringComparison.Ordinal))
        {
            if (declaredRole is "Interface" or "Tests")
            {
                errors.Add($"Line {lineNumber}: '## Implements' cannot appear on a '## {declaredRole}' specification.");
            }

            hasImplements = true;
        }

        if (!AllowsDuplicateSection(section) && !seenSections.Add(section) && section is not ("Behavior" or "Interface" or "Tests"))
        {
            errors.Add($"Line {lineNumber}: Duplicate '## {section}' section.");
        }
    }

    public static void ValidateImplementsBullet(string trimmed, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (!TryReadBacktickSpan(body, 0, out string first, out int nextPos) || !IsValidTargetToken(first))
        {
            errors.Add($"Line {lineNumber}: Invalid '## Implements' entry '{trimmed}'. Expected '- `Type` : `interface`' or '- `interface`'.");
            return;
        }

        string rest = body.Substring(nextPos).Trim();
        if (rest.Length == 0)
        {
            return;
        }

        if (!rest.StartsWith(":", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Invalid '## Implements' entry '{trimmed}'. Expected ':' between type and interface.");
            return;
        }

        string afterColon = rest.Substring(1).Trim();
        if (!TryReadBacktickSpan(afterColon, 0, out string iface, out int endPos)
            || !IsValidTargetToken(iface)
            || afterColon.Substring(endPos).Trim().Length > 0)
        {
            errors.Add($"Line {lineNumber}: Invalid '## Implements' entry '{trimmed}'. Expected '- `Type` : `interface`'.");
        }
    }

    public static void ValidateBindingBullet(
        string trimmed,
        int lineNumber,
        HashSet<string> bindingInterfaces,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (!TryReadBacktickSpan(body, 0, out string iface, out int nextPos) || !IsValidTargetToken(iface))
        {
            errors.Add($"Line {lineNumber}: Invalid '## Bindings' entry '{trimmed}'. Expected '- `interface` = `implementation`'.");
            return;
        }

        string rest = body.Substring(nextPos).Trim();
        if (!rest.StartsWith("=", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Invalid '## Bindings' entry '{trimmed}'. Expected '=' between interface and implementation.");
            return;
        }

        string afterEq = rest.Substring(1).Trim();
        if (!TryReadBacktickSpan(afterEq, 0, out string impl, out int endPos)
            || !IsValidTargetToken(impl)
            || afterEq.Substring(endPos).Trim().Length > 0)
        {
            errors.Add($"Line {lineNumber}: Invalid '## Bindings' entry '{trimmed}'. Expected '- `interface` = `implementation`'.");
            return;
        }

        if (!bindingInterfaces.Add(iface))
        {
            errors.Add($"Line {lineNumber}: Duplicate '## Bindings' target interface '{iface}'.");
        }
    }

    public static void ValidateImportBullet(string trimmed, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (!TryReadBacktickSpan(body, 0, out string first, out int nextPos))
        {
            errors.Add($"Line {lineNumber}: Invalid '## Imports' entry '{trimmed}'. Expected '- `alias` from `path`' or '- `path` (allow: `...`)'.");
            return;
        }

        string rest = body.Substring(nextPos).Trim();
        string path;
        if (rest.StartsWith("from ", StringComparison.Ordinal))
        {
            if (!SpecMarkdownParser.IsValidIdentifier(first))
            {
                errors.Add($"Line {lineNumber}: Invalid import alias identifier '{first}'.");
                return;
            }

            string afterFrom = rest.Substring(5).Trim();
            if (!TryReadBacktickSpan(afterFrom, 0, out path, out int pathEnd))
            {
                errors.Add($"Line {lineNumber}: Invalid '## Imports' entry '{trimmed}'. Expected backtick-wrapped path after 'from'.");
                return;
            }

            rest = afterFrom.Substring(pathEnd).Trim();
        }
        else
        {
            path = first;
        }

        if (!IsSafeRelativePath(path, allowParentTraversal: true))
        {
            errors.Add($"Line {lineNumber}: Unsafe '## Imports' path '{path}'.");
            return;
        }

        if (rest.Length > 0)
        {
            ValidateImportAllowClause(rest, trimmed, lineNumber, errors);
        }
    }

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
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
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
            string body = afterDash.Length > 6 ? afterDash.Substring(6).Trim() : string.Empty;
            if (!TryUnwrapSingleBackticks(body, out string expr))
            {
                errors.Add($"Line {lineNumber}: Malformed Given clause '{trimmed}'. Expected backtick-wrapped expression.");
                return;
            }

            if (ContainsBareResult(expr))
            {
                errors.Add($"Line {lineNumber}: 'result' is out of scope inside a '- Given' precondition.");
                return;
            }

            givenClauses?.Add(expr);
            return;
        }

        if (afterDash.StartsWith("Returns ", StringComparison.Ordinal) || string.Equals(afterDash, "Returns", StringComparison.Ordinal))
        {
            string body = afterDash.Length > 8 ? afterDash.Substring(8).Trim() : string.Empty;
            if (!TryUnwrapSingleBackticks(body, out _))
            {
                errors.Add($"Line {lineNumber}: Malformed Returns clause '{trimmed}'. Expected backtick-wrapped expression.");
            }

            return;
        }

        if (afterDash.StartsWith("When ", StringComparison.Ordinal) || string.Equals(afterDash, "When", StringComparison.Ordinal))
        {
            string body = afterDash.Length > 5 ? afterDash.Substring(5).Trim() : string.Empty;
            if (!TryParseWhenReturns(body, out string cond))
            {
                errors.Add($"Line {lineNumber}: Invalid '- When' clause '{trimmed}'. Expected '- When `<cond>`, returns `<post>`'.");
                return;
            }

            if (ContainsBareResult(cond))
            {
                errors.Add($"Line {lineNumber}: 'result' is out of scope inside a '- When' condition.");
            }

            return;
        }

        if (afterDash.StartsWith("Then ", StringComparison.Ordinal) || string.Equals(afterDash, "Then", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: '- Then' shorthand in contract clauses was removed in VerifiedMark v0.2; use '- Returns `<expr>`'.");
            return;
        }

        errors.Add($"Line {lineNumber}: Unrecognized contract bullet '{trimmed}'. Expected '- Given', '- Returns', '- When', or '- Param'.");
    }

    private static void ValidateImportAllowClause(string rest, string original, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (rest.Length < 2 || rest[0] != '(' || rest[rest.Length - 1] != ')')
        {
            errors.Add($"Line {lineNumber}: Unexpected trailing text in '## Imports' entry '{original}'.");
            return;
        }

        string inside = rest.Substring(1, rest.Length - 2).Trim();
        if (!inside.StartsWith("allow:", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Line {lineNumber}: Invalid import modifier in '{original}'. Expected '(allow: `...`)'.");
            return;
        }

        string rawCaps = inside.Substring(6).Trim();
        int count = 0;
        foreach (string part in rawCaps.Split(','))
        {
            string cleaned = part.Trim().Trim('`').Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (IsRemovedCapabilityAlias(cleaned))
            {
                errors.Add($"Line {lineNumber}: Removed VerifiedMark v0.1 capability alias '{cleaned}' is not allowed in '## Imports'.");
                return;
            }

            count++;
        }

        if (count == 0)
        {
            errors.Add($"Line {lineNumber}: Import '(allow: ...)' clause must list at least one capability.");
        }
    }

    private static bool TryParseWhenReturns(string body, out string condition)
    {
        condition = string.Empty;
        if (!TryReadBacktickSpan(body, 0, out string cond, out int endCond))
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
        if (!TryUnwrapSingleBackticks(afterKeyword, out _))
        {
            return false;
        }

        condition = cond;
        return true;
    }

    private static bool TryUnwrapSingleBackticks(string body, out string inner)
    {
        inner = string.Empty;
        int ticks = 0;
        while (ticks < body.Length && body[ticks] == '`')
        {
            ticks++;
        }

        if (ticks == 0 || body.Length <= ticks * 2)
        {
            return false;
        }

        int trailing = 0;
        while (trailing < body.Length && body[body.Length - 1 - trailing] == '`')
        {
            trailing++;
        }

        if (trailing != ticks)
        {
            return false;
        }

        string candidate = body.Substring(ticks, body.Length - (ticks * 2));
        if ((ticks == 1 && candidate.IndexOf('`') >= 0) || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        inner = candidate.Length >= 2 && candidate[0] == ' ' && candidate[candidate.Length - 1] == ' '
            ? candidate.Substring(1, candidate.Length - 2)
            : candidate;
        return !string.IsNullOrWhiteSpace(inner);
    }

    private static bool TryReadBacktickSpan(string text, int start, out string inner, out int endPos)
    {
        inner = string.Empty;
        endPos = start;
        if (start >= text.Length || text[start] != '`')
        {
            return false;
        }

        int close = text.IndexOf('`', start + 1);
        if (close <= start + 1)
        {
            return false;
        }

        inner = text.Substring(start + 1, close - start - 1);
        endPos = close + 1;
        return true;
    }

    private static bool IsValidTargetToken(string token)
    {
        return !string.IsNullOrWhiteSpace(token) && token.All(static ch => !char.IsWhiteSpace(ch) && !char.IsControl(ch));
    }
}
