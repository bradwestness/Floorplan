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
    public static async Task RunAsync(CSharpCompilation compilation, List<VerifyIssue> issues)
    {
        ImmutableArray<DiagnosticAnalyzer> analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new FloorplanCapabilityAnalyzer(),
            new FloorplanBoundaryAnalyzer());

        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers(analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);

        foreach (Diagnostic diagnostic in diagnostics)
        {
            string file = Path.GetFileName(diagnostic.Location.SourceTree?.FilePath ?? string.Empty);
            issues.Add(new VerifyIssue(
                "analyzer",
                file,
                diagnostic.Id,
                diagnostic.GetMessage(CultureInfo.InvariantCulture)));
        }
    }
}
