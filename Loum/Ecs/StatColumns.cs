using Loum.Values;

namespace Loum.Ecs;

// A stat's columns (decision 150): one pair per field, so the decay reads each as a span of ints (decision 151)
// and runs several units per SIMD instruction with no shuffle. Loum's own: the game sees a stat as one Bounded
// term (Loum.Generators), the bake writes them all (WordBake.SetStat), the stats system writes a unit's
// effective ones and the type-stats pass a companion's, and those two, the decay and a linked stat's start
// the accumulator (the phase, then the running remainder). Each is exactly one int, which Query.Chunk.Ints
// relies on (and a test checks). Decision 382: the value, the remainder and its period are saved; every
// other is [Derived], a load computing it.

/// <summary>A stat's columns: each is one <see cref="int"/>, read as a span of them.</summary>
internal interface IStatColumn;

/// <summary>Gives a prefab a stat's columns: what <c>WordBake.SetStat</c> writes, checked there.</summary>
internal static class StatColumns
{
    /// <summary>
    /// The pair with <paramref name="key"/>: the base, the value started within its limits, the
    /// effective columns zero until the stats system's first pass (<see cref="StatEvery"/> 0 is
    /// "not computed yet"), no own modifiers, and the prefab marked, so every instance starts marked.
    /// </summary>
    public static void Set(World world, Entity prefab, Entity key, long start, in Limits limits)
    {
        Check(limits);
        world.Set(prefab, key, limits);
        world.Set(prefab, key, new StatValue { Value = (int)Bounded.Changed(start, 0, limits.Min, limits.Max) });
        world.Set(prefab, key, new StatAcc());
        world.Set(prefab, key, new StatQ());
        world.Set(prefab, key, new StatR());
        world.Set(prefab, key, new StatEvery());
        world.Set(prefab, key, new StatMin { Value = (int)limits.Min });
        world.Set(prefab, key, new StatMax { Value = (int)limits.Max });
        world.Set(prefab, key, new StatFlat());
        world.Set(prefab, key, new StatPercent());
        world.Set(prefab, key, new OwnMods());
        world.Set(prefab, new StatsDirty { Value = true });
    }

    /// <summary>
    /// A type's own stat (decision 334) on its companion: the columns a unit's has, the value
    /// started within <paramref name="limits"/>, without the base, a prefab's shared component:
    /// the type-stats pass keeps it.
    /// </summary>
    public static void SetOwn(World world, Entity companion, Entity key, long start, in Limits limits)
    {
        Check(limits);
        world.Set(companion, key, new StatValue { Value = (int)Bounded.Changed(start, 0, limits.Min, limits.Max) });
        world.Set(companion, key, new StatAcc());
        world.Set(companion, key, new StatQ());
        world.Set(companion, key, new StatR());
        world.Set(companion, key, new StatEvery());
        world.Set(companion, key, new StatMin { Value = (int)limits.Min });
        world.Set(companion, key, new StatMax { Value = (int)limits.Max });
        world.Set(companion, key, new StatFlat());
        world.Set(companion, key, new StatPercent());
    }

    /// <summary>Refuses limits that cross, a decay under one tick, or numbers past <see cref="Limits.Bound"/>.</summary>
    /// <exception cref="InvalidOperationException">One of those.</exception>
    public static void Check(in Limits limits)
    {
        if (limits.Min > limits.Max)
            throw new InvalidOperationException($"A stat's limits cross: Min {limits.Min} is above Max {limits.Max}.");
        if (limits.Decay.Every < 1)
        {
            throw new InvalidOperationException(
                $"A stat's decay has a period of {limits.Decay.Every} ticks: at least 1."
            );
        }

        if (
            limits.Min is > Limits.Bound or < -Limits.Bound
            || limits.Max is > Limits.Bound or < -Limits.Bound
            || limits.Decay.Amount is > Limits.Bound or < -Limits.Bound
            || limits.Decay.Every > Limits.Bound
        )
        {
            throw new InvalidOperationException(
                $"A stat's limits, decay amount and period stay within ±{Limits.Bound} (decision 151): Min {limits.Min}, Max {limits.Max}, decay {limits.Decay.Amount} every {limits.Decay.Every} ticks."
            );
        }
    }
}

/// <summary>The value, always within <see cref="StatMin"/> and <see cref="StatMax"/>.</summary>
[State]
internal struct StatValue : IStatColumn
{
    public int Value;
}

/// <summary>The decay's running remainder, from 0 to <see cref="StatEvery"/> (decision 145); its first value is the phase.</summary>
[State]
internal struct StatAcc : IStatColumn
{
    public int Value;
}

/// <summary>The effective decay's whole points per tick: the rate's quotient, rounded down.</summary>
[Derived]
internal struct StatQ : IStatColumn
{
    public int Value;
}

/// <summary>The effective decay's remainder, from 0 to <see cref="StatEvery"/> excluded.</summary>
[Derived]
internal struct StatR : IStatColumn
{
    public int Value;
}

/// <summary>
/// The effective decay's period in ticks; 0 until the stats system first computes the unit. The
/// stats system computes it, but it's saved (decision 382): a remainder means nothing without the
/// period it counts in, 0 says a remainder is still to take its phase, and on a companion it says
/// whether a stat gained in play has started (<c>TypeStats</c>).
/// </summary>
[State]
internal struct StatEvery : IStatColumn
{
    public int Value;
}

/// <summary>The effective lowest value.</summary>
[Derived]
internal struct StatMin : IStatColumn
{
    public int Value;
}

/// <summary>The effective highest value.</summary>
[Derived]
internal struct StatMax : IStatColumn
{
    public int Value;
}

/// <summary>The unit's value modifiers' flats, summed (decision 152): added to the stored value as read.</summary>
[Derived]
internal struct StatFlat : IStatColumn
{
    public int Value;
}

/// <summary>The unit's value modifiers' percents, summed: the value as read is that much more, or less.</summary>
[Derived]
internal struct StatPercent : IStatColumn
{
    public int Value;
}

/// <summary>
/// A unit's own modifiers on the stat, summed per part (decision 172): what the traits it holds in
/// play give, its stacks counted, and what its <c>while</c>s' grant blocks write (decisions 175, 219
/// and 351), written by the while service, added by the stats system to its chain's.
/// Zeros on every unit with the stat; 32 bytes, not one int, so not an <see cref="IStatColumn"/>.
/// </summary>
[Derived]
internal struct OwnMods
{
    public int ValueFlat;
    public int ValuePercent;
    public int DecayFlat;
    public int DecayPercent;
    public int MinFlat;
    public int MinPercent;
    public int MaxFlat;
    public int MaxPercent;
}
