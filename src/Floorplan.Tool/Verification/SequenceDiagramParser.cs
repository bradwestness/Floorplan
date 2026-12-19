using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A parsed directive or assertion step inside a Mermaid <c>sequenceDiagram</c> block.
/// </summary>
internal abstract record SequenceStep;

internal sealed record SequenceParticipantStep(string Alias, string DisplayName) : SequenceStep;

internal sealed record SequenceCallStep(string Caller, string Callee, string FunctionName, IReadOnlyList<string> RawArguments) : SequenceStep;

internal sealed record SequenceReturnStep(string From, string To, string ExpectedExpression) : SequenceStep;

internal sealed record SequenceStdoutNoteStep(string ExpectedStdout) : SequenceStep;

/// <summary>
/// Parses Mermaid <c>sequenceDiagram</c> lines (participants, calls, return assertions, and
/// <c>Note ...: stdout "..."</c> assertions) for <see cref="SequenceRunner"/>.
/// </summary>
internal static class SequenceDiagramParser
{
    public static bool TryParseLine(string rawLine, out SequenceStep? step, out string? error)
    {
        step = null;
        error = null;
        string line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
        {
            return true;
        }

        if (TryParseParticipant(line, out SequenceParticipantStep? participant))
        {
            step = participant;
            return true;
        }

        if (TryParseNoteStdout(line, out SequenceStdoutNoteStep? note, out error))
        {
            step = note;
            return error is null;
        }

        if (TrySplitReturnArrow(line, out string retFrom, out string retTo, out string retExpr))
        {
            step = new SequenceReturnStep(retFrom, retTo, retExpr);
            return true;
        }

        if (TrySplitCallArrow(line, out string caller, out string callee, out string callExpr))
        {
            if (!TryParseCallExpression(callExpr, out string fnName, out List<string> args))
            {
                error = $"Invalid call expression '{callExpr}'.";
                return false;
            }

            step = new SequenceCallStep(caller, callee, fnName, args);
            return true;
        }

        error = $"Unrecognized sequenceDiagram line '{line}'.";
        return false;
    }

    private static bool TryParseParticipant(string line, out SequenceParticipantStep? step)
    {
        step = null;
        if (!line.StartsWith("participant ", StringComparison.Ordinal)
            && !line.StartsWith("actor ", StringComparison.Ordinal))
        {
            return false;
        }

        int space = line.IndexOf(' ');
        string rest = line[(space + 1)..].Trim();
        int asIdx = rest.IndexOf(" as ", StringComparison.Ordinal);
        if (asIdx > 0)
        {
            string alias = rest[..asIdx].Trim();
            string display = rest[(asIdx + 4)..].Trim();
            if (alias.Length > 0 && display.Length > 0)
            {
                step = new SequenceParticipantStep(alias, display);
                return true;
            }
        }

        if (rest.Length > 0)
        {
            step = new SequenceParticipantStep(rest, rest);
            return true;
        }

        return false;
    }

    private static bool TryParseNoteStdout(string line, out SequenceStdoutNoteStep? step, out string? error)
    {
        step = null;
        error = null;
        if (!line.StartsWith("Note ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int colon = line.IndexOf(':');
        if (colon < 0)
        {
            error = $"Malformed sequence Note '{line}'.";
            return true;
        }

        string body = line[(colon + 1)..].Trim();
        if (!body.StartsWith("stdout ", StringComparison.Ordinal))
        {
            return false;
        }

        string literal = body[7..].Trim();
        try
        {
            if (ScenarioClauseParser.TryParseQuotedString(literal, out string parsed))
            {
                step = new SequenceStdoutNoteStep(parsed);
                return true;
            }
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return true;
        }

        error = $"Invalid stdout literal in '{line}'. Expected quoted string.";
        return true;
    }

    private static bool TrySplitReturnArrow(string line, out string from, out string to, out string payload)
    {
        return TrySplitArrow(line, "-->>", out from, out to, out payload)
            || TrySplitArrow(line, "-->", out from, out to, out payload);
    }

    private static bool TrySplitCallArrow(string line, out string from, out string to, out string payload)
    {
        return TrySplitArrow(line, "->>", out from, out to, out payload)
            || TrySplitArrow(line, "->", out from, out to, out payload);
    }

    private static bool TrySplitArrow(string line, string arrow, out string from, out string to, out string payload)
    {
        from = string.Empty;
        to = string.Empty;
        payload = string.Empty;
        int arrowIdx = line.IndexOf(arrow, StringComparison.Ordinal);
        if (arrowIdx <= 0)
        {
            return false;
        }

        int colon = line.IndexOf(':', arrowIdx + arrow.Length);
        if (colon <= arrowIdx + arrow.Length)
        {
            return false;
        }

        from = line[..arrowIdx].Trim();
        to = line[(arrowIdx + arrow.Length)..colon].Trim();
        payload = line[(colon + 1)..].Trim();
        return from.Length > 0 && to.Length > 0 && payload.Length > 0;
    }

    private static bool TryParseCallExpression(string expr, out string fnName, out List<string> args)
    {
        fnName = string.Empty;
        args = [];
        int open = expr.IndexOf('(');
        int close = expr.LastIndexOf(')');
        if (open <= 0 || close != expr.Length - 1)
        {
            return false;
        }

        fnName = expr[..open].Trim();
        if (!IsValidIdentifier(fnName))
        {
            return false;
        }

        string inside = expr[(open + 1)..close].Trim();
        if (inside.Length == 0)
        {
            return true;
        }

        args = SplitCallArguments(inside);
        return true;
    }

    private static List<string> SplitCallArguments(string inside)
    {
        var args = new List<string>();
        int depth = 0;
        char quote = '\0';
        bool escaped = false;
        int start = 0;

        for (int i = 0; i < inside.Length; i++)
        {
            char c = inside[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (c == '\\' && quote != '\0')
            {
                escaped = true;
                continue;
            }

            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                args.Add(inside[start..i].Trim());
                start = i + 1;
            }
        }

        args.Add(inside[start..].Trim());
        return args;
    }

    private static bool IsValidIdentifier(string value)
    {
        if (value.Length == 0 || !(char.IsAsciiLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!(char.IsAsciiLetterOrDigit(value[i]) || value[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }
}

internal sealed class SequenceParticipantCandidate
{
    private readonly HashSet<string> _names;

    public SequenceParticipantCandidate(Type clrType, FloorplanSpec spec, string specPath)
    {
        ClrType = clrType;
        Spec = spec;
        _names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { clrType.Name };
        if (!string.IsNullOrEmpty(clrType.FullName))
        {
            _names.Add(clrType.FullName);
        }

        if (!string.IsNullOrWhiteSpace(spec.Name))
        {
            _names.Add(spec.Name);
            int slash = spec.Name.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < spec.Name.Length)
            {
                _names.Add(spec.Name[(slash + 1)..]);
            }
        }

        string fileName = Path.GetFileName(specPath);
        int dot = fileName.IndexOf(".v.md", StringComparison.OrdinalIgnoreCase);
        if (dot > 0)
        {
            string withoutVmd = fileName[..dot];
            int extDot = withoutVmd.LastIndexOf('.');
            _names.Add(extDot > 0 ? withoutVmd[..extDot] : withoutVmd);
        }
    }

    public Type ClrType { get; }

    public FloorplanSpec Spec { get; }

    public bool MatchesName(string name) => _names.Contains(name);
}
