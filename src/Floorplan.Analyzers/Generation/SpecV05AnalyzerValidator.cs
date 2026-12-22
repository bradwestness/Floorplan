using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Validates VerifiedMark Core v0.5 parse-time rules inside the <c>netstandard2.0</c>
/// Roslyn source generator (<c>FP0001</c>): <c>- Unchecked: `&lt;reason&gt;`</c>, §6.1 no silent prose
/// on <c>## Behavior</c> exports, §6.5 balanced concrete-only <c>bool</c> coverage, and
/// <c>## Expect Failure</c> canonical stage names.
/// </summary>
internal static class SpecV05AnalyzerValidator
{
    private static readonly HashSet<string> CanonicalStages = new(StringComparer.Ordinal)
    {
        "parse",
        "dependencies",
        "check",
        "capabilities",
        "export",
        "proof",
        "budget",
        "scenario",
        "simulate",
        "vacuity",
        "coverage",
        "mutation",
    };

    public static bool TryValidateUncheckedBullet(
        bool isBehaviorSection,
        SpecMarkdownFunctionBuilder? fn,
        string trimmed,
        int lineNumber,
        ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return false;
        }

        string afterDash = trimmed.Substring(2).TrimStart();
        if (!afterDash.StartsWith("Unchecked:", StringComparison.Ordinal)
            && !afterDash.StartsWith("Unchecked ", StringComparison.Ordinal)
            && !string.Equals(afterDash, "Unchecked", StringComparison.Ordinal))
        {
            return false;
        }

        if (!isBehaviorSection)
        {
            errors.Add($"Line {lineNumber}: '- Unchecked:' is valid only on '## Behavior' exports, not '## Interface' or '## Tests'.");
            return true;
        }

        if (!afterDash.StartsWith("Unchecked:", StringComparison.Ordinal))
        {
            errors.Add($"Line {lineNumber}: Invalid '- Unchecked:' directive '{trimmed}'. Expected '- Unchecked: `<reason>`'.");
            return true;
        }

        string rawReason = afterDash.Substring(10).Trim();
        if (!SpecFederationValidator.TryUnwrapSingleBackticks(rawReason, out string reason))
        {
            errors.Add($"Line {lineNumber}: '- Unchecked:' requires a non-empty backtick-delimited reason string.");
            return true;
        }

        if (fn is not null)
        {
            if (fn.UncheckedReason is not null)
            {
                errors.Add($"Line {lineNumber}: Duplicate '- Unchecked:' directive on function '{fn.Name}'.");
                return true;
            }

            fn.UncheckedReason = reason;
        }

        return true;
    }

    public static void ValidateExpectFailureBullet(string trimmed, int lineNumber, ImmutableArray<string>.Builder errors)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        if (!body.StartsWith("Stage:", StringComparison.Ordinal))
        {
            return;
        }

        string stage = body.Substring(6).Trim('`', ' ');
        if (stage.Length == 0 || !CanonicalStages.Contains(stage))
        {
            errors.Add($"Line {lineNumber}: Unrecognized stage '{stage}' in '## Expect Failure'.");
        }
    }

    public static void CollectInvariantType(string trimmed, HashSet<string> invariantTypes)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).Trim();
        if (body.Length < 3 || body[0] != '`')
        {
            return;
        }

        int endType = body.IndexOf('`', 1);
        if (endType > 1)
        {
            string typeName = body.Substring(1, endType - 1).Trim();
            if (typeName.Length > 0)
            {
                invariantTypes.Add(typeName);
            }
        }
    }

    public static void ValidateStateMachineDirective(string trimmed, HashSet<string> diagramMethods, ref bool hasVerify)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed.Substring(2).TrimStart();
        if (body.StartsWith("Verify:", StringComparison.Ordinal))
        {
            string name = body.Substring(7).Trim('`', ' ');
            if (SpecMarkdownParser.IsValidIdentifier(name))
            {
                diagramMethods.Add(name);
                hasVerify = true;
            }
        }
        else if (body.StartsWith("Terminal check:", StringComparison.Ordinal))
        {
            string name = body.Substring(15).Trim('`', ' ');
            if (SpecMarkdownParser.IsValidIdentifier(name))
            {
                diagramMethods.Add(name);
            }
        }
    }

    public static void CollectSequenceMethods(List<(string Line, int LineNumber)> fenceLines, HashSet<string> diagramMethods)
    {
        for (int i = 0; i < fenceLines.Count; i++)
        {
            string trimmed = fenceLines[i].Line.Trim();
            if (trimmed.Length == 0
                || trimmed.StartsWith("%%", StringComparison.Ordinal)
                || trimmed.StartsWith("participant ", StringComparison.Ordinal)
                || trimmed.StartsWith("actor ", StringComparison.Ordinal)
                || trimmed.StartsWith("Note ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int colon = trimmed.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string header = trimmed.Substring(0, colon);
            if (header.IndexOf("--", StringComparison.Ordinal) >= 0 || header.IndexOf('-') < 0)
            {
                continue;
            }

            string payload = trimmed.Substring(colon + 1).Trim();
            int open = payload.IndexOf('(');
            if (open <= 0)
            {
                continue;
            }

            string name = payload.Substring(0, open).Trim();
            if (SpecMarkdownParser.IsValidIdentifier(name))
            {
                diagramMethods.Add(name);
            }
        }
    }

    public static void ValidateBehaviorExports(SpecMarkdownParseState state)
    {
        if (!string.Equals(state.DeclaredRole ?? "Behavior", "Behavior", StringComparison.Ordinal)
            || state.FunctionCheckSummaries.Count == 0)
        {
            return;
        }

        foreach (BehaviorFunctionCheckSummary fn in state.FunctionCheckSummaries)
        {
            bool inDiagram = fn.HasOwnStateMachine
                || state.DiagramMethods.Contains(fn.Name)
                || (state.HasUnboundStateMachine && fn.Parameters.Length == 2);
            bool hasInvariantObligation = HasInvariantTypeReference(fn, state.InvariantTypes);
            if (!HasVerificationObligation(fn, inDiagram, hasInvariantObligation))
            {
                state.Errors.Add(
                    $"Line {fn.LineNumber}: Behavior export '{fn.Name}' has no postcondition, executable check, diagram participation, or '- Unchecked: `<reason>`' opt-out (Core v0.5 §6.1).");
                continue;
            }

            if (RequiresBalancedBoolExamples(fn, inDiagram, hasInvariantObligation))
            {
                ValidateBalancedBoolExamples(fn, state.Constants, state.Errors);
            }
        }
    }

    private static bool HasVerificationObligation(BehaviorFunctionCheckSummary fn, bool inDiagram, bool hasInvariantObligation)
    {
        return fn.HasPostcondition
            || hasInvariantObligation
            || fn.HasTableRows
            || fn.HasCases
            || fn.HasScenarios
            || fn.HasFuzz
            || fn.HasSimulate
            || inDiagram
            || fn.IsUnchecked;
    }

    private static bool RequiresBalancedBoolExamples(BehaviorFunctionCheckSummary fn, bool inDiagram, bool hasInvariantObligation)
    {
        return IsBoolReturnType(fn.ReturnType)
            && !fn.IsUnchecked
            && !fn.HasPostcondition
            && !hasInvariantObligation
            && !fn.HasScenarios
            && !fn.HasFuzz
            && !fn.HasSimulate
            && !inDiagram;
    }

    private static bool HasInvariantTypeReference(BehaviorFunctionCheckSummary fn, HashSet<string> invariantTypes)
    {
        if (invariantTypes.Count == 0)
        {
            return false;
        }

        if (MatchesInvariantType(fn.ReturnType, invariantTypes))
        {
            return true;
        }

        for (int i = 0; i < fn.Parameters.Length; i++)
        {
            if (MatchesInvariantType(fn.Parameters[i].TypeName, invariantTypes))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesInvariantType(string rawType, HashSet<string> invariantTypes)
    {
        string cleaned = rawType.Trim();
        if (cleaned.StartsWith("mut ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Substring(4).Trim();
        }

        return invariantTypes.Contains(cleaned.TrimEnd('?'));
    }

    private static void ValidateBalancedBoolExamples(
        BehaviorFunctionCheckSummary fn,
        Dictionary<string, string> constants,
        ImmutableArray<string>.Builder errors)
    {
        bool seenTrue = false;
        bool seenFalse = false;
        foreach (string raw in fn.ConcreteReturnValues)
        {
            string val = raw.Trim().Trim('`').Trim();
            if (constants.TryGetValue(val, out string? resolved))
            {
                val = resolved.Trim().Trim('`').Trim();
            }

            if (string.Equals(val, "true", StringComparison.Ordinal))
            {
                seenTrue = true;
            }
            else if (string.Equals(val, "false", StringComparison.Ordinal))
            {
                seenFalse = true;
            }
        }

        if (!seenTrue || !seenFalse)
        {
            errors.Add($"Line {fn.LineNumber}: Concrete-only bool export '{fn.Name}' must cover both 'true' and 'false' return outcomes (Core v0.5 §6.5).");
        }
    }

    private static bool IsBoolReturnType(string returnType)
    {
        string trimmed = returnType.Trim();
        return string.Equals(trimmed, "bool", StringComparison.Ordinal)
            || string.Equals(trimmed, "Boolean", StringComparison.Ordinal)
            || string.Equals(trimmed, "System.Boolean", StringComparison.Ordinal);
    }
}

internal sealed class BehaviorFunctionCheckSummary
{
    public BehaviorFunctionCheckSummary(
        string name,
        string returnType,
        ImmutableArray<SpecParameterModel> parameters,
        int lineNumber,
        bool hasPostcondition,
        bool hasTableRows,
        bool hasCases,
        bool hasScenarios,
        bool hasFuzz,
        bool hasSimulate,
        bool hasOwnStateMachine,
        bool isUnchecked,
        List<string> concreteReturnValues)
    {
        Name = name;
        ReturnType = returnType;
        Parameters = parameters;
        LineNumber = lineNumber;
        HasPostcondition = hasPostcondition;
        HasTableRows = hasTableRows;
        HasCases = hasCases;
        HasScenarios = hasScenarios;
        HasFuzz = hasFuzz;
        HasSimulate = hasSimulate;
        HasOwnStateMachine = hasOwnStateMachine;
        IsUnchecked = isUnchecked;
        ConcreteReturnValues = concreteReturnValues;
    }

    public string Name { get; }
    public string ReturnType { get; }
    public ImmutableArray<SpecParameterModel> Parameters { get; }
    public int LineNumber { get; }
    public bool HasPostcondition { get; }
    public bool HasTableRows { get; }
    public bool HasCases { get; }
    public bool HasScenarios { get; }
    public bool HasFuzz { get; }
    public bool HasSimulate { get; }
    public bool HasOwnStateMachine { get; }
    public bool IsUnchecked { get; }
    public List<string> ConcreteReturnValues { get; }
}
