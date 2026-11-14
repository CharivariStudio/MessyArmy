using System.Runtime.InteropServices;
using Loum.Ecs;
using Loum.Values;

namespace Loum.Core;

/// <summary>
/// Computes the marked units' stats (decisions 145 and 146): each stat's effective limits and rate
/// from its base (<see cref="Limits"/>, on the prefab), then clears the marks. Its limits and rate
/// are the base's with the modifiers of its prefab chain (decision 153) and its own (decision 172),
/// its zones' grants. Run by the sim after the game's systems and before the decay (decision 149),
/// and again at the end of the tick, after the while service (decision 173). Nothing to do on most
/// ticks: it works only when a spawn made units since its last pass, or units are marked, or, in
/// the second pass, a type's modifier sums changed this tick, its units then computed whole
/// (<see cref="StatMarks.Whole"/>, decision 332). Split over the workers (decision 182): each
/// stat's columns are its own.
/// </summary>
internal sealed class StatsSystem : ISystem, IPartJob
{
    private readonly World _world;

    [NotSimState("fixed at setup")]
    private readonly Query[] _stats; // one per stat key: a fixed target keeps the query cached, and its loop allocation-free
    private readonly Query _marked;

    [NotSimState("fixed at setup")]
    private readonly Entity[] _keys;

    [NotSimState("fixed at setup")]
    private readonly int[] _statIndex; // by key: its place among the data's stats, its sums' in a companion's PassedMods
    private readonly WordsComponent? _passedMods; // decision 332: null with no type's `shared` block
    private readonly SimContent? _content; // null in a bare world (a benchmark): no modifiers
    private readonly StatMarks _marks;
    private readonly bool _marksOnly;
    private readonly Workers _workers;
    private readonly ChunkSet _set = new();
    private readonly SimStateCell? _state; // decision 386: where the last pass saw World.Spawned; null for the second pass, which never looks

    // Set on the sim's thread before each dispatch and read by the workers: it computes whole the
    // chunks whose type's sums changed this tick (decision 332).
    [NotSimState("this pass's, set before its dispatch")]
    private bool _whole;

    /// <param name="marks">The units marked this tick, counted (decision 181); cleared with the marks.</param>
    /// <param name="marksOnly">
    /// True for the second pass, at the end of the tick (decision 173): only the units marked during
    /// it, not the spawns, which the first pass computed, and every unit below a type whose sums
    /// changed this tick (decision 332); given only the stats zones and what passes down grant,
    /// which are all a zone change or a type's can change.
    /// </param>
    /// <param name="workers">The pool the pass splits over.</param>
    /// <param name="state">The sim's state (decision 386); null in a bare world, which gets one of its own.</param>
    public StatsSystem(
        World world,
        IReadOnlyList<Entity> keys,
        StatMarks marks,
        Workers workers,
        SimContent? content = null,
        bool marksOnly = false,
        SimStateCell? state = null
    )
    {
        _state = marksOnly ? null : state ?? new SimStateCell(world);
        _world = world;
        _workers = workers;
        _marks = marks;
        _marksOnly = marksOnly;
        _content = content;
        _keys = [.. keys];
        _statIndex = [.. _keys.AsValueEnumerable().Select(k => content?.StatIndex(k) ?? -1)];
        _passedMods = content?.TypeSide is not null ? content.Companions.PassedMods : null;
        _stats = new Query[keys.Count];
        for (var k = 0; k < keys.Count; k++)
        {
            var stat = keys[k];
            var query = world
                .Query()
                .With<Limits>(stat, Access.Read) // 0: on the prefab; never a companion's, a type's own stat being the type-stats pass's (decision 334)
                .With<StatAcc>(stat, Access.ReadWrite) // 1
                .With<StatQ>(stat, Access.Write) // 2
                .With<StatR>(stat, Access.Write) // 3
                .With<StatEvery>(stat, Access.ReadWrite) // 4
                .With<StatMin>(stat, Access.Write) // 5
                .With<StatMax>(stat, Access.Write) // 6
                .With<StatValue>(stat, Access.ReadWrite) // 7: kept within the new limits
                .Optional<SimId>(Access.Read) // 8: every unit Loum spawns has one; any other still gets computed, as it decays
                .With<StatsDirty>(Access.Read) // 9
                .With<StatFlat>(stat, Access.Write) // 10
                .With<StatPercent>(stat, Access.Write) // 11
                .Optional<OwnPrefab>(Access.Read) // 12: on the prefab; every prefab of the data has it
                .With<OwnMods>(stat, Access.Read); // 13: its zones' grants (decision 172)
            if (_passedMods is { } passed)
            {
                query.Optional(passed, content!.Companions.Type); // 14: what its type passes down (decision 332), its last word whether it changed this tick; !: with its side
            }
            _stats[k] = query.Build();
        }
        _marked = world.Query().With<StatsDirty>(Access.ReadWrite).Build();
    }

    public void Run(in Tick tick)
    {
        var state = _state?.Read() ?? default;
        var spawned = _state is not null && _world.Spawned != state.StatsSeen;
        _whole = _marksOnly && _marks.Whole;
        if (!spawned && _marks.Count == 0 && !_whole)
            return; // nothing marked: most ticks
        if (spawned)
        {
            state.StatsSeen = _world.Spawned;
            _state!.Write(state); // !: spawned only with a state
        }

        _workers.Run(_stats, _set, this); // every stat in one dispatch (decision 189)
        foreach (var chunk in _marked)
            chunk.Field<StatsDirty>(0).Clear();
        _marks.Count = 0;
        if (_marksOnly)
            _marks.Whole = false;
    }

    /// <summary>
    /// Marks every unit with a stat, counted as the threshold pass counts its own: the first step of a
    /// rebuild across a build or a data edit (decisions 382 and 451), which computes every one, those
    /// already marked among them (a type gaining its first stat comes marked from its new prefab). False
    /// when no unit has a stat.
    /// </summary>
    public bool MarkEvery()
    {
        var marked = 0L;
        foreach (var chunk in _marked)
        {
            var marks = chunk.Field<StatsDirty>(0);
            marks.Fill(new StatsDirty { Value = true });
            marked += marks.Length;
        }
        _marks.Count += marked;
        return marked > 0;
    }

    /// <summary>
    /// Turns every unit's mark over: the first and last steps of a rebuild (decisions 382 and 451).
    /// Between two ticks a unit still marked has computed nothing since its spawn, its first tick
    /// to compute it; turned over, it's set aside, and every unit already computed is marked for
    /// the rebuild's passes. Turned over again after them, the units they computed are clear and
    /// the ones set aside marked again, as the save held them. <see cref="StatMarks.Count"/> is
    /// left alone: a spawn's marks aren't counted, its first pass finding them by
    /// <see cref="World.Spawned"/>. True when it marked a unit: one had computed already.
    /// </summary>
    public bool TurnMarks()
    {
        var marked = false;
        foreach (var chunk in _marked)
        {
            foreach (ref var mark in chunk.Field<StatsDirty>(0))
            {
                mark.Value = !mark.Value;
                marked |= mark.Value;
            }
        }
        return marked;
    }

    /// <summary>
    /// A rebuild's stats pass (decisions 382 and 451): the marked units computed, between two ticks,
    /// their marks left for <see cref="TurnMarks"/> to clear, and what the first pass remembers of
    /// <see cref="World.Spawned"/> untouched, so the next tick's first pass still computes the units
    /// set aside.
    /// </summary>
    public void Rebuild()
    {
        _whole = false; // set before every dispatch, as Run does: only the marked units
        _workers.Run(_stats, _set, this);
    }

    void IPartJob.Run(Query.Chunk chunk, int tag, int worker) => Recompute(chunk, _keys[tag], _statIndex[tag]);

    private void Recompute(Query.Chunk chunk, Entity stat, int index)
    {
        var marks = chunk.Field<StatsDirty>(9);
        // Decision 332: its type's sums changed this tick: every unit of the chunk, marked or not.
        var whole = _whole && _passedMods is { } sums && chunk.IsSet(14) && chunk.SharedWords(14, sums)[^1] != 0;
        if (!whole && MemoryMarshal.AsBytes(marks).IndexOfAnyExcept((byte)0) < 0)
            return; // no unit marked here: one scan, before any chain or computation
        ref readonly var limits = ref chunk.Shared<Limits>(0);
        // Every row of a chunk comes from one prefab: its chain's modifiers once a part (decision 153).
        var mods =
            _content is not null && chunk.IsSet(12)
                ? _content.ChainMods(chunk.Shared<OwnPrefab>(12).Prefab, stat)
                : default;
        // Decision 332: the sums of what its type passes down, one for the chunk, each trait once.
        if (_passedMods is { } passed && index >= 0 && chunk.IsSet(14))
        {
            var words = chunk.SharedWords(14, passed);
            mods += StatMods.Read(words.Slice(index * Companions.ModWords, Companions.ModWords));
        }
        var chain = Compute(limits, mods);
        var flat = chunk.Ints<StatFlat>(10);
        var percent = chunk.Ints<StatPercent>(11);
        var acc = chunk.Ints<StatAcc>(1);
        var q = chunk.Ints<StatQ>(2);
        var r = chunk.Ints<StatR>(3);
        var every = chunk.Ints<StatEvery>(4);
        var min = chunk.Ints<StatMin>(5);
        var max = chunk.Ints<StatMax>(6);
        var value = chunk.Ints<StatValue>(7);
        var ids = chunk.Field<SimId>(8); // empty without one: phase 0
        var owns = chunk.Field<OwnMods>(13);
        // Units with the same own sums (a famine's starving) share one computation: the last one.
        var lastOwn = default(StatMods);
        var last = chain;
        for (var i = 0; i < marks.Length; i++)
        {
            if (!whole && !marks[i].Value)
                continue;
            var own = StatMods.Of(owns[i]);
            if (own != lastOwn)
            {
                lastOwn = own;
                last = own == default ? chain : Compute(limits, mods + own);
            }
            var (effective, low, high, valueFlat, valuePercent) = last;
            // Every number fits an int: SetStat bounds the base by Limits.Bound (decision 151).
            acc[i] = (int)Remainder(acc[i], every[i], effective, ids.IsEmpty ? default : ids[i]);
            q[i] = (int)effective.Q;
            r[i] = (int)effective.R;
            every[i] = (int)effective.Every;
            min[i] = low;
            max[i] = high;
            flat[i] = valueFlat;
            percent[i] = valuePercent;
            value[i] = (int)Bounded.Changed(value[i], 0, low, high);
        }
    }

    /// <summary>
    /// A stat's effective values from its base and its modifiers (decisions 145, 152 and 153), by the
    /// stacking rule of the data's conventions, <c>(base + Σflat) × (100 + Σpercent) / 100</c>, the percent never below
    /// -100: the decay as an exact fraction, the limits, and the value's sums for the value as read.
    /// Every number kept within <see cref="Limits.Bound"/>, so the columns stay ints (decision 151):
    /// a value flat sum past it is brought to it before the percent applies, where the limits are
    /// computed exactly; with each flat within ±Bound/100 % (the reader's), only many stacked ones reach it.
    /// </summary>
    internal static (EffectiveRate Rate, int Min, int Max, int ValueFlat, int ValuePercent) Compute(
        in Limits limits,
        StatMods mods
    )
    {
        // The decay: amount × (100 + p) over every × 100, exact; scaled down in the rare case it won't fit.
        var amount = ((Int128)limits.Decay.Amount + mods.DecayFlat) * (100 + Math.Max(-100, mods.DecayPercent));
        var every = (Int128)limits.Decay.Every * 100;
        var gcd = Gcd(Int128.Abs(amount), every);
        (amount, every) = (amount / gcd, every / gcd);
        while (Int128.Abs(amount) > Limits.Bound || every > Limits.Bound)
            (amount, every) = (amount / 2, Int128.Max(1, every / 2));
        var low = Within(Stack(limits.Min, mods.MinFlat, mods.MinPercent));
        var high = Math.Max(low, Within(Stack(limits.Max, mods.MaxFlat, mods.MaxPercent)));
        if (limits.Fixed)
        {
            // Decision 284: fixed bounds, nothing in play crosses them; modifiers move the limits within.
            low = (int)Math.Clamp(low, limits.Min, limits.Max);
            high = (int)Math.Clamp(high, low, limits.Max);
        }
        return (
            Effective(new Rate((long)amount, (long)every)),
            low,
            high,
            Within(mods.ValueFlat),
            (int)Math.Clamp(mods.ValuePercent, -100, Limits.Bound)
        );
    }

    // (base + flat) × (100 + percent) / 100, toward zero, the percent never below -100.
    private static Int128 Stack(long value, long flat, long percent) =>
        ((Int128)value + flat) * (100 + Math.Max(-100, percent)) / 100;

    private static int Within(Int128 value) => (int)Int128.Clamp(value, -Limits.Bound, Limits.Bound);

    private static Int128 Gcd(Int128 a, Int128 b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a == 0 ? 1 : a;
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

    /// <summary>
    /// A unit's remainder once its rate is <paramref name="rate"/>, from <paramref name="acc"/> out
    /// of its period so far, <paramref name="from"/> (decisions 143 and 145): the phase the first
    /// time (a period of 0, never computed) or after a period of 1, where there was no place in a
    /// cycle to keep (a whole rate, 0 among them, reduces to it, and its remainder is always 0:
    /// rescaled, every unit would start the new cycle at 0, identical units losing their points
    /// together for good); else the same place in the new cycle.
    /// </summary>
    internal static long Remainder(long acc, long from, EffectiveRate rate, SimId id) =>
        from <= 1 ? Phase(rate, id) : Rescaled(acc, from, rate.Every);

    /// <summary>A remainder out of <paramref name="from"/> moved to the same fraction of <paramref name="to"/>.</summary>
    internal static long Rescaled(long acc, long from, long to) => from == to ? acc : (long)((Int128)acc * to / from);

    private static long Gcd(long a, long b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a;
    }
}
