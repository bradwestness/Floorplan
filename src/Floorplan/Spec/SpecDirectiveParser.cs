namespace Floorplan.Spec;

/// <summary>
/// Parses top-level <c>## Permissions</c> and <c>## Limits</c> directive bullets.
/// </summary>
internal static class SpecDirectiveParser
{
    public static void ParsePermissionLine(SpecParseState state, string trimmed, int lineNumber)
    {
        SpecPermissionMode requestedMode;
        List<string> target;
        if (TryStripDirectivePrefix(trimmed, "Only:", out string raw))
        {
            requestedMode = SpecPermissionMode.Only;
            target = state.Permissions;
        }
        else if (TryStripDirectivePrefix(trimmed, "Allow:", out raw)
            || TryStripDirectivePrefix(trimmed, "Allows:", out raw))
        {
            requestedMode = SpecPermissionMode.Allow;
            target = state.Permissions;
        }
        else if (TryStripDirectivePrefix(trimmed, "Deny:", out raw)
            || TryStripDirectivePrefix(trimmed, "Denies:", out raw)
            || TryStripDirectivePrefix(trimmed, "Forbid:", out raw)
            || TryStripDirectivePrefix(trimmed, "Forbids:", out raw))
        {
            requestedMode = SpecPermissionMode.Deny;
            target = state.DeniedPermissions;
        }
        else
        {
            return;
        }

        List<string> parsedItems = ParseCapabilityList(raw);
        if (parsedItems.Count == 0)
        {
            throw new SpecParseException("Permission directive must declare at least one capability.", lineNumber);
        }

        ApplyPermissionMode(state, requestedMode, lineNumber);
        target.AddRange(parsedItems);
    }

    public static void ParseLimitLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!TryStripDirectivePrefix(trimmed, "Overflow:", out string raw)
            && !TryStripDirectivePrefix(trimmed, "SMT mode:", out raw)
            && !TryStripDirectivePrefix(trimmed, "Arithmetic:", out raw))
        {
            return;
        }

        if (state.HasExplicitOverflow)
        {
            throw new SpecParseException("Duplicate '- Overflow:' directive in '## Limits'.", lineNumber);
        }

        string cleaned = raw.Trim().Trim('`').Trim().ToLowerInvariant();
        if (!SpecSyntaxRules.IsValidOverflowMode(cleaned))
        {
            throw new SpecParseException(
                $"Invalid overflow mode '{cleaned}'. Expected one of: unbounded, int, checked, bv32, bv64.",
                lineNumber);
        }

        state.Overflow = SpecSyntaxRules.ClassifyOverflowMode(cleaned);
        state.HasExplicitOverflow = true;
    }

    private static List<string> ParseCapabilityList(string raw)
    {
        List<string> items = [];
        foreach (string item in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = item.Trim().Trim('`').Trim();
            if (cleaned.Length > 0)
            {
                items.Add(cleaned);
            }
        }

        return items;
    }

    private static void ApplyPermissionMode(SpecParseState state, SpecPermissionMode requestedMode, int lineNumber)
    {
        if (requestedMode == SpecPermissionMode.Only)
        {
            if (state.PermissionMode == SpecPermissionMode.Only)
            {
                throw new SpecParseException("Duplicate '- Only:' permission directive is not allowed.", lineNumber);
            }

            if (state.PermissionMode == SpecPermissionMode.Allow)
            {
                throw new SpecParseException("Cannot mix '- Only:' and '- Allow:' permission directives.", lineNumber);
            }

            state.PermissionMode = SpecPermissionMode.Only;
            return;
        }

        if (requestedMode == SpecPermissionMode.Allow)
        {
            if (state.PermissionMode == SpecPermissionMode.Only)
            {
                throw new SpecParseException("Cannot mix '- Only:' and '- Allow:' permission directives.", lineNumber);
            }

            state.PermissionMode = SpecPermissionMode.Allow;
            return;
        }

        if (state.PermissionMode == SpecPermissionMode.Unspecified)
        {
            state.PermissionMode = SpecPermissionMode.Deny;
        }
    }

    private static bool TryStripDirectivePrefix(string trimmed, string prefix, out string remainder)
    {
        remainder = string.Empty;
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string body = trimmed[2..].TrimStart();
        if (!body.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        remainder = body[prefix.Length..].Trim();
        return true;
    }
}
