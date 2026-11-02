using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// Computes the marked units' stats (decisions 145 and 146): each stat's effective limits and rate
/// from its base (<see cref="Limits"/>, on the prefab), then clears the marks. Run by the sim after
/// the game's systems and before the decay (decision 149). Nothing to do on most ticks: it works
/// only when a spawn made units since its last pass. Modifiers join the base in n2b.
/// </summary>
internal sealed class StatsSystem : ISystem
{
    private readonly World _world;
    private readonly Query[] _stats; // one per stat key: a fixed target keeps the query cached, and its loop allocation-free
    private readonly Query _marks;

    // S1: state outside Flecs, on purpose for n2: it only says whether to look, every instance starting
    // marked anyway, and nothing is saved yet; n2b replaces it with the modifier service's count.
    private long _seen; // World.Spawned at the last pass

    public StatsSystem(World world, IReadOnlyList<Entity> keys)
    {
        _world = world;
        _stats = new Query[keys.Count];
        for (var k = 0; k < keys.Count; k++)
        {
            var stat = keys[k];
            _stats[k] = world
                .Query()
                .With<Limits>(stat, Access.Read) // 0: on the prefab
                .With<StatAcc>(stat, Access.ReadWrite) // 1
                .With<StatQ>(stat, Access.Write) // 2
                .With<StatR>(stat, Access.Write) // 3
                .With<StatEvery>(stat, Access.ReadWrite) // 4
                .With<StatMin>(stat, Access.Write) // 5
                .With<StatMax>(stat, Access.Write) // 6
                .With<StatValue>(stat, Access.ReadWrite) // 7: kept within the new limits
                .Optional<SimId>(Access.Read) // 8: every unit Loum spawns has one; any other still gets computed, as it decays
                .With<StatsDirty>(Access.Read) // 9
                .Build();
        }
        _marks = world.Query().With<StatsDirty>(Access.ReadWrite).Build();
    }

    public void Run(in Tick tick)
    {
        if (_world.Spawned == _seen)
            return; // nothing marked: most ticks
        _seen = _world.Spawned;

        foreach (var query in _stats)
            Recompute(query);
        foreach (var chunk in _marks)
            chunk.Field<StatsDirty>(0).Clear();
    }

    private static void Recompute(Query query)
    {
        foreach (var chunk in query)
        {
            ref readonly var limits = ref chunk.Shared<Limits>(0);
            var effective = Effective(limits.Decay);
            var acc = chunk.Ints<StatAcc>(1);
            var q = chunk.Ints<StatQ>(2);
            var r = chunk.Ints<StatR>(3);
            var every = chunk.Ints<StatEvery>(4);
            var min = chunk.Ints<StatMin>(5);
            var max = chunk.Ints<StatMax>(6);
            var value = chunk.Ints<StatValue>(7);
            var ids = chunk.Field<SimId>(8); // empty without one: phase 0
            var marks = chunk.Field<StatsDirty>(9);
            for (var i = 0; i < marks.Length; i++)
            {
                if (!marks[i].Value)
                    continue;
                // Every number fits an int: SetStat bounds the base by Limits.Bound (decision 151).
                acc[i] = (int)(
                    every[i] == 0
                        ? Phase(effective, ids.IsEmpty ? default : ids[i]) // the first time: where in the cycle this unit starts
                        : Rescaled(acc[i], every[i], effective.Every) // the rate changed: the same place in it
                );
                q[i] = (int)effective.Q;
                r[i] = (int)effective.R;
                every[i] = (int)effective.Every;
                min[i] = (int)limits.Min;
                max[i] = (int)limits.Max;
                value[i] = (int)Bounded.Changed(value[i], 0, limits.Min, limits.Max);
            }
        }
    }

    /// <summary>A rate per tick as whole points <c>Q</c> plus <c>R / Every</c>, <c>R</c> from 0 to <c>Every</c> excluded.</summary>
    internal readonly record struct EffectiveRate(long Q, long R, long Every);

    /// <summary>
    /// <paramref name="rate"/> split for the decay: reduced first, so <c>Every</c> is as small as
    /// it can be, then the quotient rounded down, so a negative rate (a stat that grows) works too.
    /// </summary>
    internal static EffectiveRate Effective(Rate rate)
    {
        var gcd = Gcd(Math.Abs(rate.Amount), rate.Every); // Every >= 1 (SetStat), so gcd >= 1
        var amount = rate.Amount / gcd;
        var every = rate.Every / gcd;
        var q = amount / every;
        var r = amount % every;
        if (r < 0)
        {
            q--;
            r += every;
        }
        return new EffectiveRate(q, r, every);
    }

    /// <summary>
    /// A unit's first remainder (decision 143's phase): units with the same rate lose their extra
    /// point on different ticks, by <see cref="SimId"/>, the same on every machine.
    /// </summary>
    internal static long Phase(EffectiveRate rate, SimId id) =>
        (long)((Int128)rate.R * (id.Value % rate.Every) % rate.Every);

    /// <summary>A remainder out of <paramref name="from"/> moved to the same fraction of <paramref name="to"/>.</summary>
    internal static long Rescaled(long acc, long from, long to) => from == to ? acc : (long)((Int128)acc * to / from);

    private static long Gcd(long a, long b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a;
    }
}
