using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// The threshold pass (decision 198): every unit's zone in every gauge (decisions 159, 161 and
/// 174), a gauge being its ordered thresholds, each on at its bound and off below it minus the
/// margin, kept as one zone index. After the decay, one pass per gauge moves a unit up while its
/// stat reaches the next zone's bound and down while it's below its zone's bound minus the
/// margin, so a value at a bound doesn't flicker; a unit with no zone yet enters the one its
/// value is in. The zone a unit is in says which of its gauge's <c>while</c>s holds. Each change
/// is a <see cref="ZoneChanged"/> event (decision 162). Then each stat's thresholds (decision 217),
/// one pass a stat for all of them: a threshold's hidden trait's bit turns on at its bound and off
/// past it by the margin, the bit being its margin's memory, with no event. These are the only
/// per-tick checks of the <c>while</c>s. A placing instance, run before the decay (decision 164),
/// only places new units, on the ticks something spawned, so a unit's first zone and thresholds
/// come from its starting value. A unit that changes zone or flips a threshold is marked for the
/// while service and the stats system, and counted (decision 181); its trait bits changed
/// (decision 209) are what the <c>while</c> service compares (decision 216). Split over the
/// workers one gauge, then one stat, at a time (decision 186): a unit's bits and mark are written
/// by one worker a pass, and the events merged after each gauge come out in the sequential order.
/// The pass after the decay also takes each watched template's average (decisions 197 and 239):
/// each worker sums the values as read of the units it moves into its own slots, by the averages
/// their prefab feeds; after the gauge's barrier the sim's thread adds them, and moves each
/// template's zone on its companion as a unit's, with the gauge's margin, to none when it has no
/// unit, each change an <see cref="AverageZoneChanged"/> event after the units'.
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
    private readonly (Query Query, Threshold[] Thresholds)[] _stats; // one per stat with thresholds (decision 217)
    private readonly ChunkSet _set = new();
    private readonly SimContent.AverageInfo[] _averages; // decision 197: empty in the placing pass and a bare world
    private readonly IReadOnlyDictionary<(Entity Prefab, int Gauge), int[]> _feeds; // looked up only (D2)
    private readonly Events<AverageZoneChanged>? _averageChanges;
    private readonly WordsComponent? _live; // the companions' trait bits, with averages

    // S1: scratch, no sim state: each worker's sum and count per average, (sum, count) pairs,
    // added after each gauge's barrier and zeroed; and a companion's bits read and written back.
    private readonly long[][] _sums;
    private readonly ulong[] _liveWords;

    // A threshold as the pass checks it: its hidden trait's word and mask in a row of bits, which
    // side, the value it turns on at (its bound) and the one it stays on past (the bound and margin).
    private readonly record struct Threshold(int Word, ulong Mask, bool AtLeast, int Enter, int Stay)
    {
        public static Threshold Of(SimContent.ThresholdInfo info) =>
            new(
                info.Bit >> 6,
                1UL << (info.Bit & 63),
                info.AtLeast,
                info.Bound,
                info.AtLeast ? info.Bound - info.Margin : info.Bound + info.Margin
            );
    }

    // S1: each worker's values as read, reused by every part; no sim state.
    private readonly int[][] _reads;

    // S1: scratch, no sim state: each worker's count of units changed in the gauge or stat running,
    // added to the marks' count after its barrier and zeroed.
    private readonly long[] _changed;

    // S1: outside Flecs on purpose: it only says whether to look. Placed units are skipped (a zone
    // already set, a unit already evaluated by the while service), so losing it (a load) costs one
    // redundant pass, never a missed or repeated event, nor a threshold checked twice in a tick.
    private long _seen; // World.Spawned at the last placing pass

    public ThresholdsSystem(
        World world,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        Events<ZoneChanged> changes,
        StatMarks marks,
        Workers workers,
        TraitBits? bits = null,
        bool placing = false,
        IReadOnlyList<SimContent.ThresholdInfo>? thresholds = null,
        IReadOnlyList<SimContent.AverageInfo>? averages = null,
        IReadOnlyDictionary<(Entity Prefab, int Gauge), int[]>? feeds = null,
        WordsComponent? live = null,
        Events<AverageZoneChanged>? averageChanges = null
    )
    {
        _world = world;
        _bits = bits;
        _averages = averages is null ? [] : [.. averages];
        _feeds = feeds ?? new Dictionary<(Entity, int), int[]>();
        if (
            _averages.Length > 0
            && (bits is null || placing || feeds is null || live is null || averageChanges is null)
        )
        {
            throw new ArgumentException(
                "Averages are taken after the decay, by their prefabs' feeds, into the companions' trait bits, each change an event: give the bits, the feeds, the companions' bits and the events, not to the placing pass.",
                nameof(averages)
            );
        }
        _averageChanges = averageChanges;
        _live = live;
        _liveWords = _live is { } words ? new ulong[words.Words] : [];
        _sums = new long[workers.Count][];
        for (var w = 0; w < _sums.Length; w++)
            _sums[w] = new long[_averages.Length * 2];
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
        _reads = new int[workers.Count][];
        _reads.AsSpan().Fill([]);
        _gauges = new (SimContent.GaugeInfo, Query?)[gauges.Count];
        for (var i = 0; i < gauges.Count; i++)
            _gauges[i] = (gauges[i], Gauge(world, gauges[i], bits, _averages.Length > 0));
        _changes = changes;
        // Each stat's thresholds together, stats in the order first met: one pass a stat (decision 217).
        if (bits is null && thresholds is { Count: > 0 })
        {
            throw new ArgumentException(
                "Thresholds are hidden trait bits: give the trait bits too.",
                nameof(thresholds)
            );
        }
        var stats = new List<(Entity Stat, List<Threshold> Thresholds)>();
        foreach (var info in thresholds ?? [])
        {
            var at = stats.FindIndex(s => s.Stat == info.Stat);
            if (at < 0)
            {
                stats.Add((info.Stat, []));
                at = stats.Count - 1;
            }
            stats[at].Thresholds.Add(Threshold.Of(info));
        }
        _stats = new (Query, Threshold[])[stats.Count];
        for (var s = 0; s < stats.Count; s++)
        {
            var stat = stats[s].Stat;
            _stats[s] = (
                world
                    .Query()
                    .With<StatValue>(stat, Access.Read) // 0
                    .With(bits!.Own, Access.ReadWrite) // 1: !: thresholds come with bits
                    .With<StatMin>(stat, Access.Read) // 2
                    .With<StatMax>(stat, Access.Read) // 3
                    .With<StatFlat>(stat, Access.Read) // 4
                    .With<StatPercent>(stat, Access.Read) // 5
                    .With<StatsDirty>(Access.ReadWrite) // 6
                    .With(bits.Seen, Access.Read) // 7: its evaluated bit says whether it was placed
                    .Build(),
                [.. stats[s].Thresholds]
            );
        }
    }

    // A gauge's query; none for a stat of a word not implemented yet: no unit has it (decision 169).
    private static Query? Gauge(World world, SimContent.GaugeInfo gauge, TraitBits? bits, bool averages)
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
        if (averages)
            builder.Optional<OwnPrefab>(Access.Read); // 9: shared, which averages a chunk feeds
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
            ClearSums(gauge); // what a pass that threw left can't count twice
            _workers.Run(query, gauge, _set, this);
            _changes.Merge(); // the other workers' changes after the sim thread's: rows in order
            Count();
            if (_averages.Length > 0)
                Settle(gauge);
        }
        // Decision 217: each stat's thresholds after the gauges, one stat at a time (a unit's bits
        // are written by one worker a pass); a threshold placed on a spawn as a zone is.
        for (var s = 0; s < _stats.Length; s++)
        {
            _workers.Run(_stats[s].Query, _gauges.Length + s, _set, this);
            Count();
        }
    }

    // The workers' counts of units changed, added to the marks' and zeroed.
    private void Count()
    {
        foreach (ref var changed in _changed.AsSpan())
        {
            _marks.Count += changed;
            changed = 0;
        }
    }

    void IPartJob.Run(Query.Chunk part, int tag, int worker)
    {
        if (tag >= _gauges.Length)
        {
            _changed[worker] += Check(
                part,
                _stats[tag - _gauges.Length].Thresholds,
                _bits!, // !: thresholds come with bits
                _placing,
                ref _reads[worker]
            );
            return;
        }
        var info = _gauges[tag].Info;
        var flat = part.Ints<StatFlat>(5);
        var percent = part.Ints<StatPercent>(6);
        // Most parts have no value modifier: one SIMD scan each, then the stored values as they are
        // (already within their limits), with no read per unit (decision 152's cost, paid only when used).
        var plain = flat.IndexOfAnyExcept(0) < 0 && percent.IndexOfAnyExcept(0) < 0;
        if (
            _averages.Length > 0
            && part.IsSet(9)
            && _feeds.TryGetValue((part.Shared<OwnPrefab>(9).Prefab, tag), out var fed)
        )
        {
            var sum = Sum(part.Ints<StatValue>(0), flat, percent, part.Ints<StatMin>(3), part.Ints<StatMax>(4), plain);
            var sums = _sums[worker];
            foreach (var average in fed)
            {
                sums[average * 2] += sum;
                sums[(average * 2) + 1] += part.Count;
            }
        }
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
            plain,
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

    // The part's values as read (decision 152), added up: what its units give the averages they feed.
    private static long Sum(
        ReadOnlySpan<int> values,
        ReadOnlySpan<int> flat,
        ReadOnlySpan<int> percent,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        bool plain
    )
    {
        long sum = 0;
        for (var i = 0; i < values.Length; i++)
            sum += plain ? values[i] : Bounded.Read(values[i], flat[i], percent[i], min[i], max[i]);
        return sum;
    }

    // The workers' slots of a gauge's averages, zeroed.
    private void ClearSums(int gauge)
    {
        for (var a = 0; a < _averages.Length; a++)
        {
            if (_averages[a].Gauge != gauge)
                continue;
            foreach (var sums in _sums)
            {
                sums[a * 2] = 0;
                sums[(a * 2) + 1] = 0;
            }
        }
    }

    // Decisions 197 and 239, on the sim's thread after the gauge's barrier: each of its averages'
    // workers' sums added, the average truncated, and the template's zone moved as a unit's, with
    // the gauge's margin; to none with no unit. Its companion's zone trait follows, and each change
    // is an event, after the units' of the gauge.
    private void Settle(int gauge)
    {
        var info = _gauges[gauge].Info;
        for (var a = 0; a < _averages.Length; a++)
        {
            var average = _averages[a];
            if (average.Gauge != gauge)
                continue;
            long sum = 0,
                count = 0;
            foreach (var sums in _sums)
            {
                sum += sums[a * 2];
                count += sums[(a * 2) + 1];
            }
            var from = _world.Get<TemplateAverage>(average.Companion, info.Gauge).Zone;
            var value = count == 0 ? 0 : (int)(sum / count); // within the stat's limits: an int
            var to = count == 0 ? -1 : Zone(info.Bounds, info.Margin, from, value);
            _world.Set(average.Companion, info.Gauge, new TemplateAverage(to, value, (int)count));
            if (to == from)
                continue;
            var live = _live!.Value; // !: averages come with the companions
            _world.GetWords(average.Companion, live, _liveWords);
            if (from >= 0)
                TraitBits.Clear(_liveWords, info.ZoneTraits[from]);
            if (to >= 0)
                TraitBits.Set(_liveWords, info.ZoneTraits[to]);
            _world.SetWords(average.Companion, live, _liveWords);
            _averageChanges!.Publish(new AverageZoneChanged(average.Companion, gauge, from, to)); // !: checked with the averages
        }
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

    // Each row's thresholds on one stat against its value as read (decision 152): a bit on turns
    // off once the value is past its bound by the margin, a bit off turns on at its bound, so the
    // bit is the condition and the margin's memory at once. A unit with a bit flipped is marked
    // for the while service and the stats system; returns how many were. Placing, only the units
    // the while service never evaluated: those spawned since. One tight loop a threshold over the
    // part's rows, the values as read computed once.
    private static int Check(Query.Chunk part, Threshold[] thresholds, TraitBits bits, bool placing, ref int[] reads)
    {
        var values = part.Ints<StatValue>(0);
        var flat = part.Ints<StatFlat>(4);
        var percent = part.Ints<StatPercent>(5);
        if (flat.IndexOfAnyExcept(0) >= 0 || percent.IndexOfAnyExcept(0) >= 0)
        {
            // Most parts have no value modifier: their stored values are read as they are.
            if (reads.Length < values.Length)
                reads = new int[values.Length]; // grows once, to the largest part
            var min = part.Ints<StatMin>(2);
            var max = part.Ints<StatMax>(3);
            for (var i = 0; i < values.Length; i++)
                reads[i] = Bounded.Read(values[i], flat[i], percent[i], min[i], max[i]);
            values = reads.AsSpan(0, values.Length);
        }
        var traits = part.Words(1, bits.Own);
        var marks = part.Field<StatsDirty>(6);
        var words = bits.Own.Words;
        var seen = part.Words(7, bits.Seen);
        var seenWords = bits.Seen.Words;
        var evaluated = bits.TraitCount; // Seen's bit saying the while service evaluated the unit
        var changed = 0;
        foreach (var threshold in thresholds)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (placing && TraitBits.Test(seen.Slice(i * seenWords, seenWords), evaluated))
                    continue; // placed already: the pass after the decay checks it
                ref var word = ref traits[(i * words) + threshold.Word];
                var on = (word & threshold.Mask) != 0;
                var limit = on ? threshold.Stay : threshold.Enter;
                var now = threshold.AtLeast ? values[i] >= limit : values[i] < limit;
                if (now == on)
                    continue;
                word ^= threshold.Mask;
                if (marks[i].Value)
                    continue;
                marks[i].Value = true; // its `while`s and grants change (decision 181)
                changed++;
            }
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
