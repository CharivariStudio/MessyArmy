using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// What a trait's <c>Bake</c> writes with (decision 104): components on the prefab of the entry the
/// trait is on, and nothing else, so game code never holds the world. Open only during the
/// <c>Bake</c> call it's handed to.
/// </summary>
/// <example>
/// <code>
/// private static void Bake(in MobileData mobile, TraitBake bake) =>
///     bake.Set(new Speed { Value = mobile.Speed }); // [State]: each unit its own copy
/// </code>
/// </example>
public sealed class TraitBake
{
    private readonly World _world;
    private Entity _prefab;
    private Entity _key;
    private bool _open;
    private readonly List<Entity> _statKeys = []; // in the order the bake first met them

    // Decision 508: by prefab (or type's companion), which trait owns each component it holds, by its key for a keyed
    // trait's pair. A child type's starts as a copy of its base's, so along an `is` chain the same trait may set a
    // component again and another trait may not. Looked up only (D2); kept while the sim is built, never in a tick.
    private readonly Dictionary<Entity, Dictionary<(Type Component, Entity Key), string>> _owners = [];
    private Dictionary<(Type Component, Entity Key), string> _setBy = []; // the target's, one of `_owners`
    private string _trait = ""; // the key of the trait whose Bake runs
    private List<(Entity Key, Limits Limits, int Held)>? _typeStats; // set while writing to a type's companion

    internal TraitBake(World world, GameData data)
    {
        _world = world;
        Data = data;
    }

    /// <summary>
    /// The data being baked, to read what the trait's own fields name elsewhere in it: a kind of movement among
    /// those the terrains list (decision 425). Read only: a <c>Bake</c> writes with <see cref="Set{T}"/> alone.
    /// </summary>
    public GameData Data { get; }

    /// <summary>
    /// Sets <paramref name="value"/> on the prefab. For a keyed trait it's the pair with the key's
    /// entity, <c>(Speed, fast)</c>. The component's mark decides the rest (decision 42): each
    /// unit gets its own copy of a <c>[State]</c>, <c>[Derived]</c> or <c>[Fixed]</c>, and reads a <c>[SharedFixed]</c>
    /// or <c>[SharedState]</c> from the prefab.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Used outside its <c>Bake</c> call, or <typeparamref name="T"/> is a tag, or isn't registered, or another trait
    /// owns <typeparamref name="T"/> (its pair with this key, for a keyed trait) on this prefab or along its <c>is</c>
    /// chain (decision 508).
    /// </exception>
    public void Set<T>(in T value)
        where T : unmanaged
    {
        if (!_open)
        {
            throw new InvalidOperationException(
                "A TraitBake writes only during the Bake call it's handed to: keep no reference to it."
            );
        }

        if (typeof(T) == typeof(Limits))
        {
            throw new InvalidOperationException(
                "Limits are a stat's base: set the stat with SetStat, which gives it its value and columns too."
            );
        }

        if (_world.KindOf<T>() == ComponentKind.Tag)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is a [Tag], with no value: a Bake sets components holding data."
            );
        }

        // Decision 508: one trait bakes a component on a prefab. Another's would overwrite it, the last baked winning.
        if (_setBy.TryGetValue((typeof(T), _key), out var other) && other != _trait)
        {
            throw new InvalidOperationException(
                $"`{other}` and `{_trait}` both bake {typeof(T).Name} on one prefab or along its `is` chain, and the last baked would win: one trait owns a component (decision 508), so bake it in one of them alone."
            );
        }
        _setBy[(typeof(T), _key)] = _trait;

        if (_key.IsNone)
            _world.Set(_prefab, value);
        else
            _world.Set(_prefab, _key, value);
    }

    /// <summary>
    /// Gives the prefab's units a stat (decisions 145 and 150): the pair with the key's entity,
    /// <c>(hunger)</c>, starting at <paramref name="start"/>, within <paramref name="limits"/> and
    /// decaying by its rate. Each unit gets its own value; the stats system computes its effective
    /// limits and rate, modifiers included, before its first decay, whatever spawned it (decision
    /// 146). Loum's own: <see cref="StatData"/> bakes each stat a named trait declares with it (decision 304);
    /// a trait's stats come with their first user (decision 296).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Used outside its <c>Bake</c> call or by a trait without a key (a stat is a pair, so the
    /// systems see every stat alike), or <paramref name="limits"/> cross, or its decay's period is
    /// under one tick, or a number is past <see cref="Limits.Bound"/> (decision 151).
    /// </exception>
    internal void SetStat(long start, in Limits limits)
    {
        if (!_open)
        {
            throw new InvalidOperationException(
                "A TraitBake writes only during the Bake call it's handed to: keep no reference to it."
            );
        }

        if (_key.IsNone)
        {
            throw new InvalidOperationException(
                "A stat is set by a keyed trait ([TraitData(KeyedBy = ...)]): it's the pair with its key, as (hunger)."
            );
        }

        if (_typeStats is { } typeStats)
        {
            // Decision 334: on a type's companion, its own stat, held from load; its base kept by
            // the type-stats pass. Set again by a nearer block: that one's, in its first place.
            StatColumns.SetOwn(_world, _prefab, _key, start, limits);
            var key = _key;
            var at = typeStats.FindIndex(s => s.Key == key);
            if (at < 0)
                typeStats.Add((_key, limits, -1));
            else
                typeStats[at] = (_key, limits, -1);
            return;
        }
        StatColumns.Set(_world, _prefab, _key, start, limits);
        if (!_statKeys.Contains(_key))
            _statKeys.Add(_key);
    }

    /// <summary>The key of every stat set so far, in the order first set: one query each for Loum's stat systems.</summary>
    internal IReadOnlyList<Entity> StatKeys => _statKeys;

    /// <summary>Runs one <c>Bake</c> on the prefab given to <see cref="Target"/>, with <paramref name="key"/>'s entity for a keyed trait.</summary>
    internal void Run<T>(TraitBaker<T> baker, in T data, Entity key)
        where T : struct, ITraitData<T>
    {
        _key = key;
        _trait = T.Shape.Key;
        _open = true;
        try
        {
            baker(in data, this);
        }
        finally
        {
            _open = false;
        }
    }

    /// <summary>
    /// Makes <paramref name="prefab"/> the one the next <see cref="Run{T}"/> calls write to. The first time, its owners
    /// of components (decision 508) start as its <paramref name="base"/>'s, which was targeted before it; targeted
    /// again, it keeps its own.
    /// </summary>
    internal void Target(Entity prefab, Entity @base = default)
    {
        _prefab = prefab;
        _typeStats = null;
        _setBy = OwnersOf(prefab, @base);
    }

    // The owners of `target`'s components, made the first time it's targeted: a copy of `base`'s, or none.
    private Dictionary<(Type Component, Entity Key), string> OwnersOf(Entity target, Entity @base)
    {
        if (_owners.TryGetValue(target, out var owners))
            return owners;
        owners = !@base.IsNone && _owners.TryGetValue(@base, out var inherited) ? new(inherited) : [];
        _owners[target] = owners;
        return owners;
    }

    /// <summary>
    /// Makes a type's <paramref name="companion"/> the one the next <see cref="Run{T}"/> calls write
    /// to (decision 289): each stat set there its own (decision 334), held from load, its key and
    /// base added to <paramref name="stats"/> in the order first set.
    /// </summary>
    internal void TargetType(Entity companion, List<(Entity Key, Limits Limits, int Held)> stats)
    {
        _prefab = companion;
        _typeStats = stats;
        _setBy = OwnersOf(companion, Entity.None); // a companion's own, apart from its type's prefab
    }
}
