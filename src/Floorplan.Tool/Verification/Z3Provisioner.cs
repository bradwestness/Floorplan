using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Structured result returned when locating or provisioning the Z3 solver executable.
/// </summary>
internal sealed record Z3ResolutionResult(
    bool Success,
    string? ExecutablePath,
    string Source,
    string PinnedVersion,
    string? Error = null);

/// <summary>
/// Injectable environment seam for deterministic, offline testing of <see cref="Z3Provisioner"/>.
/// </summary>
internal sealed record Z3ProvisionEnvironment(
    OSPlatform Platform,
    Architecture Architecture,
    string? EnvZ3Path,
    bool EnvNoDownload,
    string? PathEnv,
    string? ToolsRoot,
    Func<string, Stream, CancellationToken, Task>? DownloadArchiveAsync = null,
    Z3ReleaseAsset? AssetOverride = null,
    TimeSpan? DownloadTimeout = null,
    TimeSpan? LockTimeout = null)
{
    public static Z3ProvisionEnvironment Default()
    {
        string? noDownloadRaw = Environment.GetEnvironmentVariable("FLOORPLAN_NO_DOWNLOAD");
        bool envNoDownload = string.Equals(noDownloadRaw?.Trim(), "1", StringComparison.Ordinal)
            || string.Equals(noDownloadRaw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        return new Z3ProvisionEnvironment(
            Z3ReleaseManifest.GetCurrentPlatform(),
            RuntimeInformation.OSArchitecture,
            Environment.GetEnvironmentVariable("FLOORPLAN_Z3"),
            envNoDownload,
            Environment.GetEnvironmentVariable("PATH"),
            Z3ReleaseManifest.GetDefaultToolsRoot());
    }
}

/// <summary>
/// Locates <c>z3</c> (<c>FLOORPLAN_Z3</c> -> <c>PATH</c> -> managed cache) or provisions
/// the pinned, SHA-256-verified Z3 release into <c>~/.floorplan/tools/z3/</c>.
/// </summary>
internal static class Z3Provisioner
{
    private static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromMinutes(3);
    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    public static async Task<Z3ResolutionResult> ResolveAsync(
        bool allowDownload,
        bool forceInstall = false,
        TextWriter? statusWriter = null,
        Z3ProvisionEnvironment? environment = null,
        CancellationToken cancellationToken = default)
    {
        Z3ProvisionEnvironment env = environment ?? Z3ProvisionEnvironment.Default();
        bool effectiveAllowDownload = allowDownload && !env.EnvNoDownload;
        string? envOverride = string.IsNullOrWhiteSpace(env.EnvZ3Path) ? null : env.EnvZ3Path.Trim();
        string? pathExecutable = FindOnPath(env.PathEnv, env.Platform);

        Z3ReleaseAsset? asset = env.AssetOverride;
        if (asset is null)
        {
            _ = Z3ReleaseManifest.TryResolve(env.Platform, env.Architecture, out asset);
        }

        string? managedPath = asset is not null && TryNormalizeToolsRoot(env.ToolsRoot, out string? fullToolsRoot)
            ? GetManagedExecutablePath(fullToolsRoot, asset)
            : null;
        bool inManagedCache = managedPath is not null && IsUsableExecutable(managedPath, env.Platform);

        Z3ResolutionAction action = CliRoutingRules.DecideZ3Action(
            hasEnvOverride: envOverride is not null,
            onPath: pathExecutable is not null,
            inManagedCache: inManagedCache,
            allowDownload: effectiveAllowDownload,
            forceInstall: forceInstall);

        return action switch
        {
            Z3ResolutionAction.UseEnv when envOverride is not null => ResolveEnvOverride(envOverride, env.Platform),
            Z3ResolutionAction.UsePath => new Z3ResolutionResult(true, pathExecutable, "SystemPath", Z3ReleaseManifest.PinnedVersion),
            Z3ResolutionAction.UseManagedCache => new Z3ResolutionResult(true, managedPath, "ManagedCache", Z3ReleaseManifest.PinnedVersion),
            Z3ResolutionAction.Download => await DownloadAndInstallAsync(env, asset, forceInstall, statusWriter, cancellationToken).ConfigureAwait(false),
            _ => BuildUnavailableResult(env.EnvNoDownload),
        };
    }

    public static string GetManagedExecutablePath(string toolsRoot, Z3ReleaseAsset asset)
    {
        return Path.Combine(toolsRoot, asset.Version, asset.Rid, asset.ExecutableName);
    }

    private static Z3ResolutionResult ResolveEnvOverride(string envPath, OSPlatform platform)
    {
        string normalizedPath = envPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return new Z3ResolutionResult(
                false,
                null,
                "EnvironmentVariable",
                Z3ReleaseManifest.PinnedVersion,
                "FLOORPLAN_Z3 is empty or contains only quotes.");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(normalizedPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Z3ResolutionResult(
                false,
                null,
                "EnvironmentVariable",
                Z3ReleaseManifest.PinnedVersion,
                $"FLOORPLAN_Z3 is not a valid file path: {ex.Message}");
        }

        if (!File.Exists(fullPath))
        {
            return new Z3ResolutionResult(
                false,
                null,
                "EnvironmentVariable",
                Z3ReleaseManifest.PinnedVersion,
                $"FLOORPLAN_Z3 points to a missing file: '{fullPath}'.");
        }

        if (!IsUsableExecutable(fullPath, platform))
        {
            return new Z3ResolutionResult(
                false,
                null,
                "EnvironmentVariable",
                Z3ReleaseManifest.PinnedVersion,
                $"FLOORPLAN_Z3 points to a non-executable file: '{fullPath}'. Grant execute permission or point FLOORPLAN_Z3 to an executable z3 binary.");
        }

        return new Z3ResolutionResult(true, fullPath, "EnvironmentVariable", Z3ReleaseManifest.PinnedVersion);
    }

    private static Z3ResolutionResult BuildUnavailableResult(bool blockedByEnv)
    {
        string reason = blockedByEnv
            ? "Z3 was not found on PATH or in the Floorplan tool cache, and FLOORPLAN_NO_DOWNLOAD is set."
            : "Z3 was not found on PATH or in the Floorplan tool cache, and auto-download is disabled.";
        return new Z3ResolutionResult(
            false,
            null,
            "Unavailable",
            Z3ReleaseManifest.PinnedVersion,
            $"{reason} Install z3 on PATH, set FLOORPLAN_Z3, or run 'dotnet fp setup'.");
    }

    private static async Task<Z3ResolutionResult> DownloadAndInstallAsync(
        Z3ProvisionEnvironment env,
        Z3ReleaseAsset? asset,
        bool forceInstall,
        TextWriter? statusWriter,
        CancellationToken cancellationToken)
    {
        if (asset is null)
        {
            return new Z3ResolutionResult(
                false,
                null,
                "UnsupportedPlatform",
                Z3ReleaseManifest.PinnedVersion,
                $"No pinned Z3 {Z3ReleaseManifest.PinnedVersion} binary is available for {env.Platform}/{env.Architecture}. Install z3 on PATH or set FLOORPLAN_Z3.");
        }

        if (!TryNormalizeToolsRoot(env.ToolsRoot, out string? fullToolsRoot))
        {
            return new Z3ResolutionResult(
                false,
                null,
                "DownloadFailed",
                Z3ReleaseManifest.PinnedVersion,
                "Unable to determine a user-private Floorplan tool cache directory (HOME/USERPROFILE is not set or invalid). Set FLOORPLAN_HOME, set FLOORPLAN_Z3, or install z3 on PATH.");
        }

        string? tempZip = null;
        string? stageDir = null;

        try
        {
            string versionDir = Path.Combine(fullToolsRoot, asset.Version);
            string targetDir = Path.Combine(versionDir, asset.Rid);
            string lockPath = Path.Combine(versionDir, $".{asset.Rid}.lock");
            Directory.CreateDirectory(versionDir);

            TimeSpan lockTimeout = env.LockTimeout ?? DefaultLockTimeout;
            await using FileStream installLock = await AcquireInstallLockAsync(lockPath, lockTimeout, cancellationToken).ConfigureAwait(false);

            string managedPath = Path.Combine(targetDir, asset.ExecutableName);
            if (!forceInstall && IsUsableExecutable(managedPath, env.Platform))
            {
                return new Z3ResolutionResult(true, managedPath, "ManagedCache", Z3ReleaseManifest.PinnedVersion);
            }

            Directory.CreateDirectory(targetDir);
            tempZip = Path.Combine(targetDir, $".z3-{Guid.NewGuid():N}.zip.tmp");
            stageDir = Path.Combine(targetDir, $".stage-{Guid.NewGuid():N}");

            return await DownloadAndExtractLockedAsync(
                env,
                asset,
                targetDir,
                tempZip,
                stageDir,
                statusWriter,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Z3ResolutionResult(
                false,
                null,
                "DownloadFailed",
                Z3ReleaseManifest.PinnedVersion,
                $"Timed out while provisioning Z3 {asset.Version} ({asset.Rid}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new Z3ResolutionResult(
                false,
                null,
                "DownloadFailed",
                Z3ReleaseManifest.PinnedVersion,
                $"Failed to provision Z3 {asset.Version} ({asset.Rid}): {ex.Message}");
        }
        finally
        {
            if (tempZip is not null)
            {
                _ = TryDeleteFile(tempZip);
            }

            if (stageDir is not null)
            {
                _ = TryDeleteDirectory(stageDir);
            }
        }
    }

    private static async Task<Z3ResolutionResult> DownloadAndExtractLockedAsync(
        Z3ProvisionEnvironment env,
        Z3ReleaseAsset asset,
        string targetDir,
        string tempZip,
        string stageDir,
        TextWriter? statusWriter,
        CancellationToken cancellationToken)
    {
        statusWriter?.WriteLine($"Provisioning pinned Z3 {asset.Version} ({asset.Rid}) to '{targetDir}'...");

        using var downloadTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        downloadTimeoutCts.CancelAfter(env.DownloadTimeout ?? DefaultDownloadTimeout);

        Func<string, Stream, CancellationToken, Task> downloader = env.DownloadArchiveAsync ?? DownloadFromUrlAsync;
        string actualSha256 = await Z3ArchiveExtractor
            .DownloadAndHashAsync(asset.DownloadUrl, tempZip, downloader, downloadTimeoutCts.Token)
            .ConfigureAwait(false);

        if (!Z3ArchiveExtractor.VerifySha256(asset.Sha256Hex, actualSha256))
        {
            return new Z3ResolutionResult(
                false,
                null,
                "ChecksumMismatch",
                Z3ReleaseManifest.PinnedVersion,
                $"SHA-256 verification failed for '{asset.FileName}': expected {asset.Sha256Hex}, got {actualSha256}.");
        }

        string installedPath = Z3ArchiveExtractor.ExtractAndInstallAtomically(tempZip, stageDir, targetDir, asset, env.Platform);
        return new Z3ResolutionResult(true, installedPath, "Downloaded", Z3ReleaseManifest.PinnedVersion);
    }

    private static async Task<FileStream> AcquireInstallLockAsync(
        string lockPath,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        int delayMs = 25;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    useAsync: false);
            }
            catch (IOException ex) when (IsLockContention(ex))
            {
                TimeSpan remaining = timeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new IOException($"Timed out waiting for Z3 install lock '{lockPath}'.", ex);
                }

                TimeSpan wait = remaining < TimeSpan.FromMilliseconds(delayMs)
                    ? remaining
                    : TimeSpan.FromMilliseconds(delayMs);
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
                delayMs = Math.Min(delayMs * 2, 100);
            }
        }
    }

    private static bool IsLockContention(IOException ex)
    {
        int hr = ex.HResult;
        int win32Code = hr & 0xFFFF;
        if (OperatingSystem.IsWindows())
        {
            return win32Code is 32 or 33;
        }

        // Unix flock(LOCK_EX | LOCK_NB) fails with EAGAIN/EWOULDBLOCK (11 on Linux, 35 on macOS/BSD),
        // or .NET may surface ERROR_SHARING_VIOLATION (0x80070020).
        return hr is 11 or 35 || win32Code is 32 or 33;
    }

    private static bool TryNormalizeToolsRoot(string? toolsRoot, [NotNullWhen(true)] out string? fullToolsRoot)
    {
        if (string.IsNullOrWhiteSpace(toolsRoot))
        {
            fullToolsRoot = null;
            return false;
        }

        string trimmed = toolsRoot.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            fullToolsRoot = null;
            return false;
        }

        try
        {
            fullToolsRoot = Path.GetFullPath(trimmed);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullToolsRoot = null;
            return false;
        }
    }

    private static async Task DownloadFromUrlAsync(string url, Stream destination, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SharedHttpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long contentLength && contentLength > Z3ArchiveExtractor.MaxArchiveBytes)
        {
            throw new InvalidDataException($"Remote archive size ({contentLength} bytes) exceeds maximum allowed limit ({Z3ArchiveExtractor.MaxArchiveBytes} bytes).");
        }

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private static string? FindOnPath(string? pathEnv, OSPlatform platform)
    {
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        string[] names = platform == OSPlatform.Windows ? ["z3.exe", "z3.cmd", "z3.bat"] : ["z3"];
        foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string dir = rawDir.Trim('"');
            if (dir.Length == 0 || !Directory.Exists(dir))
            {
                continue;
            }

            foreach (string name in names)
            {
                string candidate = Path.Combine(dir, name);
                if (IsUsableExecutable(candidate, platform))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool IsUsableExecutable(string path, OSPlatform platform)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows() || platform == OSPlatform.Windows)
        {
            return true;
        }

        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            // End-to-end timeout (headers + body streaming) is enforced via linked CTS in DownloadAndExtractLockedAsync.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Floorplan/{Z3ReleaseManifest.PinnedVersion}");
        return client;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
