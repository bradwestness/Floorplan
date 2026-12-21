using System.Globalization;

namespace Floorplan.Spec;

/// <summary>
/// Parses VerifiedMark Core v0.2 sections (<c>## Constants</c>, <c>## Invariants</c>,
/// <c>## Expect Failure</c>) and <c>####</c> function subsections (<c>State Machine</c>,
/// <c>Fuzz</c>, <c>Case</c>, <c>Scenario</c>).
/// </summary>
internal static class SpecLevel2Parser
{
    private static readonly HashSet<string> SupportedFuzzKinds = new(StringComparer.Ordinal)
    {
        "int",
        "long",
        "bytes",
        "ascii",
        "string",
        "buf",
    };

    public static void ParseConstantLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!SpecParser.TryUnwrapBackticks(body, out string inner))
        {
            throw new SpecParseException($"Invalid constant declaration '{trimmed}'. Expected '- `NAME = VALUE`'.", lineNumber);
        }

        int eq = inner.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0 || eq >= inner.Length - 1)
        {
            throw new SpecParseException($"Invalid constant declaration '{trimmed}'. Expected '- `NAME = VALUE`'.", lineNumber);
        }

        string name = inner[..eq].Trim();
        string rawValue = inner[(eq + 1)..].Trim();
        if (!SpecParser.IsValidIdentifier(name) || rawValue.Length == 0)
        {
            throw new SpecParseException($"Invalid constant name or value in '{trimmed}'.", lineNumber);
        }

        if (string.Equals(name, "result", StringComparison.Ordinal))
        {
            throw new SpecParseException("Constant cannot be named 'result' (reserved for postconditions).", lineNumber);
        }

        if (!state.ConstantNames.Add(name))
        {
            throw new SpecParseException($"Duplicate constant '{name}'.", lineNumber);
        }

        state.Constants.Add(new SpecConstant(name, rawValue, lineNumber));
    }

    public static void ParseInvariantLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!body.StartsWith('`'))
        {
            throw new SpecParseException($"Invalid invariant declaration '{trimmed}'. Expected '- `TypeName`: `expr`'.", lineNumber);
        }

        int endType = body.IndexOf('`', 1);
        if (endType <= 1)
        {
            throw new SpecParseException($"Invalid invariant type name in '{trimmed}'.", lineNumber);
        }

        string typeName = body[1..endType].Trim();
        string rest = body[(endType + 1)..].TrimStart();
        if (!rest.StartsWith(':') || !SpecParser.TryUnwrapBackticks(rest[1..].Trim(), out string expr))
        {
            throw new SpecParseException($"Invalid invariant expression in '{trimmed}'. Expected '- `TypeName`: `expr`'.", lineNumber);
        }

        if (!SpecParser.IsValidIdentifier(typeName))
        {
            throw new SpecParseException($"Invalid invariant target type identifier '{typeName}'.", lineNumber);
        }

        state.Invariants.Add(new SpecInvariant(typeName, expr, lineNumber));
    }

    public static void BeginFunctionSubSection(SpecParseState state, SpecFunctionBuilder fn, string heading, int lineNumber)
    {
        state.EnsureNoPendingStateTarget();
        fn.FlushSubSection();

        if (string.Equals(heading, "State Machine", StringComparison.Ordinal))
        {
            fn.SubSection = FunctionSubSection.StateMachine;
            state.SetPendingStateTarget(fn.Name, lineNumber, isImplicit: true);
            return;
        }

        if (string.Equals(heading, "Fuzz", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz ", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz(", StringComparison.Ordinal))
        {
            fn.SubSection = FunctionSubSection.Fuzz;
            fn.CurrentFuzz = ParseFuzzHeader(heading, lineNumber);
            return;
        }

        if (heading.StartsWith("Case:", StringComparison.Ordinal))
        {
            string label = heading[5..].Trim();
            fn.SubSection = FunctionSubSection.Case;
            fn.CurrentCase = new SpecCaseBuilder(label, lineNumber);
            return;
        }

        if (heading.StartsWith("Scenario:", StringComparison.Ordinal))
        {
            string label = heading[9..].Trim();
            fn.SubSection = FunctionSubSection.Scenario;
            fn.CurrentScenario = new SpecScenarioBuilder(label, lineNumber);
            return;
        }

        if (string.Equals(heading, "Simulate", StringComparison.Ordinal)
            || heading.StartsWith("Simulate ", StringComparison.Ordinal)
            || heading.StartsWith("Simulate(", StringComparison.Ordinal))
        {
            fn.SubSection = FunctionSubSection.Simulate;
            fn.CurrentSimulation = SpecSimulateParser.ParseHeader(heading, lineNumber);
            return;
        }

        if (string.Equals(heading, "Sequence", StringComparison.Ordinal)
            || heading.StartsWith("Sequence:", StringComparison.Ordinal))
        {
            fn.SubSection = FunctionSubSection.Sequence;
            int colon = heading.IndexOf(':', StringComparison.Ordinal);
            state.CurrentSequenceLabel = colon >= 0 ? heading[(colon + 1)..].Trim() : fn.Name;
            state.CurrentSequenceSeed = null;
        }
    }

    public static void ParseFunctionSubSectionLine(SpecParseState state, SpecFunctionBuilder fn, string trimmed, int lineNumber)
    {
        switch (fn.SubSection)
        {
            case FunctionSubSection.None:
                break;
            case FunctionSubSection.StateMachine:
                ParseStateMachineDirective(state, trimmed, lineNumber);
                break;
            case FunctionSubSection.Fuzz:
                if (fn.CurrentFuzz is not null)
                {
                    ParseFuzzPropertyLine(fn.CurrentFuzz, trimmed, lineNumber);
                }

                break;
            case FunctionSubSection.Case:
                if (fn.CurrentCase is not null)
                {
                    ParseCaseLine(fn, fn.CurrentCase, trimmed, lineNumber);
                }

                break;
            case FunctionSubSection.Scenario:
                if (fn.CurrentScenario is not null)
                {
                    ParseScenarioLine(fn.CurrentScenario, trimmed, lineNumber);
                }

                break;
            case FunctionSubSection.Simulate:
                if (fn.CurrentSimulation is not null)
                {
                    SpecSimulateParser.ParsePropertyLine(fn.CurrentSimulation, trimmed, lineNumber);
                }

                break;
            case FunctionSubSection.Sequence:
                SpecDirectiveParser.ParseSequenceDirective(state, trimmed, lineNumber);
                break;
        }
    }

    public static void ParseStateMachineDirective(SpecParseState state, string trimmed, int lineNumber)
    {
        if (SpecParser.TryStripBulletPrefix(trimmed, "Verify:", out string rawVerify))
        {
            string methodName = rawVerify.Trim('`', ' ');
            if (!SpecParser.IsValidIdentifier(methodName))
            {
                throw new SpecParseException($"Invalid FSM target method identifier '{methodName}'.", lineNumber);
            }

            state.SetPendingStateTarget(methodName, lineNumber, isImplicit: false);
            return;
        }

        if (SpecParser.TryStripBulletPrefix(trimmed, "Terminal check:", out string rawTerm))
        {
            string methodName = rawTerm.Trim('`', ' ');
            if (!SpecParser.IsValidIdentifier(methodName))
            {
                throw new SpecParseException($"Invalid FSM terminal check method identifier '{methodName}'.", lineNumber);
            }

            if (state.PendingTerminalCheckMethod is not null)
            {
                throw new SpecParseException(
                    $"Duplicate '- Terminal check:' directive for '{methodName}'; previous directive on line {state.PendingTerminalCheckLine} was not followed by a 'stateDiagram-v2' Mermaid block.",
                    lineNumber);
            }

            state.PendingTerminalCheckMethod = methodName;
            state.PendingTerminalCheckLine = lineNumber;
        }
    }

    public static void ValidateAtFileValue(string rawValue, int lineNumber)
    {
        string text = SpecParser.TryUnwrapBackticks(rawValue.Trim(), out string unwrapped) ? unwrapped : rawValue;
        int searchFrom = 0;
        while (searchFrom < text.Length)
        {
            int idx = text.IndexOf("@file(", searchFrom, StringComparison.Ordinal);
            if (idx < 0)
            {
                return;
            }

            int quoteStart = idx + 6;
            while (quoteStart < text.Length && char.IsWhiteSpace(text[quoteStart]))
            {
                quoteStart++;
            }

            if (quoteStart >= text.Length || text[quoteStart] != '"')
            {
                throw new SpecParseException("Invalid '@file(...)' fixture path. Expected '@file(\"relative/path\")'.", lineNumber);
            }

            int quoteEnd = text.IndexOf('"', quoteStart + 1);
            if (quoteEnd < 0)
            {
                throw new SpecParseException("Unterminated '@file(...)' fixture path string.", lineNumber);
            }

            int closeParen = quoteEnd + 1;
            while (closeParen < text.Length && char.IsWhiteSpace(text[closeParen]))
            {
                closeParen++;
            }

            if (closeParen >= text.Length || text[closeParen] != ')')
            {
                throw new SpecParseException("Missing closing ')' on '@file(...)' fixture path.", lineNumber);
            }

            string path = text[(quoteStart + 1)..quoteEnd];
            if (!SpecTextHelper.IsSafeRelativePath(path, allowParentTraversal: false))
            {
                throw new SpecParseException(
                    $"Unsafe '@file(\"{path}\")' fixture path: absolute paths, drive qualifiers, control characters, and '..' traversal are forbidden.",
                    lineNumber);
            }

            searchFrom = closeParen + 1;
        }
    }

    private static SpecFuzzBuilder ParseFuzzHeader(string heading, int lineNumber)
    {
        int open = heading.IndexOf('(', StringComparison.Ordinal);
        int close = heading.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            throw new SpecParseException($"Invalid '#### Fuzz' heading '{heading}'. Expected 'Fuzz (N runs, `x`: int(lo..=hi))'.", lineNumber);
        }

        string inside = heading[(open + 1)..close];
        List<string> parts = SpecV03Validator.SplitTopLevelCommas(inside);
        if (parts.Count < 2 || !parts[0].EndsWith(" runs", StringComparison.Ordinal))
        {
            throw new SpecParseException($"Invalid '#### Fuzz' header '{heading}'. Expected '<N> runs' followed by generators.", lineNumber);
        }

        string runsToken = parts[0][..^5].Trim();
        if (!int.TryParse(runsToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int runs) || runs is < 1 or > 10_000)
        {
            throw new SpecParseException($"Invalid fuzz run count '{runsToken}' (must be 1..10000).", lineNumber);
        }

        var drafts = new List<SpecFuzzGeneratorDraft>(parts.Count - 1);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i < parts.Count; i++)
        {
            SpecFuzzGeneratorDraft draft = ParseFuzzGeneratorDraft(parts[i], lineNumber);
            if (!seenNames.Add(draft.Name))
            {
                throw new SpecParseException($"Duplicate fuzz variable '{draft.Name}'.", lineNumber);
            }

            drafts.Add(draft);
        }

        return new SpecFuzzBuilder(runs, drafts, lineNumber);
    }

    private static SpecFuzzGeneratorDraft ParseFuzzGeneratorDraft(string raw, int lineNumber)
    {
        int colon = raw.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon >= raw.Length - 1)
        {
            throw new SpecParseException($"Invalid fuzz generator '{raw}'. Expected '`name`: kind(lo..=hi)'.", lineNumber);
        }

        string name = raw[..colon].Trim('`', ' ');
        if (!SpecParser.IsValidIdentifier(name))
        {
            throw new SpecParseException($"Invalid fuzz variable identifier '{name}'.", lineNumber);
        }

        string spec = raw[(colon + 1)..].Trim();
        int open = spec.IndexOf('(', StringComparison.Ordinal);
        int close = spec.LastIndexOf(')');
        if (open <= 0 || close != spec.Length - 1)
        {
            throw new SpecParseException($"Invalid fuzz generator spec '{spec}'. Expected 'kind(lo..=hi)'.", lineNumber);
        }

        string kind = spec[..open].Trim();
        if (!SupportedFuzzKinds.Contains(kind))
        {
            throw new SpecParseException($"Unsupported fuzz generator kind '{kind}'.", lineNumber);
        }

        string insideArgs = spec[(open + 1)..close];
        if (string.Equals(kind, "buf", StringComparison.Ordinal))
        {
            List<string> rangeParts = SpecV03Validator.SplitTopLevelCommas(insideArgs);
            if (rangeParts.Count != 2
                || !TrySplitRange(rangeParts[0], out string lenLo, out string lenHi)
                || !TrySplitRange(rangeParts[1], out string valLo, out string valHi))
            {
                throw new SpecParseException($"Invalid fuzz 'buf' bounds '{insideArgs}'. Expected 'buf(len_lo..=len_hi, val_lo..=val_hi)'.", lineNumber);
            }

            return new SpecFuzzGeneratorDraft(name, kind, lenLo, lenHi, valLo, valHi, lineNumber);
        }

        if (!TrySplitRange(insideArgs, out string lo, out string hi))
        {
            throw new SpecParseException($"Invalid fuzz range '{insideArgs}'. Expected 'lo..=hi'.", lineNumber);
        }

        return new SpecFuzzGeneratorDraft(name, kind, lo, hi, null, null, lineNumber);
    }

    private static bool TrySplitRange(string range, out string lo, out string hi)
    {
        int dots = range.IndexOf("..=", StringComparison.Ordinal);
        if (dots <= 0 || dots + 3 >= range.Length)
        {
            lo = string.Empty;
            hi = string.Empty;
            return false;
        }

        lo = range[..dots].Trim();
        hi = range[(dots + 3)..].Trim();
        return lo.Length > 0 && hi.Length > 0;
    }

    private static void ParseFuzzPropertyLine(SpecFuzzBuilder fuzz, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        if (!SpecParser.TryUnwrapBackticks(trimmed[2..].Trim(), out string expr))
        {
            throw new SpecParseException($"Invalid fuzz property '{trimmed}'. Expected '- `expr`'.", lineNumber);
        }

        fuzz.Expressions.Add(expr);
    }

    private static void ParseCaseLine(SpecFunctionBuilder fn, SpecCaseBuilder currentCase, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!body.StartsWith('`'))
        {
            return;
        }

        int endKey = body.IndexOf('`', 1);
        if (endKey <= 1)
        {
            throw new SpecParseException($"Invalid '#### Case:' binding '{trimmed}'.", lineNumber);
        }

        string key = body[1..endKey].Trim();
        string rest = body[(endKey + 1)..].TrimStart();
        if (!rest.StartsWith(':'))
        {
            throw new SpecParseException($"Invalid '#### Case:' binding '{trimmed}'. Expected '- `name`: `value`'.", lineNumber);
        }

        ValidateCaseBindingKey(fn, currentCase, key, lineNumber);

        string valuePart = rest[1..].Trim();
        if (valuePart.Length == 0)
        {
            currentCase.PendingFenceKey = key;
            return;
        }

        string unwrapped = SpecParser.TryUnwrapBackticks(valuePart, out string inner) ? inner : valuePart;
        ValidateAtFileValue(unwrapped, lineNumber);
        currentCase.Bindings[key] = unwrapped;
        currentCase.PendingFenceKey = null;
    }

    private static void ValidateCaseBindingKey(SpecFunctionBuilder fn, SpecCaseBuilder currentCase, string key, int lineNumber)
    {
        if (string.Equals(key, "returns", StringComparison.Ordinal))
        {
            if (currentCase.Bindings.Keys.Any(k => k.StartsWith("returns.", StringComparison.Ordinal)))
            {
                throw new SpecParseException("Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.", lineNumber);
            }

            return;
        }

        if (key.StartsWith("returns.", StringComparison.Ordinal))
        {
            if (currentCase.Bindings.ContainsKey("returns"))
            {
                throw new SpecParseException("Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.", lineNumber);
            }

            string fieldPath = key[8..];
            if (fieldPath.Length == 0 || !fieldPath.Split('.').All(SpecParser.IsValidIdentifier))
            {
                throw new SpecParseException($"Invalid field path '{key}' in '#### Case:' binding.", lineNumber);
            }

            return;
        }

        if (key.StartsWith("after ", StringComparison.Ordinal))
        {
            string target = key[6..].Trim();
            string[] parts = target.Split('.');
            if (parts.Length == 0 || !parts.All(SpecParser.IsValidIdentifier))
            {
                throw new SpecParseException($"Invalid post-call assertion target '{key}' in '#### Case:' binding.", lineNumber);
            }

            string paramName = parts[0];
            if (!fn.Parameters.Any(p => string.Equals(p.Name, paramName, StringComparison.Ordinal)))
            {
                throw new SpecParseException($"Unknown parameter '{paramName}' in '#### Case:' binding '{key}'.", lineNumber);
            }
        }
    }

    private static void ParseScenarioLine(SpecScenarioBuilder scenario, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        if (TryExtractScenarioClause(trimmed, "Given ", out string givenExpr))
        {
            ValidateAtFileValue(givenExpr, lineNumber);
            scenario.Steps.Add(new SpecScenarioStep("Given", givenExpr, lineNumber));
            return;
        }

        if (TryExtractScenarioClause(trimmed, "When ", out string whenExpr))
        {
            ValidateAtFileValue(whenExpr, lineNumber);
            scenario.Steps.Add(new SpecScenarioStep("When", whenExpr, lineNumber));
            return;
        }

        if (TryExtractScenarioClause(trimmed, "Then ", out string thenExpr))
        {
            ValidateAtFileValue(thenExpr, lineNumber);
            SpecV03Validator.ValidateScenarioThenClause(thenExpr, lineNumber);
            scenario.Steps.Add(new SpecScenarioStep("Then", thenExpr, lineNumber));
            return;
        }

        if (TryExtractScenarioClause(trimmed, "Fault ", out string faultExpr))
        {
            scenario.Steps.Add(new SpecScenarioStep("Fault", faultExpr, lineNumber));
            return;
        }

        throw new SpecParseException(
            $"Invalid scenario step '{trimmed}'. Expected '- Given `...`', '- When `...`', '- Then `...`', or '- Fault `...`'.",
            lineNumber);
    }

    private static bool TryExtractScenarioClause(string trimmed, string keyword, out string expr)
    {
        expr = string.Empty;
        return SpecParser.TryStripBulletPrefix(trimmed, keyword, out string body)
            && SpecParser.TryUnwrapBackticks(body, out expr);
    }
}
