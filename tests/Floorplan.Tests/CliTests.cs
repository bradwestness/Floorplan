using Floorplan.Tool;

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
        Assert.Contains("floorplan", verOut.ToString(), StringComparison.Ordinal);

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
            string goodSpec = Path.Combine(tempDir, "RefundRules.cs.md");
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

            string badSpec = Path.Combine(tempDir, "Broken.cs.md");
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
            Assert.Equal(1, await Program.RunAsync(["parse", Path.Combine(tempDir, "nope.cs.md")], missingOut, missingErr));
            Assert.Equal(1, await Program.RunAsync(["check", Path.Combine(tempDir, "nope-dir")], missingOut, missingErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
