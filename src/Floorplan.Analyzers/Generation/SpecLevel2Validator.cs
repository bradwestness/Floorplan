using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.1 Level 2 structural constraints inside the <c>netstandard2.0</c>
/// Roslyn source generator (<c>FP0001</c>): single document-role section (<c>Behavior</c>/<c>Interface</c>/<c>Tests</c>),
/// <c>## Constants</c> extraction, reserved <c>result</c> parameter/constant name, and safe relative
/// <c>@file(...)</c> fixture paths.
/// </summary>
internal static class SpecLevel2Validator
{
    public static string StripBom(string content)
    {
        return content.Length > 0 && content[0] == '\uFEFF' ? content.Substring(1) : content;
    }

    public static bool IsLevel2SubSection(string heading)
    {
        return string.Equals(heading, "State Machine", StringComparison.Ordinal)
            || string.Equals(heading, "Fuzz", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz ", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz(", StringComparison.Ordinal)
            || heading.StartsWith("Case:", StringComparison.Ordinal)
            || heading.StartsWith("Scenario:", StringComparison.Ordinal);
    }

    public static void ValidateDocumentRole(
        string sectionHeading,
        ref string? declaredRole,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        if (!string.Equals(sectionHeading, "Behavior", StringComparison.Ordinal)
            && !string.Equals(sectionHeading, "Interface", StringComparison.Ordinal)
            && !string.Equals(sectionHeading, "Tests", StringComparison.Ordinal))
        {
            return;
        }

        if (declaredRole is not null)
        {
            errors.Add(string.Equals(declaredRole, sectionHeading, StringComparison.Ordinal)
                ? $"Line {lineNumber}: Duplicate '## {sectionHeading}' section."
                : $"Line {lineNumber}: Conflicting top-level sections '## {declaredRole}' and '## {sectionHeading}'.");
            return;
        }

        declaredRole = sectionHeading;
    }

    public static void ValidatePermissionBullet(
        string trimmed,
        int lineNumber,
        ref string? declaredPermissionMode,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        string? requestedMode = null;
        string raw = string.Empty;
        if (TryStripPrefix(body, "Only:", out raw))
        {
            requestedMode = "Only";
        }
        else if (TryStripPrefix(body, "Allow:", out raw) || TryStripPrefix(body, "Allows:", out raw))
        {
            requestedMode = "Allow";
        }
        else if (TryStripPrefix(body, "Deny:", out raw)
            || TryStripPrefix(body, "Denies:", out raw)
            || TryStripPrefix(body, "Forbid:", out raw)
            || TryStripPrefix(body, "Forbids:", out raw))
        {
            requestedMode = "Deny";
        }

        if (requestedMode is null)
        {
            return;
        }

        bool hasCapability = false;
        foreach (string part in raw.Split(','))
        {
            string cleaned = part.Trim().Trim('`').Trim();
            if (cleaned.Length > 0)
            {
                hasCapability = true;
                break;
            }
        }

        if (!hasCapability)
        {
            errors.Add($"Line {lineNumber}: Permission directive must declare at least one capability.");
            return;
        }

        if (string.Equals(requestedMode, "Only", StringComparison.Ordinal))
        {
            if (string.Equals(declaredPermissionMode, "Only", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Duplicate '- Only:' permission directive is not allowed.");
            }
            else if (string.Equals(declaredPermissionMode, "Allow", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Cannot mix '- Only:' and '- Allow:' permission directives.");
            }
            else
            {
                declaredPermissionMode = "Only";
            }
        }
        else if (string.Equals(requestedMode, "Allow", StringComparison.Ordinal))
        {
            if (string.Equals(declaredPermissionMode, "Only", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Cannot mix '- Only:' and '- Allow:' permission directives.");
            }
            else
            {
                declaredPermissionMode = "Allow";
            }
        }
    }

    public static void ValidateLimitBullet(
        string trimmed,
        int lineNumber,
        ref bool hasExplicitOverflow,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        if (!TryStripPrefix(body, "Overflow:", out string raw)
            && !TryStripPrefix(body, "SMT mode:", out raw)
            && !TryStripPrefix(body, "Arithmetic:", out raw))
        {
            return;
        }

        if (hasExplicitOverflow)
        {
            errors.Add($"Line {lineNumber}: Duplicate '- Overflow:' directive in '## Limits'.");
            return;
        }

        string cleaned = raw.Trim().Trim('`').Trim().ToLowerInvariant();
        if (cleaned is not ("unbounded" or "int" or "checked" or "bv32" or "bv64"))
        {
            errors.Add($"Line {lineNumber}: Invalid overflow mode '{cleaned}'. Expected one of: unbounded, int, checked, bv32, bv64.");
            return;
        }

        hasExplicitOverflow = true;
    }

    private static bool TryStripPrefix(string body, string prefix, out string rest)
    {
        if (body.StartsWith(prefix, StringComparison.Ordinal))
        {
            rest = body.Substring(prefix.Length);
            return true;
        }

        rest = string.Empty;
        return false;
    }

    public static void ParseConstantBullet(
        string trimmed,
        int lineNumber,
        Dictionary<string, string> constants,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (body.Length < 3 || body[0] != '`' || body[body.Length - 1] != '`')
        {
            return;
        }

        string inner = body.Substring(1, body.Length - 2);
        int eq = inner.IndexOf('=');
        if (eq <= 0 || eq >= inner.Length - 1)
        {
            return;
        }

        string name = inner.Substring(0, eq).Trim();
        string rawValue = inner.Substring(eq + 1).Trim();
        if (string.Equals(name, "result", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Constant cannot be named 'result' (reserved for postconditions).");
            return;
        }

        if (constants.ContainsKey(name))
        {
            errors.Add($"Line {lineNumber}: Duplicate constant '{name}'.");
            return;
        }

        constants[name] = rawValue;
    }

    public static void ValidateParameters(
        ImmutableArray<SpecParameterModel> parameters,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        for (int i = 0; i < parameters.Length; i++)
        {
            if (string.Equals(parameters[i].Name, "result", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Parameter cannot be named 'result' (reserved for postconditions).");
            }
        }
    }

    public static void ValidateAtFileInLine(string line, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        int searchFrom = 0;
        while (searchFrom < line.Length)
        {
            int idx = line.IndexOf("@file(", searchFrom, StringComparison.Ordinal);
            if (idx < 0)
            {
                return;
            }

            int quoteStart = idx + 6;
            while (quoteStart < line.Length && char.IsWhiteSpace(line[quoteStart]))
            {
                quoteStart++;
            }

            if (quoteStart >= line.Length || line[quoteStart] != '"')
            {
                errors.Add($"Line {lineNumber}: Invalid '@file(...)' fixture path.");
                return;
            }

            int quoteEnd = line.IndexOf('"', quoteStart + 1);
            if (quoteEnd < 0)
            {
                errors.Add($"Line {lineNumber}: Unterminated '@file(...)' fixture path string.");
                return;
            }

            int closeParen = quoteEnd + 1;
            while (closeParen < line.Length && char.IsWhiteSpace(line[closeParen]))
            {
                closeParen++;
            }

            if (closeParen >= line.Length || line[closeParen] != ')')
            {
                errors.Add($"Line {lineNumber}: Unclosed '@file(...)' fixture reference.");
                return;
            }

            string path = line.Substring(quoteStart + 1, quoteEnd - (quoteStart + 1));
            if (IsUnsafePath(path))
            {
                errors.Add($"Line {lineNumber}: Unsafe '@file(\"{path}\")' fixture path.");
            }

            searchFrom = closeParen + 1;
        }
    }

    private static bool IsUnsafePath(string path)
    {
        if (path.Length == 0
            || path[0] == ' '
            || path[path.Length - 1] == ' '
            || path[0] == '/'
            || path[0] == '\\'
            || path.IndexOf("..", StringComparison.Ordinal) >= 0
            || path.IndexOf(':') >= 0)
        {
            return true;
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (char.IsControl(path[i]))
            {
                return true;
            }
        }

        return false;
    }
}
