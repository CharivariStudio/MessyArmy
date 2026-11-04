using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// The threshold pass (decision 198): every unit's zone in every gauge (decisions 159, 161 and
/// 174), a gauge being its ordered thresholds, each on at its bound and off below it minus the
/// margin, kept as one zone index. After the decay, one pass per gauge moves a unit up while its
/// stat reaches the next zone's bound and down while it's below its zone's bound minus the
/// margin, so a value at a bound doesn't flicker; a unit with no zone yet enters the one its
/// value is in. The only per-tick check of the <c>while</c>s: the zone a unit is in says which of
/// its gauge's <c>while</c>s holds. Each change is a <see cref="ZoneChanged"/> event (decision
/// 162). A placing instance, run before the decay (decision 164), only places new units, on the
/// ticks something spawned, so a unit's first zone comes from its starting value. A unit that
/// changes zone is marked for the while service and the stats system, and counted (decision 181);
/// its old zone's trait bit cleared and its new one's set (decision 209), what the <c>while</c>
/// service compares (decision 216).
/// Split over the workers one gauge at a time (decision 186): a unit's one mark is written by one
/// worker, and the events merged after each gauge come out in the sequential order.
/// </summary>
internal sealed class ThresholdsSystem : ISystem, IPartJob
{
    private readonly World _world;
    private readonly (SimContent.GaugeInfo Info, Query? Query)[] _gauges; // one query each: fixed targets keep it cached
    private readonly Events<ZoneChanged> _changes;
    private readonly StatMarks _marks;
    private readonly bool _placing;
    private readonly Workers _workers;
    private readonly TraitBits? _bits; // null in a bare world: no trait bits to keep
    private readonly ChunkSet _set = new();

    // S1: scratch, no sim state: each worker's count of changes in the gauge running, added to the
    // marks' count after its barrier and zeroed.
    private readonly long[] _changed;

    // S1: outside Flecs on purpose: it only says whether to look. Placed units are skipped, so losing
    // it (a load) costs one redundant pass, never a missed or repeated event.
    private long _seen; // World.Spawned at the last placing pass

    public ThresholdsSystem(
        World world,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        Events<ZoneChanged> changes,
        StatMarks marks,
        Workers workers,
        TraitBits? bits = null,
        bool placing = false
    )
    {
        _world = world;
        _bits = bits;
        _marks = marks;
        _placing = placing;
        _workers = workers;
        if (changes.Workers < workers.Count)
        {
            throw new ArgumentException(
                $"The events take {changes.Workers} worker(s), the pool has {workers.Count}: make the events with the pool's Count.",
                nameof(changes)
            );
        }
        _changed = new long[workers.Count];
        _gauges = new (SimContent.GaugeInfo, Query?)[gauges.Count];
        for (var i = 0; i < gauges.Count; i++)
            _gauges[i] = (gauges[i], Gauge(world, gauges[i], bits));
        _changes = changes;
    }

    // A gauge's query; none for a stat of a word not implemented yet: no unit has it (decision 169).
    private static Query? Gauge(World world, SimContent.GaugeInfo gauge, TraitBits? bits)
    {
        var stat = gauge.Stat;
        if (stat.IsNone)
            return null;
        var builder = world
            .Query()
            .With<StatValue>(stat, Access.Read) // 0
            .With<GaugeZone>(gauge.Gauge, Access.ReadWrite) // 1
            .Optional<SimId>(Access.Read) // 2: every unit Loum spawns has one
            .With<StatMin>(stat, Access.Read) // 3
            .With<StatMax>(stat, Access.Read) // 4
            .With<StatFlat>(stat, Access.Read) // 5
            .With<StatPercent>(stat, Access.Read) // 6
            .With<StatsDirty>(Access.ReadWrite); // 7: on every unit with a stat (StatColumns.Set)
        if (bits is not null)
            builder.Optional(bits.Own, Access.ReadWrite); // 8: on every unit of the data
        return builder.Build();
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
            var query = _gauges[gauge].Query;
            if (query is null)
                continue;
            _workers.Run(query, gauge, _set, this);
            _changes.Merge(); // the other workers' changes after the sim thread's: rows in order
            foreach (ref var changed in _changed.AsSpan())
            {
                _marks.Count += changed;
                changed = 0;
            }
        }
    }

    void IPartJob.Run(Query.Chunk part, int tag, int worker)
    {
        var info = _gauges[tag].Info;
        var flat = part.Ints<StatFlat>(5);
        var percent = part.Ints<StatPercent>(6);
        _changed[worker] += Move(
            new Rows(
                part.Ints<StatValue>(0),
                part.Field<GaugeZone>(1),
                part.Ints<StatMin>(3),
                part.Ints<StatMax>(4),
                flat,
                percent,
                part.Field<StatsDirty>(7)
            ),
            info.Bounds,
            info.Margin,
            _placing,
            // Most parts have no value modifier: one SIMD scan each, then the stored values as they are
            // (already within their limits), with no read per unit (decision 152's cost, paid only when used).
            plain: flat.IndexOfAnyExcept(0) < 0 && percent.IndexOfAnyExcept(0) < 0,
            new Publisher(
                _changes,
                part.Entities,
                part.Field<SimId>(2),
                tag,
                worker,
                _bits is not null && part.IsSet(8) ? part.Words(8, _bits.Own) : default,
                _bits?.Own.Words ?? 0,
                info.ZoneTraits
            )
        );
    }

    // A part's columns, as Move reads and writes them.
    private readonly ref struct Rows(
        ReadOnlySpan<int> values,
        Span<GaugeZone> zones,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        ReadOnlySpan<int> flat,
        ReadOnlySpan<int> percent,
        Span<StatsDirty> marks
    )
    {
        public readonly ReadOnlySpan<int> Values = values;
        public readonly Span<GaugeZone> Zones = zones;
        public readonly ReadOnlySpan<int> Min = min;
        public readonly ReadOnlySpan<int> Max = max;
        public readonly ReadOnlySpan<int> Flat = flat;
        public readonly ReadOnlySpan<int> Percent = percent;
        public readonly Span<StatsDirty> Marks = marks;
    }

    // What a change publishes and flips: read only when a unit changes zone, so the loop holds none
    // of it in registers.
    private readonly ref struct Publisher(
        Events<ZoneChanged> changes,
        ReadOnlySpan<Entity> entities,
        ReadOnlySpan<SimId> ids,
        int gauge,
        int worker,
        Span<ulong> traits,
        int words,
        int[] zoneTraits
    )
    {
        private readonly Events<ZoneChanged> _changes = changes;
        private readonly ReadOnlySpan<Entity> _entities = entities;
        private readonly ReadOnlySpan<SimId> _ids = ids; // empty without one
        private readonly int _gauge = gauge;
        private readonly int _worker = worker;
        private readonly Span<ulong> _traits = traits; // each row's trait bits; empty without them
        private readonly int _words = words;
        private readonly int[] _zoneTraits = zoneTraits; // empty in a bare world

        public void Publish(int row, int from, int to)
        {
            if (!_traits.IsEmpty && _zoneTraits.Length > 0)
            {
                var bits = _traits.Slice(row * _words, _words);
                if (from >= 0)
                    TraitBits.Clear(bits, _zoneTraits[from]);
                TraitBits.Set(bits, _zoneTraits[to]);
            }
            _changes.Publish(
                _worker,
                new ZoneChanged(_entities[row], _ids.IsEmpty ? default : _ids[row], _gauge, from, to)
            );
        }
    }

    // Moves each row's zone, marks and publishes each change; returns how many changed. Its own
    // method, like the decay's: the loop gets the JIT's registers and inlining to itself.
    private static int Move(
        scoped Rows rows,
        int[] bounds,
        int margin,
        bool placing,
        bool plain,
        scoped Publisher publisher
    )
    {
        var changed = 0; // counted here, added once a part: the loop writes nothing outside its spans
        var zones = rows.Zones;
        for (var i = 0; i < zones.Length; i++)
        {
            var from = zones[i].Index;
            if (placing && from >= 0)
                continue; // placed already: the pass after the decay moves it
            // The value as read, its modifiers applied (decision 152): what a gauge splits.
            var value = plain
                ? rows.Values[i]
                : Bounded.Read(rows.Values[i], rows.Flat[i], rows.Percent[i], rows.Min[i], rows.Max[i]);
            var to = Zone(bounds, margin, from, value);
            if (to == from)
                continue;
            zones[i] = new GaugeZone(to);
            rows.Marks[i].Value = true; // its grants change (decision 181)
            changed++;
            publisher.Publish(i, from, to);
        }

        return changed;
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
