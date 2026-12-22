namespace Floorplan.Spec;

/// <summary>
/// Top-level Markdown section classification inside a <c>*.cs.v.md</c> specification.
/// </summary>
public enum SpecSectionKind
{
    /// <summary>Document title and narrative header.</summary>
    Header,

    /// <summary><c>## Permissions</c> capability section.</summary>
    Permissions,

    /// <summary><c>## Constants</c> named constants section.</summary>
    Constants,

    /// <summary><c>## Invariants</c> type-bound structural invariants section.</summary>
    Invariants,

    /// <summary><c>## Limits</c> verification and budget section.</summary>
    Limits,

    /// <summary><c>## State Machine</c> Mermaid <c>stateDiagram-v2</c> section.</summary>
    States,

    /// <summary><c>## Implements</c> many-to-many interface conformance section.</summary>
    Implements,

    /// <summary><c>## Imports</c> cross-module / cross-profile federation section.</summary>
    Imports,

    /// <summary><c>## Bindings</c> single-winner compile-time DI binding section.</summary>
    Bindings,

    /// <summary><c>## Topology</c> closed-world dependency topology section.</summary>
    Topology,

    /// <summary><c>## Behavior</c> public API and contract section.</summary>
    Behavior,

    /// <summary><c>## Interface</c> contract-only interface section.</summary>
    Interface,

    /// <summary><c>## Tests</c> native test specification section.</summary>
    Tests,

    /// <summary><c>## Expect Failure</c> negative verification expectation section.</summary>
    ExpectFailure,

    /// <summary><c>## Sequence</c> Mermaid <c>sequenceDiagram</c> section.</summary>
    Sequence,

    /// <summary>Unrecognized or narrative section.</summary>
    Other,
}

/// <summary>
/// Arithmetic overflow verification mode for Z3 proofs.
/// </summary>
public enum OverflowMode
{
    /// <summary>Mathematical unbounded integers (default).</summary>
    Unbounded,

    /// <summary>Checked C# signed integer bounds (<c>int</c>/<c>long</c>) and non-zero divisor proofs.</summary>
    Checked,

    /// <summary>Exact fixed-width signed two's-complement bit-vectors matching each operand's declared bit width (<c>int</c> as 32-bit, <c>long</c> as 64-bit).</summary>
    BitVec,
}

/// <summary>
/// Directive mode declared under <c>## Permissions</c>.
/// </summary>
public enum SpecPermissionMode
{
    /// <summary>No <c>## Permissions</c> directive was declared.</summary>
    Unspecified,

    /// <summary>Closed allowlist declared via <c>- Only:</c>.</summary>
    Only,

    /// <summary>Additive allowlist declared via <c>- Allow:</c>.</summary>
    Allow,

    /// <summary>Denylist declared via <c>- Deny:</c>.</summary>
    Deny,
}

/// <summary>
/// Parsed representation of an Executable Markdown (<c>*.cs.v.md</c>) Floorplan specification.
/// </summary>
/// <param name="Name">Logical module or feature name declared in the top-level heading.</param>
/// <param name="Summary">Optional narrative description beneath the top-level heading.</param>
/// <param name="Permissions">Declared capability allowlist from <c>## Permissions</c>.</param>
/// <param name="Functions">Publicly specified operations under <c>## Behavior</c>, <c>## Interface</c>, or <c>## Tests</c>.</param>
/// <param name="Overflow">Declared arithmetic overflow verification mode from <c>## Limits</c>.</param>
/// <param name="StateMachines">Optional Mermaid <c>stateDiagram-v2</c> finite state machines declared in the spec.</param>
/// <param name="Constants">Optional module-wide constants declared under <c>## Constants</c>.</param>
/// <param name="Invariants">Optional type-bound invariants declared under <c>## Invariants</c>.</param>
/// <param name="Sequences">Optional Mermaid <c>sequenceDiagram</c> interactions declared under <c>## Sequence</c>.</param>
/// <param name="ExpectFailure">Optional negative verification expectation declared under <c>## Expect Failure</c>.</param>
/// <param name="DocumentKind">Role of this specification (<c>Behavior</c>, <c>Interface</c>, or <c>Tests</c>).</param>
/// <param name="PermissionMode">Directive mode declared under <c>## Permissions</c>.</param>
/// <param name="DeniedPermissions">Optional explicitly denied capabilities from <c>- Deny:</c>.</param>
/// <param name="HasExplicitOverflow">Whether an explicit <c>Overflow</c> directive was declared in <c>## Limits</c>.</param>
/// <param name="AuthRequirement">Optional ASP.NET Core endpoint authentication rule from <c>- Auth:</c>.</param>
/// <param name="TenantRequirement">Optional tenant isolation rule from <c>- Tenant:</c>.</param>
/// <param name="Implements">Optional many-to-many interface conformance entries from <c>## Implements</c>.</param>
/// <param name="Imports">Optional cross-module or cross-profile imports from <c>## Imports</c>.</param>
/// <param name="Bindings">Optional single-winner interface bindings from <c>## Bindings</c>.</param>
public sealed record FloorplanSpec(
    string Name,
    string Summary,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<SpecFunction> Functions,
    OverflowMode Overflow = OverflowMode.Unbounded,
    IReadOnlyList<SpecStateMachine>? StateMachines = null,
    IReadOnlyList<SpecConstant>? Constants = null,
    IReadOnlyList<SpecInvariant>? Invariants = null,
    IReadOnlyList<SpecSequence>? Sequences = null,
    SpecExpectFailure? ExpectFailure = null,
    SpecDocumentKind DocumentKind = SpecDocumentKind.Behavior,
    SpecPermissionMode PermissionMode = SpecPermissionMode.Unspecified,
    IReadOnlyList<string>? DeniedPermissions = null,
    bool HasExplicitOverflow = false,
    string? AuthRequirement = null,
    string? TenantRequirement = null,
    IReadOnlyList<SpecImplements>? Implements = null,
    IReadOnlyList<SpecImport>? Imports = null,
    IReadOnlyList<SpecBinding>? Bindings = null)
{
    /// <summary>
    /// Gets whether the specification explicitly declares a <c>## Behavior</c> boundary.
    /// </summary>
    public bool HasBehaviorSection { get; init; }

    /// <summary>
    /// Gets the finite state machines declared in the specification (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecStateMachine> StateMachines { get; init; } = StateMachines ?? [];

    /// <summary>
    /// Gets the module-wide constants declared under <c>## Constants</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecConstant> Constants { get; init; } = Constants ?? [];

    /// <summary>
    /// Gets the type-bound structural invariants declared under <c>## Invariants</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecInvariant> Invariants { get; init; } = Invariants ?? [];

    /// <summary>
    /// Gets the Mermaid interaction sequences declared under <c>## Sequence</c> or <c>#### Sequence</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecSequence> Sequences { get; init; } = Sequences ?? [];

    /// <summary>
    /// Gets the Mermaid dependency topologies declared under <c>## Topology</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecTopology> Topologies { get; init; } = [];

    /// <summary>
    /// Gets the explicitly denied capabilities declared via <c>- Deny:</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<string> DeniedPermissions { get; init; } = DeniedPermissions ?? [];

    /// <summary>
    /// Gets whether an explicit <c>Overflow</c> mode was declared (or a non-default mode is set).
    /// </summary>
    public bool HasExplicitOverflow { get; init; } = HasExplicitOverflow || Overflow != OverflowMode.Unbounded;

    /// <summary>
    /// Gets the many-to-many interface conformance declarations from <c>## Implements</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecImplements> Implements { get; init; } = Implements ?? [];

    /// <summary>
    /// Gets the cross-module or cross-profile imports from <c>## Imports</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecImport> Imports { get; init; } = Imports ?? [];

    /// <summary>
    /// Gets the compile-time interface bindings from <c>## Bindings</c> (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecBinding> Bindings { get; init; } = Bindings ?? [];

    /// <summary>
    /// Gets whether this specification declares no external capabilities (pure Z3-provable mode).
    /// </summary>
    public bool IsPure => PermissionMode != SpecPermissionMode.Deny
        && !Permissions.Any(static p =>
            !string.Equals(p, "pure", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// A single function or operation declared under <c>## Behavior</c>, <c>## Interface</c>, or <c>## Tests</c>.
/// </summary>
/// <param name="Name">Operation identifier.</param>
/// <param name="Parameters">Ordered parameter declarations.</param>
/// <param name="ReturnType">Declared return type name.</param>
/// <param name="Contracts">Preconditions and postconditions attached to this operation.</param>
/// <param name="Examples">Optional executable Markdown example table.</param>
/// <param name="FuzzProperties">Optional deterministic <c>#### Fuzz</c> property blocks.</param>
/// <param name="Cases">Optional multi-line <c>#### Case:</c> concrete fixtures.</param>
/// <param name="Scenarios">Optional stateful <c>#### Scenario:</c> host fixtures.</param>
/// <param name="LineNumber">1-based line number of the <c>###</c> function heading.</param>
/// <param name="Simulations">Optional multi-seed <c>#### Simulate</c> deterministic chaos blocks.</param>
/// <param name="UncheckedReason">Optional explicit <c>- Unchecked: `&lt;reason&gt;`</c> opt-out justification (Core v0.5).</param>
public sealed record SpecFunction(
    string Name,
    IReadOnlyList<SpecParameter> Parameters,
    string ReturnType,
    IReadOnlyList<SpecContract> Contracts,
    SpecExampleTable? Examples,
    IReadOnlyList<SpecFuzzProperty>? FuzzProperties,
    IReadOnlyList<SpecCaseFixture>? Cases,
    IReadOnlyList<SpecScenario>? Scenarios,
    int LineNumber = 1,
    IReadOnlyList<SpecSimulation>? Simulations = null,
    string? UncheckedReason = null)
{
    /// <summary>
    /// Initializes a <see cref="SpecFunction"/> without executable subsections.
    /// </summary>
    public SpecFunction(
        string Name,
        IReadOnlyList<SpecParameter> Parameters,
        string ReturnType,
        IReadOnlyList<SpecContract> Contracts,
        SpecExampleTable? Examples)
        : this(Name, Parameters, ReturnType, Contracts, Examples, null, null, null, 1, null, null)
    {
    }

    /// <summary>
    /// Gets the <c>#### Fuzz</c> property blocks attached to this function.
    /// </summary>
    public IReadOnlyList<SpecFuzzProperty> FuzzProperties { get; init; } = FuzzProperties ?? [];

    /// <summary>
    /// Gets the <c>#### Case:</c> fixtures attached to this function.
    /// </summary>
    public IReadOnlyList<SpecCaseFixture> Cases { get; init; } = Cases ?? [];

    /// <summary>
    /// Gets the <c>#### Scenario:</c> fixtures attached to this function.
    /// </summary>
    public IReadOnlyList<SpecScenario> Scenarios { get; init; } = Scenarios ?? [];

    /// <summary>
    /// Gets the <c>#### Simulate</c> multi-seed simulation blocks attached to this function.
    /// </summary>
    public IReadOnlyList<SpecSimulation> Simulations { get; init; } = Simulations ?? [];
}

/// <summary>
/// A typed parameter in a <see cref="SpecFunction"/> signature.
/// </summary>
/// <param name="Name">Parameter identifier.</param>
/// <param name="TypeName">Declared type name.</param>
public sealed record SpecParameter(string Name, string TypeName);

/// <summary>
/// Kind of formal contract clause declared for a <see cref="SpecFunction"/>.
/// </summary>
public enum SpecContractKind
{
    /// <summary>Precondition (<c>- Given `...`</c>).</summary>
    Given,

    /// <summary>Unconditional postcondition (<c>- Returns `...`</c>).</summary>
    Returns,

    /// <summary>Conditional postcondition (<c>- When `cond`, returns `post`</c>).</summary>
    WhenThen,
}

/// <summary>
/// A contract clause extracted from a <c>*.cs.v.md</c> specification.
/// </summary>
/// <param name="Kind">Whether the clause is a precondition, postcondition, or conditional postcondition.</param>
/// <param name="Expression">Primary contract expression (or postcondition for <see cref="SpecContractKind.WhenThen"/>).</param>
/// <param name="Condition">Guard condition for <see cref="SpecContractKind.WhenThen"/>; otherwise <see langword="null"/>.</param>
/// <param name="LineNumber">1-based line number where the contract clause appears.</param>
public sealed record SpecContract(SpecContractKind Kind, string Expression, string? Condition = null, int LineNumber = 1);

/// <summary>
/// An inline Markdown example table attached to a <see cref="SpecFunction"/>.
/// </summary>
/// <param name="Headers">Column header names in declaration order.</param>
/// <param name="Rows">Example data rows matching <see cref="Headers"/>.</param>
public sealed record SpecExampleTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Exception thrown when a <c>*.cs.v.md</c> specification cannot be parsed.
/// </summary>
public sealed class SpecParseException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SpecParseException"/> class.
    /// </summary>
    /// <param name="message">Diagnostic description of the parse error.</param>
    /// <param name="lineNumber">1-based line number where the error occurred.</param>
    public SpecParseException(string message, int lineNumber)
        : base($"Line {lineNumber}: {message}")
    {
        LineNumber = lineNumber;
    }

    /// <summary>
    /// Gets the 1-based line number where parsing failed.
    /// </summary>
    public int LineNumber { get; }
}
