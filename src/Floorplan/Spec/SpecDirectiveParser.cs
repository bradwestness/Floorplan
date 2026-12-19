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
        else if (TryStripDirectivePrefix(trimmed, "Allow:", out raw))
        {
            requestedMode = SpecPermissionMode.Allow;
            target = state.Permissions;
        }
        else if (TryStripDirectivePrefix(trimmed, "Deny:", out raw))
        {
            requestedMode = SpecPermissionMode.Deny;
            target = state.DeniedPermissions;
        }
        else if (TryStripDirectivePrefix(trimmed, "Auth:", out raw))
        {
            ParseAuthDirective(state, raw, lineNumber);
            return;
        }
        else if (TryStripDirectivePrefix(trimmed, "Tenant:", out raw))
        {
            ParseTenantDirective(state, raw, lineNumber);
            return;
        }
        else if (trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                $"Unrecognized permission directive '{trimmed}'. Expected '- Only:', '- Allow:', '- Deny:', '- Auth:', or '- Tenant:'.",
                lineNumber);
        }
        else
        {
            return;
        }

        List<string> parsedItems = ParseCapabilityList(raw, lineNumber);
        if (parsedItems.Count == 0)
        {
            throw new SpecParseException("Permission directive must declare at least one capability.", lineNumber);
        }

        ApplyPermissionMode(state, requestedMode, lineNumber);
        target.AddRange(parsedItems);
    }

    public static void ParseLimitLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (TryStripDirectivePrefix(trimmed, "SMT mode:", out _) || TryStripDirectivePrefix(trimmed, "Arithmetic:", out _))
        {
            throw new SpecParseException(
                "Removed VerifiedMark v0.1 overflow directive alias ('SMT mode:' / 'Arithmetic:') in '## Limits'; use '- Overflow: unbounded | checked | bv'.",
                lineNumber);
        }

        if (!TryStripDirectivePrefix(trimmed, "Overflow:", out string raw))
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
                $"Invalid overflow mode '{cleaned}'. Expected one of: unbounded, checked, bv.",
                lineNumber);
        }

        state.Overflow = SpecSyntaxRules.ClassifyOverflowMode(cleaned);
        state.HasExplicitOverflow = true;
    }

    private static List<string> ParseCapabilityList(string raw, int lineNumber)
    {
        List<string> items = [];
        foreach (string item in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = item.Trim().Trim('`').Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (PermissionRules.IsRemovedCapabilityAlias(cleaned.ToLowerInvariant()))
            {
                throw new SpecParseException(
                    $"Removed VerifiedMark v0.1 capability alias '{cleaned}' is not allowed in '## Permissions'. Use canonical Core capabilities (pure, alloc, io, clock, rng, async, fs, http, db, net), 'tenant', or a .NET interface name.",
                    lineNumber);
            }

            items.Add(cleaned);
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

    private static void ParseAuthDirective(SpecParseState state, string raw, int lineNumber)
    {
        if (state.AuthRequirement is not null)
        {
            throw new SpecParseException("Duplicate '- Auth:' directive in '## Permissions'.", lineNumber);
        }

        string normalized = NormalizeAuthValue(raw.Trim().Trim('`').Trim());
        if (!PermissionRules.IsValidAuthRequirement(normalized))
        {
            throw new SpecParseException(
                $"Invalid '- Auth:' value '{normalized}'. Expected one of: none, authenticated, policy:<Name>, role:<Name>.",
                lineNumber);
        }

        state.AuthRequirement = normalized;
    }

    private static void ParseTenantDirective(SpecParseState state, string raw, int lineNumber)
    {
        if (state.TenantRequirement is not null)
        {
            throw new SpecParseException("Duplicate '- Tenant:' directive in '## Permissions'.", lineNumber);
        }

        string cleaned = raw.Trim().Trim('`').Trim().ToLowerInvariant();
        if (!PermissionRules.IsValidTenantRequirement(cleaned))
        {
            throw new SpecParseException(
                $"Invalid '- Tenant:' value '{cleaned}'. Expected one of: none, required.",
                lineNumber);
        }

        state.TenantRequirement = cleaned;
    }

    private static string NormalizeAuthValue(string cleaned)
    {
        if (cleaned.StartsWith("policy:", StringComparison.OrdinalIgnoreCase))
        {
            return "policy:" + cleaned[7..];
        }

        if (cleaned.StartsWith("role:", StringComparison.OrdinalIgnoreCase))
        {
            return "role:" + cleaned[5..];
        }

        return cleaned.ToLowerInvariant();
    }

    private static bool TryStripDirectivePrefix(string trimmed, string prefix, out string remainder)
    {
        remainder = string.Empty;
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string body = trimmed[2..].TrimStart();
        if (!body.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        remainder = body[prefix.Length..].Trim();
        return true;
    }

    public static void TryParseContractBullet(SpecFunctionBuilder builder, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string afterDash = trimmed[2..].TrimStart();
        if (afterDash.StartsWith("Param ", StringComparison.Ordinal))
        {
            return;
        }

        if (afterDash.StartsWith("When ", StringComparison.Ordinal) || string.Equals(afterDash, "When", StringComparison.Ordinal))
        {
            string whenBody = afterDash.Length > 5 ? afterDash[5..].Trim() : string.Empty;
            if (!TryParseWhenReturns(whenBody, out string cond, out string post))
            {
                throw new SpecParseException(
                    $"Invalid '- When' contract clause '{trimmed}'. Expected '- When `<cond>`, returns `<post>`'.",
                    lineNumber);
            }

            if (SpecTextHelper.ContainsBareResult(cond))
            {
                throw new SpecParseException(
                    "'result' is out of scope inside a '- When' condition; it is valid only in the 'returns' postcondition.",
                    lineNumber);
            }

            builder.Contracts.Add(new SpecContract(SpecContractKind.WhenThen, post, cond, lineNumber));
            return;
        }

        if (afterDash.StartsWith("Given ", StringComparison.Ordinal) || string.Equals(afterDash, "Given", StringComparison.Ordinal))
        {
            string givenBody = afterDash.Length > 6 ? afterDash[6..].Trim() : string.Empty;
            if (!SpecParser.TryUnwrapBackticks(givenBody, out string givenExpr))
            {
                throw new SpecParseException(
                    $"Invalid '- Given' contract clause '{trimmed}'. Expected '- Given `<expr>`'.",
                    lineNumber);
            }

            if (SpecTextHelper.ContainsBareResult(givenExpr))
            {
                throw new SpecParseException(
                    "'result' is out of scope inside a '- Given' precondition.",
                    lineNumber);
            }

            builder.Contracts.Add(new SpecContract(SpecContractKind.Given, givenExpr, null, lineNumber));
            return;
        }

        if (afterDash.StartsWith("Returns ", StringComparison.Ordinal) || string.Equals(afterDash, "Returns", StringComparison.Ordinal))
        {
            string returnsBody = afterDash.Length > 8 ? afterDash[8..].Trim() : string.Empty;
            if (!SpecParser.TryUnwrapBackticks(returnsBody, out string returnsExpr))
            {
                throw new SpecParseException(
                    $"Invalid '- Returns' contract clause '{trimmed}'. Expected '- Returns `<expr>`'.",
                    lineNumber);
            }

            builder.Contracts.Add(new SpecContract(SpecContractKind.Returns, returnsExpr, null, lineNumber));
            return;
        }

        if (afterDash.StartsWith("Then ", StringComparison.Ordinal) || string.Equals(afterDash, "Then", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                "'- Then' shorthand in contract clauses was removed in VerifiedMark v0.2; use '- Returns `<expr>`'.",
                lineNumber);
        }

        throw new SpecParseException(
            $"Unrecognized contract bullet '{trimmed}'. Expected '- Given', '- Returns', '- When', or '- Param'.",
            lineNumber);
    }

    private static bool TryParseWhenReturns(string body, out string condition, out string postcondition)
    {
        condition = string.Empty;
        postcondition = string.Empty;

        if (!body.StartsWith('`'))
        {
            return false;
        }

        int endCond = body.IndexOf('`', 1);
        if (endCond <= 1)
        {
            return false;
        }

        string afterCond = body[(endCond + 1)..].TrimStart();
        if (!afterCond.StartsWith(','))
        {
            return false;
        }

        string afterComma = afterCond[1..].TrimStart();
        if (!afterComma.StartsWith("returns ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterKeyword = afterComma[8..].Trim();
        if (!SpecParser.TryUnwrapBackticks(afterKeyword, out postcondition))
        {
            return false;
        }

        condition = body[1..endCond];
        return true;
    }

    private static readonly HashSet<string> CanonicalExpectFailureStages = new(StringComparer.Ordinal)
    {
        "parse",
        "dependencies",
        "check",
        "capabilities",
        "export",
        "proof",
        "budget",
        "scenario",
        "simulate",
        "coverage",
        "mutation",
    };

    public static void ParseExpectFailureLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (state.ExpectFailure is null)
        {
            return;
        }

        if (SpecParser.TryStripBulletPrefix(trimmed, "Stage:", out string rawStage))
        {
            string stage = rawStage.Trim('`', ' ');
            if (stage.Length == 0)
            {
                throw new SpecParseException("'- Stage:' in '## Expect Failure' cannot be empty.", lineNumber);
            }

            if (!CanonicalExpectFailureStages.Contains(stage))
            {
                throw new SpecParseException(
                    $"Unrecognized stage '{stage}' in '## Expect Failure'. Expected one of: parse, dependencies, check, capabilities, export, proof, budget, scenario, simulate, coverage, mutation.",
                    lineNumber);
            }

            state.ExpectFailure.Stage = stage;
            return;
        }

        if (SpecParser.TryStripBulletPrefix(trimmed, "Contains:", out string rawContains))
        {
            state.ExpectFailure.Contains = rawContains.Trim('`', ' ');
        }
    }
}
