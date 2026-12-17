namespace Floorplan;

/// <summary>
/// Marks a class or struct governed by a <c>*.cs.v.md</c> Floorplan specification.
/// The specification's <c>## Permissions</c> section determines whether the type is verified
/// as a pure Z3-provable module (<c>- Only: pure</c>) or a capability-confined service
/// (<c>- Only:</c> / <c>- Allow:</c> / <c>- Deny:</c> capabilities).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class FloorplanSpecAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloorplanSpecAttribute"/> class.
    /// </summary>
    /// <param name="specPath">Optional relative path to the governing <c>*.cs.v.md</c> specification.</param>
    public FloorplanSpecAttribute(string? specPath = null)
    {
        SpecPath = specPath;
    }

    /// <summary>
    /// Gets the optional relative path to the governing <c>*.cs.v.md</c> specification.
    /// </summary>
    public string? SpecPath { get; }
}

/// <summary>
/// Marks a capability interface governed by a <c>*.cs.v.md</c> contract that bridges
/// Floorplan-verified code to external .NET SDKs (such as EF Core, HTTP APIs, or storage).
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class FloorplanCapabilityAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloorplanCapabilityAttribute"/> class.
    /// </summary>
    /// <param name="specPath">Optional relative path to the governing <c>*.cs.v.md</c> specification.</param>
    public FloorplanCapabilityAttribute(string? specPath = null)
    {
        SpecPath = specPath;
    }

    /// <summary>
    /// Gets the optional relative path to the governing <c>*.cs.v.md</c> specification.
    /// </summary>
    public string? SpecPath { get; }

    /// <summary>
    /// Gets or sets the optional VerifiedMark capability category/token (for example,
    /// <c>"db"</c>, <c>"http"</c>, <c>"clock"</c>, <c>"fs"</c>, or <c>"tenant"</c>) used by
    /// per-slice <c>## Permissions</c> analyzers (<c>FP0005</c>/<c>FP0006</c>).
    /// </summary>
    public string? Capability { get; init; }
}

/// <summary>
/// Assembly-level metadata emitted by <c>Floorplan.Analyzers</c> capturing a specification's
/// <c>## Permissions</c> boundary so downstream host/web assemblies can enforce per-slice
/// capability, auth, and tenant rules (<c>FP0005</c>/<c>FP0006</c>) across project boundaries.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class FloorplanSpecPermissionsAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloorplanSpecPermissionsAttribute"/> class.
    /// </summary>
    /// <param name="specFileName">File name of the governing <c>*.cs.v.md</c> specification.</param>
    /// <param name="mode">Permission mode (<c>only</c>, <c>allow</c>, <c>deny</c>, or <c>unspecified</c>).</param>
    /// <param name="allowed">Comma-separated allowed capability tokens or interface names.</param>
    /// <param name="denied">Comma-separated explicitly denied capability tokens or interface names.</param>
    /// <param name="auth">Optional endpoint authentication requirement (<c>authenticated</c>, <c>policy:...</c>, <c>role:...</c>, <c>anonymous</c>, or <c>none</c>).</param>
    /// <param name="tenant">Optional tenant isolation requirement (<c>required</c>, <c>optional</c>, or <c>none</c>).</param>
    public FloorplanSpecPermissionsAttribute(
        string specFileName,
        string mode,
        string allowed,
        string denied,
        string? auth = null,
        string? tenant = null)
    {
        SpecFileName = specFileName;
        Mode = mode;
        Allowed = allowed;
        Denied = denied;
        Auth = auth;
        Tenant = tenant;
    }

    /// <summary>Gets the specification file name.</summary>
    public string SpecFileName { get; }

    /// <summary>Gets the permission mode.</summary>
    public string Mode { get; }

    /// <summary>Gets the comma-separated allowed capability list.</summary>
    public string Allowed { get; }

    /// <summary>Gets the comma-separated denied capability list.</summary>
    public string Denied { get; }

    /// <summary>Gets the optional endpoint authentication requirement.</summary>
    public string? Auth { get; }

    /// <summary>Gets the optional tenant isolation requirement.</summary>
    public string? Tenant { get; }
}
