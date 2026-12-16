namespace Floorplan.Spec;

/// <summary>
/// A directed state-to-state transition parsed from a Mermaid <c>stateDiagram-v2</c> block
/// inside a <c>*.cs.v.md</c> specification.
/// </summary>
/// <param name="From">Source state identifier.</param>
/// <param name="To">Target state identifier.</param>
/// <param name="Label">Optional transition event or trigger label after <c>:</c>.</param>
/// <param name="LineNumber">1-based line number in the source <c>*.cs.v.md</c> document.</param>
public sealed record SpecStateTransition(
    string From,
    string To,
    string? Label,
    int LineNumber);

/// <summary>
/// A finite state machine declared via a Mermaid <c>stateDiagram-v2</c> code fence
/// inside a <c>*.cs.v.md</c> specification.
/// </summary>
/// <param name="States">Distinct declared state names in declaration order (excluding <c>[*]</c>).</param>
/// <param name="InitialStates">Initial states targeted by <c>[*] --> State</c> in declaration order.</param>
/// <param name="TerminalStates">Terminal states transitioning via <c>State --> [*]</c> in declaration order.</param>
/// <param name="Transitions">All state-to-state transitions in declaration order.</param>
/// <param name="TargetMethod">Optional explicit C# method name declared via <c>- Verify: `MethodName`</c> or inherited from <c>#### State Machine</c>.</param>
/// <param name="LineNumber">1-based line number where the <c>stateDiagram-v2</c> block begins.</param>
/// <param name="TerminalCheckMethod">Optional terminal-state predicate method declared via <c>- Terminal check: `MethodName`</c>.</param>
public sealed record SpecStateMachine(
    IReadOnlyList<string> States,
    IReadOnlyList<string> InitialStates,
    IReadOnlyList<string> TerminalStates,
    IReadOnlyList<SpecStateTransition> Transitions,
    string? TargetMethod = null,
    int LineNumber = 1,
    string? TerminalCheckMethod = null);
