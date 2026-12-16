namespace Floorplan.Spec;

/// <summary>
/// Parses Mermaid <c>stateDiagram-v2</c> fenced code blocks into <see cref="SpecStateMachine"/> AST nodes.
/// </summary>
internal static class MermaidStateDiagramParser
{
    private const string TerminalMarker = "[*]";

    /// <summary>
    /// Attempts to parse a fenced <c>mermaid</c> block as a <c>stateDiagram-v2</c> state machine.
    /// Returns <see langword="null"/> when the Mermaid block declares a different diagram type (e.g. <c>flowchart</c>).
    /// </summary>
    public static SpecStateMachine? TryParseBlock(
        IReadOnlyList<(string Line, int LineNumber)> blockLines,
        string? targetMethod)
    {
        int headerIndex = FindHeaderLineIndex(blockLines);
        if (headerIndex < 0)
        {
            return null;
        }

        (string headerLine, int headerLineNumber) = blockLines[headerIndex];
        if (!string.Equals(headerLine, "stateDiagram-v2", StringComparison.Ordinal))
        {
            return null;
        }

        var builder = new StateMachineBuilder(targetMethod, headerLineNumber);
        for (int i = headerIndex + 1; i < blockLines.Count; i++)
        {
            (string trimmed, int lineNumber) = blockLines[i];
            if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal) || IsDirectionDirective(trimmed))
            {
                continue;
            }

            if (TryParseStateAlias(trimmed, lineNumber, builder))
            {
                continue;
            }

            ParseTransitionLine(trimmed, lineNumber, builder);
        }

        if (builder.States.Count == 0)
        {
            throw new SpecParseException("Mermaid 'stateDiagram-v2' block declares no states or transitions.", headerLineNumber);
        }

        return builder.Build();
    }

    private static int FindHeaderLineIndex(IReadOnlyList<(string Line, int LineNumber)> blockLines)
    {
        for (int i = 0; i < blockLines.Count; i++)
        {
            string line = blockLines[i].Line;
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            return i;
        }

        return -1;
    }

    private static bool IsDirectionDirective(string trimmed)
    {
        if (!trimmed.StartsWith("direction ", StringComparison.Ordinal))
        {
            return false;
        }

        string dir = trimmed["direction ".Length..].Trim();
        return dir is "LR" or "RL" or "TB" or "BT";
    }

    private static bool TryParseStateAlias(string trimmed, int lineNumber, StateMachineBuilder builder)
    {
        if (!trimmed.StartsWith("state ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterState = trimmed["state ".Length..].TrimStart();
        if (afterState.StartsWith("-->", StringComparison.Ordinal))
        {
            return false;
        }

        int asIndex = afterState.LastIndexOf(" as ", StringComparison.Ordinal);
        if (asIndex <= 0)
        {
            throw new SpecParseException($"Invalid state declaration '{trimmed}'. Expected 'state \"Label\" as StateName'.", lineNumber);
        }

        string rawLabel = afterState[..asIndex].Trim();
        if (rawLabel.Length < 2 || rawLabel[0] != '"' || rawLabel[^1] != '"')
        {
            throw new SpecParseException($"Invalid state declaration '{trimmed}'. Expected 'state \"Label\" as StateName'.", lineNumber);
        }

        string ident = afterState[(asIndex + 4)..].Trim();
        if (!SpecParser.IsValidIdentifier(ident))
        {
            throw new SpecParseException($"Invalid state identifier '{ident}' in stateDiagram-v2.", lineNumber);
        }

        builder.AddState(ident);
        return true;
    }

    private static void ParseTransitionLine(string trimmed, int lineNumber, StateMachineBuilder builder)
    {
        int arrowIndex = trimmed.IndexOf("-->", StringComparison.Ordinal);
        if (arrowIndex < 0)
        {
            if (trimmed.Contains("->", StringComparison.Ordinal))
            {
                throw new SpecParseException($"Invalid transition arrow in '{trimmed}'. Use '-->' in stateDiagram-v2.", lineNumber);
            }

            throw new SpecParseException($"Unrecognized stateDiagram-v2 statement '{trimmed}'.", lineNumber);
        }

        if (trimmed.IndexOf("-->", arrowIndex + 3, StringComparison.Ordinal) >= 0)
        {
            throw new SpecParseException($"Chained transitions on a single line are not supported: '{trimmed}'.", lineNumber);
        }

        string rawFrom = trimmed[..arrowIndex].Trim();
        string right = trimmed[(arrowIndex + 3)..].Trim();

        string rawTo;
        string? label = null;
        int colonIndex = right.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex >= 0)
        {
            rawTo = right[..colonIndex].Trim();
            label = right[(colonIndex + 1)..].Trim();
            if (label.Length == 0)
            {
                throw new SpecParseException($"Transition label after ':' cannot be empty in '{trimmed}'.", lineNumber);
            }
        }
        else
        {
            rawTo = right;
        }

        ValidateEndpoint(rawFrom, lineNumber);
        ValidateEndpoint(rawTo, lineNumber);

        bool fromTerminal = string.Equals(rawFrom, TerminalMarker, StringComparison.Ordinal);
        bool toTerminal = string.Equals(rawTo, TerminalMarker, StringComparison.Ordinal);

        if (fromTerminal && toTerminal)
        {
            throw new SpecParseException("Invalid transition '[*] --> [*]' in stateDiagram-v2.", lineNumber);
        }

        if (fromTerminal)
        {
            builder.AddInitialState(rawTo);
            return;
        }

        if (toTerminal)
        {
            builder.AddTerminalState(rawFrom);
            return;
        }

        builder.AddTransition(rawFrom, rawTo, label, lineNumber);
    }

    private static void ValidateEndpoint(string endpoint, int lineNumber)
    {
        if (string.Equals(endpoint, TerminalMarker, StringComparison.Ordinal))
        {
            return;
        }

        if (!SpecParser.IsValidIdentifier(endpoint))
        {
            throw new SpecParseException($"Invalid state identifier '{endpoint}' in stateDiagram-v2.", lineNumber);
        }
    }

    private sealed class StateMachineBuilder(string? targetMethod, int headerLineNumber)
    {
        private readonly HashSet<string> _stateSet = new(StringComparer.Ordinal);
        private readonly HashSet<string> _initialSet = new(StringComparer.Ordinal);
        private readonly HashSet<string> _terminalSet = new(StringComparer.Ordinal);

        public List<string> States { get; } = [];

        public List<string> InitialStates { get; } = [];

        public List<string> TerminalStates { get; } = [];

        public List<SpecStateTransition> Transitions { get; } = [];

        public void AddState(string name)
        {
            if (_stateSet.Add(name))
            {
                States.Add(name);
            }
        }

        public void AddInitialState(string name)
        {
            AddState(name);
            if (_initialSet.Add(name))
            {
                InitialStates.Add(name);
            }
        }

        public void AddTerminalState(string name)
        {
            AddState(name);
            if (_terminalSet.Add(name))
            {
                TerminalStates.Add(name);
            }
        }

        public void AddTransition(string from, string to, string? label, int lineNumber)
        {
            AddState(from);
            AddState(to);
            Transitions.Add(new SpecStateTransition(from, to, label, lineNumber));
        }

        public SpecStateMachine Build()
        {
            return new SpecStateMachine(
                States,
                InitialStates,
                TerminalStates,
                Transitions,
                targetMethod,
                headerLineNumber);
        }
    }
}
