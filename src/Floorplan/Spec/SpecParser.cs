namespace Floorplan.Spec;

/// <summary>
/// Parses Executable Markdown (<c>*.cs.v.md</c>) Floorplan / VerifiedMark Core v0.2 specifications
/// into a <see cref="FloorplanSpec"/> AST.
/// </summary>
public static class SpecParser
{
    /// <summary>
    /// Extracts the module title and <c>## Permissions</c> directives from a foreign-profile
    /// VerifiedMark specification without rejecting profile-specific sections.
    /// </summary>
    /// <param name="markdown">Raw Markdown specification content.</param>
    /// <param name="fallbackName">Fallback logical name when no <c># &lt;name&gt;</c> heading is present.</param>
    /// <returns>A lightweight <see cref="FloorplanSpec"/> containing the parsed permissions.</returns>
    public static FloorplanSpec ParsePermissionsOnly(string markdown, string fallbackName)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        return SpecDirectiveParser.ParsePermissionsHeaderOnly(markdown, fallbackName);
    }

    /// <summary>
    /// Extracts permissions, <c>Overflow</c> mode, constants, and <c>## Behavior</c> contracts
    /// from a foreign-profile VerifiedMark specification without rejecting profile-specific sections.
    /// </summary>
    /// <param name="markdown">Raw Markdown specification content.</param>
    /// <param name="fallbackName">Fallback logical name when no <c># &lt;name&gt;</c> heading is present.</param>
    /// <returns>The parsed <see cref="FloorplanSpec"/> containing portable foreign metadata and contracts.</returns>
    public static FloorplanSpec ParseForeignSpec(string markdown, string fallbackName)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        return ForeignSpecParser.Parse(markdown, fallbackName);
    }

    /// <summary>
    /// Parses the provided <c>*.cs.v.md</c> Markdown text.
    /// </summary>
    /// <param name="markdown">Raw Markdown specification content.</param>
    /// <returns>The parsed <see cref="FloorplanSpec"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="markdown"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpecParseException">Thrown when the document violates VerifiedMark / Floorplan spec syntax.</exception>
    public static FloorplanSpec Parse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        if (markdown.Length > 0 && markdown[0] == '\uFEFF')
        {
            markdown = markdown[1..];
        }

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var state = new SpecParseState();

        for (int i = 0; i < lines.Length; i++)
        {
            ProcessLine(state, lines[i], lines[i].Trim(), i + 1);
        }

        if (state.InCodeFence)
        {
            throw new SpecParseException("Unclosed fenced code block.", state.FenceStartLine);
        }

        state.EnsureNoPendingStateTarget();
        state.FlushFunction();
        SpecV03Validator.ResolveAndValidateFuzzBlocks(state);
        SpecV05Validator.ValidateBehaviorExports(state);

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
            state.StateMachines,
            state.Constants,
            state.Invariants,
            state.Sequences,
            state.ExpectFailure?.Build(),
            state.DeclaredDocumentKind ?? SpecDocumentKind.Behavior,
            state.PermissionMode,
            state.DeniedPermissions,
            state.HasExplicitOverflow,
            state.AuthRequirement,
            state.TenantRequirement,
            state.Implements,
            state.Imports,
            state.Bindings)
        {
            HasBehaviorSection = state.DeclaredDocumentKind == SpecDocumentKind.Behavior,
            Topologies = state.Topologies,
        };
    }

    private static void ProcessLine(SpecParseState state, string rawLine, string trimmed, int lineNumber)
    {
        if (HandleCodeFenceLine(state, rawLine, trimmed, lineNumber))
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
            string rawHeading = trimmed[3..].Trim();
            state.RegisterSectionHeading(SpecSyntaxRules.ClassifySectionHeading(rawHeading), rawHeading, lineNumber);
            return;
        }

        DispatchSectionLine(state, trimmed, lineNumber);
    }

    private static bool HandleCodeFenceLine(SpecParseState state, string rawLine, string trimmed, int lineNumber)
    {
        int backticks = SpecTextHelper.CountLeadingBackticks(trimmed);
        if (state.InCodeFence)
        {
            if (backticks >= state.OpeningFenceLength && backticks == trimmed.Length)
            {
                CloseCodeFence(state);
                return true;
            }

            if (state.CaptureFenceLines)
            {
                state.FenceLines.Add((state.PreserveRawFenceLines ? rawLine : trimmed, lineNumber));
            }

            return true;
        }

        if (backticks >= 3)
        {
            string info = trimmed[backticks..].Trim();
            if (!info.Contains('`', StringComparison.Ordinal))
            {
                bool isMermaid = string.Equals(info, "mermaid", StringComparison.OrdinalIgnoreCase);
                bool isCaseFence = state.CurrentFunction?.CurrentCase?.PendingFenceKey is not null;
                state.BeginCodeFence(isMermaid, isMermaid || isCaseFence, isCaseFence, lineNumber, backticks);
                return true;
            }
        }

        return false;
    }

    private static void CloseCodeFence(SpecParseState state)
    {
        if (state.CurrentFunction?.CurrentCase is { PendingFenceKey: string caseKey } currentCase)
        {
            currentCase.Bindings[caseKey] = string.Join("\n", state.FenceLines.Select(static l => l.Line));
            currentCase.FenceKeys.Add(caseKey);
            currentCase.PendingFenceKey = null;
            state.EndCodeFence();
            return;
        }

        if (state.IsMermaidFence && state.Section == SpecSectionKind.Topology)
        {
            state.Topologies.Add(MermaidTopologyParser.ParseBlock(state.FenceLines, state.FenceStartLine));
            state.EndCodeFence();
            return;
        }

        if (state.IsMermaidFence
            && (state.Section == SpecSectionKind.Sequence || state.CurrentFunction?.SubSection == FunctionSubSection.Sequence))
        {
            SpecDirectiveParser.TryRecordSequenceDiagram(state);
            if (state.CurrentFunction is { SubSection: FunctionSubSection.Sequence } seqFn)
            {
                seqFn.SubSection = FunctionSubSection.None;
            }

            state.EndCodeFence();
            return;
        }

        if (state.IsMermaidFence
            && state.Section is SpecSectionKind.States or SpecSectionKind.Behavior or SpecSectionKind.Interface or SpecSectionKind.Tests)
        {
            SpecStateMachine? fsm = MermaidStateDiagramParser.TryParseBlock(
                state.FenceLines,
                state.PendingStateTargetMethod);
            if (fsm is not null)
            {
                state.StateMachines.Add(fsm with { TerminalCheckMethod = state.PendingTerminalCheckMethod });
                state.ClearPendingStateTarget();
                if (state.CurrentFunction is { SubSection: FunctionSubSection.StateMachine } fn)
                {
                    fn.SubSection = FunctionSubSection.None;
                }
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

    private static void DispatchSectionLine(SpecParseState state, string trimmed, int lineNumber)
    {
        switch (state.Section)
        {
            case SpecSectionKind.Header:
                if (trimmed.Length > 0)
                {
                    state.SummaryLines.Add(trimmed);
                }

                break;
            case SpecSectionKind.Permissions:
                SpecDirectiveParser.ParsePermissionLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Constants:
                SpecLevel2Parser.ParseConstantLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Invariants:
                SpecLevel2Parser.ParseInvariantLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Limits:
                SpecDirectiveParser.ParseLimitLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.States:
                SpecLevel2Parser.ParseStateMachineDirective(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Implements:
                SpecFederationParser.ParseImplementsLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Imports:
                SpecFederationParser.ParseImportLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Bindings:
                SpecFederationParser.ParseBindingLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.ExpectFailure:
                SpecDirectiveParser.ParseExpectFailureLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Behavior:
            case SpecSectionKind.Interface:
            case SpecSectionKind.Tests:
                ParseBehaviorLine(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Sequence:
                SpecDirectiveParser.ParseSequenceDirective(state, trimmed, lineNumber);
                break;
            case SpecSectionKind.Topology:
            case SpecSectionKind.Other:
                break;
        }
    }

    private static void ParseBehaviorLine(SpecParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.EnsureNoPendingStateTarget();
            state.FlushFunction();
            state.CurrentFunction = ParseFunctionHeading(trimmed[4..].Trim(), lineNumber);
            return;
        }

        if (state.CurrentFunction is null || trimmed.Length == 0)
        {
            return;
        }

        if (trimmed.StartsWith("#### ", StringComparison.Ordinal))
        {
            SpecLevel2Parser.BeginFunctionSubSection(state, state.CurrentFunction, trimmed[5..].Trim(), lineNumber);
            return;
        }

        if (state.CurrentFunction.SubSection != FunctionSubSection.None)
        {
            SpecLevel2Parser.ParseFunctionSubSectionLine(state, state.CurrentFunction, trimmed, lineNumber);
            return;
        }

        if (trimmed.StartsWith('|'))
        {
            ParseTableRow(state.CurrentFunction, trimmed, lineNumber);
            return;
        }

        SpecDirectiveParser.TryParseContractBullet(state.Section, state.CurrentFunction, trimmed, lineNumber);
    }

    internal static SpecFunctionBuilder ParseFunctionHeading(string heading, int lineNumber)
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
        return new SpecFunctionBuilder(name, parameters, returnType, lineNumber);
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

        foreach (string segment in SplitTopLevelParams(rawParams))
        {
            int colon = segment.IndexOf(':', StringComparison.Ordinal);
            if (!SpecSyntaxRules.IsValidParamColonIndex(colon, segment.Length))
            {
                throw new SpecParseException($"Invalid parameter declaration '{segment}'. Expected 'name: type'.", lineNumber);
            }

            string paramName = segment[..colon].Trim();
            if (string.Equals(paramName, "result", StringComparison.Ordinal))
            {
                throw new SpecParseException("Parameter cannot be named 'result' (reserved for postconditions).", lineNumber);
            }

            list.Add(new SpecParameter(paramName, segment[(colon + 1)..].Trim()));
        }

        return list;
    }

    private static List<string> SplitTopLevelParams(string rawParams)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < rawParams.Length; i++)
        {
            char c = rawParams[i];
            if (c is '<' or '(' or '[')
            {
                depth++;
            }
            else if (c is '>' or ')' or ']' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                parts.Add(rawParams[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(rawParams[start..].Trim());
        return parts;
    }

    internal static bool TryStripBulletPrefix(string line, string keyword, out string remainder)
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

    internal static bool TryUnwrapBackticks(string value, out string inner)
    {
        inner = string.Empty;
        if (value.Length == 0 || !SpecSyntaxRules.IsValidBacktickBounds(value.Length, value[0], value[^1]))
        {
            return false;
        }

        int ticks = 0;
        while (ticks < value.Length && value[ticks] == '`')
        {
            ticks++;
        }

        int trailing = 0;
        while (trailing < value.Length && value[value.Length - 1 - trailing] == '`')
        {
            trailing++;
        }

        if (ticks != trailing || value.Length <= ticks * 2)
        {
            return false;
        }

        string candidate = value[ticks..^ticks];
        if ((ticks == 1 && candidate.Contains('`', StringComparison.Ordinal)) || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        inner = candidate.Length >= 2 && candidate[0] == ' ' && candidate[^1] == ' '
            ? candidate[1..^1]
            : candidate;
        return !string.IsNullOrWhiteSpace(inner);
    }

    private static void ParseTableRow(SpecFunctionBuilder builder, string trimmed, int lineNumber)
    {
        string[] cells = SpecTextHelper.SplitTableRow(trimmed);

        if (cells.All(SpecTextHelper.IsSeparatorCell))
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

        foreach (string cell in cells)
        {
            SpecLevel2Parser.ValidateAtFileValue(cell, lineNumber);
        }

        builder.TableRows.Add(cells);
    }
}
