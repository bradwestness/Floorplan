namespace Floorplan.Spec;

/// <summary>
/// Top-level Markdown section classification inside a <c>*.cs.md</c> specification.
/// </summary>
public enum SpecSectionKind
{
    /// <summary>Document title and narrative header.</summary>
    Header,

    /// <summary><c>## Permissions</c> capability section.</summary>
    Permissions,

    /// <summary><c>## Limits</c> verification and budget section.</summary>
    Limits,

    /// <summary><c>## States</c> Mermaid <c>stateDiagram-v2</c> finite state machine section.</summary>
    States,

    /// <summary><c>## Behavior</c> public API and contract section.</summary>
    Behavior,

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

    /// <summary>Exact 32-bit signed two's-complement wrapping bit-vectors (<c>(_ BitVec 32)</c>).</summary>
    BitVec32,

    /// <summary>Exact 64-bit signed two's-complement wrapping bit-vectors (<c>(_ BitVec 64)</c>).</summary>
    BitVec64,
}

/// <summary>
/// Parsed representation of an Executable Markdown (<c>*.cs.md</c>) Floorplan specification.
/// </summary>
/// <param name="Name">Logical module or feature name declared in the top-level heading.</param>
/// <param name="Summary">Optional narrative description beneath the top-level heading.</param>
/// <param name="Permissions">Declared capability allowlist from <c>## Permissions</c>.</param>
/// <param name="Functions">Publicly specified operations under <c>## Behavior</c>.</param>
/// <param name="Overflow">Declared arithmetic overflow verification mode from <c>## Limits</c>.</param>
/// <param name="StateMachines">Optional Mermaid <c>stateDiagram-v2</c> finite state machines declared in the spec.</param>
public sealed record FloorplanSpec(
    string Name,
    string Summary,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<SpecFunction> Functions,
    OverflowMode Overflow = OverflowMode.Unbounded,
    IReadOnlyList<SpecStateMachine>? StateMachines = null)
{
    /// <summary>
    /// Gets the finite state machines declared in the specification (empty when none are present).
    /// </summary>
    public IReadOnlyList<SpecStateMachine> StateMachines { get; init; } = StateMachines ?? [];
}

/// <summary>
/// A single function or operation declared under <c>## Behavior</c>.
/// </summary>
/// <param name="Name">Operation identifier.</param>
/// <param name="Parameters">Ordered parameter declarations.</param>
/// <param name="ReturnType">Declared return type name.</param>
/// <param name="Contracts">Preconditions and postconditions attached to this operation.</param>
/// <param name="Examples">Optional executable Markdown example table.</param>
public sealed record SpecFunction(
    string Name,
    IReadOnlyList<SpecParameter> Parameters,
    string ReturnType,
    IReadOnlyList<SpecContract> Contracts,
    SpecExampleTable? Examples);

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

    /// <summary>Conditional postcondition (<c>- When `cond`, then `post`</c>).</summary>
    WhenThen,
}

/// <summary>
/// A contract clause extracted from a <c>*.cs.md</c> specification.
/// </summary>
/// <param name="Kind">Whether the clause is a precondition, postcondition, or conditional postcondition.</param>
/// <param name="Expression">Primary contract expression (or postcondition for <see cref="SpecContractKind.WhenThen"/>).</param>
/// <param name="Condition">Guard condition for <see cref="SpecContractKind.WhenThen"/>; otherwise <see langword="null"/>.</param>
public sealed record SpecContract(SpecContractKind Kind, string Expression, string? Condition = null);

/// <summary>
/// An inline Markdown example table attached to a <see cref="SpecFunction"/>.
/// </summary>
/// <param name="Headers">Column header names in declaration order.</param>
/// <param name="Rows">Example data rows matching <see cref="Headers"/>.</param>
public sealed record SpecExampleTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Exception thrown when a <c>*.cs.md</c> specification cannot be parsed.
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
