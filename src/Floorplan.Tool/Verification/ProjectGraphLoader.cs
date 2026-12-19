using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Represents a single .NET project (or loose compilation root) in a verification dependency graph.
/// </summary>
internal sealed record ProjectGraphNode(
    string NodeKey,
    string CompilationRoot,
    string? ProjectFilePath,
    string AssemblyName,
    bool IsHostProvided,
    IReadOnlyList<string> DirectDependencyKeys,
    VerificationScope? Scope);

/// <summary>
/// Topologically ordered verification plan across one or more <c>&lt;ProjectReference&gt;</c>-linked projects,
/// maintaining cached in-memory Roslyn compilations and propagating upstream boundary violations so
/// downstream projects receive transitive <see cref="CompilationReference"/> metadata without MSBuild overhead.
/// </summary>
internal sealed class ProjectVerificationPlan(
    IReadOnlyList<ProjectGraphNode> orderedProjects,
    IReadOnlyDictionary<string, ProjectGraphNode> nodesByKey,
    StringComparer pathComparer)
{
    private readonly Dictionary<string, CSharpCompilation> _compiledByKey = new(pathComparer);
    private readonly HashSet<string> _violatedKeys = new(pathComparer);

    public IReadOnlyList<ProjectGraphNode> OrderedProjects { get; } = orderedProjects;

    public IReadOnlyDictionary<string, ProjectGraphNode> NodesByKey { get; } = nodesByKey;

    public void MarkViolated(ProjectGraphNode node, bool hasViolation = true)
    {
        if (hasViolation)
        {
            _violatedKeys.Add(node.NodeKey);
        }
    }

    public bool HasViolatedDependency(ProjectGraphNode node)
    {
        foreach (string depKey in node.DirectDependencyKeys)
        {
            if (_violatedKeys.Contains(depKey))
            {
                return true;
            }
        }

        return false;
    }

    public CSharpCompilation CompileNode(
        ProjectGraphNode node,
        List<string> sourceFiles,
        IReadOnlyList<string> guardSpecFiles,
        List<VerifyIssue>? generatorIssues)
    {
        List<MetadataReference> projectReferences = ProjectGraphLoader.CollectTransitiveProjectReferences(
            node,
            NodesByKey,
            _compiledByKey);
        CSharpCompilation compilation = WorkspaceLoader.BuildCompilation(
            sourceFiles,
            guardSpecFiles,
            generatorIssues,
            node.AssemblyName,
            projectReferences,
            node.CompilationRoot);
        _compiledByKey[node.NodeKey] = compilation;
        return compilation;
    }
}

/// <summary>
/// Parses <c>*.csproj</c> <c>&lt;ProjectReference&gt;</c> edges safely via <see cref="XmlReader"/>
/// (<see cref="DtdProcessing.Prohibit"/>, zero MSBuild startup overhead) and produces a deterministic
/// topological verification order.
/// </summary>
internal static class ProjectGraphLoader
{
    private const string DefaultAssemblyName = "FloorplanVerifiedCore";

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static ProjectVerificationPlan? BuildPlan(
        IReadOnlyList<VerificationScope> scopes,
        List<VerifyIssue> issues)
    {
        var scopeByKey = new Dictionary<string, VerificationScope>(PathComparer);
        var pending = new Queue<(string NodeKey, string Root, string? ProjectFile)>();
        var parsedCache = new Dictionary<string, ParsedProjectMetadata>(PathComparer);

        foreach (VerificationScope scope in scopes)
        {
            string root = NormalizePath(scope.CompilationRoot);
            if (!TryFindSingleProjectFile(root, issues, out string? projectFile))
            {
                return null;
            }

            string nodeKey = projectFile ?? root;
            scopeByKey[nodeKey] = scope;
            pending.Enqueue((nodeKey, root, projectFile));
        }

        var nodes = new Dictionary<string, ProjectGraphNode>(PathComparer);
        int looseRootIndex = 0;
        while (pending.Count > 0)
        {
            (string nodeKey, string root, string? projectFile) = pending.Dequeue();
            if (nodes.ContainsKey(nodeKey))
            {
                continue;
            }

            if (!TryLoadProjectNode(nodeKey, root, projectFile, scopeByKey, parsedCache, pending, issues, ref looseRootIndex, out ProjectGraphNode? node)
                || node is null)
            {
                return null;
            }

            nodes[nodeKey] = node;
        }

        if (!ValidateAssemblyNames(nodes, issues))
        {
            return null;
        }

        return TopologicalSort(nodes, issues);
    }

    public static List<MetadataReference> CollectTransitiveProjectReferences(
        ProjectGraphNode node,
        IReadOnlyDictionary<string, ProjectGraphNode> nodesByKey,
        IReadOnlyDictionary<string, CSharpCompilation> compiledByKey)
    {
        var visited = new HashSet<string>(PathComparer);
        var orderedKeys = new List<string>();
        CollectTransitiveKeys(node, nodesByKey, visited, orderedKeys);

        var references = new List<MetadataReference>(orderedKeys.Count);
        foreach (string depKey in orderedKeys)
        {
            if (nodesByKey.TryGetValue(depKey, out ProjectGraphNode? depNode)
                && !depNode.IsHostProvided
                && compiledByKey.TryGetValue(depKey, out CSharpCompilation? depCompilation))
            {
                references.Add(depCompilation.ToMetadataReference());
            }
        }

        return references;
    }

    private static void CollectTransitiveKeys(
        ProjectGraphNode current,
        IReadOnlyDictionary<string, ProjectGraphNode> nodesByKey,
        HashSet<string> visited,
        List<string> orderedKeys)
    {
        foreach (string depKey in current.DirectDependencyKeys)
        {
            if (!visited.Add(depKey))
            {
                continue;
            }

            if (nodesByKey.TryGetValue(depKey, out ProjectGraphNode? depNode))
            {
                CollectTransitiveKeys(depNode, nodesByKey, visited, orderedKeys);
            }

            orderedKeys.Add(depKey);
        }
    }

    private static bool TryLoadProjectNode(
        string nodeKey,
        string root,
        string? projectFile,
        Dictionary<string, VerificationScope> scopeByKey,
        Dictionary<string, ParsedProjectMetadata> parsedCache,
        Queue<(string NodeKey, string Root, string? ProjectFile)> pending,
        List<VerifyIssue> issues,
        ref int looseRootIndex,
        out ProjectGraphNode? node)
    {
        VerificationScope? scope = scopeByKey.TryGetValue(nodeKey, out VerificationScope foundScope)
            ? foundScope
            : null;
        if (projectFile is null)
        {
            looseRootIndex++;
            string looseName = looseRootIndex == 1 ? DefaultAssemblyName : $"{DefaultAssemblyName}_{looseRootIndex}";
            node = new ProjectGraphNode(nodeKey, root, null, looseName, false, [], scope);
            return true;
        }

        if (!TryGetParsedMetadata(projectFile, parsedCache, issues, out ParsedProjectMetadata? metadata)
            || metadata is null)
        {
            node = null;
            return false;
        }

        bool isHostProvided = IsVerifiedHostRuntimeProject(root, metadata.AssemblyName);
        List<string> directDeps = ResolveDirectDependencies(nodeKey, metadata, scopeByKey, parsedCache, pending);
        node = new ProjectGraphNode(nodeKey, root, projectFile, metadata.AssemblyName, isHostProvided, directDeps, scope);
        return true;
    }

    private static List<string> ResolveDirectDependencies(
        string currentNodeKey,
        ParsedProjectMetadata metadata,
        Dictionary<string, VerificationScope> scopeByKey,
        Dictionary<string, ParsedProjectMetadata> parsedCache,
        Queue<(string NodeKey, string Root, string? ProjectFile)> pending)
    {
        var seen = new HashSet<string>(PathComparer);
        var deps = new List<string>();
        foreach (string depProjectFile in metadata.CompileTimeProjectReferences)
        {
            string depKey = NormalizePath(depProjectFile);
            if (PathComparer.Equals(depKey, currentNodeKey))
            {
                continue;
            }

            string? depDir = Path.GetDirectoryName(depKey);
            if (string.IsNullOrEmpty(depDir) || IsReparsePoint(depDir))
            {
                continue;
            }

            string depRoot = NormalizePath(depDir);
            string depAssembly = PeekAssemblyName(depKey, parsedCache);
            bool depIsHost = IsVerifiedHostRuntimeProject(depRoot, depAssembly);
            if (depIsHost && !scopeByKey.ContainsKey(depKey))
            {
                continue;
            }

            if (seen.Add(depKey))
            {
                deps.Add(depKey);
                pending.Enqueue((depKey, depRoot, depKey));
            }
        }

        deps.Sort(StringComparer.Ordinal);
        return deps;
    }

    private static bool ValidateAssemblyNames(Dictionary<string, ProjectGraphNode> nodes, List<VerifyIssue> issues)
    {
        var seenByName = new Dictionary<string, ProjectGraphNode>(StringComparer.OrdinalIgnoreCase);
        bool valid = true;

        foreach (ProjectGraphNode node in nodes.Values.OrderBy(static n => n.NodeKey, StringComparer.Ordinal))
        {
            if (!node.IsHostProvided && IsReservedAssemblyName(node.AssemblyName))
            {
                issues.Add(new VerifyIssue(
                    "discover",
                    Path.GetFileName(node.ProjectFilePath ?? node.CompilationRoot),
                    node.AssemblyName,
                    $"Project '{node.ProjectFilePath ?? node.CompilationRoot}' uses reserved runtime assembly name '{node.AssemblyName}', which collides with BCL/Floorplan host assemblies."));
                valid = false;
                continue;
            }

            if (seenByName.TryGetValue(node.AssemblyName, out ProjectGraphNode? existing))
            {
                issues.Add(new VerifyIssue(
                    "discover",
                    "(project-graph)",
                    node.AssemblyName,
                    $"Duplicate <AssemblyName> '{node.AssemblyName}' detected across projects '{existing.ProjectFilePath ?? existing.CompilationRoot}' and '{node.ProjectFilePath ?? node.CompilationRoot}'."));
                valid = false;
                continue;
            }

            seenByName[node.AssemblyName] = node;
        }

        return valid;
    }

    private static ProjectVerificationPlan? TopologicalSort(
        Dictionary<string, ProjectGraphNode> nodes,
        List<VerifyIssue> issues)
    {
        var inDegree = new Dictionary<string, int>(PathComparer);
        var dependents = new Dictionary<string, List<string>>(PathComparer);
        foreach (ProjectGraphNode node in nodes.Values)
        {
            inDegree[node.NodeKey] = 0;
            dependents[node.NodeKey] = [];
        }

        foreach (ProjectGraphNode node in nodes.Values)
        {
            foreach (string depKey in node.DirectDependencyKeys)
            {
                if (nodes.ContainsKey(depKey))
                {
                    inDegree[node.NodeKey]++;
                    dependents[depKey].Add(node.NodeKey);
                }
            }
        }

        var ready = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((string key, int deg) in inDegree)
        {
            if (deg == 0)
            {
                ready.Add(key);
            }
        }

        var ordered = new List<ProjectGraphNode>(nodes.Count);
        while (ready.Count > 0)
        {
            string? current = ready.Min;
            if (current is null)
            {
                break;
            }

            ready.Remove(current);
            ordered.Add(nodes[current]);

            foreach (string dependent in dependents[current])
            {
                inDegree[dependent]--;
                if (inDegree[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        if (ProjectGraphRules.HasDependencyCycle(nodes.Count, ordered.Count))
        {
            List<string> cycleProjects = inDegree
                .Where(static kv => kv.Value > 0)
                .Select(kv => nodes[kv.Key].AssemblyName)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToList();
            issues.Add(new VerifyIssue(
                "discover",
                "(project-graph)",
                "(project-graph)",
                $"Circular <ProjectReference> dependency detected among projects: {string.Join(", ", cycleProjects)}."));
            return null;
        }

        return new ProjectVerificationPlan(ordered, nodes, PathComparer);
    }

    private static bool TryGetParsedMetadata(
        string projectFile,
        Dictionary<string, ParsedProjectMetadata> cache,
        List<VerifyIssue>? issues,
        out ParsedProjectMetadata? metadata)
    {
        string key = NormalizePath(projectFile);
        if (cache.TryGetValue(key, out metadata))
        {
            return true;
        }

        XDocument document;
        try
        {
            using FileStream stream = File.OpenRead(key);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = XmlReader.Create(stream, settings);
            document = XDocument.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            issues?.Add(new VerifyIssue(
                "discover",
                Path.GetFileName(key),
                key,
                $"Failed to parse project file '{key}': {ex.Message}"));
            metadata = null;
            return false;
        }

        string projectRoot = NormalizePath(Path.GetDirectoryName(key) ?? Directory.GetCurrentDirectory());
        metadata = ProjectXmlParser.Parse(document, key, projectRoot, PathComparer);
        cache[key] = metadata;
        return true;
    }

    private static string PeekAssemblyName(string projectFile, Dictionary<string, ParsedProjectMetadata> cache)
    {
        if (TryGetParsedMetadata(projectFile, cache, issues: null, out ParsedProjectMetadata? metadata) && metadata is not null)
        {
            return metadata.AssemblyName;
        }

        return Path.GetFileNameWithoutExtension(projectFile);
    }

    private static bool IsVerifiedHostRuntimeProject(string projectRoot, string assemblyName)
    {
        string normalized = assemblyName.ToLowerInvariant();
        if (!ProjectGraphRules.IsHostProvidedAssembly(normalized))
        {
            return false;
        }

        return normalized switch
        {
            "floorplan" => File.Exists(Path.Combine(projectRoot, "Attributes.cs")),
            "floorplan.analyzers" => File.Exists(Path.Combine(projectRoot, "FloorplanBoundaryAnalyzer.cs")),
            "floorplan.tool" => File.Exists(Path.Combine(projectRoot, "CliRoutingRules.g.cs")),
            _ => false,
        };
    }

    private static bool IsReservedAssemblyName(string assemblyName)
    {
        string normalized = assemblyName.ToLowerInvariant();
        return ProjectGraphRules.IsHostProvidedAssembly(normalized)
            || string.Equals(normalized, "system", StringComparison.Ordinal)
            || normalized.StartsWith("system.", StringComparison.Ordinal)
            || string.Equals(normalized, "microsoft", StringComparison.Ordinal)
            || normalized.StartsWith("microsoft.", StringComparison.Ordinal)
            || string.Equals(normalized, "netstandard", StringComparison.Ordinal)
            || string.Equals(normalized, "mscorlib", StringComparison.Ordinal);
    }

    private static bool TryFindSingleProjectFile(string directory, List<VerifyIssue> issues, out string? projectFile)
    {
        string[] projects;
        try
        {
            projects = Directory.GetFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            projectFile = null;
            return true;
        }

        Array.Sort(projects, StringComparer.Ordinal);
        if (projects.Length > 1)
        {
            string names = string.Join(", ", projects.Select(Path.GetFileName));
            issues.Add(new VerifyIssue(
                "discover",
                "(project-graph)",
                directory,
                $"Multiple *.csproj files found in '{directory}' ({names}); place each verified project in its own directory."));
            projectFile = null;
            return false;
        }

        projectFile = projects.Length == 1 ? NormalizePath(projects[0]) : null;
        return true;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    private static string NormalizePath(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
