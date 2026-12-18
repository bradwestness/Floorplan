using System.Globalization;
using WebhookOutbox.Core;

namespace WebhookOutbox.Cli;

public static class OutboxCommand
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        bool enqueue = args is ["queue", _, _, _];
        int status = 204;
        bool dispatch = args is ["dispatch", _, _]
            || (args is ["dispatch", _, _, _]
                && int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out status)
                && status is >= 100 and <= 599);
        if (!enqueue && !dispatch)
        {
            error.WriteLine("Usage: queue <directory> <id> <payload> | dispatch <directory> <id> [http-status]");
            return 2;
        }

        try
        {
            string root = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(root);
            using var gate = new FileStream(Path.Combine(root, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var store = new DirectoryFileSystem(Path.Combine(root, "outbox"));
            var receiver = new DemoReceiver(Path.Combine(root, "receiver"), status);
            var service = new OutboxService(store, receiver);
            string result = enqueue ? service.Queue(args[2], args[3]) : service.Dispatch(args[2]);
            output.WriteLine(result);
            return result is "queued" or "delivered" ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
    }
}
