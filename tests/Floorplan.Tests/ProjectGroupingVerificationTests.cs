using Floorplan.Tool;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class ProjectGroupingVerificationTests
{
    [Fact]
    public async Task Verify_TwoProjectSolutionRoot_IgnoresWebAndTestsProjectsAndProvesCore()
    {
        string root = CreateTempDir();
        try
        {
            // Core project with spec + implementation
            string coreDir = Path.Combine(root, "src", "Shop.Core");
            Directory.CreateDirectory(Path.Combine(coreDir, "Domain"));
            File.WriteAllText(Path.Combine(coreDir, "Shop.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(coreDir, "Domain", "TaxRules.cs.v.md"), """
                # Shop/Domain/TaxRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `AddTax(amountCents: long) -> long`

                - Given `0 <= amountCents <= 1000000`
                - Returns `result >= amountCents`
                - Returns `result == amountCents + (amountCents * 10 / 100)`

                | amountCents | returns |
                | --- | --- |
                | 100 | 110 |
                | 0 | 0 |
                """);
            File.WriteAllText(Path.Combine(coreDir, "Domain", "TaxRules.g.cs"), """
                using Floorplan;
                namespace Shop.Core.Domain;
                [FloorplanSpec("Domain/TaxRules.cs.v.md")]
                public static class TaxRules
                {
                    public static long AddTax(long amountCents) => amountCents + (amountCents * 10 / 100);
                }
                """);

            // Web project with ASP.NET Core top-level statements that cannot compile in a BCL-only DLL
            string webDir = Path.Combine(root, "src", "Shop.Web");
            Directory.CreateDirectory(webDir);
            File.WriteAllText(Path.Combine(webDir, "Shop.Web.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
            File.WriteAllText(Path.Combine(webDir, "Program.cs"), """
                var builder = WebApplication.CreateBuilder(args);
                var app = builder.Build();
                app.MapGet("/", () => Results.Ok("hi"));
                app.Run();
                """);

            // Tests project with xUnit references
            string testsDir = Path.Combine(root, "tests", "Shop.Tests");
            Directory.CreateDirectory(testsDir);
            File.WriteAllText(Path.Combine(testsDir, "Shop.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(testsDir, "TaxTests.cs"), """
                namespace Shop.Tests;
                public class TaxTests
                {
                    [Fact]
                    public void Works() => Assert.True(true);
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(root, solver, forceOverflowCheck: true);
            Assert.True(report.Passed, string.Join("\n", report.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, report.SpecsChecked);
            Assert.True(report.ProofsProved >= 2);
            Assert.Equal(2, report.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_MultiCoreSolutionRoot_AggregatesIndependentProjectsAndSupportsFunctionFilter()
    {
        string root = CreateTempDir();
        try
        {
            CreateCoreProject(root, "src/Orders.Core", "OrderRules", "ClampQty", "x < 0 ? 0 : x", "x >= 0", "result >= 0");
            CreateCoreProject(root, "src/Billing.Core", "BillingRules", "DoubleFee", "x * 2", "0 <= x <= 1000", "result == x * 2");

            // Template directory inside repo should be skipped automatically when verifying root
            string tplDir = Path.Combine(root, "templates", "starter");
            Directory.CreateDirectory(Path.Combine(tplDir, ".template.config"));
            File.WriteAllText(Path.Combine(tplDir, ".template.config", "template.json"), "{}");
            File.WriteAllText(Path.Combine(tplDir, "Starter.cs.v.md"), "# __Ns__/BrokenTemplate\n## Behavior\n### `Broken(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(tplDir, "Starter.g.cs"), "namespace __Ns__; [FloorplanSpec(\"__File__.cs.v.md\")] public static class __Cls__ {}");

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport allReport = await CoreProofRunner.VerifyDirectoryAsync(root, solver);
            Assert.True(allReport.Passed, string.Join("\n", allReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(2, allReport.SpecsChecked);
            Assert.True(allReport.ProofsProved >= 2);
            Assert.Equal(2, allReport.ExampleRowsChecked);

            // Function filter across multiple projects finds the target function without falsely failing the other project.
            var filter = new HashSet<string>(StringComparer.Ordinal) { "DoubleFee" };
            VerifyReport filteredReport = await CoreProofRunner.VerifyTargetAsync(root, solver, functionFilter: filter);
            Assert.True(filteredReport.Passed, string.Join("\n", filteredReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(2, filteredReport.SpecsChecked);

            // `dotnet fp check` also skips .template.config directories.
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["check", root], stdout, stderr));
            Assert.Empty(stderr.ToString());
            Assert.DoesNotContain("Starter.cs.v.md", stdout.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_SubfolderInsideProject_ResolvesEnclosingProjectAndScopesBoundaryChecks()
    {
        string root = CreateTempDir();
        try
        {
            string projDir = Path.Combine(root, "App.Core");
            Directory.CreateDirectory(Path.Combine(projDir, "Shared"));
            Directory.CreateDirectory(Path.Combine(projDir, "Good"));
            Directory.CreateDirectory(Path.Combine(projDir, "Bad"));
            File.WriteAllText(Path.Combine(projDir, "App.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");

            // Shared helper type living outside Good/
            File.WriteAllText(Path.Combine(projDir, "Shared", "Limit.cs"), """
                namespace App.Core.Shared;
                public static class Limit
                {
                    public const int Max = 100;
                }
                """);

            // Clean spec inside Good/ that references Shared/Limit.cs
            File.WriteAllText(Path.Combine(projDir, "Good", "CapRules.cs.v.md"), """
                # App/Good/CapRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Cap(x: int) -> int`

                - Given `x >= 0`
                - Returns `0 <= result <= 100`

                | x | returns |
                | --- | --- |
                | 50 | 50 |
                | 200 | 100 |
                """);
            File.WriteAllText(Path.Combine(projDir, "Good", "CapRules.g.cs"), """
                using Floorplan;
                using App.Core.Shared;
                namespace App.Core.Good;
                [FloorplanSpec("Good/CapRules.cs.v.md")]
                public static class CapRules
                {
                    public static int Cap(int x) => x > Limit.Max ? Limit.Max : x;
                }
                """);

            // Unrelated violating core inside Bad/ (should NOT fail when targeting Good/ subfolder)
            File.WriteAllText(Path.Combine(projDir, "Bad", "LeakyRules.cs.v.md"), """
                # App/Bad/LeakyRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `NowTicks() -> long`

                - Returns `result >= 0`
                """);
            File.WriteAllText(Path.Combine(projDir, "Bad", "LeakyRules.g.cs"), """
                using System;
                using Floorplan;
                namespace App.Core.Bad;
                [FloorplanSpec("Bad/LeakyRules.cs.v.md")]
                public static class LeakyRules
                {
                    public static long NowTicks() => DateTime.UtcNow.Ticks;
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport goodReport = await CoreProofRunner.VerifyDirectoryAsync(Path.Combine(projDir, "Good"), solver);
            Assert.True(goodReport.Passed, string.Join("\n", goodReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, goodReport.SpecsChecked);

            // Verifying the whole project catches Bad/LeakyRules.
            VerifyReport wholeReport = await CoreProofRunner.VerifyDirectoryAsync(projDir, solver);
            Assert.False(wholeReport.Passed);
            Assert.Contains(wholeReport.Issues, static i => i.Target == "FP0002");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_LooseParentDirectoryDoesNotSwallowNestedCsprojSourceFiles()
    {
        string root = CreateTempDir();
        try
        {
            // Loose spec + implementation at root (no .csproj)
            File.WriteAllText(Path.Combine(root, "RootRules.cs.v.md"), """
                # Root/RootRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Inc(x: int) -> int`

                - Given `0 <= x <= 100`
                - Returns `result == x + 1`

                | x | returns |
                | --- | --- |
                | 5 | 6 |
                """);
            File.WriteAllText(Path.Combine(root, "RootRules.g.cs"), """
                using Floorplan;
                namespace Root;
                [FloorplanSpec("RootRules.cs.v.md")]
                public static class RootRules
                {
                    public static int Inc(int x) => x + 1;
                }
                """);

            // Nested child project with Web top-level statements that must NOT be pulled into root compilation
            string childWeb = Path.Combine(root, "NestedWeb");
            Directory.CreateDirectory(childWeb);
            File.WriteAllText(Path.Combine(childWeb, "NestedWeb.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
            File.WriteAllText(Path.Combine(childWeb, "Program.cs"), "WebApplication.CreateBuilder(args).Build().Run();");

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(root, solver);
            Assert.True(report.Passed, string.Join("\n", report.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, report.SpecsChecked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_HandlesAncestorBinDirectoryDotDotSubfolderRogueCoreAndCyclicSymlinks()
    {
        string outer = CreateTempDir();
        try
        {
            // 1. Workspace under an ancestor directory literally named "bin" must still discover and verify specs.
            string appRoot = Path.Combine(outer, "bin", "MyService");
            CreateCoreProject(appRoot, "src/Service.Core", "FeeRules", "DoubleFee", "x * 2", "0 <= x <= 1000", "result == x * 2");

            // 2. Subfolder whose name starts with ".." inside a project must still be recognized as a scoped subset.
            string dotDotDir = Path.Combine(appRoot, "src", "Service.Core", "..internal");
            Directory.CreateDirectory(dotDotDir);
            File.WriteAllText(Path.Combine(dotDotDir, "InnerRules.cs.v.md"), """
                # Demo/InnerRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Keep(x: int) -> int`

                - Returns `result == x`

                | x | returns |
                | --- | --- |
                | 3 | 3 |
                """);
            File.WriteAllText(Path.Combine(dotDotDir, "InnerRules.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("..internal/InnerRules.cs.v.md")]
                public static class InnerRules
                {
                    public static int Keep(int x) => x;
                }
                """);

            // 3. Cyclic directory symlink inside the project must be skipped without hanging or duplicating files.
            string loopLink = Path.Combine(appRoot, "src", "Service.Core", "loop");
            try
            {
                Directory.CreateSymbolicLink(loopLink, Path.Combine(appRoot, "src", "Service.Core"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip symlink creation on platforms without symlink privilege.
            }

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport ancestorBinReport = await CoreProofRunner.VerifyDirectoryAsync(appRoot, solver);
            Assert.True(ancestorBinReport.Passed, string.Join("\n", ancestorBinReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(2, ancestorBinReport.SpecsChecked);

            VerifyReport dotDotReport = await CoreProofRunner.VerifyDirectoryAsync(dotDotDir, solver);
            Assert.True(dotDotReport.Passed, string.Join("\n", dotDotReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, dotDotReport.SpecsChecked);

            // 4. Rogue [FloorplanSpec] file physically inside the targeted subfolder with a misspelled spec name must still fail FP0002.
            File.WriteAllText(Path.Combine(dotDotDir, "RogueCore.g.cs"), """
                using System;
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("TypoMissing.cs.v.md")]
                public static class RogueCore
                {
                    public static long Leak() => DateTime.UtcNow.Ticks;
                }
                """);

            VerifyReport rogueReport = await CoreProofRunner.VerifyDirectoryAsync(dotDotDir, solver);
            Assert.False(rogueReport.Passed);
            Assert.Contains(rogueReport.Issues, static i => i.Target == "FP0002");
        }
        finally
        {
            Directory.Delete(outer, recursive: true);
        }
    }

    private static void CreateCoreProject(
        string root,
        string relativeDir,
        string typeName,
        string methodName,
        string bodyExpr,
        string givenClause,
        string returnsClause)
    {
        string dir = Path.Combine(root, relativeDir.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        string projName = Path.GetFileName(dir);
        File.WriteAllText(Path.Combine(dir, $"{projName}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(dir, $"{typeName}.cs.v.md"), $"""
            # Demo/{typeName}

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `{methodName}(x: int) -> int`

            - Given `{givenClause}`
            - Returns `{returnsClause}`

            | x | returns |
            | --- | --- |
            | 5 | {(methodName == "DoubleFee" ? 10 : 5)} |
            """);
        File.WriteAllText(Path.Combine(dir, $"{typeName}.g.cs"), $$"""
            using Floorplan;
            namespace Demo;
            [FloorplanSpec("{{typeName}}.cs.v.md")]
            public static class {{typeName}}
            {
                public static int {{methodName}}(int x) => {{bodyExpr}};
            }
            """);
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-proj-group-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
