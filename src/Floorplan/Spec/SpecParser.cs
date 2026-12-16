namespace Floorplan.Spec;

/// <summary>
/// Parses Executable Markdown (<c>*.cs.md</c>) Floorplan specifications into a <see cref="FloorplanSpec"/> AST.
/// </summary>
public static class SpecParser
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
        return new FunctionBuilder(name, parameters, returnType);
    }

    private static bool IsValidIdentifier(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        if (!char.IsLetter(value[0]) && value[0] != '_')
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!char.IsLetterOrDigit(value[i]) && value[i] != '_')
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
        if (value.Length < 3 || value[0] != '`' || value[^1] != '`')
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
