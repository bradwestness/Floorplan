namespace Floorplan.Spec;

/// <summary>
/// Parses Executable Markdown (<c>*.cs.md</c>) Floorplan specifications into a <see cref="FloorplanSpec"/> AST.
/// </summary>
public static class SpecParser
{
    /// <summary>
    /// Parses the provided <c>*.cs.md</c> Markdown text.
    /// </summary>
    /// <param name="markdown">Raw Markdown specification content.</param>
    /// <returns>The parsed <see cref="FloorplanSpec"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="markdown"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpecParseException">Thrown when the document violates Floorplan spec syntax.</exception>
    public static FloorplanSpec Parse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var state = new SpecParseState();

        for (int i = 0; i < lines.Length; i++)
        {
            ProcessLine(state, lines[i].Trim(), i + 1);
        }

        if (state.InCodeFence)
        {
            throw new SpecParseException("Unclosed fenced code block.", state.FenceStartLine);
        }

        state.EnsureNoPendingStateTarget();
        state.FlushFunction();

        if (string.IsNullOrWhiteSpace(state.Name))
        {
            throw new SpecParseException("Missing top-level '# <name>' heading.", 1);
        }

        return new FloorplanSpec(
            state.Name,
            string.Join(" ", state.SummaryLines),
            state.Permissions,
            state.Functions,
            state.Overflow,
            state.StateMachines);
    }

    private static void ProcessLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (HandleCodeFenceLine(state, trimmed, lineNumber))
        {
            return;
        }

        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            state.EnsureNoPendingStateTarget();
            state.FlushFunction();
            state.Name = trimmed[2..].Trim();
            state.Section = SpecSectionKind.Header;
            return;
        }

        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            state.EnsureNoPendingStateTarget();
            state.FlushFunction();
            state.Section = SpecSyntaxRules.ClassifySectionHeading(trimmed[3..].Trim());
            return;
        }

        DispatchSectionLine(state, trimmed, lineNumber);
    }

    private static bool HandleCodeFenceLine(SpecParseState state, string trimmed, int lineNumber)
    {
        int backticks = CountLeadingBackticks(trimmed);
        if (state.InCodeFence)
        {
            if (backticks >= state.OpeningFenceLength && backticks == trimmed.Length)
            {
                CloseCodeFence(state);
                return true;
            }

            if (state.IsMermaidFence)
            {
                state.FenceLines.Add((trimmed, lineNumber));
            }

            return true;
        }

        if (backticks >= 3)
        {
            string info = trimmed[backticks..].Trim();
            if (!info.Contains('`', StringComparison.Ordinal))
            {
                bool isMermaid = string.Equals(info, "mermaid", StringComparison.OrdinalIgnoreCase);
                state.BeginCodeFence(isMermaid, lineNumber, backticks);
                return true;
            }
        }

        return false;
    }

    private static void CloseCodeFence(SpecParseState state)
    {
        if (state.IsMermaidFence && state.Section is SpecSectionKind.States or SpecSectionKind.Behavior)
        {
            SpecStateMachine? fsm = MermaidStateDiagramParser.TryParseBlock(
                state.FenceLines,
                state.PendingStateTargetMethod);
            if (fsm is not null)
            {
                state.StateMachines.Add(fsm);
                state.ClearPendingStateTarget();
            }
            else if (state.PendingStateTargetMethod is not null)
            {
                throw new SpecParseException(
                    $"'- Verify: {state.PendingStateTargetMethod}' directive must be followed by a 'stateDiagram-v2' Mermaid block.",
                    state.FenceStartLine);
            }
        }

        state.EndCodeFence();
    }

    private static int CountLeadingBackticks(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] == '`')
        {
            count++;
        }

        return count;
    }

    private static void DispatchSectionLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (state.Section == SpecSectionKind.Header)
        {
            if (trimmed.Length > 0)
            {
                state.SummaryLines.Add(trimmed);
            }

            return;
        }

        if (state.Section == SpecSectionKind.Permissions)
        {
            ParsePermissionLine(state, trimmed);
            return;
        }

        if (state.Section == SpecSectionKind.Limits)
        {
            ParseLimitLine(state, trimmed);
            return;
        }

        if (state.Section == SpecSectionKind.States)
        {
            ParseStatesDirectiveLine(state, trimmed, lineNumber);
            return;
        }

        if (state.Section == SpecSectionKind.Behavior)
        {
            ParseBehaviorLine(state, trimmed, lineNumber);
        }
    }

    private static void ParseStatesDirectiveLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (!TryStripBulletPrefix(trimmed, "Verify:", out string raw))
        {
            return;
        }

        string methodName = raw.Trim('`', ' ');
        if (!IsValidIdentifier(methodName))
        {
            throw new SpecParseException($"Invalid FSM target method identifier '{methodName}'.", lineNumber);
        }

        state.SetPendingStateTarget(methodName, lineNumber);
    }

    private static void ParsePermissionLine(SpecParseState state, string trimmed)
    {
        if (!TryStripBulletPrefix(trimmed, "Only:", out string raw))
        {
            return;
        }

        foreach (string item in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = item.Trim('`', ' ');
            if (cleaned.Length > 0)
            {
                state.Permissions.Add(cleaned);
            }
        }
    }

    private static void ParseLimitLine(SpecParseState state, string trimmed)
    {
        if (TryStripBulletPrefix(trimmed, "Overflow:", out string raw))
        {
            state.Overflow = SpecSyntaxRules.ClassifyOverflowMode(raw.Trim('`', ' ').ToLowerInvariant());
        }
    }

    private static void ParseBehaviorLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            state.CurrentFunction = ParseFunctionHeading(trimmed[4..].Trim(), lineNumber);
            return;
        }

        if (state.CurrentFunction is null || trimmed.Length == 0)
        {
            return;
        }

        if (trimmed.StartsWith('|'))
        {
            ParseTableRow(state.CurrentFunction, trimmed, lineNumber);
            return;
        }

        TryParseContractBullet(state.CurrentFunction, trimmed);
    }

    private static SpecFunctionBuilder ParseFunctionHeading(string heading, int lineNumber)
    {
        string unwrapped = heading.Trim('`', ' ');
        int openParen = unwrapped.IndexOf('(', StringComparison.Ordinal);
        int closeParen = openParen > 0 ? unwrapped.IndexOf(')', openParen + 1) : -1;
        int arrow = closeParen > 0 ? unwrapped.IndexOf("->", closeParen + 1, StringComparison.Ordinal) : -1;

        if (openParen <= 0 || closeParen < 0 || arrow < 0)
        {
            throw new SpecParseException($"Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.", lineNumber);
        }

        string name = unwrapped[..openParen].Trim();
        string rawParams = unwrapped[(openParen + 1)..closeParen];
        string returnType = unwrapped[(arrow + 2)..].Trim();

        if (!IsValidIdentifier(name) || returnType.Length == 0)
        {
            throw new SpecParseException($"Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.", lineNumber);
        }

        List<SpecParameter> parameters = ParseParameters(rawParams, lineNumber);
        return new SpecFunctionBuilder(name, parameters, returnType);
    }

    internal static bool IsValidIdentifier(string value)
    {
        if (value.Length == 0 || !SpecSyntaxRules.IsAsciiIdentStart(value[0]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!SpecSyntaxRules.IsAsciiIdentPart(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static List<SpecParameter> ParseParameters(string rawParams, int lineNumber)
    {
        var list = new List<SpecParameter>();
        if (string.IsNullOrWhiteSpace(rawParams))
        {
            return list;
        }

        foreach (string segment in rawParams.Split(',', StringSplitOptions.TrimEntries))
        {
            int colon = segment.IndexOf(':', StringComparison.Ordinal);
            if (!SpecSyntaxRules.IsValidParamColonIndex(colon, segment.Length))
            {
                throw new SpecParseException($"Invalid parameter declaration '{segment}'. Expected 'name: type'.", lineNumber);
            }

            list.Add(new SpecParameter(segment[..colon].Trim(), segment[(colon + 1)..].Trim()));
        }

        return list;
    }

    private static void TryParseContractBullet(SpecFunctionBuilder builder, string trimmed)
    {
        if (TryStripBulletPrefix(trimmed, "When ", out string whenBody) && TryParseWhenThen(whenBody, out string cond, out string post))
        {
            builder.Contracts.Add(new SpecContract(SpecContractKind.WhenThen, post, cond));
            return;
        }

        if (TryStripBulletPrefix(trimmed, "Given ", out string givenBody) && TryUnwrapBackticks(givenBody, out string givenExpr))
        {
            builder.Contracts.Add(new SpecContract(SpecContractKind.Given, givenExpr));
            return;
        }

        if (TryStripBulletPrefix(trimmed, "Returns ", out string returnsBody) && TryUnwrapBackticks(returnsBody, out string returnsExpr))
        {
            builder.Contracts.Add(new SpecContract(SpecContractKind.Returns, returnsExpr));
        }
    }

    private static bool TryStripBulletPrefix(string line, string keyword, out string remainder)
    {
        remainder = string.Empty;
        if (!line.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterDash = line[2..].TrimStart();
        if (!afterDash.StartsWith(keyword, StringComparison.Ordinal))
        {
            return false;
        }

        remainder = afterDash[keyword.Length..].Trim();
        return remainder.Length > 0;
    }

    private static bool TryParseWhenThen(string body, out string condition, out string postcondition)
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
        string afterKeyword;
        if (afterComma.StartsWith("then ", StringComparison.Ordinal))
        {
            afterKeyword = afterComma[5..].Trim();
        }
        else if (afterComma.StartsWith("returns ", StringComparison.Ordinal))
        {
            afterKeyword = afterComma[8..].Trim();
        }
        else
        {
            return false;
        }

        if (!TryUnwrapBackticks(afterKeyword, out postcondition))
        {
            return false;
        }

        condition = body[1..endCond];
        return true;
    }

    private static bool TryUnwrapBackticks(string value, out string inner)
    {
        inner = string.Empty;
        if (value.Length == 0 || !SpecSyntaxRules.IsValidBacktickBounds(value.Length, value[0], value[^1]))
        {
            return false;
        }

        string candidate = value[1..^1];
        if (candidate.Contains('`', StringComparison.Ordinal))
        {
            return false;
        }

        inner = candidate;
        return true;
    }

    private static void ParseTableRow(SpecFunctionBuilder builder, string trimmed, int lineNumber)
    {
        string[] cells = trimmed
            .Trim('|')
            .Split('|')
            .Select(static cell => cell.Trim())
            .ToArray();

        if (cells.All(IsSeparatorCell))
        {
            return;
        }

        if (builder.TableHeaders is null)
        {
            builder.TableHeaders = cells;
            return;
        }

        if (cells.Length != builder.TableHeaders.Length)
        {
            throw new SpecParseException(
                $"Example table row has {cells.Length} cells but header has {builder.TableHeaders.Length}.",
                lineNumber);
        }

        builder.TableRows.Add(cells);
    }

    private static bool IsSeparatorCell(string cell)
    {
        string stripped = cell.Trim(':', ' ');
        return stripped.Length > 0 && stripped.All(static ch => ch == '-');
    }
}
