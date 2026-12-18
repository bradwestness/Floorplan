using Floorplan.Simulation;

namespace WebhookOutbox.Cli;

/// <summary>Local receiver that stores a payload once per event URL and can return a chosen HTTP status.</summary>
internal sealed class DemoReceiver(string directory, int status) : IFloorplanHttpClient
{
    public FloorplanHttpResponse Send(string method, string url, string? body = null)
    {
        if (status is < 200 or >= 300)
        {
            return new(status, string.Empty);
        }

        var receiver = new DirectoryFileSystem(directory);
        string id = new Uri(url).Segments[^1];
        string path = $"{id}.payload";
        string payload = body ?? string.Empty;
        string? existing = receiver.ReadAllText(path);
        if (existing is null)
        {
            receiver.WriteAllText(path, payload);
            receiver.Flush(path);
        }
        else if (!string.Equals(existing, payload, StringComparison.Ordinal))
        {
            return new(409, string.Empty);
        }

        return new(status, string.Empty);
    }

    public Task<FloorplanHttpResponse> SendAsync(
        string method,
        string url,
        string? body = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Send(method, url, body));
    }
}
