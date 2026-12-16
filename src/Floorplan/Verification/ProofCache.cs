using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Floorplan.Verification;

/// <summary>
/// Content-addressed SHA-256 proof cache for Z3 <see cref="Z3Status.Proved"/> verdicts,
/// backed by an in-memory map and an optional on-disk <c>.floorplan-cache/</c> directory.
/// </summary>
internal sealed class ProofCache
{
    internal const string FormatVersion = "floorplan-proof-v1";
    internal const string ProofFileExtension = ".proof";
    private const long MaxCacheFileBytes = 512;

    private static readonly IReadOnlyDictionary<string, string> EmptyCounterexample =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, Z3Verdict> _memory = new(StringComparer.Ordinal);
    private readonly string? _cacheDirectory;

    public ProofCache(string? cacheDirectory)
    {
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? null
            : Path.GetFullPath(cacheDirectory);
    }

    public string? CacheDirectory => _cacheDirectory;

    public static string ComputeKey(string smtScript)
    {
        string normalized = smtScript
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{FormatVersion}\n{normalized}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public bool TryGet(string key, [NotNullWhen(true)] out Z3Verdict? verdict)
    {
        if (_memory.TryGetValue(key, out Z3Verdict? memHit))
        {
            verdict = memHit with { FromCache = true };
            return true;
        }

        if (_cacheDirectory is string cacheDir && TryReadFromDisk(cacheDir, key, out Z3Verdict? diskHit))
        {
            _memory[key] = diskHit with { FromCache = false };
            verdict = diskHit;
            return true;
        }

        verdict = null;
        return false;
    }

    public void StoreProved(string key, Z3Verdict verdict)
    {
        if (verdict.Status != Z3Status.Proved)
        {
            return;
        }

        _memory[key] = verdict with { FromCache = false };

        if (_cacheDirectory is string cacheDir)
        {
            _ = TryWriteToDisk(cacheDir, key);
        }
    }

    private static bool TryReadFromDisk(string cacheDir, string key, [NotNullWhen(true)] out Z3Verdict? verdict)
    {
        verdict = null;
        string path = GetProofPath(cacheDir, key);

        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxCacheFileBytes)
            {
                return false;
            }

            string raw = File.ReadAllText(path, Encoding.UTF8)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Trim();

            string expected = $"{FormatVersion}\n{key}\nunsat";
            if (!string.Equals(raw, expected, StringComparison.Ordinal))
            {
                return false;
            }

            verdict = new Z3Verdict(Z3Status.Proved, EmptyCounterexample, "unsat", FromCache: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryWriteToDisk(string cacheDir, string key)
    {
        string targetPath = GetProofPath(cacheDir, key);
        string tempPath = Path.Combine(cacheDir, $"{key}.{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(cacheDir);
            string payload = $"{FormatVersion}\n{key}\nunsat\n";
            File.WriteAllText(tempPath, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, targetPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = TryDeleteTempFile(tempPath);
            return false;
        }
    }

    private static string GetProofPath(string cacheDir, string key)
    {
        return Path.Combine(cacheDir, $"{key}{ProofFileExtension}");
    }

    private static bool TryDeleteTempFile(string path)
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
}
