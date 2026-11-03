using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The data, built into a sim's world (decisions 69 and 104): one prefab per entry, <c>IsA</c> the
/// prefab of its <c>is</c>; one entity per key of each keyed word (<c>hunger</c>); each word's
/// <c>Bake</c> run on the prefab of the entry it's on. Built once, when the sim is made.
/// </summary>
internal sealed class SimContent
{
    private readonly GameData _data;
    private readonly Dictionary<Type, SectionTable> _tables;
    private readonly Dictionary<Type, Entity[]> _prefabs = [];
    private readonly Dictionary<Type, Entity[]> _keys = [];
    private GaugeInfo[]? _gauges; // null until every gauge's entity is made: then each prefab baked gets its zones
    private readonly Dictionary<(Entity Prefab, Entity Stat), StatMods> _ownMods = []; // looked up only (D2)
    private readonly Dictionary<Entity, Entity> _bases = []; // each prefab's `is`, None at the top; looked up only
    private readonly Dictionary<Entity, (Type Section, int Index)> _entries = []; // each prefab's entry; looked up only

    private SimContent(GameData data)
    {
        _data = data;
        _tables = data.Tables.AsValueEnumerable().ToDictionary(static table => table.Shape.Type);
    }

    /// <summary>
    /// Builds the prefabs and the keys' entities into <paramref name="world"/>, whose components are
    /// registered. A prefab is baked before any prefab derives from it: a prefab's list of
    /// per-unit components is fixed once one derives from it (decision 45).
    /// </summary>
    public static SimContent Build(World world, GameData data)
    {
        var content = new SimContent(data);
        foreach (var word in data.Words)
        {
            if (word.KeyedBy is null)
                continue;
            var keys = new Entity[data.KeyCount(word)];
            for (var i = 0; i < keys.Length; i++)
                keys[i] = world.CreateEntity();
            content._keys.Add(word.Type, keys);
        }
        foreach (var table in data.Tables)
        {
            if (!table.Shape.Single && table.Shape.Type != typeof(TraitEntry)) // a named trait has no prefab (decision 165)
                content._prefabs.Add(table.Shape.Type, new Entity[table.Keys.Count]);
        }

        var bake = new WordBake(world);
        content._gauges = content.Gauges(world, bake);
        foreach (var table in data.Tables)
        {
            // A named trait is a bundle of words its includers bake (decision 165): no prefab of its own.
            if (table.Shape.Type == typeof(TraitEntry))
                continue;
            for (var i = 0; i < table.Keys.Count && !table.Shape.Single; i++)
                content.Prefab(world, bake, table.Shape.Type, i);
        }

        content.StatKeys = bake.StatKeys;
        // A gauge's stat that no Bake gave with SetStat would never have a unit: said now, not as an empty gauge.
        for (var i = 0; i < content.GaugeInfos.Count; i++)
        {
            var stat = content.GaugeInfos[i].Stat;
            if (!stat.IsNone && !bake.StatKeys.AsValueEnumerable().Contains(stat))
            {
                throw new InvalidOperationException(
                    $"`{data.Entry(data.Ids<GaugeEntry>()[i]).Stat}` is a stat, but no Bake gives it with SetStat: its gauge would never have a unit."
                );
            }
        }

        return content;
    }

    /// <summary>
    /// What a gauge is in the sim (decisions 159 and 174): its entity, the target of its
    /// <see cref="GaugeZone"/> pairs; its stat's key entity (None for a stat of a word not
    /// implemented yet: the gauge is left out, decision 169); each zone's lower bound and the
    /// margin, in sim units: its ordered thresholds (decision 198); and the number in
    /// <see cref="Whiles"/> of the <c>while</c> each zone is lowered into, which holds its grants.
    /// </summary>
    internal sealed record GaugeInfo(Entity Gauge, Entity Stat, int[] Bounds, int Margin, int[] Whiles);

    /// <summary>
    /// Every <c>while</c> of the data, numbered (decision 199): each gauge's zones in c1a, their
    /// grants its trait's modifiers summed per stat, includes expanded, those on a word not
    /// implemented yet left out (decision 169).
    /// </summary>
    public WhileRegistry Whiles { get; } = new();

    /// <summary>
    /// The modifiers on <paramref name="stat"/> of <paramref name="prefab"/> and every prefab above it,
    /// summed (decision 153): three lookups for a unit type, its faction and its family.
    /// </summary>
    internal StatMods ChainMods(Entity prefab, Entity stat)
    {
        var sum = default(StatMods);
        for (var at = prefab; !at.IsNone; at = _bases.GetValueOrDefault(at))
            sum += _ownMods.GetValueOrDefault((at, stat));
        return sum;
    }

    /// <summary>The data's gauges, in its order: what Loum's threshold pass runs (decisions 159 and 174).</summary>
    public IReadOnlyList<GaugeInfo> GaugeInfos => _gauges ?? [];

    // Every gauge's entity first, before any prefab with a stat is baked: a prefab's per-unit
    // components are fixed once one derives from it (decision 45), so its zones go on as it's baked.
    private GaugeInfo[] Gauges(World world, WordBake bake)
    {
        var ids = _data.Ids<GaugeEntry>();
        var gauges = new GaugeInfo[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            ref readonly var entry = ref _data.Entry(ids[i]);
            var stat = entry.Stat;
            var bounds = new int[entry.Zones.Count];
            for (var zone = 0; zone < bounds.Length; zone++)
                bounds[zone] = (int)entry.Zones.Items[zone].Value; // a % stat's basis points: within an int
            // Each zone lowered into the `while` holding its trait (decision 198).
            var whiles = new int[bounds.Length];
            for (var zone = 0; zone < bounds.Length; zone++)
                whiles[zone] = Whiles.AddZone(i, zone, Grants(_data.ZoneTrait(ids[i], zone)));
            gauges[i] = new GaugeInfo(
                Prefab(world, bake, typeof(GaugeEntry), i),
                stat.Shape is { } word ? _keys[word.Type][stat.Index] : Entity.None, // None: a word not implemented yet (decision 169)
                bounds,
                (int)(entry.Margin ?? 0),
                whiles
            );
        }

        return gauges;
    }

    /// <summary>
    /// A unit's traits (decision 178): its entry's tree (decision 166), then the trait of each
    /// <c>while</c> that holds on it, by number (decision 199): in c1a, each zone it's in (decision
    /// 180), its source the zone.
    /// </summary>
    /// <exception cref="ArgumentException">The entity isn't alive, or is neither an entry's prefab nor spawned from one.</exception>
    public IReadOnlyList<TraitLine> TraitsOf(World world, Entity entity)
    {
        if (
            !world.IsAlive(entity)
            || !world.Has<OwnPrefab>(entity)
            || !_entries.TryGetValue(world.Get<OwnPrefab>(entity).Prefab, out var entry)
        )
        {
            throw new ArgumentException(
                "The entity is neither an entry's prefab nor spawned from one in this sim: take a unit from a query or an event.",
                nameof(entity)
            );
        }
        var lines = new List<TraitLine>(_data.TraitTree(entry.Section, entry.Index));
        // A zone's `while` holds while the unit is in it: each gauge's zone index says which
        // (decision 198), read once a gauge.
        for (var g = 0; g < GaugeInfos.Count; g++)
        {
            var gauge = GaugeInfos[g];
            if (!world.Has<GaugeZone>(entity, gauge.Gauge))
                continue; // a gauge on a word not implemented yet included: no unit has its zone (decision 169)
            var zone = world.Get<GaugeZone>(entity, gauge.Gauge).Index;
            if (zone < 0)
                continue; // none before its first tick (decision 161)
            var held = Whiles.All[gauge.Whiles[zone]];
            lines.Add(_data.ZoneLine(held.Gauge, held.Zone));
        }

        return lines;
    }

    // A zone's trait's modifiers, summed per stat in the order each stat first comes (decision 175).
    private (Entity Stat, StatMods Mods)[] Grants(Id<TraitEntry> trait)
    {
        var sums = new List<(Entity Stat, StatMods Mods)>();
        foreach (var modifier in _data.TraitsOf(typeof(TraitEntry), trait.Index)?.Modifiers ?? [])
        {
            if (modifier.Stat.Shape is not { } word)
                continue; // a word not implemented yet: new, left out (decision 169)
            var stat = _keys[word.Type][modifier.Stat.Index];
            var at = sums.FindIndex(s => s.Stat == stat);
            if (at < 0)
                sums.Add((stat, default(StatMods).With(modifier)));
            else
                sums[at] = (stat, sums[at].Mods.With(modifier));
        }

        return [.. sums];
    }

    /// <summary>The key of every stat the data gives (<c>hunger</c>, <c>sleep</c>), in bake order: what Loum's stat systems iterate.</summary>
    public IReadOnlyList<Entity> StatKeys { get; private set; } = [];

    /// <summary>The prefab of an entry, made (with its base first) and baked the first time it's asked for.</summary>
    private Entity Prefab(World world, WordBake bake, Type section, int index)
    {
        var prefabs = _prefabs[section];
        if (!prefabs[index].IsNone)
            return prefabs[index];
        // The data has no `is` cycle (reported as an error at load), so this ends.
        var @base = _data.TryBase(section, index, out var at) ? Prefab(world, bake, at.Section, at.Index) : Entity.None;
        var table = _tables[section];
        var prefab = world.CreatePrefab(Name(table.Shape.Key, table.Keys[index]), @base);
        _bases[prefab] = @base;
        _entries[prefab] = (section, index);
        world.Set(prefab, new OwnPrefab(prefab));
        if (_data.TraitsOf(section, index) is { } traits)
        {
            bake.Target(prefab);
            foreach (var word in _data.Words)
                word.Bake(traits, bake, _keys.TryGetValue(word.Type, out var keys) ? keys : []);
            // This prefab's own modifiers (decision 153); those on a word not implemented yet are new, left out (decision 169).
            foreach (var modifier in traits.Modifiers)
            {
                if (modifier.Stat.Shape is not { } word)
                    continue;
                var stat = _keys[word.Type][modifier.Stat.Index];
                _ownMods[(prefab, stat)] = _ownMods.GetValueOrDefault((prefab, stat)).With(modifier);
            }
        }
        // Decision 161: a prefab with a gauge's stat, its own or inherited, starts each unit at no zone.
        foreach (var gauge in _gauges ?? [])
        {
            if (!gauge.Stat.IsNone && world.Has<StatValue>(prefab, gauge.Stat))
                world.Set(prefab, gauge.Gauge, GaugeZone.None);
        }
        return prefabs[index] = prefab;
    }

    /// <summary>Checks that every spawn of <paramref name="start"/> names an entry of <paramref name="data"/>: before any world exists.</summary>
    /// <exception cref="ArgumentException">A spawn names an entry from another load of the data (decision 112).</exception>
    public static void Check(GameData data, SimStart start)
    {
        foreach (var spawn in start.Spawns)
        {
            if (!data.Owns(spawn.Section, spawn.Index, spawn.Id))
            {
                throw new ArgumentException(
                    $"The start names a `{spawn.SectionKey}` entry from another load of the data: build the start from the data the sim is made with.",
                    nameof(start)
                );
            }
        }
    }

    /// <summary>
    /// Spawns <paramref name="start"/>'s instances, checked by <see cref="Check"/>, in its order
    /// (decision 73), each with its <see cref="SimId"/>, counted on from <paramref name="next"/>
    /// (decisions 139 and 140).
    /// </summary>
    /// <returns>The next <see cref="SimId"/> to give.</returns>
    public long Spawn(World world, SimStart start, long next)
    {
        // The new entities aren't kept: one buffer, reused batch after batch, however many units.
        var size = Math.Min(SpawnBatch, MaxCount(start));
        var buffer = new Entity[size];
        var ids = new SimId[size];
        foreach (var spawn in start.Spawns)
        {
            for (var left = spawn.Count; left > 0; left -= SpawnBatch)
            {
                var count = Math.Min(left, SpawnBatch);
                for (var i = 0; i < count; i++)
                    ids[i] = new SimId(next + i);
                world.Spawn(_prefabs[spawn.Section][spawn.Index], buffer.AsSpan(0, count), ids.AsSpan(0, count));
                next += count;
            }
        }
        return next;
    }

    private const int SpawnBatch = 4_096;

    private static int MaxCount(SimStart start)
    {
        var max = 0;
        foreach (var spawn in start.Spawns)
            max = Math.Max(max, spawn.Count);
        return max;
    }

    /// <summary>The prefab an entry was built into.</summary>
    /// <exception cref="InvalidOperationException">The id comes from another load of the data.</exception>
    public Entity PrefabOf<T>(Id<T> id)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_data.Owns(typeof(T), id.Index, id))
        {
            throw new InvalidOperationException(
                $"This id of `{T.Shape.Key}` comes from another load of the data: take ids from the data the sim is made with."
            );
        }

        if (typeof(T) == typeof(TraitEntry))
        {
            throw new InvalidOperationException(
                "A named trait is a bundle of words baked into what includes it (decision 165): it has no entity."
            );
        }

        return _prefabs.TryGetValue(typeof(T), out var prefabs)
            ? prefabs[id.Index]
            : throw new InvalidOperationException($"`{T.Shape.Key}` is a one-block section: it has no prefab.");
    }

    /// <summary>The entity of a keyed word's key (<c>hunger</c>), the target of its pairs.</summary>
    /// <exception cref="InvalidOperationException">The key comes from another load of the data.</exception>
    // A key exists only for a keyed word the data was loaded with (Own refuses the rest), and every
    // such word has its entities: the lookup can't miss.
    public Entity KeyOf<T>(WordKey<T> key)
        where T : struct, IWordData<T> => _keys[typeof(T)][_data.Own(key)];

    // Flecs names are a debugging aid (dev builds only): `units::goblin` when the id is a plain
    // Flecs segment (name characters only, and not `_` or `this`, Flecs' "any" and "this"),
    // anonymous otherwise, so an unusual id never fails a build, in any configuration.
    internal static string Name(string section, string key)
    {
        // A gauge's key, `needs.hunger`, is one name too (decision 174): `gauges::needs::hunger`.
        var path = $"{section}::{key.Replace(".", "::", StringComparison.Ordinal)}";
        return path.Split("::").AsValueEnumerable().All(IsPlainSegment) ? path : "";
    }

    // The native side's rule for one segment of a path (is_plain_segment in loum_ecs.cpp).
    private static bool IsPlainSegment(string segment) =>
        segment.Length > 0
        && segment is not ("_" or "this")
        && segment.AsValueEnumerable().All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
