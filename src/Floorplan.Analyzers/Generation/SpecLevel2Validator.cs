using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.2 structural constraints inside the <c>netstandard2.0</c>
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
            || heading.StartsWith("Scenario:", StringComparison.Ordinal)
            || string.Equals(heading, "Sequence", StringComparison.Ordinal)
            || heading.StartsWith("Sequence:", StringComparison.Ordinal)
            || IsSimulateSubSection(heading);
    }

    public static bool IsSimulateSubSection(string heading)
    {
        return string.Equals(heading, "Simulate", StringComparison.Ordinal)
            || heading.StartsWith("Simulate ", StringComparison.Ordinal)
            || heading.StartsWith("Simulate(", StringComparison.Ordinal);
    }

    public static void ValidateSimulateHeading(string heading, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        int open = heading.IndexOf('(');
        int close = heading.LastIndexOf(')');
        if (open < 0
            || close != heading.Length - 1
            || close <= open
            || !string.Equals(heading.Substring(0, open).Trim(), "Simulate", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Invalid '#### Simulate' heading '{heading}'. Expected 'Simulate (N seeds)' or 'Simulate (N seeds, seed_start: M)'.");
            return;
        }

        string[] parts = heading.Substring(open + 1, close - open - 1).Split(',');
        if (parts.Length < 1 || parts.Length > 2)
        {
            errors.Add($"Line {lineNumber}: Invalid '#### Simulate' header '{heading}'.");
            return;
        }

        string first = parts[0].Trim();
        string rawSeeds = first.EndsWith(" seeds", StringComparison.Ordinal)
            ? first.Substring(0, first.Length - 6).Trim()
            : first.EndsWith(" seed", StringComparison.Ordinal)
                ? first.Substring(0, first.Length - 5).Trim()
                : string.Empty;
        if (!int.TryParse(rawSeeds, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int seeds))
        {
            errors.Add($"Line {lineNumber}: Invalid simulation seed count in '{heading}'.");
            return;
        }

        long seedStart = 1;
        if (parts.Length == 2)
        {
            string second = parts[1].Trim();
            int sep = second.IndexOf(':');
            if (sep <= 0)
            {
                sep = second.IndexOf('=');
            }

            if (sep <= 0 || sep >= second.Length - 1
                || !string.Equals(second.Substring(0, sep).Trim('`', ' '), "seed_start", StringComparison.Ordinal)
                || !long.TryParse(second.Substring(sep + 1).Trim('`', ' '), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out seedStart))
            {
                errors.Add($"Line {lineNumber}: Invalid simulation option '{second}'. Expected 'seed_start: <M>'.");
                return;
            }
        }

        if (seeds < 1 || seeds > 10_000 || seedStart < 0 || seedStart > long.MaxValue - (seeds - 1))
        {
            errors.Add($"Line {lineNumber}: Invalid simulation bounds (seeds={seeds}, seed_start={seedStart}).");
        }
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
        List<string> allowed,
        List<string> denied,
        ref string? authRequirement,
        ref string? tenantRequirement,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        if (TryStripPrefix(body, "Auth:", out string authRaw))
        {
            ValidateAuthBullet(authRaw, lineNumber, ref authRequirement, errors);
            return;
        }

        if (TryStripPrefix(body, "Tenant:", out string tenantRaw))
        {
            ValidateTenantBullet(tenantRaw, lineNumber, ref tenantRequirement, errors);
            return;
        }

        string? requestedMode = MatchPermissionMode(body, out string raw);
        if (requestedMode is null)
        {
            errors.Add($"Line {lineNumber}: Unrecognized permission directive '{trimmed}'. Expected '- Only:', '- Allow:', '- Deny:', '- Auth:', or '- Tenant:'.");
            return;
        }

        List<string> items = ParseCapabilityItems(raw);
        if (items.Count == 0)
        {
            errors.Add($"Line {lineNumber}: Permission directive must declare at least one capability.");
            return;
        }

        for (int i = 0; i < items.Count; i++)
        {
            if (SpecFederationValidator.IsRemovedCapabilityAlias(items[i]))
            {
                errors.Add($"Line {lineNumber}: Removed VerifiedMark v0.1 capability alias '{items[i]}' is not allowed in '## Permissions'.");
                return;
            }
        }

        ApplyPermissionDirective(requestedMode, items, lineNumber, ref declaredPermissionMode, allowed, denied, errors);
    }

    private static string? MatchPermissionMode(string body, out string raw)
    {
        if (TryStripPrefix(body, "Only:", out raw))
        {
            return "only";
        }

        if (TryStripPrefix(body, "Allow:", out raw))
        {
            return "allow";
        }

        if (TryStripPrefix(body, "Deny:", out raw))
        {
            return "deny";
        }

        raw = string.Empty;
        return null;
    }

    private static List<string> ParseCapabilityItems(string raw)
    {
        List<string> items = [];
        foreach (string part in raw.Split(','))
        {
            string cleaned = part.Trim().Trim('`').Trim();
            if (cleaned.Length > 0)
            {
                items.Add(cleaned);
            }
        }

        return items;
    }

    private static void ApplyPermissionDirective(
        string requestedMode,
        List<string> items,
        int lineNumber,
        ref string? declaredPermissionMode,
        List<string> allowed,
        List<string> denied,
        ImmutableArray<string>.Builder errors)
    {
        if (string.Equals(requestedMode, "only", StringComparison.Ordinal))
        {
            if (string.Equals(declaredPermissionMode, "only", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Duplicate '- Only:' permission directive is not allowed.");
            }
            else if (string.Equals(declaredPermissionMode, "allow", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Cannot mix '- Only:' and '- Allow:' permission directives.");
            }
            else
            {
                declaredPermissionMode = "only";
                allowed.AddRange(items);
            }

            return;
        }

        if (string.Equals(requestedMode, "allow", StringComparison.Ordinal))
        {
            if (string.Equals(declaredPermissionMode, "only", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Cannot mix '- Only:' and '- Allow:' permission directives.");
            }
            else
            {
                declaredPermissionMode = "allow";
                allowed.AddRange(items);
            }

            return;
        }

        declaredPermissionMode ??= "deny";
        denied.AddRange(items);
    }

    private static void ValidateAuthBullet(
        string raw,
        int lineNumber,
        ref string? authRequirement,
        ImmutableArray<string>.Builder errors)
    {
        if (authRequirement is not null)
        {
            errors.Add($"Line {lineNumber}: Duplicate '- Auth:' directive in '## Permissions'.");
            return;
        }

        string cleaned = raw.Trim().Trim('`').Trim();
        string normalized = cleaned.StartsWith("policy:", StringComparison.OrdinalIgnoreCase)
            ? "policy:" + cleaned.Substring(7)
            : cleaned.StartsWith("role:", StringComparison.OrdinalIgnoreCase)
                ? "role:" + cleaned.Substring(5)
                : cleaned.ToLowerInvariant();

        bool valid = normalized is "none" or "authenticated"
            || (normalized.StartsWith("policy:", StringComparison.Ordinal)
                && normalized.Length > 7
                && !normalized.StartsWith("policy: ", StringComparison.Ordinal)
                && !normalized.EndsWith(" ", StringComparison.Ordinal)
                && normalized.IndexOf('\t') < 0)
            || (normalized.StartsWith("role:", StringComparison.Ordinal)
                && normalized.Length > 5
                && !normalized.StartsWith("role: ", StringComparison.Ordinal)
                && !normalized.EndsWith(" ", StringComparison.Ordinal)
                && normalized.IndexOf('\t') < 0);

        if (!valid)
        {
            errors.Add($"Line {lineNumber}: Invalid '- Auth:' value '{normalized}'. Expected one of: none, authenticated, policy:<Name>, role:<Name>.");
            return;
        }

        authRequirement = normalized;
    }

    private static void ValidateTenantBullet(
        string raw,
        int lineNumber,
        ref string? tenantRequirement,
        ImmutableArray<string>.Builder errors)
    {
        if (tenantRequirement is not null)
        {
            errors.Add($"Line {lineNumber}: Duplicate '- Tenant:' directive in '## Permissions'.");
            return;
        }

        string cleaned = raw.Trim().Trim('`').Trim().ToLowerInvariant();
        if (cleaned is not ("none" or "required"))
        {
            errors.Add($"Line {lineNumber}: Invalid '- Tenant:' value '{cleaned}'. Expected one of: none, required.");
            return;
        }

        tenantRequirement = cleaned;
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
        if (TryStripPrefix(body, "SMT mode:", out _) || TryStripPrefix(body, "Arithmetic:", out _))
        {
            errors.Add($"Line {lineNumber}: Removed VerifiedMark v0.1 overflow directive alias ('SMT mode:' / 'Arithmetic:') in '## Limits'; use '- Overflow: unbounded | checked | bv'.");
            return;
        }

        if (!TryStripPrefix(body, "Overflow:", out string raw))
        {
            errors.Add($"Line {lineNumber}: Unrecognized limit directive '{trimmed}' in '## Limits'. Expected '- Overflow: unbounded | checked | bv'.");
            return;
        }

        if (hasExplicitOverflow)
        {
            errors.Add($"Line {lineNumber}: Duplicate '- Overflow:' directive in '## Limits'.");
            return;
        }

        string cleaned = raw.Trim().Trim('`').Trim().ToLowerInvariant();
        if (cleaned is not ("unbounded" or "checked" or "bv"))
        {
            errors.Add($"Line {lineNumber}: Invalid overflow mode '{cleaned}'. Expected one of: unbounded, checked, bv.");
            return;
        }

        hasExplicitOverflow = true;
    }

    private static bool TryStripPrefix(string body, string prefix, out string rest)
    {
        if (body.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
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

    private static bool IsUnsafePath(string path) => !SpecFederationValidator.IsSafeRelativePath(path, allowParentTraversal: false);
}
