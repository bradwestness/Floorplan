namespace Floorplan;

/// <summary>
/// Marks a pure, value-oriented domain class or struct verified against a <c>*.cs.md</c> Floorplan specification.
/// Ambient I/O, system clocks, randomness, and undeclared capabilities are forbidden inside marked types.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class FloorplanCoreAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloorplanCoreAttribute"/> class.
    /// </summary>
    /// <param name="specPath">Optional relative path to the governing <c>*.cs.md</c> specification.</param>
    public FloorplanCoreAttribute(string? specPath = null)
    {
        SpecPath = specPath;
    }

    /// <summary>
    /// Gets the optional relative path to the governing <c>*.cs.md</c> specification.
    /// </summary>
    public string? SpecPath { get; }
}

/// <summary>
/// Marks a capability-confined orchestration shell whose injected dependencies and side effects
/// are governed by a <c>*.cs.md</c> Floorplan specification.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FloorplanShellAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloorplanShellAttribute"/> class.
    /// </summary>
    /// <param name="specPath">Optional relative path to the governing <c>*.cs.md</c> specification.</param>
    public FloorplanShellAttribute(string? specPath = null)
    {
        SpecPath = specPath;
    }

    /// <summary>
    /// Gets the optional relative path to the governing <c>*.cs.md</c> specification.
    /// </summary>
    public string? SpecPath { get; }
}
