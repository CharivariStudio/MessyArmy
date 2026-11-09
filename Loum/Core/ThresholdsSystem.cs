using Loum.Authoring;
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
/// by one worker a pass, and the events merged after each gauge are one pass of the stream, which
/// sorts it by <see cref="SimId"/> only when something can depend on that (decisions 402 and 405),
/// the same whatever the rows and the split.
/// The pass after the decay also takes each watched template's average (decisions 197, 239 and
/// 258): its gauge queries grouped by unit type, each worker sums the values as read of the units
/// it moves into its own slot for their type, the part's group; after the gauge's barrier the
/// sim's thread adds each average's types up, and moves each template's zone in its companion's
/// <see cref="TemplateAverage"/> as a unit's, with the gauge's margin, to none when it has no unit,
/// each change an <see cref="TemplateZoneChanged"/> event after the units'. The zone stays the
/// template's own: no trait bit flows down to its units (decision 247). A linked stat (decision 305),
/// where the unit's template doesn't hold its trait from its data, counts only the units holding
/// it, its trait's bit on: one without is in no zone, leaving the one it was in (decision 282), its
/// thresholds off, and out of its type's average.
/// </summary>
internal sealed class ThresholdsSystem : ISystem, IPartJob
{
    private readonly World _world;

    [NotSimState("fixed at setup")]
    private readonly (SimContent.GaugeInfo Info, Query Query)[] _gauges; // one query each: fixed targets keep it cached
    private readonly Events<ZoneChanged> _changes;
    private readonly StatMarks _marks;
    private readonly bool _placing;
    private readonly Workers _workers;
    private readonly TraitBits? _bits; // null in a bare world: no trait bits to keep

    [NotSimState("fixed at setup")]
    private readonly (Query Query, Threshold[] Thresholds, int Held)[] _stats; // one per stat with thresholds (decision 217); Held: a linked stat's trait, else -1
    private readonly ChunkSet _set = new();

    [NotSimState("fixed at setup")]
    private readonly SimContent.AverageInfo[] _averages; // decision 197: empty in the placing pass and a bare world
    private readonly SimContent.AverageTypes? _types; // decision 258: with the averages; its slots looked up only (D2)
    private readonly Events<TemplateZoneChanged>? _averageChanges;

    // S1: scratch, no sim state: each worker's sum and count per unit type, (sum, count) pairs,
    // zeroed before each gauge's pass and added after its barrier.
    [NotSimState("scratch")]
    private readonly long[][] _sums;

    // S1: scratch, no sim state: each average's value and units counted, by its place, as Settle
    // takes them, deepest first, so a template's are read once those it's made of are taken.
    [NotSimState("scratch")]
    private readonly int[] _values;

    [NotSimState("scratch")]
    private readonly long[] _counts;

    [NotSimState("scratch")]
    private readonly bool[] _placed; // S1: by average, this tick: it has a part to average, so a zone
    private readonly TypeStats? _typeStats; // decisions 334 and 336: the types' own stats and template thresholds
    private readonly Companions? _companions; // what holds an average gained in play (decisions 317 and 328)

    [NotSimState("scratch")]
    private readonly ulong[] _live; // S1: one companion's traits, read to see a line held; no sim state

    [NotSimState("scratch")]
    private readonly ulong[] _holds; // S1: one companion's `while`s, likewise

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
    [NotSimState("scratch")]
    private readonly int[][] _reads;

    // S1: scratch, no sim state: each worker's count of units changed in the gauge or stat running,
    // added to the marks' count after its barrier and zeroed.
    [NotSimState("scratch: zero between ticks")]
    private readonly long[] _changed;

    private readonly SimStateCell? _state; // decision 386: where the last placing pass saw World.Spawned; only the placing pass's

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
        SimContent.AverageTypes? types = null,
        Events<TemplateZoneChanged>? averageChanges = null,
        Relationship? type = null,
        Companions? companions = null,
        TypeStats? typeStats = null,
        SimStateCell? state = null
    )
    {
        _world = world;
        _bits = bits;
        _averages = averages is null ? [] : [.. averages];
        _companions = companions;
        _live = new ulong[companions?.Live.Words ?? 0];
        _holds = new ulong[companions?.Holds.Words ?? 0];
        if (_averages.AsValueEnumerable().Any(static a => a.Holds.Length > 0) && companions is null)
        {
            throw new ArgumentException(
                "An average gained in play is held through its companions' traits and `while`s: give the companions.",
                nameof(companions)
            );
        }
        if (
            _averages.Length > 0
            && (bits is null || placing || types is null || averageChanges is null || type is null)
        )
        {
            throw new ArgumentException(
                "Averages are taken after the decay, summed by unit type, each change an event: give the bits, the types, the type relationship and the events, not to the placing pass.",
                nameof(averages)
            );
        }
        _types = _averages.Length > 0 ? types : null;
        _averageChanges = averageChanges;
        _sums = new long[workers.Count][];
        for (var w = 0; w < _sums.Length; w++)
            _sums[w] = new long[(_types?.Slots.Count ?? 0) * 2];
        _values = new int[_averages.Length];
        _counts = new long[_averages.Length];
        _placed = new bool[_averages.Length];
        if (typeStats is not null && (placing || averageChanges is null))
        {
            throw new ArgumentException(
                "A type's own stats are computed with the averages, each zone change an event: give the events, not to the placing pass.",
                nameof(typeStats)
            );
        }
        _typeStats = typeStats;
        _marks = marks;
        _placing = placing;
        _state = placing ? state ?? new SimStateCell(world) : null; // null state: a bare world's, one of its own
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
        _gauges = new (SimContent.GaugeInfo, Query)[gauges.Count];
        for (var i = 0; i < gauges.Count; i++)
            _gauges[i] = (gauges[i], Gauge(world, gauges[i], bits, type));
        _changes = changes;
        _changes.ReservePasses(gauges.Count);
        // Each stat's thresholds together, stats in the order first met: one pass a stat (decision 217).
        if (bits is null && thresholds is { Count: > 0 })
        {
            throw new ArgumentException(
                "Thresholds are hidden trait bits: give the trait bits too.",
                nameof(thresholds)
            );
        }
        var stats = new List<(Entity Stat, List<Threshold> Thresholds, int Held)>();
        foreach (var info in thresholds ?? [])
        {
            if (!info.Units)
                continue; // a template's value only (decision 336): the type-stats pass's
            var at = stats.FindIndex(s => s.Stat == info.Stat);
            if (at < 0)
            {
                stats.Add((info.Stat, [], info.Held));
                at = stats.Count - 1;
            }
            stats[at].Thresholds.Add(Threshold.Of(info));
        }
        _stats = new (Query, Threshold[], int)[stats.Count];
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
                    .Optional(bits.Template, Access.Read) // 8: on the prefab, a linked stat's trait held from the data (decision 305)
                    .Build(),
                [.. stats[s].Thresholds],
                stats[s].Held
            );
        }
    }

    // A gauge's query, its stat its trait's own (decision 286).
    // Grouped by unit type when the content has types (decision 258): a part's group is its type,
    // whose slot an average sums into. Grouped whatever is watched, so the order units are visited
    // in never hinges on what a far-away `while` reads: Flecs' group order, the same on every run.
    // What they publish needn't follow it: a read sorts each pass by SimId (decision 405).
    private static Query Gauge(World world, SimContent.GaugeInfo gauge, TraitBits? bits, Relationship? type)
    {
        var stat = gauge.Stat;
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
        {
            builder
                .Optional(bits.Own, Access.ReadWrite) // 8: on every unit of the data
                .Optional(bits.Template, Access.Read); // 9: on the prefab, a linked stat's trait held from the data (decision 305)
        }
        if (type is { } types)
            builder.GroupBy(types);
        return builder.Build();
    }

    public void Run(in Tick tick)
    {
        if (_state is { } cell)
        {
            var state = cell.Read();
            if (_world.Spawned == state.PlacingSeen)
                return; // nothing new to place: most ticks
            state.PlacingSeen = _world.Spawned;
            cell.Write(state);
        }

        // Decisions 334 and 335: the types' own stats first, a parent counting a child's own value.
        _typeStats?.Step(_world, _averageChanges!); // !: given with them
        for (var gauge = 0; gauge < _gauges.Length; gauge++)
        {
            var query = _gauges[gauge].Query;
            ClearSums(gauge); // what a pass that threw left can't count twice
            var published = _changes.End;
            _workers.Run(query, gauge, _set, this);
            _changes.Merge(); // the other workers' changes after the sim thread's
            // Decision 405: rows drift from SimId order and a load puts them back, so what can depend
            // on the order sorts this pass by SimId when it's read, and nothing does here.
            _changes.EndPass(published);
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
        _typeStats?.Thresholds(_world); // decision 336: on the templates' values, settled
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
            var (_, thresholds, linked) = _stats[tag - _gauges.Length];
            _changed[worker] += Check(
                part,
                thresholds,
                _bits!, // !: thresholds come with bits
                _placing,
                Masked(part, linked, 8),
                ref _reads[worker]
            );
            return;
        }
        var info = _gauges[tag].Info;
        var held = _bits is not null && part.IsSet(8) ? Masked(part, info.Held, 9) : -1;
        var traits = _bits is not null && part.IsSet(8) ? part.Words(8, _bits.Own) : default;
        var flat = part.Ints<StatFlat>(5);
        var percent = part.Ints<StatPercent>(6);
        // Most parts have no value modifier: one SIMD scan each, then the stored values as they are
        // (already within their limits), with no read per unit (decision 152's cost, paid only when used).
        var plain = flat.IndexOfAnyExcept(0) < 0 && percent.IndexOfAnyExcept(0) < 0;
        if (_types is not null && _types.Slots.TryGetValue(part.Group, out var slot) && _types.Feeding[tag][slot])
        {
            var sums = _sums[worker];
            var (sum, count) = Sum(
                part.Ints<StatValue>(0),
                flat,
                percent,
                part.Ints<StatMin>(3),
                part.Ints<StatMax>(4),
                plain,
                new Holders(traits, _bits?.Own.Words ?? 0, held)
            );
            sums[slot * 2] += sum;
            sums[(slot * 2) + 1] += count;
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
            new Holders(traits, _bits?.Own.Words ?? 0, held),
            new Publisher(
                _changes,
                part.Entities,
                part.Field<SimId>(2),
                tag,
                worker,
                traits,
                _bits?.Own.Words ?? 0,
                info.ZoneTraits
            )
        );
    }

    // Decision 305: the trait whose bit says which of the part's units hold a linked stat, where
    // the part's template doesn't hold it from its data (term `template`); -1 when every unit does.
    private int Masked(Query.Chunk part, int trait, int template) =>
        trait >= 0 && part.IsSet(template) && !TraitBits.Test(part.SharedWords(template, _bits!.Template), trait) // !: a linked stat comes with bits
            ? trait
            : -1;

    // Which of a part's rows hold a linked stat (decision 305): each row's trait words, and the
    // trait's bit, -1 when every row does.
    private readonly ref struct Holders(ReadOnlySpan<ulong> traits, int words, int trait)
    {
        private readonly ReadOnlySpan<ulong> _traits = traits;
        private readonly int _words = words;
        private readonly int _trait = trait;

        public bool Holds(int row) => _trait < 0 || TraitBits.Test(_traits.Slice(row * _words, _words), _trait);
    }

    // The part's values as read (decision 152), added up, and how many: what its units holding the
    // stat give their type's slot.
    private static (long Sum, int Count) Sum(
        ReadOnlySpan<int> values,
        ReadOnlySpan<int> flat,
        ReadOnlySpan<int> percent,
        ReadOnlySpan<int> min,
        ReadOnlySpan<int> max,
        bool plain,
        scoped Holders holders
    )
    {
        long sum = 0;
        var count = 0;
        for (var i = 0; i < values.Length; i++)
        {
            if (!holders.Holds(i))
                continue;
            sum += plain ? values[i] : Bounded.Read(values[i], flat[i], percent[i], min[i], max[i]);
            count++;
        }
        return (sum, count);
    }

    // The workers' slots of the types feeding a gauge's averages, zeroed.
    private void ClearSums(int gauge)
    {
        if (_types is null)
            return;
        var feeding = _types.Feeding[gauge];
        for (var slot = 0; slot < feeding.Length; slot++)
        {
            if (!feeding[slot])
                continue;
            foreach (var sums in _sums)
            {
                sums[slot * 2] = 0;
                sums[(slot * 2) + 1] = 0;
            }
        }
    }

    // Decisions 239, 258 and 313, on the sim's thread after the gauge's barrier, each of its
    // averages deepest first: one counting every unit adds up the slots of the types below it; one
    // counting templates averages what it's made of, its own units and each template directly
    // below it, once each, its average or its own stat's value (decision 335), those with neither
    // skipped. Truncated, and the template's zone moved as a unit's, with the gauge's margin; to
    // none with no part. Each change is an event, after the units' of the gauge.
    private void Settle(int gauge)
    {
        var info = _gauges[gauge].Info;
        var types = _types!; // !: averages come with their types
        for (var a = 0; a < _averages.Length; a++)
        {
            var average = _averages[a];
            if (average.Gauge != gauge)
                continue;
            // Decisions 317 and 328: one gained in play averages while a line of it is held, from no
            // zone; how it counts follows its own level's line held (decision 315).
            var (held, byUnits) = Held(average);
            long count = 0,
                parts = 0;
            int value;
            if (!held)
            {
                value = 0;
            }
            else if (byUnits)
            {
                long sum = 0;
                foreach (var slot in types.Rollup[a])
                    (sum, count) = Add(slot, sum, count);
                value = count == 0 ? 0 : (int)(sum / count); // within the stat's limits: an int
                parts = count;
            }
            else
            {
                // Each part once: the template's own units, then each template directly below,
                // its average, or its own value when it holds the stat itself (decision 335).
                var (ownSum, ownCount) = Add(types.Own[a], 0, 0);
                long values = 0;
                if (ownCount > 0)
                {
                    values += ownSum / ownCount;
                    parts++;
                    count += ownCount;
                }
                foreach (var child in types.Children[a])
                {
                    if (!_placed[child])
                        continue; // nothing to average below it: no unit, nothing held (decision 239)
                    values += _values[child];
                    parts++;
                    count += _counts[child];
                }
                foreach (var companion in types.OwnChildren?[a] ?? [])
                {
                    if (_typeStats?.TryValue(_world, companion, info.Stat, out var own) != true)
                        continue; // not held now
                    values += own;
                    parts++;
                }
                value = parts == 0 ? 0 : (int)(values / parts);
            }
            _values[a] = value;
            _counts[a] = count;
            _placed[a] = parts > 0;
            var from = _world.Get<TemplateAverage>(average.Companion, info.Gauge).Zone.Index;
            var to = parts == 0 ? -1 : Zone(info.Bounds, info.Margin, from, value);
            _world.Set(average.Companion, info.Gauge, new TemplateAverage(to, value, (int)count));
            if (to == from)
                continue;
            _averageChanges!.Publish(
                new TemplateZoneChanged(average.Companion, new GaugeRef(gauge), new ZoneRef(from), new ZoneRef(to))
            ); // !: checked with the averages
        }
    }

    // Whether an average is held now, and whether it counts every unit: one from load always, its
    // way fixed unless a line gained on its own level says it (decision 315); else while a line of
    // it is held, its companion holding the trait carrying it or the `while` granting it.
    private (bool Held, bool ByUnits) Held(SimContent.AverageInfo average)
    {
        if (average.Holds.Length == 0)
            return (true, average.ByUnits);
        var held = average.Static;
        var byUnits = average.ByUnits;
        var own = false;
        foreach (var hold in average.Holds)
        {
            if (!Holding(hold))
                continue;
            held = true;
            if (average.Dynamic && hold.Own && !own)
            {
                own = true;
                byUnits = hold.Units;
            }
        }
        return (held, average.Dynamic && !own ? false : byUnits);
    }

    // A line gained in play, held now: its level's companion holds its trait, or its `while` holds there.
    private bool Holding(SimContent.AverageHold hold)
    {
        var companions = _companions!; // !: averages with holds come with the companions
        if (hold.Trait >= 0)
        {
            _world.GetWords(hold.Companion, companions.Live, _live);
            return TraitBits.Test(_live, hold.Trait);
        }
        _world.GetWords(hold.Companion, companions.Holds, _holds);
        return TraitBits.Test(_holds, hold.Slot);
    }

    // A unit type's slot added over the workers to a sum and a count.
    private (long Sum, long Count) Add(int slot, long sum, long count)
    {
        foreach (var sums in _sums)
        {
            sum += sums[slot * 2];
            count += sums[(slot * 2) + 1];
        }
        return (sum, count);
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
                if (to >= 0) // none: a linked stat gone (decision 282)
                    TraitBits.Set(bits, _zoneTraits[to]);
            }
            _changes.Publish(
                _worker,
                new ZoneChanged(
                    _entities[row],
                    _ids.IsEmpty ? default : _ids[row],
                    new GaugeRef(_gauge),
                    new ZoneRef(from),
                    new ZoneRef(to)
                )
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
        scoped Holders holders,
        scoped Publisher publisher
    )
    {
        var changed = 0; // counted here, added once a part: the loop writes nothing outside its spans
        var zones = rows.Zones;
        for (var i = 0; i < zones.Length; i++)
        {
            int from = zones[i].Index;
            if (placing && from >= 0)
                continue; // placed already: the pass after the decay moves it
            // The value as read, its modifiers applied (decision 152): what a gauge splits. A linked
            // stat the unit doesn't hold is in no zone, leaving the one it was in (decision 282).
            var value = plain
                ? rows.Values[i]
                : Bounded.Read(rows.Values[i], rows.Flat[i], rows.Percent[i], rows.Min[i], rows.Max[i]);
            var to = holders.Holds(i) ? Zone(bounds, margin, from, value) : -1;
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
    private static int Check(
        Query.Chunk part,
        Threshold[] thresholds,
        TraitBits bits,
        bool placing,
        int held,
        ref int[] reads
    )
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
                // Decision 305: off on a unit that doesn't hold the linked stat (decision 280's absent).
                var now =
                    (held < 0 || TraitBits.Test(traits.Slice(i * words, words), held))
                    && (threshold.AtLeast ? values[i] >= limit : values[i] < limit);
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
