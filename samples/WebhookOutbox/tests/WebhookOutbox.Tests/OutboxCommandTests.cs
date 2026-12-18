using System.Globalization;
using WebhookOutbox.Cli;

namespace WebhookOutbox.Tests;

public sealed class OutboxCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("floorplan-outbox-");

    [Fact]
    public void RetriesAcrossCommandsAndRecordsDeliveryOnlyOnce()
    {
        Assert.Equal((0, "queued"), Run("queue", "Invoice12", "ready"));
        Assert.Equal((1, "retry"), Run("dispatch", "invoice12", "503"));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "receiver", "event-invoice12.payload")));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "outbox", "event-invoice12.outcome")));

        Assert.Equal((0, "delivered"), Run("dispatch", "invoice12"));
        Assert.Equal((0, "delivered"), Run("dispatch", "invoice12", "422"));
        Assert.Equal((0, "queued"), Run("queue", "invoice12", "ready"));
        Assert.Equal((1, "conflict"), Run("queue", "invoice12", "changed"));
        Assert.Equal("ready", File.ReadAllText(Path.Combine(_root.FullName, "receiver", "event-invoice12.payload")));
    }

    [Fact]
    public void RetryAfterReceiverAcceptedButBeforeReceiptWasPublished()
    {
        Assert.Equal((0, "queued"), Run("queue", "Report7", "ready"));
        string receiver = Directory.CreateDirectory(Path.Combine(_root.FullName, "receiver")).FullName;
        string received = Path.Combine(receiver, "event-report7.payload");
        File.WriteAllText(received, "ready");
        File.WriteAllText(Path.Combine(_root.FullName, "outbox", "event-report7.outcome.staging"), "partial");

        Assert.Equal((0, "delivered"), Run("dispatch", "report7"));
        Assert.Single(Directory.GetFiles(receiver));
        Assert.Equal("ready", File.ReadAllText(received));
        Assert.Equal("delivered", File.ReadAllText(Path.Combine(_root.FullName, "outbox", "event-report7.outcome")));
    }

    [Fact]
    public void InvalidIdsAndPermanentRejectionsNeverReachTheReceiver()
    {
        Assert.Equal((1, "invalid"), Run("queue", "../escape", "ready"));
        Assert.Equal((1, "missing"), Run("dispatch", "unknown"));
        Assert.Equal((0, "queued"), Run("queue", "bad", "ready"));
        Assert.Equal((1, "rejected"), Run("dispatch", "bad", "422"));
        Assert.Equal((1, "rejected"), Run("dispatch", "bad"));
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "receiver")));
        Assert.False(File.Exists(Path.Combine(_root.FullName, "event-escape.payload")));
    }

    [Fact]
    public void DeviceLikeEventIdsUseOrdinaryFiles()
    {
        Assert.Equal((0, "queued"), Run("queue", "NUL", "ready"));
        Assert.Equal((0, "delivered"), Run("dispatch", "NUL"));
        Assert.Equal("ready", File.ReadAllText(Path.Combine(_root.FullName, "receiver", "event-nul.payload")));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private (int ExitCode, string Output) Run(string command, params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        int exitCode = OutboxCommand.Run([command, _root.FullName, .. arguments], output, error);
        Assert.Equal(string.Empty, error.ToString());
        return (exitCode, output.ToString().TrimEnd());
    }
}
