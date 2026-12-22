namespace Floorplan.Spec;

/// <summary>
/// Enforces VerifiedMark Core v0.5 parse-time rules: <c>- Unchecked: `&lt;reason&gt;`</c> directives,
/// §6.1 no silent prose on <c>## Behavior</c> exports, §6.5 balanced concrete-only <c>bool</c>
/// coverage, and §6.3 quantifier/permutation arity and binder validation.
/// </summary>
internal static class SpecV05Validator
{
    public static bool TryParseUncheckedBullet(
        SpecSectionKind section,
        SpecFunctionBuilder builder,
        string trimmed,
        int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterDash = trimmed[2..].TrimStart();
        if (!afterDash.StartsWith("Unchecked:", StringComparison.Ordinal)
            && !afterDash.StartsWith("Unchecked ", StringComparison.Ordinal)
            && !string.Equals(afterDash, "Unchecked", StringComparison.Ordinal))
        {
            return false;
        }

        if (section != SpecSectionKind.Behavior)
        {
            throw new SpecParseException(
                "'- Unchecked:' is valid only on '## Behavior' exports, not '## Interface' or '## Tests'.",
                lineNumber);
        }

        if (!afterDash.StartsWith("Unchecked:", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                $"Invalid '- Unchecked:' directive '{trimmed}'. Expected '- Unchecked: `<reason>`'.",
                lineNumber);
        }

        string rawReason = afterDash[10..].Trim();
        if (!SpecParser.TryUnwrapBackticks(rawReason, out string reason))
        {
            throw new SpecParseException(
                $"'- Unchecked:' requires a non-empty backtick-delimited reason string (got '{trimmed}').",
                lineNumber);
        }

        if (builder.UncheckedReason is not null)
        {
            throw new SpecParseException(
                $"Duplicate '- Unchecked:' directive on function '{builder.Name}'.",
                lineNumber);
        }

        builder.UncheckedReason = reason;
        return true;
    }

    public static void ValidateBehaviorExports(SpecParseState state)
    {
        SpecDocumentKind kind = state.DeclaredDocumentKind ?? SpecDocumentKind.Behavior;
        if (kind != SpecDocumentKind.Behavior || state.Functions.Count == 0)
        {
            return;
        }

        HashSet<string> diagramMethods = CollectDiagramMethods(state);
        bool hasUnboundStateMachine = state.StateMachines.Any(static fsm => string.IsNullOrWhiteSpace(fsm.TargetMethod));
        HashSet<string> invariantTypes = new(state.Invariants.Select(static inv => inv.TypeName), StringComparer.Ordinal);
        Dictionary<string, string> constantMap = BuildConstantMap(state.Constants);

        foreach (SpecFunction fn in state.Functions)
        {
            bool hasPostcondition = fn.Contracts.Any(static c => c.Kind is SpecContractKind.Returns or SpecContractKind.WhenThen);
            bool hasInvariantObligation = HasInvariantTypeReference(fn, invariantTypes);
            bool inDiagram = diagramMethods.Contains(fn.Name) || (hasUnboundStateMachine && fn.Parameters.Count == 2);

            if (!HasVerificationObligation(fn, hasPostcondition, hasInvariantObligation, inDiagram))
            {
                throw new SpecParseException(
                    $"Behavior export '{fn.Name}' has no postcondition, executable check, diagram participation, or '- Unchecked: `<reason>`' opt-out (Core v0.5 §6.1).",
                    fn.LineNumber);
            }

            if (RequiresBalancedBoolExamples(fn, hasPostcondition, hasInvariantObligation, inDiagram))
            {
                ValidateBalancedBoolExamples(fn, constantMap);
            }
        }
    }

    private static bool HasVerificationObligation(SpecFunction fn, bool hasPostcondition, bool hasInvariantObligation, bool inDiagram)
    {
        return hasPostcondition
            || hasInvariantObligation
            || fn.Examples is { Rows.Count: > 0 }
            || fn.Cases.Count > 0
            || fn.Scenarios.Count > 0
            || fn.FuzzProperties.Count > 0
            || fn.Simulations.Count > 0
            || inDiagram
            || fn.UncheckedReason is not null;
    }

    private static bool RequiresBalancedBoolExamples(SpecFunction fn, bool hasPostcondition, bool hasInvariantObligation, bool inDiagram)
    {
        return IsBoolReturnType(fn.ReturnType)
            && fn.UncheckedReason is null
            && !hasPostcondition
            && !hasInvariantObligation
            && fn.Scenarios.Count == 0
            && fn.FuzzProperties.Count == 0
            && fn.Simulations.Count == 0
            && !inDiagram;
    }

    private static bool HasInvariantTypeReference(SpecFunction fn, HashSet<string> invariantTypes)
    {
        if (invariantTypes.Count == 0)
        {
            return false;
        }

        if (MatchesInvariantType(fn.ReturnType, invariantTypes))
        {
            return true;
        }

        foreach (SpecParameter p in fn.Parameters)
        {
            if (MatchesInvariantType(p.TypeName, invariantTypes))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesInvariantType(string rawType, HashSet<string> invariantTypes)
    {
        string cleaned = rawType.Trim();
        if (cleaned.StartsWith("mut ", StringComparison.Ordinal))
        {
            cleaned = cleaned[4..].Trim();
        }

        cleaned = cleaned.TrimEnd('?');
        return invariantTypes.Contains(cleaned);
    }

    public static void ValidateQuantifierAndPermutationCalls(string expression, int lineNumber)
    {
        int i = 0;
        while (i < expression.Length)
        {
            char ch = expression[i];
            if (ch is '"' or '\'')
            {
                i = SkipQuotedString(expression, i);
                continue;
            }

            if (SpecSyntaxRules.IsAsciiIdentStart(ch))
            {
                int start = i;
                i++;
                while (i < expression.Length && SpecSyntaxRules.IsAsciiIdentPart(expression[i]))
                {
                    i++;
                }

                bool isMember = start > 0 && expression[start - 1] == '.';
                string name = expression[start..i];
                if (!isMember && name is "forall" or "exists" or "count" or "permutation")
                {
                    int open = SkipSpaces(expression, i);
                    if (open < expression.Length && expression[open] == '(')
                    {
                        ValidateCallSyntax(name, expression, open, lineNumber);
                    }
                }

                continue;
            }

            i++;
        }
    }

    public static bool IsBoolReturnType(string returnType)
    {
        string trimmed = returnType.Trim();
        return string.Equals(trimmed, "bool", StringComparison.Ordinal)
            || string.Equals(trimmed, "Boolean", StringComparison.Ordinal)
            || string.Equals(trimmed, "System.Boolean", StringComparison.Ordinal);
    }

    private static void ValidateCallSyntax(string name, string expression, int openParenIndex, int lineNumber)
    {
        int closeParen = FindMatchingParen(expression, openParenIndex);
        if (closeParen < 0)
        {
            throw new SpecParseException($"Unclosed '(' in '{name}(...)' call.", lineNumber);
        }

        string inside = expression[(openParenIndex + 1)..closeParen];
        List<string> args = SplitCallArguments(inside, lineNumber, name);
        if (string.Equals(name, "permutation", StringComparison.Ordinal))
        {
            if (args.Count != 2)
            {
                throw new SpecParseException(
                    $"'permutation' requires exactly 2 arguments (got {args.Count}).",
                    lineNumber);
            }

            return;
        }

        if (args.Count != 4)
        {
            throw new SpecParseException(
                $"'{name}' requires exactly 4 arguments '(i, lo, hi, body)' (got {args.Count}).",
                lineNumber);
        }

        string binder = args[0].Trim();
        if (!SpecParser.IsValidIdentifier(binder) || string.Equals(binder, "result", StringComparison.Ordinal))
        {
            throw new SpecParseException(
                $"'{name}' binder '{binder}' must be a valid identifier and cannot be 'result'.",
                lineNumber);
        }
    }

    private static List<string> SplitCallArguments(string inside, int lineNumber, string fnName)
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
            if (ch is '"' or '\'')
            {
                i = SkipQuotedString(inside, i);
                continue;
            }

            if (ch is '(' or '[' or '{')
            {
                depth++;
            }
            else if (ch is ')' or ']' or '}' && depth > 0)
            {
                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                string part = inside[start..i].Trim();
                if (part.Length == 0)
                {
                    throw new SpecParseException($"Empty argument in '{fnName}(...)' call.", lineNumber);
                }

                args.Add(part);
                start = i + 1;
            }

            i++;
        }

        string tail = inside[start..].Trim();
        if (tail.Length == 0)
        {
            throw new SpecParseException($"Empty trailing argument in '{fnName}(...)' call.", lineNumber);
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
            if (ch is '"' or '\'')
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

    private static int SkipSpaces(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static void ValidateBalancedBoolExamples(SpecFunction fn, Dictionary<string, string> constants)
    {
        bool seenTrue = false;
        bool seenFalse = false;

        if (fn.Examples is { Rows.Count: > 0 } table)
        {
            int retIdx = FindReturnsColumnIndex(table.Headers);
            if (retIdx >= 0)
            {
                foreach (IReadOnlyList<string> row in table.Rows)
                {
                    if (retIdx < row.Count)
                    {
                        RecordBoolOutcome(row[retIdx], constants, ref seenTrue, ref seenFalse);
                    }
                }
            }
        }

        foreach (SpecCaseFixture caseFixture in fn.Cases)
        {
            if (caseFixture.Bindings.TryGetValue("returns", out string? rawRet))
            {
                RecordBoolOutcome(rawRet, constants, ref seenTrue, ref seenFalse);
            }
        }

        if (!seenTrue || !seenFalse)
        {
            string missing = !seenTrue && !seenFalse
                ? "'true' and 'false'"
                : !seenTrue ? "'true'" : "'false'";
            throw new SpecParseException(
                $"Concrete-only bool export '{fn.Name}' must cover both 'true' and 'false' return outcomes (missing {missing}; Core v0.5 §6.5).",
                fn.LineNumber);
        }
    }

    private static void RecordBoolOutcome(string raw, Dictionary<string, string> constants, ref bool seenTrue, ref bool seenFalse)
    {
        string value = raw.Trim().Trim('`').Trim();
        if (constants.TryGetValue(value, out string? resolved))
        {
            value = resolved.Trim().Trim('`').Trim();
        }

        if (string.Equals(value, "true", StringComparison.Ordinal))
        {
            seenTrue = true;
        }
        else if (string.Equals(value, "false", StringComparison.Ordinal))
        {
            seenFalse = true;
        }
    }

    private static int FindReturnsColumnIndex(IReadOnlyList<string> headers)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i].Trim(), "returns", StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static HashSet<string> CollectDiagramMethods(SpecParseState state)
    {
        var methods = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpecStateMachine fsm in state.StateMachines)
        {
            if (!string.IsNullOrWhiteSpace(fsm.TargetMethod))
            {
                methods.Add(fsm.TargetMethod);
            }

            if (!string.IsNullOrWhiteSpace(fsm.TerminalCheckMethod))
            {
                methods.Add(fsm.TerminalCheckMethod);
            }
        }

        foreach (SpecSequence seq in state.Sequences)
        {
            foreach (string rawLine in seq.Lines)
            {
                if (TryExtractSequenceCallMethod(rawLine, out string methodName))
                {
                    methods.Add(methodName);
                }
            }
        }

        return methods;
    }

    internal static bool TryExtractSequenceCallMethod(string line, out string methodName)
    {
        methodName = string.Empty;
        string trimmed = line.Trim();
        if (trimmed.Length == 0
            || trimmed.StartsWith("%%", StringComparison.Ordinal)
            || trimmed.StartsWith("participant ", StringComparison.Ordinal)
            || trimmed.StartsWith("actor ", StringComparison.Ordinal)
            || trimmed.StartsWith("Note ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return false;
        }

        string header = trimmed[..colon];
        if (header.Contains("--", StringComparison.Ordinal) || !header.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        string payload = trimmed[(colon + 1)..].Trim();
        int openParen = payload.IndexOf('(', StringComparison.Ordinal);
        if (openParen <= 0)
        {
            return false;
        }

        string candidate = payload[..openParen].Trim();
        if (!SpecParser.IsValidIdentifier(candidate))
        {
            return false;
        }

        methodName = candidate;
        return true;
    }

    private static Dictionary<string, string> BuildConstantMap(List<SpecConstant> constants)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SpecConstant c in constants)
        {
            map[c.Name] = c.RawValue;
        }

        return map;
    }
}
