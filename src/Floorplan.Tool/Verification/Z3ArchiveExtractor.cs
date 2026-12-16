using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Performs bounded SHA-256 archive streaming and safe, atomic extraction of Z3 release zips.
/// </summary>
internal static class Z3ArchiveExtractor
{
    public const long MaxArchiveBytes = 256L * 1024 * 1024;
    public const long MaxTotalExtractedBytes = 256L * 1024 * 1024;
    public const int MaxExtractedEntries = 16;
    private const long MaxExtractedEntryBytes = 128L * 1024 * 1024;
    private const int UnixFileTypeMask = 0xF000;
    private const int UnixRegularFileMode = 0x8000;

    public static async Task<string> DownloadAndHashAsync(
        string url,
        string destinationPath,
        Func<string, Stream, CancellationToken, Task> downloader,
        CancellationToken cancellationToken)
    {
        await using var fileStream = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var hashingStream = new BoundedHashingWriteStream(fileStream, hasher, MaxArchiveBytes);

        await downloader(url, hashingStream, cancellationToken).ConfigureAwait(false);
        await hashingStream.FlushAsync(cancellationToken).ConfigureAwait(false);

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    public static bool VerifySha256(string expectedHex, string actualHex)
    {
        byte[] expectedBytes = Convert.FromHexString(expectedHex);
        byte[] actualBytes = Convert.FromHexString(actualHex);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public static string ExtractAndInstallAtomically(
        string zipPath,
        string stageDir,
        string targetDir,
        Z3ReleaseAsset asset,
        OSPlatform platform)
    {
        return ExtractAndInstallAtomically(
            zipPath,
            stageDir,
            targetDir,
            asset,
            platform,
            MaxTotalExtractedBytes,
            MaxExtractedEntries);
    }

    internal static string ExtractAndInstallAtomically(
        string zipPath,
        string stageDir,
        string targetDir,
        Z3ReleaseAsset asset,
        OSPlatform platform,
        long maxTotalExtractedBytes,
        int maxExtractedEntries)
    {
        Directory.CreateDirectory(stageDir);
        string fullStageDir = Path.GetFullPath(stageDir);
        string stagePrefix = fullStageDir.EndsWith(Path.DirectorySeparatorChar)
            ? fullStageDir
            : fullStageDir + Path.DirectorySeparatorChar;
        bool isWindows = platform == OSPlatform.Windows;
        List<string> stagedSupportFiles = [];
        HashSet<string> seenFileNames = new(StringComparer.OrdinalIgnoreCase);
        string? stagedExecutable = null;
        long totalExtractedBytes = 0;
        int extractedEntries = 0;

        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (!TryClassifyArchiveEntry(entry, asset.ExecutableName, isWindows, out string? fileName, out bool isMainExe))
                {
                    continue;
                }

                ValidateRegularEntry(entry);

                if (!seenFileNames.Add(fileName))
                {
                    throw new InvalidDataException($"Archive contains duplicate entry for '{fileName}'.");
                }

                extractedEntries++;
                if (extractedEntries > maxExtractedEntries)
                {
                    throw new InvalidDataException($"Archive contains more than {maxExtractedEntries} extractable entries.");
                }

                ValidateEntrySizeHeader(entry, maxTotalExtractedBytes, totalExtractedBytes);
                string stagedPath = ResolveStagedPath(fullStageDir, stagePrefix, fileName, entry.FullName);
                ExtractBoundedEntry(entry, stagedPath, maxTotalExtractedBytes, ref totalExtractedBytes);

                if (isMainExe)
                {
                    stagedExecutable = stagedPath;
                }
                else
                {
                    stagedSupportFiles.Add(stagedPath);
                }
            }
        }

        if (stagedExecutable is null)
        {
            throw new InvalidDataException($"Pinned archive '{asset.FileName}' did not contain 'bin/{asset.ExecutableName}'.");
        }

        if (!OperatingSystem.IsWindows() && !isWindows)
        {
            File.SetUnixFileMode(
                stagedExecutable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        // Move support DLLs before the main executable so executable presence acts as an atomic commit marker.
        foreach (string supportPath in stagedSupportFiles)
        {
            string destSupport = Path.Combine(targetDir, Path.GetFileName(supportPath));
            File.Move(supportPath, destSupport, overwrite: true);
        }

        string finalExePath = Path.Combine(targetDir, asset.ExecutableName);
        File.Move(stagedExecutable, finalExePath, overwrite: true);
        return finalExePath;
    }

    private static bool TryClassifyArchiveEntry(
        ZipArchiveEntry entry,
        string executableName,
        bool isWindows,
        [NotNullWhen(true)] out string? safeFileName,
        out bool isMainExecutable)
    {
        safeFileName = null;
        isMainExecutable = false;

        string normalized = entry.FullName.Replace('\\', '/');
        if (!IsSafeArchivePath(normalized))
        {
            return false;
        }

        string[] segments = normalized.Split('/', StringSplitOptions.None);
        if (segments.Length is not (2 or 3)
            || !AreValidPathSegments(segments)
            || !string.Equals(segments[^2], "bin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fileName = segments[^1];
        if (string.Equals(fileName, executableName, StringComparison.OrdinalIgnoreCase))
        {
            safeFileName = executableName;
            isMainExecutable = true;
            return true;
        }

        if (isWindows && IsWindowsRuntimeDll(fileName))
        {
            safeFileName = fileName;
            return true;
        }

        return false;
    }

    private static bool IsSafeArchivePath(string normalized)
    {
        if (string.IsNullOrEmpty(normalized)
            || normalized.EndsWith('/')
            || normalized.StartsWith('/')
            || normalized.Contains("..", StringComparison.Ordinal)
            || normalized.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in normalized)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreValidPathSegments(string[] segments)
    {
        foreach (string segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateRegularEntry(ZipArchiveEntry entry)
    {
        int unixFileType = (entry.ExternalAttributes >>> 16) & UnixFileTypeMask;
        if (unixFileType != 0 && unixFileType != UnixRegularFileMode)
        {
            throw new InvalidDataException(
                $"Archive entry '{entry.FullName}' is not a regular file (POSIX file type 0x{unixFileType:X4} rejected).");
        }
    }

    private static void ValidateEntrySizeHeader(
        ZipArchiveEntry entry,
        long maxTotalExtractedBytes,
        long totalExtractedBytes)
    {
        if (entry.Length > MaxExtractedEntryBytes)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' exceeds maximum allowed size.");
        }

        if (entry.Length > maxTotalExtractedBytes - totalExtractedBytes)
        {
            throw new InvalidDataException($"Archive entry '{entry.FullName}' exceeds cumulative extracted size limit.");
        }
    }

    private static string ResolveStagedPath(
        string fullStageDir,
        string stagePrefix,
        string fileName,
        string entryFullName)
    {
        string stagedPath = Path.GetFullPath(Path.Combine(fullStageDir, fileName));
        if (!stagedPath.StartsWith(stagePrefix, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Archive entry '{entryFullName}' resolved outside staging directory.");
        }

        return stagedPath;
    }

    private static bool IsWindowsRuntimeDll(string fileName)
    {
        if (!IsSafeAsciiFileName(fileName)
            || !fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fileName.StartsWith("msvcp", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("vcruntime", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("vcomp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeAsciiFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)
            || fileName[0] == '.'
            || fileName.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in fileName)
        {
            bool allowed = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '.' or '_' or '-';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    private static void ExtractBoundedEntry(
        ZipArchiveEntry entry,
        string destinationPath,
        long maxTotalExtractedBytes,
        ref long totalExtractedBytes)
    {
        using Stream source = entry.Open();
        using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > MaxExtractedEntryBytes)
            {
                throw new InvalidDataException($"Extracted entry '{entry.FullName}' exceeded {MaxExtractedEntryBytes} bytes.");
            }

            totalExtractedBytes += read;
            if (totalExtractedBytes > maxTotalExtractedBytes)
            {
                throw new InvalidDataException($"Total extracted archive size exceeded {maxTotalExtractedBytes} bytes.");
            }

            target.Write(buffer, 0, read);
        }
    }

    private sealed class BoundedHashingWriteStream(Stream inner, IncrementalHash hasher, long maxBytes) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position
        {
            get => _written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            AdvanceAndCheck(count);
            hasher.AppendData(buffer, offset, count);
            inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            AdvanceAndCheck(buffer.Length);
            hasher.AppendData(buffer);
            inner.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AdvanceAndCheck(buffer.Length);
            hasher.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        private void AdvanceAndCheck(int count)
        {
            _written += count;
            if (_written > maxBytes)
            {
                throw new InvalidDataException($"Downloaded archive exceeded maximum allowed size of {maxBytes} bytes.");
            }
        }
    }
}
