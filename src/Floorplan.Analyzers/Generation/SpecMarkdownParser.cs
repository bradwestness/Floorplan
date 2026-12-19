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
        var state = new ParseState();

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

    private static void ProcessLine(ParseState state, string trimmed, int lineNumber)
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
            case SectionKind.Permissions:
                SpecLevel2Validator.ValidatePermissionBullet(trimmed, lineNumber, ref state.DeclaredPermissionMode, state.AllowedPermissions, state.DeniedPermissions, ref state.AuthRequirement, ref state.TenantRequirement, state.Errors);
                return;
            case SectionKind.Limits:
                SpecLevel2Validator.ValidateLimitBullet(trimmed, lineNumber, ref state.HasExplicitOverflow, state.Errors);
                return;
            case SectionKind.Constants:
                SpecLevel2Validator.ParseConstantBullet(trimmed, lineNumber, state.Constants, state.Errors);
                return;
            case SectionKind.Implements:
                SpecFederationValidator.ValidateImplementsBullet(trimmed, lineNumber, state.Errors);
                return;
            case SectionKind.Bindings:
                SpecFederationValidator.ValidateBindingBullet(trimmed, lineNumber, state.BindingInterfaces, state.Errors);
                return;
            case SectionKind.Imports:
                SpecFederationValidator.ValidateImportBullet(trimmed, lineNumber, state.Errors);
                return;
            case SectionKind.AuxiliaryRole:
                ProcessAuxiliaryRoleLine(state, trimmed, lineNumber);
                return;
            case SectionKind.Behavior:
                ProcessBehaviorLine(state, trimmed, lineNumber);
                return;
            case SectionKind.Header:
            case SectionKind.Other:
                return;
        }
    }

    private static bool HandleCodeFence(ParseState state, string trimmed, int lineNumber)
    {
        if (state.FenceLength > 0)
        {
            int run = CountLeadingRun(trimmed, state.FenceChar);
            if (run >= state.FenceLength && run == trimmed.Length)
            {
                state.FenceLength = 0;
            }

            return true;
        }

        int backticks = CountLeadingRun(trimmed, '`');
        if (backticks >= 3 && trimmed.IndexOf('`', backticks) < 0)
        {
            state.FenceChar = '`';
            state.FenceLength = backticks;
            state.FenceStartLine = lineNumber;
            return true;
        }

        int tildes = CountLeadingRun(trimmed, '~');
        if (tildes >= 3)
        {
            state.FenceChar = '~';
            state.FenceLength = tildes;
            state.FenceStartLine = lineNumber;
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

    private static void ProcessAuxiliaryRoleLine(ParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.InAuxiliarySubSection = false;
            string heading = trimmed.Substring(4).Trim();
            FunctionBuilder? parsed = TryParseFunctionHeading(heading);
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
            state.InAuxiliarySubSection = SpecLevel2Validator.IsLevel2SubSection(trimmed.Substring(5).Trim());
            return;
        }

        if (state.HasAuxiliaryFunction && !state.InAuxiliarySubSection && trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            SpecFederationValidator.ValidateContractBullet(trimmed, lineNumber, null, state.Errors);
            return;
        }

        SpecLevel2Validator.ValidateAtFileInLine(trimmed, lineNumber, state.Errors);
    }

    private static void ProcessBehaviorLine(ParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.FlushSimulate();
            state.FlushFunction();
            state.InSubSection = false;
            string heading = trimmed.Substring(4).Trim();
            state.CurrentFunction = TryParseFunctionHeading(heading);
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
            state.FlushSimulate();
            state.CurrentFunction.EndCurrentTable();
            string subHeading = trimmed.Substring(5).Trim();
            if (SpecLevel2Validator.IsSimulateSubSection(subHeading))
            {
                SpecLevel2Validator.ValidateSimulateHeading(subHeading, lineNumber, state.Errors);
                state.InSimulate = true;
                state.SimulateStartLine = lineNumber;
                state.SimulateHasProperty = false;
            }

            state.InSubSection = SpecLevel2Validator.IsLevel2SubSection(subHeading);
            return;
        }

        if (state.InSubSection)
        {
            if (state.InSimulate && trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                string simBody = trimmed.Substring(2).TrimStart();
                if (!simBody.StartsWith("Given ", StringComparison.Ordinal)
                    && !simBody.StartsWith("Fault ", StringComparison.Ordinal)
                    && simBody.StartsWith("`", StringComparison.Ordinal))
                {
                    state.SimulateHasProperty = true;
                }
            }

            SpecLevel2Validator.ValidateAtFileInLine(trimmed, lineNumber, state.Errors);
            return;
        }

        if (trimmed.Length == 0 || trimmed[0] != '|')
        {
            state.CurrentFunction.EndCurrentTable();
            if (trimmed.Length > 0)
            {
                SpecFederationValidator.ValidateContractBullet(trimmed, lineNumber, state.CurrentFunction.GivenClauses, state.Errors);
            }

            return;
        }

        ParseTableRow(state, state.CurrentFunction, trimmed, lineNumber);
    }



    private static FunctionBuilder? TryParseFunctionHeading(string heading)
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

        return new FunctionBuilder(name, parameters.ToImmutable(), returnType);
    }

    private static void ParseTableRow(ParseState state, FunctionBuilder builder, string trimmed, int lineNumber)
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

    private enum SectionKind { Header, Behavior, Constants, Permissions, Limits, Implements, Bindings, Imports, AuxiliaryRole, Other }

    private sealed class ParseState
    {
        public string? Title;
        public string? DeclaredRole;
        public bool HasImplements;
        public HashSet<string> SeenSections { get; } = new(StringComparer.Ordinal);
        public HashSet<string> BindingInterfaces { get; } = new(StringComparer.Ordinal);
        public string? DeclaredPermissionMode;
        public string? AuthRequirement;
        public string? TenantRequirement;
        public List<string> AllowedPermissions { get; } = [];
        public List<string> DeniedPermissions { get; } = [];
        public bool HasExplicitOverflow;
        public SectionKind Section;
        public bool HasAuxiliaryFunction;
        public bool InAuxiliarySubSection;
        public bool InSubSection;
        public bool InSimulate;
        public int SimulateStartLine;
        public bool SimulateHasProperty;
        public Dictionary<string, string> Constants { get; } = new(StringComparer.Ordinal);
        public char FenceChar;
        public int FenceLength;
        public int FenceStartLine;
        public FunctionBuilder? CurrentFunction;
        public ImmutableArray<SpecFunctionModel>.Builder Functions { get; } = ImmutableArray.CreateBuilder<SpecFunctionModel>();
        public ImmutableArray<string>.Builder Errors { get; } = ImmutableArray.CreateBuilder<string>();

        public void ResetSectionFlags()
        {
            Section = SectionKind.Header;
            HasAuxiliaryFunction = false;
            InAuxiliarySubSection = false;
            InSubSection = false;
        }

        public void SetSection(string section)
        {
            ResetSectionFlags();
            Section = section switch
            {
                "Behavior" => SectionKind.Behavior,
                "Constants" => SectionKind.Constants,
                "Permissions" => SectionKind.Permissions,
                "Limits" => SectionKind.Limits,
                "Implements" => SectionKind.Implements,
                "Bindings" => SectionKind.Bindings,
                "Imports" => SectionKind.Imports,
                "Interface" or "Tests" => SectionKind.AuxiliaryRole,
                _ => SectionKind.Other,
            };
        }

        public void FlushSimulate()
        {
            if (InSimulate && !SimulateHasProperty)
            {
                Errors.Add($"Line {SimulateStartLine}: '#### Simulate' block must declare at least one '- `...`' property expression.");
            }

            InSimulate = false;
            SimulateStartLine = 0;
            SimulateHasProperty = false;
        }

        public void FlushFunction()
        {
            if (CurrentFunction is null)
            {
                return;
            }

            Functions.Add(CurrentFunction.Build());
            CurrentFunction = null;
        }
    }

    private sealed class FunctionBuilder
    {
        private readonly ImmutableArray<SpecExampleTableModel>.Builder _tables = ImmutableArray.CreateBuilder<SpecExampleTableModel>();

        public FunctionBuilder(string name, ImmutableArray<SpecParameterModel> parameters, string returnType)
        {
            Name = name;
            Parameters = parameters;
            ReturnType = returnType;
        }

        public string Name { get; }

        public ImmutableArray<SpecParameterModel> Parameters { get; }

        public string ReturnType { get; }

        public ImmutableArray<string>.Builder GivenClauses { get; } = ImmutableArray.CreateBuilder<string>();

        public ImmutableArray<string> CurrentHeaders;

        public ImmutableArray<ImmutableArray<string>>.Builder CurrentRows { get; } = ImmutableArray.CreateBuilder<ImmutableArray<string>>();

        public void EndCurrentTable()
        {
            if (!CurrentHeaders.IsDefault && CurrentRows.Count > 0)
            {
                _tables.Add(new SpecExampleTableModel(CurrentHeaders, CurrentRows.ToImmutable()));
            }

            CurrentHeaders = default;
            CurrentRows.Clear();
        }

        public SpecFunctionModel Build()
        {
            EndCurrentTable();
            return new SpecFunctionModel(Name, Parameters, ReturnType, GivenClauses.ToImmutable(), _tables.ToImmutable());
        }
    }
}
