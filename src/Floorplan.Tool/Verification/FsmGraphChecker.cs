using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Performs pure structural graph verification on Mermaid <c>stateDiagram-v2</c> finite state machines
/// (determinism, reachability from initial states, dead-end detection, and terminal-state reachability).
/// </summary>
internal static class FsmGraphChecker
{
    public static bool CheckStructure(string specFileName, SpecStateMachine fsm, List<VerifyIssue> issues)
    {
        int before = issues.Count;

        CheckDeterminism(specFileName, fsm, issues);
        CheckReachability(specFileName, fsm, issues);
        CheckTerminalReachability(specFileName, fsm, issues);

        return issues.Count == before;
    }

    private static void CheckDeterminism(string specFileName, SpecStateMachine fsm, List<VerifyIssue> issues)
    {
        var seen = new Dictionary<(string From, string Label), string>();
        foreach (SpecStateTransition transition in fsm.Transitions)
        {
            if (transition.Label is null)
            {
                continue;
            }

            (string From, string Label) key = (transition.From, transition.Label);
            if (seen.TryGetValue(key, out string? existingTo)
                && !string.Equals(existingTo, transition.To, StringComparison.Ordinal))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    $"{transition.From} --({transition.Label})-->",
                    $"Nondeterministic transition from '{transition.From}' on '{transition.Label}': targets both '{existingTo}' and '{transition.To}'."));
            }
            else
            {
                seen[key] = transition.To;
            }
        }
    }

    private static void CheckReachability(string specFileName, SpecStateMachine fsm, List<VerifyIssue> issues)
    {
        if (fsm.InitialStates.Count == 0)
        {
            return;
        }

        Dictionary<string, List<string>> forward = BuildAdjacency(fsm.Transitions, reverse: false);
        HashSet<string> visited = TraverseBfs(fsm.InitialStates, forward);
        string initialList = string.Join(", ", fsm.InitialStates);

        foreach (string state in fsm.States)
        {
            if (!visited.Contains(state))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    state,
                    $"Unreachable state '{state}' cannot be reached from initial state(s) [{initialList}]."));
            }
        }
    }

    private static void CheckTerminalReachability(string specFileName, SpecStateMachine fsm, List<VerifyIssue> issues)
    {
        if (fsm.TerminalStates.Count == 0)
        {
            return;
        }

        Dictionary<string, List<string>> forward = BuildAdjacency(fsm.Transitions, reverse: false);
        Dictionary<string, List<string>> reverse = BuildAdjacency(fsm.Transitions, reverse: true);
        var terminalSet = new HashSet<string>(fsm.TerminalStates, StringComparer.Ordinal);
        HashSet<string> canReachTerminal = TraverseBfs(fsm.TerminalStates, reverse);

        foreach (string state in fsm.States)
        {
            if (terminalSet.Contains(state))
            {
                continue;
            }

            bool hasOutgoing = forward.TryGetValue(state, out List<string>? targets) && targets.Count > 0;
            if (!hasOutgoing)
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    state,
                    $"Dead-end state '{state}' has no outgoing transitions and is not marked terminal ('{state} --> [*]')."));
            }
            else if (!canReachTerminal.Contains(state))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    state,
                    $"Trap state '{state}' cannot reach any terminal state ([*])."));
            }
        }
    }

    private static Dictionary<string, List<string>> BuildAdjacency(
        IReadOnlyList<SpecStateTransition> transitions,
        bool reverse)
    {
        var graph = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (SpecStateTransition t in transitions)
        {
            string src = reverse ? t.To : t.From;
            string dst = reverse ? t.From : t.To;
            if (!graph.TryGetValue(src, out List<string>? list))
            {
                list = [];
                graph[src] = list;
            }

            list.Add(dst);
        }

        return graph;
    }

    private static HashSet<string> TraverseBfs(
        IReadOnlyList<string> seeds,
        Dictionary<string, List<string>> adjacency)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();

        foreach (string seed in seeds)
        {
            if (visited.Add(seed))
            {
                queue.Enqueue(seed);
            }
        }

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            if (!adjacency.TryGetValue(current, out List<string>? neighbors))
            {
                continue;
            }

            foreach (string next in neighbors)
            {
                if (visited.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return visited;
    }
}
