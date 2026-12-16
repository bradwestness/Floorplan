using Floorplan.Tool;

namespace Floorplan.Tests;

public sealed class CliTests
{
    [Fact]
    public void Run_Help_ReturnsZeroAndPrintsUsage()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = Program.Run(["--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("dotnet fp parse", stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public void Run_ParseAndCheck_OnValidSpecDirectory_Succeeds()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string specPath = Path.Combine(tempDir, "RefundRules.cs.md");
            File.WriteAllText(specPath, """
                # RefundRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `IsPositive(n: int) -> bool`
                - Returns `result == (n > 0)`
                """);

            using var parseOut = new StringWriter();
            using var parseErr = new StringWriter();
            Assert.Equal(0, Program.Run(["parse", specPath], parseOut, parseErr));
            Assert.Contains("\"Name\": \"RefundRules\"", parseOut.ToString(), StringComparison.Ordinal);

            using var checkOut = new StringWriter();
            using var checkErr = new StringWriter();
            Assert.Equal(0, Program.Run(["check", tempDir], checkOut, checkErr));
            Assert.Contains("OK", checkOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
