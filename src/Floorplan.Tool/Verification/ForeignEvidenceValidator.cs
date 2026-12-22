using System.Text.Json;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Validates foreign <c>verifiedmark-report/0.3</c> attestation reports and their per-subject
/// <c>evidence[]</c> records (Core §10.4 / ORACLE.md §1.3).
/// </summary>
internal static class ForeignEvidenceValidator
{
    public static bool TryValidateReport(
        JsonElement reportRoot,
        string foreignSpecPath,
        string realWorkspaceRoot,
        string? baseDirectory,
        FloorplanSpec foreignSpec,
        OverflowMode consumerEffectiveOverflow,
        out ForeignEvidencePolicy? policy,
        out string? error)
    {
        policy = null;
        if (!ValidateReportHeader(reportRoot, out string? topProfile, out error))
        {
            return false;
        }

        if (!TrySelectEvidenceEntry(reportRoot, foreignSpecPath, realWorkspaceRoot, baseDirectory, out JsonElement entry, out error))
        {
            return false;
        }

        if (!ValidateEligibilityAndIdentity(entry, reportRoot, foreignSpecPath, realWorkspaceRoot, topProfile, out error))
        {
            return false;
        }

        if (!ValidateCheckedInputs(entry, foreignSpecPath, realWorkspaceRoot, baseDirectory, out error))
        {
            return false;
        }

        if (!TryValidateEffectivePolicy(entry, foreignSpec, consumerEffectiveOverflow, out policy, out error))
        {
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsSupportedReportSchema(string? version)
    {
        return string.Equals(version, VerifiedMarkReportFormatter.ReportSchemaVersion, StringComparison.Ordinal)
            || string.Equals(version, "verifiedmark-report/0.4", StringComparison.Ordinal)
            || string.Equals(version, "verifiedmark-report/0.3", StringComparison.Ordinal);
    }

    private static bool IsSupportedCoreId(string? coreId)
    {
        return string.Equals(coreId, VerifiedMarkReportFormatter.CoreId, StringComparison.Ordinal)
            || string.Equals(coreId, "verifiedmark-core/0.4", StringComparison.Ordinal)
            || string.Equals(coreId, "verifiedmark-core/0.3", StringComparison.Ordinal);
    }

    private static bool ValidateReportHeader(JsonElement reportRoot, out string? topProfile, out string? error)
    {
        topProfile = null;
        if (reportRoot.ValueKind != JsonValueKind.Object)
        {
            error = "attestation report must be a JSON object";
            return false;
        }

        if (!reportRoot.TryGetProperty("schema_version", out JsonElement sv)
            || sv.ValueKind != JsonValueKind.String
            || !IsSupportedReportSchema(sv.GetString()))
        {
            string actual = sv.ValueKind == JsonValueKind.String ? sv.GetString() ?? "<null>" : sv.ValueKind.ToString();
            error = $"attestation schema_version '{actual}' does not match '{VerifiedMarkReportFormatter.ReportSchemaVersion}', 'verifiedmark-report/0.4', or 'verifiedmark-report/0.3'";
            return false;
        }

        if (!reportRoot.TryGetProperty("passed", out JsonElement passed) || passed.ValueKind != JsonValueKind.True)
        {
            error = "attestation report did not pass (passed != true)";
            return false;
        }

        if (reportRoot.TryGetProperty("diagnostics", out JsonElement diags) && diags.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement d in diags.EnumerateArray())
            {
                string sev = d.ValueKind == JsonValueKind.Object
                    && d.TryGetProperty("severity", out JsonElement sevEl)
                    && sevEl.ValueKind == JsonValueKind.String
                    ? sevEl.GetString() ?? "error"
                    : "error";
                if (string.Equals(sev, "error", StringComparison.Ordinal))
                {
                    error = "passing attestation report contains error-severity diagnostics";
                    return false;
                }
            }
        }

        if (reportRoot.TryGetProperty("profile", out JsonElement profEl))
        {
            if (profEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(profEl.GetString()))
            {
                error = "attestation report has invalid 'profile' field";
                return false;
            }

            topProfile = profEl.GetString();
        }

        error = null;
        return true;
    }

    private static bool TrySelectEvidenceEntry(
        JsonElement reportRoot,
        string foreignSpecPath,
        string realWorkspaceRoot,
        string? baseDirectory,
        out JsonElement matched,
        out string? error)
    {
        matched = default;
        if (!reportRoot.TryGetProperty("evidence", out JsonElement evidence)
            || evidence.ValueKind != JsonValueKind.Array
            || evidence.GetArrayLength() == 0)
        {
            error = $"attestation report is missing '{VerifiedMarkReportFormatter.ReportSchemaVersion}' evidence[] entries";
            return false;
        }

        int matchCount = 0;
        foreach (JsonElement item in evidence.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("spec", out JsonElement specProp)
                || specProp.ValueKind != JsonValueKind.String
                || specProp.GetString() is not string specRef
                || string.IsNullOrWhiteSpace(specRef))
            {
                error = "evidence entry is missing a valid 'spec' string";
                return false;
            }

            if (ForeignAttestationStore.MatchesSpecReference(specRef, foreignSpecPath, realWorkspaceRoot, baseDirectory))
            {
                matchCount++;
                if (matchCount > 1)
                {
                    error = $"ambiguous attestation evidence: multiple evidence[] entries match '{Path.GetFileName(foreignSpecPath)}'";
                    return false;
                }

                matched = item;
            }
        }

        if (matchCount == 0)
        {
            error = $"no matching evidence[] entry found for '{Path.GetFileName(foreignSpecPath)}'";
            return false;
        }

        error = null;
        return true;
    }

    private static bool ValidateEligibilityAndIdentity(
        JsonElement entry,
        JsonElement reportRoot,
        string foreignSpecPath,
        string realWorkspaceRoot,
        string? topProfile,
        out string? error)
    {
        if (!entry.TryGetProperty("eligible", out JsonElement elig) || elig.ValueKind != JsonValueKind.True)
        {
            error = "attestation evidence is ineligible for federation trust (eligible != true)";
            return false;
        }

        if (!entry.TryGetProperty("spec_digest", out JsonElement digestEl)
            || digestEl.ValueKind != JsonValueKind.String
            || digestEl.GetString() is not string specDigest
            || !VerifiedMarkReportFormatter.MatchesDigestValue(specDigest, foreignSpecPath))
        {
            error = $"stale or mismatched evidence.spec_digest for '{Path.GetFileName(foreignSpecPath)}'";
            return false;
        }

        if (reportRoot.TryGetProperty("digests", out JsonElement digestsEl)
            && digestsEl.ValueKind == JsonValueKind.Object
            && !VerifiedMarkReportFormatter.MatchesOptionalSpecDigest(digestsEl, foreignSpecPath, realWorkspaceRoot))
        {
            error = $"stale or mismatched report digests entry for '{Path.GetFileName(foreignSpecPath)}'";
            return false;
        }

        if (!entry.TryGetProperty("core", out JsonElement coreEl)
            || coreEl.ValueKind != JsonValueKind.String
            || !IsSupportedCoreId(coreEl.GetString()))
        {
            error = $"incompatible evidence.core (expected '{VerifiedMarkReportFormatter.CoreId}', 'verifiedmark-core/0.4', or 'verifiedmark-core/0.3')";
            return false;
        }

        return ValidateProfileIdentity(entry, foreignSpecPath, topProfile, out error);
    }

    private static bool ValidateProfileIdentity(
        JsonElement entry,
        string foreignSpecPath,
        string? topProfile,
        out string? error)
    {
        if (!entry.TryGetProperty("profile", out JsonElement profEl)
            || profEl.ValueKind != JsonValueKind.String
            || profEl.GetString() is not string profileId
            || !ForeignEvidencePolicy.IsValidProfileId(profileId))
        {
            error = "evidence entry has missing or invalid 'profile' identifier";
            return false;
        }

        if (topProfile is not null && !string.Equals(topProfile, profileId, StringComparison.Ordinal))
        {
            error = $"evidence.profile '{profileId}' does not match report profile '{topProfile}'";
            return false;
        }

        string? expectedPrefix = ForeignEvidencePolicy.InferExpectedProfilePrefix(foreignSpecPath);
        if (expectedPrefix is not null && !profileId.StartsWith(expectedPrefix, StringComparison.Ordinal))
        {
            error = $"evidence.profile '{profileId}' does not match foreign spec suffix '{Path.GetFileName(foreignSpecPath)}' (expected '{expectedPrefix}*')";
            return false;
        }

        error = null;
        return true;
    }

    private static bool ValidateCheckedInputs(
        JsonElement entry,
        string foreignSpecPath,
        string realWorkspaceRoot,
        string? baseDirectory,
        out string? error)
    {
        if (!entry.TryGetProperty("checked_inputs", out JsonElement inputs) || inputs.ValueKind != JsonValueKind.Object)
        {
            error = "evidence entry is missing 'checked_inputs' object";
            return false;
        }

        string? specDir = Path.GetDirectoryName(foreignSpecPath);
        foreach (JsonProperty prop in inputs.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name)
                || prop.Value.ValueKind != JsonValueKind.String
                || prop.Value.GetString() is not string expectedDigest)
            {
                error = $"malformed evidence.checked_inputs entry '{prop.Name}'";
                return false;
            }

            if (!TryResolveConfinedInputFile(prop.Name, realWorkspaceRoot, specDir, baseDirectory, out string? resolvedInput)
                || resolvedInput is null)
            {
                error = $"stale evidence: checked_inputs file '{prop.Name}' was not found inside workspace";
                return false;
            }

            if (!VerifiedMarkReportFormatter.MatchesDigestValue(expectedDigest, resolvedInput))
            {
                error = $"stale evidence: checked_inputs digest mismatch for '{prop.Name}'";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryValidateEffectivePolicy(
        JsonElement entry,
        FloorplanSpec foreignSpec,
        OverflowMode consumerEffectiveOverflow,
        out ForeignEvidencePolicy? policy,
        out string? error)
    {
        policy = null;
        if (!entry.TryGetProperty("effective_policy", out JsonElement pol) || pol.ValueKind != JsonValueKind.Object)
        {
            error = "evidence entry is missing 'effective_policy' object";
            return false;
        }

        if (!pol.TryGetProperty("overflow", out JsonElement ovEl)
            || ovEl.ValueKind != JsonValueKind.String
            || !ForeignEvidencePolicy.TryParseOverflowMode(ovEl.GetString(), out OverflowMode evidenceOverflow))
        {
            error = "evidence.effective_policy.overflow is missing or invalid";
            return false;
        }

        if (evidenceOverflow != consumerEffectiveOverflow)
        {
            error = $"evidence effective_policy.overflow '{ovEl.GetString()}' is incompatible with consumer overflow '{ForeignEvidencePolicy.FormatOverflow(consumerEffectiveOverflow)}'";
            return false;
        }

        if (foreignSpec.HasExplicitOverflow && evidenceOverflow != foreignSpec.Overflow)
        {
            error = $"evidence effective_policy.overflow '{ovEl.GetString()}' contradicts foreign spec overflow '{ForeignEvidencePolicy.FormatOverflow(foreignSpec.Overflow)}'";
            return false;
        }

        if (!pol.TryGetProperty("permissions", out JsonElement perms) || perms.ValueKind != JsonValueKind.Object)
        {
            error = "evidence.effective_policy is missing 'permissions' object";
            return false;
        }

        if (!perms.TryGetProperty("mode", out JsonElement modeEl)
            || modeEl.ValueKind != JsonValueKind.String
            || !ForeignEvidencePolicy.TryParsePermissionMode(modeEl.GetString(), out SpecPermissionMode mode))
        {
            error = "evidence.effective_policy.permissions.mode is missing or invalid";
            return false;
        }

        if (!TryReadStringArray(perms, "capabilities", required: true, out List<string> capabilities, out error)
            || !TryReadStringArray(perms, "denied", required: false, out List<string> denied, out error))
        {
            return false;
        }

        policy = new ForeignEvidencePolicy(mode, capabilities, denied, evidenceOverflow);
        error = null;
        return true;
    }

    private static bool TryResolveConfinedInputFile(
        string relPath,
        string realWorkspaceRoot,
        string? specDir,
        string? baseDirectory,
        out string? resolved)
    {
        resolved = null;
        if (Path.IsPathRooted(relPath) || relPath.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        string?[] roots = [realWorkspaceRoot, specDir, baseDirectory];
        foreach (string? root in roots)
        {
            if (string.IsNullOrEmpty(root))
            {
                continue;
            }

            try
            {
                string candidate = Path.GetFullPath(Path.Combine(root, relPath));
                if (!SpecDiscovery.IsPathWithinDirectory(candidate, realWorkspaceRoot) || !File.Exists(candidate))
                {
                    continue;
                }

                string? real = FederationVerifier.ResolveRealPath(candidate);
                if (real is not null && SpecDiscovery.IsPathWithinDirectory(real, realWorkspaceRoot))
                {
                    resolved = real;
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryReadStringArray(
        JsonElement parent,
        string propertyName,
        bool required,
        out List<string> items,
        out string? error)
    {
        items = [];
        error = null;
        if (!parent.TryGetProperty(propertyName, out JsonElement el))
        {
            if (required)
            {
                error = $"evidence.effective_policy.permissions is missing '{propertyName}' array";
                return false;
            }

            return true;
        }

        if (el.ValueKind != JsonValueKind.Array)
        {
            error = $"evidence.effective_policy.permissions.{propertyName} must be an array";
            return false;
        }

        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not string text || string.IsNullOrWhiteSpace(text))
            {
                error = $"evidence.effective_policy.permissions.{propertyName} must contain non-empty strings";
                return false;
            }

            items.Add(text);
        }

        return true;
    }
}
