using System.Collections.Immutable;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Value-equatable parsed <c>## Permissions</c> model for incremental source generation and Roslyn analyzers.
/// </summary>
internal sealed class SpecPermissionsModel : IEquatable<SpecPermissionsModel>
{
    public static readonly SpecPermissionsModel Empty = new(
        "unspecified",
        ImmutableArray<string>.Empty,
        ImmutableArray<string>.Empty,
        null,
        null);

    public SpecPermissionsModel(
        string mode,
        ImmutableArray<string> allowed,
        ImmutableArray<string> denied,
        string? authRequirement,
        string? tenantRequirement)
    {
        Mode = mode;
        Allowed = allowed.IsDefault ? ImmutableArray<string>.Empty : allowed;
        Denied = denied.IsDefault ? ImmutableArray<string>.Empty : denied;
        AuthRequirement = authRequirement;
        TenantRequirement = tenantRequirement;
    }

    public string Mode { get; }

    public ImmutableArray<string> Allowed { get; }

    public ImmutableArray<string> Denied { get; }

    public string? AuthRequirement { get; }

    public string? TenantRequirement { get; }

    public bool HasAnyRule
    {
        get
        {
            return !string.Equals(Mode, "unspecified", StringComparison.Ordinal)
                || Allowed.Length > 0
                || Denied.Length > 0
                || AuthRequirement is not null
                || TenantRequirement is not null;
        }
    }

    public bool IsPure
    {
        get
        {
            if (string.Equals(Mode, "deny", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (string item in Allowed)
            {
                if (!string.Equals(item, "pure", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(item, "none", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
    }

    public bool Equals(SpecPermissionsModel? other)
    {
        return other is not null
            && string.Equals(Mode, other.Mode, StringComparison.Ordinal)
            && SpecDocument.StringSequenceEquals(Allowed, other.Allowed)
            && SpecDocument.StringSequenceEquals(Denied, other.Denied)
            && string.Equals(AuthRequirement, other.AuthRequirement, StringComparison.Ordinal)
            && string.Equals(TenantRequirement, other.TenantRequirement, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is SpecPermissionsModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Mode);
            foreach (string item in Allowed)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(item);
            }

            foreach (string item in Denied)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(item);
            }

            hash = (hash * 397) ^ (AuthRequirement is null ? 0 : StringComparer.Ordinal.GetHashCode(AuthRequirement));
            hash = (hash * 397) ^ (TenantRequirement is null ? 0 : StringComparer.Ordinal.GetHashCode(TenantRequirement));
            return hash;
        }
    }
}
