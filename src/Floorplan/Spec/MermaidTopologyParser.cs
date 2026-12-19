namespace Floorplan.Spec;

/// <summary>
/// Parses VerifiedMark Core §9.3 Mermaid <c>flowchart</c> blocks under <c>## Topology</c>
/// into structured <see cref="SpecTopology"/> edge lists with capability labels.
/// </summary>
internal static class MermaidTopologyParser
{
    private static readonly HashSet<string> ValidDirections = new(StringComparer.Ordinal)
    {
        "LR",
        "RL",
        "TB",
        "TD",
        "BT",
    };

    public static SpecTopology ParseBlock(IReadOnlyList<(string Line, int LineNumber)> fenceLines, int fenceStartLine)
    {
        List<(string Line, int LineNumber)> nonEmpty = [];
        foreach ((string line, int lineNumber) in fenceLines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            nonEmpty.Add((trimmed, lineNumber));
        }

        if (nonEmpty.Count == 0)
        {
            throw new SpecParseException("Empty Mermaid block under '## Topology'; expected 'flowchart LR|RL|TB|TD|BT'.", fenceStartLine);
        }

        string direction = ParseHeader(nonEmpty[0].Line, nonEmpty[0].LineNumber);
        List<SpecTopologyEdge> edges = [];

        for (int i = 1; i < nonEmpty.Count; i++)
        {
            (string line, int lineNumber) = nonEmpty[i];
            if (IsIgnoredLayoutDirective(line))
            {
                continue;
            }

            if (TryParseEdge(line, lineNumber, out SpecTopologyEdge? edge) && edge is not null)
            {
                edges.Add(edge);
                continue;
            }

            if (IsStandaloneNodeDeclaration(line))
            {
                continue;
            }

            throw new SpecParseException(
                $"Invalid topology statement '{line}'. Expected 'modA --> modB' or 'modA -->|cap1, cap2| modB'.",
                lineNumber);
        }

        if (edges.Count == 0)
        {
            throw new SpecParseException(
                "Mermaid '## Topology' flowchart must declare at least one dependency edge.",
                nonEmpty[0].LineNumber);
        }

        return new SpecTopology(direction, edges, nonEmpty[0].LineNumber);
    }

    private static string ParseHeader(string headerLine, int lineNumber)
    {
        string[] parts = headerLine.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2
            && (string.Equals(parts[0], "flowchart", StringComparison.Ordinal)
                || string.Equals(parts[0], "graph", StringComparison.Ordinal))
            && ValidDirections.Contains(parts[1]))
        {
            return parts[1];
        }

        throw new SpecParseException(
            $"Invalid '## Topology' diagram header '{headerLine}'. Expected 'flowchart LR|RL|TB|TD|BT'.",
            lineNumber);
    }

    private static bool TryParseEdge(string line, int lineNumber, out SpecTopologyEdge? edge)
    {
        edge = null;
        string cleaned = line.EndsWith(';') ? line[..^1].TrimEnd() : line;

        int arrowIndex = cleaned.IndexOf("-->", StringComparison.Ordinal);
        if (arrowIndex <= 0)
        {
            return false;
        }

        string leftPart = cleaned[..arrowIndex].Trim();
        string rightPart = cleaned[(arrowIndex + 3)..].Trim();
        string rawCaps = string.Empty;

        // Form 1: modA -- cap1, cap2 --> modB
        int inlineLabelIdx = leftPart.IndexOf(" -- ", StringComparison.Ordinal);
        if (inlineLabelIdx > 0)
        {
            rawCaps = leftPart[(inlineLabelIdx + 4)..].Trim();
            leftPart = leftPart[..inlineLabelIdx].Trim();
        }
        else if (rightPart.StartsWith('|'))
        {
            // Form 2: modA -->|cap1, cap2| modB
            int closePipe = rightPart.IndexOf('|', 1);
            if (closePipe <= 0)
            {
                throw new SpecParseException($"Unterminated capability label in topology edge '{line}'.", lineNumber);
            }

            rawCaps = rightPart[1..closePipe].Trim();
            rightPart = rightPart[(closePipe + 1)..].Trim();
        }

        if (rightPart.Contains("-->", StringComparison.Ordinal))
        {
            throw new SpecParseException($"Chained topology edges are not supported on a single line: '{line}'.", lineNumber);
        }

        string from = ExtractNodeId(leftPart, lineNumber);
        string to = ExtractNodeId(rightPart, lineNumber);
        List<string> caps = ParseEdgeCapabilities(rawCaps, lineNumber);
        edge = new SpecTopologyEdge(from, to, caps, lineNumber);
        return true;
    }

    private static List<string> ParseEdgeCapabilities(string rawCaps, int lineNumber)
    {
        List<string> caps = [];
        if (string.IsNullOrWhiteSpace(rawCaps))
        {
            return caps;
        }

        foreach (string item in rawCaps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = item.Trim().Trim('`').Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (PermissionRules.IsRemovedCapabilityAlias(cleaned.ToLowerInvariant()))
            {
                throw new SpecParseException(
                    $"Removed VerifiedMark v0.1 capability alias '{cleaned}' is not allowed on a '## Topology' edge.",
                    lineNumber);
            }

            caps.Add(cleaned);
        }

        return caps;
    }

    private static string ExtractNodeId(string rawNode, int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(rawNode))
        {
            throw new SpecParseException("Missing node identifier in '## Topology' edge.", lineNumber);
        }

        int bracketIdx = rawNode.IndexOfAny(['[', '(', '{']);
        string id = (bracketIdx > 0 ? rawNode[..bracketIdx] : rawNode).Trim().Trim('`');
        if (!IsValidNodeId(id))
        {
            throw new SpecParseException($"Invalid topology node identifier '{rawNode}'.", lineNumber);
        }

        return id;
    }

    private static bool IsValidNodeId(string id)
    {
        if (id.Length == 0)
        {
            return false;
        }

        foreach (char c in id)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '/' or '.'))
            {
                return false;
            }
        }

        return char.IsAsciiLetter(id[0]) || id[0] == '_';
    }

    private static bool IsIgnoredLayoutDirective(string line)
    {
        return line.StartsWith("subgraph ", StringComparison.Ordinal)
            || string.Equals(line, "end", StringComparison.Ordinal)
            || line.StartsWith("classDef ", StringComparison.Ordinal)
            || line.StartsWith("class ", StringComparison.Ordinal)
            || line.StartsWith("style ", StringComparison.Ordinal)
            || line.StartsWith("direction ", StringComparison.Ordinal);
    }

    private static bool IsStandaloneNodeDeclaration(string line)
    {
        string cleaned = line.EndsWith(';') ? line[..^1].TrimEnd() : line;
        int bracketIdx = cleaned.IndexOfAny(['[', '(', '{']);
        string id = (bracketIdx > 0 ? cleaned[..bracketIdx] : cleaned).Trim();
        return IsValidNodeId(id) && (bracketIdx > 0 || !cleaned.Contains(' ', StringComparison.Ordinal));
    }
}
