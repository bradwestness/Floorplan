namespace Floorplan.Tool;

/// <summary>
/// Bootstraps or refreshes Floorplan conventions in a target repository
/// (<c>.gitattributes</c>, <c>.vscode/settings.json</c> file nesting, <c>.agents/skills/floorplan/SKILL.md</c>,
/// <c>AGENTS.md</c>, optional <c>.mcp.json</c> registration, and optional starter slice).
/// </summary>
internal static class InitCommand
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseArgs(args, out InitOptions options, out string? error))
        {
            stderr.WriteLine(error);
            stderr.WriteLine("Usage: dotnet fp init [directory] [--sync] [--sample] [--mcp]");
            return 2;
        }

        string fullDir = Path.GetFullPath(options.TargetDir);
        Directory.CreateDirectory(fullDir);

        WriteStatus(stdout, "gitattributes", EnsureGitAttributes(fullDir));
        WriteStatus(stdout, "ide-nesting", EnsureVsCodeNesting(fullDir, options.Sync));
        WriteStatus(stdout, "skill", EnsureSkillFile(fullDir, options.Sync));
        WriteStatus(stdout, "agents", EnsureAgentsFile(fullDir, options.Sync));

        if (options.IncludeMcp)
        {
            WriteStatus(stdout, "mcp", EnsureMcpConfig(fullDir, options.Sync));
        }

        if (options.IncludeSample)
        {
            WriteStatus(stdout, "sample-spec", EnsureSampleFile(fullDir, "FloorplanSample/RefundRules.cs.v.md", FloorplanGuide.SampleSpec));
            WriteStatus(stdout, "sample-impl", EnsureSampleFile(fullDir, "FloorplanSample/RefundRules.g.cs", FloorplanGuide.SampleImplementation));
        }

        stdout.WriteLine();
        stdout.WriteLine("Floorplan initialized. Run 'dotnet fp guide' for the spec & workflow reference.");
        return 0;
    }

    private static bool TryParseArgs(
        string[] args,
        out InitOptions options,
        out string? error)
    {
        string targetDir = ".";
        bool sync = false;
        bool includeSample = false;
        bool includeMcp = false;
        error = null;
        bool hasDir = false;

        foreach (string arg in args)
        {
            if (string.IsNullOrWhiteSpace(arg))
            {
                error = "Target directory cannot be empty.";
                options = default;
                return false;
            }

            if (arg is "--sync" or "--force")
            {
                sync = true;
            }
            else if (arg == "--sample")
            {
                includeSample = true;
            }
            else if (arg == "--mcp")
            {
                includeMcp = true;
            }
            else if (arg.StartsWith('-'))
            {
                error = $"Unknown option '{arg}' for 'init'.";
                options = default;
                return false;
            }
            else if (hasDir)
            {
                error = $"Unexpected extra argument '{arg}' for 'init'.";
                options = default;
                return false;
            }
            else
            {
                targetDir = arg;
                hasDir = true;
            }
        }

        options = new InitOptions(targetDir, sync, includeSample, includeMcp);
        return true;
    }

    private readonly record struct InitOptions(string TargetDir, bool Sync, bool IncludeSample, bool IncludeMcp);

    private static (string Action, string RelativePath) EnsureGitAttributes(string rootDir)
    {
        const string relativePath = ".gitattributes";
        string fullPath = Path.Combine(rootDir, relativePath);

        if (!File.Exists(fullPath))
        {
            string fresh = string.Join(
                '\n',
                "* text=auto",
                string.Empty,
                "# Collapse generated and agent-authored *.g.cs files in PR diffs",
                FloorplanGuide.GitAttributesRule,
                string.Empty);
            File.WriteAllText(fullPath, fresh);
            return ("CREATED", relativePath);
        }

        string existing = File.ReadAllText(fullPath);
        if (HasLinguistGeneratedRule(existing))
        {
            return ("UNCHANGED", relativePath);
        }

        string separator = existing.Length == 0 || existing.EndsWith('\n') ? "\n" : "\n\n";
        string updated = existing
            + separator
            + "# Collapse generated and agent-authored *.g.cs files in PR diffs\n"
            + FloorplanGuide.GitAttributesRule
            + "\n";
        File.WriteAllText(fullPath, updated);
        return ("UPDATED", relativePath);
    }

    private static bool HasLinguistGeneratedRule(string gitAttributes)
    {
        foreach (string rawLine in gitAttributes.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("*.g.cs", StringComparison.Ordinal)
                && line.Contains("linguist-generated=true", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static (string Action, string RelativePath) EnsureVsCodeNesting(string rootDir, bool sync)
    {
        const string relativePath = ".vscode/settings.json";
        string fullPath = Path.Combine(rootDir, ".vscode", "settings.json");

        if (!File.Exists(fullPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? rootDir);
            File.WriteAllText(fullPath, VsCodeSettingsMerger.BuildFreshSettingsJson());
            return ("CREATED", relativePath);
        }

        VsCodeSettingsMerger.MergeResult result = VsCodeSettingsMerger.Merge(File.ReadAllText(fullPath), sync);
        switch (result.Outcome)
        {
            case VsCodeSettingsMerger.MergeOutcome.Updated:
                File.WriteAllText(fullPath, result.UpdatedContent);
                return ("UPDATED", relativePath);
            case VsCodeSettingsMerger.MergeOutcome.Unchanged:
                return ("UNCHANGED", relativePath);
            case VsCodeSettingsMerger.MergeOutcome.Exists:
                return ("EXISTS", $"{relativePath} (pass --sync to refresh *.cs.v.md nesting)");
            case VsCodeSettingsMerger.MergeOutcome.SkippedUnexpectedPatternsType:
                return ("SKIPPED", $"{relativePath} (unexpected '{VsCodeSettingsMerger.NestingPatternsKey}' value)");
            default:
                return ("SKIPPED", $"{relativePath} (could not parse existing JSON)");
        }
    }

    private static (string Action, string RelativePath) EnsureSkillFile(string rootDir, bool sync)
    {
        const string relativePath = ".agents/skills/floorplan/SKILL.md";
        string fullPath = Path.Combine(rootDir, ".agents", "skills", "floorplan", "SKILL.md");
        string desired = FloorplanGuide.BuildSkillMarkdown();

        bool exists = File.Exists(fullPath);
        bool matches = exists && string.Equals(File.ReadAllText(fullPath), desired, StringComparison.Ordinal);
        ManagedFileAction action = CliRoutingRules.DecideManagedFileAction(exists, matches, sync);

        if (action == ManagedFileAction.Unchanged)
        {
            return ("UNCHANGED", relativePath);
        }

        if (action == ManagedFileAction.KeepExisting)
        {
            return ("EXISTS", $"{relativePath} (pass --sync to refresh)");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? rootDir);
        File.WriteAllText(fullPath, desired);
        return (action == ManagedFileAction.Create ? "CREATED" : "UPDATED", relativePath);
    }

    private static (string Action, string RelativePath) EnsureAgentsFile(string rootDir, bool sync)
    {
        const string relativePath = "AGENTS.md";
        string fullPath = Path.Combine(rootDir, relativePath);
        string snippet = FloorplanGuide.AgentsSnippet;

        if (!File.Exists(fullPath))
        {
            File.WriteAllText(fullPath, $"# AGENTS.md\n\n{snippet}\n");
            return ("CREATED", relativePath);
        }

        string existing = File.ReadAllText(fullPath);
        int startIndex = existing.IndexOf(FloorplanGuide.AgentsMarkerStart, StringComparison.Ordinal);
        int endIndex = startIndex >= 0
            ? existing.IndexOf(FloorplanGuide.AgentsMarkerEnd, startIndex, StringComparison.Ordinal)
            : -1;

        if (startIndex >= 0 && endIndex > startIndex)
        {
            int endAfterMarker = endIndex + FloorplanGuide.AgentsMarkerEnd.Length;
            bool matches = string.Equals(existing[startIndex..endAfterMarker], snippet, StringComparison.Ordinal);
            ManagedFileAction action = CliRoutingRules.DecideManagedFileAction(fileExists: true, matches, sync);

            if (action == ManagedFileAction.Unchanged)
            {
                return ("UNCHANGED", relativePath);
            }

            if (action == ManagedFileAction.KeepExisting)
            {
                return ("EXISTS", $"{relativePath} (pass --sync to refresh Floorplan section)");
            }

            string replaced = string.Concat(existing[..startIndex], snippet, existing[endAfterMarker..]);
            File.WriteAllText(fullPath, replaced);
            return ("UPDATED", relativePath);
        }

        string separator = existing.Length == 0 || existing.EndsWith('\n') ? "\n" : "\n\n";
        File.WriteAllText(fullPath, $"{existing}{separator}{snippet}\n");
        return ("UPDATED", relativePath);
    }

    private static (string Action, string RelativePath) EnsureMcpConfig(string rootDir, bool sync)
    {
        const string relativePath = ".mcp.json";
        string fullPath = Path.Combine(rootDir, relativePath);

        if (!File.Exists(fullPath))
        {
            File.WriteAllText(fullPath, McpConfigMerger.BuildFreshConfigJson());
            return ("CREATED", relativePath);
        }

        McpConfigMerger.MergeResult result = McpConfigMerger.Merge(File.ReadAllText(fullPath), sync);
        switch (result.Outcome)
        {
            case McpConfigMerger.MergeOutcome.Updated:
                File.WriteAllText(fullPath, result.UpdatedContent);
                return ("UPDATED", relativePath);
            case McpConfigMerger.MergeOutcome.Unchanged:
                return ("UNCHANGED", relativePath);
            case McpConfigMerger.MergeOutcome.Exists:
                return ("EXISTS", $"{relativePath} (pass --sync to refresh '{McpConfigMerger.FloorplanServerKey}' MCP server)");
            case McpConfigMerger.MergeOutcome.SkippedUnexpectedServersType:
                return ("SKIPPED", $"{relativePath} (unexpected '{McpConfigMerger.McpServersKey}' / '{McpConfigMerger.ServersKey}' value)");
            default:
                return ("SKIPPED", $"{relativePath} (could not parse existing JSON)");
        }
    }

    private static (string Action, string RelativePath) EnsureSampleFile(string rootDir, string relativePath, string content)
    {
        string fullPath = Path.Combine(rootDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(fullPath))
        {
            return ("UNCHANGED", relativePath);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath) ?? rootDir);
        File.WriteAllText(fullPath, content + "\n");
        return ("CREATED", relativePath);
    }

    private static void WriteStatus(TextWriter stdout, string label, (string Action, string RelativePath) result)
    {
        stdout.WriteLine($"{result.Action,-9} {result.RelativePath} ({label})");
    }
}
