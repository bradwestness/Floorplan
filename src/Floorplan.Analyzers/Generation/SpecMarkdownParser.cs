using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Lightweight, deterministic <c>netstandard2.0</c> parser extracting the document title,
/// <c>## Behavior</c> functions, <c>- Given</c> preconditions, and Markdown example tables from <c>*.cs.v.md</c>.
/// </summary>
internal static class SpecMarkdownParser
{
    public static SpecParseResult Parse(string filePath, string? content)
    {
        if (content is null || string.IsNullOrWhiteSpace(content))
        {
            return new SpecParseResult(filePath, null, ImmutableArray.Create("Specification file is empty."));
        }

        string[] lines = SpecLevel2Validator.StripBom(content).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var state = new SpecMarkdownParseState();

        for (int i = 0; i < lines.Length; i++)
        {
            ProcessLine(state, lines[i].Trim(), i + 1);
        }

        if (state.FenceLength > 0)
        {
            state.Errors.Add($"Line {state.FenceStartLine}: Unclosed fenced code block.");
        }

        state.FlushSimulate();
        state.FlushFunction();

        for (int i = 0; i < state.FuzzHeadings.Count; i++)
        {
            SpecV03AnalyzerValidator.ValidateFuzzBlock(
                state.FuzzHeadings[i].Heading,
                state.FuzzHeadings[i].LineNumber,
                state.Constants,
                state.Errors);
        }

        SpecV05AnalyzerValidator.ValidateBehaviorExports(state);

        if (state.Title is not string title || string.IsNullOrWhiteSpace(title))
        {
            state.Errors.Add("Missing top-level '# <name>' heading.");
            return new SpecParseResult(filePath, null, state.Errors.ToImmutable());
        }

        var permissions = new SpecPermissionsModel(
            state.DeclaredPermissionMode ?? "unspecified",
            state.AllowedPermissions.ToImmutableArray(),
            state.DeniedPermissions.ToImmutableArray(),
            state.AuthRequirement,
            state.TenantRequirement);
        var document = new SpecDocument(title, state.Functions.ToImmutable(), state.Constants.ToImmutableArray(), permissions);
        return new SpecParseResult(filePath, document, state.Errors.ToImmutable());
    }

    private static void ProcessLine(SpecMarkdownParseState state, string trimmed, int lineNumber)
    {
        if (HandleCodeFence(state, trimmed, lineNumber))
        {
            return;
        }

        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            state.FlushSimulate();
            state.FlushFunction();
            state.Title = trimmed.Substring(2).Trim();
            state.ResetSectionFlags();
            return;
        }

        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            state.FlushSimulate();
            state.FlushFunction();
            string section = trimmed.Substring(3).Trim();
            SpecFederationValidator.ValidateSectionHeading(
                section,
                ref state.DeclaredRole,
                ref state.HasImplements,
                state.SeenSections,
                lineNumber,
                state.Errors);
            state.SetSection(section);
            return;
        }

        switch (state.Section)
        {
            case SpecMarkdownSectionKind.Permissions:
                SpecLevel2Validator.ValidatePermissionBullet(trimmed, lineNumber, ref state.DeclaredPermissionMode, state.AllowedPermissions, state.DeniedPermissions, ref state.AuthRequirement, ref state.TenantRequirement, state.Errors);
                return;
            case SpecMarkdownSectionKind.Limits:
                SpecLevel2Validator.ValidateLimitBullet(trimmed, lineNumber, ref state.HasExplicitOverflow, state.Errors);
                return;
            case SpecMarkdownSectionKind.Constants:
                SpecLevel2Validator.ParseConstantBullet(trimmed, lineNumber, state.Constants, state.Errors);
                return;
            case SpecMarkdownSectionKind.Invariants:
                SpecV05AnalyzerValidator.CollectInvariantType(trimmed, state.InvariantTypes);
                return;
            case SpecMarkdownSectionKind.Implements:
                SpecFederationValidator.ValidateImplementsBullet(trimmed, lineNumber, state.Errors);
                return;
            case SpecMarkdownSectionKind.Bindings:
                SpecFederationValidator.ValidateBindingBullet(trimmed, lineNumber, state.BindingInterfaces, state.Errors);
                return;
            case SpecMarkdownSectionKind.Imports:
                SpecFederationValidator.ValidateImportBullet(trimmed, lineNumber, state.Errors);
                return;
            case SpecMarkdownSectionKind.AuxiliaryRole:
                ProcessAuxiliaryRoleLine(state, trimmed, lineNumber);
                return;
            case SpecMarkdownSectionKind.Behavior:
                ProcessBehaviorLine(state, trimmed, lineNumber);
                return;
            case SpecMarkdownSectionKind.StateMachine:
                SpecV05AnalyzerValidator.ValidateStateMachineDirective(trimmed, state.DiagramMethods, ref state.CurrentStateMachineHasVerify);
                return;
            case SpecMarkdownSectionKind.ExpectFailure:
                SpecV05AnalyzerValidator.ValidateExpectFailureBullet(trimmed, lineNumber, state.Errors);
                return;
            case SpecMarkdownSectionKind.Sequence:
            case SpecMarkdownSectionKind.Header:
            case SpecMarkdownSectionKind.Other:
                return;
        }
    }

    private static bool HandleCodeFence(SpecMarkdownParseState state, string trimmed, int lineNumber)
    {
        if (state.FenceLength > 0)
        {
            int run = CountLeadingRun(trimmed, state.FenceChar);
            if (run >= state.FenceLength && run == trimmed.Length)
            {
                if (state.CaptureSequenceFence)
                {
                    SpecV03AnalyzerValidator.ValidateSequenceDiagram(state.FenceLines, state.Errors);
                    SpecV05AnalyzerValidator.CollectSequenceMethods(state.FenceLines, state.DiagramMethods);
                }
                else if (state.Section == SpecMarkdownSectionKind.StateMachine)
                {
                    if (!state.CurrentStateMachineHasVerify)
                    {
                        state.HasUnboundStateMachine = true;
                    }

                    state.CurrentStateMachineHasVerify = false;
                }

                state.FenceLength = 0;
                state.CaptureSequenceFence = false;
                state.FenceLines.Clear();
            }
            else if (state.CaptureSequenceFence)
            {
                state.FenceLines.Add((trimmed, lineNumber));
            }

            return true;
        }

        int backticks = CountLeadingRun(trimmed, '`');
        if (backticks >= 3 && trimmed.IndexOf('`', backticks) < 0)
        {
            string info = trimmed.Substring(backticks).Trim();
            state.FenceChar = '`';
            state.FenceLength = backticks;
            state.FenceStartLine = lineNumber;
            state.CaptureSequenceFence = string.Equals(info, "mermaid", StringComparison.OrdinalIgnoreCase)
                && (state.Section == SpecMarkdownSectionKind.Sequence || state.InSequenceSubSection);
            state.FenceLines.Clear();
            return true;
        }

        int tildes = CountLeadingRun(trimmed, '~');
        if (tildes >= 3)
        {
            state.FenceChar = '~';
            state.FenceLength = tildes;
            state.FenceStartLine = lineNumber;
            state.CaptureSequenceFence = false;
            state.FenceLines.Clear();
            return true;
        }

        return false;
    }

    private static int CountLeadingRun(string line, char marker)
    {
        int count = 0;
        while (count < line.Length && line[count] == marker)
        {
            count++;
        }

        return count;
    }

    private static void ProcessAuxiliaryRoleLine(SpecMarkdownParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.InAuxiliarySubSection = false;
            state.InScenario = false;
            state.InSequenceSubSection = false;
            string heading = trimmed.Substring(4).Trim();
            SpecMarkdownFunctionBuilder? parsed = TryParseFunctionHeading(heading, lineNumber);
            if (parsed is null)
            {
                state.Errors.Add($"Line {lineNumber}: Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.");
            }
            else
            {
                SpecLevel2Validator.ValidateParameters(parsed.Parameters, lineNumber, state.Errors);
                state.HasAuxiliaryFunction = true;
            }

            return;
        }

        if (trimmed.StartsWith("#### ", StringComparison.Ordinal))
        {
            string sub = trimmed.Substring(5).Trim();
            state.InAuxiliarySubSection = SpecLevel2Validator.IsLevel2SubSection(sub);
            state.InScenario = sub.StartsWith("Scenario:", StringComparison.Ordinal);
            state.InSequenceSubSection = string.Equals(sub, "Sequence", StringComparison.Ordinal) || sub.StartsWith("Sequence:", StringComparison.Ordinal);
            return;
        }

        if (state.InScenario)
        {
            SpecV03AnalyzerValidator.ValidateScenarioLine(trimmed, lineNumber, state.Errors);
        }

        if (state.HasAuxiliaryFunction && !state.InAuxiliarySubSection && trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            SpecContractBulletValidator.ValidateContractBullet(trimmed, lineNumber, null, state.Errors, isBehaviorSection: false, fn: null);
            return;
        }

        SpecLevel2Validator.ValidateAtFileInLine(trimmed, lineNumber, state.Errors);
    }

    private static void ProcessBehaviorLine(SpecMarkdownParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.FlushSimulate();
            state.FlushFunction();
            state.InSubSection = false;
            state.InScenario = false;
            state.InCase = false;
            state.InStateMachineSubSection = false;
            state.InSequenceSubSection = false;
            string heading = trimmed.Substring(4).Trim();
            state.CurrentFunction = TryParseFunctionHeading(heading, lineNumber);
            if (state.CurrentFunction is null)
            {
                state.Errors.Add($"Line {lineNumber}: Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.");
            }
            else
            {
                SpecLevel2Validator.ValidateParameters(state.CurrentFunction.Parameters, lineNumber, state.Errors);
            }

            return;
        }

        if (state.CurrentFunction is null)
        {
            return;
        }

        if (trimmed.StartsWith("#### ", StringComparison.Ordinal))
        {
            BeginBehaviorSubSection(state, state.CurrentFunction, trimmed.Substring(5).Trim(), lineNumber);
            return;
        }

        if (state.InSubSection)
        {
            ProcessBehaviorSubSectionLine(state, state.CurrentFunction, trimmed, lineNumber);
            return;
        }

        if (trimmed.Length == 0 || trimmed[0] != '|')
        {
            state.CurrentFunction.EndCurrentTable();
            if (trimmed.Length > 0)
            {
                SpecContractBulletValidator.ValidateContractBullet(trimmed, lineNumber, state.CurrentFunction.GivenClauses, state.Errors, isBehaviorSection: true, fn: state.CurrentFunction);
            }

            return;
        }

        ParseTableRow(state, state.CurrentFunction, trimmed, lineNumber);
    }

    private static void BeginBehaviorSubSection(
        SpecMarkdownParseState state,
        SpecMarkdownFunctionBuilder fn,
        string subHeading,
        int lineNumber)
    {
        state.FlushSimulate();
        fn.EndCurrentTable();
        state.InScenario = subHeading.StartsWith("Scenario:", StringComparison.Ordinal);
        state.InCase = subHeading.StartsWith("Case:", StringComparison.Ordinal);
        state.InStateMachineSubSection = string.Equals(subHeading, "State Machine", StringComparison.Ordinal);
        state.InSequenceSubSection = string.Equals(subHeading, "Sequence", StringComparison.Ordinal)
            || subHeading.StartsWith("Sequence:", StringComparison.Ordinal);
        if (state.InScenario)
        {
            fn.HasScenarios = true;
        }
        else if (state.InCase)
        {
            fn.HasCases = true;
            fn.CurrentCaseHasBareReturns = false;
            fn.CurrentCaseHasReturnsField = false;
        }
        else if (state.InStateMachineSubSection)
        {
            fn.HasOwnStateMachine = true;
        }
        else if (string.Equals(subHeading, "Fuzz", StringComparison.Ordinal)
            || subHeading.StartsWith("Fuzz ", StringComparison.Ordinal)
            || subHeading.StartsWith("Fuzz(", StringComparison.Ordinal))
        {
            fn.HasFuzz = true;
            state.FuzzHeadings.Add((subHeading, lineNumber));
        }

        if (SpecLevel2Validator.IsSimulateSubSection(subHeading))
        {
            fn.HasSimulate = true;
            SpecLevel2Validator.ValidateSimulateHeading(subHeading, lineNumber, state.Errors);
            state.InSimulate = true;
            state.SimulateStartLine = lineNumber;
            state.SimulateHasProperty = false;
            state.SimulateHasBinding = false;
            state.SimulateBindingNames.Clear();
        }

        state.InSubSection = SpecLevel2Validator.IsLevel2SubSection(subHeading);
    }

    private static void ProcessBehaviorSubSectionLine(
        SpecMarkdownParseState state,
        SpecMarkdownFunctionBuilder fn,
        string trimmed,
        int lineNumber)
    {
        if (state.InSimulate)
        {
            SpecV03AnalyzerValidator.ValidateSimulateBullet(
                trimmed,
                lineNumber,
                ref state.SimulateHasProperty,
                ref state.SimulateHasBinding,
                state.SimulateBindingNames,
                state.Errors);
        }
        else if (state.InScenario)
        {
            SpecV03AnalyzerValidator.ValidateScenarioLine(trimmed, lineNumber, state.Errors);
        }
        else if (state.InCase)
        {
            SpecQuantifierAnalyzerValidator.TrackCaseLine(fn, trimmed, lineNumber, state.Errors);
        }
        else if (state.InStateMachineSubSection)
        {
            bool ignored = false;
            SpecV05AnalyzerValidator.ValidateStateMachineDirective(trimmed, state.DiagramMethods, ref ignored);
        }

        SpecLevel2Validator.ValidateAtFileInLine(trimmed, lineNumber, state.Errors);
    }

    private static SpecMarkdownFunctionBuilder? TryParseFunctionHeading(string heading, int lineNumber)
    {
        string unwrapped = heading.Trim('`', ' ');
        int openParen = unwrapped.IndexOf('(');
        int closeParen = openParen > 0 ? unwrapped.IndexOf(')', openParen + 1) : -1;
        int arrow = closeParen > 0 ? unwrapped.IndexOf("->", closeParen + 1, StringComparison.Ordinal) : -1;

        if (openParen <= 0 || closeParen < 0 || arrow < 0)
        {
            return null;
        }

        string name = unwrapped.Substring(0, openParen).Trim();
        string rawParams = unwrapped.Substring(openParen + 1, closeParen - openParen - 1);
        string returnType = unwrapped.Substring(arrow + 2).Trim();

        if (!IsValidIdentifier(name) || returnType.Length == 0)
        {
            return null;
        }

        ImmutableArray<SpecParameterModel>.Builder parameters = ImmutableArray.CreateBuilder<SpecParameterModel>();
        if (!string.IsNullOrWhiteSpace(rawParams))
        {
            foreach (string rawSegment in SpecTableRowSplitter.SplitTopLevelParams(rawParams))
            {
                string segment = rawSegment.Trim();
                int colon = segment.IndexOf(':');
                if (colon <= 0 || colon >= segment.Length - 1)
                {
                    return null;
                }

                parameters.Add(new SpecParameterModel(
                    segment.Substring(0, colon).Trim(),
                    segment.Substring(colon + 1).Trim()));
            }
        }

        return new SpecMarkdownFunctionBuilder(name, parameters.ToImmutable(), returnType, lineNumber);
    }

    private static void ParseTableRow(SpecMarkdownParseState state, SpecMarkdownFunctionBuilder builder, string trimmed, int lineNumber)
    {
        ImmutableArray<string> row = SpecTableRowSplitter.SplitRow(trimmed);
        bool allSeparator = row.Length > 0;
        for (int i = 0; i < row.Length; i++)
        {
            if (!SpecTableRowSplitter.IsSeparatorCell(row[i]))
            {
                allSeparator = false;
                break;
            }
        }

        if (allSeparator)
        {
            return;
        }

        if (builder.CurrentHeaders.IsDefault)
        {
            builder.CurrentHeaders = row;
            return;
        }

        if (row.Length != builder.CurrentHeaders.Length)
        {
            state.Errors.Add(
                $"Line {lineNumber}: Example table row has {row.Length} cell(s) but header has {builder.CurrentHeaders.Length}.");
            return;
        }

        for (int i = 0; i < row.Length; i++)
        {
            SpecLevel2Validator.ValidateAtFileInLine(row[i], lineNumber, state.Errors);
        }

        builder.CurrentRows.Add(row);
    }

    internal static bool IsValidIdentifier(string value)
    {
        if (value.Length == 0 || !IsIdentStart(value[0]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!IsIdentPart(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsIdentStart(char ch) => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_';

    internal static bool IsIdentPart(char ch) => IsIdentStart(ch) || (ch >= '0' && ch <= '9');
}
