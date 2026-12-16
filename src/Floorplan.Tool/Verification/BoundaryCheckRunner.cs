using System.Collections.Immutable;
using System.Globalization;
using Floorplan.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Executes Floorplan's Roslyn capability and boundary analyzers (<c>FP0002</c>–<c>FP0004</c>)
/// over an in-memory compilation.
/// </summary>
internal static class BoundaryCheckRunner
{
    public static async Task<HashSet<string>> RunAsync(
        CSharpCompilation compilation,
        List<VerifyIssue> issues,
        IReadOnlySet<string>? allowedSourcePaths = null)
    {
        ImmutableArray<DiagnosticAnalyzer> analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new FloorplanCapabilityAnalyzer(),
            new FloorplanBoundaryAnalyzer());

        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers(analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);

        var violatedTrees = new HashSet<string>(StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in diagnostics)
        {
            string sourcePath = diagnostic.Location.SourceTree?.FilePath ?? string.Empty;
            if (!string.IsNullOrEmpty(sourcePath))
            {
                violatedTrees.Add(sourcePath);
            }

            if (allowedSourcePaths is not null && !allowedSourcePaths.Contains(sourcePath))
            {
                continue;
            }

            string file = Path.GetFileName(sourcePath);
            issues.Add(new VerifyIssue(
                "analyzer",
                file,
                diagnostic.Id,
                diagnostic.GetMessage(CultureInfo.InvariantCulture)));
        }

        return violatedTrees;
    }
}
