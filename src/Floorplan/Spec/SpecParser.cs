using System.Text.RegularExpressions;

namespace Floorplan.Spec;

/// <summary>
/// Parses Executable Markdown (<c>*.cs.md</c>) Floorplan specifications into a <see cref="FloorplanSpec"/> AST.
/// </summary>
public static partial class SpecParser
{
    private enum Section
    {
        Header,
        Permissions,
        Behavior,
        Other,
    }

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
        var state = new ParseState();

        for (int i = 0; i < lines.Length; i++)
        {
            ProcessLine(state, lines[i].Trim(), i + 1);
        }

        state.FlushFunction();

        if (string.IsNullOrWhiteSpace(state.Name))
        {
            throw new SpecParseException("Missing top-level '# <name>' heading.", 1);
        }

        return new FloorplanSpec(
            state.Name,
            string.Join(" ", state.SummaryLines),
            state.Permissions,
            state.Functions);
    }

    private static void ProcessLine(ParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            state.Name = trimmed[2..].Trim();
            state.Section = Section.Header;
            return;
        }

        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            state.Section = ParseSectionHeading(trimmed[3..].Trim());
            return;
        }

        if (state.Section == Section.Header)
        {
            if (trimmed.Length > 0)
            {
                state.SummaryLines.Add(trimmed);
            }

            return;
        }

        if (state.Section == Section.Permissions)
        {
            ParsePermissionLine(state, trimmed);
            return;
        }

        if (state.Section == Section.Behavior)
        {
            ParseBehaviorLine(state, trimmed, lineNumber);
        }
    }

    private static Section ParseSectionHeading(string heading) => heading switch
    {
        "Permissions" => Section.Permissions,
        "Behavior" => Section.Behavior,
        _ => Section.Other,
    };

    private static void ParsePermissionLine(ParseState state, string trimmed)
    {
        Match onlyMatch = OnlyPermissionRegex().Match(trimmed);
        if (!onlyMatch.Success)
        {
            return;
        }

        string raw = onlyMatch.Groups["caps"].Value;
        foreach (string item in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string cleaned = item.Trim('`', ' ');
            if (cleaned.Length > 0)
            {
                state.Permissions.Add(cleaned);
            }
        }
    }

    private static void ParseBehaviorLine(ParseState state, string trimmed, int lineNumber)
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

    private static FunctionBuilder ParseFunctionHeading(string heading, int lineNumber)
    {
        string unwrapped = heading.Trim('`', ' ');
        Match match = FunctionSignatureRegex().Match(unwrapped);
        if (!match.Success)
        {
            throw new SpecParseException($"Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.", lineNumber);
        }

        string name = match.Groups["name"].Value;
        string returnType = match.Groups["ret"].Value.Trim();
        List<SpecParameter> parameters = ParseParameters(match.Groups["params"].Value, lineNumber);

        return new FunctionBuilder(name, parameters, returnType);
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
            if (colon <= 0 || colon == segment.Length - 1)
            {
                throw new SpecParseException($"Invalid parameter declaration '{segment}'. Expected 'name: type'.", lineNumber);
            }

            list.Add(new SpecParameter(segment[..colon].Trim(), segment[(colon + 1)..].Trim()));
        }

        return list;
    }

    private static void TryParseContractBullet(FunctionBuilder builder, string trimmed)
    {
        Match whenThen = WhenThenRegex().Match(trimmed);
        if (whenThen.Success)
        {
            builder.Contracts.Add(new SpecContract(
                SpecContractKind.WhenThen,
                whenThen.Groups["post"].Value,
                whenThen.Groups["cond"].Value));
            return;
        }

        Match given = GivenRegex().Match(trimmed);
        if (given.Success)
        {
            builder.Contracts.Add(new SpecContract(SpecContractKind.Given, given.Groups["expr"].Value));
            return;
        }

        Match returns = ReturnsRegex().Match(trimmed);
        if (returns.Success)
        {
            builder.Contracts.Add(new SpecContract(SpecContractKind.Returns, returns.Groups["expr"].Value));
        }
    }

    private static void ParseTableRow(FunctionBuilder builder, string trimmed, int lineNumber)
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

    [GeneratedRegex(@"^-\s+Only:\s*(?<caps>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OnlyPermissionRegex();

    [GeneratedRegex(@"^(?<name>[A-Za-z_][A-Za-z0-9_]*)\((?<params>[^)]*)\)\s*->\s*(?<ret>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FunctionSignatureRegex();

    [GeneratedRegex(@"^-\s+Given\s+`(?<expr>[^`]+)`\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex GivenRegex();

    [GeneratedRegex(@"^-\s+Returns\s+`(?<expr>[^`]+)`\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ReturnsRegex();

    [GeneratedRegex(@"^-\s+When\s+`(?<cond>[^`]+)`\s*,\s*(?:then|returns)\s+`(?<post>[^`]+)`\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex WhenThenRegex();

    private sealed class ParseState
    {
        public string Name { get; set; } = string.Empty;

        public Section Section { get; set; } = Section.Header;

        public List<string> SummaryLines { get; } = [];

        public List<string> Permissions { get; } = [];

        public List<SpecFunction> Functions { get; } = [];

        public FunctionBuilder? CurrentFunction { get; set; }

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

    private sealed class FunctionBuilder(string name, List<SpecParameter> parameters, string returnType)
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
}
