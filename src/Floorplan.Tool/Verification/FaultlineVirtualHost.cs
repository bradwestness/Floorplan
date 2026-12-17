#pragma warning disable CA2007 // Continuations inside Faultline SimWorld MUST stay on SimSynchronizationContext
using System.Globalization;
using System.Reflection;
using System.Text;
using Faultline;
using Floorplan.Simulation;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Faultline-powered deterministic virtual host providing seeded virtual time (<see cref="SimClock"/>),
/// PRNG (<see cref="SimRandom"/>), in-memory filesystem (<c>SimFileSystem</c>), key-value store,
/// stubbed outbound HTTP client with call logging, and stdout capture for <c>#### Scenario:</c> and
/// <c>#### Simulate</c> verification.
/// </summary>
internal sealed class FaultlineVirtualHost : IDisposable
{
    public const int DefaultMaxSteps = 100_000;

    private readonly VirtualKvStore _db;
    private readonly VirtualFileSystem _fs;
    private readonly VirtualHttpClient _http;
    private readonly VirtualConsole _console;
    private readonly VirtualRandom _random;

    private FaultlineVirtualHost(ulong seed, int maxSteps)
    {
        Seed = seed;
        World = new SimWorld(new SimWorldOptions
        {
            Seed = seed,
            MaxSteps = maxSteps,
        });
        Host = World.AddHost("sut");
        Host.FileSystem.Config.MinLatency = TimeSpan.Zero;
        Host.FileSystem.Config.MaxLatency = TimeSpan.Zero;

        _db = new VirtualKvStore();
        _fs = new VirtualFileSystem(Host.FileSystem);
        _http = new VirtualHttpClient(World);
        _console = new VirtualConsole();
        _random = new VirtualRandom(World.Random);
    }

    public ulong Seed { get; }

    public SimWorld World { get; }

    public SimHost Host { get; }

    public IFloorplanKeyValueStore Db => _db;

    public IFloorplanFileSystem Fs => _fs;

    public IFloorplanHttpClient Http => _http;

    public IFloorplanConsole Console => _console;

    public IFloorplanRandom Random => _random;

    public TimeProvider Clock => Host.Clock;

    public IReadOnlyList<VirtualHttpCall> HttpCalls => _http.Calls;

    public string StepStdout => _console.StepOutput;

    public static FaultlineVirtualHost Create(ulong seed, int maxSteps = DefaultMaxSteps)
    {
        return new FaultlineVirtualHost(seed, maxSteps);
    }

    public void RegisterHttpStub(string method, string url, int statusCode, string body)
    {
        _http.RegisterStub(method, url, new FloorplanHttpResponse(statusCode, body));
    }

    public void BeginInvocationStep()
    {
        _console.BeginStep();
    }

    public object? CreateTargetInstance(Type targetType)
    {
        return VirtualHostInvoker.CreateTargetInstance(this, targetType);
    }

    public object? ExecuteMethod(object? instance, MethodInfo method, object?[] args)
    {
        return World.Run(async _ => await VirtualHostInvoker.InvokeMethodCoreAsync(instance, method, args));
    }

    public string CaptureStateDigest()
    {
        var sb = new StringBuilder();
        AppendFrame(sb, "steps", World.StepCount.ToString(CultureInfo.InvariantCulture));
        AppendFrame(sb, "time", Host.Clock.GetUtcNow().UtcTicks.ToString(CultureInfo.InvariantCulture));
        AppendFrame(sb, "rng_count", _random.DrawCount.ToString(CultureInfo.InvariantCulture));
        AppendFrame(sb, "rng_hash", _random.DrawDigest.ToString("X16", CultureInfo.InvariantCulture));
        AppendFrame(sb, "stdout", _console.FullTranscript);

        AppendFrame(sb, "db_count", _db.Entries.Count.ToString(CultureInfo.InvariantCulture));
        foreach ((string k, byte[] v) in _db.Entries)
        {
            AppendFrame(sb, "db_k", k);
            AppendFrame(sb, "db_v", Convert.ToHexString(v));
        }

        SortedDictionary<string, byte[]> files = _fs.SnapshotFiles();
        AppendFrame(sb, "fs_count", files.Count.ToString(CultureInfo.InvariantCulture));
        foreach ((string path, byte[] v) in files)
        {
            AppendFrame(sb, "fs_k", path);
            AppendFrame(sb, "fs_v", Convert.ToHexString(v));
        }

        AppendFrame(sb, "http_count", _http.Calls.Count.ToString(CultureInfo.InvariantCulture));
        foreach (VirtualHttpCall call in _http.Calls)
        {
            AppendFrame(sb, "http_m", call.Method);
            AppendFrame(sb, "http_u", call.Url);
            AppendFrame(sb, "http_b", call.Body);
        }

        return sb.ToString();
    }

    public bool TryResolveCapability(Type requestedType, out object? instance)
    {
        if (requestedType == typeof(IFloorplanKeyValueStore))
        {
            instance = _db;
            return true;
        }

        if (requestedType == typeof(IFloorplanFileSystem))
        {
            instance = _fs;
            return true;
        }

        if (requestedType == typeof(IFloorplanHttpClient))
        {
            instance = _http;
            return true;
        }

        if (requestedType == typeof(IFloorplanConsole))
        {
            instance = _console;
            return true;
        }

        if (requestedType == typeof(IFloorplanRandom))
        {
            instance = _random;
            return true;
        }

        if (requestedType == typeof(TimeProvider))
        {
            instance = Host.Clock;
            return true;
        }

        instance = null;
        return false;
    }

    public void Dispose()
    {
        Host.Dispose();
    }

    private static void AppendFrame(StringBuilder sb, string tag, string value)
    {
        sb.Append(tag).Append('#').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('|');
    }
}
