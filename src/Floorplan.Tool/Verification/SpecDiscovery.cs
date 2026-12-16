using System.Diagnostics.CodeAnalysis;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Discovers <c>*.cs.v.md</c> specifications and C# source files on disk while excluding build artifact directories.
/// </summary>
internal static class SpecDiscovery
{
    public static List<string> DiscoverFiles(string rootDir, string pattern)
    {
        return Directory
            .EnumerateFiles(rootDir, pattern, SearchOption.AllDirectories)
            .Where(static path => !IsBuildArtifactPath(path))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToList();
    }

    public static bool HasEligibleSpecs(string fullTarget)
    {
        if (File.Exists(fullTarget))
        {
            return fullTarget.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase);
        }

        return Directory.Exists(fullTarget)
            && DiscoverFiles(fullTarget, "*.cs.v.md").Count > 0;
    }

    public static bool TryResolveTarget(
        string fullTarget,
        string rawTargetPath,
        [NotNullWhen(true)] out string? compilationRoot,
        [NotNullWhen(true)] out List<string>? specFiles,
        out bool isSingleFile,
        out VerifyReport? discoveryError)
    {
        if (File.Exists(fullTarget))
        {
            if (!fullTarget.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            {
                compilationRoot = null;
                specFiles = null;
                isSingleFile = false;
                discoveryError = new VerifyReport(
                    false,
                    0,
                    0,
                    0,
                    [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"Single-file verification target must be a *.cs.v.md specification: {fullTarget}")]);
                return false;
            }

            compilationRoot = ResolveCompilationRootForFile(fullTarget);
            specFiles = [fullTarget];
            isSingleFile = true;
            discoveryError = null;
            return true;
        }

        if (!Directory.Exists(fullTarget))
        {
            compilationRoot = null;
            specFiles = null;
            isSingleFile = false;
            discoveryError = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"Path not found: {fullTarget}")]);
            return false;
        }

        List<string> discovered = DiscoverFiles(fullTarget, "*.cs.v.md");
        if (discovered.Count == 0)
        {
            compilationRoot = null;
            specFiles = null;
            isSingleFile = false;
            discoveryError = new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", rawTargetPath, rawTargetPath, $"No *.cs.v.md specifications found under '{fullTarget}'.")]);
            return false;
        }

        compilationRoot = fullTarget;
        specFiles = discovered;
        isSingleFile = false;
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

        string current = dir;
        while (true)
        {
            try
            {
                if (Directory.EnumerateFiles(current, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                {
                    return current;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return dir;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        return dir;
    }

    public static List<string> CollectGuardSpecFiles(
        string compilationRoot,
        Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var result = new List<string>();
        foreach (string path in DiscoverFiles(compilationRoot, "*.cs.v.md"))
        {
            if (parsedSpecs.ContainsKey(path) || CanParseSiblingSpec(path))
            {
                result.Add(path);
            }
        }

        return result;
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

    public static Dictionary<string, FloorplanSpec> ParseAllSpecs(List<string> specFiles, List<VerifyIssue> issues)
    {
        var specs = new Dictionary<string, FloorplanSpec>(StringComparer.Ordinal);
        foreach (string file in specFiles)
        {
            try
            {
                specs[file] = SpecParser.Parse(File.ReadAllText(file));
            }
            catch (SpecParseException ex)
            {
                issues.Add(new VerifyIssue("parse", Path.GetFileName(file), file, ex.Message));
            }
        }

        return specs;
    }

    private static bool IsBuildArtifactPath(string path)
    {
        return SpecSyntaxRules.IsBuildArtifactPath(path.Replace('\\', '/').ToLowerInvariant());
    }
}
