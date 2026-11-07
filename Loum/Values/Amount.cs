namespace Loum.Values;

/// <summary>
/// How much an effect changes, in sim units: a number (<see cref="Min"/> and <see cref="Max"/> the
/// same, <c>amount: 10</c>) or a range drawn each time it applies, both ends included
/// (<c>amount: { min: 3, max: 6 }</c>, decision 340). Read from the data, never changed.
/// </summary>
/// <param name="Min">The least it can be.</param>
/// <param name="Max">The most it can be, at least <paramref name="Min"/>.</param>
public readonly record struct Amount(long Min, long Max)
{
    /// <summary>A number, always the same.</summary>
    public static Amount Of(long value) => new(value, value);

    /// <summary>True when it's drawn each time: a range, not a number.</summary>
    public bool Ranged => Min != Max;
}
