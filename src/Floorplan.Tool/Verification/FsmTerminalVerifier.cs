using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Exhaustively verifies <c>- Terminal check: `MethodName`</c> predicates declared under
/// <c>#### State Machine</c> or <c>## States</c> via Z3.
/// </summary>
internal static class FsmTerminalVerifier
{
    public static void VerifyTerminalCheck(
        Compilation compilation,
        string specFileName,
        SpecStateMachine fsm,
        CoreBinding core,
        INamedTypeSymbol stateEnum,
        FsmEnumMap stateMap,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proofsProved,
        ref int proofsCached)
    {
        if (fsm.TerminalCheckMethod is null)
        {
            return;
        }

        string methodName = fsm.TerminalCheckMethod;
        if (!TryFindTerminalMethod(core, methodName, stateEnum, specFileName, issues, out MethodDeclarationSyntax? syntax, out IMethodSymbol? method)
            || syntax is null
            || method is null)
        {
            return;
        }

        IOperation? bodyOp = core.Model.GetOperation(syntax);
        if (bodyOp is null)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, methodName, $"Unable to inspect Roslyn IOperation tree for '{methodName}'."));
            return;
        }

        var loweringContext = new LoweringContext(compilation, overflowMode);
        LoweredValue loweredBody;
        try
        {
            loweredBody = CSharpBodyLowerer.LowerMethodBody(method, bodyOp, loweringContext);
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, methodName, ex.Message));
            return;
        }

        string paramName = method.Parameters[0].Name;
        string domainFormula = BuildDisjunction(paramName, [.. stateMap.ValueToName.Keys]);
        List<long> terminalValues = [];
        foreach (string stateName in fsm.TerminalStates)
        {
            terminalValues.Add(stateMap.NameToValue[stateName]);
        }

        string expectedTerminal = terminalValues.Count == 0 ? "false" : BuildDisjunction(paramName, terminalValues);
        var syntheticSpec = new SpecFunction(method.Name, [new SpecParameter(paramName, stateEnum.Name)], "bool", [], null);
        List<string> preconditions = [domainFormula];

        foreach (SafetyObligation safety in loweringContext.SafetyObligations)
        {
            string safetyQuery = SmtQueryBuilder.BuildQuery(syntheticSpec, method, loweredBody, overflowMode, preconditions, safety.AssertionSmt);
            RecordVerdict(solver.Check(safetyQuery), specFileName, methodName, paramName, stateMap, safety.Description, issues, ref proofsProved, ref proofsCached);
        }

        string query = SmtQueryBuilder.BuildQuery(syntheticSpec, method, loweredBody, overflowMode, preconditions, $"(= result {expectedTerminal})");
        RecordVerdict(
            solver.Check(query),
            specFileName,
            methodName,
            paramName,
            stateMap,
            $"Terminal check '{methodName}' disagrees with diagram terminal states [{string.Join(", ", fsm.TerminalStates)}].",
            issues,
            ref proofsProved,
            ref proofsCached);
    }

    private static bool TryFindTerminalMethod(
        CoreBinding core,
        string methodName,
        INamedTypeSymbol stateEnum,
        string specFileName,
        List<VerifyIssue> issues,
        out MethodDeclarationSyntax? foundSyntax,
        out IMethodSymbol? foundMethod)
    {
        foundSyntax = null;
        foundMethod = null;
        bool sawAnyNameMatch = false;

        foreach (MemberDeclarationSyntax member in core.Syntax.Members)
        {
            if (member is not MethodDeclarationSyntax m || !string.Equals(m.Identifier.Text, methodName, StringComparison.Ordinal))
            {
                continue;
            }

            sawAnyNameMatch = true;
            if (core.Model.GetDeclaredSymbol(m) is IMethodSymbol candidate
                && candidate.IsStatic
                && candidate.Parameters.Length == 1
                && SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, stateEnum)
                && candidate.ReturnType.SpecialType == SpecialType.System_Boolean)
            {
                foundSyntax = m;
                foundMethod = candidate;
                return true;
            }
        }

        string message = sawAnyNameMatch
            ? $"FSM terminal check method '{methodName}' must have signature '({stateEnum.Name}) -> bool'."
            : $"FSM terminal check method '{methodName}' declared via '- Terminal check:' was not found on '{core.Type.Name}'.";
        issues.Add(new VerifyIssue("fsm", specFileName, methodName, message));
        return false;
    }

    private static void RecordVerdict(
        Z3Verdict verdict,
        string specFileName,
        string methodName,
        string paramName,
        FsmEnumMap stateMap,
        string failureMessage,
        List<VerifyIssue> issues,
        ref int proofsProved,
        ref int proofsCached)
    {
        if (verdict.Status == Z3Status.Proved)
        {
            proofsProved++;
            if (verdict.FromCache)
            {
                proofsCached++;
            }

            return;
        }

        if (verdict.Status == Z3Status.Counterexample)
        {
            Dictionary<string, string>? decoded = verdict.Counterexample is null
                ? null
                : FsmEnumValidator.DecodeCounterexample(verdict.Counterexample, new Dictionary<string, FsmEnumMap>(StringComparer.Ordinal) { [paramName] = stateMap });
            issues.Add(new VerifyIssue("fsm", specFileName, methodName, failureMessage, decoded));
            return;
        }

        issues.Add(new VerifyIssue("fsm", specFileName, methodName, $"Z3 returned unknown for terminal check '{methodName}': {verdict.RawOutput}"));
    }

    private static string BuildDisjunction(string paramName, List<long> sorted)
    {
        sorted.Sort();
        List<string> parts = [];
        foreach (long v in sorted)
        {
            parts.Add($"(= {paramName} {SmtEncoder.FormatInt(v)})");
        }

        return parts.Count == 1 ? parts[0] : $"(or {string.Join(' ', parts)})";
    }
}
