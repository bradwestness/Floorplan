namespace Floorplan.Spec;

/// <summary>
/// Parses VerifiedMark Core v0.2 <c>## Implements</c>, <c>## Bindings</c>, and <c>## Imports</c> section bullets.
/// </summary>
internal static class SpecFederationParser
{
    public static void ParseImplementsLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!TryReadBacktickSpan(body, 0, out string first, out int nextPos))
        {
            throw new SpecParseException(
                $"Invalid '## Implements' entry '{trimmed}'. Expected '- `Type` : `interface`' or '- `interface`'.",
                lineNumber);
        }

        string rest = body[nextPos..].Trim();
        if (rest.Length == 0)
        {
            ValidateTargetToken(first, "interface", lineNumber);
            state.Implements.Add(new SpecImplements(null, first, lineNumber));
            return;
        }

        if (!rest.StartsWith(':'))
        {
            throw new SpecParseException(
                $"Invalid '## Implements' entry '{trimmed}'. Expected ':' between concrete type and interface.",
                lineNumber);
        }

        string afterColon = rest[1..].Trim();
        if (!TryReadBacktickSpan(afterColon, 0, out string iface, out int endPos) || afterColon[endPos..].Trim().Length > 0)
        {
            throw new SpecParseException(
                $"Invalid '## Implements' entry '{trimmed}'. Expected '- `Type` : `interface`'.",
                lineNumber);
        }

        ValidateTargetToken(first, "concrete target", lineNumber);
        ValidateTargetToken(iface, "interface", lineNumber);
        state.Implements.Add(new SpecImplements(first, iface, lineNumber));
    }

    public static void ParseBindingLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!TryReadBacktickSpan(body, 0, out string iface, out int nextPos))
        {
            throw new SpecParseException(
                $"Invalid '## Bindings' entry '{trimmed}'. Expected '- `interface` = `implementation`'.",
                lineNumber);
        }

        string rest = body[nextPos..].Trim();
        if (!rest.StartsWith('='))
        {
            throw new SpecParseException(
                $"Invalid '## Bindings' entry '{trimmed}'. Expected '=' between interface and implementation.",
                lineNumber);
        }

        string afterEq = rest[1..].Trim();
        if (!TryReadBacktickSpan(afterEq, 0, out string impl, out int endPos) || afterEq[endPos..].Trim().Length > 0)
        {
            throw new SpecParseException(
                $"Invalid '## Bindings' entry '{trimmed}'. Expected '- `interface` = `implementation`'.",
                lineNumber);
        }

        ValidateTargetToken(iface, "interface", lineNumber);
        ValidateTargetToken(impl, "implementation", lineNumber);

        if (!state.BindingInterfaces.Add(iface))
        {
            throw new SpecParseException(
                $"Duplicate '## Bindings' target interface '{iface}'. Use '## Implements' for many-to-many conformance.",
                lineNumber);
        }

        state.Bindings.Add(new SpecBinding(iface, impl, lineNumber));
    }

    public static void ParseImportLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!TryReadBacktickSpan(body, 0, out string first, out int nextPos))
        {
            throw new SpecParseException(
                $"Invalid '## Imports' entry '{trimmed}'. Expected '- `alias` from `path`' or '- `path` (allow: `...`)'.",
                lineNumber);
        }

        string rest = body[nextPos..].Trim();
        string? alias = null;
        string path;
        if (rest.StartsWith("from ", StringComparison.Ordinal))
        {
            if (!SpecParser.IsValidIdentifier(first))
            {
                throw new SpecParseException($"Invalid import alias identifier '{first}'.", lineNumber);
            }

            alias = first;
            string afterFrom = rest[5..].Trim();
            if (!TryReadBacktickSpan(afterFrom, 0, out path, out int pathEnd))
            {
                throw new SpecParseException(
                    $"Invalid '## Imports' entry '{trimmed}'. Expected backtick-wrapped path after 'from'.",
                    lineNumber);
            }

            rest = afterFrom[pathEnd..].Trim();
        }
        else
        {
            path = first;
        }

        if (!SpecTextHelper.IsSafeRelativePath(path, allowParentTraversal: true))
        {
            throw new SpecParseException(
                $"Unsafe '## Imports' path '{path}': must be a non-empty relative path without leading/trailing whitespace, control characters, drive qualifiers, or leading '/' / '\\'.",
                lineNumber);
        }

        List<string> allowed = ParseOptionalAllowClause(rest, trimmed, lineNumber);
        state.Imports.Add(new SpecImport(alias, path, allowed, lineNumber));
    }

    private static List<string> ParseOptionalAllowClause(string rest, string original, int lineNumber)
    {
        if (rest.Length == 0)
        {
            return [];
        }

        if (!rest.StartsWith('(') || !rest.EndsWith(')'))
        {
            throw new SpecParseException(
                $"Unexpected trailing text '{rest}' in '## Imports' entry '{original}'. Expected optional '(allow: `...`)'.",
                lineNumber);
        }

        string inside = rest[1..^1].Trim();
        if (!inside.StartsWith("allow:", StringComparison.OrdinalIgnoreCase))
        {
            throw new SpecParseException(
                $"Invalid import modifier '({inside})' in '{original}'. Expected '(allow: `...`)'.",
                lineNumber);
        }

        string rawCaps = inside[6..].Trim();
        List<string> caps = [];
        foreach (string part in rawCaps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = part.Trim().Trim('`').Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (PermissionRules.IsRemovedCapabilityAlias(cleaned.ToLowerInvariant()))
            {
                throw new SpecParseException(
                    $"Removed VerifiedMark v0.1 capability alias '{cleaned}' is not allowed in '## Imports'.",
                    lineNumber);
            }

            caps.Add(cleaned);
        }

        if (caps.Count == 0)
        {
            throw new SpecParseException($"Import '(allow: ...)' clause in '{original}' must list at least one capability.", lineNumber);
        }

        return caps;
    }

    private static void ValidateTargetToken(string token, string role, int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new SpecParseException($"Empty {role} identifier in declaration.", lineNumber);
        }

        foreach (char ch in token)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                throw new SpecParseException($"Invalid {role} target '{token}': whitespace and control characters are not allowed.", lineNumber);
            }
        }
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

        inner = text[(start + 1)..close];
        endPos = close + 1;
        return true;
    }
}
