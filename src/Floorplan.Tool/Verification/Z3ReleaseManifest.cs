using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A pinned, SHA-256-verified official Z3 release asset for a specific OS and CPU architecture.
/// </summary>
internal sealed record Z3ReleaseAsset(
    string Version,
    string Rid,
    string FileName,
    string DownloadUrl,
    string Sha256Hex,
    string ExecutableName);

/// <summary>
/// Pinned official <c>Z3Prover/z3</c> release manifest with per-RID SHA-256 checksums.
/// </summary>
internal static class Z3ReleaseManifest
{
    public const string PinnedVersion = "5.4.1";
    private const string ReleaseBaseUrl = "https://github.com/Z3Prover/z3/releases/download/z3-" + PinnedVersion + "/";

    private static readonly Z3ReleaseAsset LinuxX64 = Create(
        "linux-x64",
        "z3-5.4.1-x64-glibc-2.39.zip",
        "b548bac48ef2452b4e09ea2945cf4b011d5f43fcf39e4799df268ee7e0769d85",
        "z3");

    private static readonly Z3ReleaseAsset LinuxArm64 = Create(
        "linux-arm64",
        "z3-5.4.1-arm64-glibc-2.38.zip",
        "9e8f781f15a423ede5bd491b665966dbb607d9f9c4f9f9b502116f271d1b050f",
        "z3");

    private static readonly Z3ReleaseAsset OsxArm64 = Create(
        "osx-arm64",
        "z3-5.4.1-arm64-osx-13.3.zip",
        "a4a878121e81dfc297d027dd0b51dc4f08feb4296d6ecace42bfbc87a29d6d58",
        "z3");

    private static readonly Z3ReleaseAsset OsxX64 = Create(
        "osx-x64",
        "z3-5.4.1-x64-osx-13.3.zip",
        "79e93b0564b82bf2c1b355df130bab543b1ff88d597c985632770fea05f1b249",
        "z3");

    private static readonly Z3ReleaseAsset WinX64 = Create(
        "win-x64",
        "z3-5.4.1-x64-win.zip",
        "f16e991e1c883b0cee30c78eb445343e1a3f49c142aa7dead7d6c35f9cc44934",
        "z3.exe");

    private static readonly Z3ReleaseAsset WinArm64 = Create(
        "win-arm64",
        "z3-5.4.1-arm64-win.zip",
        "1159ecd4cb008838471d816f09bdf69654a1908b47a7279fca2fc8dadbb81e0f",
        "z3.exe");

    private static readonly Z3ReleaseAsset WinX86 = Create(
        "win-x86",
        "z3-5.4.1-x86-win.zip",
        "d6773e5384c272181fe94d6b839c393ab2d172e08ebc3853f5cc625c6aa13c12",
        "z3.exe");

    public static bool TryResolveCurrent([NotNullWhen(true)] out Z3ReleaseAsset? asset)
    {
        return TryResolve(GetCurrentPlatform(), RuntimeInformation.OSArchitecture, out asset);
    }

    public static bool TryResolve(OSPlatform platform, Architecture arch, [NotNullWhen(true)] out Z3ReleaseAsset? asset)
    {
        if (platform == OSPlatform.Linux)
        {
            asset = arch switch
            {
                Architecture.X64 => LinuxX64,
                Architecture.Arm64 => LinuxArm64,
                _ => null,
            };
            return asset is not null;
        }

        if (platform == OSPlatform.OSX)
        {
            asset = arch switch
            {
                Architecture.Arm64 => OsxArm64,
                Architecture.X64 => OsxX64,
                _ => null,
            };
            return asset is not null;
        }

        if (platform == OSPlatform.Windows)
        {
            asset = arch switch
            {
                Architecture.X64 => WinX64,
                Architecture.Arm64 => WinArm64,
                Architecture.X86 => WinX86,
                _ => null,
            };
            return asset is not null;
        }

        asset = null;
        return false;
    }

    public static OSPlatform GetCurrentPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return OSPlatform.Windows;
        }

        if (OperatingSystem.IsMacOS())
        {
            return OSPlatform.OSX;
        }

        if (OperatingSystem.IsLinux())
        {
            return OSPlatform.Linux;
        }

        return OSPlatform.FreeBSD;
    }

    public static string? GetDefaultToolsRoot()
    {
        return ResolveToolsRoot(
            Environment.GetEnvironmentVariable("FLOORPLAN_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("HOME"),
            Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    internal static string? ResolveToolsRoot(
        string? floorplanHome,
        string? userProfileFolder,
        string? homeEnv,
        string? userProfileEnv,
        string? localAppDataFolder)
    {
        if (!string.IsNullOrWhiteSpace(floorplanHome))
        {
            return TryGetFullPath(floorplanHome, out string? fullFloorplanHome)
                ? Path.Combine(fullFloorplanHome, "tools", "z3")
                : null;
        }

        string?[] candidates = [userProfileFolder, homeEnv, userProfileEnv, localAppDataFolder];
        foreach (string? candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && TryGetFullPath(candidate, out string? fullCandidate))
            {
                return Path.Combine(fullCandidate, ".floorplan", "tools", "z3");
            }
        }

        // Never fall back to a predictable shared directory in world-writable temp storage.
        return null;
    }

    private static bool TryGetFullPath(string rawPath, [NotNullWhen(true)] out string? fullPath)
    {
        string trimmed = rawPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            fullPath = null;
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(trimmed);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            fullPath = null;
            return false;
        }
    }

    private static Z3ReleaseAsset Create(string rid, string fileName, string sha256Hex, string executableName)
    {
        return new Z3ReleaseAsset(
            PinnedVersion,
            rid,
            fileName,
            ReleaseBaseUrl + fileName,
            sha256Hex,
            executableName);
    }
}
