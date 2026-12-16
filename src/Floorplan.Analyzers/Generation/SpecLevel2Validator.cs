using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.1 Level 2 structural constraints inside the <c>netstandard2.0</c>
/// Roslyn source generator (<c>FP0001</c>): single document-role section (<c>Behavior</c>/<c>Interface</c>/<c>Tests</c>),
/// <c>## Constants</c> extraction, reserved <c>result</c> parameter/constant name, and safe relative
/// <c>@file(...)</c> fixture paths.
/// </summary>
internal static class SpecLevel2Validator
{
    public static string StripBom(string content)
    {
        return content.Length > 0 && content[0] == '\uFEFF' ? content.Substring(1) : content;
    }

    public static bool IsLevel2SubSection(string heading)
    {
        return string.Equals(heading, "State Machine", StringComparison.Ordinal)
            || string.Equals(heading, "Fuzz", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz ", StringComparison.Ordinal)
            || heading.StartsWith("Fuzz(", StringComparison.Ordinal)
            || heading.StartsWith("Case:", StringComparison.Ordinal)
            || heading.StartsWith("Scenario:", StringComparison.Ordinal);
    }

    public static void ValidateDocumentRole(
        string sectionHeading,
        ref string? declaredRole,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        if (!string.Equals(sectionHeading, "Behavior", StringComparison.Ordinal)
            && !string.Equals(sectionHeading, "Interface", StringComparison.Ordinal)
            && !string.Equals(sectionHeading, "Tests", StringComparison.Ordinal))
        {
            return;
        }

        if (declaredRole is not null)
        {
            errors.Add(string.Equals(declaredRole, sectionHeading, StringComparison.Ordinal)
                ? $"Line {lineNumber}: Duplicate '## {sectionHeading}' section."
                : $"Line {lineNumber}: Conflicting top-level sections '## {declaredRole}' and '## {sectionHeading}'.");
            return;
        }

        declaredRole = sectionHeading;
    }

    public static void ParseConstantBullet(
        string trimmed,
        int lineNumber,
        Dictionary<string, string> constants,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (body.Length < 3 || body[0] != '`' || body[body.Length - 1] != '`')
        {
            return;
        }

        string inner = body.Substring(1, body.Length - 2);
        int eq = inner.IndexOf('=');
        if (eq <= 0 || eq >= inner.Length - 1)
        {
            return;
        }

        string name = inner.Substring(0, eq).Trim();
        string rawValue = inner.Substring(eq + 1).Trim();
        if (string.Equals(name, "result", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Constant cannot be named 'result' (reserved for postconditions).");
            return;
        }

        if (constants.ContainsKey(name))
        {
            errors.Add($"Line {lineNumber}: Duplicate constant '{name}'.");
            return;
        }

        constants[name] = rawValue;
    }

    public static void ValidateParameters(
        ImmutableArray<SpecParameterModel> parameters,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        for (int i = 0; i < parameters.Length; i++)
        {
            if (string.Equals(parameters[i].Name, "result", StringComparison.Ordinal))
            {
                errors.Add($"Line {lineNumber}: Parameter cannot be named 'result' (reserved for postconditions).");
            }
        }
    }

    public static void ValidateAtFileInLine(string line, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        int searchFrom = 0;
        while (searchFrom < line.Length)
        {
            int idx = line.IndexOf("@file(", searchFrom, StringComparison.Ordinal);
            if (idx < 0)
            {
                return;
            }

            int quoteStart = idx + 6;
            while (quoteStart < line.Length && char.IsWhiteSpace(line[quoteStart]))
            {
                quoteStart++;
            }

            if (quoteStart >= line.Length || line[quoteStart] != '"')
            {
                errors.Add($"Line {lineNumber}: Invalid '@file(...)' fixture path.");
                return;
            }

            int quoteEnd = line.IndexOf('"', quoteStart + 1);
            if (quoteEnd < 0)
            {
                errors.Add($"Line {lineNumber}: Unterminated '@file(...)' fixture path string.");
                return;
            }

            int closeParen = quoteEnd + 1;
            while (closeParen < line.Length && char.IsWhiteSpace(line[closeParen]))
            {
                closeParen++;
            }

            if (closeParen >= line.Length || line[closeParen] != ')')
            {
                errors.Add($"Line {lineNumber}: Unclosed '@file(...)' fixture reference.");
                return;
            }

            string path = line.Substring(quoteStart + 1, quoteEnd - (quoteStart + 1));
            if (IsUnsafePath(path))
            {
                errors.Add($"Line {lineNumber}: Unsafe '@file(\"{path}\")' fixture path.");
            }

            searchFrom = closeParen + 1;
        }
    }

    private static bool IsUnsafePath(string path)
    {
        if (path.Length == 0
            || path[0] == ' '
            || path[path.Length - 1] == ' '
            || path[0] == '/'
            || path[0] == '\\'
            || path.IndexOf("..", StringComparison.Ordinal) >= 0
            || path.IndexOf(':') >= 0)
        {
            return true;
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (char.IsControl(path[i]))
            {
                return true;
            }
        }

        return false;
    }
}
