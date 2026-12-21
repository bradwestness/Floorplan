using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Floorplan.Tool;
using Floorplan.Tool.Verification;

namespace Floorplan.Tests;

public sealed class Z3ProvisionerTests
{
    [Fact]
    public void Z3ReleaseManifest_ResolvesAllSevenPlatformsAndRejectsUnsupported()
    {
        (OSPlatform Os, Architecture Arch, string ExpectedRid, string ExpectedExe)[] supported =
        [
            (OSPlatform.Linux, Architecture.X64, "linux-x64", "z3"),
            (OSPlatform.Linux, Architecture.Arm64, "linux-arm64", "z3"),
            (OSPlatform.OSX, Architecture.Arm64, "osx-arm64", "z3"),
            (OSPlatform.OSX, Architecture.X64, "osx-x64", "z3"),
            (OSPlatform.Windows, Architecture.X64, "win-x64", "z3.exe"),
            (OSPlatform.Windows, Architecture.Arm64, "win-arm64", "z3.exe"),
            (OSPlatform.Windows, Architecture.X86, "win-x86", "z3.exe"),
        ];

        foreach ((OSPlatform os, Architecture arch, string expectedRid, string expectedExe) in supported)
        {
            Assert.True(Z3ReleaseManifest.TryResolve(os, arch, out Z3ReleaseAsset? asset));
            Assert.NotNull(asset);
            Assert.Equal(Z3ReleaseManifest.PinnedVersion, asset.Version);
            Assert.Equal(expectedRid, asset.Rid);
            Assert.Equal(expectedExe, asset.ExecutableName);
            Assert.Equal(64, asset.Sha256Hex.Length);
            Assert.StartsWith("https://github.com/Z3Prover/z3/releases/download/z3-", asset.DownloadUrl, StringComparison.Ordinal);
        }

        Assert.False(Z3ReleaseManifest.TryResolve(OSPlatform.FreeBSD, Architecture.X64, out _));
        Assert.False(Z3ReleaseManifest.TryResolve(OSPlatform.Linux, Architecture.X86, out _));
        Assert.False(Z3ReleaseManifest.TryResolve(OSPlatform.OSX, Architecture.X86, out _));
        Assert.False(Z3ReleaseManifest.TryResolve(OSPlatform.Windows, Architecture.S390x, out _));

        Assert.True(Z3ReleaseManifest.TryResolveCurrent(out Z3ReleaseAsset? current));
        Assert.NotNull(current);
        Assert.False(string.IsNullOrWhiteSpace(Z3ReleaseManifest.GetDefaultToolsRoot()));
    }

    [Fact]
    public async Task Z3Provisioner_FollowsPrecedenceOrder_EnvOverPathOverManagedCache()
    {
        string tempDir = CreateTempDir();
        try
        {
            string envExe = CreateFakeExecutable(Path.Combine(tempDir, "env-bin", "custom-z3"));
            string pathDir = Path.Combine(tempDir, "path-bin");
            string pathExe = CreateFakeExecutable(Path.Combine(pathDir, "z3"));
            string toolsRoot = Path.Combine(tempDir, "tools");

            Assert.True(Z3ReleaseManifest.TryResolve(OSPlatform.Linux, Architecture.X64, out Z3ReleaseAsset? linuxAsset));
            Assert.NotNull(linuxAsset);
            string managedExe = CreateFakeExecutable(Z3Provisioner.GetManagedExecutablePath(toolsRoot, linuxAsset));

            // 1) FLOORPLAN_Z3 wins over PATH and managed cache
            var envWins = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, envExe, false, pathDir, toolsRoot);
            Z3ResolutionResult resEnv = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: envWins);
            Assert.True(resEnv.Success);
            Assert.Equal("EnvironmentVariable", resEnv.Source);
            Assert.Equal(Path.GetFullPath(envExe), resEnv.ExecutablePath);

            // 2) Missing FLOORPLAN_Z3 fails fast instead of silently falling back
            string missingEnvPath = Path.Combine(tempDir, "does-not-exist-z3");
            var missingEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, missingEnvPath, false, pathDir, toolsRoot);
            Z3ResolutionResult resMissingEnv = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: missingEnv);
            Assert.False(resMissingEnv.Success);
            Assert.Equal("EnvironmentVariable", resMissingEnv.Source);
            Assert.Contains("FLOORPLAN_Z3", resMissingEnv.Error, StringComparison.Ordinal);

            // 3) PATH wins over managed cache
            var pathWins = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, pathDir, toolsRoot);
            Z3ResolutionResult resPath = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: pathWins);
            Assert.True(resPath.Success);
            Assert.Equal("SystemPath", resPath.Source);
            Assert.Equal(pathExe, resPath.ExecutablePath);

            // 4) Non-executable file on Unix PATH is skipped in favor of managed cache
            if (!OperatingSystem.IsWindows())
            {
                string nonExecDir = Path.Combine(tempDir, "non-exec-path");
                Directory.CreateDirectory(nonExecDir);
                string nonExecZ3 = Path.Combine(nonExecDir, "z3");
                File.WriteAllText(nonExecZ3, "not executable");
                File.SetUnixFileMode(nonExecZ3, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                var skipNonExec = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, nonExecDir, toolsRoot);
                Z3ResolutionResult resManaged = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: skipNonExec);
                Assert.True(resManaged.Success);
                Assert.Equal("ManagedCache", resManaged.Source);
                Assert.Equal(managedExe, resManaged.ExecutablePath);
            }

            // 5) No env, no PATH, no managed cache + download disabled -> Unavailable
            string emptyTools = Path.Combine(tempDir, "empty-tools");
            var blockedByFlag = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, string.Empty, emptyTools);
            Z3ResolutionResult resBlockedFlag = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: blockedByFlag);
            Assert.False(resBlockedFlag.Success);
            Assert.Equal("Unavailable", resBlockedFlag.Source);
            Assert.Contains("auto-download is disabled", resBlockedFlag.Error, StringComparison.Ordinal);

            var blockedByEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, true, string.Empty, emptyTools);
            Z3ResolutionResult resBlockedEnv = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: blockedByEnv);
            Assert.False(resBlockedEnv.Success);
            Assert.Equal("Unavailable", resBlockedEnv.Source);
            Assert.Contains("FLOORPLAN_NO_DOWNLOAD", resBlockedEnv.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3Provisioner_DownloadsVerifiesSha256ExtractsUnixAndWindowsAndReusesManagedCache()
    {
        string tempDir = CreateTempDir();
        try
        {
            string toolsRoot = Path.Combine(tempDir, "tools");
            byte[] unixZip = BuildSyntheticZip(
                ("z3-5.4.1-x64-glibc-2.39/bin/z3", "#!/bin/sh\necho Z3\n"),
                ("z3-5.4.1-x64-glibc-2.39/include/z3.h", "// header ignored"),
                ("../evil/bin/z3", "should-be-ignored"));
            string unixSha = ComputeSha256Hex(unixZip);
            var unixAsset = new Z3ReleaseAsset("5.4.1", "linux-x64", "z3-fake-linux.zip", "https://example.invalid/linux.zip", unixSha, "z3");

            int downloads = 0;
            var unixEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                (_, dest, ct) =>
                {
                    downloads++;
                    return dest.WriteAsync(unixZip, ct).AsTask();
                },
                unixAsset);

            using var statusOut = new StringWriter();
            Z3ResolutionResult first = await Z3Provisioner.ResolveAsync(allowDownload: true, statusWriter: statusOut, environment: unixEnv);
            Assert.True(first.Success);
            Assert.Equal("Downloaded", first.Source);
            Assert.Equal(1, downloads);
            Assert.NotNull(first.ExecutablePath);
            Assert.True(File.Exists(first.ExecutablePath));
            Assert.Contains("Provisioning pinned Z3 5.4.1", statusOut.ToString(), StringComparison.Ordinal);

            string installedDir = Path.GetDirectoryName(first.ExecutablePath) ?? string.Empty;
            Assert.Single(Directory.GetFiles(installedDir));
            Assert.Empty(Directory.GetDirectories(installedDir));

            if (!OperatingSystem.IsWindows())
            {
                UnixFileMode mode = File.GetUnixFileMode(first.ExecutablePath);
                Assert.NotEqual(UnixFileMode.None, mode & UnixFileMode.UserExecute);
            }

            // Second call uses ManagedCache without invoking downloader
            Z3ResolutionResult second = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: unixEnv);
            Assert.True(second.Success);
            Assert.Equal("ManagedCache", second.Source);
            Assert.Equal(1, downloads);

            // forceInstall re-downloads even when managed cache exists
            Z3ResolutionResult forced = await Z3Provisioner.ResolveAsync(allowDownload: true, forceInstall: true, environment: unixEnv);
            Assert.True(forced.Success);
            Assert.Equal("Downloaded", forced.Source);
            Assert.Equal(2, downloads);

            // Windows archive extracts z3.exe + MSVC runtime DLLs and ignores PDB/unrelated files
            byte[] winZip = BuildSyntheticZip(
                ("z3-5.4.1-x64-win/bin/z3.exe", "fake-pe"),
                ("z3-5.4.1-x64-win/bin/msvcp140.dll", "dll-1"),
                ("z3-5.4.1-x64-win/bin/vcruntime140.dll", "dll-2"),
                ("z3-5.4.1-x64-win/bin/vcomp140.dll", "dll-3"),
                ("z3-5.4.1-x64-win/bin/libz3.pdb", "huge-pdb-ignored"),
                ("z3-5.4.1-x64-win/bin/libz3.dll", "unused-dll-ignored"));
            string winSha = ComputeSha256Hex(winZip);
            var winAsset = new Z3ReleaseAsset("5.4.1", "win-x64", "z3-fake-win.zip", "https://example.invalid/win.zip", winSha, "z3.exe");

            var winEnv = new Z3ProvisionEnvironment(
                OSPlatform.Windows,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                (_, dest, ct) => dest.WriteAsync(winZip, ct).AsTask(),
                winAsset);

            Z3ResolutionResult winRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: winEnv);
            Assert.True(winRes.Success);
            Assert.Equal("Downloaded", winRes.Source);
            Assert.NotNull(winRes.ExecutablePath);
            string winDir = Path.GetDirectoryName(winRes.ExecutablePath) ?? string.Empty;
            Assert.True(File.Exists(Path.Combine(winDir, "z3.exe")));
            Assert.True(File.Exists(Path.Combine(winDir, "msvcp140.dll")));
            Assert.True(File.Exists(Path.Combine(winDir, "vcruntime140.dll")));
            Assert.True(File.Exists(Path.Combine(winDir, "vcomp140.dll")));
            Assert.False(File.Exists(Path.Combine(winDir, "libz3.pdb")));
            Assert.False(File.Exists(Path.Combine(winDir, "libz3.dll")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3Provisioner_RejectsChecksumMismatchMissingExeUnsupportedPlatformAndNetworkError()
    {
        string tempDir = CreateTempDir();
        try
        {
            string toolsRoot = Path.Combine(tempDir, "tools");

            // 1) Checksum mismatch against real pinned manifest hash
            byte[] wrongBytes = Encoding.UTF8.GetBytes("tampered payload");
            var mismatchEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                (_, dest, ct) => dest.WriteAsync(wrongBytes, ct).AsTask());

            Z3ResolutionResult mismatch = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: mismatchEnv);
            Assert.False(mismatch.Success);
            Assert.Equal("ChecksumMismatch", mismatch.Source);
            Assert.Contains("SHA-256 verification failed", mismatch.Error, StringComparison.Ordinal);

            // 2) Valid SHA-256 zip missing bin/z3
            byte[] emptyZip = BuildSyntheticZip(("z3-5.4.1/README.txt", "no binary here"));
            var missingExeAsset = new Z3ReleaseAsset("5.4.1", "linux-x64", "missing.zip", "https://example.invalid/m.zip", ComputeSha256Hex(emptyZip), "z3");
            var missingExeEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                (_, dest, ct) => dest.WriteAsync(emptyZip, ct).AsTask(),
                missingExeAsset);

            Z3ResolutionResult missingExe = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: missingExeEnv);
            Assert.False(missingExe.Success);
            Assert.Equal("DownloadFailed", missingExe.Source);
            Assert.Contains("did not contain 'bin/z3'", missingExe.Error, StringComparison.Ordinal);

            // 3) Unsupported platform
            var unsupportedEnv = new Z3ProvisionEnvironment(OSPlatform.FreeBSD, Architecture.X64, null, false, string.Empty, toolsRoot);
            Z3ResolutionResult unsupported = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: unsupportedEnv);
            Assert.False(unsupported.Success);
            Assert.Equal("UnsupportedPlatform", unsupported.Source);

            // 4) Network failure cleans up cleanly
            var networkFailEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                (_, _, _) => throw new HttpRequestException("simulated offline"));

            Z3ResolutionResult netFail = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: networkFailEnv);
            Assert.False(netFail.Success);
            Assert.Equal("DownloadFailed", netFail.Source);
            Assert.Contains("simulated offline", netFail.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SetupCommand_And_VerifyCommand_HandleCliOptionsNoDownloadAndSolverDiagnostics()
    {
        string tempDir = CreateTempDir();
        try
        {
            // Host `setup --check` & `--json` via Program.RunAsync
            using var hostOut = new StringWriter();
            using var hostErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["setup", "--check"], hostOut, hostErr));
            Assert.Contains("OK    Z3 ready", hostOut.ToString(), StringComparison.Ordinal);
            Assert.Empty(hostErr.ToString());

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["setup", "--check", "--json"], jsonOut, jsonErr));
            using (JsonDocument doc = JsonDocument.Parse(jsonOut.ToString()))
            {
                Assert.True(doc.RootElement.GetProperty("Success").GetBoolean());
            }

            // Invalid setup args
            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(2, await SetupCommand.RunAsync(["--check", "--force"], badOut, badErr));
            Assert.Equal(2, await SetupCommand.RunAsync(["--bogus"], badOut, badErr));
            Assert.Contains("cannot be used together", badErr.ToString(), StringComparison.Ordinal);

            // Offline setup --check fails cleanly with exit 1
            string emptyTools = Path.Combine(tempDir, "empty-tools");
            var emptyEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, string.Empty, emptyTools);
            using var missOut = new StringWriter();
            using var missErr = new StringWriter();
            Assert.Equal(1, await SetupCommand.RunAsync(["--check"], missOut, missErr, emptyEnv));
            Assert.Contains("FAIL  [solver]", missErr.ToString(), StringComparison.Ordinal);

            // Offline setup --force --json downloads fake archive cleanly
            byte[] fakeZip = BuildSyntheticZip(("z3-5.4.1/bin/z3", "#!/bin/sh\n"));
            var fakeAsset = new Z3ReleaseAsset("5.4.1", "linux-x64", "fake.zip", "https://example.invalid/f.zip", ComputeSha256Hex(fakeZip), "z3");
            var fakeDownloadEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                emptyTools,
                (_, dest, ct) => dest.WriteAsync(fakeZip, ct).AsTask(),
                fakeAsset);

            using var forceOut = new StringWriter();
            using var forceErr = new StringWriter();
            Assert.Equal(0, await SetupCommand.RunAsync(["--force", "--json"], forceOut, forceErr, fakeDownloadEnv));
            Assert.Empty(forceErr.ToString());
            using (JsonDocument forceDoc = JsonDocument.Parse(forceOut.ToString()))
            {
                Assert.Equal("Downloaded", forceDoc.RootElement.GetProperty("Source").GetString());
            }

            // VerifyCommand with --no-download and no Z3 emits [solver] failure in both human and JSON modes
            string specDir = Path.Combine(tempDir, "spec");
            Directory.CreateDirectory(specDir);
            File.WriteAllText(Path.Combine(specDir, "Tiny.cs.v.md"), "# Demo/Tiny\n## Behavior\n### `Id(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(specDir, "Tiny.g.cs"), "using Floorplan;\nnamespace Demo;\n[FloorplanSpec(\"Tiny.cs.v.md\")]\npublic static class Tiny { public static int Id(int x) => x; }\n");

            var trulyEmptyEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(tempDir, "truly-empty-tools"));

            using var noDlOut = new StringWriter();
            using var noDlErr = new StringWriter();
            Assert.Equal(1, await VerifyCommand.RunAsync([specDir, "--no-download"], noDlOut, noDlErr, provisionEnvironment: trulyEmptyEnv));
            Assert.Contains("[solver]", noDlErr.ToString(), StringComparison.Ordinal);

            using var noDlJsonOut = new StringWriter();
            using var noDlJsonErr = new StringWriter();
            Assert.Equal(1, await VerifyCommand.RunAsync([specDir, "--no-download", "--json"], noDlJsonOut, noDlJsonErr, provisionEnvironment: trulyEmptyEnv));
            using (JsonDocument errDoc = JsonDocument.Parse(noDlJsonOut.ToString()))
            {
                Assert.Equal("verifiedmark-report/0.4", errDoc.RootElement.GetProperty("schema_version").GetString());
                Assert.False(errDoc.RootElement.GetProperty("passed").GetBoolean());
                Assert.Equal("tool", errDoc.RootElement.GetProperty("stage").GetString());
                Assert.Equal("tool", errDoc.RootElement.GetProperty("diagnostics")[0].GetProperty("stage").GetString());
            }

            // VerifyCommand with --no-download succeeds when host Z3 is on PATH
            using var okOut = new StringWriter();
            using var okErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", specDir, "--no-download", "--no-cache"], okOut, okErr));
            Assert.Contains("PASS", okOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3ReleaseManifest_ResolveToolsRoot_NeverFallsBackToTempAndHandlesEmptyOrInvalidHomes()
    {
        string tempDir = CreateTempDir();
        try
        {
            // All empty/whitespace/null candidates must return null rather than falling back to shared /tmp
            Assert.Null(Z3ReleaseManifest.ResolveToolsRoot(null, string.Empty, "   ", null, string.Empty));

            // Empty or whitespace HOME does not crash and advances to USERPROFILE / LocalApplicationData
            string fallbackHome = Path.Combine(tempDir, "fallback-home");
            string? resolvedFallback = Z3ReleaseManifest.ResolveToolsRoot(null, string.Empty, "   ", fallbackHome, null);
            Assert.Equal(Path.Combine(Path.GetFullPath(fallbackHome), ".floorplan", "tools", "z3"), resolvedFallback);

            // Explicit valid FLOORPLAN_HOME wins and strips surrounding quotes/whitespace
            string customHome = Path.Combine(tempDir, "custom-fp-home");
            string? resolvedCustom = Z3ReleaseManifest.ResolveToolsRoot($"  \"{customHome}\"  ", fallbackHome, fallbackHome, null, null);
            Assert.Equal(Path.Combine(Path.GetFullPath(customHome), "tools", "z3"), resolvedCustom);

            // Invalid FLOORPLAN_HOME (NUL byte or quotes-only) returns null instead of crashing or silently falling back to HOME
            Assert.Null(Z3ReleaseManifest.ResolveToolsRoot("\0bad", fallbackHome, fallbackHome, null, null));
            Assert.Null(Z3ReleaseManifest.ResolveToolsRoot("\"\"", fallbackHome, fallbackHome, null, null));

            // Null ToolsRoot still allows PATH resolution, and fails cleanly with valid JSON when download is needed
            string pathDir = Path.Combine(tempDir, "path-bin");
            string pathExe = CreateFakeExecutable(Path.Combine(pathDir, "z3"));
            var nullRootWithPath = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, pathDir, null);
            Z3ResolutionResult fromPath = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: nullRootWithPath);
            Assert.True(fromPath.Success);
            Assert.Equal("SystemPath", fromPath.Source);
            Assert.Equal(pathExe, fromPath.ExecutablePath);

            var nullRootDownload = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, string.Empty, null);
            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(1, await SetupCommand.RunAsync(["--json"], jsonOut, jsonErr, nullRootDownload));
            using JsonDocument doc = JsonDocument.Parse(jsonOut.ToString());
            Assert.False(doc.RootElement.GetProperty("Success").GetBoolean());
            Assert.Equal("DownloadFailed", doc.RootElement.GetProperty("Source").GetString());
            Assert.Contains("FLOORPLAN_HOME", doc.RootElement.GetProperty("Error").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3Provisioner_HandlesUnwritableToolsRootAndInvalidOrNonExecEnvPathsCleanly()
    {
        string tempDir = CreateTempDir();
        string? readOnlyDir = null;
        try
        {
            // 1) ToolsRoot pointing to an existing regular file must fail with structured JSON, not throw unhandled
            string regularFile = Path.Combine(tempDir, "not-a-dir");
            File.WriteAllText(regularFile, "blocker");
            var fileAsRootEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, string.Empty, regularFile);

            using var fileRootOut = new StringWriter();
            using var fileRootErr = new StringWriter();
            Assert.Equal(1, await SetupCommand.RunAsync(["--json"], fileRootOut, fileRootErr, fileAsRootEnv));
            using (JsonDocument doc = JsonDocument.Parse(fileRootOut.ToString()))
            {
                Assert.False(doc.RootElement.GetProperty("Success").GetBoolean());
                Assert.Equal("DownloadFailed", doc.RootElement.GetProperty("Source").GetString());
            }

            // 2) Quoted FLOORPLAN_Z3 resolves cleanly
            string envExe = CreateFakeExecutable(Path.Combine(tempDir, "quoted", "z3"));
            var quotedEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, $"\"{envExe}\"", false, string.Empty, tempDir);
            Z3ResolutionResult quotedRes = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: quotedEnv);
            Assert.True(quotedRes.Success);
            Assert.Equal("EnvironmentVariable", quotedRes.Source);
            Assert.Equal(Path.GetFullPath(envExe), quotedRes.ExecutablePath);

            // 3) Invalid FLOORPLAN_Z3 path (embedded NUL or quotes-only) returns structured failure instead of crashing
            var nulEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, "/tmp/bad\0z3", false, string.Empty, tempDir);
            Z3ResolutionResult nulRes = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: nulEnv);
            Assert.False(nulRes.Success);
            Assert.Equal("EnvironmentVariable", nulRes.Source);

            var quotesOnlyEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, "\"\"", false, string.Empty, tempDir);
            Z3ResolutionResult quotesOnlyRes = await Z3Provisioner.ResolveAsync(allowDownload: false, environment: quotesOnlyEnv);
            Assert.False(quotesOnlyRes.Success);
            Assert.Equal("EnvironmentVariable", quotesOnlyRes.Source);

            // 4) On Unix, non-executable FLOORPLAN_Z3 fails setup --check and read-only ToolsRoot fails cleanly
            if (!OperatingSystem.IsWindows())
            {
                string nonExecFile = Path.Combine(tempDir, "non-exec-z3");
                File.WriteAllText(nonExecFile, "#!/bin/sh\necho hi\n");
                File.SetUnixFileMode(nonExecFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                var nonExecEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, nonExecFile, false, string.Empty, tempDir);
                using var nonExecOut = new StringWriter();
                using var nonExecErr = new StringWriter();
                Assert.Equal(1, await SetupCommand.RunAsync(["--check", "--json"], nonExecOut, nonExecErr, nonExecEnv));
                using (JsonDocument doc = JsonDocument.Parse(nonExecOut.ToString()))
                {
                    Assert.False(doc.RootElement.GetProperty("Success").GetBoolean());
                    Assert.Equal("EnvironmentVariable", doc.RootElement.GetProperty("Source").GetString());
                    Assert.Contains("non-executable", doc.RootElement.GetProperty("Error").GetString(), StringComparison.Ordinal);
                }

                readOnlyDir = Path.Combine(tempDir, "ro-root");
                Directory.CreateDirectory(readOnlyDir);
                File.SetUnixFileMode(readOnlyDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                var readOnlyEnv = new Z3ProvisionEnvironment(OSPlatform.Linux, Architecture.X64, null, false, string.Empty, readOnlyDir);

                using var roOut = new StringWriter();
                using var roErr = new StringWriter();
                Assert.Equal(1, await SetupCommand.RunAsync(["--json"], roOut, roErr, readOnlyEnv));
                using (JsonDocument roDoc = JsonDocument.Parse(roOut.ToString()))
                {
                    Assert.False(roDoc.RootElement.GetProperty("Success").GetBoolean());
                    Assert.Equal("DownloadFailed", roDoc.RootElement.GetProperty("Source").GetString());
                }
            }
        }
        finally
        {
            if (readOnlyDir is not null && !OperatingSystem.IsWindows() && Directory.Exists(readOnlyDir))
            {
                File.SetUnixFileMode(readOnlyDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3Provisioner_SerializesConcurrentColdCacheInstallsAndRespectsLockTimeout()
    {
        string tempDir = CreateTempDir();
        try
        {
            string toolsRoot = Path.Combine(tempDir, "tools");
            byte[] unixZip = BuildSyntheticZip(("z3-5.4.1/bin/z3", "#!/bin/sh\necho Z3\n"));
            var asset = new Z3ReleaseAsset("5.4.1", "linux-x64", "z3-fake.zip", "https://example.invalid/z3.zip", ComputeSha256Hex(unixZip), "z3");

            int downloads = 0;
            var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var env = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                async (_, dest, ct) =>
                {
                    Interlocked.Increment(ref downloads);
                    downloadStarted.TrySetResult();
                    await releaseDownload.Task.WaitAsync(ct).ConfigureAwait(false);
                    await dest.WriteAsync(unixZip, ct).ConfigureAwait(false);
                },
                asset);

            Task<Z3ResolutionResult> firstTask = Z3Provisioner.ResolveAsync(allowDownload: true, environment: env);
            await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Task<Z3ResolutionResult> secondTask = Z3Provisioner.ResolveAsync(allowDownload: true, environment: env);
            releaseDownload.TrySetResult();

            Z3ResolutionResult[] results = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(results, static r => Assert.True(r.Success));
            Assert.Equal(1, downloads);
            Assert.Contains(results, static r => r.Source == "Downloaded");
            Assert.Contains(results, static r => r.Source == "ManagedCache");
            Assert.Equal(results[0].ExecutablePath, results[1].ExecutablePath);

            // Target directory stays free of lock files
            string installedDir = Path.GetDirectoryName(results[0].ExecutablePath!) ?? string.Empty;
            Assert.Single(Directory.GetFiles(installedDir));

            // External lock contention times out cleanly when LockTimeout expires
            string lockToolsRoot = Path.Combine(tempDir, "locked-tools");
            string versionDir = Path.Combine(lockToolsRoot, asset.Version);
            Directory.CreateDirectory(versionDir);
            string lockPath = Path.Combine(versionDir, $".{asset.Rid}.lock");
            using var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

            var lockTimeoutEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                lockToolsRoot,
                (_, dest, ct) => dest.WriteAsync(unixZip, ct).AsTask(),
                asset,
                LockTimeout: TimeSpan.FromMilliseconds(60));

            Z3ResolutionResult timedOut = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: lockTimeoutEnv);
            Assert.False(timedOut.Success);
            Assert.Equal("DownloadFailed", timedOut.Source);
            Assert.Contains("Timed out waiting for Z3 install lock", timedOut.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3ArchiveExtractor_RejectsSymlinksDuplicatesUnsafeFilenamesAndCumulativeBounds()
    {
        string tempDir = CreateTempDir();
        try
        {
            string toolsRoot = Path.Combine(tempDir, "tools");

            // 1) Unix symlink at bin/z3 is rejected even when another regular bin/z3 exists
            byte[] symlinkZip = BuildSyntheticZipWithModes(
                ("z3-5.4.1/bin/z3", "../lib/z3", unchecked((int)0xA1FF0000)),
                ("other/bin/z3", "#!/bin/sh\n", unchecked((int)0x81ED0000)));
            var symlinkAsset = new Z3ReleaseAsset("5.4.1", "linux-x64", "sym.zip", "https://example.invalid/s.zip", ComputeSha256Hex(symlinkZip), "z3");
            var symlinkEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(toolsRoot, "sym"),
                (_, dest, ct) => dest.WriteAsync(symlinkZip, ct).AsTask(),
                symlinkAsset);
            Z3ResolutionResult symRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: symlinkEnv);
            Assert.False(symRes.Success);
            Assert.Equal("DownloadFailed", symRes.Source);
            Assert.Contains("not a regular file", symRes.Error, StringComparison.Ordinal);

            // 2) Unrelated symlink (bin/libz3.so) does not block valid regular bin/z3
            byte[] benignSymZip = BuildSyntheticZipWithModes(
                ("z3-5.4.1/bin/libz3.so", "libz3.so.4", unchecked((int)0xA1FF0000)),
                ("z3-5.4.1/bin/z3", "#!/bin/sh\n", unchecked((int)0x81ED0000)));
            var benignSymAsset = new Z3ReleaseAsset("5.4.1", "linux-x64", "ok.zip", "https://example.invalid/ok.zip", ComputeSha256Hex(benignSymZip), "z3");
            var benignSymEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(toolsRoot, "benign-sym"),
                (_, dest, ct) => dest.WriteAsync(benignSymZip, ct).AsTask(),
                benignSymAsset);
            Z3ResolutionResult benignRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: benignSymEnv);
            Assert.True(benignRes.Success);

            // 3) Case-colliding duplicate Windows runtime DLLs are rejected
            byte[] dupZip = BuildSyntheticZip(
                ("z3-5.4.1/bin/z3.exe", "pe"),
                ("z3-5.4.1/bin/msvcp140.dll", "dll-a"),
                ("z3-5.4.1/bin/MSVCP140.DLL", "dll-b"));
            var dupAsset = new Z3ReleaseAsset("5.4.1", "win-x64", "dup.zip", "https://example.invalid/d.zip", ComputeSha256Hex(dupZip), "z3.exe");
            var dupEnv = new Z3ProvisionEnvironment(
                OSPlatform.Windows,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(toolsRoot, "dup"),
                (_, dest, ct) => dest.WriteAsync(dupZip, ct).AsTask(),
                dupAsset);
            Z3ResolutionResult dupRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: dupEnv);
            Assert.False(dupRes.Success);
            Assert.Equal("DownloadFailed", dupRes.Source);
            Assert.Contains("duplicate entry", dupRes.Error, StringComparison.Ordinal);

            // 4) NTFS ADS filename (colon), drive-letter prefix, and excessive nesting are ignored
            byte[] unsafeNamesZip = BuildSyntheticZip(
                ("z3-5.4.1/bin/z3.exe", "pe"),
                ("z3-5.4.1/bin/msvcp140:ads.dll", "ads-payload"),
                ("C:/bin/msvcp140.dll", "drive-letter"),
                ("a/b/c/bin/vcruntime140.dll", "too-deep"));
            var unsafeAsset = new Z3ReleaseAsset("5.4.1", "win-x64", "unsafe.zip", "https://example.invalid/u.zip", ComputeSha256Hex(unsafeNamesZip), "z3.exe");
            var unsafeEnv = new Z3ProvisionEnvironment(
                OSPlatform.Windows,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(toolsRoot, "unsafe"),
                (_, dest, ct) => dest.WriteAsync(unsafeNamesZip, ct).AsTask(),
                unsafeAsset);
            Z3ResolutionResult unsafeRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: unsafeEnv);
            Assert.True(unsafeRes.Success);
            string unsafeInstallDir = Path.GetDirectoryName(unsafeRes.ExecutablePath!) ?? string.Empty;
            Assert.Single(Directory.GetFiles(unsafeInstallDir));

            // 5) Entry count cap (> MaxExtractedEntries) is enforced
            List<(string, string)> manyEntries = [("z3-5.4.1/bin/z3.exe", "pe")];
            for (int i = 0; i < Z3ArchiveExtractor.MaxExtractedEntries; i++)
            {
                manyEntries.Add(($"z3-5.4.1/bin/msvcp{i:D2}.dll", "x"));
            }

            byte[] manyZip = BuildSyntheticZip([.. manyEntries]);
            var manyAsset = new Z3ReleaseAsset("5.4.1", "win-x64", "many.zip", "https://example.invalid/many.zip", ComputeSha256Hex(manyZip), "z3.exe");
            var manyEnv = new Z3ProvisionEnvironment(
                OSPlatform.Windows,
                Architecture.X64,
                null,
                false,
                string.Empty,
                Path.Combine(toolsRoot, "many"),
                (_, dest, ct) => dest.WriteAsync(manyZip, ct).AsTask(),
                manyAsset);
            Z3ResolutionResult manyRes = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: manyEnv);
            Assert.False(manyRes.Success);
            Assert.Equal("DownloadFailed", manyRes.Source);
            Assert.Contains("extractable entries", manyRes.Error, StringComparison.Ordinal);

            // 6) Cumulative extracted byte cap is enforced across multiple entries
            byte[] cumulativeZip = BuildSyntheticZip(
                ("z3-5.4.1/bin/z3.exe", new string('A', 100)),
                ("z3-5.4.1/bin/msvcp140.dll", new string('B', 100)));
            string cumulativeZipPath = Path.Combine(tempDir, "cumulative.zip");
            File.WriteAllBytes(cumulativeZipPath, cumulativeZip);
            string cumStage = Path.Combine(tempDir, "cum-stage");
            string cumTarget = Path.Combine(tempDir, "cum-target");
            Directory.CreateDirectory(cumTarget);
            var cumAsset = new Z3ReleaseAsset("5.4.1", "win-x64", "cum.zip", "https://example.invalid/cum.zip", ComputeSha256Hex(cumulativeZip), "z3.exe");

            Assert.Throws<InvalidDataException>(() => Z3ArchiveExtractor.ExtractAndInstallAtomically(
                cumulativeZipPath,
                cumStage,
                cumTarget,
                cumAsset,
                OSPlatform.Windows,
                maxTotalExtractedBytes: 150,
                maxExtractedEntries: Z3ArchiveExtractor.MaxExtractedEntries));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Z3Provisioner_BoundsStalledDownloadBodyAndPropagatesExternalCancellation()
    {
        string tempDir = CreateTempDir();
        try
        {
            string toolsRoot = Path.Combine(tempDir, "tools");
            var asset = new Z3ReleaseAsset("5.4.1", "linux-x64", "stalled.zip", "https://example.invalid/stalled.zip", new string('0', 64), "z3");

            // 1) Stalled body download triggers internal DownloadTimeout and returns DownloadFailed
            var stalledEnv = new Z3ProvisionEnvironment(
                OSPlatform.Linux,
                Architecture.X64,
                null,
                false,
                string.Empty,
                toolsRoot,
                async (_, _, ct) => await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false),
                asset,
                DownloadTimeout: TimeSpan.FromMilliseconds(60));

            Z3ResolutionResult timedOut = await Z3Provisioner.ResolveAsync(allowDownload: true, environment: stalledEnv);
            Assert.False(timedOut.Success);
            Assert.Equal("DownloadFailed", timedOut.Source);
            Assert.Contains("Timed out", timedOut.Error, StringComparison.Ordinal);

            // 2) External cancellation propagates OperationCanceledException rather than being masked as DownloadFailed
            using var externalCts = new CancellationTokenSource();
            await externalCts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Z3Provisioner.ResolveAsync(allowDownload: true, environment: stalledEnv, cancellationToken: externalCts.Token));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_RejectsEmptyWhitespaceAndInvalidTargetOrCachePaths()
    {
        string tempDir = CreateTempDir();
        try
        {
            string[][] invalidCases =
            [
                ["", "--json"],
                ["   ", "--json"],
                ["/tmp/bad\0dir", "--json"],
                [tempDir, "--cache-dir", "/tmp/bad\0cache", "--json"],
                [tempDir, "--cache-dir", "   ", "--json"],
            ];

            foreach (string[] args in invalidCases)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                int exitCode = await VerifyCommand.RunAsync(args, stdout, stderr);

                Assert.Equal(2, exitCode);
                Assert.Empty(stdout.ToString());
                Assert.Contains("Usage: dotnet fp verify", stderr.ToString(), StringComparison.Ordinal);
            }

            using var cliOut = new StringWriter();
            using var cliErr = new StringWriter();
            int cliExit = await Program.RunAsync(["verify", "", "--json"], cliOut, cliErr);
            Assert.Equal(2, cliExit);
            Assert.Empty(cliOut.ToString());
            Assert.Contains("cannot be empty or whitespace", cliErr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateFakeExecutable(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? Path.GetTempPath());
        File.WriteAllText(path, "#!/bin/sh\necho fake-z3\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private static byte[] BuildSyntheticZip(params (string EntryPath, string Content)[] entries)
    {
        return BuildSyntheticZipWithModes([.. entries.Select(static e => (e.EntryPath, e.Content, 0))]);
    }

    private static byte[] BuildSyntheticZipWithModes(params (string EntryPath, string Content, int ExternalAttributes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string entryPath, string content, int externalAttributes) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryPath);
                if (externalAttributes != 0)
                {
                    entry.ExternalAttributes = externalAttributes;
                }

                using Stream entryStream = entry.Open();
                byte[] bytes = Encoding.UTF8.GetBytes(content);
                entryStream.Write(bytes, 0, bytes.Length);
            }
        }

        return ms.ToArray();
    }

    private static string ComputeSha256Hex(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-z3-prov-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
