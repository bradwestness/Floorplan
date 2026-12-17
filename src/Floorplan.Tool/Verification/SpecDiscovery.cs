using System.Diagnostics.CodeAnalysis;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Represents a single compilation root (typically a <c>*.csproj</c> directory) and the
/// <c>*.cs.v.md</c> specifications verified within that compilation.
/// </summary>
internal readonly record struct VerificationScope(
    string CompilationRoot,
    IReadOnlyList<string> SpecFiles,
    bool IsScopedSubset,
    string? ScopedTargetDirectory = null);

/// <summary>
/// Discovers <c>*.cs.v.md</c> specifications and C# source files on disk while excluding build artifact
/// directories, template packs, and nested project boundaries.
/// </summary>
internal static class SpecDiscovery
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        ".git",
        ".vs",
        ".floorplan-cache",
        "node_modules",
        "TestResults",
    };

    public static List<string> DiscoverSpecFiles(string rootDir)
    {
        return WalkFiles(rootDir, "*.cs.v.md", stopAtNestedProjects: false);
    }

    public static List<string> DiscoverCSharpFiles(string rootDir)
    {
        return WalkFiles(rootDir, "*.cs", stopAtNestedProjects: false);
    }

    public static List<string> DiscoverProjectFiles(string compilationRoot, string pattern)
    {
        return WalkFiles(compilationRoot, pattern, stopAtNestedProjects: true);
    }

    public static bool HasEligibleSpecs(string fullTarget)
    {
        if (File.Exists(fullTarget))
        {
            return fullTarget.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase);
        }

        return Directory.Exists(fullTarget)
            && DiscoverSpecFiles(fullTarget).Count > 0;
    }

    public static bool TryResolveTargets(
        string fullTarget,
        string rawTargetPath,
        [NotNullWhen(true)] out List<VerificationScope>? scopes,
        out VerifyReport? discoveryError)
    {
        if (File.Exists(fullTarget))
        {
            if (!fullTarget.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            {
                scopes = null;
                discoveryError = new VerifyReport(
                    false,
                    0,
                    0,
                    0,
                    [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"Single-file verification target must be a *.cs.v.md specification: {fullTarget}")]);
                return false;
            }

            string compilationRoot = ResolveCompilationRootForFile(fullTarget);
            scopes = [new VerificationScope(compilationRoot, [fullTarget], IsScopedSubset: true)];
            discoveryError = null;
            return true;
        }

        if (!Directory.Exists(fullTarget))
        {
            scopes = null;
            discoveryError = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"Path not found: {fullTarget}")]);
            return false;
        }

        List<string> discovered = DiscoverSpecFiles(fullTarget);
        if (discovered.Count == 0)
        {
            scopes = null;
            discoveryError = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"No *.cs.v.md specifications found under '{fullTarget}'.")]);
            return false;
        }

        scopes = GroupSpecsByProjectRoot(fullTarget, discovered);
        discoveryError = null;
        return true;
    }

    public static string ResolveCompilationRootForFile(string fullFilePath)
    {
        string? dir = Path.GetDirectoryName(fullFilePath);
        if (string.IsNullOrEmpty(dir))
        {
            return Directory.GetCurrentDirectory();
        }

        return TryFindEnclosingProjectRoot(fullFilePath) ?? dir;
    }

    public static List<string> CollectGuardSpecFiles(
        string compilationRoot,
        Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var result = new List<string>();
        foreach (string path in DiscoverProjectFiles(compilationRoot, "*.cs.v.md"))
        {
            if (parsedSpecs.ContainsKey(path) || CanParseSiblingSpec(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    public static Dictionary<string, FloorplanSpec> ParseAllSpecs(IReadOnlyList<string> specFiles, List<VerifyIssue> issues)
    {
        var specs = new Dictionary<string, FloorplanSpec>(PathComparer);
        foreach (string file in specFiles)
        {
            try
            {
                specs[file] = SpecParser.Parse(File.ReadAllText(file));
            }
            catch (SpecParseException ex)
            {
                issues.Add(new VerifyIssue("parse", Path.GetFileName(file), file, ex.Message, Line: ex.LineNumber));
            }
        }

        return specs;
    }

    private static List<VerificationScope> GroupSpecsByProjectRoot(string fullTarget, List<string> discovered)
    {
        string normalizedTarget = NormalizeDirectory(fullTarget);
        var grouped = new Dictionary<string, List<string>>(PathComparer);

        foreach (string specPath in discovered)
        {
            string root = NormalizeDirectory(TryFindEnclosingProjectRoot(specPath) ?? normalizedTarget);
            if (!grouped.TryGetValue(root, out List<string>? list))
            {
                list = [];
                grouped[root] = list;
            }

            list.Add(specPath);
        }

        var scopes = new List<VerificationScope>(grouped.Count);
        foreach (string root in grouped.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            List<string> groupSpecs = grouped[root];
            groupSpecs.Sort(StringComparer.Ordinal);
            bool isScopedSubset = IsStrictAncestor(root, normalizedTarget);
            scopes.Add(new VerificationScope(
                root,
                groupSpecs,
                isScopedSubset,
                ScopedTargetDirectory: isScopedSubset ? normalizedTarget : null));
        }

        return scopes;
    }

    private static string? TryFindEnclosingProjectRoot(string fullFilePath)
    {
        string? dir = Path.GetDirectoryName(fullFilePath);
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }

        string current = dir;
        while (true)
        {
            if (HasProjectFile(current))
            {
                return current;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                return null;
            }

            current = parent;
        }
    }

    private static List<string> WalkFiles(string rootDir, string pattern, bool stopAtNestedProjects)
    {
        var results = new List<string>();
        string normalizedRoot = NormalizeDirectory(rootDir);
        var pending = new Stack<string>();
        pending.Push(normalizedRoot);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string file in SafeEnumerateFiles(current, pattern))
            {
                if (!IsBuildArtifactRelativePath(normalizedRoot, file))
                {
                    results.Add(file);
                }
            }

            foreach (string child in SafeEnumerateDirectories(current))
            {
                string name = Path.GetFileName(child);
                if (IsReparsePoint(child) || SkippedDirectoryNames.Contains(name) || IsTemplateDirectory(child))
                {
                    continue;
                }

                if (stopAtNestedProjects
                    && !PathComparer.Equals(NormalizeDirectory(child), normalizedRoot)
                    && HasProjectFile(child))
                {
                    continue;
                }

                pending.Push(child);
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static string[] SafeEnumerateFiles(string directory, string pattern)
    {
        try
        {
            return Directory.GetFiles(directory, pattern, SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private static string[] SafeEnumerateDirectories(string directory)
    {
        try
        {
            return Directory.GetDirectories(directory, "*", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    private static bool HasProjectFile(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static bool IsTemplateDirectory(string directory)
    {
        return Directory.Exists(Path.Combine(directory, ".template.config"));
    }

    public static bool IsPathWithinDirectory(string candidatePath, string directory)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        string relative = Path.GetRelativePath(NormalizeDirectory(directory), Path.GetFullPath(candidatePath));
        return !EscapesDirectory(relative) && !Path.IsPathRooted(relative);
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

    private static bool IsStrictAncestor(string ancestorDir, string childDir)
    {
        string relative = Path.GetRelativePath(ancestorDir, childDir);
        return !string.Equals(relative, ".", StringComparison.Ordinal)
            && !EscapesDirectory(relative)
            && !Path.IsPathRooted(relative);
    }

    private static bool EscapesDirectory(string relativePath)
    {
        return string.Equals(relativePath, "..", StringComparison.Ordinal)
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static string NormalizeDirectory(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool CanParseSiblingSpec(string path)
    {
        try
        {
            _ = SpecParser.Parse(File.ReadAllText(path));
            return true;
        }
        catch (Exception ex) when (ex is SpecParseException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsBuildArtifactRelativePath(string rootDir, string filePath)
    {
        string relative = Path.GetRelativePath(rootDir, filePath).Replace('\\', '/').ToLowerInvariant();
        return SpecSyntaxRules.IsBuildArtifactPath("/" + relative);
    }
}
