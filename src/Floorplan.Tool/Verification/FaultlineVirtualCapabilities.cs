#pragma warning disable CA2007 // Continuations inside Faultline SimWorld MUST stay on SimSynchronizationContext
using System.Text;
using Faultline;
using Faultline.Storage;
using Floorplan.Simulation;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Records a single outbound virtual HTTP request dispatched through <see cref="FaultlineVirtualHost"/>.
/// </summary>
internal readonly record struct VirtualHttpCall(string Method, string Url, string Body);

internal sealed class VirtualKvStore : IFloorplanKeyValueStore
{
    private readonly SortedDictionary<string, byte[]> _entries = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, byte[]> Entries => _entries;

    public string? GetString(string key) => _entries.TryGetValue(key, out byte[]? bytes) ? Encoding.UTF8.GetString(bytes) : null;

    public byte[]? GetBytes(string key) => _entries.TryGetValue(key, out byte[]? bytes) ? [.. bytes] : null;

    public void SetString(string key, string value) => _entries[key] = Encoding.UTF8.GetBytes(value);

    public void SetBytes(string key, ReadOnlySpan<byte> value) => _entries[key] = value.ToArray();

    public bool Delete(string key) => _entries.Remove(key);

    public bool ContainsKey(string key) => _entries.ContainsKey(key);
}

internal sealed class VirtualFileSystem(SimFileSystem simFs) : IFloorplanFileSystem
{
    private readonly HashSet<string> _deleted = new(StringComparer.Ordinal);

    public bool Exists(string path)
    {
        return TryNormalizeKey(path, out string key)
            && !_deleted.Contains(key)
            && simFs.Exists(key);
    }

    public string? ReadAllText(string path)
    {
        byte[]? bytes = ReadAllBytes(path);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public byte[]? ReadAllBytes(string path)
    {
        if (!TryNormalizeKey(path, out string key) || _deleted.Contains(key) || !simFs.Exists(key))
        {
            return null;
        }

        // SimFileStream overrides Read() directly; avoid FileStream.CopyTo which bypasses Stream.Read.
        using FileStream stream = simFs.OpenFileStream(key, FileMode.Open, FileAccess.Read);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[4096];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    public void WriteAllText(string path, string content)
    {
        WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
    }

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        if (!TryNormalizeKey(path, out string key))
        {
            throw new ArgumentException($"Invalid virtual filesystem path '{path}'.", nameof(path));
        }

        using (FileStream stream = simFs.OpenFileStream(key, FileMode.Create, FileAccess.Write))
        {
            stream.Write(data);
            stream.Flush();
        }

        _deleted.Remove(key);
    }

    public bool Delete(string path)
    {
        if (!TryNormalizeKey(path, out string key) || _deleted.Contains(key) || !simFs.Exists(key))
        {
            return false;
        }

        _deleted.Add(key);
        return true;
    }

    public SortedDictionary<string, byte[]> SnapshotFiles()
    {
        var snapshot = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string file in simFs.ListFiles())
        {
            if (TryNormalizeKey(file, out string key) && !_deleted.Contains(key) && ReadAllBytes(key) is { } data)
            {
                snapshot[key] = data;
            }
        }

        return snapshot;
    }

    private static bool TryNormalizeKey(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string[] rawSegments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(rawSegments.Length);
        foreach (string segment in rawSegments)
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(segment);
        }

        if (stack.Count == 0)
        {
            return false;
        }

        normalized = string.Join('/', stack);
        return true;
    }
}

internal sealed class VirtualHttpClient(SimWorld world) : IFloorplanHttpClient
{
    private readonly Dictionary<(string Method, string Url), Queue<FloorplanHttpResponse>> _stubs = [];
    private readonly Dictionary<(string Method, string Url), FloorplanHttpResponse> _lastStub = [];
    private readonly List<VirtualHttpCall> _calls = [];

    public IReadOnlyList<VirtualHttpCall> Calls => _calls;

    public void RegisterStub(string method, string url, FloorplanHttpResponse response)
    {
        (string, string) key = (method.ToUpperInvariant(), url);
        if (!_stubs.TryGetValue(key, out Queue<FloorplanHttpResponse>? queue))
        {
            queue = new Queue<FloorplanHttpResponse>();
            _stubs[key] = queue;
        }

        queue.Enqueue(response);
        _lastStub[key] = response;
    }

    public FloorplanHttpResponse Send(string method, string url, string? body = null)
    {
        string normalizedMethod = method.ToUpperInvariant();
        _calls.Add(new VirtualHttpCall(normalizedMethod, url, body ?? string.Empty));
        (string, string) key = (normalizedMethod, url);

        if (_stubs.TryGetValue(key, out Queue<FloorplanHttpResponse>? queue) && queue.Count > 0)
        {
            return queue.Dequeue();
        }

        if (_lastStub.TryGetValue(key, out FloorplanHttpResponse repeat))
        {
            return repeat;
        }

        return new FloorplanHttpResponse(404, string.Empty);
    }

    public async Task<FloorplanHttpResponse> SendAsync(
        string method,
        string url,
        string? body = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await world.YieldAsync();
        return Send(method, url, body);
    }
}

internal sealed class VirtualConsole : IFloorplanConsole
{
    private readonly StringBuilder _full = new();
    private readonly StringBuilder _step = new();

    public string StepOutput => _step.ToString();

    public string FullTranscript => _full.ToString();

    public void BeginStep() => _step.Clear();

    public void Write(string text)
    {
        _step.Append(text);
        _full.Append(text);
    }

    public void WriteLine(string text)
    {
        _step.Append(text).Append('\n');
        _full.Append(text).Append('\n');
    }
}

internal sealed class VirtualRandom(SimRandom random) : IFloorplanRandom
{
    private long _drawCount;
    private ulong _digest = 14695981039346656037UL;

    public ulong Seed => random.Seed;

    public long DrawCount => _drawCount;

    public ulong DrawDigest => _digest;

    public int NextInt(int minInclusive, int maxExclusive)
    {
        int value = random.NextInt(minInclusive, maxExclusive);
        RecordDraw(unchecked((ulong)value));
        return value;
    }

    public long NextInt64(long minInclusive, long maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minInclusive, maxExclusive);
        ulong range = unchecked((ulong)maxExclusive - (ulong)minInclusive);
        ulong threshold = unchecked(0UL - range) % range;
        ulong sample;
        do
        {
            sample = random.NextUInt64();
        }
        while (sample < threshold);

        long result = unchecked(minInclusive + (long)(sample % range));
        RecordDraw(unchecked((ulong)result));
        return result;
    }

    public double NextDouble()
    {
        double value = random.NextDouble();
        RecordDraw(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));
        return value;
    }

    public bool Chance(double probability)
    {
        bool result = random.NextBool(probability);
        RecordDraw(result ? 1UL : 0UL);
        return result;
    }

    private void RecordDraw(ulong bits)
    {
        _drawCount++;
        _digest = unchecked((_digest ^ bits) * 1099511628211UL);
    }
}
