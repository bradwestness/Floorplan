namespace Floorplan.Simulation;

/// <summary>
/// Deterministic outbound HTTP capability (<c>http</c>) automatically provisioned by Floorplan's
/// Faultline-backed virtual host during <c>#### Scenario:</c> and <c>#### Simulate</c> verification.
/// </summary>
[FloorplanCapability(Capability = "http")]
public interface IFloorplanHttpClient
{
    /// <summary>
    /// Sends a synchronous virtual HTTP request and records the outbound call for scenario assertions.
    /// </summary>
    /// <param name="method">HTTP method (for example, <c>GET</c> or <c>POST</c>).</param>
    /// <param name="url">Target request URL.</param>
    /// <param name="body">Optional UTF-8 request body.</param>
    /// <returns>The stubbed <see cref="FloorplanHttpResponse"/>.</returns>
    FloorplanHttpResponse Send(string method, string url, string? body = null);

    /// <summary>
    /// Sends an asynchronous virtual HTTP request inside the active Faultline simulation.
    /// </summary>
    /// <param name="method">HTTP method (for example, <c>GET</c> or <c>POST</c>).</param>
    /// <param name="url">Target request URL.</param>
    /// <param name="body">Optional UTF-8 request body.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The stubbed <see cref="FloorplanHttpResponse"/>.</returns>
    Task<FloorplanHttpResponse> SendAsync(
        string method,
        string url,
        string? body = null,
        CancellationToken cancellationToken = default);
}
