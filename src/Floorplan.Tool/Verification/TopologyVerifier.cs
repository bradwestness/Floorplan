using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Verifies VerifiedMark Core §9.3 <c>## Topology</c> Mermaid <c>flowchart</c> declarations at the
/// <c>dependencies</c> stage: acyclicity, capability ceilings, and closed-world parity against
/// declared <c>## Imports</c>, project references, and cross-spec invocations.
/// </summary>
internal static class TopologyVerifier
{
    public static void RemoveInvalidTopologies(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        ProjectVerificationPlan plan,
        ProjectGraphNode node,
        CSharpCompilation compilation,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> rejectedSpecPaths,
        List<VerifyIssue> issues,
        string? workspaceRoot = null)
    {
        if (workspaceRoot is not null)
        {
            SequenceBindingVerifier.RemoveInvalidSequences(parsedSpecs, workspaceRoot, coreMap, shellMap, rejectedSpecPaths, issues);
        }

        bool anyTopology = parsedSpecs.Values.Any(static s => s.Topologies.Count > 0);
        if (!anyTopology)
        {
            return;
        }

        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex = BuildSpecIndex(parsedSpecs);
        Dictionary<string, HashSet<string>> codeDependencies = ScopeDiagnosticsHelper.CollectCrossSpecCodeDependencies(compilation, parsedSpecs, coreMap, shellMap);
        var projectDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string depKey in node.DirectDependencyKeys)
        {
            if (plan.NodesByKey.TryGetValue(depKey, out ProjectGraphNode? depNode))
            {
                projectDeps.Add(depNode.AssemblyName);
            }
        }

        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs.ToArray())
        {
            if (spec.Topologies.Count == 0)
            {
                continue;
            }

            int before = issues.Count;
            string specFileName = Path.GetFileName(specPath);
            foreach (SpecTopology topology in spec.Topologies)
            {
                CheckAcyclicity(specFileName, topology, issues);
                CheckCapabilities(specFileName, spec, topology, specIndex, issues);
                CheckClosedWorldParity(specPath, specFileName, spec, topology, specIndex, codeDependencies, projectDeps, issues);
            }

            if (issues.Count > before)
            {
                parsedSpecs.Remove(specPath);
                rejectedSpecPaths.Add(Path.GetFullPath(specPath));
            }
        }
    }

    private static void CheckAcyclicity(string specFileName, SpecTopology topology, List<VerifyIssue> issues)
    {
        var adj = new Dictionary<string, List<SpecTopologyEdge>>(StringComparer.OrdinalIgnoreCase);
        foreach (SpecTopologyEdge edge in topology.Edges)
        {
            if (!adj.TryGetValue(edge.From, out List<SpecTopologyEdge>? list))
            {
                list = [];
                adj[edge.From] = list;
            }

            list.Add(edge);
        }

        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string start in adj.Keys)
        {
            if (state.GetValueOrDefault(start) == 0)
            {
                DetectCycleDfs(start, adj, state, specFileName, issues);
            }
        }
    }

    private static void DetectCycleDfs(
        string current,
        Dictionary<string, List<SpecTopologyEdge>> adj,
        Dictionary<string, int> state,
        string specFileName,
        List<VerifyIssue> issues)
    {
        state[current] = 1;
        if (adj.TryGetValue(current, out List<SpecTopologyEdge>? outgoing))
        {
            foreach (SpecTopologyEdge edge in outgoing)
            {
                int nextState = state.GetValueOrDefault(edge.To);
                if (nextState == 1)
                {
                    issues.Add(new VerifyIssue(
                        "dependencies",
                        specFileName,
                        edge.From,
                        $"Cyclic dependency detected in '## Topology': '{edge.From}' -> '{edge.To}'.",
                        Line: edge.LineNumber));
                }
                else if (nextState == 0)
                {
                    DetectCycleDfs(edge.To, adj, state, specFileName, issues);
                }
            }
        }

        state[current] = 2;
    }

    private static void CheckCapabilities(
        string specFileName,
        FloorplanSpec ownerSpec,
        SpecTopology topology,
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        List<VerifyIssue> issues)
    {
        foreach (SpecTopologyEdge edge in topology.Edges)
        {
            var edgeSpec = new FloorplanSpec(
                $"{edge.From}->{edge.To}",
                string.Empty,
                edge.Capabilities,
                [],
                PermissionMode: SpecPermissionMode.Only);

            if (ownerSpec.PermissionMode != SpecPermissionMode.Unspecified
                && !FederationVerifier.CheckPermissionSubset(ownerSpec, edgeSpec, "Topology edge", "specification", out string? ownerErr))
            {
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    edge.From,
                    ownerErr ?? $"Topology edge '{edge.From} -> {edge.To}' exceeds capability ceiling.",
                    Line: edge.LineNumber));
            }

            if (specIndex.TryGetValue(edge.From, out (string Path, FloorplanSpec Spec) fromEntry)
                && fromEntry.Spec.PermissionMode != SpecPermissionMode.Unspecified
                && !ReferenceEquals(fromEntry.Spec, ownerSpec)
                && !FederationVerifier.CheckPermissionSubset(fromEntry.Spec, edgeSpec, "Topology edge", "source module", out string? fromErr))
            {
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    edge.From,
                    fromErr ?? $"Topology edge '{edge.From} -> {edge.To}' exceeds '{fromEntry.Spec.Name}' capability ceiling.",
                    Line: edge.LineNumber));
            }

            if (specIndex.TryGetValue(edge.To, out (string Path, FloorplanSpec Spec) toEntry)
                && !FederationVerifier.CheckPermissionSubset(edgeSpec, toEntry.Spec, "Target module", "topology edge", out string? toErr))
            {
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    edge.To,
                    toErr ?? $"Target module '{toEntry.Spec.Name}' requires capabilities not granted by topology edge '{edge.From} -> {edge.To}'.",
                    Line: edge.LineNumber));
            }
        }
    }

    private static void CheckClosedWorldParity(
        string ownerSpecPath,
        string specFileName,
        FloorplanSpec ownerSpec,
        SpecTopology topology,
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        Dictionary<string, HashSet<string>> codeDependencies,
        HashSet<string> projectDeps,
        List<VerifyIssue> issues)
    {
        HashSet<string> ownerAliases = GetSpecAliases(ownerSpecPath, ownerSpec);
        Dictionary<string, HashSet<string>> actualDepsBySpec = BuildActualDependencies(ownerSpecPath, ownerSpec, specIndex, codeDependencies, projectDeps);

        // 1. Every declared edge whose source is a known spec must match an actual dependency of that spec.
        foreach (SpecTopologyEdge edge in topology.Edges)
        {
            if (ownerAliases.Contains(edge.From))
            {
                if (!actualDepsBySpec.TryGetValue(ownerSpecPath, out HashSet<string>? allowedTargets)
                    || !allowedTargets.Contains(edge.To))
                {
                    issues.Add(new VerifyIssue(
                        "dependencies",
                        specFileName,
                        edge.To,
                        $"Declared topology edge '{edge.From} -> {edge.To}' does not match any declared import, cross-spec call, or project dependency.",
                        Line: edge.LineNumber));
                }

                continue;
            }

            if (specIndex.TryGetValue(edge.From, out (string Path, FloorplanSpec Spec) fromEntry))
            {
                HashSet<string> fromDeps = BuildActualDependenciesForSingleSpec(fromEntry.Path, fromEntry.Spec, specIndex, codeDependencies, projectDeps);
                if (!fromDeps.Contains(edge.To))
                {
                    issues.Add(new VerifyIssue(
                        "dependencies",
                        specFileName,
                        edge.To,
                        $"Declared topology edge '{edge.From} -> {edge.To}' does not match any declared import, cross-spec call, or project dependency of '{fromEntry.Spec.Name}'.",
                        Line: edge.LineNumber));
                }
            }
        }

        // 2. Every actual dependency of the topology owner (imports + cross-spec calls) must be declared as an edge.
        List<(string Label, HashSet<string> Aliases)> requiredOwnerDeps = CollectRequiredTargets(ownerSpecPath, ownerSpec, specIndex, codeDependencies);
        foreach ((string label, HashSet<string> aliases) in requiredOwnerDeps)
        {
            bool covered = topology.Edges.Any(e => ownerAliases.Contains(e.From) && aliases.Contains(e.To));
            if (!covered)
            {
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    label,
                    $"Undocumented dependency '{ownerSpec.Name} -> {label}' is missing from '## Topology'.",
                    Line: topology.LineNumber));
            }
        }
    }

    private static Dictionary<string, HashSet<string>> BuildActualDependencies(
        string ownerSpecPath,
        FloorplanSpec ownerSpec,
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        Dictionary<string, HashSet<string>> codeDependencies,
        HashSet<string> projectDeps)
    {
        return new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [ownerSpecPath] = BuildActualDependenciesForSingleSpec(ownerSpecPath, ownerSpec, specIndex, codeDependencies, projectDeps),
        };
    }

    private static HashSet<string> BuildActualDependenciesForSingleSpec(
        string specPath,
        FloorplanSpec spec,
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        Dictionary<string, HashSet<string>> codeDependencies,
        HashSet<string> projectDeps)
    {
        var targets = new HashSet<string>(projectDeps, StringComparer.OrdinalIgnoreCase);
        foreach ((_, HashSet<string> aliases) in CollectRequiredTargets(specPath, spec, specIndex, codeDependencies))
        {
            targets.UnionWith(aliases);
        }

        return targets;
    }

    private static List<(string Label, HashSet<string> Aliases)> CollectRequiredTargets(
        string specPath,
        FloorplanSpec spec,
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        Dictionary<string, HashSet<string>> codeDependencies)
    {
        var required = new List<(string Label, HashSet<string> Aliases)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(specPath)) ?? string.Empty;

        foreach (SpecImport import in spec.Imports)
        {
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { import.Path };
            if (!string.IsNullOrWhiteSpace(import.Alias))
            {
                aliases.Add(import.Alias);
            }

            string stem = StripSpecSuffix(Path.GetFileName(import.Path));
            if (stem.Length > 0)
            {
                aliases.Add(stem);
            }

            string candidatePath = string.IsNullOrEmpty(baseDir) ? import.Path : Path.GetFullPath(Path.Combine(baseDir, import.Path));
            seenPaths.Add(candidatePath);
            if (TryFindByFullPath(specIndex, candidatePath, out (string Path, FloorplanSpec Spec) importedEntry))
            {
                aliases.UnionWith(GetSpecAliases(importedEntry.Path, importedEntry.Spec));
            }
            else if (File.Exists(candidatePath))
            {
                FloorplanSpec parsed = SpecParser.ParsePermissionsOnly(File.ReadAllText(candidatePath), stem);
                aliases.UnionWith(GetSpecAliases(candidatePath, parsed));
            }

            required.Add((import.Alias ?? stem, aliases));
        }

        if (codeDependencies.TryGetValue(specPath, out HashSet<string>? calledPaths))
        {
            foreach (string calledPath in calledPaths)
            {
                if (!seenPaths.Add(Path.GetFullPath(calledPath)))
                {
                    continue;
                }

                if (TryFindByFullPath(specIndex, calledPath, out (string Path, FloorplanSpec Spec) calledEntry))
                {
                    required.Add((calledEntry.Spec.Name, GetSpecAliases(calledEntry.Path, calledEntry.Spec)));
                }
            }
        }

        return required;
    }

    private static Dictionary<string, (string Path, FloorplanSpec Spec)> BuildSpecIndex(Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var index = new Dictionary<string, (string Path, FloorplanSpec Spec)>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, FloorplanSpec spec) in parsedSpecs)
        {
            foreach (string alias in GetSpecAliases(path, spec))
            {
                index.TryAdd(alias, (path, spec));
            }
        }

        return index;
    }

    private static bool TryFindByFullPath(
        Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex,
        string fullPath,
        out (string Path, FloorplanSpec Spec) match)
    {
        string normalized = Path.GetFullPath(fullPath);
        foreach ((string Path, FloorplanSpec Spec) entry in specIndex.Values)
        {
            if (string.Equals(Path.GetFullPath(entry.Path), normalized, StringComparison.OrdinalIgnoreCase))
            {
                match = entry;
                return true;
            }
        }

        match = default;
        return false;
    }

    private static HashSet<string> GetSpecAliases(string specPath, FloorplanSpec spec)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(spec.Name))
        {
            aliases.Add(spec.Name);
            int slash = spec.Name.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < spec.Name.Length)
            {
                aliases.Add(spec.Name[(slash + 1)..]);
            }
        }

        string fileName = Path.GetFileName(specPath);
        if (!string.IsNullOrEmpty(fileName))
        {
            aliases.Add(fileName);
            string stem = StripSpecSuffix(fileName);
            if (stem.Length > 0)
            {
                aliases.Add(stem);
            }
        }

        return aliases;
    }

    private static string StripSpecSuffix(string fileName)
    {
        int dotVmd = fileName.IndexOf(".v.md", StringComparison.OrdinalIgnoreCase);
        if (dotVmd <= 0)
        {
            return fileName;
        }

        string withoutVmd = fileName[..dotVmd];
        int lastDot = withoutVmd.LastIndexOf('.');
        return lastDot > 0 ? withoutVmd[..lastDot] : withoutVmd;
    }
}
