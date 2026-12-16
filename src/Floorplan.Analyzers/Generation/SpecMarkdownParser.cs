using System.Collections.Immutable;
using System.Text;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Lightweight, deterministic <c>netstandard2.0</c> parser extracting the document title,
/// <c>## Behavior</c> functions, <c>- Given</c> preconditions, and Markdown example tables from <c>*.cs.md</c>.
/// </summary>
internal static class SpecMarkdownParser
{
    public static SpecParseResult Parse(string filePath, string? content)
    {
        if (content is null || string.IsNullOrWhiteSpace(content))
        {
            return new SpecParseResult(filePath, null, ImmutableArray.Create("Specification file is empty."));
        }

        string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var state = new ParseState();

        for (int i = 0; i < lines.Length; i++)
        {
            ProcessLine(state, lines[i].Trim(), i + 1);
        }

        if (state.FenceLength > 0)
        {
            state.Errors.Add($"Line {state.FenceStartLine}: Unclosed fenced code block.");
        }

        state.FlushFunction();

        if (state.Title is not string title || string.IsNullOrWhiteSpace(title))
        {
            state.Errors.Add("Missing top-level '# <name>' heading.");
            return new SpecParseResult(filePath, null, state.Errors.ToImmutable());
        }

        var document = new SpecDocument(title, state.Functions.ToImmutable());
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
            state.FlushFunction();
            state.Title = trimmed.Substring(2).Trim();
            state.InBehavior = false;
            return;
        }

        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            string section = trimmed.Substring(3).Trim();
            state.InBehavior = string.Equals(section, "Behavior", StringComparison.Ordinal);
            return;
        }

        if (!state.InBehavior)
        {
            return;
        }

        ProcessBehaviorLine(state, trimmed, lineNumber);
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

    private static void ProcessBehaviorLine(ParseState state, string trimmed, int lineNumber)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            string heading = trimmed.Substring(4).Trim();
            state.CurrentFunction = TryParseFunctionHeading(heading);
            if (state.CurrentFunction is null)
            {
                state.Errors.Add($"Line {lineNumber}: Invalid function heading '{heading}'. Expected 'name(arg: type) -> ret'.");
            }

            return;
        }

        if (state.CurrentFunction is null)
        {
            return;
        }

        if (trimmed.Length == 0 || trimmed[0] != '|')
        {
            state.CurrentFunction.EndCurrentTable();
            if (trimmed.Length > 0)
            {
                ProcessGivenBullet(state, state.CurrentFunction, trimmed, lineNumber);
            }

            return;
        }

        ParseTableRow(state, state.CurrentFunction, trimmed, lineNumber);
    }

    private static void ProcessGivenBullet(ParseState state, FunctionBuilder function, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string afterDash = trimmed.Substring(2).TrimStart();
        if (!afterDash.StartsWith("Given ", StringComparison.Ordinal))
        {
            return;
        }

        string body = afterDash.Substring(6).Trim();
        if (TryUnwrapCodeSpan(body, out string givenExpr))
        {
            function.GivenClauses.Add(givenExpr);
        }
        else
        {
            state.Errors.Add($"Line {lineNumber}: Malformed Given clause '{trimmed}'. Expected backtick-wrapped expression.");
        }
    }

    private static bool TryUnwrapCodeSpan(string body, out string inner)
    {
        inner = string.Empty;
        int tickCount = CountLeadingRun(body, '`');
        if (tickCount == 0 || body.Length <= tickCount * 2)
        {
            return false;
        }

        int trailingCount = 0;
        while (trailingCount < body.Length && body[body.Length - 1 - trailingCount] == '`')
        {
            trailingCount++;
        }

        if (trailingCount != tickCount)
        {
            return false;
        }

        string candidate = body.Substring(tickCount, body.Length - (tickCount * 2));
        if (tickCount == 1 && candidate.IndexOf('`') >= 0)
        {
            return false;
        }

        if (candidate.Length >= 2 && candidate[0] == ' ' && candidate[candidate.Length - 1] == ' ')
        {
            candidate = candidate.Substring(1, candidate.Length - 2);
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        inner = candidate;
        return true;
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
            foreach (string rawSegment in rawParams.Split(','))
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
        ImmutableArray<string> row = SplitMarkdownTableRow(trimmed);
        bool allSeparator = row.Length > 0;
        for (int i = 0; i < row.Length; i++)
        {
            if (!IsSeparatorCell(row[i]))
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

        builder.CurrentRows.Add(row);
    }

    private static ImmutableArray<string> SplitMarkdownTableRow(string trimmed)
    {
        string inner = StripOuterPipes(trimmed);
        ImmutableArray<string>.Builder cells = ImmutableArray.CreateBuilder<string>();
        var current = new StringBuilder();
        char activeQuote = '\0';
        bool escaped = false;

        for (int i = 0; i < inner.Length; i++)
        {
            char ch = inner[i];
            if (escaped)
            {
                if (ch != '|')
                {
                    current.Append('\\');
                }

                current.Append(ch);
                escaped = false;
                continue;
            }

            if (ch == '\\' && activeQuote != '`')
            {
                escaped = true;
                continue;
            }

            if (activeQuote == '\0' && ch == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            activeQuote = UpdateQuoteState(activeQuote, ch);
            current.Append(ch);
        }

        if (escaped)
        {
            current.Append('\\');
        }

        cells.Add(current.ToString().Trim());
        return cells.ToImmutable();
    }

    private static string StripOuterPipes(string trimmed)
    {
        string inner = trimmed;
        if (inner.Length > 0 && inner[0] == '|')
        {
            inner = inner.Substring(1);
        }

        if (inner.Length > 0 && inner[inner.Length - 1] == '|' && !IsEscapedAt(inner, inner.Length - 1))
        {
            inner = inner.Substring(0, inner.Length - 1);
        }

        return inner;
    }

    private static char UpdateQuoteState(char activeQuote, char ch)
    {
        if (activeQuote != '\0')
        {
            return ch == activeQuote ? '\0' : activeQuote;
        }

        return ch is '"' or '\'' or '`' ? ch : '\0';
    }

    private static bool IsEscapedAt(string text, int index)
    {
        int slashes = 0;
        for (int i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return (slashes & 1) == 1;
    }

    private static bool IsSeparatorCell(string cell)
    {
        string stripped = cell.Trim(':', ' ');
        if (stripped.Length == 0)
        {
            return false;
        }

        foreach (char ch in stripped)
        {
            if (ch != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidIdentifier(string value)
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

    private static bool IsIdentStart(char ch) => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_';

    private static bool IsIdentPart(char ch) => IsIdentStart(ch) || (ch >= '0' && ch <= '9');

    private sealed class ParseState
    {
        public string? Title;
        public bool InBehavior;
        public char FenceChar;
        public int FenceLength;
        public int FenceStartLine;
        public FunctionBuilder? CurrentFunction;
        public ImmutableArray<SpecFunctionModel>.Builder Functions { get; } = ImmutableArray.CreateBuilder<SpecFunctionModel>();
        public ImmutableArray<string>.Builder Errors { get; } = ImmutableArray.CreateBuilder<string>();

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
