namespace Floorplan.Spec;

/// <summary>
/// Active H4 subsection context inside a <c>###</c> function declaration.
/// </summary>
internal enum FunctionSubSection
{
    None,
    StateMachine,
    Fuzz,
    Case,
    Scenario,
    Simulate,
    Sequence,
}

/// <summary>
/// Mutable parser state accumulated while scanning a <c>*.cs.v.md</c> specification.
/// </summary>
internal sealed class SpecParseState
{
    public string Name { get; set; } = string.Empty;

    public SpecSectionKind Section { get; set; } = SpecSectionKind.Header;

    public SpecDocumentKind? DeclaredDocumentKind { get; private set; }

    public OverflowMode Overflow { get; set; } = OverflowMode.Unbounded;

    public bool HasExplicitOverflow { get; set; }

    public SpecPermissionMode PermissionMode { get; set; } = SpecPermissionMode.Unspecified;

    public string? AuthRequirement { get; set; }

    public string? TenantRequirement { get; set; }

    public List<string> SummaryLines { get; } = [];

    public List<string> Permissions { get; } = [];

    public List<string> DeniedPermissions { get; } = [];

    public List<SpecConstant> Constants { get; } = [];

    public HashSet<string> ConstantNames { get; } = new(StringComparer.Ordinal);

    public List<SpecInvariant> Invariants { get; } = [];

    public List<SpecFunction> Functions { get; } = [];

    public List<PendingFuzzBlock> PendingFuzzBlocks { get; } = [];

    public List<SpecStateMachine> StateMachines { get; } = [];

    public List<SpecSequence> Sequences { get; } = [];

    public List<SpecTopology> Topologies { get; } = [];

    public List<SpecImplements> Implements { get; } = [];

    public List<SpecImport> Imports { get; } = [];

    public List<SpecBinding> Bindings { get; } = [];

    public HashSet<string> BindingInterfaces { get; } = new(StringComparer.Ordinal);

    public bool HasImplementsSection { get; private set; }

    public string CurrentSequenceLabel { get; set; } = string.Empty;

    public ulong? CurrentSequenceSeed { get; set; }

    public SpecExpectFailureBuilder? ExpectFailure { get; set; }

    public SpecFunctionBuilder? CurrentFunction { get; set; }

    public string? PendingStateTargetMethod { get; private set; }

    public int PendingStateTargetLine { get; private set; }

    public bool PendingStateTargetIsImplicit { get; private set; }

    public string? PendingTerminalCheckMethod { get; set; }

    public int PendingTerminalCheckLine { get; set; }

    public bool InCodeFence { get; private set; }

    public bool CaptureFenceLines { get; private set; }

    public bool PreserveRawFenceLines { get; private set; }

    public bool IsMermaidFence { get; private set; }

    public int FenceStartLine { get; private set; }

    public int OpeningFenceLength { get; private set; }

    public List<(string Line, int LineNumber)> FenceLines { get; } = [];

    private readonly HashSet<SpecSectionKind> _seenSingleSections = [];

    public void RegisterSectionHeading(SpecSectionKind kind, string rawHeading, int lineNumber)
    {
        if (kind == SpecSectionKind.Other)
        {
            if (string.Equals(rawHeading, "States", StringComparison.Ordinal))
            {
                throw new SpecParseException("The '## States' heading was removed in VerifiedMark v0.2; use '## State Machine'.", lineNumber);
            }

            throw new SpecParseException($"Unrecognized top-level section heading '## {rawHeading}'.", lineNumber);
        }

        if (kind is SpecSectionKind.Behavior or SpecSectionKind.Interface or SpecSectionKind.Tests)
        {
            SpecDocumentKind docKind = kind switch
            {
                SpecSectionKind.Interface => SpecDocumentKind.Interface,
                SpecSectionKind.Tests => SpecDocumentKind.Tests,
                _ => SpecDocumentKind.Behavior,
            };

            if (DeclaredDocumentKind is not null && DeclaredDocumentKind != docKind)
            {
                throw new SpecParseException(
                    $"Conflicting top-level sections: specification cannot declare both '## {DeclaredDocumentKind}' and '## {docKind}'.",
                    lineNumber);
            }

            if (HasImplementsSection && docKind is SpecDocumentKind.Interface or SpecDocumentKind.Tests)
            {
                throw new SpecParseException(
                    $"'## Implements' cannot appear on a '## {docKind}' specification.",
                    lineNumber);
            }

            DeclaredDocumentKind = docKind;
        }
        else if (kind == SpecSectionKind.Implements)
        {
            if (DeclaredDocumentKind is SpecDocumentKind.Interface or SpecDocumentKind.Tests)
            {
                throw new SpecParseException(
                    $"'## Implements' cannot appear on a '## {DeclaredDocumentKind}' specification.",
                    lineNumber);
            }

            HasImplementsSection = true;
        }

        if (kind is not SpecSectionKind.States and not SpecSectionKind.Sequence
            && !_seenSingleSections.Add(kind))
        {
            throw new SpecParseException($"Duplicate '## {rawHeading}' section.", lineNumber);
        }

        Section = kind;
        if (kind == SpecSectionKind.Sequence)
        {
            int colon = rawHeading.IndexOf(':', StringComparison.Ordinal);
            CurrentSequenceLabel = colon >= 0 ? rawHeading[(colon + 1)..].Trim() : string.Empty;
            CurrentSequenceSeed = null;
        }
        else if (kind == SpecSectionKind.ExpectFailure)
        {
            ExpectFailure = new SpecExpectFailureBuilder(lineNumber);
        }
    }

    public void SetPendingStateTarget(string methodName, int lineNumber, bool isImplicit = false)
    {
        if (PendingStateTargetMethod is not null && !PendingStateTargetIsImplicit)
        {
            throw new SpecParseException(
                $"Duplicate '- Verify:' directive for '{methodName}'; previous '- Verify: {PendingStateTargetMethod}' on line {PendingStateTargetLine} was not followed by a 'stateDiagram-v2' Mermaid block.",
                lineNumber);
        }

        PendingStateTargetMethod = methodName;
        PendingStateTargetLine = lineNumber;
        PendingStateTargetIsImplicit = isImplicit;
    }

    public void ClearPendingStateTarget()
    {
        PendingStateTargetMethod = null;
        PendingStateTargetLine = 0;
        PendingStateTargetIsImplicit = false;
        PendingTerminalCheckMethod = null;
        PendingTerminalCheckLine = 0;
    }

    public void EnsureNoPendingStateTarget()
    {
        if (PendingStateTargetMethod is not null)
        {
            throw new SpecParseException(
                $"'- Verify: {PendingStateTargetMethod}' directive was not followed by a 'stateDiagram-v2' Mermaid block.",
                PendingStateTargetLine);
        }

        if (PendingTerminalCheckMethod is not null)
        {
            throw new SpecParseException(
                $"'- Terminal check: {PendingTerminalCheckMethod}' directive was not followed by a 'stateDiagram-v2' Mermaid block.",
                PendingTerminalCheckLine);
        }
    }

    public void BeginCodeFence(bool isMermaid, bool captureLines, bool preserveRawLines, int startLine, int fenceLength)
    {
        InCodeFence = true;
        IsMermaidFence = isMermaid;
        CaptureFenceLines = captureLines;
        PreserveRawFenceLines = preserveRawLines;
        FenceStartLine = startLine;
        OpeningFenceLength = fenceLength;
        FenceLines.Clear();
    }

    public void EndCodeFence()
    {
        InCodeFence = false;
        IsMermaidFence = false;
        CaptureFenceLines = false;
        PreserveRawFenceLines = false;
        FenceStartLine = 0;
        OpeningFenceLength = 0;
        FenceLines.Clear();
    }

    public void FlushFunction()
    {
        if (CurrentFunction is null)
        {
            return;
        }

        CurrentFunction.FlushSubSection();
        int fnIndex = Functions.Count;
        foreach ((int fuzzIndex, int runs, List<SpecFuzzGeneratorDraft> drafts, int lineNumber) in CurrentFunction.PendingFuzzDrafts)
        {
            PendingFuzzBlocks.Add(new PendingFuzzBlock(fnIndex, fuzzIndex, runs, drafts, lineNumber));
        }

        Functions.Add(CurrentFunction.Build());
        CurrentFunction = null;
    }
}

/// <summary>
/// Mutable builder for <see cref="SpecExpectFailure"/>.
/// </summary>
internal sealed class SpecExpectFailureBuilder(int lineNumber)
{
    public int LineNumber { get; } = lineNumber;

    public string? Stage { get; set; }

    public string? Contains { get; set; }

    public SpecExpectFailure Build()
    {
        if (string.IsNullOrWhiteSpace(Stage))
        {
            throw new SpecParseException("'## Expect Failure' section requires a '- Stage: `...`' directive.", LineNumber);
        }

        return new SpecExpectFailure(Stage, Contains, LineNumber);
    }
}

/// <summary>
/// Mutable builder for a single <see cref="SpecFunction"/> section.
/// </summary>
internal sealed class SpecFunctionBuilder(string name, List<SpecParameter> parameters, string returnType, int lineNumber)
{
    public string Name { get; } = name;

    public IReadOnlyList<SpecParameter> Parameters { get; } = parameters;

    public int LineNumber { get; } = lineNumber;

    public List<SpecContract> Contracts { get; } = [];

    public string[]? TableHeaders { get; set; }

    public List<IReadOnlyList<string>> TableRows { get; } = [];

    public List<SpecFuzzProperty> FuzzProperties { get; } = [];

    public List<(int FuzzIndex, int Runs, List<SpecFuzzGeneratorDraft> Drafts, int LineNumber)> PendingFuzzDrafts { get; } = [];

    public List<SpecCaseFixture> Cases { get; } = [];

    public List<SpecScenario> Scenarios { get; } = [];

    public List<SpecSimulation> Simulations { get; } = [];

    public string? UncheckedReason { get; set; }

    public FunctionSubSection SubSection { get; set; } = FunctionSubSection.None;

    public SpecFuzzBuilder? CurrentFuzz { get; set; }

    public SpecCaseBuilder? CurrentCase { get; set; }

    public SpecScenarioBuilder? CurrentScenario { get; set; }

    public SpecSimulationBuilder? CurrentSimulation { get; set; }

    public void FlushSubSection()
    {
        if (CurrentFuzz is not null)
        {
            if (CurrentFuzz.Expressions.Count == 0)
            {
                throw new SpecParseException("'#### Fuzz' block must declare at least one '- `...`' property expression.", CurrentFuzz.LineNumber);
            }

            int fuzzIndex = FuzzProperties.Count;
            FuzzProperties.Add(new SpecFuzzProperty(CurrentFuzz.Runs, [], CurrentFuzz.Expressions, CurrentFuzz.LineNumber));
            PendingFuzzDrafts.Add((fuzzIndex, CurrentFuzz.Runs, CurrentFuzz.GeneratorDrafts, CurrentFuzz.LineNumber));
            CurrentFuzz = null;
        }

        if (CurrentCase is not null)
        {
            Cases.Add(new SpecCaseFixture(CurrentCase.Label, CurrentCase.Bindings, CurrentCase.LineNumber, CurrentCase.FenceKeys));
            CurrentCase = null;
        }

        if (CurrentScenario is not null)
        {
            Scenarios.Add(new SpecScenario(CurrentScenario.Label, CurrentScenario.Steps, CurrentScenario.LineNumber));
            CurrentScenario = null;
        }

        if (CurrentSimulation is not null)
        {
            if (CurrentSimulation.Expressions.Count == 0)
            {
                throw new SpecParseException("'#### Simulate' block must declare at least one '- `...`' property expression.", CurrentSimulation.LineNumber);
            }

            Simulations.Add(new SpecSimulation(
                CurrentSimulation.Seeds,
                CurrentSimulation.SeedStart,
                CurrentSimulation.Expressions,
                CurrentSimulation.LineNumber,
                CurrentSimulation.GivenClauses,
                CurrentSimulation.FaultClauses,
                CurrentSimulation.Bindings,
                CurrentSimulation.Statements));
            CurrentSimulation = null;
        }

        SubSection = FunctionSubSection.None;
    }

    public SpecFunction Build()
    {
        SpecExampleTable? table = TableHeaders is null
            ? null
            : new SpecExampleTable(TableHeaders, TableRows);

        return new SpecFunction(Name, parameters, returnType, Contracts, table, FuzzProperties, Cases, Scenarios, LineNumber, Simulations, UncheckedReason);
    }
}

internal sealed class SpecFuzzBuilder(int runs, List<SpecFuzzGeneratorDraft> generatorDrafts, int lineNumber)
{
    public int Runs { get; } = runs;

    public List<SpecFuzzGeneratorDraft> GeneratorDrafts { get; } = generatorDrafts;

    public List<string> Expressions { get; } = [];

    public int LineNumber { get; } = lineNumber;
}

internal sealed class SpecCaseBuilder(string label, int lineNumber)
{
    public string Label { get; } = label;

    public int LineNumber { get; } = lineNumber;

    public Dictionary<string, string> Bindings { get; } = new(StringComparer.Ordinal);

    public List<string> FenceKeys { get; } = [];

    public string? PendingFenceKey { get; set; }
}

internal sealed class SpecScenarioBuilder(string label, int lineNumber)
{
    public string Label { get; } = label;

    public int LineNumber { get; } = lineNumber;

    public List<SpecScenarioStep> Steps { get; } = [];
}

internal sealed class SpecSimulationBuilder(int seeds, ulong seedStart, int lineNumber)
{
    public int Seeds { get; } = seeds;

    public ulong SeedStart { get; } = seedStart;

    public int LineNumber { get; } = lineNumber;

    public List<string> GivenClauses { get; } = [];

    public List<string> FaultClauses { get; } = [];

    public List<SpecSimulateBinding> Bindings { get; } = [];

    public HashSet<string> BindingNames { get; } = new(StringComparer.Ordinal);

    public List<SpecSimulateStatement> Statements { get; } = [];

    public List<string> Expressions { get; } = [];
}
