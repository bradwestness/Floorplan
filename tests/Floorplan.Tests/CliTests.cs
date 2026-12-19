using Floorplan.Tool;
using Floorplan.Tool.Verification;

namespace Floorplan.Tests;

public sealed class CliTests
{
    [Fact]
    public async Task Run_HelpVersionAndUnknownCommand_ReturnExpectedExitCodes()
    {
        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        Assert.Equal(0, await Program.RunAsync(["--help"], helpOut, helpErr));
        Assert.Contains("dotnet fp parse", helpOut.ToString(), StringComparison.Ordinal);
        Assert.Empty(helpErr.ToString());

        using var verOut = new StringWriter();
        using var verErr = new StringWriter();
        Assert.Equal(0, await Program.RunAsync(["--version"], verOut, verErr));
        Assert.Contains($"floorplan {VerifiedMarkReportFormatter.ToolVersion}", verOut.ToString(), StringComparison.Ordinal);

        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        Assert.Equal(2, await Program.RunAsync(["bogus"], badOut, badErr));
        Assert.Contains("Unknown command", badErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ParseAndCheck_CoverSuccessAndFailurePaths()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string goodSpec = Path.Combine(tempDir, "RefundRules.cs.v.md");
            File.WriteAllText(goodSpec, """
                # RefundRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `IsPositive(n: int) -> bool`
                - Returns `result == (n > 0)`
                """);

            using var parseOut = new StringWriter();
            using var parseErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["parse", goodSpec], parseOut, parseErr));
            Assert.Contains("\"Name\": \"RefundRules\"", parseOut.ToString(), StringComparison.Ordinal);

            using var checkFileOut = new StringWriter();
            using var checkFileErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["check", goodSpec], checkFileOut, checkFileErr));
            Assert.Contains("OK", checkFileOut.ToString(), StringComparison.Ordinal);

            using var checkDirOut = new StringWriter();
            using var checkDirErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["check", tempDir], checkDirOut, checkDirErr));
            Assert.Contains("OK", checkDirOut.ToString(), StringComparison.Ordinal);

            string badSpec = Path.Combine(tempDir, "Broken.cs.v.md");
            File.WriteAllText(badSpec, "## Permissions\n- Only: `pure`\n");

            using var badParseOut = new StringWriter();
            using var badParseErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["parse", badSpec], badParseOut, badParseErr));
            Assert.Contains("Missing top-level", badParseErr.ToString(), StringComparison.Ordinal);

            using var badCheckOut = new StringWriter();
            using var badCheckErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["check", tempDir], badCheckOut, badCheckErr));
            Assert.Contains("FAIL", badCheckErr.ToString(), StringComparison.Ordinal);

            using var missingOut = new StringWriter();
            using var missingErr = new StringWriter();
            Assert.Equal(2, await Program.RunAsync(["parse"], missingOut, missingErr));
            Assert.Equal(1, await Program.RunAsync(["parse", Path.Combine(tempDir, "nope.cs.v.md")], missingOut, missingErr));
            Assert.Equal(1, await Program.RunAsync(["check", Path.Combine(tempDir, "nope-dir")], missingOut, missingErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Run_Verify_ResolvesSourceGeneratedGuardsReferencedByShell()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-shell-guards-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "DiscountRules.cs.v.md"), """
                # Demo/DiscountRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Apply(price: int, discount: int) -> int`
                - Given `price >= 0`
                - Given `0 <= discount <= price`
                - Returns `result == price - discount`

                | price | discount | returns |
                | --- | --- | --- |
                | 100 | 25 | 75 |
                """);

            File.WriteAllText(Path.Combine(tempDir, "DiscountRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("DiscountRules.cs.v.md")]
                public static class DiscountRules
                {
                    public static int Apply(int price, int discount) => price - discount;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "CheckoutShell.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec]
                public sealed class CheckoutShell
                {
                    public int Checkout(int price, int discount)
                    {
                        if (!DiscountRulesGuards.CheckApply(price, discount))
                        {
                            return -1;
                        }

                        return DiscountRulesGuards.Apply(price, discount);
                    }
                }
                """);

            using var verifyOut = new StringWriter();
            using var verifyErr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], verifyOut, verifyErr);

            Assert.Equal(0, exitCode);
            Assert.Contains("PASS", verifyOut.ToString(), StringComparison.Ordinal);
            Assert.Empty(verifyErr.ToString());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Run_Verify_SurfacesGeneratorFp0001ErrorsInsteadOfSwallowingThem()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-gen-fp0001-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "BrokenGuardRules.cs.v.md"), """
                # Demo/BrokenGuardRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Check(x: int) -> bool`
                - Given `unknownVar > 0`
                - Returns `result == (x > 0)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BrokenGuardRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("BrokenGuardRules.cs.v.md")]
                public static class BrokenGuardRules
                {
                    public static bool Check(int x) => x > 0;
                }
                """);

            using var verifyOut = new StringWriter();
            using var verifyErr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], verifyOut, verifyErr);

            Assert.Equal(1, exitCode);
            Assert.Contains("FP0001", verifyErr.ToString(), StringComparison.Ordinal);
            Assert.Contains("[generator]", verifyErr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
