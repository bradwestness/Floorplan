using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn diagnostic descriptors emitted by Floorplan analyzers and generators.
/// </summary>
public static class DiagnosticDescriptors
{
    /// <summary>
    /// Diagnostic reported when a <c>*.cs.md</c> Floorplan specification contains invalid syntax.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSpec = new(
        id: "FP0001",
        title: "Invalid Floorplan specification",
        messageFormat: "Floorplan specification '{0}' is invalid: {1}",
        category: "Floorplan.Spec",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic reported when a <c>[FloorplanCore]</c> type invokes an ambient clock, I/O, or randomness API.
    /// </summary>
    public static readonly DiagnosticDescriptor AmbientCapabilityEscape = new(
        id: "FP0002",
        title: "Ambient capability call is not permitted inside FloorplanCore",
        messageFormat: "'{0}' accesses ambient capability '{1}' inside [FloorplanCore]; keep verified cores pure",
        category: "Floorplan.Capabilities",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
