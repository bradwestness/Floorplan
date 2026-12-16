using System.Collections.Immutable;
using System.Globalization;
using Floorplan.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Executes Floorplan's Roslyn capability, boundary, shell-permission, and endpoint-security analyzers
/// (<c>FP0002</c>–<c>FP0006</c>) over an in-memory compilation.
/// </summary>
internal static class BoundaryCheckRunner
{
    public static async Task<HashSet<string>> RunAsync(
        CSharpCompilation compilation,
        List<VerifyIssue> issues,
        IReadOnlySet<string>? allowedSourcePaths = null,
        IReadOnlyList<string>? specFiles = null,
        IReadOnlySet<string>? targetSpecFileNames = null)
    {
        ImmutableArray<DiagnosticAnalyzer> analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new FloorplanCapabilityAnalyzer(),
            new FloorplanBoundaryAnalyzer(),
            new FloorplanPermissionsAnalyzer(),
            new FloorplanEndpointAnalyzer());

        ImmutableArray<AdditionalText> additionalTexts = WorkspaceGuardGenerator.CreateAdditionalTexts(specFiles);
        var analyzerOptions = new AnalyzerOptions(additionalTexts);

        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers(analyzers, analyzerOptions)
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

            string message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
            bool matchesTargetSpec = string.Equals(diagnostic.Id, "FP0006", StringComparison.Ordinal)
                && targetSpecFileNames is { Count: > 0 }
                && targetSpecFileNames.Any(name => message.Contains(name, StringComparison.OrdinalIgnoreCase));

            if (allowedSourcePaths is not null && !allowedSourcePaths.Contains(sourcePath) && !matchesTargetSpec)
            {
                continue;
            }

            string file = Path.GetFileName(sourcePath);
            issues.Add(new VerifyIssue(
                "analyzer",
                file,
                diagnostic.Id,
                message));
        }

        return violatedTrees;
    }
}
