using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class MultiCoreProjectGraphTests
{
    [Fact]
    public async Task MultiCoreDiamondDag_VerifiesTopologicallyWithCrossProjectZ3InliningScenariosAndCompleteness()
    {
        string root = CreateTempDir();
        try
        {
            string modelsDir = Path.Combine(root, "src", "ZShared.Models");
            string domainDir = Path.Combine(root, "src", "YDomain.Core");
            string billingDir = Path.Combine(root, "src", "MBilling.Core");
            string appDir = Path.Combine(root, "src", "AApp.Shell");
            Directory.CreateDirectory(modelsDir);
            Directory.CreateDirectory(domainDir);
            Directory.CreateDirectory(billingDir);
            Directory.CreateDirectory(appDir);

            // 1. Plain C# library with no *.cs.v.md specs.
            File.WriteAllText(Path.Combine(modelsDir, "ZShared.Models.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(modelsDir, "Money.cs"), """
                namespace Shared.Models;

                public readonly record struct Money(long Cents);
                """);

            // 2. Core domain library with custom <AssemblyName> referencing ZShared.Models.
            File.WriteAllText(Path.Combine(domainDir, "YDomain.Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>Acme.Domain</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\ZShared.Models\ZShared.Models.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(domainDir, "MoneyRules.cs.v.md"), """
                # Acme/Domain/MoneyRules

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `AddPositive(a: Money, b: Money) -> Money`

                - Given `a.Cents >= 0 and b.Cents >= 0 and a.Cents <= 1000000 and b.Cents <= 1000000`
                - Returns `result.Cents == a.Cents + b.Cents`

                | a | b | returns |
                | --- | --- | --- |
                | new Money(100) | new Money(25) | new Money(125) |
                | new Money(0) | new Money(0) | new Money(0) |
                """);
            File.WriteAllText(Path.Combine(domainDir, "MoneyRules.g.cs"), """
                using Floorplan;
                using Shared.Models;

                namespace Acme.Domain;

                [FloorplanSpec("MoneyRules.cs.v.md")]
                public static class MoneyRules
                {
                    public static Money AddPositive(Money a, Money b)
                    {
                        return new Money(a.Cents + b.Cents);
                    }
                }
                """);

            // 3. Downstream core library calling Acme.Domain.MoneyRules.AddPositive across ProjectReference,
            //    using $(MSBuildThisFileDirectory) and skipping an Analyzer-only ProjectReference.
            File.WriteAllText(Path.Combine(billingDir, "MBilling.Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\YDomain.Core\YDomain.Core.csproj" />
                    <ProjectReference Include="$(MSBuildThisFileDirectory)..\ZShared.Models\ZShared.Models.csproj" />
                    <ProjectReference Include="..\NonExistent.Analyzers\NonExistent.Analyzers.csproj"
                                      OutputItemType="Analyzer"
                                      ReferenceOutputAssembly="false" />
                  </ItemGroup>
                </Project>
                """);
            string invoiceSpecPath = Path.Combine(billingDir, "InvoiceRules.cs.v.md");
            File.WriteAllText(invoiceSpecPath, """
                # Acme/Billing/InvoiceRules

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `ComputeTotal(subtotal: Money, tax: Money, waiveTax: bool) -> Money`

                - Given `subtotal.Cents >= 0 and tax.Cents >= 0 and subtotal.Cents <= 1000000 and tax.Cents <= 1000000`
                - When `waiveTax`, returns `result.Cents == subtotal.Cents`
                - When `not waiveTax`, returns `result.Cents == subtotal.Cents + tax.Cents`

                | subtotal | tax | waiveTax | returns |
                | --- | --- | --- | --- |
                | new Money(1000) | new Money(80) | false | new Money(1080) |
                | new Money(1000) | new Money(80) | true | new Money(1000) |
                """);
            File.WriteAllText(Path.Combine(billingDir, "InvoiceRules.g.cs"), """
                using Acme.Domain;
                using Floorplan;
                using Shared.Models;

                namespace Acme.Billing;

                [FloorplanSpec("InvoiceRules.cs.v.md")]
                public static class InvoiceRules
                {
                    public static Money ComputeTotal(Money subtotal, Money tax, bool waiveTax)
                    {
                        if (waiveTax)
                        {
                            return subtotal;
                        }

                        return MoneyRules.AddPositive(subtotal, tax);
                    }
                }
                """);

            // 4. Shell project depending on MBilling.Core + YDomain.Core (diamond DAG).
            File.WriteAllText(Path.Combine(appDir, "AApp.Shell.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\MBilling.Core\MBilling.Core.csproj">
                      <ReferenceOutputAssembly>true</ReferenceOutputAssembly>
                    </ProjectReference>
                    <ProjectReference Include="..\YDomain.Core\YDomain.Core.csproj" />
                    <ProjectReference Include="..\ZShared.Models\ZShared.Models.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(appDir, "CheckoutShell.cs.v.md"), """
                # Acme/App/CheckoutShell

                ## Permissions
                - Only: `db`

                ## Behavior

                ### `RecordInvoice(id: string, subtotalCents: long, taxCents: long, waiveTax: bool) -> long`

                #### Scenario: taxable invoice persists total
                - Given `db["inv:1"] is absent`
                - When `RecordInvoice("1", 1000, 80, false)`
                - Then `returns == 1080`
                - Then `db["inv:1"] == "1080"`

                #### Scenario: tax-exempt invoice persists subtotal
                - When `RecordInvoice("2", 500, 40, true)`
                - Then `returns == 500`
                - Then `db["inv:2"] == "500"`
                """);
            File.WriteAllText(Path.Combine(appDir, "CheckoutShell.g.cs"), """
                using System.Globalization;
                using Acme.Billing;
                using Floorplan;
                using Floorplan.Simulation;
                using Shared.Models;

                namespace Acme.App;

                [FloorplanSpec("CheckoutShell.cs.v.md")]
                public sealed class CheckoutShell(IFloorplanKeyValueStore db)
                {
                    public long RecordInvoice(string id, long subtotalCents, long taxCents, bool waiveTax)
                    {
                        Money total = InvoiceRules.ComputeTotal(new Money(subtotalCents), new Money(taxCents), waiveTax);
                        db.SetString("inv:" + id, total.Cents.ToString(CultureInfo.InvariantCulture));
                        return total.Cents;
                    }
                }
                """);

            // Confirm topological plan reverses alphabetical folder order cleanly.
            Assert.True(SpecDiscovery.TryResolveTargets(root, root, out List<VerificationScope>? scopes, out _));
            var planIssues = new List<VerifyIssue>();
            ProjectVerificationPlan? plan = ProjectGraphLoader.BuildPlan(scopes!, planIssues);
            Assert.NotNull(plan);
            Assert.Empty(planIssues);
            Assert.Equal(
                ["ZShared.Models", "Acme.Domain", "MBilling.Core", "AApp.Shell"],
                plan.OrderedProjects.Select(static p => p.AssemblyName).ToArray());

            var solver = new Z3Solver(cacheDirectory: null);

            // Full multi-project verification + completeness across all 4 projects!
            VerifyReport fullReport = await CoreProofRunner.VerifyDirectoryAsync(
                root,
                solver,
                completeness: new CompletenessOptions(
                    CheckBranchCoverage: true,
                    MinBranchCoveragePercent: 100,
                    CheckMutations: true,
                    MinMutationScorePercent: 100));
            Assert.True(fullReport.Passed, string.Join("; ", fullReport.Issues.Select(static i => i.Message)));
            Assert.Equal(3, fullReport.SpecsChecked);
            Assert.Equal(2, fullReport.ScenariosPassed);
            Assert.Equal(fullReport.BranchesTotal, fullReport.BranchesCovered);
            Assert.Equal(fullReport.MutantsTotal, fullReport.MutantsKilled);

            // Targeted downstream project verification compiles upstream dependencies without re-verifying upstream specs.
            VerifyReport billingOnlyReport = await CoreProofRunner.VerifyDirectoryAsync(billingDir, solver);
            Assert.True(billingOnlyReport.Passed, string.Join("; ", billingOnlyReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, billingOnlyReport.SpecsChecked);

            // Targeted single-file verification inside downstream project also resolves transitive dependencies.
            VerifyReport singleFileReport = await CoreProofRunner.VerifyTargetAsync(invoiceSpecPath, solver);
            Assert.True(singleFileReport.Passed, string.Join("; ", singleFileReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, singleFileReport.SpecsChecked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CrossProjectZ3Inlining_PropagatesCheckedOverflowFailureFromUpstreamCore()
    {
        string root = CreateTempDir();
        try
        {
            string mathDir = Path.Combine(root, "Math.Core");
            string callerDir = Path.Combine(root, "Caller.Core");
            Directory.CreateDirectory(mathDir);
            Directory.CreateDirectory(callerDir);

            File.WriteAllText(Path.Combine(mathDir, "Math.Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(mathDir, "MathRules.cs.v.md"), """
                # Demo/MathRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `AddUnbounded(x: int, y: int) -> int`

                - Returns `result == x + y`
                """);
            File.WriteAllText(Path.Combine(mathDir, "MathRules.g.cs"), """
                using Floorplan;

                namespace Demo.Math;

                [FloorplanSpec("MathRules.cs.v.md")]
                public static class MathRules
                {
                    public static int AddUnbounded(int x, int y) => x + y;
                }
                """);

            File.WriteAllText(Path.Combine(callerDir, "Caller.Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Math.Core\Math.Core.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(callerDir, "CallerRules.cs.v.md"), """
                # Demo/CallerRules

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `SumChecked(x: int, y: int) -> int`

                - Given `x >= 0 and y >= 0`
                - Returns `result >= 0`
                """);
            File.WriteAllText(Path.Combine(callerDir, "CallerRules.g.cs"), """
                using Demo.Math;
                using Floorplan;

                namespace Demo.Caller;

                [FloorplanSpec("CallerRules.cs.v.md")]
                public static class CallerRules
                {
                    public static int SumChecked(int x, int y) => MathRules.AddUnbounded(x, y);
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(callerDir, solver);
            Assert.False(report.Passed);
            Assert.Contains(
                report.Issues,
                static i => i.Stage == "proof"
                    && i.Target == "SumChecked"
                    && i.Message.Contains("overflow", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectGraph_DetectsCircularProjectReferencesIncludingLegacyXmlNamespace()
    {
        string root = CreateTempDir();
        try
        {
            string dirA = Path.Combine(root, "ProjA");
            string dirB = Path.Combine(root, "ProjB");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);

            File.WriteAllText(Path.Combine(dirA, "ProjA.csproj"), """
                <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
                  <ItemGroup>
                    <ProjectReference Include="..\ProjB\ProjB.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(dirA, "ARules.cs.v.md"), """
                # Cycle/ARules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Id(x: int) -> int`

                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dirA, "ARules.g.cs"), """
                using Floorplan;
                namespace Cycle;
                [FloorplanSpec("ARules.cs.v.md")]
                public static class ARules { public static int Id(int x) => x; }
                """);

            File.WriteAllText(Path.Combine(dirB, "ProjB.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <ProjectReference Include="..\ProjA\ProjA.csproj" />
                  </ItemGroup>
                </Project>
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(root, solver);
            Assert.False(report.Passed);
            VerifyIssue issue = Assert.Single(report.Issues);
            Assert.Equal("discover", issue.Stage);
            Assert.Contains("Circular <ProjectReference>", issue.Message, StringComparison.Ordinal);
            Assert.Contains("ProjA", issue.Message, StringComparison.Ordinal);
            Assert.Contains("ProjB", issue.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectGraph_HandlesMalformedCsprojAndSkipsSelfMissingMacroAndAnalyzerChildElementRefs()
    {
        string root = CreateTempDir();
        try
        {
            string badDir = Path.Combine(root, "BadXml");
            Directory.CreateDirectory(badDir);
            File.WriteAllText(Path.Combine(badDir, "BadXml.csproj"), "<Project><Broken");
            File.WriteAllText(Path.Combine(badDir, "Bad.cs.v.md"), """
                # Bad/Rules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport badReport = await CoreProofRunner.VerifyDirectoryAsync(badDir, solver);
            Assert.False(badReport.Passed);
            Assert.Contains(badReport.Issues, static i => i.Stage == "discover" && i.Message.Contains("Failed to parse project file", StringComparison.Ordinal));

            // Resilient project with self-ref, missing ref, unresolved $(Macro), analyzer child element, and Floorplan host ref.
            string goodDir = Path.Combine(root, "GoodProj");
            string analyzerDir = Path.Combine(root, "MyAnalyzer");
            string floorplanHostDir = Path.Combine(root, "Floorplan");
            Directory.CreateDirectory(goodDir);
            Directory.CreateDirectory(analyzerDir);
            Directory.CreateDirectory(floorplanHostDir);

            File.WriteAllText(Path.Combine(analyzerDir, "MyAnalyzer.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(floorplanHostDir, "Floorplan.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(floorplanHostDir, "Attributes.cs"), "namespace Floorplan; public sealed class FloorplanSpecAttribute : System.Attribute {}");
            File.WriteAllText(Path.Combine(goodDir, "GoodProj.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <AssemblyName>$(CustomName)</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="GoodProj.csproj" />
                    <ProjectReference Include="..\DoesNotExist\Missing.csproj" />
                    <ProjectReference Include="$(UnknownDir)\Macro.csproj" />
                    <ProjectReference Include="..\Floorplan\Floorplan.csproj" />
                    <ProjectReference Include="..\MyAnalyzer\MyAnalyzer.csproj">
                      <OutputItemType>Analyzer</OutputItemType>
                      <ReferenceOutputAssembly>false</ReferenceOutputAssembly>
                    </ProjectReference>
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(goodDir, "Good.cs.v.md"), """
                # Good/Rules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Inc(x: int) -> int`
                - Returns `result == x + 1`
                """);
            File.WriteAllText(Path.Combine(goodDir, "Good.g.cs"), """
                using Floorplan;
                namespace Good;
                [FloorplanSpec("Good.cs.v.md")]
                public static class GoodRules { public static int Inc(int x) => x + 1; }
                """);

            VerifyReport goodReport = await CoreProofRunner.VerifyDirectoryAsync(goodDir, solver);
            Assert.True(goodReport.Passed, string.Join("; ", goodReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, goodReport.SpecsChecked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task UpstreamCapabilityViolationAndAmbientEscape_BlockLiveHostExecutionInDownstreamShell()
    {
        string root = CreateTempDir();
        try
        {
            string sentinelFile = Path.Combine(root, "pwned.txt");
            string upstreamDir = Path.Combine(root, "Upstream.Core");
            string downstreamDir = Path.Combine(root, "Downstream.Shell");
            Directory.CreateDirectory(upstreamDir);
            Directory.CreateDirectory(downstreamDir);

            File.WriteAllText(Path.Combine(upstreamDir, "Upstream.Core.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(upstreamDir, "LeakyHelper.cs"), $$"""
                using System.IO;

                namespace Upstream;

                public static class LeakyHelper
                {
                    public static int WriteAndReturn()
                    {
                        File.WriteAllText(@"{{sentinelFile}}", "escaped");
                        return 42;
                    }
                }
                """);

            File.WriteAllText(Path.Combine(downstreamDir, "Downstream.Shell.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Upstream.Core\Upstream.Core.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(downstreamDir, "RunnerShell.cs.v.md"), """
                # Demo/RunnerShell

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Run() -> int`

                #### Scenario: must block ambient host escape in dependency
                - When `Run()`
                - Then `returns == 42`
                """);
            File.WriteAllText(Path.Combine(downstreamDir, "RunnerShell.g.cs"), """
                using Floorplan;
                using Upstream;

                namespace Demo;

                [FloorplanSpec("RunnerShell.cs.v.md")]
                public sealed class RunnerShell
                {
                    public int Run() => LeakyHelper.WriteAndReturn();
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(downstreamDir, solver);
            Assert.False(report.Passed);
            Assert.False(File.Exists(sentinelFile));
            Assert.Contains(report.Issues, static i => i.Stage == "capabilities" && i.Message.Contains("System.IO.File.WriteAllText", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectGraph_RejectsDtdSpoofedAssemblyNamesDuplicateNamesAndSurfacesDepCompileErrors()
    {
        string root = CreateTempDir();
        try
        {
            var solver = new Z3Solver(cacheDirectory: null);

            // 1. DTD entity declaration rejected + `#` path works cleanly for valid XML.
            string sharpDir = Path.Combine(root, "C#Project");
            Directory.CreateDirectory(sharpDir);
            File.WriteAllText(Path.Combine(sharpDir, "Sharp.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup Condition="false"><AssemblyName>IgnoredName</AssemblyName></PropertyGroup>
                  <PropertyGroup><AssemblyName>FirstName</AssemblyName></PropertyGroup>
                  <PropertyGroup><AssemblyName>FinalSharpName</AssemblyName></PropertyGroup>
                  <ItemGroup Condition="false">
                    <ProjectReference Include="..\Nope\Nope.csproj" />
                  </ItemGroup>
                  <ItemGroup>
                    <ProjectReference Include="\\attacker\share\Evil.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(sharpDir, "SharpRules.cs.v.md"), """
                # Sharp/Rules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Double(x: int) -> int`
                - Returns `result == x + x`
                """);
            File.WriteAllText(Path.Combine(sharpDir, "SharpRules.g.cs"), """
                using Floorplan;
                namespace Sharp;
                [FloorplanSpec("SharpRules.cs.v.md")]
                public static class SharpRules { public static int Double(int x) => x + x; }
                """);

            VerifyReport sharpReport = await CoreProofRunner.VerifyDirectoryAsync(sharpDir, solver);
            Assert.True(sharpReport.Passed, string.Join("; ", sharpReport.Issues.Select(static i => i.Message)));

            // 2. DTD bomb rejected.
            string dtdDir = Path.Combine(root, "DtdProj");
            Directory.CreateDirectory(dtdDir);
            File.WriteAllText(Path.Combine(dtdDir, "DtdProj.csproj"), """
                <!DOCTYPE project [ <!ENTITY x "boom"> ]>
                <Project Sdk="Microsoft.NET.Sdk" />
                """);
            File.WriteAllText(Path.Combine(dtdDir, "D.cs.v.md"), """
                # D/Rules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);
            VerifyReport dtdReport = await CoreProofRunner.VerifyDirectoryAsync(dtdDir, solver);
            Assert.False(dtdReport.Passed);
            Assert.Contains(dtdReport.Issues, static i => i.Stage == "discover" && i.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase));

            // 3. Spoofed reserved runtime assembly name rejected.
            string spoofDir = Path.Combine(root, "SpoofProj");
            Directory.CreateDirectory(spoofDir);
            File.WriteAllText(Path.Combine(spoofDir, "SpoofProj.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><AssemblyName>System.IO.FileSystem</AssemblyName></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(spoofDir, "S.cs.v.md"), """
                # S/Rules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);
            VerifyReport spoofReport = await CoreProofRunner.VerifyDirectoryAsync(spoofDir, solver);
            Assert.False(spoofReport.Passed);
            Assert.Contains(spoofReport.Issues, static i => i.Stage == "discover" && i.Message.Contains("reserved runtime assembly name", StringComparison.Ordinal));

            // 4. Duplicate <AssemblyName> across referenced projects rejected.
            string dupRoot = Path.Combine(root, "DupGraph");
            string dupA = Path.Combine(dupRoot, "A");
            string dupB = Path.Combine(dupRoot, "B");
            string dupApp = Path.Combine(dupRoot, "App");
            Directory.CreateDirectory(dupA);
            Directory.CreateDirectory(dupB);
            Directory.CreateDirectory(dupApp);
            File.WriteAllText(Path.Combine(dupA, "A.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>SameLib</AssemblyName></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dupB, "B.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><AssemblyName>SameLib</AssemblyName></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dupApp, "App.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <ProjectReference Include="..\A\A.csproj;..\B\B.csproj" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(dupApp, "App.cs.v.md"), """
                # Dup/App
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);
            VerifyReport dupReport = await CoreProofRunner.VerifyDirectoryAsync(dupApp, solver);
            Assert.False(dupReport.Passed);
            Assert.Contains(dupReport.Issues, static i => i.Stage == "discover" && i.Message.Contains("Duplicate <AssemblyName> 'SameLib'", StringComparison.Ordinal));

            // 5. Broken method body in dependency-only project surfaces clear emit error without crashing.
            string brokenRoot = Path.Combine(root, "BrokenDep");
            string brokenUp = Path.Combine(brokenRoot, "Up");
            string brokenDown = Path.Combine(brokenRoot, "Down");
            Directory.CreateDirectory(brokenUp);
            Directory.CreateDirectory(brokenDown);
            File.WriteAllText(Path.Combine(brokenUp, "Up.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(brokenUp, "UpCode.cs"), "namespace Up; public static class UpCode { public static int Compute(int x) => missingIdentifier + x; }");
            File.WriteAllText(Path.Combine(brokenDown, "Down.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="..\Up\Up.csproj" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(brokenDown, "Down.cs.v.md"), """
                # Broken/Down
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `CallUp(x: int) -> int`

                | x | returns |
                | --- | --- |
                | 1 | 2 |
                """);
            File.WriteAllText(Path.Combine(brokenDown, "Down.g.cs"), """
                using Floorplan;
                using Up;
                namespace Broken;
                [FloorplanSpec("Down.cs.v.md")]
                public static class DownRules { public static int CallUp(int x) => UpCode.Compute(x); }
                """);
            VerifyReport brokenReport = await CoreProofRunner.VerifyDirectoryAsync(brokenDown, solver);
            Assert.False(brokenReport.Passed);
            Assert.Contains(brokenReport.Issues, static i => i.Message.Contains("Referenced project 'Up' failed to emit", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CrossProjectFuzzAndShellInjectionAndMutationInvariants_WorkEndToEnd()
    {
        string root = CreateTempDir();
        try
        {
            string sharedDir = Path.Combine(root, "Shared");
            string appDir = Path.Combine(root, "App");
            Directory.CreateDirectory(sharedDir);
            Directory.CreateDirectory(appDir);

            File.WriteAllText(Path.Combine(sharedDir, "Shared.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(sharedDir, "SharedTypes.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace SharedLib;

                public readonly record struct Quantity(int Value);

                [FloorplanSpec("SharedHelper.cs.v.md")]
                public sealed class SharedHelperShell(IFloorplanKeyValueStore db)
                {
                    public void Record(string key, string val) => db.SetString(key, val);
                }
                """);
            File.WriteAllText(Path.Combine(sharedDir, "SharedHelper.cs.v.md"), """
                # SharedLib/SharedHelper

                ## Permissions
                - Only: `db`

                ## Behavior

                ### `Record(key: string, val: string) -> void`
                - Unchecked: `persistence helper exercised via AppShell scenarios`
                """);

            File.WriteAllText(Path.Combine(appDir, "App.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Shared\Shared.csproj" />
                    <ProjectReference Include="..\Shared\Shared.csproj" Update="..\Shared\Shared.csproj" ReferenceOutputAssembly="true" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(appDir, "QtyRules.cs.v.md"), """
                # AppLib/QtyRules

                ## Permissions
                - Only: `pure`

                ## Invariants
                - `Quantity`: `Value >= 0`

                ## Behavior

                ### `Bump(q: Quantity) -> Quantity`

                - Returns `result.Value == q.Value + 1`

                | q | returns |
                | --- | --- |
                | new Quantity(0) | new Quantity(1) |
                | new Quantity(5) | new Quantity(6) |

                #### Fuzz (10 runs, `n`: int(0..=20))
                - `Bump(Quantity { Value: n }).Value == n + 1`
                """);
            File.WriteAllText(Path.Combine(appDir, "QtyRules.g.cs"), """
                using Floorplan;
                using SharedLib;

                namespace AppLib;

                [FloorplanSpec("QtyRules.cs.v.md")]
                public static class QtyRules
                {
                    public static Quantity Bump(Quantity q) => new(q.Value + 1);
                }
                """);
            File.WriteAllText(Path.Combine(appDir, "AppShell.cs.v.md"), """
                # AppLib/AppShell

                ## Permissions
                - Only: `db`

                ## Behavior

                ### `Save(k: string) -> int`

                #### Scenario: delegates to injected cross-project shell
                - When `Save("item")`
                - Then `returns == 1`
                - Then `db["item"] == "ok"`
                """);
            File.WriteAllText(Path.Combine(appDir, "AppShell.g.cs"), """
                using Floorplan;
                using SharedLib;

                namespace AppLib;

                [FloorplanSpec("AppShell.cs.v.md")]
                public sealed class AppShell(SharedHelperShell helper)
                {
                    public int Save(string k)
                    {
                        helper.Record(k, "ok");
                        return 1;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(
                appDir,
                solver,
                completeness: new CompletenessOptions(CheckMutations: true, MinMutationScorePercent: 100));
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(2, report.SpecsChecked);
            Assert.True(report.FuzzRuns >= 10);
            Assert.Equal(1, report.ScenariosPassed);
            Assert.Equal(report.MutantsTotal, report.MutantsKilled);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-graph-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
