using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Enforces VerifiedMark Core v0.2 <c>## Interface</c> no-artifact parity, fail-closed
/// <c>## Imports</c> dependency resolution (workspace confinement, cycles, cross-profile trust,
/// capability attenuation), and shared permission-subset checks.
/// </summary>
internal static class FederationVerifier
{
    public static bool HasPairedInterfaceArtifact(
        string specPath,
        string specFileName,
        FloorplanSpec spec,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        List<VerifyIssue> issues)
    {
        if (spec.DocumentKind != SpecDocumentKind.Interface)
        {
            return false;
        }

        if (coreMap.TryGetValue(specPath, out CoreBinding? boundCore))
        {
            issues.Add(new VerifyIssue(
                "binding",
                specFileName,
                spec.Name,
                $"Interface specification '{specFileName}' MUST NOT be paired with an implementation artifact (found '[FloorplanSpec]' type '{boundCore.Type.Name}')."));
            return true;
        }

        if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? boundShells) && boundShells.Count > 0)
        {
            issues.Add(new VerifyIssue(
                "binding",
                specFileName,
                spec.Name,
                $"Interface specification '{specFileName}' MUST NOT be paired with an implementation artifact (found '[FloorplanSpec]' type '{boundShells[0].Name}')."));
            return true;
        }

        if (specPath.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
        {
            string pairedPath = specPath[..^".cs.v.md".Length] + ".g.cs";
            if (File.Exists(pairedPath))
            {
                issues.Add(new VerifyIssue(
                    "binding",
                    specFileName,
                    spec.Name,
                    $"Interface specification '{specFileName}' MUST NOT be paired with an implementation artifact (found '{Path.GetFileName(pairedPath)}').",
                    File: pairedPath));
                return true;
            }
        }

        return false;
    }

    public static ForeignAttestationStore? TryLoadAttestations(string? attestationsPath, List<VerifyIssue> issues)
    {
        return ForeignAttestationStore.TryLoad(attestationsPath, issues);
    }

    public static void RemoveUnresolvedImports(
        Dictionary<string, FloorplanSpec> specs,
        string workspaceRoot,
        List<VerifyIssue> issues,
        HashSet<string>? rejectedSpecPaths = null,
        ForeignAttestationStore? attestationStore = null)
    {
        ForeignAttestationStore store = attestationStore ?? ForeignAttestationStore.CreateEmpty();
        foreach (string specPath in specs.Keys.ToArray())
        {
            int issuesBefore = issues.Count;
            List<VerifiedForeignImport> foreignForSpec = [];
            VerifyImports(specPath, Path.GetFileName(specPath), specs[specPath], workspaceRoot, store, foreignForSpec, issues);
            if (issues.Count > issuesBefore)
            {
                specs.Remove(specPath);
                rejectedSpecPaths?.Add(Path.GetFullPath(specPath));
            }
            else if (foreignForSpec.Count > 0)
            {
                store.SetVerifiedForeignImports(specPath, foreignForSpec);
            }
        }
    }

    private static void VerifyImports(
        string specPath,
        string specFileName,
        FloorplanSpec spec,
        string workspaceRoot,
        ForeignAttestationStore attestationStore,
        List<VerifiedForeignImport> foreignImports,
        List<VerifyIssue> issues)
    {
        if (spec.Imports.Count == 0)
        {
            return;
        }

        string realWorkspaceRoot = ResolveRealPath(workspaceRoot) ?? Path.GetFullPath(workspaceRoot);
        string realSpecPath = ResolveRealPath(specPath) ?? Path.GetFullPath(specPath);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { realSpecPath };
        var ceiling = ImportCeiling.FromSpec(spec);
        VerifyImportsRecursive(realSpecPath, specFileName, spec, realWorkspaceRoot, ceiling, visiting, attestationStore, foreignImports, collectDirectForeign: true, issues);
    }

    public static void VerifyRefinements(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached)
    {
        RefinementVerifier.VerifyRefinements(compilation, parsedSpecs, coreMap, overflowOverride, solver, issues, ref proved, ref cached);
    }

    public static string ResolveWorkspaceRoot(string compilationRoot, string fullTarget)
    {
        string start = Directory.Exists(fullTarget) ? fullTarget : compilationRoot;
        string? current = Path.GetFullPath(start);
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(Path.Combine(current, ".git"))
                || Directory.EnumerateFiles(current, "*.sln", SearchOption.TopDirectoryOnly).Any()
                || Directory.EnumerateFiles(current, "*.slnx", SearchOption.TopDirectoryOnly).Any())
            {
                return current;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        return Path.GetFullPath(compilationRoot);
    }

    public static bool CheckPermissionSubset(
        FloorplanSpec ceiling,
        FloorplanSpec subject,
        string subjectLabel,
        string ceilingKind,
        out string? error)
    {
        return ImportCeiling.FromSpec(ceiling).AllowsSpec(subject, subjectLabel, ceilingKind, out error);
    }

    private static void VerifyImportsRecursive(
        string currentSpecPath,
        string rootSpecFileName,
        FloorplanSpec currentSpec,
        string realWorkspaceRoot,
        ImportCeiling ceiling,
        HashSet<string> visiting,
        ForeignAttestationStore attestationStore,
        List<VerifiedForeignImport> foreignImports,
        bool collectDirectForeign,
        List<VerifyIssue> issues)
    {
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(currentSpecPath)) ?? realWorkspaceRoot;
        foreach (SpecImport import in currentSpec.Imports)
        {
            if (!TryResolveConfinedImport(baseDir, realWorkspaceRoot, rootSpecFileName, import, issues, out string resolved))
            {
                continue;
            }

            if (!visiting.Add(resolved))
            {
                issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Cyclic import detected involving '{import.Path}'.", Line: import.LineNumber));
                continue;
            }

            try
            {
                if (!ceiling.TryAttenuate(import.AllowedCapabilities, "Import allows capability", out ImportCeiling nextCeiling, out string? capError))
                {
                    issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, capError ?? "Import capability attenuation failed.", Line: import.LineNumber));
                    continue;
                }

                if (!resolved.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
                {
                    if (!attestationStore.HasVerifiedForeignReport(resolved, realWorkspaceRoot))
                    {
                        issues.Add(new VerifyIssue(
                            "dependencies",
                            rootSpecFileName,
                            import.Path,
                            $"Cross-profile import '{import.Path}' is unverified (no passing verifiedmark-report/0.2 attestation found).",
                            Line: import.LineNumber));
                        continue;
                    }

                    FloorplanSpec foreignSpec = SpecParser.ParseForeignSpec(File.ReadAllText(resolved), Path.GetFileName(resolved));
                    if (!nextCeiling.AllowsSpec(foreignSpec, "Imported foreign spec", "consumer", out string? foreignCapError))
                    {
                        issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, foreignCapError ?? "Imported foreign capability exceeds consumer ceiling.", Line: import.LineNumber));
                        continue;
                    }

                    if (!ForeignAttestationStore.IsOverflowCompatible(currentSpec, foreignSpec, out string? overflowError))
                    {
                        issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, overflowError ?? "Imported foreign overflow mode is incompatible with consumer.", Line: import.LineNumber));
                        continue;
                    }

                    if (collectDirectForeign)
                    {
                        string alias = string.IsNullOrWhiteSpace(import.Alias)
                            ? Path.GetFileNameWithoutExtension(import.Path)
                            : import.Alias;
                        foreignImports.Add(new VerifiedForeignImport(alias, import.Path, resolved, foreignSpec));
                    }

                    continue;
                }

                FloorplanSpec importedSpec = SpecParser.Parse(File.ReadAllText(resolved));
                if (!nextCeiling.AllowsSpec(importedSpec, "Imported spec", "consumer", out string? importCapError))
                {
                    issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, importCapError ?? "Imported capability exceeds consumer ceiling.", Line: import.LineNumber));
                    continue;
                }

                VerifyImportsRecursive(resolved, rootSpecFileName, importedSpec, realWorkspaceRoot, nextCeiling.IntersectWithSpec(importedSpec), visiting, attestationStore, foreignImports, collectDirectForeign: false, issues);
            }
            catch (Exception ex) when (ex is SpecParseException or IOException or UnauthorizedAccessException)
            {
                issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Failed to load imported specification '{import.Path}': {ex.Message}", Line: import.LineNumber));
            }
            finally
            {
                visiting.Remove(resolved);
            }
        }
    }

    private static bool TryResolveConfinedImport(
        string baseDir,
        string realWorkspaceRoot,
        string rootSpecFileName,
        SpecImport import,
        List<VerifyIssue> issues,
        out string resolved)
    {
        resolved = string.Empty;
        string lexical;
        try
        {
            lexical = Path.GetFullPath(Path.Combine(baseDir, import.Path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Invalid import path '{import.Path}': {ex.Message}", Line: import.LineNumber));
            return false;
        }

        if (!SpecDiscovery.IsPathWithinDirectory(lexical, realWorkspaceRoot))
        {
            issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Import path '{import.Path}' resolves outside workspace root '{realWorkspaceRoot}'.", Line: import.LineNumber));
            return false;
        }

        if (!File.Exists(lexical))
        {
            issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Imported specification '{import.Path}' was not found.", Line: import.LineNumber));
            return false;
        }

        string? realPath = ResolveRealPath(lexical);
        if (realPath is null || !SpecDiscovery.IsPathWithinDirectory(realPath, realWorkspaceRoot))
        {
            issues.Add(new VerifyIssue("dependencies", rootSpecFileName, import.Path, $"Import path '{import.Path}' resolves outside workspace root '{realWorkspaceRoot}' via symbolic link.", Line: import.LineNumber));
            return false;
        }

        resolved = realPath;
        return true;
    }

    private const int MaxSymlinkHops = 64;

    internal static string? ResolveRealPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
            {
                return null;
            }

            string current = root;
            var pending = new Stack<string>();
            PushPathSegments(full[root.Length..], pending);
            int hops = 0;

            while (pending.Count > 0)
            {
                string segment = pending.Pop();
                if (segment.Length == 0 || string.Equals(segment, ".", StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(segment, "..", StringComparison.Ordinal))
                {
                    current = Path.GetDirectoryName(current) ?? root;
                    continue;
                }

                string candidate = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(candidate) ? new DirectoryInfo(candidate) : new FileInfo(candidate);
                string? linkTarget = info.LinkTarget;
                if (linkTarget is null)
                {
                    current = candidate;
                    continue;
                }

                if (++hops > MaxSymlinkHops)
                {
                    return null;
                }

                if (Path.IsPathRooted(linkTarget))
                {
                    string? targetRoot = Path.GetPathRoot(linkTarget);
                    current = Path.IsPathFullyQualified(linkTarget) && !string.IsNullOrEmpty(targetRoot)
                        ? targetRoot
                        : (Path.GetPathRoot(current) ?? root);
                    PushPathSegments(linkTarget[(targetRoot?.Length ?? 0)..], pending);
                }
                else
                {
                    PushPathSegments(linkTarget, pending);
                }
            }

            return Path.GetFullPath(current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static void PushPathSegments(string relativePath, Stack<string> pending)
    {
        string[] parts = relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            pending.Push(parts[i]);
        }
    }

    private readonly record struct ImportCeiling(string OwnerName, HashSet<string>? Allowed, HashSet<string> Denied)
    {
        public static ImportCeiling FromSpec(FloorplanSpec spec)
        {
            HashSet<string>? allowed = IsDenyMode(spec)
                ? null
                : new HashSet<string>(spec.Permissions, StringComparer.OrdinalIgnoreCase);
            return new ImportCeiling(spec.Name, allowed, new HashSet<string>(spec.DeniedPermissions, StringComparer.OrdinalIgnoreCase));
        }

        public bool AllowsSpec(FloorplanSpec subject, string subjectLabel, string ceilingKind, out string? error)
        {
            error = null;
            if (IsDenyMode(subject))
            {
                if (Allowed is not null)
                {
                    error = $"{subjectLabel} '{subject.Name}' uses unrestricted 'Deny' permissions and cannot satisfy allowlisted {ceilingKind} '{OwnerName}'.";
                    return false;
                }

                var subjectDenied = new HashSet<string>(subject.DeniedPermissions, StringComparer.OrdinalIgnoreCase);
                foreach (string deniedCap in Denied.OrderBy(static c => c, StringComparer.OrdinalIgnoreCase))
                {
                    if (!subjectDenied.Contains(deniedCap))
                    {
                        error = $"{subjectLabel} '{subject.Name}' does not deny capability '{deniedCap}', which is denied by {ceilingKind} '{OwnerName}'.";
                        return false;
                    }
                }

                return true;
            }

            if (subject.Permissions.Count == 0)
            {
                return true;
            }

            var deniedSet = new HashSet<string>(subject.DeniedPermissions, StringComparer.OrdinalIgnoreCase);
            List<string> effective = [.. subject.Permissions.Where(c => !deniedSet.Contains(c))];
            return AllowsAll(effective, $"{subjectLabel} '{subject.Name}' requires capability", out error, ceilingKind);
        }

        public bool AllowsAll(IReadOnlyList<string> requested, string subjectLabel, out string? error, string ceilingKind = "consumer")
        {
            error = null;
            foreach (string cap in requested)
            {
                if (string.Equals(cap, "pure", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Denied.Contains(cap))
                {
                    error = $"{subjectLabel} '{cap}' is denied by {ceilingKind} '{OwnerName}'.";
                    return false;
                }

                if (Allowed is not null && !Allowed.Contains(cap))
                {
                    error = $"{subjectLabel} '{cap}' is not permitted by {ceilingKind} '{OwnerName}'.";
                    return false;
                }
            }

            return true;
        }

        public bool TryAttenuate(IReadOnlyList<string> allowClause, string subjectLabel, out ImportCeiling next, out string? error)
        {
            if (allowClause.Count == 0)
            {
                next = this;
                error = null;
                return true;
            }

            if (!AllowsAll(allowClause, subjectLabel, out error))
            {
                next = this;
                return false;
            }

            var narrowed = new HashSet<string>(allowClause, StringComparer.OrdinalIgnoreCase);
            next = new ImportCeiling(OwnerName, narrowed, Denied);
            return true;
        }

        public ImportCeiling IntersectWithSpec(FloorplanSpec spec)
        {
            var mergedDenied = new HashSet<string>(Denied, StringComparer.OrdinalIgnoreCase);
            mergedDenied.UnionWith(spec.DeniedPermissions);
            HashSet<string>? mergedAllowed = Allowed;
            if (!IsDenyMode(spec))
            {
                var specAllowed = new HashSet<string>(spec.Permissions, StringComparer.OrdinalIgnoreCase);
                if (mergedAllowed is not null)
                {
                    specAllowed.IntersectWith(mergedAllowed);
                }

                mergedAllowed = specAllowed;
            }

            return new ImportCeiling(spec.Name, mergedAllowed, mergedDenied);
        }

        private static bool IsDenyMode(FloorplanSpec spec)
        {
            return spec.PermissionMode == SpecPermissionMode.Deny
                || (spec.PermissionMode == SpecPermissionMode.Unspecified
                    && spec.Permissions.Count == 0
                    && spec.DeniedPermissions.Count > 0);
        }
    }
}
