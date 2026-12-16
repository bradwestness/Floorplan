namespace Floorplan.Spec;

/// <summary>
/// Mutable parser state accumulated while scanning a <c>*.cs.md</c> specification.
/// </summary>
internal sealed class SpecParseState
{
    public string Name { get; set; } = string.Empty;

    public SpecSectionKind Section { get; set; } = SpecSectionKind.Header;

    public OverflowMode Overflow { get; set; } = OverflowMode.Unbounded;

    public List<string> SummaryLines { get; } = [];

    public List<string> Permissions { get; } = [];

    public List<SpecFunction> Functions { get; } = [];

    public List<SpecStateMachine> StateMachines { get; } = [];

    public SpecFunctionBuilder? CurrentFunction { get; set; }

    public string? PendingStateTargetMethod { get; private set; }

    public int PendingStateTargetLine { get; private set; }

    public bool InCodeFence { get; private set; }

    public bool IsMermaidFence { get; private set; }

    public int FenceStartLine { get; private set; }

    public int OpeningFenceLength { get; private set; }

    public List<(string Line, int LineNumber)> FenceLines { get; } = [];

    public void SetPendingStateTarget(string methodName, int lineNumber)
    {
        if (PendingStateTargetMethod is not null)
        {
            throw new SpecParseException(
                $"Duplicate '- Verify:' directive for '{methodName}'; previous '- Verify: {PendingStateTargetMethod}' on line {PendingStateTargetLine} was not followed by a 'stateDiagram-v2' Mermaid block.",
                lineNumber);
        }

        PendingStateTargetMethod = methodName;
        PendingStateTargetLine = lineNumber;
    }

    public void ClearPendingStateTarget()
    {
        PendingStateTargetMethod = null;
        PendingStateTargetLine = 0;
    }

    public void EnsureNoPendingStateTarget()
    {
        if (PendingStateTargetMethod is not null)
        {
            throw new SpecParseException(
                $"'- Verify: {PendingStateTargetMethod}' directive was not followed by a 'stateDiagram-v2' Mermaid block.",
                PendingStateTargetLine);
        }
    }

    public void BeginCodeFence(bool isMermaid, int startLine, int fenceLength)
    {
        InCodeFence = true;
        IsMermaidFence = isMermaid;
        FenceStartLine = startLine;
        OpeningFenceLength = fenceLength;
        FenceLines.Clear();
    }

    public void EndCodeFence()
    {
        InCodeFence = false;
        IsMermaidFence = false;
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

        Functions.Add(CurrentFunction.Build());
        CurrentFunction = null;
    }
}

/// <summary>
/// Mutable builder for a single <see cref="SpecFunction"/> section under <c>## Behavior</c>.
/// </summary>
internal sealed class SpecFunctionBuilder(string name, List<SpecParameter> parameters, string returnType)
{
    public List<SpecContract> Contracts { get; } = [];

    public string[]? TableHeaders { get; set; }

    public List<IReadOnlyList<string>> TableRows { get; } = [];

    public SpecFunction Build()
    {
        SpecExampleTable? table = TableHeaders is null
            ? null
            : new SpecExampleTable(TableHeaders, TableRows);

        return new SpecFunction(name, parameters, returnType, Contracts, table);
    }
}
