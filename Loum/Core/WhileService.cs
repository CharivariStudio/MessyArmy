using System.Runtime.InteropServices;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The <c>while</c> service (decision 198): sets each marked unit's own modifier sums from the
/// <c>while</c>s that hold on it (decisions 172, 175 and 181). In c1a those are its zones' (a
/// gauge's zone lowered into a <c>while</c> holding its trait, holding while the unit is in it,
/// which its zone index says). Run after the threshold pass, which marks every unit it moves, and
/// before the stats system's second pass, which computes them (decision 173). A unit's sums on a
/// stat are the grants on that stat of every <c>while</c> holding on it, recomputed whole, so
/// nothing adds up wrong whatever was missed. One pass over the units' chunks per granted stat, a
/// chunk with no mark skipped by one scan; nothing on a quiet tick. Split over the workers
/// (decision 182): each granted stat's sums are its own columns.
/// </summary>
internal sealed class WhileService : ISystem, IPartJob
{
    private readonly Query[] _stats; // one per granted stat: its own sums, the mark, each gauge's zone
    private readonly StatMarks _marks;
    private readonly int _gauges; // terms 2 to 1 + _gauges: each gauge's zone, optional
    private readonly StatMods[][][] _grants; // by gauge, zone and granted stat
    private readonly Workers _workers;
    private readonly ChunkSet _set = new();

    // S1: a buffer of zones per worker, reused by every pass; no sim state.
    private readonly int[][] _zones;

    public WhileService(
        World world,
        IReadOnlyList<SimContent.GaugeInfo> gauges,
        WhileRegistry whiles,
        StatMarks marks,
        Workers workers
    )
    {
        _marks = marks;
        _workers = workers;
        _zones = new int[workers.Count][];
        _zones.AsSpan().Fill([]);
        // The gauges a unit can be in (a stat of a word not implemented yet has none, decision 169),
        // and every stat one of their zones grants, in the order they first come.
        var used = gauges.AsValueEnumerable().Where(static g => !g.Stat.IsNone).ToArray();
        var stats = new List<Entity>();
        foreach (var gauge in used)
        {
            foreach (var number in gauge.Whiles)
            {
                foreach (var (stat, _) in whiles.All[number].Grants)
                {
                    if (!stats.Contains(stat))
                        stats.Add(stat);
                }
            }
        }

        Stats = stats;
        _gauges = used.Length;
        // A query per granted stat reads every gauge's zone: only then is their number bounded.
        if (stats.Count > 0 && 2 + used.Length > Query.MaxTerms)
        {
            throw new InvalidOperationException(
                $"{used.Length} gauges, and their zones grant: a sim reads at most {Query.MaxTerms - 2} gauges side by side (LOUM_MAX_TERMS, {Query.MaxTerms} terms a query). Grant from fewer gauges, or raise LOUM_MAX_TERMS."
            );
        }
        _grants = new StatMods[used.Length][][];
        for (var g = 0; g < used.Length; g++)
        {
            _grants[g] = new StatMods[used[g].Whiles.Length][];
            for (var z = 0; z < used[g].Whiles.Length; z++)
            {
                _grants[g][z] = new StatMods[stats.Count];
                foreach (var (stat, mods) in whiles.All[used[g].Whiles[z]].Grants)
                    _grants[g][z][stats.IndexOf(stat)] = mods;
            }
        }
        _stats = new Query[stats.Count]; // none when no zone grants anything: nothing to do, ever
        for (var s = 0; s < stats.Count; s++)
        {
            var builder = world
                .Query()
                .With<OwnMods>(stats[s], Access.Write) // 0: on every unit with the stat
                .With<StatsDirty>(Access.Read); // 1
            foreach (var gauge in used)
                builder.Optional<GaugeZone>(gauge.Gauge, Access.Read); // 2 + gauge
            _stats[s] = builder.Build();
        }
    }

    /// <summary>
    /// Every stat a zone grants, in the order first granted: the only stats a unit's zones can
    /// change, so the only ones the stats system's second pass computes (decision 173).
    /// </summary>
    public IReadOnlyList<Entity> Stats { get; }

    public void Run(in Tick tick)
    {
        if (_marks.Count == 0)
            return; // no unit changed zone: most ticks
        _workers.Run(_stats, _set, this); // every granted stat in one dispatch (decision 189)
    }

    void IPartJob.Run(Query.Chunk part, int tag, int worker)
    {
        var marks = part.Field<StatsDirty>(1);
        if (MemoryMarshal.AsBytes(marks).IndexOfAnyExcept((byte)0) < 0)
            return; // no unit marked here: most parts, one scan
        var own = part.Field<OwnMods>(0);
        var zones = Zones(part, marks.Length, worker);
        for (var i = 0; i < own.Length; i++)
        {
            if (!marks[i].Value)
                continue;
            var sum = default(StatMods);
            for (var g = 0; g < _gauges; g++)
            {
                var zone = zones[(g * own.Length) + i];
                if (zone >= 0)
                    sum += _grants[g][zone][tag];
            }
            own[i] = Own(sum);
        }
    }

    // Each gauge's zones side by side, -1 for a unit without that gauge's stat or not placed yet.
    private ReadOnlySpan<int> Zones(Query.Chunk chunk, int count, int worker)
    {
        ref var buffer = ref _zones[worker];
        if (buffer.Length < _gauges * count)
            buffer = new int[_gauges * count]; // grows once, to the largest part
        for (var g = 0; g < _gauges; g++)
        {
            var zones = buffer.AsSpan(g * count, count);
            if (!chunk.IsSet(2 + g))
            {
                zones.Fill(-1);
                continue;
            }
            var column = chunk.Field<GaugeZone>(2 + g);
            for (var i = 0; i < count; i++)
                zones[i] = column[i].Index;
        }

        return buffer;
    }

    // The sums as the column keeps them, each within Limits.Bound (decision 151): a few grants' worth.
    private static OwnMods Own(in StatMods sum) =>
        new()
        {
            ValueFlat = Within(sum.ValueFlat),
            ValuePercent = Within(sum.ValuePercent),
            DecayFlat = Within(sum.DecayFlat),
            DecayPercent = Within(sum.DecayPercent),
            MinFlat = Within(sum.MinFlat),
            MinPercent = Within(sum.MinPercent),
            MaxFlat = Within(sum.MaxFlat),
            MaxPercent = Within(sum.MaxPercent),
        };

    private static int Within(long value) => (int)Math.Clamp(value, -Limits.Bound, Limits.Bound);
}
