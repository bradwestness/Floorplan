using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

internal enum SpecMarkdownSectionKind
{
    Header,
    Behavior,
    Constants,
    Permissions,
    Limits,
    Implements,
    Bindings,
    Imports,
    AuxiliaryRole,
    Sequence,
    Other,
}

internal sealed class SpecMarkdownParseState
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
    public SpecMarkdownSectionKind Section;
    public bool HasAuxiliaryFunction;
    public bool InAuxiliarySubSection;
    public bool InSubSection;
    public bool InScenario;
    public bool InSequenceSubSection;
    public bool InSimulate;
    public int SimulateStartLine;
    public bool SimulateHasProperty;
    public bool SimulateHasBinding;
    public HashSet<string> SimulateBindingNames { get; } = new(StringComparer.Ordinal);
    public List<(string Heading, int LineNumber)> FuzzHeadings { get; } = [];
    public Dictionary<string, string> Constants { get; } = new(StringComparer.Ordinal);
    public char FenceChar;
    public int FenceLength;
    public int FenceStartLine;
    public bool CaptureSequenceFence;
    public List<(string Line, int LineNumber)> FenceLines { get; } = [];
    public SpecMarkdownFunctionBuilder? CurrentFunction;
    public ImmutableArray<SpecFunctionModel>.Builder Functions { get; } = ImmutableArray.CreateBuilder<SpecFunctionModel>();
    public ImmutableArray<string>.Builder Errors { get; } = ImmutableArray.CreateBuilder<string>();

    public void ResetSectionFlags()
    {
        Section = SpecMarkdownSectionKind.Header;
        HasAuxiliaryFunction = false;
        InAuxiliarySubSection = false;
        InSubSection = false;
        InScenario = false;
        InSequenceSubSection = false;
    }

    public void SetSection(string section)
    {
        ResetSectionFlags();
        if (string.Equals(section, "Sequence", StringComparison.Ordinal)
            || section.StartsWith("Sequence:", StringComparison.Ordinal))
        {
            Section = SpecMarkdownSectionKind.Sequence;
            return;
        }

        Section = section switch
        {
            "Behavior" => SpecMarkdownSectionKind.Behavior,
            "Constants" => SpecMarkdownSectionKind.Constants,
            "Permissions" => SpecMarkdownSectionKind.Permissions,
            "Limits" => SpecMarkdownSectionKind.Limits,
            "Implements" => SpecMarkdownSectionKind.Implements,
            "Bindings" => SpecMarkdownSectionKind.Bindings,
            "Imports" => SpecMarkdownSectionKind.Imports,
            "Interface" or "Tests" => SpecMarkdownSectionKind.AuxiliaryRole,
            _ => SpecMarkdownSectionKind.Other,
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
        SimulateHasBinding = false;
        SimulateBindingNames.Clear();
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

internal sealed class SpecMarkdownFunctionBuilder
{
    private readonly ImmutableArray<SpecExampleTableModel>.Builder _tables = ImmutableArray.CreateBuilder<SpecExampleTableModel>();

    public SpecMarkdownFunctionBuilder(string name, ImmutableArray<SpecParameterModel> parameters, string returnType)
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
