namespace Loum.Values;

/// <summary>
/// A stat with limits, as the game sees it (decisions 142 and 150): a need, health, morale. Read
/// from a query with a <c>Read&lt;Bounded&gt;("$need")</c> term, written with
/// <c>Write&lt;Bounded&gt;("$need")</c>, where the chunk gives a <c>BoundedSpan</c> whose
/// <c>Change</c> keeps the value within the unit's own effective limits.
/// Underneath, Loum stores a stat as columns of its own (decision 150); this is a copy of one
/// unit's, read only.
/// </summary>
/// <param name="Value">The value, from <paramref name="Min"/> to <paramref name="Max"/>.</param>
/// <param name="Min">The unit's effective lowest value: the data's, modifiers applied.</param>
/// <param name="Max">The unit's effective highest value.</param>
public readonly record struct Bounded(int Value, int Min, int Max)
{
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
