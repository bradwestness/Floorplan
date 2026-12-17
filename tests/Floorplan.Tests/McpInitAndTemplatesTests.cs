using System.Diagnostics;
using System.Text.Json;
using Floorplan.Tool;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class McpInitAndTemplatesTests
{
    [Fact]
    public async Task Init_WithMcpFlag_CreatesValidMcpJsonAndIsIdempotent()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Without --mcp, .mcp.json is not created.
            using var firstOut = new StringWriter();
            using var firstErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], firstOut, firstErr));
            Assert.Empty(firstErr.ToString());
            Assert.False(File.Exists(Path.Combine(tempDir, ".mcp.json")));

            // With --mcp, .mcp.json is created with canonical mcpServers.floorplan entry.
            using var mcpOut = new StringWriter();
            using var mcpErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], mcpOut, mcpErr));
            Assert.Empty(mcpErr.ToString());
            Assert.Contains("CREATED", mcpOut.ToString(), StringComparison.Ordinal);
            Assert.Contains(".mcp.json (mcp)", mcpOut.ToString(), StringComparison.Ordinal);

            string mcpPath = Path.Combine(tempDir, ".mcp.json");
            Assert.True(File.Exists(mcpPath));
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(mcpPath)))
            {
                JsonElement entry = doc.RootElement.GetProperty("mcpServers").GetProperty("floorplan");
                Assert.Equal("dotnet", entry.GetProperty("command").GetString());
                string[] args = [.. entry.GetProperty("args").EnumerateArray().Select(static e => e.GetString() ?? string.Empty)];
                Assert.Equal(["fp", "mcp"], args);
            }

            // Second run with --mcp is idempotent.
            using var repeatOut = new StringWriter();
            using var repeatErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], repeatOut, repeatErr));
            Assert.Contains("UNCHANGED .mcp.json (mcp)", repeatOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_WithMcpFlag_SurgicallyMergesIntoExistingJsoncPreservingCommentsAndFormatting()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mcpPath = Path.Combine(tempDir, ".mcp.json");
            string existing = "{\r\n"
                + "    // Keep existing MCP servers\r\n"
                + "    \"mcpServers\": {\r\n"
                + "        /* Team server */\r\n"
                + "        \"github\": {\r\n"
                + "            \"command\": \"npx\",\r\n"
                + "            \"args\": [\"-y\", \"@modelcontextprotocol/server-github\"]\r\n"
                + "        }\r\n"
                + "    }\r\n"
                + "}\r\n";
            File.WriteAllText(mcpPath, existing);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], stdout, stderr));
            Assert.Empty(stderr.ToString());
            Assert.Contains("UPDATED   .mcp.json (mcp)", stdout.ToString(), StringComparison.Ordinal);

            string updated = File.ReadAllText(mcpPath);
            Assert.Contains("// Keep existing MCP servers\r\n", updated, StringComparison.Ordinal);
            Assert.Contains("/* Team server */\r\n", updated, StringComparison.Ordinal);
            Assert.Contains("\"github\"", updated, StringComparison.Ordinal);
            Assert.Contains("        \"floorplan\": {\r\n", updated, StringComparison.Ordinal);

            var readerOptions = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using JsonDocument doc = JsonDocument.Parse(updated, readerOptions);
            Assert.Equal("npx", doc.RootElement.GetProperty("mcpServers").GetProperty("github").GetProperty("command").GetString());
            Assert.Equal("dotnet", doc.RootElement.GetProperty("mcpServers").GetProperty("floorplan").GetProperty("command").GetString());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_WithMcpFlag_SupportsServersContainerAndCustomEntrySync()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mcpPath = Path.Combine(tempDir, ".mcp.json");
            File.WriteAllText(mcpPath, """
                {
                  "servers": {
                    "custom": {
                      "command": "node",
                      "args": ["server.js"]
                    }
                  }
                }
                """);

            // Merges into existing "servers" object without introducing "mcpServers".
            using var mergeOut = new StringWriter();
            using var mergeErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], mergeOut, mergeErr));
            Assert.Contains("UPDATED   .mcp.json (mcp)", mergeOut.ToString(), StringComparison.Ordinal);
            string merged = File.ReadAllText(mcpPath);
            Assert.DoesNotContain("\"mcpServers\"", merged, StringComparison.Ordinal);
            Assert.Contains("\"floorplan\"", merged, StringComparison.Ordinal);

            // Customize the floorplan entry: init --mcp without --sync preserves it; --sync updates it.
            string customized = merged.Replace("\"mcp\"", "\"mcp\", \"--no-download\"", StringComparison.Ordinal);
            File.WriteAllText(mcpPath, customized);

            using var existsOut = new StringWriter();
            using var existsErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], existsOut, existsErr));
            Assert.Contains("EXISTS", existsOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("--no-download", File.ReadAllText(mcpPath), StringComparison.Ordinal);

            using var syncOut = new StringWriter();
            using var syncErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp", "--sync"], syncOut, syncErr));
            Assert.Contains("UPDATED   .mcp.json (mcp)", syncOut.ToString(), StringComparison.Ordinal);
            string synced = File.ReadAllText(mcpPath);
            Assert.DoesNotContain("--no-download", synced, StringComparison.Ordinal);
            Assert.Contains("\"custom\"", synced, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_WithMcpFlag_HandlesRootInsertionInlineBracesAndInvalidJsonGracefully()
    {
        string tempDir = CreateTempDir();
        try
        {
            string mcpPath = Path.Combine(tempDir, ".mcp.json");

            // Root with unrelated properties gets mcpServers inserted cleanly.
            File.WriteAllText(mcpPath, "{\n  \"inputs\": []\n}\n");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], stdout, stderr));
                Assert.Contains("UPDATED   .mcp.json (mcp)", stdout.ToString(), StringComparison.Ordinal);
            }

            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(mcpPath)))
            {
                Assert.True(doc.RootElement.TryGetProperty("inputs", out _));
                Assert.Equal("dotnet", doc.RootElement.GetProperty("mcpServers").GetProperty("floorplan").GetProperty("command").GetString());
            }

            // Inline empty object and inline mcpServers object.
            McpConfigMerger.MergeResult inlineRoot = McpConfigMerger.Merge("{}", sync: false);
            Assert.Equal(McpConfigMerger.MergeOutcome.Updated, inlineRoot.Outcome);
            Assert.NotNull(inlineRoot.UpdatedContent);
            using (JsonDocument doc = JsonDocument.Parse(inlineRoot.UpdatedContent))
            {
                Assert.Equal("dotnet", doc.RootElement.GetProperty("mcpServers").GetProperty("floorplan").GetProperty("command").GetString());
            }

            McpConfigMerger.MergeResult inlineServers = McpConfigMerger.Merge("{\"mcpServers\": {}}", sync: false);
            Assert.Equal(McpConfigMerger.MergeOutcome.Updated, inlineServers.Outcome);
            Assert.NotNull(inlineServers.UpdatedContent);

            // Non-object / mismatched floorplan entries are preserved without --sync and replaced with --sync.
            string[] customVariants =
            [
                "{\"mcpServers\": {\"floorplan\": \"invalid\"}}",
                "{\"mcpServers\": {\"floorplan\": {\"command\": \"dotnet\", \"args\": \"not-array\"}}}",
                "{\"mcpServers\": {\"floorplan\": {\"command\": \"dotnet\", \"args\": [\"fp\", \"mcp\"], \"env\": {}}}}",
                "{\"mcpServers\": {\"floorplan\": {\"command\": \"other\", \"args\": [\"fp\", \"mcp\"]}}}",
                "{\"mcpServers\": {\"floorplan\": {\"command\": \"dotnet\", \"args\": [\"fp\", 123]}}}",
            ];
            foreach (string variant in customVariants)
            {
                Assert.Equal(McpConfigMerger.MergeOutcome.Exists, McpConfigMerger.Merge(variant, sync: false).Outcome);
                McpConfigMerger.MergeResult synced = McpConfigMerger.Merge(variant, sync: true);
                Assert.Equal(McpConfigMerger.MergeOutcome.Updated, synced.Outcome);
                Assert.NotNull(synced.UpdatedContent);
                Assert.Equal(McpConfigMerger.MergeOutcome.Unchanged, McpConfigMerger.Merge(synced.UpdatedContent, sync: false).Outcome);
            }

            // Invalid JSON & unexpected container types are safely skipped.
            Assert.Equal(McpConfigMerger.MergeOutcome.SkippedInvalidJson, McpConfigMerger.Merge("{ broken", sync: false).Outcome);
            Assert.Equal(McpConfigMerger.MergeOutcome.SkippedInvalidJson, McpConfigMerger.Merge("[]", sync: false).Outcome);
            Assert.Equal(McpConfigMerger.MergeOutcome.SkippedInvalidJson, McpConfigMerger.Merge("{}{}", sync: false).Outcome);

            // Leading UTF-8 BOM passed directly to Merge is handled without offset corruption.
            McpConfigMerger.MergeResult bomMerged = McpConfigMerger.Merge("\uFEFF{\n  \"mcpServers\": {}\n}\n", sync: false);
            Assert.Equal(McpConfigMerger.MergeOutcome.Updated, bomMerged.Outcome);
            Assert.NotNull(bomMerged.UpdatedContent);
            using (JsonDocument doc = JsonDocument.Parse(bomMerged.UpdatedContent))
            {
                Assert.Equal("dotnet", doc.RootElement.GetProperty("mcpServers").GetProperty("floorplan").GetProperty("command").GetString());
            }

            // Empty-string positional directory returns usage error (exit code 2) instead of throwing.
            using (var emptyOut = new StringWriter())
            using (var emptyErr = new StringWriter())
            {
                Assert.Equal(2, await Program.RunAsync(["init", ""], emptyOut, emptyErr));
                Assert.Contains("empty", emptyErr.ToString(), StringComparison.OrdinalIgnoreCase);
            }

            File.WriteAllText(mcpPath, "{\"mcpServers\": []}");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], stdout, stderr));
                Assert.Contains("SKIPPED", stdout.ToString(), StringComparison.Ordinal);
                Assert.Equal("{\"mcpServers\": []}", File.ReadAllText(mcpPath));
            }

            File.WriteAllText(mcpPath, "{\"servers\": 42}");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], stdout, stderr));
                Assert.Contains("SKIPPED", stdout.ToString(), StringComparison.Ordinal);
            }

            File.WriteAllText(mcpPath, "{ invalid");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--mcp"], stdout, stderr));
                Assert.Contains("SKIPPED", stdout.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Templates_InstantiateWithDotnetNewAndPassFloorplanVerification()
    {
        string repoRoot = LocateRepoRoot();
        string templatesDir = Path.Combine(repoRoot, "src", "Floorplan.Templates", "templates");
        Assert.True(Directory.Exists(templatesDir), $"Templates directory not found: {templatesDir}");

        string[] expectedShortNames = ["floorplan-lib", "floorplan-web", "floorplan-spec"];
        foreach (string shortName in expectedShortNames)
        {
            string manifestPath = Path.Combine(templatesDir, shortName, ".template.config", "template.json");
            Assert.True(File.Exists(manifestPath), $"Missing template manifest: {manifestPath}");
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            Assert.Equal(shortName, manifest.RootElement.GetProperty("shortName").GetString());
            Assert.False(string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("identity").GetString()));
        }

        string tempDir = CreateTempDir();
        string hiveDir = Path.Combine(tempDir, "hive");
        string outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(hiveDir);
        Directory.CreateDirectory(outDir);

        try
        {
            // Pack Floorplan.Templates with an explicit release version and install the resulting .nupkg.
            string packDir = Path.Combine(tempDir, "pkgs");
            Directory.CreateDirectory(packDir);
            string templatesProj = Path.Combine(repoRoot, "src", "Floorplan.Templates", "Floorplan.Templates.csproj");
            await RunDotnetAsync(["pack", templatesProj, "--no-restore", "-p:Version=0.9.0-test", "--output", packDir]);
            string nupkgPath = Path.Combine(packDir, "Floorplan.Templates.0.9.0-test.nupkg");
            Assert.True(File.Exists(nupkgPath), $"Packed template nupkg not found: {nupkgPath}");

            await RunDotnetAsync(["new", "install", nupkgPath, "--debug:custom-hive", hiveDir]);

            // 1. floorplan-lib without --mcp (hyphenated name + -f net11.0 short flag + stamped default version)
            string libNoMcpDir = Path.Combine(outDir, "billing-domain");
            await RunDotnetAsync(["new", "floorplan-lib", "-n", "billing-domain", "-f", "net11.0", "-o", libNoMcpDir, "--debug:custom-hive", hiveDir]);
            string libCsproj = File.ReadAllText(Path.Combine(libNoMcpDir, "billing-domain.csproj"));
            Assert.Contains("<TargetFramework>net11.0</TargetFramework>", libCsproj, StringComparison.Ordinal);
            Assert.Contains("<RootNamespace>billing_domain</RootNamespace>", libCsproj, StringComparison.Ordinal);
            Assert.Contains("Version=\"0.9.0-test\"", libCsproj, StringComparison.Ordinal);
            Assert.Contains("namespace billing_domain;", File.ReadAllText(Path.Combine(libNoMcpDir, "OrderRules.g.cs")), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(libNoMcpDir, ".mcp.json")));

            // 2. floorplan-lib with --mcp + floorplan-spec (hyphenated & dotted names)
            string libMcpDir = Path.Combine(outDir, "LoyaltyDomain");
            await RunDotnetAsync(["new", "floorplan-lib", "-n", "LoyaltyDomain", "--mcp", "-o", libMcpDir, "--debug:custom-hive", hiveDir]);
            Assert.True(File.Exists(Path.Combine(libMcpDir, ".mcp.json")));
            using (JsonDocument mcpDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(libMcpDir, ".mcp.json"))))
            {
                Assert.Equal("dotnet", mcpDoc.RootElement.GetProperty("mcpServers").GetProperty("floorplan").GetProperty("command").GetString());
            }

            await RunDotnetAsync(["new", "floorplan-spec", "-n", "my-points", "-ns", "LoyaltyDomain", "-o", libMcpDir, "--debug:custom-hive", hiveDir]);
            Assert.True(File.Exists(Path.Combine(libMcpDir, "my-points.cs.v.md")));
            string myPointsImpl = File.ReadAllText(Path.Combine(libMcpDir, "my-points.g.cs"));
            Assert.Contains("[FloorplanCore(\"my-points.cs.v.md\")]", myPointsImpl, StringComparison.Ordinal);
            Assert.Contains("public static class my_points", myPointsImpl, StringComparison.Ordinal);

            // 3. floorplan-web with hyphenated name + --mcp + floorplan-spec (dotted shell name)
            string webDir = Path.Combine(outDir, "my-shop");
            await RunDotnetAsync(["new", "floorplan-web", "-n", "my-shop", "--mcp", "-o", webDir, "--debug:custom-hive", hiveDir]);
            string slnx = File.ReadAllText(Path.Combine(webDir, "my-shop.slnx"));
            Assert.Contains("src/my-shop.Core/my-shop.Core.csproj", slnx, StringComparison.Ordinal);
            Assert.Contains("src/my-shop.Web/my-shop.Web.csproj", slnx, StringComparison.Ordinal);
            Assert.Contains("tests/my-shop.Tests/my-shop.Tests.csproj", slnx, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(webDir, ".mcp.json")));
            Assert.Contains("dotnet fp verify src/my-shop.Core --overflow", File.ReadAllText(Path.Combine(webDir, "AGENTS.md")), StringComparison.Ordinal);
            Assert.Contains("namespace my_shop.Core.Domain;", File.ReadAllText(Path.Combine(webDir, "src", "my-shop.Core", "Domain", "PricingRules.g.cs")), StringComparison.Ordinal);

            string shellDir = Path.Combine(webDir, "src", "my-shop.Core", "Shell");
            await RunDotnetAsync(["new", "floorplan-spec", "-n", "Audit.Shell", "-ns", "my_shop.Core.Shell", "-k", "shell", "-o", shellDir, "--debug:custom-hive", hiveDir]);
            Assert.True(File.Exists(Path.Combine(shellDir, "Audit.Shell.cs.v.md")));
            string auditShellImpl = File.ReadAllText(Path.Combine(shellDir, "Audit.Shell.g.cs"));
            Assert.Contains("[FloorplanShell(\"Audit.Shell.cs.v.md\")]", auditShellImpl, StringComparison.Ordinal);
            Assert.Contains("public sealed class Audit_Shell(", auditShellImpl, StringComparison.Ordinal);

            // 4. Verify scaffolded cores + shells directly with Roslyn + Z3 + --overflow + Markdown examples!
            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport libReport = await CoreProofRunner.VerifyDirectoryAsync(libMcpDir, solver, forceOverflowCheck: true);
            Assert.True(libReport.Passed, string.Join("\n", libReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(2, libReport.SpecsChecked);
            Assert.True(libReport.ProofsProved >= 8);
            Assert.Equal(7, libReport.ExampleRowsChecked);

            VerifyReport webCoreReport = await CoreProofRunner.VerifyDirectoryAsync(Path.Combine(webDir, "src", "my-shop.Core"), solver, forceOverflowCheck: true);
            Assert.True(webCoreReport.Passed, string.Join("\n", webCoreReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(3, webCoreReport.SpecsChecked);
            Assert.True(webCoreReport.ProofsProved >= 4);
            Assert.Equal(4, webCoreReport.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task RunDotnetAsync(string[] args)
    {
        string dotnetExe = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath
            ? hostPath
            : "dotnet";
        var startInfo = new ProcessStartInfo(dotnetExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        string[] outputs = await Task.WhenAll(stdoutTask, stderrTask);
        Assert.True(
            process.ExitCode == 0,
            $"dotnet {string.Join(' ', args)} failed ({process.ExitCode}):\nSTDOUT:\n{outputs[0]}\nSTDERR:\n{outputs[1]}");
    }

    private static string LocateRepoRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Floorplan.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Floorplan.slnx repository root.");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-mcp-tpl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
