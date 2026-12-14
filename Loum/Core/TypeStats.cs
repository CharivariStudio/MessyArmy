using Loum.Authoring;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A type's own stats (decisions 288 and 334): the same columns a unit's stat has, on its
/// companion, computed by this pass on the sim's thread with the units' math. Each tick, before the
/// averages settle: a stat gained in play starts from its start, one lost leaves its zone; each
/// held stat's modifiers (its chain's <c>shared</c> lines, what its chain holds, the grants of the
/// <c>while</c>s holding there, its own zones' traits: decisions 272, 288 and 332), its limits and
/// rate (<see cref="Core.StatsSystem.Compute"/>), one tick of decay (<see cref="DecaySystem.Decay"/>),
/// then its zone with its margin (<see cref="ThresholdsSystem.Zone"/>), a change published. After
/// the averages settle, the thresholds on each template's value (decision 336), its own stat's or
/// its average's, into its <see cref="Companions.Thresholds"/>. A few dozen companions: nothing per unit.
/// </summary>
internal sealed class TypeStats
{
    private readonly Data _data;
    private readonly TypeWhiles.Data _side;
    private readonly Companions _companions;
    private readonly IReadOnlyList<SimContent.GaugeInfo> _gauges;

    // S1: scratch only. Whether a stat gained in play has started is its companion's own state, saved
    // with it: its StatEvery, 0 before its first computation (decision 150) and again once lost.
    private readonly ulong[] _live;
    private readonly ulong[] _holds;
    private readonly ulong[] _removed; // one companion's Removed, for HeldOtherwise
    private readonly StackCounts? _stacks; // decision 351: null when no effect adds a trait
    private readonly ulong[] _traits;
    private readonly ulong[] _zoned; // its own zones' traits: held otherwise than by effects (decision 351)
    private readonly ulong[] _thresholds;
    private readonly bool[] _sectionSeen;
    private readonly ulong[] _slotSeen;

    /// <summary>One stat a type holds as its own.</summary>
    /// <param name="Companion">Its companion's place among the companions.</param>
    /// <param name="Stat">The stat's key entity.</param>
    /// <param name="StatIndex">Its place among the data's stats: its sums' in the modifiers; -1 for a game trait's, never modified.</param>
    /// <param name="Gauge">Its gauge's place among the gauges, -1 for a stat with no zones.</param>
    /// <param name="Held">The trait carrying it when gained in play, -1 when held from load.</param>
    /// <param name="Start">Its value when gained.</param>
    /// <param name="Limits">Its base: a unit's is on its prefab, a companion is none.</param>
    internal readonly record struct Own(
        int Companion,
        Entity Stat,
        int StatIndex,
        int Gauge,
        int Held,
        int Start,
        Limits Limits
    );

    /// <summary>The static part, built with the sim from the data.</summary>
    /// <param name="Companions">Every companion, in the data's order: the views' order.</param>
    /// <param name="Stats">Every own stat, by companion then stat.</param>
    /// <param name="Thresholds">The thresholds a template's value is read with (decision 336).</param>
    /// <param name="StatKeys">Each stat's key entity, by its place among the data's stats.</param>
    /// <param name="GaugeOf">By stat place: its gauge's place, -1 for a stat with no zones.</param>
    internal sealed record Data(
        Entity[] Companions,
        Own[] Stats,
        SimContent.ThresholdInfo[] Thresholds,
        Entity[] StatKeys,
        int[] GaugeOf
    );

    /// <summary>The pass over <paramref name="data"/>, the modifiers from the types' side <paramref name="side"/>.</summary>
    /// <param name="stacks">The types' stacks (decision 351), null when no effect adds a trait.</param>
    public TypeStats(
        Data data,
        TypeWhiles.Data side,
        Companions companions,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        StackCounts? stacks = null
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(side);
        ArgumentNullException.ThrowIfNull(companions);
        ArgumentNullException.ThrowIfNull(gauges);
        _data = data;
        _side = side;
        _companions = companions;
        _gauges = gauges;
        _stacks = stacks;
        _removed = new ulong[companions.Removed.Words];
        _live = new ulong[companions.Live.Words];
        _holds = new ulong[companions.Holds.Words];
        _traits = new ulong[companions.Live.Words];
        _zoned = new ulong[companions.Live.Words];
        _thresholds = new ulong[companions.Thresholds.Words];
        _sectionSeen = new bool[side.Stats == 0 ? 0 : side.SectionLines.Length / side.Stats];
        _slotSeen = new ulong[companions.Holds.Words];
    }

    /// <summary>One tick of every type's own stats; each zone change published into <paramref name="changes"/>.</summary>
    public void Step(World world, Events<TemplateZoneChanged> changes)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var own in _data.Stats)
        {
            var entity = _data.Companions[own.Companion];
            if (!Hold(world, changes, own, entity, leave: true))
                continue;
            var (value, flat, percent, low, high) = Columns(world, own, entity, decay: true);
            if (own.Gauge < 0)
                continue;
            var gauge = _gauges[own.Gauge];
            var from = world.Get<GaugeZone>(entity, gauge.Gauge).Index;
            var to = ThresholdsSystem.Zone(
                gauge.Bounds,
                gauge.Margin,
                from,
                Bounded.Read(value, flat, percent, low, high)
            );
            if (to == from)
                continue;
            world.Set(entity, gauge.Gauge, new GaugeZone(to));
            changes.Publish(
                new TemplateZoneChanged(entity, new GaugeRef(own.Gauge), new ZoneRef(from), new ZoneRef(to))
            );
        }
    }

    /// <summary>
    /// After the <c>while</c>s, as a unit's second stats pass (decision 334): each held own stat's
    /// effective columns computed again from what holds now, its new zone's traits and this
    /// tick's grants among them, with no decay and no zone; one gained this tick started. One lost
    /// leaves its zone at the next <see cref="Step"/>, so every zone event of a tick comes before the
    /// effects pass (decision 339).
    /// </summary>
    public void Settle(World world, Events<TemplateZoneChanged> changes)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var own in _data.Stats)
        {
            var entity = _data.Companions[own.Companion];
            if (Hold(world, changes, own, entity, leave: false))
                _ = Columns(world, own, entity, decay: false);
        }
    }

    /// <summary>
    /// A rebuild's part (decision 382): each own stat held and computed gets its effective columns
    /// again, as <see cref="Settle"/> gives them. One not computed yet stays so, as its first
    /// <see cref="Step"/> expects; one not held sleeps, its columns read by nothing until it starts again.
    /// </summary>
    public void Rebuild(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var own in _data.Stats)
        {
            var entity = _data.Companions[own.Companion];
            if (world.Get<StatEvery>(entity, own.Stat).Value == 0)
                continue;
            if (own.Held >= 0)
            {
                world.GetWords(entity, _companions.Live, _live);
                if (!TraitBits.Test(_live, own.Held))
                    continue;
            }
            _ = Columns(world, own, entity, decay: false);
        }
    }

    /// <summary>
    /// The settling as one of the sim's systems, a <see cref="TypeStatsSystem"/>, run after the <c>while</c>s' grants.
    /// </summary>
    internal ISystem StatsSystem(World world, Events<TemplateZoneChanged> changes) =>
        new TypeStatsSystem(this, world, changes);

    /// <summary>
    /// The types' own stats computed again after the <c>while</c>s' grants (decision 334), as one of the sim's systems:
    /// <see cref="Settle"/> on the sim's thread, a unit's second stats pass for the types.
    /// </summary>
    private sealed class TypeStatsSystem : ISystem
    {
        private readonly TypeStats _stats;
        private readonly World _world;
        private readonly Events<TemplateZoneChanged> _changes;

        public TypeStatsSystem(TypeStats stats, World world, Events<TemplateZoneChanged> changes)
        {
            _stats = stats;
            _world = world;
            _changes = changes;
        }

        public void Run(in Tick tick) => _stats.Settle(_world, _changes);
    }

    // Whether the stat is held now. One lost leaves its zone and reads as not computed (decision
    // 305's rule); one gained in play, still not computed, starts from its start.
    // Only a Step leaves (decision 339's events): every zone event of a tick comes from the
    // threshold passes, before the effects pass; one lost in this tick's `while`s leaves at the next.
    private bool Hold(World world, Events<TemplateZoneChanged> changes, Own own, Entity entity, bool leave)
    {
        if (own.Held < 0)
            return true; // from load: always
        world.GetWords(entity, _companions.Live, _live);
        var started = world.Get<StatEvery>(entity, own.Stat).Value != 0;
        if (!TraitBits.Test(_live, own.Held))
        {
            if (started && leave)
            {
                Leave(world, changes, own, entity);
                world.Set(entity, own.Stat, new StatEvery());
            }
            return false;
        }
        if (!started)
        {
            world.Set(entity, own.Stat, new StatValue { Value = own.Start });
            world.Set(entity, own.Stat, new StatAcc());
        }
        return true;
    }

    // Its effective columns from its limits and modifiers (Core.StatsSystem.Compute), the value kept
    // within them, then one tick of decay when asked (DecaySystem.Decay): the units' math.
    private (int Value, int Flat, int Percent, int Low, int High) Columns(
        World world,
        Own own,
        Entity entity,
        bool decay
    )
    {
        var (rate, low, high, flat, percent) = Core.StatsSystem.Compute(
            own.Limits,
            own.StatIndex < 0 ? default : Mods(world, own)
        );
        var before = world.Get<StatEvery>(entity, own.Stat).Value;
        Span<int> value = [(int)Bounded.Changed(world.Get<StatValue>(entity, own.Stat).Value, 0, low, high)];
        Span<int> acc =
        [
            before == 0
                ? 0
                : (int)Core.StatsSystem.Rescaled(world.Get<StatAcc>(entity, own.Stat).Value, before, rate.Every),
        ];
        Span<int> q = [(int)rate.Q];
        Span<int> r = [(int)rate.R];
        Span<int> every = [(int)rate.Every];
        Span<int> min = [low];
        Span<int> max = [high];
        if (decay)
            DecaySystem.Decay(value, acc, q, r, every, min, max); // one tick, the units' math
        world.Set(entity, own.Stat, new StatValue { Value = value[0] });
        world.Set(entity, own.Stat, new StatAcc { Value = acc[0] });
        world.Set(entity, own.Stat, new StatQ { Value = q[0] });
        world.Set(entity, own.Stat, new StatR { Value = r[0] });
        world.Set(entity, own.Stat, new StatEvery { Value = every[0] });
        world.Set(entity, own.Stat, new StatMin { Value = low });
        world.Set(entity, own.Stat, new StatMax { Value = high });
        world.Set(entity, own.Stat, new StatFlat { Value = flat });
        world.Set(entity, own.Stat, new StatPercent { Value = percent });
        return (value[0], flat, percent, low, high);
    }

    /// <summary>
    /// True when the companion at <paramref name="companion"/> holds <paramref name="stat"/> as its
    /// own now (decision 338): from load, or gained in play and started.
    /// </summary>
    public bool Owns(World world, int companion, Entity stat)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var own in _data.Stats)
        {
            if (own.Companion == companion && own.Stat == stat)
                return own.Held < 0 || world.Get<StatEvery>(_data.Companions[companion], stat).Value != 0;
        }
        return false;
    }

    // Its zone left with its trait: none, the change published.
    private void Leave(World world, Events<TemplateZoneChanged> changes, Own own, Entity entity)
    {
        if (own.Gauge < 0)
            return;
        var gauge = _gauges[own.Gauge].Gauge;
        var from = world.Get<GaugeZone>(entity, gauge).Index;
        if (from < 0)
            return; // started and never zoned: a Step zones it before any `while` can take it away
        world.Set(entity, gauge, new GaugeZone(-1));
        changes.Publish(new TemplateZoneChanged(entity, new GaugeRef(own.Gauge), new ZoneRef(from), new ZoneRef(-1)));
    }

    // The modifiers on a type's own stat (decisions 288 and 332): its chain's `shared` lines, a
    // section's once; what its chain holds, each trait once, its own zones' traits among them; the
    // grants of the `while`s holding up its chain, each once; each from its own level up to the
    // next owning the stat, which they act on instead.
    private StatMods Mods(World world, Own own)
    {
        var sum = default(StatMods);
        var stats = _side.Stats;
        _traits.AsSpan().Clear();
        _zoned.AsSpan().Clear();
        _sectionSeen.AsSpan().Clear();
        _slotSeen.AsSpan().Clear();
        var chain = _side.Chains[own.Companion];
        var reached = 0; // the levels acting on it: up to the next owning it
        for (var k = 0; k < chain.Length; k++)
        {
            var level = chain[k];
            world.GetWords(_side.Companions[level], _companions.Live, _live);
            if (k > 0 && Owns(level, own.Stat, _live))
                break; // its lines act on that level's own (decision 332)
            reached = k + 1;
            for (var w = 0; w < _traits.Length; w++)
                _traits[w] |= _live[w];
            sum += _side.Lines[(level * stats) + own.StatIndex];
            var section = _side.Sections[level];
            if (!_sectionSeen[section])
            {
                _sectionSeen[section] = true;
                sum += _side.SectionLines[(section * stats) + own.StatIndex];
            }
            world.GetWords(_side.Companions[level], _companions.Holds, _holds);
            for (var slot = TraitBits.Next(_holds, 0); slot >= 0; slot = TraitBits.Next(_holds, slot + 1))
            {
                if (TraitBits.Test(_slotSeen, slot))
                    continue;
                TraitBits.Set(_slotSeen, slot);
                foreach (var (stat, line) in _side.SlotMods[slot])
                {
                    if (stat == own.StatIndex)
                        sum += line;
                }
            }
        }
        // Decision 288: its own zones' traits act on the type, never passed down.
        var entity = _data.Companions[own.Companion];
        foreach (var other in _data.Stats)
        {
            if (other.Companion != own.Companion || other.Gauge < 0)
                continue;
            var gauge = _gauges[other.Gauge];
            var zone = world.Get<GaugeZone>(entity, gauge.Gauge).Index;
            if (zone >= 0 && zone < gauge.ZoneMasks.Length)
            {
                for (var w = 0; w < _traits.Length && w < gauge.ZoneMasks[zone].Length; w++)
                    _zoned[w] |= gauge.ZoneMasks[zone][w];
            }
        }
        for (var w = 0; w < _traits.Length; w++)
            _traits[w] |= _zoned[w];
        for (
            var t = TraitBits.Next(_traits, 0);
            t >= 0 && t < _side.TraitMods.Length;
            t = TraitBits.Next(_traits, t + 1)
        )
        {
            foreach (var (stat, mods) in _side.TraitMods[t])
            {
                if (stat != own.StatIndex)
                    continue;
                var times = Times(world, chain.AsSpan(0, reached), t, TraitBits.Test(_zoned, t));
                sum += times == 1 ? mods : mods.Times(times);
            }
        }
        return sum;
    }

    // Decisions 351 and 353: a trait the levels hold, once for every source but effects (its own
    // zone, when `zoned`, among them), then once per stack they hold of it, at most its cap; once
    // with no stack.
    private int Times(World world, ReadOnlySpan<int> levels, int trait, bool zoned)
    {
        if (_stacks is not { } counts || !TraitBits.Test(counts.Stackable, trait))
            return 1;
        var stacks = 0;
        foreach (var level in levels)
            stacks += counts.Of(_side.Companions[level], trait);
        if (stacks == 0)
            return 1;
        var otherwise = zoned;
        foreach (var level in levels)
            otherwise |= !otherwise && _side.HeldOtherwise(world, _companions, level, trait, _removed, _holds);
        return counts.Times(trait, otherwise, stacks);
    }

    // Whether the companion at `level` holds `stat` as its own now, its Live in `live`.
    private bool Owns(int level, Entity stat, ReadOnlySpan<ulong> live)
    {
        foreach (var other in _data.Stats)
        {
            if (other.Companion == level && other.Stat == stat)
                return other.Held < 0 || TraitBits.Test(live, other.Held);
        }
        return false;
    }

    /// <summary>
    /// The thresholds on each template's value (decision 336): its own stat's as read, or its
    /// average's; none when it has neither (the bit off). A bit on stays on past its bound by the
    /// margin, as a unit's does (decision 217).
    /// </summary>
    public void Thresholds(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_data.Thresholds.Length == 0)
            return;
        for (var c = 0; c < _data.Companions.Length; c++)
        {
            var entity = _data.Companions[c];
            world.GetWords(entity, _companions.Thresholds, _thresholds);
            var changed = false;
            foreach (var threshold in _data.Thresholds)
            {
                var on = TraitBits.Test(_thresholds, threshold.Bit);
                var now = false;
                if (TryValue(world, c, threshold.Stat, out var value))
                {
                    var limit = on
                        ? (threshold.AtLeast ? threshold.Bound - threshold.Margin : threshold.Bound + threshold.Margin)
                        : threshold.Bound;
                    now = threshold.AtLeast ? value >= limit : value < limit;
                }
                if (now == on)
                    continue;
                if (now)
                    TraitBits.Set(_thresholds, threshold.Bit);
                else
                    TraitBits.Clear(_thresholds, threshold.Bit);
                changed = true;
            }
            if (changed)
                world.SetWords(entity, _companions.Thresholds, _thresholds);
        }
    }

    /// <summary>
    /// A template's value of a stat (decisions 335 and 336): its own, as read, when it holds it;
    /// else its average, when it has one with a part to average; false for neither.
    /// </summary>
    public bool TryValue(World world, int companion, Entity stat, out int value)
    {
        ArgumentNullException.ThrowIfNull(world);
        var entity = _data.Companions[companion];
        foreach (var own in _data.Stats)
        {
            if (own.Companion != companion || own.Stat != stat)
                continue;
            if (own.Held >= 0 && world.Get<StatEvery>(entity, stat).Value == 0)
                break; // gained in play, not held now: no value (its average replaced, decision 335)
            value = world.GetStat(entity, stat).Value; // as read (decision 152)
            return true;
        }
        var at = Array.IndexOf(_data.StatKeys, stat);
        var gauge = at < 0 ? -1 : _data.GaugeOf[at];
        if (gauge >= 0 && world.Has<TemplateAverage>(entity, _gauges[gauge].Gauge))
        {
            var average = world.Get<TemplateAverage>(entity, _gauges[gauge].Gauge);
            value = average.Value;
            return !average.Zone.IsNone; // placed: a part to average (decision 239)
        }
        value = 0;
        return false;
    }
}
