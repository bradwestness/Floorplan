using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Scope-level file collection, generator diagnostic filtering, and unmatched-function reporting
/// shared by <see cref="CoreProofRunner"/>.
/// </summary>
internal static class ScopeDiagnosticsHelper
{
    public static HashSet<string> CollectSpecFileNames(Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string specPath in parsedSpecs.Keys)
        {
            string fileName = Path.GetFileName(specPath);
            if (!string.IsNullOrEmpty(fileName))
            {
                names.Add(fileName);
            }
        }

        return names;
    }

    public static HashSet<string> CollectTargetTreePaths(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        string? scopedTargetDirectory)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (string specPath in parsedSpecs.Keys)
        {
            if (coreMap.TryGetValue(specPath, out CoreBinding? core))
            {
                foreach (SyntaxReference syntaxRef in core.Type.DeclaringSyntaxReferences)
                {
                    paths.Add(syntaxRef.SyntaxTree.FilePath);
                }
            }

            if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shellTypes))
            {
                foreach (INamedTypeSymbol shellType in shellTypes)
                {
                    foreach (SyntaxReference syntaxRef in shellType.DeclaringSyntaxReferences)
                    {
                        paths.Add(syntaxRef.SyntaxTree.FilePath);
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(scopedTargetDirectory))
        {
            foreach (SyntaxTree tree in compilation.SyntaxTrees)
            {
                if (!string.IsNullOrWhiteSpace(tree.FilePath)
                    && SpecDiscovery.IsPathWithinDirectory(tree.FilePath, scopedTargetDirectory))
                {
                    paths.Add(tree.FilePath);
                }
            }
        }

        return paths;
    }

    public static void AddRelevantGeneratorIssues(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        bool isSingleFile,
        List<VerifyIssue> generatorIssues,
        List<VerifyIssue> targetIssues)
    {
        if (generatorIssues.Count == 0)
        {
            return;
        }

        HashSet<string> targetNames = CollectSpecFileNames(parsedSpecs);
        foreach (VerifyIssue issue in generatorIssues)
        {
            bool matchesTarget = targetNames.Contains(issue.Spec)
                || (string.Equals(issue.Spec, "<generator>", StringComparison.Ordinal)
                    && (!isSingleFile || targetNames.Any(n => issue.Message.Contains(n, StringComparison.OrdinalIgnoreCase))));
            if (matchesTarget)
            {
                targetIssues.Add(issue);
            }
        }
    }

    public static void ReportUnmatchedFunctions(
        string fullTarget,
        int specsChecked,
        HashSet<string> declaredFunctions,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        List<VerifyIssue> issues)
    {
        if (functionFilter is not { Count: > 0 } || matchedFunctions is null || specsChecked == 0)
        {
            return;
        }

        string targetLabel = Path.GetFileName(Path.TrimEndingDirectorySeparator(fullTarget));
        foreach (string requested in functionFilter.OrderBy(static n => n, StringComparer.Ordinal))
        {
            if (matchedFunctions.Contains(requested))
            {
                continue;
            }

            if (declaredFunctions.Contains(requested))
            {
                if (issues.Count == 0)
                {
                    issues.Add(new VerifyIssue(
                        "binding",
                        targetLabel,
                        requested,
                        $"Function '{requested}' is declared in an interface, test, or unbound spec and has no pure [FloorplanSpec] implementation to prove."));
                }
            }
            else
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    targetLabel,
                    requested,
                    $"Function '{requested}' was not found in the target specification(s)."));
            }
        }
    }
}
