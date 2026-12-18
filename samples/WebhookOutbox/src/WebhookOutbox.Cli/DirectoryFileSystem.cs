using System.Text;
using Floorplan.Simulation;

namespace WebhookOutbox.Cli;

/// <summary>Publishes fully written files with a same-directory rename when flushed.</summary>
internal sealed class DirectoryFileSystem : IFloorplanFileSystem
{
    private readonly string _directory;

    public DirectoryFileSystem(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public bool Exists(string path) => File.Exists(Resolve(path));

    public string? ReadAllText(string path) => ReadAllBytes(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    public byte[]? ReadAllBytes(string path)
    {
        try
        {
            return File.ReadAllBytes(Resolve(path));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    public void WriteAllText(string path, string content) => WriteAllBytes(path, Encoding.UTF8.GetBytes(content));

    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        using var stream = new FileStream(Resolve(path) + ".staging", FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(data);
    }

    public void Flush(string path)
    {
        string target = Resolve(path);
        string staging = target + ".staging";
        using (var stream = new FileStream(staging, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            stream.Flush(flushToDisk: true);
        }

        File.Move(staging, target, overwrite: true);
    }

    public bool Delete(string path)
    {
        string target = Resolve(path);
        bool exists = File.Exists(target);
        File.Delete(target);
        return exists;
    }

    private string Resolve(string path)
    {
        string name = Path.GetFileName(path);
        if (name.Length == 0 || name is "." or "..")
        {
            throw new ArgumentException("Expected an outbox file name.", nameof(path));
        }

        return Path.Combine(_directory, "event-" + name);
    }
}
