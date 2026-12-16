using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn diagnostic descriptors emitted by Floorplan analyzers and generators.
/// </summary>
public static class DiagnosticDescriptors
{
    /// <summary>
    /// Diagnostic reported when a <c>*.cs.v.md</c> Floorplan specification contains invalid syntax.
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

    /// <summary>
    /// Diagnostic reported when a <c>[FloorplanCore]</c> signature or field uses a datatype outside the Z3-provable subset.
    /// </summary>
    public static readonly DiagnosticDescriptor DisallowedCoreType = new(
        id: "FP0003",
        title: "Datatype is outside the Z3-provable FloorplanCore subset",
        messageFormat: "'{0}' uses type '{1}' inside [FloorplanCore]; use Z3-provable primitives, enums, readonly structs, ReadOnlySpan<T>, or other [FloorplanCore] types",
        category: "Floorplan.CoreSubset",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic reported when a <c>[FloorplanCore]</c> or <c>[FloorplanShell]</c> injects a non-Floorplan dependency.
    /// </summary>
    public static readonly DiagnosticDescriptor DisallowedDependencyInjection = new(
        id: "FP0004",
        title: "Non-Floorplan dependency cannot be injected",
        messageFormat: "'{0}' injects disallowed dependency '{1}'; inject only [FloorplanCore], [FloorplanCapability], [FloorplanShell], or TimeProvider",
        category: "Floorplan.Dependencies",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic reported when a <c>[FloorplanShell("Spec.cs.v.md")]</c> injects or accesses a capability
    /// not permitted by its specification's <c>## Permissions</c> boundary.
    /// </summary>
    public static readonly DiagnosticDescriptor DisallowedShellPermission = new(
        id: "FP0005",
        title: "Capability is not permitted by FloorplanShell specification permissions",
        messageFormat: "'{0}' violates '## Permissions' in '{1}': {2}",
        category: "Floorplan.Capabilities",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic reported when an ASP.NET Core endpoint invoking a <c>[FloorplanShell]</c> violates
    /// its specification's <c>- Auth:</c> or <c>- Tenant:</c> rules.
    /// </summary>
    public static readonly DiagnosticDescriptor EndpointSecurityViolation = new(
        id: "FP0006",
        title: "ASP.NET Core endpoint violates Floorplan auth or tenant permission rules",
        messageFormat: "Endpoint '{0}' violates '{1}' security rules: {2}",
        category: "Floorplan.Security",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
