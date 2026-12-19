using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Exhaustively verifies Mermaid <c>stateDiagram-v2</c> finite state machines against
/// pure <c>[FloorplanSpec]</c> C# enum transition implementations using Z3.
/// </summary>
internal static class FsmVerifier
{
    public static int VerifyStateMachines(
        Compilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proofsProved,
        ref int proofsCached)
    {
        int verifiedCount = 0;

        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            int beforeIssues = issues.Count;
            bool structureOk = FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
            List<FsmMethodBinding> bindings = FsmBindingResolver.ResolveBindings(specFileName, fsm, core, issues);

            if (structureOk && bindings.Count > 0)
            {
                foreach (FsmMethodBinding binding in bindings)
                {
                    VerifyBinding(
                        compilation,
                        specFileName,
                        fsm,
                        core,
                        binding,
                        overflowMode,
                        solver,
                        issues,
                        ref proofsProved,
                        ref proofsCached);
                }
            }

            if (issues.Count == beforeIssues)
            {
                verifiedCount++;
            }
        }

        return verifiedCount;
    }

    private static void VerifyBinding(
        Compilation compilation,
        string specFileName,
        SpecStateMachine fsm,
        CoreBinding core,
        FsmMethodBinding binding,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proofsProved,
        ref int proofsCached)
    {
        FsmEnumMap? stateMap = FsmEnumValidator.TryBuildEnumMap(specFileName, binding.Method.Name, binding.StateEnum, issues);
        if (stateMap is null || !FsmEnumValidator.ValidateStateEnumCompleteness(specFileName, binding.Method.Name, fsm, stateMap, issues))
        {
            return;
        }

        FsmEnumMap? eventMap = null;
        if (binding.EventEnum is not null)
        {
            eventMap = FsmEnumValidator.TryBuildEnumMap(specFileName, binding.Method.Name, binding.EventEnum, issues);
            if (eventMap is null || !FsmEnumValidator.ValidateEventLabels(specFileName, binding.Method.Name, fsm, eventMap, issues))
            {
                return;
            }
        }

        IOperation? bodyOp = compilation.GetSemanticModel(binding.Syntax.SyntaxTree).GetOperation(binding.Syntax);
        if (bodyOp is null)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, binding.Method.Name, $"Unable to inspect Roslyn IOperation tree for '{binding.Method.Name}'."));
            return;
        }

        var context = new LoweringContext(compilation, overflowMode);
        context.ActiveCallStack.Add(binding.Method.OriginalDefinition);
        LoweredValue loweredBody;
        try
        {
            loweredBody = CSharpBodyLowerer.LowerMethodBody(binding.Method, bodyOp, context);
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, binding.Method.Name, ex.Message));
            return;
        }

        SpecFunction syntheticSpec = BuildSyntheticSpecFunction(binding.Method);
        string p0 = binding.Method.Parameters[0].Name;
        string p1 = binding.Method.Parameters[1].Name;
        FsmEnumMap p1Map = eventMap ?? stateMap;

        List<string> domainPreconditions =
        [
            BuildEnumDomainFormula(p0, stateMap),
            BuildEnumDomainFormula(p1, p1Map),
        ];

        Dictionary<string, FsmEnumMap> decodeMaps = BuildCounterexampleDecoders(binding, p0, p1, stateMap, p1Map);

        try
        {
            foreach (SafetyObligation safety in context.SafetyObligations)
            {
                string query = SmtQueryBuilder.BuildQuery(syntheticSpec, binding.Method, loweredBody, overflowMode, domainPreconditions, safety.AssertionSmt);
                EvaluateFsmVerdict(solver.Check(query), specFileName, binding.Method.Name, safety.Description, decodeMaps, issues, ref proofsProved, ref proofsCached);
            }

            foreach ((string description, string assertion) in BuildFsmObligations(binding, fsm, p0, p1, stateMap, eventMap))
            {
                string query = SmtQueryBuilder.BuildQuery(syntheticSpec, binding.Method, loweredBody, overflowMode, domainPreconditions, assertion);
                EvaluateFsmVerdict(solver.Check(query), specFileName, binding.Method.Name, description, decodeMaps, issues, ref proofsProved, ref proofsCached);
            }
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, binding.Method.Name, ex.Message));
        }
    }

    private static List<(string Description, string Assertion)> BuildFsmObligations(
        FsmMethodBinding binding,
        SpecStateMachine fsm,
        string p0,
        string p1,
        FsmEnumMap stateMap,
        FsmEnumMap? eventMap)
    {
        if (binding.Kind == FsmMethodKind.EdgePredicate)
        {
            string allowed = BuildAllowedEdgeFormula(fsm, p0, p1, stateMap);
            return
            [
                ("FSM completeness (every stateDiagram-v2 transition must be accepted)", $"(=> {allowed} result)"),
                ("FSM soundness (no unlisted transition may be accepted)", $"(=> result {allowed})"),
            ];
        }

        if (eventMap is null)
        {
            return [];
        }

        string allowedEvents = BuildAllowedEventFormula(fsm, p0, p1, stateMap, eventMap);
        if (binding.Kind == FsmMethodKind.EventPredicate)
        {
            return
            [
                ("FSM completeness (every stateDiagram-v2 (state, event) transition must be accepted)", $"(=> {allowedEvents} result)"),
                ("FSM soundness (no unlisted (state, event) transition may be accepted)", $"(=> result {allowedEvents})"),
            ];
        }

        string expectedNext = BuildExpectedNextStateFormula(fsm, p0, p1, stateMap, eventMap);
        if (binding.Kind == FsmMethodKind.TotalTransition)
        {
            return
            [
                ("FSM transition target (every valid (state, event) must reach its stateDiagram-v2 target)", $"(=> {allowedEvents} (= result {expectedNext}))"),
                ("FSM invalid-transition confinement (unlisted (state, event) must stay in current state)", $"(=> (not {allowedEvents}) (= result {p0}))"),
            ];
        }

        string okField = $"result.{binding.BoolFieldName}";
        string nextField = $"result.{binding.StateFieldName}";
        return
        [
            ("FSM transition outcome (every valid (state, event) must be accepted with target state)", $"(=> {allowedEvents} (and {okField} (= {nextField} {expectedNext})))"),
            ("FSM invalid-transition outcome (unlisted (state, event) must be rejected with unchanged state)", $"(=> (not {allowedEvents}) (and (not {okField}) (= {nextField} {p0})))"),
        ];
    }

    private static string BuildAllowedEdgeFormula(SpecStateMachine fsm, string p0, string p1, FsmEnumMap stateMap)
    {
        var pairs = new HashSet<(long From, long To)>();
        var clauses = new List<string>();
        foreach (SpecStateTransition t in fsm.Transitions)
        {
            long fromVal = stateMap.NameToValue[t.From];
            long toVal = stateMap.NameToValue[t.To];
            if (pairs.Add((fromVal, toVal)))
            {
                clauses.Add($"(and (= {p0} {SmtEncoder.FormatInt(fromVal)}) (= {p1} {SmtEncoder.FormatInt(toVal)}))");
            }
        }

        return CombineOr(clauses);
    }

    private static string BuildAllowedEventFormula(
        SpecStateMachine fsm,
        string p0,
        string p1,
        FsmEnumMap stateMap,
        FsmEnumMap eventMap)
    {
        var pairs = new HashSet<(long From, long Ev)>();
        var clauses = new List<string>();
        foreach (SpecStateTransition t in fsm.Transitions)
        {
            if (t.Label is null)
            {
                continue;
            }

            long fromVal = stateMap.NameToValue[t.From];
            FsmEnumValidator.TryResolveEventValue(eventMap, t.Label, out long evVal);
            if (pairs.Add((fromVal, evVal)))
            {
                clauses.Add($"(and (= {p0} {SmtEncoder.FormatInt(fromVal)}) (= {p1} {SmtEncoder.FormatInt(evVal)}))");
            }
        }

        return CombineOr(clauses);
    }

    private static string BuildExpectedNextStateFormula(
        SpecStateMachine fsm,
        string p0,
        string p1,
        FsmEnumMap stateMap,
        FsmEnumMap eventMap)
    {
        string expr = p0;
        for (int i = fsm.Transitions.Count - 1; i >= 0; i--)
        {
            SpecStateTransition t = fsm.Transitions[i];
            if (t.Label is null)
            {
                continue;
            }

            long fromVal = stateMap.NameToValue[t.From];
            FsmEnumValidator.TryResolveEventValue(eventMap, t.Label, out long evVal);
            long toVal = stateMap.NameToValue[t.To];
            string cond = $"(and (= {p0} {SmtEncoder.FormatInt(fromVal)}) (= {p1} {SmtEncoder.FormatInt(evVal)}))";
            expr = $"(ite {cond} {SmtEncoder.FormatInt(toVal)} {expr})";
        }

        return expr;
    }

    private static string BuildEnumDomainFormula(string symbolName, FsmEnumMap enumMap)
    {
        List<string> clauses = [];
        foreach (long v in enumMap.ValuesInOrder)
        {
            clauses.Add($"(= {symbolName} {SmtEncoder.FormatInt(v)})");
        }

        return CombineOr(clauses);
    }

    private static string CombineOr(List<string> clauses)
    {
        return clauses.Count switch
        {
            0 => "false",
            1 => clauses[0],
            _ => $"(or {string.Join(' ', clauses)})",
        };
    }

    private static void EvaluateFsmVerdict(
        Z3Verdict verdict,
        string specFileName,
        string methodName,
        string description,
        Dictionary<string, FsmEnumMap> decodeMaps,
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
            Dictionary<string, string> decoded = FsmEnumValidator.DecodeCounterexample(verdict.Counterexample, decodeMaps);
            issues.Add(new VerifyIssue("fsm", specFileName, methodName, $"Z3 found a counterexample violating {description}", decoded));
            return;
        }

        issues.Add(new VerifyIssue("fsm", specFileName, methodName, $"Z3 returned unknown for {description}: {verdict.RawOutput}", IsInconclusive: true));
    }

    private static Dictionary<string, FsmEnumMap> BuildCounterexampleDecoders(
        FsmMethodBinding binding,
        string p0,
        string p1,
        FsmEnumMap stateMap,
        FsmEnumMap p1Map)
    {
        var maps = new Dictionary<string, FsmEnumMap>(StringComparer.Ordinal)
        {
            [p0] = stateMap,
            [p1] = p1Map,
        };

        if (binding.Kind == FsmMethodKind.TotalTransition)
        {
            maps["result"] = stateMap;
        }
        else if (binding.Kind == FsmMethodKind.OutcomeTransition && binding.StateFieldName is not null)
        {
            maps[$"result.{binding.StateFieldName}"] = stateMap;
        }

        return maps;
    }

    private static SpecFunction BuildSyntheticSpecFunction(IMethodSymbol method)
    {
        List<SpecParameter> parameters = [];
        foreach (IParameterSymbol p in method.Parameters)
        {
            parameters.Add(new SpecParameter(p.Name, p.Type.Name));
        }

        return new SpecFunction(method.Name, parameters, method.ReturnType.Name, [], null);
    }
}
