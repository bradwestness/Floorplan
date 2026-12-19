using System.Collections.Immutable;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Resolved per-slice <c>## Permissions</c> policy (plus declared <c>## Invariants</c> target types)
/// for a <c>*.cs.v.md</c> specification.
/// </summary>
internal sealed class SpecPermissionPolicy
{
    public SpecPermissionPolicy(
        string specFileName,
        string normalizedSpecPath,
        string mode,
        ImmutableHashSet<string> allowed,
        ImmutableHashSet<string> denied,
        string? authRequirement,
        string? tenantRequirement,
        ImmutableHashSet<string>? invariantTypes = null)
    {
        SpecFileName = specFileName;
        NormalizedSpecPath = normalizedSpecPath;
        Mode = mode;
        Allowed = allowed;
        Denied = denied;
        AuthRequirement = authRequirement;
        TenantRequirement = tenantRequirement;
        InvariantTypes = invariantTypes ?? ImmutableHashSet<string>.Empty;
    }

    public string SpecFileName { get; }

    public string NormalizedSpecPath { get; }

    public string Mode { get; }

    public ImmutableHashSet<string> Allowed { get; }

    public ImmutableHashSet<string> Denied { get; }

    public string? AuthRequirement { get; }

    public string? TenantRequirement { get; }

    public ImmutableHashSet<string> InvariantTypes { get; }

    public bool IsEffectful => Allowed.Count > 0 || string.Equals(Mode, "deny", StringComparison.Ordinal);

    public bool IsPure => !IsEffectful;

    public bool IsCapabilityPermitted(IReadOnlyList<string> candidateTokens, out bool explicitlyDenied)
    {
        explicitlyDenied = false;
        List<string> expanded = ExpandQueryTokens(candidateTokens);

        for (int i = 0; i < expanded.Count; i++)
        {
            if (Denied.Contains(expanded[i]))
            {
                explicitlyDenied = true;
                return false;
            }
        }

        if (!string.Equals(Mode, "deny", StringComparison.Ordinal))
        {
            for (int i = 0; i < expanded.Count; i++)
            {
                if (string.Equals(expanded[i], "pure", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Allowed.Contains(expanded[i]))
                {
                    return true;
                }
            }

            return false;
        }

        return true;
    }

    private static List<string> ExpandQueryTokens(IReadOnlyList<string> candidateTokens)
    {
        var expanded = new List<string>(candidateTokens.Count + 2);
        for (int i = 0; i < candidateTokens.Count; i++)
        {
            string raw = candidateTokens[i];
            string canonical = SpecPermissionIndex.CanonicalizeToken(raw);
            expanded.Add(canonical);
            if (!string.Equals(canonical, raw, StringComparison.Ordinal))
            {
                expanded.Add(raw);
            }
        }

        return expanded;
    }
}
