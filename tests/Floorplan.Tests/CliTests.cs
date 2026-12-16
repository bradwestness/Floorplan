using Floorplan.Tool;

namespace Floorplan.Tests;

public sealed class CliTests
{
    [Fact]
    public void Run_HelpVersionAndUnknownCommand_ReturnExpectedExitCodes()
    {
        using var helpOut = new StringWriter();
        using var helpErr = new StringWriter();
        Assert.Equal(0, Program.Run(["--help"], helpOut, helpErr));
        Assert.Contains("dotnet fp parse", helpOut.ToString(), StringComparison.Ordinal);
        Assert.Empty(helpErr.ToString());

        using var verOut = new StringWriter();
        using var verErr = new StringWriter();
        Assert.Equal(0, Program.Run(["--version"], verOut, verErr));
        Assert.Contains("floorplan", verOut.ToString(), StringComparison.Ordinal);

        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        Assert.Equal(2, Program.Run(["bogus"], badOut, badErr));
        Assert.Contains("Unknown command", badErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ParseAndCheck_CoverSuccessAndFailurePaths()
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
            Assert.Equal(0, Program.Run(["parse", goodSpec], parseOut, parseErr));
            Assert.Contains("\"Name\": \"RefundRules\"", parseOut.ToString(), StringComparison.Ordinal);

            using var checkFileOut = new StringWriter();
            using var checkFileErr = new StringWriter();
            Assert.Equal(0, Program.Run(["check", goodSpec], checkFileOut, checkFileErr));
            Assert.Contains("OK", checkFileOut.ToString(), StringComparison.Ordinal);

            using var checkDirOut = new StringWriter();
            using var checkDirErr = new StringWriter();
            Assert.Equal(0, Program.Run(["check", tempDir], checkDirOut, checkDirErr));
            Assert.Contains("OK", checkDirOut.ToString(), StringComparison.Ordinal);

            string badSpec = Path.Combine(tempDir, "Broken.cs.md");
            File.WriteAllText(badSpec, "## Permissions\n- Only: `pure`\n");

            using var badParseOut = new StringWriter();
            using var badParseErr = new StringWriter();
            Assert.Equal(1, Program.Run(["parse", badSpec], badParseOut, badParseErr));
            Assert.Contains("Missing top-level", badParseErr.ToString(), StringComparison.Ordinal);

            using var badCheckOut = new StringWriter();
            using var badCheckErr = new StringWriter();
            Assert.Equal(1, Program.Run(["check", tempDir], badCheckOut, badCheckErr));
            Assert.Contains("FAIL", badCheckErr.ToString(), StringComparison.Ordinal);

            using var missingOut = new StringWriter();
            using var missingErr = new StringWriter();
            Assert.Equal(2, Program.Run(["parse"], missingOut, missingErr));
            Assert.Equal(1, Program.Run(["parse", Path.Combine(tempDir, "nope.cs.md")], missingOut, missingErr));
            Assert.Equal(1, Program.Run(["check", Path.Combine(tempDir, "nope-dir")], missingOut, missingErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
