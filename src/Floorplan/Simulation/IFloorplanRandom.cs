namespace Floorplan.Simulation;

/// <summary>
/// Deterministic seeded PRNG capability (<c>rng</c>) backed by Faultline's <c>SimRandom</c>
/// during <c>#### Scenario:</c> and <c>#### Simulate</c> verification.
/// </summary>
[FloorplanCapability(Capability = "rng")]
public interface IFloorplanRandom
{
    /// <summary>
    /// Gets the deterministic simulation seed governing this PRNG stream.
    /// </summary>
    ulong Seed { get; }

    /// <summary>
    /// Returns a deterministic integer in <c>[minInclusive, maxExclusive)</c>.
    /// </summary>
    /// <param name="minInclusive">Inclusive lower bound.</param>
    /// <param name="maxExclusive">Exclusive upper bound.</param>
    /// <returns>A deterministic pseudo-random integer.</returns>
    int NextInt(int minInclusive, int maxExclusive);

    /// <summary>
    /// Returns a deterministic 64-bit integer in <c>[minInclusive, maxExclusive)</c>.
    /// </summary>
    /// <param name="minInclusive">Inclusive lower bound.</param>
    /// <param name="maxExclusive">Exclusive upper bound.</param>
    /// <returns>A deterministic pseudo-random 64-bit integer.</returns>
    long NextInt64(long minInclusive, long maxExclusive);

    /// <summary>
    /// Returns a deterministic double in <c>[0.0, 1.0)</c>.
    /// </summary>
    /// <returns>A deterministic pseudo-random double.</returns>
    double NextDouble();

    /// <summary>
    /// Returns <see langword="true"/> with the given deterministic probability in <c>[0.0, 1.0]</c>.
    /// </summary>
    /// <param name="probability">Success probability in <c>[0.0, 1.0]</c>.</param>
    /// <returns><see langword="true"/> if the draw succeeds; otherwise <see langword="false"/>.</returns>
    bool Chance(double probability);
}
