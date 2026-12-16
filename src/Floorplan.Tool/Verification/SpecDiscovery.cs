using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Discovers <c>*.cs.md</c> specifications and C# source files on disk while excluding build artifact directories.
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
        string normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }
}
