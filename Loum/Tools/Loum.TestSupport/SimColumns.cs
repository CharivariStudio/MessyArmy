using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.TestSupport;

/// <summary>
/// Every column of Loum's a sim holds on its units and companions, saved and derived, row by row:
/// what decision 382's test compares, zeroes and copies, for Loum's tests and a game's. A component
/// a game marks itself isn't here. Each stat column says by its own mark whether it's derived, so
/// moving a mark moves it here too. A companion's stat it doesn't hold now sleeps: its derived
/// columns are left out, stale since it was lost, read by nothing until it starts again.
/// </summary>
public sealed class SimColumns
{
    private readonly List<Row> _rows = [];
    private readonly Dictionary<(string Column, Entity Entity, Entity Target), long[]> _values = [];

    /// <summary>One column's value on one entity, the target its pair's, none for a plain component.</summary>
    /// <param name="Column">The component's name, a pair's first.</param>
    /// <param name="Entity">The unit or companion.</param>
    /// <param name="Target">The pair's target; none for a plain component.</param>
    /// <param name="Derived">True for a <c>[Derived]</c> column: a load computes it.</param>
    /// <param name="Values">Its fields or words.</param>
    public readonly record struct Row(string Column, Entity Entity, Entity Target, bool Derived, long[] Values);

    /// <summary>The rows, each stat's columns first.</summary>
    public IReadOnlyList<Row> Rows => _rows;

    /// <summary>
    /// A sim whose passes split from <paramref name="rowsPerWorker"/> rows a worker, so a game's tests split a small
    /// world, with <paramref name="pathWorkers"/> path workers (decision 415).
    /// </summary>
    public static Sim NewSplit(
        ulong seed,
        GameData data,
        SimStart start,
        int threads,
        int rowsPerWorker,
        int pathWorkers = Sim.DefaultPathWorkers
    ) => new(seed, data, start, threads, rowsPerWorker, pathWorkers);

    /// <summary>
    /// A load whose passes split from <paramref name="rowsPerWorker"/> rows a worker, so a game's tests split a small
    /// world's load and ticks, with <paramref name="pathWorkers"/> path workers.
    /// </summary>
    public static SimLoad LoadSplit(
        string path,
        GameData data,
        Action<Sim> addSystems,
        int threads,
        int rowsPerWorker,
        int pathWorkers = Sim.DefaultPathWorkers
    ) => Sim.Load(path, data, SaveCheck.Strict, addSystems, threads, rowsPerWorker, pathWorkers);

    /// <summary>The sim's maps (decision 429), in the order its systems made them: a game's test searches the route its walk pulls straight.</summary>
    public static IReadOnlyList<Map> Maps(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Maps;
    }

    /// <summary>How many of the sim's passes split over its workers so far: a game's test sees a split happen.</summary>
    public static long SplitPasses(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Workers.SplitPasses;
    }

    /// <summary>
    /// Makes each of the sim's path workers hold the request it took, unsearched, until a tick waits for the workers
    /// (decision 415), so an answer a worker has is surely not ready when it's due: a game's test sees its ticks wait,
    /// and give the same. Before the sim's first order. Nothing for a sim no system searches paths in.
    /// </summary>
    public static void HoldPathWorkers(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.Searches?.HoldWorkers();
    }

    /// <summary>
    /// How many searches the sim's path workers ran so far, its own thread's not counted, and how many times a tick
    /// waited for one still running (decision 415): a game's test sees the workers search, and a tick wait.
    /// </summary>
    public static (long ByWorkers, long Waits) PathSearches(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Searches is { } searches ? (searches.SearchedByWorkers, searches.Waits) : (0, 0);
    }

    /// <summary>
    /// How many edits the sim's path searches made of its maps so far, and how many requests those edits found asked
    /// and not yet searched, and searched themselves on the map as it was (decision 432): a game's test sees an edit
    /// take its turn among the searches.
    /// </summary>
    public static (long Edits, long SearchedBefore) MapEdits(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Searches is { } searches ? (searches.Edits, searches.SearchedBeforeEdits) : (0, 0);
    }

#if LOUM_NAMES
    /// <summary>
    /// How many Dev checks of a map edit ran to their end so far (decision 430): a game's test sees one run once the
    /// sim turned them on, and none otherwise.
    /// </summary>
    public static long MapEditChecks(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Searches?.Checked ?? 0;
    }
#endif

    /// <summary>
    /// How many answers the sim's path searches gave for a request never asked, searched on the sim's thread as they
    /// were taken (#119): what a load's first tick does for each unit whose answer is due on it, and nothing else
    /// should. A game's test asserts 0, or that many after a load's first tick.
    /// </summary>
    public static long UnaskedAnswers(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Searches?.UnaskedAnswers ?? 0;
    }

    /// <summary>
    /// Waits until one of the sim's path workers has taken a request, <paramref name="timeout"/> at most: true when
    /// one has. A game's test of a tick that waits (decision 415), its workers held by
    /// <see cref="HoldPathWorkers"/>, is then sure a worker holds a search a tick will wait for. Between two ticks, so
    /// the sim's thread searches nothing.
    /// </summary>
    public static bool PathWorkerSearching(Sim sim, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(sim);
        return sim.Searches is { } searches && SpinWait.SpinUntil(() => searches.Searching > 0, timeout);
    }

    /// <summary>The sim's rebuild (decision 382), for a game's tests, which see only Loum's public side.</summary>
    public static void Rebuild(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        sim.Rebuild();
    }

    /// <summary>Reads every column of Loum's in <paramref name="sim"/>, between two ticks.</summary>
    /// <param name="sim">The sim.</param>
    /// <param name="spent">
    /// True to clear what a sim's first composition rewrites and its next tick spends: what its
    /// types pass down reads as flipped, and their sums as changed this tick.
    /// </param>
    public static SimColumns Of(Sim sim, bool spent = false)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var columns = new SimColumns();
        var world = sim.World;
        foreach (var stat in StatsOf(sim))
        {
            columns.Ints<StatValue>(sim, stat);
            columns.Ints<StatAcc>(sim, stat);
            columns.Ints<StatEvery>(sim, stat);
            columns.Ints<StatQ>(sim, stat);
            columns.Ints<StatR>(sim, stat);
            columns.Ints<StatMin>(sim, stat);
            columns.Ints<StatMax>(sim, stat);
            columns.Ints<StatFlat>(sim, stat);
            columns.Ints<StatPercent>(sim, stat);
            columns.Own(sim, stat);
        }
        var units = Entities(world, sim.Content.Bits.Own);
        var companions = Entities(world, sim.Content.Companions.Live);
        foreach (var unit in units)
        {
            if (world.Has<SimId>(unit))
                columns.Add("SimId", unit, default, false, world.Get<SimId>(unit).Value);
            if (world.Has<StatsDirty>(unit))
                columns.Add("StatsDirty", unit, default, false, world.Get<StatsDirty>(unit).Value ? 1 : 0);
        }
        foreach (var gauge in sim.Content.GaugeInfos)
        {
            foreach (var entity in units.AsValueEnumerable().Concat(companions))
            {
                if (world.Has<GaugeZone>(entity, gauge.Gauge))
                {
                    columns.Add(
                        "GaugeZone",
                        entity,
                        gauge.Gauge,
                        false,
                        world.Get<GaugeZone>(entity, gauge.Gauge).Index
                    );
                }
                if (!world.Has<TemplateAverage>(entity, gauge.Gauge))
                    continue;
                var average = world.Get<TemplateAverage>(entity, gauge.Gauge);
                columns.Add(
                    "TemplateAverage",
                    entity,
                    gauge.Gauge,
                    false,
                    average.Zone.Index,
                    average.Value,
                    average.Count
                );
            }
        }
        foreach (var source in (sim.Content.Hooks?.SourcesOf ?? []).AsValueEnumerable().SelectMany(static s => s))
        {
            foreach (var entity in units.AsValueEnumerable().Concat(companions))
            {
                if (world.Has<Stacks>(entity, source))
                    columns.Add("Stacks", entity, source, false, world.Get<Stacks>(entity, source).Count);
            }
        }
        foreach (var (name, words) in UnitWords(sim))
            columns.Words(world, name, units, words);
        foreach (var (name, words) in CompanionWords(sim))
            columns.Words(world, name, companions, words);
        if (spent)
            columns.ClearSpent(sim);
        return columns;
    }

    /// <summary>Zeroes every derived column of Loum's, as a load finds them gone.</summary>
    /// <exception cref="InvalidOperationException">A column marked derived that this doesn't know: add it here.</exception>
    public static void ZeroDerived(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var world = sim.World;
        var zeroed = Of(sim);
        foreach (var row in zeroed.Rows)
        {
            if (!row.Derived)
                continue;
            switch (row.Column)
            {
                case nameof(StatQ):
                    world.Set(row.Entity, row.Target, default(StatQ));
                    break;
                case nameof(StatR):
                    world.Set(row.Entity, row.Target, default(StatR));
                    break;
                case nameof(StatMin):
                    world.Set(row.Entity, row.Target, default(StatMin));
                    break;
                case nameof(StatMax):
                    world.Set(row.Entity, row.Target, default(StatMax));
                    break;
                case nameof(StatFlat):
                    world.Set(row.Entity, row.Target, default(StatFlat));
                    break;
                case nameof(StatPercent):
                    world.Set(row.Entity, row.Target, default(StatPercent));
                    break;
                case nameof(OwnMods):
                    world.Set(row.Entity, row.Target, default(OwnMods));
                    break;
                default:
                    throw new InvalidOperationException($"{row.Column} is derived: zero it here too.");
            }
        }
    }

    /// <summary>
    /// Writes every saved column of Loum's read here into <paramref name="sim"/>, made from the same start
    /// and data of the same shape, its entities the same: what a load copies, without a file.
    /// </summary>
    public void CopySavedTo(Sim sim)
    {
        ArgumentNullException.ThrowIfNull(sim);
        var world = sim.World;
        var words = new Dictionary<string, WordsComponent>();
        foreach (var (name, component) in UnitWords(sim).AsValueEnumerable().Concat(CompanionWords(sim)))
            words[name] = component;
        foreach (var row in _rows)
        {
            if (row.Derived)
                continue;
            switch (row.Column)
            {
                case nameof(SimId):
                    break; // the same start gave them
                case nameof(StatValue):
                    world.Set(row.Entity, row.Target, new StatValue { Value = (int)row.Values[0] });
                    break;
                case nameof(StatAcc):
                    world.Set(row.Entity, row.Target, new StatAcc { Value = (int)row.Values[0] });
                    break;
                case nameof(StatEvery):
                    world.Set(row.Entity, row.Target, new StatEvery { Value = (int)row.Values[0] });
                    break;
                case nameof(StatsDirty):
                    world.Set(row.Entity, new StatsDirty { Value = row.Values[0] != 0 });
                    break;
                case nameof(GaugeZone):
                    world.Set(row.Entity, row.Target, new GaugeZone((int)row.Values[0]));
                    break;
                case nameof(TemplateAverage):
                    world.Set(
                        row.Entity,
                        row.Target,
                        new TemplateAverage((int)row.Values[0], (int)row.Values[1], (int)row.Values[2])
                    );
                    break;
                case nameof(Stacks):
                    world.Set(row.Entity, row.Target, new Stacks { Count = (int)row.Values[0] });
                    break;
                default:
                    world.SetWords(
                        row.Entity,
                        words[row.Column],
                        [.. row.Values.AsValueEnumerable().Select(static v => unchecked((ulong)v))]
                    );
                    break;
            }
        }
    }

    /// <summary>The first differences from <paramref name="expected"/>, each a line; none when equal.</summary>
    /// <param name="expected">What's compared with.</param>
    /// <param name="except">A column left out, null for none.</param>
    public IReadOnlyList<string> Differences(SimColumns expected, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(expected);
        const int shown = 12;
        var lines = new List<string>();
        foreach (var row in expected._rows)
        {
            if (lines.Count == shown)
                break;
            if (row.Column == except)
                continue;
            var key = (row.Column, row.Entity, row.Target);
            if (!_values.TryGetValue(key, out var values))
                lines.Add($"{Name(row)}: gone, was {Text(row.Values)}");
            else if (!values.AsSpan().SequenceEqual(row.Values))
                lines.Add($"{Name(row)}: {Text(values)}, was {Text(row.Values)}");
        }
        if (lines.Count < shown && _rows.Count != expected._rows.Count)
            lines.Add($"{_rows.Count} rows, was {expected._rows.Count}");
        return lines;
    }

    /// <summary>What a row holds.</summary>
    /// <exception cref="ArgumentException">No such row.</exception>
    public long[] Value(string column, Entity entity, Entity target = default) =>
        _values.TryGetValue((column, entity, target), out var values)
            ? values
            : throw new ArgumentException(
                $"No {column} row of {entity.Id} on {target.Id}: is it a derived column of a stat its companion doesn't hold? Those are left out.",
                nameof(column)
            );

    /// <summary>Throws, failing the test, with the first differences from <paramref name="expected"/>.</summary>
    /// <param name="expected">What's compared with.</param>
    /// <param name="when">Says when, in the failure.</param>
    /// <param name="except">A column left out, null for none.</param>
    /// <exception cref="InvalidOperationException">They differ.</exception>
    public void RequireSame(SimColumns expected, string when, string? except = null)
    {
        var differences = Differences(expected, except);
        if (differences.Count > 0)
            throw new InvalidOperationException($"{when}:\n{differences.AsValueEnumerable().JoinToString("\n")}");
    }

    private static string Name(Row row) => $"{row.Column} of {row.Entity.Id} on {row.Target.Id}";

    private static string Text(long[] values) => $"[{values.AsValueEnumerable().JoinToString(", ")}]";

    private void Add(string column, Entity entity, Entity target, bool derived, params long[] values)
    {
        _rows.Add(new Row(column, entity, target, derived, values));
        _values.Add((column, entity, target), values);
    }

    // Every stat with columns: the data's, and those a type holds as a game's trait.
    private static List<Entity> StatsOf(Sim sim)
    {
        var stats = new List<Entity>(sim.Content.StatKeys);
        foreach (var own in sim.Content.TypeStats?.Stats ?? [])
        {
            if (!stats.Contains(own.Stat))
                stats.Add(own.Stat);
        }
        return stats;
    }

    // The stat column T of every entity holding the stat.
    private void Ints<T>(Sim sim, Entity stat)
        where T : unmanaged, IStatColumn
    {
        var world = sim.World;
        var derived = world.KindOf<T>() == ComponentKind.Derived;
        var read = new List<(Entity Entity, int Value)>();
        using (var query = world.Query().With<T>(stat, Access.Read).Build())
        {
            foreach (var chunk in query)
            {
                var values = chunk.Ints<T>(0);
                var entities = chunk.Entities;
                for (var i = 0; i < values.Length; i++)
                    read.Add((entities[i], values[i]));
            }
        }
        foreach (var (entity, value) in read)
        {
            if (!derived || !Sleeps(sim, entity, stat))
                Add(typeof(T).Name, entity, stat, derived, value);
        }
    }

    /// <summary>True for a companion's stat gained in play and not held now: its derived columns are stale, read by nothing.</summary>
    internal static bool Sleeps(Sim sim, Entity entity, Entity stat)
    {
        if (sim.Content.TypeStats is not { } types)
            return false;
        foreach (var own in types.Stats)
        {
            if (own.Stat != stat || own.Held < 0 || types.Companions[own.Companion] != entity)
                continue;
            var live = new ulong[sim.Content.Companions.Live.Words];
            sim.World.GetWords(entity, sim.Content.Companions.Live, live);
            return !TraitBits.Test(live, own.Held);
        }
        return false;
    }

    private void Own(Sim sim, Entity stat)
    {
        var world = sim.World;
        var derived = world.KindOf<OwnMods>() == ComponentKind.Derived;
        var read = new List<(Entity Entity, OwnMods Mods)>();
        using (var query = world.Query().With<OwnMods>(stat, Access.Read).Build())
        {
            foreach (var chunk in query)
            {
                var mods = chunk.Field<OwnMods>(0);
                var entities = chunk.Entities;
                for (var i = 0; i < mods.Length; i++)
                    read.Add((entities[i], mods[i]));
            }
        }
        foreach (var (entity, mods) in read)
        {
            Add(
                nameof(OwnMods),
                entity,
                stat,
                derived,
                mods.ValueFlat,
                mods.ValuePercent,
                mods.DecayFlat,
                mods.DecayPercent,
                mods.MinFlat,
                mods.MinPercent,
                mods.MaxFlat,
                mods.MaxPercent
            );
        }
    }

    // Every entity holding the words, prefabs left out.
    private static List<Entity> Entities(World world, WordsComponent words)
    {
        var entities = new List<Entity>();
        using var query = world.Query().With(words, Access.Read).Build();
        foreach (var chunk in query)
            entities.AddRange(chunk.Entities.ToArray());
        return entities;
    }

    private static List<(string Name, WordsComponent Words)> UnitWords(Sim sim)
    {
        var bits = sim.Content.Bits;
        List<(string, WordsComponent)> words =
        [
            ("Traits", bits.Own),
            ("SeenTraits", bits.Seen),
            ("WhileHolds", bits.Holds),
            ("EffectTraits", bits.Effects),
        ];
        if (bits.Started is { } started)
            words.Add(("StartedStats", started));
        return words;
    }

    private static List<(string Name, WordsComponent Words)> CompanionWords(Sim sim)
    {
        var companions = sim.Content.Companions;
        return
        [
            ("LiveTraits", companions.Live),
            ("TemplateView", companions.View),
            ("TypeHolds", companions.Holds),
            ("PassedTraits", companions.Passed),
            ("PassedMods", companions.PassedMods),
            ("TypeThresholds", companions.Thresholds),
            ("TypeEffectTraits", companions.Effects),
            ("RemovedTraits", companions.Removed),
        ];
    }

    private void Words(World world, string name, List<Entity> entities, WordsComponent component)
    {
        var words = new ulong[component.Words];
        foreach (var entity in entities)
        {
            if (!world.HasWords(entity, component))
                continue;
            world.GetWords(entity, component, words);
            Add(name, entity, default, false, [.. words.AsValueEnumerable().Select(static w => unchecked((long)w))]);
        }
    }

    private void ClearSpent(Sim sim)
    {
        var own = sim.Content.Bits.Own.Words;
        foreach (var row in _rows)
        {
            if (row.Column == "PassedTraits")
                row.Values.AsSpan(own, own).Clear();
            else if (row.Column == "PassedMods")
                row.Values[^1] = 0;
        }
    }
}
