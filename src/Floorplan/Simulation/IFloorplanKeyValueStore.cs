namespace Floorplan.Simulation;

/// <summary>
/// Deterministic key-value database capability (<c>db</c>) automatically provisioned by Floorplan's
/// Faultline-backed virtual host during <c>#### Scenario:</c> and <c>#### Simulate</c> verification.
/// </summary>
[FloorplanCapability(Capability = "db")]
public interface IFloorplanKeyValueStore
{
    /// <summary>
    /// Reads the UTF-8 string stored at <paramref name="key"/>, or <see langword="null"/> when absent.
    /// </summary>
    /// <param name="key">Key to look up.</param>
    /// <returns>The stored UTF-8 value, or <see langword="null"/> if missing.</returns>
    string? GetString(string key);

    /// <summary>
    /// Reads a copy of the raw bytes stored at <paramref name="key"/>, or <see langword="null"/> when absent.
    /// </summary>
    /// <param name="key">Key to look up.</param>
    /// <returns>The stored bytes, or <see langword="null"/> if missing.</returns>
    byte[]? GetBytes(string key);

    /// <summary>
    /// Writes a UTF-8 string value for <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Target key.</param>
    /// <param name="value">UTF-8 string value to store.</param>
    void SetString(string key, string value);

    /// <summary>
    /// Writes raw bytes for <paramref name="key"/>.
    /// </summary>
    /// <param name="key">Target key.</param>
    /// <param name="value">Bytes to store.</param>
    void SetBytes(string key, ReadOnlySpan<byte> value);

    /// <summary>
    /// Removes <paramref name="key"/> from the store.
    /// </summary>
    /// <param name="key">Target key.</param>
    /// <returns><see langword="true"/> if the key existed and was removed; otherwise <see langword="false"/>.</returns>
    bool Delete(string key);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="key"/> currently exists in the store.
    /// </summary>
    /// <param name="key">Target key.</param>
    /// <returns><see langword="true"/> if present; otherwise <see langword="false"/>.</returns>
    bool ContainsKey(string key);
}
