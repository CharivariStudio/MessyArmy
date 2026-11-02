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
            if (!table.Shape.Single)
                content._prefabs.Add(table.Shape.Type, new Entity[table.Keys.Count]);
        }

        var bake = new WordBake(world);
        foreach (var table in data.Tables)
        {
            for (var i = 0; i < table.Keys.Count && !table.Shape.Single; i++)
                content.Prefab(world, bake, table.Shape.Type, i);
        }

        content.StatKeys = bake.StatKeys;
        return content;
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
        if (_data.TraitsOf(section, index) is { } traits)
        {
            bake.Target(prefab);
            foreach (var word in _data.Words)
                word.Bake(traits, bake, _keys.TryGetValue(word.Type, out var keys) ? keys : []);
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
    private static string Name(string section, string key) =>
        IsPlainSegment(section) && IsPlainSegment(key) ? $"{section}::{key}" : "";

    // The native side's rule for one segment of a path (is_plain_segment in loum_ecs.cpp).
    private static bool IsPlainSegment(string segment) =>
        segment.Length > 0
        && segment is not ("_" or "this")
        && segment.AsValueEnumerable().All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
