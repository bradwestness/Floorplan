namespace Floorplan.Simulation;

/// <summary>
/// Deterministic stdout capture capability (<c>console</c>) automatically provisioned by Floorplan's
/// virtual host during <c>#### Scenario:</c> and <c>#### Simulate</c> verification.
/// </summary>
[FloorplanCapability(Capability = "console")]
public interface IFloorplanConsole
{
    /// <summary>
    /// Appends <paramref name="text"/> to the captured stdout buffer.
    /// </summary>
    /// <param name="text">Text to write.</param>
    void Write(string text);

    /// <summary>
    /// Appends <paramref name="text"/> followed by a LF newline (<c>\n</c>) to the captured stdout buffer.
    /// </summary>
    /// <param name="text">Line text to write.</param>
    void WriteLine(string text);
}
