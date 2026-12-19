using System.Text.Json;
using Floorplan.Spec;
using Floorplan.Tool.Mcp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A verified cross-profile foreign specification imported via <c>## Imports</c>.
/// </summary>
internal sealed record VerifiedForeignImport(
    string Alias,
    string RelativeImportPath,
    string ResolvedPath,
    FloorplanSpec Spec);

/// <summary>
/// Loads optional <c>--attestations &lt;file&gt;</c> orchestrator receipt bundles
/// (<c>[{"spec": ..., "report": ...}]</c>) and verifies foreign <c>verifiedmark-report/0.3</c>
/// receipts and per-subject <c>evidence[]</c> records alongside sibling
/// <c>&lt;spec&gt;.verified.json</c> sidecars.
/// </summary>
internal sealed class ForeignAttestationStore : IDisposable
{
    private readonly JsonDocument? _document;
    private readonly string? _bundleDirectory;
    private readonly List<(string SpecRef, JsonElement Report)> _entries;
    private readonly Dictionary<string, List<VerifiedForeignImport>> _verifiedByConsumer = new(StringComparer.Ordinal);

    private ForeignAttestationStore(
        JsonDocument? document,
        string? bundleDirectory,
        List<(string SpecRef, JsonElement Report)> entries)
    {
        _document = document;
        _bundleDirectory = bundleDirectory;
        _entries = entries;
    }

    public static ForeignAttestationStore CreateEmpty() => new(null, null, []);

    public void SetVerifiedForeignImports(string consumerSpecPath, List<VerifiedForeignImport> imports)
    {
        _verifiedByConsumer[consumerSpecPath] = imports;
    }

    public IReadOnlyList<VerifiedForeignImport>? GetVerifiedForeignImports(string consumerSpecPath)
    {
        return _verifiedByConsumer.TryGetValue(consumerSpecPath, out List<VerifiedForeignImport>? list) ? list : null;
    }

    public static ForeignAttestationStore? TryLoad(string? attestationsPath, List<VerifyIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(attestationsPath))
        {
            return CreateEmpty();
        }

        string fullPath = Path.GetFullPath(attestationsPath);
        string fileName = Path.GetFileName(fullPath);
        if (!File.Exists(fullPath))
        {
            issues.Add(new VerifyIssue(
                "dependencies",
                fileName,
                "--attestations",
                $"Attestations bundle '{fullPath}' was not found."));
            return null;
        }

        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(fullPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                doc.Dispose();
                issues.Add(new VerifyIssue(
                    "dependencies",
                    fileName,
                    "--attestations",
                    "Attestations bundle must be a JSON array of {\"spec\", \"report\"} entries."));
                return null;
            }

            var entries = new List<(string SpecRef, JsonElement Report)>();
            int index = 0;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("spec", out JsonElement specProp)
                    || specProp.ValueKind != JsonValueKind.String
                    || specProp.GetString() is not string rawSpec
                    || string.IsNullOrWhiteSpace(rawSpec)
                    || !item.TryGetProperty("report", out JsonElement reportProp)
                    || reportProp.ValueKind != JsonValueKind.Object)
                {
                    doc.Dispose();
                    issues.Add(new VerifyIssue(
                        "dependencies",
                        fileName,
                        "--attestations",
                        $"Attestations bundle entry [{index}] must be an object with non-empty string 'spec' and object 'report'."));
                    return null;
                }

                entries.Add((rawSpec.Trim(), reportProp));
                index++;
            }

            return new ForeignAttestationStore(doc, Path.GetDirectoryName(fullPath), entries);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            doc?.Dispose();
            issues.Add(new VerifyIssue(
                "dependencies",
                fileName,
                "--attestations",
                $"Failed to load attestations bundle '{fileName}': {ex.Message}"));
            return null;
        }
    }

    public bool TryValidateForeignReport(
        string foreignSpecPath,
        string realWorkspaceRoot,
        FloorplanSpec consumerSpec,
        FloorplanSpec foreignSpec,
        OverflowMode? overflowOverride,
        out FloorplanSpec? evidencePolicySpec,
        out string? failureReason)
    {
        evidencePolicySpec = null;
        OverflowMode consumerOverflow = McpProtocolRules.ResolveEffectiveOverflow(
            consumerSpec.Overflow,
            consumerSpec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);
        if (!TryValidateForeignReportCore(foreignSpecPath, realWorkspaceRoot, foreignSpec, consumerOverflow, out ForeignEvidencePolicy? evPolicy, out failureReason)
            || evPolicy is null)
        {
            return false;
        }

        evidencePolicySpec = new FloorplanSpec(
            foreignSpec.Name,
            string.Empty,
            evPolicy.Capabilities,
            [],
            PermissionMode: evPolicy.PermissionMode,
            DeniedPermissions: evPolicy.Denied);
        return true;
    }

    private bool TryValidateForeignReportCore(
        string foreignSpecPath,
        string realWorkspaceRoot,
        FloorplanSpec foreignSpec,
        OverflowMode consumerEffectiveOverflow,
        out ForeignEvidencePolicy? evidencePolicy,
        out string? failureReason)
    {
        evidencePolicy = null;
        failureReason = null;

        if (_entries.Count > 0)
        {
            bool matchedAny = false;
            foreach ((string specRef, JsonElement report) in _entries)
            {
                if (!MatchesSpecReference(specRef, foreignSpecPath, realWorkspaceRoot, _bundleDirectory))
                {
                    continue;
                }

                matchedAny = true;
                if (!ForeignEvidenceValidator.TryValidateReport(
                    report,
                    foreignSpecPath,
                    realWorkspaceRoot,
                    _bundleDirectory,
                    foreignSpec,
                    consumerEffectiveOverflow,
                    out evidencePolicy,
                    out failureReason))
                {
                    return false;
                }
            }

            if (matchedAny)
            {
                return true;
            }
        }

        return TryValidateSiblingSidecar(
            foreignSpecPath,
            realWorkspaceRoot,
            foreignSpec,
            consumerEffectiveOverflow,
            out evidencePolicy,
            out failureReason);
    }

    private static bool TryValidateSiblingSidecar(
        string foreignSpecPath,
        string realWorkspaceRoot,
        FloorplanSpec foreignSpec,
        OverflowMode consumerEffectiveOverflow,
        out ForeignEvidencePolicy? evidencePolicy,
        out string? failureReason)
    {
        evidencePolicy = null;
        string sidecar = foreignSpecPath + ".verified.json";
        if (!File.Exists(sidecar))
        {
            failureReason = $"no passing {VerifiedMarkReportFormatter.ReportSchemaVersion} attestation found";
            return false;
        }

        string? realSidecar = FederationVerifier.ResolveRealPath(sidecar);
        if (realSidecar is null || !SpecDiscovery.IsPathWithinDirectory(realSidecar, realWorkspaceRoot))
        {
            failureReason = "attestation sidecar resolves outside workspace root";
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(realSidecar));
            return ForeignEvidenceValidator.TryValidateReport(
                doc.RootElement,
                foreignSpecPath,
                realWorkspaceRoot,
                Path.GetDirectoryName(realSidecar),
                foreignSpec,
                consumerEffectiveOverflow,
                out evidencePolicy,
                out failureReason);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            failureReason = $"failed to parse attestation sidecar: {ex.Message}";
            return false;
        }
    }

    internal static bool MatchesSpecReference(
        string specRef,
        string foreignSpecPath,
        string realWorkspaceRoot,
        string? bundleDirectory)
    {
        string normRef = specRef.Replace('\\', '/');
        string relPath = Path.GetRelativePath(realWorkspaceRoot, foreignSpecPath).Replace('\\', '/');
        if (string.Equals(normRef, relPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!normRef.Contains('/', StringComparison.Ordinal)
            && string.Equals(normRef, Path.GetFileName(foreignSpecPath), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (TryResolveCandidate(specRef, realWorkspaceRoot, foreignSpecPath))
        {
            return true;
        }

        return !string.IsNullOrEmpty(bundleDirectory)
            && TryResolveCandidate(specRef, bundleDirectory, foreignSpecPath);
    }

    private static bool TryResolveCandidate(string specRef, string baseDir, string targetRealPath)
    {
        try
        {
            string combined = Path.IsPathRooted(specRef)
                ? Path.GetFullPath(specRef)
                : Path.GetFullPath(Path.Combine(baseDir, specRef));
            string? resolved = FederationVerifier.ResolveRealPath(combined) ?? combined;
            return string.Equals(resolved, targetRealPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _document?.Dispose();
    }
}
