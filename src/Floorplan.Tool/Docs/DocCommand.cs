using System.Diagnostics;
using Floorplan.Spec;
using Floorplan.Tool.Verification;

namespace Floorplan.Tool.Docs;

/// <summary>
/// Implements <c>dotnet fp doc</c>, generating a static HTML API and <c>*.cs.v.md</c> specification
/// documentation site with light/dark mode, styled scrollbars, instant client-side search, and Mermaid diagrams.
/// </summary>
internal static class DocCommand
{
    private static readonly HashSet<string> AllowedLogoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".ico",
        ".webp",
        ".jpg",
        ".jpeg",
        ".gif",
        ".svg",
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseArgs(args, out DocOptions? options, out string? error) || options is null)
        {
            stderr.WriteLine(error ?? "Usage: dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch]");
            return 2;
        }

        if (options.ShowHelp)
        {
            PrintHelp(stdout);
            return 0;
        }

        string fullTarget = Path.GetFullPath(options.TargetPath);
        if (!File.Exists(fullTarget) && !Directory.Exists(fullTarget))
        {
            stderr.WriteLine($"Path not found: {fullTarget}");
            return 1;
        }

        if (options.LogoPath is not null && !File.Exists(options.LogoPath))
        {
            stderr.WriteLine($"Logo file not found: {options.LogoPath}");
            return 1;
        }

        string fullOutputDir = Path.GetFullPath(options.OutputDir);
        int typeCount;
        int specCount;
        List<string> warnings;
        try
        {
            (typeCount, specCount, warnings) = GenerateOnce(fullTarget, options with { OutputDir = fullOutputDir });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            stderr.WriteLine($"Failed to generate documentation at '{fullOutputDir}': {ex.Message}");
            return 1;
        }

        foreach (string warning in warnings)
        {
            stderr.WriteLine($"WARN  {warning}");
        }

        string indexPath = Path.Combine(fullOutputDir, "index.html");
        string openNote = string.Empty;
        if (options.OpenBrowser && !TryOpenInBrowser(indexPath, out string? openError))
        {
            openNote = $" (could not open browser: {openError})";
        }

        stdout.WriteLine($"Generated static Floorplan docs for {specCount} specification(s) and {typeCount} public type(s) at '{fullOutputDir}' ({indexPath}).{openNote}");

        if (options.Watch)
        {
            WatchAndRebuild(fullTarget, options with { OutputDir = fullOutputDir }, stdout, stderr);
        }

        return 0;
    }

    private static (int TypeCount, int SpecCount, List<string> Warnings) GenerateOnce(string fullTarget, DocOptions options)
    {
        CollectInputs(fullTarget, out List<string> csharpFiles, out List<string> specFiles);
        var warnings = new List<string>();
        DocSiteModel model = DocExtractor.Extract(options.Title, fullTarget, csharpFiles, specFiles, warnings);
        (int typeCount, int specCount) = DocRenderer.RenderSite(model, options.OutputDir, options.LogoPath);
        return (typeCount, specCount, warnings);
    }

    private static void CollectInputs(string fullTarget, out List<string> csharpFiles, out List<string> specFiles)
    {
        if (File.Exists(fullTarget))
        {
            csharpFiles = fullTarget.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? [fullTarget] : [];
            specFiles = fullTarget.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase) ? [fullTarget] : [];
            return;
        }

        csharpFiles = SpecDiscovery.DiscoverCSharpFiles(fullTarget);
        specFiles = SpecDiscovery.DiscoverSpecFiles(fullTarget);
    }

    private static bool TryParseArgs(string[] args, out DocOptions? options, out string? error)
    {
        string? targetPath = null;
        string? outputDir = null;
        string? title = null;
        string? logoPath = null;
        bool openBrowser = false;
        bool watch = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "-h" or "--help")
            {
                options = new DocOptions(".", string.Empty, string.Empty, null, false, false, ShowHelp: true);
                error = null;
                return true;
            }

            if (arg is "--output" or "-o")
            {
                if (!TryReadOptionValue(args, ref i, arg, out outputDir, out error))
                {
                    options = null;
                    return false;
                }
            }
            else if (arg is "--title" or "-t")
            {
                if (!TryReadOptionValue(args, ref i, arg, out title, out error))
                {
                    options = null;
                    return false;
                }
            }
            else if (arg is "--logo")
            {
                if (!TryReadOptionValue(args, ref i, arg, out logoPath, out error))
                {
                    options = null;
                    return false;
                }

                string? ext = Path.GetExtension(logoPath);
                if (string.IsNullOrEmpty(ext) || !AllowedLogoExtensions.Contains(ext))
                {
                    options = null;
                    error = $"Unsupported logo image extension '{ext}'. Allowed: .png, .ico, .webp, .jpg, .jpeg, .gif, .svg.";
                    return false;
                }
            }
            else if (arg is "--open")
            {
                openBrowser = true;
            }
            else if (arg is "--watch")
            {
                watch = true;
            }
            else if (arg.StartsWith('-'))
            {
                options = null;
                error = $"Unknown option '{arg}'. Usage: dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch]";
                return false;
            }
            else if (string.IsNullOrWhiteSpace(arg))
            {
                options = null;
                error = "Target path cannot be empty.";
                return false;
            }
            else if (targetPath is null)
            {
                targetPath = arg;
            }
            else
            {
                options = null;
                error = $"Unexpected positional argument '{arg}'. Usage: dotnet fp doc [path] [--output <dir>] [--title <title>] [--logo <path>] [--open] [--watch]";
                return false;
            }
        }

        string effectiveTarget = targetPath ?? Directory.GetCurrentDirectory();
        string effectiveOutput = outputDir ?? Path.Combine(Directory.GetCurrentDirectory(), "docs-site");
        string fullTarget = Path.GetFullPath(effectiveTarget).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string effectiveTitle = title ?? Path.GetFileName(fullTarget);
        if (string.IsNullOrWhiteSpace(effectiveTitle))
        {
            effectiveTitle = "Floorplan Documentation";
        }

        options = new DocOptions(effectiveTarget, effectiveOutput, effectiveTitle, logoPath, openBrowser, watch, ShowHelp: false);
        error = null;
        return true;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, string flag, out string? value, out string? error)
    {
        if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            value = null;
            error = $"Option '{flag}' requires a non-empty value.";
            return false;
        }

        value = args[++index];
        error = null;
        return true;
    }

    private static void WatchAndRebuild(string fullTarget, DocOptions options, TextWriter stdout, TextWriter stderr)
    {
        string watchDir = Directory.Exists(fullTarget)
            ? fullTarget
            : (Path.GetDirectoryName(fullTarget) ?? Directory.GetCurrentDirectory());
        bool isSingleFile = File.Exists(fullTarget);

        stdout.WriteLine($"Watching '{fullTarget}' for *.cs and *.cs.v.md changes (press Ctrl+C to stop)...");
        using var stopSignal = new ManualResetEventSlim(false);
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            stopSignal.Set();
        };
        Console.CancelKeyPress += cancelHandler;

        using var watcher = new FileSystemWatcher(watchDir)
        {
            IncludeSubdirectories = !isSingleFile,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        };

        object sync = new();
        void TriggerRebuild(string? changedPath)
        {
            if (string.IsNullOrWhiteSpace(changedPath) || !IsRelevantWatchedPath(fullTarget, watchDir, isSingleFile, changedPath))
            {
                return;
            }

            lock (sync)
            {
                try
                {
                    (int types, int specs, List<string> warnings) = GenerateOnce(fullTarget, options);
                    foreach (string warning in warnings)
                    {
                        stderr.WriteLine($"WARN  {warning}");
                    }

                    stdout.WriteLine($"Rebuilt Floorplan docs for {specs} specification(s) and {types} public type(s).");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    stderr.WriteLine($"WARN  Rebuild skipped: {ex.Message}");
                }
            }
        }

        watcher.Changed += (_, e) => TriggerRebuild(e.FullPath);
        watcher.Created += (_, e) => TriggerRebuild(e.FullPath);
        watcher.Deleted += (_, e) => TriggerRebuild(e.FullPath);
        watcher.Renamed += (_, e) =>
        {
            if (IsRelevantWatchedPath(fullTarget, watchDir, isSingleFile, e.FullPath))
            {
                TriggerRebuild(e.FullPath);
            }
            else if (IsRelevantWatchedPath(fullTarget, watchDir, isSingleFile, e.OldFullPath))
            {
                TriggerRebuild(e.OldFullPath);
            }
        };
        watcher.Error += (_, e) => stderr.WriteLine($"WARN  File watcher error: {e.GetException().Message}");
        watcher.EnableRaisingEvents = true;

        try
        {
            stopSignal.Wait();
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static bool IsRelevantWatchedPath(string fullTarget, string watchDir, bool isSingleFile, string candidatePath)
    {
        if (isSingleFile)
        {
            StringComparison cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(candidatePath), fullTarget, cmp);
        }

        return (candidatePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || candidatePath.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            && !IsBuildArtifact(watchDir, candidatePath);
    }

    private static bool IsBuildArtifact(string rootDir, string filePath)
    {
        string relative = Path.GetRelativePath(rootDir, filePath).Replace('\\', '/').ToLowerInvariant();
        return SpecSyntaxRules.IsBuildArtifactPath("/" + relative);
    }

    private static bool TryOpenInBrowser(string indexPath, out string? error)
    {
        try
        {
            using Process? proc = Process.Start(new ProcessStartInfo(Path.GetFullPath(indexPath)) { UseShellExecute = true });
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine("Usage: dotnet fp doc [path] [options]");
        stdout.WriteLine();
        stdout.WriteLine("Options:");
        stdout.WriteLine("  -o, --output <dir>    Output directory (default: ./docs-site)");
        stdout.WriteLine("  -t, --title <title>   Site title (default: target directory name)");
        stdout.WriteLine("      --logo <path>     Optional logo/favicon image copied into the output site");
        stdout.WriteLine("      --open            Open generated index.html in the default browser");
        stdout.WriteLine("      --watch           Watch *.cs and *.cs.v.md files and rebuild on changes");
        stdout.WriteLine("  -h, --help            Show this help");
    }

    private sealed record DocOptions(
        string TargetPath,
        string OutputDir,
        string Title,
        string? LogoPath,
        bool OpenBrowser,
        bool Watch,
        bool ShowHelp);
}
