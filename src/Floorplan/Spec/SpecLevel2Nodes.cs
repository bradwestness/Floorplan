namespace Floorplan.Spec;

/// <summary>
/// Document role declared by a VerifiedMark <c>*.cs.v.md</c> specification.
/// </summary>
public enum SpecDocumentKind
{
    /// <summary>Concrete module declaring <c>## Behavior</c> (default).</summary>
    Behavior,

    /// <summary>Abstract contract-only interface declaring <c>## Interface</c>.</summary>
    Interface,

    /// <summary>Native test specification declaring <c>## Tests</c>.</summary>
    Tests,
}

/// <summary>
/// A module-wide named constant declared under <c>## Constants</c>.
/// </summary>
/// <param name="Name">Constant identifier (e.g. <c>MAX_COUNT</c>).</param>
/// <param name="RawValue">Raw literal text on the right-hand side of <c>=</c>.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecConstant(string Name, string RawValue, int LineNumber);

/// <summary>
/// A structural invariant bound to a named struct/record type under <c>## Invariants</c>.
/// </summary>
/// <param name="TypeName">Target struct or record type identifier (e.g. <c>Counter</c>).</param>
/// <param name="Expression">Contract predicate evaluated over the target type's fields.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecInvariant(string TypeName, string Expression, int LineNumber);

/// <summary>
/// A bounded deterministic generator parameter declared in a <c>#### Fuzz (...)</c> header.
/// </summary>
/// <param name="Name">Bound variable identifier.</param>
/// <param name="Kind">Generator kind (e.g. <c>int</c>, <c>long</c>, <c>bytes</c>, <c>ascii</c>, <c>string</c>).</param>
/// <param name="Min">Inclusive lower bound (value or length).</param>
/// <param name="Max">Inclusive upper bound (value or length).</param>
public sealed record SpecFuzzGenerator(string Name, string Kind, long Min, long Max);

/// <summary>
/// A deterministic property-based fuzz block declared via <c>#### Fuzz (N runs, ...)</c>.
/// </summary>
/// <param name="Runs">Number of deterministic seeded runs (<c>1..=10000</c>).</param>
/// <param name="Generators">Ordered input generators declared in the header.</param>
/// <param name="Expressions">Boolean property expressions asserted on every run.</param>
/// <param name="LineNumber">1-based line number of the <c>#### Fuzz</c> heading.</param>
public sealed record SpecFuzzProperty(
    int Runs,
    IReadOnlyList<SpecFuzzGenerator> Generators,
    IReadOnlyList<string> Expressions,
    int LineNumber);

/// <summary>
/// A multi-line concrete example case declared via <c>#### Case: &lt;label&gt;</c>.
/// </summary>
/// <param name="Label">Human-readable case label.</param>
/// <param name="Bindings">Parameter and <c>returns</c> bindings.</param>
/// <param name="LineNumber">1-based line number of the <c>#### Case:</c> heading.</param>
/// <param name="RawFenceKeys">Optional list of binding keys whose values were captured verbatim from fenced code blocks.</param>
public sealed record SpecCaseFixture(
    string Label,
    IReadOnlyDictionary<string, string> Bindings,
    int LineNumber,
    IReadOnlyList<string>? RawFenceKeys = null)
{
    /// <summary>Gets the binding keys captured verbatim from fenced code blocks.</summary>
    public IReadOnlyList<string> FenceKeys { get; } = RawFenceKeys ?? [];
}

/// <summary>
/// A single step inside a stateful <c>#### Scenario: &lt;label&gt;</c> block.
/// </summary>
/// <param name="Kind">Clause kind: <c>Given</c>, <c>When</c>, or <c>Then</c>.</param>
/// <param name="Expression">Raw clause expression inside backticks.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecScenarioStep(string Kind, string Expression, int LineNumber);

/// <summary>
/// A stateful host scenario declared via <c>#### Scenario: &lt;label&gt;</c>.
/// </summary>
/// <param name="Label">Human-readable scenario description.</param>
/// <param name="Steps">Ordered setup, invocation, and assertion steps.</param>
/// <param name="LineNumber">1-based line number of the <c>#### Scenario:</c> heading.</param>
public sealed record SpecScenario(
    string Label,
    IReadOnlyList<SpecScenarioStep> Steps,
    int LineNumber);

/// <summary>
/// A multi-seed deterministic chaos simulation block declared via <c>#### Simulate (N seeds, seed_start: M)</c>.
/// </summary>
/// <param name="Seeds">Number of sequential seeds to execute (<c>1..=10000</c>).</param>
/// <param name="SeedStart">Initial seed value (defaults to <c>1</c>).</param>
/// <param name="Expressions">Boolean property expressions asserted on every seed.</param>
/// <param name="LineNumber">1-based line number of the <c>#### Simulate</c> heading.</param>
/// <param name="GivenClauses">Optional <c>- Given</c> virtual host pre-state clauses applied before each seed.</param>
/// <param name="FaultClauses">Optional <c>- Fault</c> simulator fault-injection directives (<c>verifiedmark-dotnet/0.2</c>).</param>
public sealed record SpecSimulation(
    int Seeds,
    ulong SeedStart,
    IReadOnlyList<string> Expressions,
    int LineNumber,
    IReadOnlyList<string>? GivenClauses = null,
    IReadOnlyList<string>? FaultClauses = null)
{
    /// <summary>Gets the optional <c>- Given</c> pre-state clauses (never <see langword="null"/>).</summary>
    public IReadOnlyList<string> Given { get; } = GivenClauses ?? [];

    /// <summary>Gets the optional <c>- Fault</c> fault-injection clauses (never <see langword="null"/>).</summary>
    public IReadOnlyList<string> Faults { get; } = FaultClauses ?? [];
}

/// <summary>
/// A Mermaid <c>sequenceDiagram</c> block declared under <c>## Sequence: &lt;label&gt;</c> or <c>#### Sequence</c>.
/// </summary>
/// <param name="Label">Optional sequence label from the heading.</param>
/// <param name="Lines">Trimmed diagram lines inside the Mermaid fence.</param>
/// <param name="LineNumber">1-based line number of the section or fence.</param>
/// <param name="Seed">Optional deterministic seed declared via <c>- Seed: &lt;N&gt;</c>.</param>
public sealed record SpecSequence(
    string Label,
    IReadOnlyList<string> Lines,
    int LineNumber,
    ulong? Seed = null);

/// <summary>
/// A single directed dependency edge declared inside a <c>## Topology</c> Mermaid <c>flowchart</c>.
/// </summary>
/// <param name="From">Source module or component node identifier.</param>
/// <param name="To">Target dependency node identifier.</param>
/// <param name="Capabilities">Capabilities granted across this edge (empty for pure edges).</param>
/// <param name="LineNumber">1-based line number of the edge declaration.</param>
public sealed record SpecTopologyEdge(
    string From,
    string To,
    IReadOnlyList<string> Capabilities,
    int LineNumber);

/// <summary>
/// A Mermaid <c>flowchart</c> dependency topology declared under <c>## Topology</c>.
/// </summary>
/// <param name="Direction">Flowchart direction token (<c>LR</c>, <c>RL</c>, <c>TB</c>, <c>TD</c>, or <c>BT</c>).</param>
/// <param name="Edges">Directed capability-labeled dependency edges.</param>
/// <param name="LineNumber">1-based line number of the flowchart header.</param>
public sealed record SpecTopology(
    string Direction,
    IReadOnlyList<SpecTopologyEdge> Edges,
    int LineNumber);

/// <summary>
/// Negative verification expectation declared under <c>## Expect Failure</c>.
/// </summary>
/// <param name="Stage">Expected failing pipeline stage (e.g. <c>proof</c>, <c>parse</c>).</param>
/// <param name="Contains">Optional substring expected in the failure diagnostic.</param>
/// <param name="LineNumber">1-based line number of the <c>## Expect Failure</c> heading.</param>
public sealed record SpecExpectFailure(string Stage, string? Contains, int LineNumber);

/// <summary>
/// Many-to-many interface conformance declaration under <c>## Implements</c>.
/// </summary>
/// <param name="Target">Optional concrete type target (null when applying to the whole module).</param>
/// <param name="InterfaceName">Target interface specification name or path.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecImplements(string? Target, string InterfaceName, int LineNumber);

/// <summary>
/// Single-winner compile-time interface binding declared under <c>## Bindings</c>.
/// </summary>
/// <param name="InterfaceName">Left-hand <c>## Interface</c> target.</param>
/// <param name="Implementation">Right-hand concrete <c>## Behavior</c> module or qualified type.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecBinding(string InterfaceName, string Implementation, int LineNumber);

/// <summary>
/// Cross-module or cross-profile import declared under <c>## Imports</c>.
/// </summary>
/// <param name="Alias">Optional local identifier alias.</param>
/// <param name="Path">Workspace-confined safe relative path to the imported specification.</param>
/// <param name="AllowedCapabilities">Optional capability attenuation list from <c>(allow: ...)</c>.</param>
/// <param name="LineNumber">1-based line number in the specification.</param>
public sealed record SpecImport(
    string? Alias,
    string Path,
    IReadOnlyList<string> AllowedCapabilities,
    int LineNumber);
