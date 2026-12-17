namespace Floorplan.Simulation;

/// <summary>
/// Deterministic HTTP response envelope returned by <see cref="IFloorplanHttpClient"/>.
/// </summary>
/// <param name="StatusCode">HTTP status code (for example, <c>200</c> or <c>503</c>).</param>
/// <param name="Body">UTF-8 response body text.</param>
public readonly record struct FloorplanHttpResponse(int StatusCode, string Body);
