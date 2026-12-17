namespace Floorplan.Simulation;

/// <summary>
/// Deterministic virtual filesystem capability (<c>fs</c>) backed by Faultline's <c>SimFileSystem</c>
/// during <c>#### Scenario:</c> and <c>#### Simulate</c> verification.
/// </summary>
[FloorplanCapability(Capability = "fs")]
public interface IFloorplanFileSystem
{
    /// <summary>
    /// Returns <see langword="true"/> if a file exists at <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <returns><see langword="true"/> when present; otherwise <see langword="false"/>.</returns>
    bool Exists(string path);

    /// <summary>
    /// Reads the UTF-8 contents of <paramref name="path"/>, or <see langword="null"/> when absent.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <returns>File text, or <see langword="null"/> when absent.</returns>
    string? ReadAllText(string path);

    /// <summary>
    /// Reads the raw bytes of <paramref name="path"/>, or <see langword="null"/> when absent.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <returns>File bytes, or <see langword="null"/> when absent.</returns>
    byte[]? ReadAllBytes(string path);

    /// <summary>
    /// Writes UTF-8 text to <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <param name="content">UTF-8 file content.</param>
    void WriteAllText(string path, string content);

    /// <summary>
    /// Writes raw bytes to <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <param name="data">Raw bytes to persist.</param>
    void WriteAllBytes(string path, ReadOnlySpan<byte> data);

    /// <summary>
    /// Deletes <paramref name="path"/> if present.
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    /// <returns><see langword="true"/> if a file existed and was deleted; otherwise <see langword="false"/>.</returns>
    bool Delete(string path);

    /// <summary>
    /// Flushes buffered writes for <paramref name="path"/> to durable virtual storage so they survive
    /// a simulated host crash (<c>When crash</c>).
    /// </summary>
    /// <param name="path">Virtual file path.</param>
    void Flush(string path)
    {
    }
}
