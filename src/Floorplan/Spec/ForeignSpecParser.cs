namespace Floorplan.Spec;

/// <summary>
/// Parses foreign-profile VerifiedMark specifications (<c>*.rs.v.md</c>, <c>*.wasm.v.md</c>,
/// <c>*.trn.v.md</c>, <c>*.py.v.md</c>, <c>*.go.v.md</c>, <c>*.ts.v.md</c>, etc.) extracting
/// Core <c>## Permissions</c>, <c>## Limits</c> (<c>Overflow</c>), <c>## Constants</c>, and
/// <c>## Behavior</c> / <c>## Interface</c> contract clauses while tolerating profile-specific sections.
/// </summary>
internal static class ForeignSpecParser
{
    public static FloorplanSpec Parse(string markdown, string fallbackName)
    {
        if (markdown.Length > 0 && markdown[0] == '\uFEFF')
        {
            markdown = markdown[1..];
        }

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var state = new SpecParseState { Name = fallbackName };
        ForeignSection section = ForeignSection.Other;
        bool inFunctionSubSection = false;
        bool inFence = false;
        int fenceLen = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            int lineNumber = i + 1;
            string trimmed = lines[i].Trim();
            int ticks = SpecTextHelper.CountLeadingBackticks(trimmed);

            if (inFence)
            {
                if (ticks >= fenceLen && ticks == trimmed.Length)
                {
                    inFence = false;
                }

                continue;
            }

            if (ticks >= 3 && !trimmed[ticks..].Contains('`', StringComparison.Ordinal))
            {
                inFence = true;
                fenceLen = ticks;
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                state.FlushFunction();
                state.Name = trimmed[2..].Trim();
                section = ForeignSection.Other;
                inFunctionSubSection = false;
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                state.FlushFunction();
                inFunctionSubSection = false;
                section = ClassifyForeignSection(trimmed[3..].Trim());
                continue;
            }

            ProcessForeignLine(state, section, trimmed, lineNumber, ref inFunctionSubSection);
        }

        state.FlushFunction();

        return new FloorplanSpec(
            state.Name,
            string.Empty,
            state.Permissions,
            state.Functions,
            state.Overflow,
            Constants: state.Constants,
            PermissionMode: state.PermissionMode,
            DeniedPermissions: state.DeniedPermissions,
            HasExplicitOverflow: state.HasExplicitOverflow)
        {
            HasBehaviorSection = state.Functions.Count > 0,
        };
    }

    private static void ProcessForeignLine(
        SpecParseState state,
        ForeignSection section,
        string trimmed,
        int lineNumber,
        ref bool inFunctionSubSection)
    {
        if (trimmed.Length == 0)
        {
            return;
        }

        switch (section)
        {
            case ForeignSection.Permissions:
                SpecDirectiveParser.ParsePermissionLine(state, trimmed, lineNumber);
                break;

            case ForeignSection.Limits:
                if (IsOverflowLimitLine(trimmed))
                {
                    SpecDirectiveParser.ParseLimitLine(state, trimmed, lineNumber);
                }

                break;

            case ForeignSection.Constants:
                SpecLevel2Parser.ParseConstantLine(state, trimmed, lineNumber);
                break;

            case ForeignSection.Behavior:
                ProcessForeignBehaviorLine(state, trimmed, lineNumber, ref inFunctionSubSection);
                break;

            case ForeignSection.Other:
                break;
        }
    }

    private static void ProcessForeignBehaviorLine(
        SpecParseState state,
        string trimmed,
        int lineNumber,
        ref bool inFunctionSubSection)
    {
        if (trimmed.StartsWith("### ", StringComparison.Ordinal))
        {
            state.FlushFunction();
            inFunctionSubSection = false;
            state.CurrentFunction = SpecParser.ParseFunctionHeading(trimmed[4..].Trim(), lineNumber);
            return;
        }

        if (state.CurrentFunction is null)
        {
            return;
        }

        if (trimmed.StartsWith("#### ", StringComparison.Ordinal))
        {
            inFunctionSubSection = true;
            return;
        }

        if (inFunctionSubSection || trimmed.StartsWith('|'))
        {
            return;
        }

        if (IsCoreContractBullet(trimmed))
        {
            SpecDirectiveParser.TryParseContractBullet(SpecSectionKind.Behavior, state.CurrentFunction, trimmed, lineNumber);
        }
    }

    private static bool IsOverflowLimitLine(string trimmed)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string body = trimmed[2..].TrimStart();
        return body.StartsWith("Overflow:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCoreContractBullet(string trimmed)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string body = trimmed[2..].TrimStart();
        return body.StartsWith("Given ", StringComparison.Ordinal)
            || body.StartsWith("Returns ", StringComparison.Ordinal)
            || body.StartsWith("When ", StringComparison.Ordinal);
    }

    private static ForeignSection ClassifyForeignSection(string heading)
    {
        return heading switch
        {
            "Permissions" => ForeignSection.Permissions,
            "Limits" => ForeignSection.Limits,
            "Constants" => ForeignSection.Constants,
            "Behavior" or "Interface" => ForeignSection.Behavior,
            _ => ForeignSection.Other,
        };
    }

    private enum ForeignSection
    {
        Other,
        Permissions,
        Limits,
        Constants,
        Behavior,
    }
}
