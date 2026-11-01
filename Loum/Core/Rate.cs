namespace Loum.Core;

/// <summary>
/// <c>{ amount, every }</c> in sim units: <see cref="Amount"/> in total over every
/// <see cref="Every"/> ticks, spread evenly, one integer step per tick at the finest grain ("Rates
/// are continuous" in <c>Docs/Architecture.md</c>). Read from the data, never changed.
/// </summary>
/// <param name="Amount">How much over one period, in sim units (basis points for a need).</param>
/// <param name="Every">The period in ticks, at least 1.</param>
public readonly record struct Rate(long Amount, long Every);
