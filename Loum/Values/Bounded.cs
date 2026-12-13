namespace Loum.Values;

/// <summary>
/// A stat with limits, as the game sees it (decisions 142 and 150): a need, health, morale. Read
/// from a query with a <c>Read&lt;Bounded&gt;("$need")</c> term, written with
/// <c>Write&lt;Bounded&gt;("$need")</c>, where the chunk gives a <c>BoundedSpan</c> whose
/// <c>Change</c> keeps the value within the unit's own effective limits.
/// Underneath, Loum stores a stat as columns of its own (decision 150); this is a copy of one
/// unit's, read only.
/// </summary>
/// <param name="Value">
/// The value as read (decision 152): the stored one with the unit's value modifiers, from
/// <paramref name="Min"/> to <paramref name="Max"/>; what gauges, the UI and averages read.
/// </param>
/// <param name="Min">The unit's effective lowest value: the data's, modifiers applied.</param>
/// <param name="Max">The unit's effective highest value.</param>
/// <param name="Base">The stored value, before the value modifiers: what the decay and changes move.</param>
public readonly record struct Bounded(int Value, int Min, int Max, int Base)
{
    /// <summary>
    /// What a stat's value is held in: hundredths, its two decimals (the data's conventions), so <c>rate: 20</c> is 2000.
    /// </summary>
    public const int Scale = 100;

    /// <summary>
    /// The value as read (decision 152): <c>(base + flat) × (100 + percent) / 100</c>, the percent
    /// never below -100 and the division toward zero (the data's conventions), kept within the limits.
    /// </summary>
    internal static int Read(int value, int flat, int percent, int min, int max)
    {
        var read = (long)value + flat;
        if (percent != 0) // most units: no percent, and no division per read
            read = read * (100 + Math.Max(-100, percent)) / 100;
        return (int)Math.Max(min, Math.Min(max, read));
    }

    /// <summary>
    /// <paramref name="value"/> plus <paramref name="delta"/>, kept from <paramref name="min"/> to
    /// <paramref name="max"/>: saturating, so no delta wraps around; never throws, even if the
    /// limits cross (then <paramref name="min"/> wins, as in the decay).
    /// </summary>
    internal static long Changed(long value, long delta, long min, long max)
    {
        var sum = value + delta;
        if (((value ^ sum) & (delta ^ sum)) < 0) // the sum overflowed: it has the sign neither had
            sum = delta < 0 ? long.MinValue : long.MaxValue;
        return Math.Max(min, Math.Min(max, sum));
    }
}
