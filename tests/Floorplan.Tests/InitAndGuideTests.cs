using Floorplan.Spec;
using Floorplan.Tool;

namespace Floorplan.Tests;

public sealed class InitAndGuideTests
{
    [Fact]
    public async Task Init_FreshDirectoryWithSample_CreatesExpectedFilesAndValidSampleSpec()
    {
        string tempDir = CreateTempDir();
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await Program.RunAsync(["init", tempDir, "--sample"], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());
            Assert.Contains("CREATED", stdout.ToString(), StringComparison.Ordinal);

            string gitAttributes = File.ReadAllText(Path.Combine(tempDir, ".gitattributes"));
            Assert.Contains("*.g.cs linguist-generated=true", gitAttributes, StringComparison.Ordinal);

            string skillPath = Path.Combine(tempDir, ".agents", "skills", "floorplan", "SKILL.md");
            Assert.True(File.Exists(skillPath));
            string skill = File.ReadAllText(skillPath);
            Assert.Contains("name: floorplan", skill, StringComparison.Ordinal);
            Assert.Contains("*.cs.md", skill, StringComparison.Ordinal);

            string agents = File.ReadAllText(Path.Combine(tempDir, "AGENTS.md"));
            Assert.Contains("<!-- floorplan:start -->", agents, StringComparison.Ordinal);
            Assert.Contains("<!-- floorplan:end -->", agents, StringComparison.Ordinal);

            string sampleSpecPath = Path.Combine(tempDir, "FloorplanSample", "RefundRules.cs.md");
            string sampleImplPath = Path.Combine(tempDir, "FloorplanSample", "RefundRules.g.cs");
            Assert.True(File.Exists(sampleSpecPath));
            Assert.True(File.Exists(sampleImplPath));

            FloorplanSpec parsed = SpecParser.Parse(File.ReadAllText(sampleSpecPath));
            Assert.Equal("Sample/RefundRules", parsed.Name);
            Assert.Single(parsed.Functions);

            // Second run without edits is completely idempotent
            using var secondOut = new StringWriter();
            using var secondErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--sample"], secondOut, secondErr));
            Assert.Contains("UNCHANGED", secondOut.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("CREATED", secondOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_ExistingRepo_PreservesUserContentAndSupportsSyncRefresh()
    {
        string tempDir = CreateTempDir();
        try
        {
            string gitAttributesPath = Path.Combine(tempDir, ".gitattributes");
            string agentsPath = Path.Combine(tempDir, "AGENTS.md");
            File.WriteAllText(gitAttributesPath, "*.sh text eol=lf");
            File.WriteAllText(agentsPath, "# Custom Agents\n\nExisting project rules.");

            using var firstOut = new StringWriter();
            using var firstErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], firstOut, firstErr));

            string updatedGitAttributes = File.ReadAllText(gitAttributesPath);
            Assert.Contains("*.sh text eol=lf", updatedGitAttributes, StringComparison.Ordinal);
            Assert.Contains("*.g.cs linguist-generated=true", updatedGitAttributes, StringComparison.Ordinal);

            string updatedAgents = File.ReadAllText(agentsPath);
            Assert.Contains("Existing project rules.", updatedAgents, StringComparison.Ordinal);
            Assert.Contains("<!-- floorplan:start -->", updatedAgents, StringComparison.Ordinal);

            // Simulate stale Floorplan block + stale skill file
            string skillPath = Path.Combine(tempDir, ".agents", "skills", "floorplan", "SKILL.md");
            File.WriteAllText(skillPath, "stale skill");
            File.WriteAllText(
                agentsPath,
                "# Custom Agents\n\n<!-- floorplan:start -->\nstale block\n<!-- floorplan:end -->\n\nFooter kept.");

            // Without --sync, reports EXISTS without overwriting
            using var dryOut = new StringWriter();
            using var dryErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], dryOut, dryErr));
            Assert.Contains("EXISTS", dryOut.ToString(), StringComparison.Ordinal);
            Assert.Equal("stale skill", File.ReadAllText(skillPath));

            // With --sync, refreshes skill & fenced block while preserving header/footer
            using var syncOut = new StringWriter();
            using var syncErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--sync"], syncOut, syncErr));
            Assert.Contains("UPDATED", syncOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("name: floorplan", File.ReadAllText(skillPath), StringComparison.Ordinal);

            string syncedAgents = File.ReadAllText(agentsPath);
            Assert.Contains("# Custom Agents", syncedAgents, StringComparison.Ordinal);
            Assert.Contains("Footer kept.", syncedAgents, StringComparison.Ordinal);
            Assert.DoesNotContain("stale block", syncedAgents, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_InvalidArguments_ReturnsUsageExitCode()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        Assert.Equal(2, await Program.RunAsync(["init", "--bogus"], stdout, stderr));
        Assert.Equal(2, await Program.RunAsync(["init", "dir1", "dir2"], stdout, stderr));
        Assert.Contains("Usage: dotnet fp init", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("all", "Floorplan Spec Format")]
    [InlineData("spec", "## Permissions")]
    [InlineData("core", "FP0002")]
    [InlineData("workflow", "dotnet fp init --sync")]
    public async Task Guide_KnownTopics_PrintsReference(string topic, string expectedSnippet)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(["guide", topic], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains(expectedSnippet, stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task Guide_DefaultAndInvalidArgs_ReturnExpectedExitCodes()
    {
        using var defaultOut = new StringWriter();
        using var defaultErr = new StringWriter();
        Assert.Equal(0, await Program.RunAsync(["guide"], defaultOut, defaultErr));
        Assert.Contains("Floorplan Spec Format", defaultOut.ToString(), StringComparison.Ordinal);

        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        Assert.Equal(2, await Program.RunAsync(["guide", "unknown"], badOut, badErr));
        Assert.Contains("Available topics", badErr.ToString(), StringComparison.Ordinal);

        Assert.Equal(2, await Program.RunAsync(["guide", "spec", "extra"], badOut, badErr));
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-init-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
