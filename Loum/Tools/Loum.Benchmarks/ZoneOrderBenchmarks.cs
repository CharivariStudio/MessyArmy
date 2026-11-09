using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>How a sim's rows sit against <see cref="SimId"/> order (decision 402).</summary>
internal enum ZoneOrderRows
{
    /// <summary>In order over the whole pass: its events cost one scan.</summary>
    InOrder,

    /// <summary>As spawned or loaded: each table in order, one unit type's ids all after the other's, the pass visiting that one first.</summary>
    Types,

    /// <summary>1 % of the units deleted, what play does: a few rows out of place, the rest in order.</summary>
    Holes,

    /// <summary>Every row's id drawn at random: no play gets here, what a sort does at its worst.</summary>
    Shuffled,
}

/// <summary>What answers the units' zone changes (decision 405).</summary>
internal enum ZoneOrderReaction
{
    /// <summary>Nothing: no hook and no reader, so nothing sorts.</summary>
    None,

    /// <summary>A hook on the unit itself, for every change: nothing sorts.</summary>
    Self,

    /// <summary>A hook aiming at the faction's own stat, for every change: the effects pass sorts what it keeps.</summary>
    Shared,

    /// <summary>A game's system reading every change: its first read of a tick sorts the stream.</summary>
    Reader,
}

/// <summary>
/// What events by <see cref="SimId"/> cost (decisions 402 and 405), for each thing that can answer them:
/// whole ticks on which a share of the units change zone, one run in its process, <c>zone-order 1000000 1
/// Holes 1 Self</c>, under <c>systemd-run --user --scope -q -p MemoryMax=...</c>. A row's value is moved
/// across the gauge's bound between ticks, outside the time taken, so the same rows change zone on every
/// tick. The bytes it reports are the whole process's: a worker's or the runtime's count too.
/// </summary>
internal static class ZoneOrderCost
{
    private const int WarmUp = 10; // grows the events and the workers' buffers once
    private const int Ticks = 101;

    private sealed class Drain(SystemSetup setup) : ISystem
    {
        private readonly EventReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public void Run(in Tick tick) => _changes.Read();
    }

    // Every change answered on the unit types themselves, so a change of any unit is one firing.
    private static string WithHooks(string data, string effect)
    {
        var hooks = $"on_enter_low: [ {effect} ], on_enter_high: [ {effect} ]";
        var edited = data.Replace("e, f, g, h ] }", $"e, f, g, h ], {hooks} }}", StringComparison.Ordinal);
        if (edited == data)
            throw new InvalidOperationException("The benchmark's data has no units to hook.");
        return edited;
    }

    private static string WithFactionStat(string data)
    {
        const string Morale = "morale: { stats: { value: { start: 0, max: 100000 } } }";
        return Edited(
            Edited(
                data,
                "goblin: { is: brute, traits: {} }, orc: { is: brute, traits: {} }",
                "goblin: { is: brute, traits: {}, shared: { include: [ morale ] } }, orc: { is: brute, traits: {}, shared: { include: [ morale ] } }"
            ),
            "    a: { stats:",
            $"    {Morale}\n    a: {{ stats:"
        );
    }

    // `data` with `old` replaced, refused when it isn't there.
    private static string Edited(string data, string old, string replacement)
    {
        var edited = data.Replace(old, replacement, StringComparison.Ordinal);
        return edited == data
            ? throw new InvalidOperationException($"The benchmark's data has no `{old}` to edit.")
            : edited;
    }

    /// <summary>Builds the sim, ticks it <see cref="Ticks"/> times past its warm-up, and writes the ticks' times and what they allocated.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="percent"/> doesn't divide 100, so no step over the rows gives that share.</exception>
    public static int Run(
        int count,
        int percent,
        ZoneOrderRows rows,
        int threads,
        ZoneOrderReaction reaction,
        TextWriter output
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(percent, 1);
        if (100 % percent != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(percent),
                percent,
                "Give a share that divides 100: 1, 2, 5, 10..."
            );
        }
        Func<string, string>? edit = reaction switch
        {
            ZoneOrderReaction.Self => static data => WithHooks(data, "add: { stat: b.value, amount: 1 }"),
            ZoneOrderReaction.Shared => static data =>
                WithHooks(WithFactionStat(data), "add: { stat: morale.value, amount: 1, scope: faction }"),
            _ => null,
        };
        using var sim = SaveWorld.New(
            count,
            rows == ZoneOrderRows.Holes,
            threads,
            edit,
            reaction == ZoneOrderReaction.Reader ? static s => s.Add(setup => new Drain(setup)) : null
        );
        if (rows == ZoneOrderRows.InOrder)
            LayInOrder(sim);
        if (rows == ZoneOrderRows.Shuffled)
            Shuffle(sim, count);
        using var values = sim.World.Query().With<StatValue>(sim.Content.GaugeInfos[0].Stat, Access.ReadWrite).Build();
        var times = new double[Ticks];
        long allocated = 0;
        long scans = 0,
            sorts = 0;
        for (var tick = -WarmUp; tick < Ticks; tick++)
        {
            Move(values, 100 / percent);
            if (tick == 0)
                (scans, sorts) = (sim.EventSorts.Scans, sim.EventSorts.Sorts);
            var before = GC.GetTotalAllocatedBytes(precise: true); // imprecise, it misses a small allocation
            var start = Stopwatch.GetTimestamp();
            sim.Step();
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (tick < 0)
                continue;
            allocated += GC.GetTotalAllocatedBytes(precise: true) - before;
            times[tick] = elapsed.TotalMilliseconds;
        }
        Array.Sort(times);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{count} units, {percent} %, {rows}, {threads} thread(s), {reaction}: tick median {times[Ticks / 2]:F2} ms, p10 {times[Ticks / 10]:F2}, p90 {times[Ticks * 9 / 10]:F2}; {allocated} bytes allocated; {sim.EventSorts.Scans - scans} scans, {sim.EventSorts.Sorts - sorts} sorts"
            )
        );
        return 0;
    }

    // SaveWorld's gauge splits at 50 with a margin of 2: far past it on the other side, each chosen
    // row changes zone on the next tick, the same rows every time.
    private static void Move(Query values, int step)
    {
        foreach (var chunk in values)
        {
            var column = chunk.Ints<StatValue>(0);
            for (var row = 0; row < column.Length; row += step)
                column[row] = column[row] >= 5_000 ? 1_000 : 9_000;
        }
    }

    // The ids laid over the rows in the order the gauge's pass visits them, its grouping's.
    private static void LayInOrder(Sim sim)
    {
        using var query = sim
            .World.Query()
            .With<SimId>(Access.ReadWrite)
            .With<StatValue>(sim.Content.GaugeInfos[0].Stat, Access.Read)
            .GroupBy(sim.Content.Companions.Type)
            .Build();
        var ids = new List<SimId>();
        foreach (var chunk in query)
        {
            foreach (var id in chunk.Field<SimId>(0))
                ids.Add(id);
        }
        ids.Sort();
        var next = 0;
        foreach (var chunk in query)
        {
            foreach (ref var id in chunk.Field<SimId>(0))
                id = ids[next++];
        }
    }

    // The ids laid over the rows in an order drawn from a seed, so each run sees the same one.
    private static void Shuffle(Sim sim, int count)
    {
        using var query = sim.World.Query().With<SimId>(Access.ReadWrite).Build();
        var ids = new List<SimId>(count);
        foreach (var chunk in query)
        {
            foreach (var id in chunk.Field<SimId>(0))
                ids.Add(id);
        }
        new Random(1).Shuffle(CollectionsMarshal.AsSpan(ids));
        var next = 0;
        foreach (var chunk in query)
        {
            foreach (ref var id in chunk.Field<SimId>(0))
                id = ids[next++];
        }
    }
}
