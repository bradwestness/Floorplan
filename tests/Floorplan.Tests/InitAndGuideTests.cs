using System.Diagnostics;
using System.Text.Json;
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

            string vsCodeSettingsPath = Path.Combine(tempDir, ".vscode", "settings.json");
            Assert.True(File.Exists(vsCodeSettingsPath));
            using (JsonDocument settingsDoc = JsonDocument.Parse(File.ReadAllText(vsCodeSettingsPath)))
            {
                Assert.True(settingsDoc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
                Assert.Equal(
                    "${capture}.g.cs, ${capture}.*.g.cs",
                    settingsDoc.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
            }

            string skillPath = Path.Combine(tempDir, ".agents", "skills", "floorplan", "SKILL.md");
            Assert.True(File.Exists(skillPath));
            string skill = File.ReadAllText(skillPath);
            Assert.Contains("name: floorplan", skill, StringComparison.Ordinal);
            Assert.Contains("*.cs.v.md", skill, StringComparison.Ordinal);

            string agents = File.ReadAllText(Path.Combine(tempDir, "AGENTS.md"));
            Assert.Contains("<!-- floorplan:start -->", agents, StringComparison.Ordinal);
            Assert.Contains("<!-- floorplan:end -->", agents, StringComparison.Ordinal);

            string sampleSpecPath = Path.Combine(tempDir, "FloorplanSample", "RefundRules.cs.v.md");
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

    [Fact]
    public async Task Init_VsCodeSettings_MergesExistingPreservesUserPatternsHandlesSyncAndSkipsInvalidJson()
    {
        string tempDir = CreateTempDir();
        try
        {
            string vsCodeDir = Path.Combine(tempDir, ".vscode");
            Directory.CreateDirectory(vsCodeDir);
            string settingsPath = Path.Combine(vsCodeDir, "settings.json");

            // 1) Existing JSONC with user keys and other file-nesting patterns
            File.WriteAllText(settingsPath, """
                {
                  // User comment
                  "editor.formatOnSave": true,
                  "explorer.fileNesting.patterns": {
                    "*.razor": "${capture}.razor.cs",
                  }
                }
                """);

            using var firstOut = new StringWriter();
            using var firstErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], firstOut, firstErr));
            Assert.Contains("UPDATED   .vscode/settings.json", firstOut.ToString(), StringComparison.Ordinal);

            string mergedRaw = File.ReadAllText(settingsPath);
            Assert.Contains("// User comment", mergedRaw, StringComparison.Ordinal);

            var jsoncOptions = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            using (JsonDocument merged = JsonDocument.Parse(mergedRaw, jsoncOptions))
            {
                Assert.True(merged.RootElement.GetProperty("editor.formatOnSave").GetBoolean());
                Assert.True(merged.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
                JsonElement patterns = merged.RootElement.GetProperty("explorer.fileNesting.patterns");
                Assert.Equal("${capture}.razor.cs", patterns.GetProperty("*.razor").GetString());
                Assert.Equal("${capture}.g.cs, ${capture}.*.g.cs", patterns.GetProperty("*.cs.v.md").GetString());
            }

            // Re-running init on the merged JSONC file is idempotent and leaves comments intact
            using var rerunOut = new StringWriter();
            using var rerunErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], rerunOut, rerunErr));
            Assert.Contains("UNCHANGED .vscode/settings.json", rerunOut.ToString(), StringComparison.Ordinal);
            Assert.Equal(mergedRaw, File.ReadAllText(settingsPath));

            // 2) Custom *.cs.v.md pattern preserved without --sync, refreshed with --sync
            File.WriteAllText(settingsPath, """
                {
                  "explorer.fileNesting.enabled": true,
                  "explorer.fileNesting.patterns": {
                    "*.cs.v.md": "${capture}.g.cs"
                  }
                }
                """);

            using var keepOut = new StringWriter();
            using var keepErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], keepOut, keepErr));
            Assert.Contains("EXISTS    .vscode/settings.json", keepOut.ToString(), StringComparison.Ordinal);

            using var syncOut = new StringWriter();
            using var syncErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--sync"], syncOut, syncErr));
            Assert.Contains("UPDATED   .vscode/settings.json", syncOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("${capture}.*.g.cs", File.ReadAllText(settingsPath), StringComparison.Ordinal);

            // 3) Unexpected patterns type & malformed JSON are safely skipped without crashing or overwriting
            const string badTypeJson = "{\"explorer.fileNesting.patterns\": 42}";
            File.WriteAllText(settingsPath, badTypeJson);
            using var badTypeOut = new StringWriter();
            using var badTypeErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], badTypeOut, badTypeErr));
            Assert.Contains("SKIPPED   .vscode/settings.json", badTypeOut.ToString(), StringComparison.Ordinal);
            Assert.Equal(badTypeJson, File.ReadAllText(settingsPath));

            const string invalidJson = "{ not valid json";
            File.WriteAllText(settingsPath, invalidJson);
            using var invalidOut = new StringWriter();
            using var invalidErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], invalidOut, invalidErr));
            Assert.Contains("SKIPPED   .vscode/settings.json", invalidOut.ToString(), StringComparison.Ordinal);
            Assert.Equal(invalidJson, File.ReadAllText(settingsPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AnalyzersTargets_AutoNestsGeneratedFilesUnderSiblingSpecsAndRespectsOptOut()
    {
        string tempDir = CreateTempDir();
        try
        {
            string targetsPath = Path.Combine(
                FindRepoRoot(),
                "src",
                "Floorplan.Analyzers",
                "buildTransitive",
                "Floorplan.Analyzers.targets");
            Assert.True(File.Exists(targetsPath));

            string sliceDir = Path.Combine(tempDir, "Orders");
            Directory.CreateDirectory(sliceDir);
            File.WriteAllText(Path.Combine(sliceDir, "RefundRules.cs.v.md"), "# Orders/RefundRules\n");
            File.WriteAllText(Path.Combine(sliceDir, "RefundRules.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "RefundRules.Guards.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "Unrelated.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "CustomNested.cs.v.md"), "# Orders/CustomNested\n");
            File.WriteAllText(Path.Combine(sliceDir, "CustomNested.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "Option`1.cs.v.md"), "# Orders/Option`1\n");
            File.WriteAllText(Path.Combine(sliceDir, "Option`1.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "Option`1.Guards.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "Order's.cs.v.md"), "# Orders/Order's\n");
            File.WriteAllText(Path.Combine(sliceDir, "Order's.g.cs"), "namespace Orders;\n");
            File.WriteAllText(Path.Combine(sliceDir, "Order's.Guards.g.cs"), "namespace Orders;\n");

            string apostropheDir = Path.Combine(tempDir, "Sub'Dir");
            Directory.CreateDirectory(apostropheDir);
            File.WriteAllText(Path.Combine(apostropheDir, "Foo (1), Bar.cs.v.md"), "# Sub/Foo\n");
            File.WriteAllText(Path.Combine(apostropheDir, "Foo (1), Bar.g.cs"), "namespace Sub;\n");

            string csprojPath = Path.Combine(tempDir, "NestingCheck.csproj");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Update="Orders\CustomNested.g.cs">
                      <DependentUpon>ManualParent.cs</DependentUpon>
                    </Compile>
                  </ItemGroup>
                  <Import Project="{targetsPath}" />
                </Project>
                """);

            Dictionary<string, string> enabledMap = EvaluateCompileDependentUpon(csprojPath, disableAutoNest: false);
            Assert.Equal("RefundRules.cs.v.md", enabledMap["Orders/RefundRules.g.cs"]);
            Assert.Equal("RefundRules.cs.v.md", enabledMap["Orders/RefundRules.Guards.g.cs"]);
            Assert.Equal(string.Empty, enabledMap["Orders/Unrelated.g.cs"]);
            Assert.Equal("ManualParent.cs", enabledMap["Orders/CustomNested.g.cs"]);
            Assert.Equal("Option`1.cs.v.md", enabledMap["Orders/Option`1.g.cs"]);
            Assert.Equal("Option`1.cs.v.md", enabledMap["Orders/Option`1.Guards.g.cs"]);
            Assert.Equal("Order's.cs.v.md", enabledMap["Orders/Order's.g.cs"]);
            Assert.Equal("Order's.cs.v.md", enabledMap["Orders/Order's.Guards.g.cs"]);
            Assert.Equal("Foo (1), Bar.cs.v.md", enabledMap["Sub'Dir/Foo (1), Bar.g.cs"]);

            Dictionary<string, string> disabledMap = EvaluateCompileDependentUpon(csprojPath, disableAutoNest: true);
            Assert.Equal(string.Empty, disabledMap["Orders/RefundRules.g.cs"]);
            Assert.Equal(string.Empty, disabledMap["Orders/RefundRules.Guards.g.cs"]);
            Assert.Equal(string.Empty, disabledMap["Orders/Option`1.g.cs"]);
            Assert.Equal(string.Empty, disabledMap["Orders/Order's.Guards.g.cs"]);
            Assert.Equal("ManualParent.cs", disabledMap["Orders/CustomNested.g.cs"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Init_VsCodeSettings_PreservesCommentsSpecialCharsAndDuplicateKeys()
    {
        string tempDir = CreateTempDir();
        try
        {
            string vsCodeDir = Path.Combine(tempDir, ".vscode");
            Directory.CreateDirectory(vsCodeDir);
            string settingsPath = Path.Combine(vsCodeDir, "settings.json");

            const string original = """
                // Top-level workspace notes
                {
                  /* Multi-line
                     team comment */
                  "[c++]": {
                    "editor.fontFamily": "'Cascadia Code', monospace",
                    "editor.fontLigatures": "'ss01', 'cv01'"
                  },
                  "editor.tabSize": 2,
                  "editor.tabSize": 4,
                  "terminal.integrated.env.linux": {
                    "EXPR": "a && b < c > d — 日本語"
                  } // inline trailing comment on last property
                }
                """;
            File.WriteAllText(settingsPath, original);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir], stdout, stderr));
            Assert.Contains("UPDATED   .vscode/settings.json", stdout.ToString(), StringComparison.Ordinal);

            string updated = File.ReadAllText(settingsPath);
            Assert.Contains("// Top-level workspace notes", updated, StringComparison.Ordinal);
            Assert.Contains("/* Multi-line", updated, StringComparison.Ordinal);
            Assert.Contains("// inline trailing comment on last property", updated, StringComparison.Ordinal);
            Assert.Contains("\"[c++]\"", updated, StringComparison.Ordinal);
            Assert.Contains("\"'Cascadia Code', monospace\"", updated, StringComparison.Ordinal);
            Assert.Contains("\"a && b < c > d — 日本語\"", updated, StringComparison.Ordinal);
            Assert.DoesNotContain("\\u002B", updated, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\\u0027", updated, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\\u0026", updated, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\\u003C", updated, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\r\n", updated, StringComparison.Ordinal);

            var jsoncOptions = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            using JsonDocument parsed = JsonDocument.Parse(updated, jsoncOptions);
            Assert.True(parsed.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
            Assert.Equal(
                "${capture}.g.cs, ${capture}.*.g.cs",
                parsed.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
            Assert.Equal(4, parsed.RootElement.GetProperty("editor.tabSize").GetInt32());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void VsCodeSettingsMerger_HandlesFreshLfCrlfInlineObjectsAndDuplicateKeys()
    {
        var jsoncOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        // 1) Fresh settings always use deterministic LF endings without HTML escaping
        string fresh = VsCodeSettingsMerger.BuildFreshSettingsJson();
        Assert.DoesNotContain("\r", fresh, StringComparison.Ordinal);
        Assert.EndsWith("\n", fresh, StringComparison.Ordinal);
        using (JsonDocument doc = JsonDocument.Parse(fresh))
        {
            Assert.True(doc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
            Assert.Equal(
                FloorplanGuide.VsCodeFileNestingValue,
                doc.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
        }

        // 2) Existing CRLF file keeps pure CRLF on every line (no mixed CRLF/LF)
        const string crlfInput = "{\r\n  // comment\r\n  \"editor.formatOnSave\": true /* , */\r\n}\r\n";
        VsCodeSettingsMerger.MergeResult crlfMerged = VsCodeSettingsMerger.Merge(crlfInput, sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, crlfMerged.Outcome);
        Assert.NotNull(crlfMerged.UpdatedContent);
        Assert.Contains("// comment", crlfMerged.UpdatedContent, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", crlfMerged.UpdatedContent.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        using (JsonDocument doc = JsonDocument.Parse(crlfMerged.UpdatedContent, jsoncOptions))
        {
            Assert.True(doc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
            Assert.Equal(
                FloorplanGuide.VsCodeFileNestingValue,
                doc.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
        }

        // 3) Inline empty & compact single-line objects with nested patterns
        foreach (string compact in new[] { "{}", "{ }", "{ /* note */ }", "{\"explorer.fileNesting.patterns\":{\"*.razor\":\"x\"}}" })
        {
            VsCodeSettingsMerger.MergeResult merged = VsCodeSettingsMerger.Merge(compact, sync: false);
            Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, merged.Outcome);
            Assert.NotNull(merged.UpdatedContent);
            using JsonDocument doc = JsonDocument.Parse(merged.UpdatedContent, jsoncOptions);
            Assert.True(doc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
            Assert.Equal(
                FloorplanGuide.VsCodeFileNestingValue,
                doc.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
        }

        // 4) Tab-indented and 4-space-indented files preserve indentation style
        VsCodeSettingsMerger.MergeResult tabMerged = VsCodeSettingsMerger.Merge("{\n\t\"a\": 1\n}\n", sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, tabMerged.Outcome);
        Assert.Contains("\n\t\"explorer.fileNesting.enabled\": true", tabMerged.UpdatedContent, StringComparison.Ordinal);

        VsCodeSettingsMerger.MergeResult fourSpaceMerged = VsCodeSettingsMerger.Merge("{\n    \"a\": 1\n}\n", sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, fourSpaceMerged.Outcome);
        Assert.Contains("\n    \"explorer.fileNesting.enabled\": true", fourSpaceMerged.UpdatedContent, StringComparison.Ordinal);

        // 5) Duplicate patterns keys follow VS Code last-wins semantics without throwing
        const string dupPatternsObjectWins = """
            {
              "explorer.fileNesting.enabled": false,
              "explorer.fileNesting.patterns": 42,
              "explorer.fileNesting.patterns": {
                "*.cs.v.md": "old",
                "*.cs.v.md": [1, 2]
              }
            }
            """;
        VsCodeSettingsMerger.MergeResult keepDup = VsCodeSettingsMerger.Merge(dupPatternsObjectWins, sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Exists, keepDup.Outcome);

        VsCodeSettingsMerger.MergeResult syncDup = VsCodeSettingsMerger.Merge(dupPatternsObjectWins, sync: true);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, syncDup.Outcome);
        Assert.NotNull(syncDup.UpdatedContent);
        using (JsonDocument doc = JsonDocument.Parse(syncDup.UpdatedContent, jsoncOptions))
        {
            Assert.False(doc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
            Assert.Equal(
                FloorplanGuide.VsCodeFileNestingValue,
                doc.RootElement.GetProperty("explorer.fileNesting.patterns").GetProperty("*.cs.v.md").GetString());
        }

        const string dupPatternsInvalidWins = "{\"explorer.fileNesting.patterns\": {}, \"explorer.fileNesting.patterns\": 42}";
        Assert.Equal(
            VsCodeSettingsMerger.MergeOutcome.SkippedUnexpectedPatternsType,
            VsCodeSettingsMerger.Merge(dupPatternsInvalidWins, sync: false).Outcome);

        // 6) Non-object roots, empty inputs, and trailing tokens are cleanly skipped
        foreach (string invalid in new[] { "", "   // only comment", "[]", "\"str\"", "{} {}", "{} garbage" })
        {
            Assert.Equal(
                VsCodeSettingsMerger.MergeOutcome.SkippedInvalidJson,
                VsCodeSettingsMerger.Merge(invalid, sync: false).Outcome);
        }

        // 7) Trailing comma inside a line comment does not suppress real comma insertion
        const string commentComma = "{\n  \"a\": 1 // ,\n}\n";
        VsCodeSettingsMerger.MergeResult commentCommaMerged = VsCodeSettingsMerger.Merge(commentComma, sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, commentCommaMerged.Outcome);
        Assert.NotNull(commentCommaMerged.UpdatedContent);
        using (JsonDocument doc = JsonDocument.Parse(commentCommaMerged.UpdatedContent, jsoncOptions))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("a").GetInt32());
            Assert.True(doc.RootElement.GetProperty("explorer.fileNesting.enabled").GetBoolean());
        }
    }

    [Fact]
    public async Task Init_VsCodeSettings_HandlesUnpairedUtf16SurrogateEscapesWithoutCrashing()
    {
        // Unpaired surrogates in root property names, pattern keys, or the *.cs.v.md value
        // must cleanly yield SkippedInvalidJson instead of throwing InvalidOperationException.
        foreach (string malformed in new[]
                 {
                     "{\"\\uD800\": true}",
                     "{\"\\uDC00\": true}",
                     "{\"explorer.fileNesting.patterns\": {\"\\uD800\": \"x\"}}",
                     "{\"explorer.fileNesting.patterns\": {\"*.cs.v.md\": \"\\uD800\"}}",
                 })
        {
            Assert.Equal(
                VsCodeSettingsMerger.MergeOutcome.SkippedInvalidJson,
                VsCodeSettingsMerger.Merge(malformed, sync: false).Outcome);
        }

        // Unrelated pattern values are neither unescaped nor allocated, so an unpaired surrogate
        // in another pattern entry is preserved byte-for-byte while Floorplan nesting is added.
        const string unrelatedSurrogateValue = "{\n  \"explorer.fileNesting.patterns\": {\n    \"*.foo\": \"\\uD800\"\n  }\n}\n";
        VsCodeSettingsMerger.MergeResult merged = VsCodeSettingsMerger.Merge(unrelatedSurrogateValue, sync: false);
        Assert.Equal(VsCodeSettingsMerger.MergeOutcome.Updated, merged.Outcome);
        Assert.NotNull(merged.UpdatedContent);
        Assert.Contains("\"*.foo\": \"\\uD800\"", merged.UpdatedContent, StringComparison.Ordinal);
        Assert.Contains("\"*.cs.v.md\": \"${capture}.g.cs, ${capture}.*.g.cs\"", merged.UpdatedContent, StringComparison.Ordinal);
        Assert.Contains("\"explorer.fileNesting.enabled\": true", merged.UpdatedContent, StringComparison.Ordinal);

        // End-to-end `dotnet fp init` skips malformed settings without crashing and still writes skill & AGENTS.md.
        string tempDir = CreateTempDir();
        try
        {
            string vsCodeDir = Path.Combine(tempDir, ".vscode");
            Directory.CreateDirectory(vsCodeDir);
            string settingsPath = Path.Combine(vsCodeDir, "settings.json");
            const string badSettings = "{\"\\uD800\": true}";
            File.WriteAllText(settingsPath, badSettings);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["init", tempDir], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());
            Assert.Contains("SKIPPED   .vscode/settings.json", stdout.ToString(), StringComparison.Ordinal);
            Assert.Equal(badSettings, File.ReadAllText(settingsPath));
            Assert.True(File.Exists(Path.Combine(tempDir, ".agents", "skills", "floorplan", "SKILL.md")));
            Assert.True(File.Exists(Path.Combine(tempDir, "AGENTS.md")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static Dictionary<string, string> EvaluateCompileDependentUpon(string csprojPath, bool disableAutoNest)
    {
        string extraProp = disableAutoNest ? " -p:FloorplanAutoNestGeneratedFiles=false" : string.Empty;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"msbuild \"{csprojPath}\" -nologo -getItem:Compile{extraProp}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };

        Assert.True(process.Start());
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "dotnet msbuild timed out");
        Assert.True(process.ExitCode == 0, $"dotnet msbuild failed ({process.ExitCode}): {stderr}\n{stdout}");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(stdout);
        foreach (JsonElement item in doc.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray())
        {
            string identity = (item.GetProperty("Identity").GetString() ?? string.Empty).Replace('\\', '/');
            string dependentUpon = item.TryGetProperty("DependentUpon", out JsonElement dep)
                ? dep.GetString() ?? string.Empty
                : string.Empty;
            map[identity] = dependentUpon;
        }

        return map;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Floorplan.slnx")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate Floorplan.slnx above test output directory.");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-init-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
