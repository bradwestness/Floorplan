using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Coordinates workspace loading, boundary analysis, Z3 contract proving, and concrete example execution.
/// </summary>
internal static class CoreProofRunner
{
    public static async Task<VerifyReport> VerifyDirectoryAsync(
        string targetPath,
        Z3Solver solver,
        bool forceOverflowCheck = false)
    {
        string fullRoot = Path.GetFullPath(targetPath);
        if (!Directory.Exists(fullRoot))
        {
            return new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", targetPath, targetPath, $"Directory not found: {fullRoot}")]);
        }

        List<string> specFiles = SpecDiscovery.DiscoverFiles(fullRoot, "*.cs.md");
        if (specFiles.Count == 0)
        {
            return new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", targetPath, targetPath, $"No *.cs.md specifications found under '{fullRoot}'.")]);
        }

        var issues = new List<VerifyIssue>();
        Dictionary<string, FloorplanSpec> parsedSpecs = SpecDiscovery.ParseAllSpecs(specFiles, issues);
        List<string> sourceFiles = SpecDiscovery.DiscoverFiles(fullRoot, "*.cs");
        CSharpCompilation compilation = WorkspaceLoader.BuildCompilation(sourceFiles, [.. parsedSpecs.Keys], issues);

        await BoundaryCheckRunner.RunAsync(compilation, issues).ConfigureAwait(false);

        int proved = 0;
        int cached = 0;
        int exampleRows = 0;
        int stateMachinesVerified = 0;
        Dictionary<string, CoreBinding> coreMap = CoreDiscovery.DiscoverFloorplanCores(compilation);

        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            string specFileName = Path.GetFileName(specPath);
            if (!coreMap.TryGetValue(specFileName, out CoreBinding? core))
            {
                foreach (SpecStateMachine fsm in spec.StateMachines)
                {
                    FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
                }

                issues.Add(new VerifyIssue(
                    "binding",
                    specFileName,
                    spec.Name,
                    $"No [FloorplanCore(\"{specFileName}\")] implementation found for specification '{specFileName}'."));
                continue;
            }

            OverflowMode effectiveOverflow = forceOverflowCheck && spec.Overflow == OverflowMode.Unbounded
                ? OverflowMode.Checked
                : spec.Overflow;
            VerifySpecAgainstCore(
                compilation,
                specFileName,
                spec,
                core,
                effectiveOverflow,
                solver,
                issues,
                ref proved,
                ref cached,
                ref exampleRows,
                ref stateMachinesVerified);
        }

        return new VerifyReport(
            issues.Count == 0,
            parsedSpecs.Count,
            proved,
            exampleRows,
            issues,
            cached,
            stateMachinesVerified);
    }

    private static void VerifySpecAgainstCore(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding core,
        OverflowMode overflowMode,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached,
        ref int exampleRows,
        ref int stateMachinesVerified)
    {
        foreach (SpecFunction fn in spec.Functions)
        {
            MethodDeclarationSyntax? methodSyntax = core.Syntax.Members
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => string.Equals(m.Identifier.Text, fn.Name, StringComparison.Ordinal));

            if (methodSyntax is null || core.Model.GetDeclaredSymbol(methodSyntax) is not IMethodSymbol methodSymbol)
            {
                issues.Add(new VerifyIssue("signature", specFileName, fn.Name, $"Method '{fn.Name}' declared in '{specFileName}' was not found on '{core.Type.Name}'."));
                continue;
            }

            if (!ContractProver.CheckSignatureParity(specFileName, fn, methodSymbol, issues))
            {
                continue;
            }

            proved += ContractProver.ProveContracts(
                compilation,
                specFileName,
                fn,
                methodSymbol,
                core.Model,
                methodSyntax,
                overflowMode,
                solver,
                issues,
                ref cached);

            if (fn.Examples is not null && fn.Examples.Rows.Count > 0)
            {
                exampleRows += fn.Examples.Rows.Count;
                IReadOnlyList<string> exampleFailures = ExampleTableRunner.RunExamples(
                    compilation,
                    core.Type.ToDisplayString(),
                    fn);
                foreach (string failure in exampleFailures)
                {
                    issues.Add(new VerifyIssue("examples", specFileName, fn.Name, failure));
                }
            }
        }

        if (spec.StateMachines.Count > 0)
        {
            stateMachinesVerified += FsmVerifier.VerifyStateMachines(
                compilation,
                specFileName,
                spec,
                core,
                overflowMode,
                solver,
                issues,
                ref proved,
                ref cached);
        }
    }
}
