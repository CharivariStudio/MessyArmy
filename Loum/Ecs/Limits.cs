using Loum.Values;

namespace Loum.Ecs;

/// <summary>
/// A stat's base from the data (decisions 145 and 150): its limits and how fast it decays, before
/// any modifier. On the prefab, shared by its units; a word sets it with <c>WordBake.SetStat</c>,
/// which also gives the stat its columns. Only the stats system reads it.
/// </summary>
/// <param name="Min">The lowest value, within ±<see cref="Bound"/>.</param>
/// <param name="Max">The highest value, at least <paramref name="Min"/>, within ±<see cref="Bound"/>.</param>
/// <param name="Decay">
/// How fast the value goes down; <see cref="Rate.Never"/> for a stat that doesn't. Its amount within
/// ±<see cref="Bound"/>, its period at most that many ticks.
/// </param>
[SharedTrait]
public readonly record struct Limits(long Min, long Max, Rate Decay)
{
    /// <summary>
    /// The largest a stat's limits, decay amount and period may be (decision 151): 2^30 - 1, so in
    /// its 32-bit columns a value minus a tick's whole points minus one never leaves an int, nor a
    /// remainder plus its rate. <c>WordBake.SetStat</c> refuses more; a word's <c>Check</c> can report
    /// it at its line first.
    /// </summary>
    public const long Bound = (1L << 30) - 1;
}
