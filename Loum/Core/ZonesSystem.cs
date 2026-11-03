using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// Every unit's zone in every gauge (decisions 159, 161 and 174): after the decay, one pass per
/// gauge moves a unit up while its stat reaches the next zone's bound and down while it's below
/// its zone's bound minus the margin, so a value at a bound doesn't flicker; a unit with no zone
/// yet enters the one its value is in. Each change is a <see cref="ZoneChanged"/> event (decision
/// 162). A placing instance, run before the decay (decision 164), only places new units, on the
/// ticks something spawned, so a unit's first zone comes from its starting value. A unit that
/// changes zone is marked for the grants service and the stats system, and counted (decision 181).
/// </summary>
internal sealed class ZonesSystem : ISystem
{
    private readonly World _world;
    private readonly (SimContent.GaugeInfo Info, Query? Query)[] _gauges; // one query each: fixed targets keep it cached
    private readonly Events<ZoneChanged> _changes;
    private readonly StatMarks _marks;
    private readonly bool _placing;

    // S1: outside Flecs on purpose: it only says whether to look. Placed units are skipped, so losing
    // it (a load) costs one redundant pass, never a missed or repeated event.
    private long _seen; // World.Spawned at the last placing pass

    public ZonesSystem(
        World world,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        Events<ZoneChanged> changes,
        StatMarks marks,
        bool placing = false
    )
    {
        _world = world;
        _marks = marks;
        _placing = placing;
        _gauges = new (SimContent.GaugeInfo, Query?)[gauges.Count];
        for (var i = 0; i < gauges.Count; i++)
        {
            var stat = gauges[i].Stat;
            _gauges[i] = (
                gauges[i],
                stat.IsNone // a stat of a word not implemented yet: no unit has it (decision 169)
                    ? null
                    : world
                        .Query()
                        .With<StatValue>(stat, Access.Read) // 0
                        .With<GaugeZone>(gauges[i].Gauge, Access.ReadWrite) // 1
                        .Optional<SimId>(Access.Read) // 2: every unit Loum spawns has one
                        .With<StatMin>(stat, Access.Read) // 3
                        .With<StatMax>(stat, Access.Read) // 4
                        .With<StatFlat>(stat, Access.Read) // 5
                        .With<StatPercent>(stat, Access.Read) // 6
                        .With<StatsDirty>(Access.ReadWrite) // 7: on every unit with a stat (StatColumns.Set)
                        .Build()
            );
        }
        _changes = changes;
    }

    public void Run(in Tick tick)
    {
        if (_placing)
        {
            if (_world.Spawned == _seen)
                return; // nothing new to place: most ticks
            _seen = _world.Spawned;
        }

        for (var gauge = 0; gauge < _gauges.Length; gauge++)
        {
            var (info, query) = _gauges[gauge];
            if (query is null)
                continue;
            foreach (var chunk in query)
            {
                var values = chunk.Ints<StatValue>(0);
                var zones = chunk.Field<GaugeZone>(1);
                var ids = chunk.Field<SimId>(2); // empty without one
                var min = chunk.Ints<StatMin>(3);
                var max = chunk.Ints<StatMax>(4);
                var flat = chunk.Ints<StatFlat>(5);
                var percent = chunk.Ints<StatPercent>(6);
                var marks = chunk.Field<StatsDirty>(7);
                var changed = 0; // counted here, added once a chunk: the loop writes nothing outside its spans
                // Most chunks have no value modifier: one SIMD scan each, then the stored values as they are
                // (already within their limits), with no read per unit (decision 152's cost, paid only when used).
                var plain = flat.IndexOfAnyExcept(0) < 0 && percent.IndexOfAnyExcept(0) < 0;
                for (var i = 0; i < zones.Length; i++)
                {
                    var from = zones[i].Index;
                    if (_placing && from >= 0)
                        continue; // placed already: the pass after the decay moves it
                    // The value as read, its modifiers applied (decision 152): what a gauge splits.
                    var value = plain ? values[i] : Bounded.Read(values[i], flat[i], percent[i], min[i], max[i]);
                    var to = Zone(info.Bounds, info.Margin, from, value);
                    if (to == from)
                        continue;
                    zones[i] = new GaugeZone(to);
                    marks[i].Value = true; // its grants change (decision 181)
                    changed++;
                    _changes.Publish(
                        new ZoneChanged(chunk.Entities[i], ids.IsEmpty ? default : ids[i], gauge, from, to)
                    );
                }
                _marks.Count += changed;
            }
        }
    }

    /// <summary>
    /// The zone a value is in, from <paramref name="from"/>: up while it reaches the next bound,
    /// down while it's below the current bound minus <paramref name="margin"/>; from none (-1), the
    /// zone it's in, with no margin.
    /// </summary>
    internal static int Zone(int[] bounds, int margin, int from, int value)
    {
        if (from < 0)
        {
            var zone = 0;
            while (zone + 1 < bounds.Length && value >= bounds[zone + 1])
                zone++;
            return zone;
        }

        var to = from;
        while (to + 1 < bounds.Length && value >= bounds[to + 1])
            to++;
        while (to > 0 && value < bounds[to] - margin)
            to--;
        return to;
    }
}
