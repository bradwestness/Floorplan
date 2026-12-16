using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis.CSharp;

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

        List<string> specFiles = SpecDiscovery.DiscoverFiles(fullRoot, "*.cs.v.md");
        if (specFiles.Count == 0)
        {
            return new VerifyReport(
                false,
                0,
                0,
                0,
                [new VerifyIssue("discover", targetPath, targetPath, $"No *.cs.v.md specifications found under '{fullRoot}'.")]);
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

                if (spec.DocumentKind is SpecDocumentKind.Interface or SpecDocumentKind.Tests)
                {
                    Dictionary<string, ContractExpr>? parsedConsts = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
                    if (parsedConsts is not null)
                    {
                        _ = InvariantContractHelper.ResolveAndValidateInvariants(compilation, null, specFileName, spec, parsedConsts, issues);
                    }

                    continue;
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
            SpecCoreVerifier.VerifySpecAgainstCore(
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
}
