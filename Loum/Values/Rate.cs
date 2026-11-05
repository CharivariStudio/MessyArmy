namespace Loum.Values;

/// <summary>
/// <c>{ amount, every }</c> in sim units: <see cref="Amount"/> in total over every
/// <see cref="Every"/> ticks, spread evenly, one integer step per tick at the finest grain ("Rates
/// are continuous" in <c>Docs/Architecture.md</c>). Read from the data, never changed.
/// </summary>
/// <param name="Amount">How much over one period, in sim units (a stat's hundredths for a need's decay).</param>
/// <param name="Every">The period in ticks, at least 1.</param>
public readonly record struct Rate(long Amount, long Every)
{
    /// <summary>Nothing, ever: what an optional rate the data doesn't write means (<c>need.Decay ?? Rate.Never</c>).</summary>
    public static Rate Never => new(0, 1);
}
