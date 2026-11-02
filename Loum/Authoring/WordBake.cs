using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// What a word's <c>Bake</c> writes with (decision 104): components on the prefab of the entry the
/// word is on, and nothing else, so game code never holds the world. Open only during the
/// <c>Bake</c> call it's handed to.
/// </summary>
/// <example>
/// <code>
/// private static void Bake(in NeedData need, WordBake bake)
/// {
///     bake.SetStat(need.Start, new Limits(0, 10_000, need.Decay ?? Rate.Never)); // a stat: each unit its value, decaying
///     bake.Set(new Speed { Value = need.Pace });                                  // [State]: each unit its own copy
/// }
/// </code>
/// </example>
public sealed class WordBake
{
    private readonly World _world;
    private Entity _prefab;
    private Entity _key;
    private bool _open;
    private bool _stats; // the word baking is a word of stats (decision 160)
    private readonly List<Entity> _statKeys = []; // in the order the bake first met them

    internal WordBake(World world) => _world = world;

    /// <summary>
    /// Sets <paramref name="value"/> on the prefab. For a keyed word it's the pair with the key's
    /// entity, <c>(Speed, fast)</c>. The component's mark decides the rest (decision 42): each
    /// unit gets its own copy of a <c>[State]</c> or <c>[Fixed]</c>, and reads a <c>[SharedFixed]</c>
    /// or <c>[SharedState]</c> from the prefab.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Used outside its <c>Bake</c> call, or <typeparamref name="T"/> is a tag, or isn't registered.
    /// </exception>
    public void Set<T>(in T value)
        where T : unmanaged
    {
        if (!_open)
        {
            throw new InvalidOperationException(
                "A WordBake writes only during the Bake call it's handed to: keep no reference to it."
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
    /// 146).
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Used outside its <c>Bake</c> call or by a word without a key (a stat is a pair, so the
    /// systems see every stat alike), or <paramref name="limits"/> cross, or its decay's period is
    /// under one tick, or a number is past <see cref="Limits.Bound"/> (decision 151).
    /// </exception>
    public void SetStat(long start, in Limits limits)
    {
        if (!_open)
        {
            throw new InvalidOperationException(
                "A WordBake writes only during the Bake call it's handed to: keep no reference to it."
            );
        }

        if (_key.IsNone)
        {
            throw new InvalidOperationException(
                "A stat is set by a keyed word ([Word(KeyedBy = ...)]): it's the pair with its key, as (hunger)."
            );
        }

        // Decision 160: a word of stats promises its keys run from 0 to 100 %, what gauges read.
        if (_stats && (limits.Min < 0 || limits.Max > 10_000))
        {
            throw new InvalidOperationException(
                $"A word of stats runs from 0 to 100 %, 0 to 10_000: these limits are {limits.Min} to {limits.Max}."
            );
        }

        StatColumns.Set(_world, _prefab, _key, start, limits);
        if (!_statKeys.Contains(_key))
            _statKeys.Add(_key);
    }

    /// <summary>The key of every stat set so far, in the order first set: one query each for Loum's stat systems.</summary>
    internal IReadOnlyList<Entity> StatKeys => _statKeys;

    /// <summary>Runs one <c>Bake</c> on the prefab given to <see cref="Target"/>, with <paramref name="key"/>'s entity for a keyed word.</summary>
    internal void Run<T>(WordBaker<T> baker, in T data, Entity key)
        where T : struct, IWordData<T>
    {
        _key = key;
        _stats = T.Shape.Stats;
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

    /// <summary>Makes <paramref name="prefab"/> the one the next <see cref="Run{T}"/> calls write to.</summary>
    internal void Target(Entity prefab) => _prefab = prefab;
}
