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
///     bake.Set(new NeedValue { Value = need.Start });                                       // [State]: each unit its own copy
///     bake.Set(new NeedLimits { Min = 0, Max = 10_000, Decay = need.Decay ?? Rate.Never });  // [SharedTrait]: on the prefab
/// }
/// </code>
/// </example>
public sealed class WordBake
{
    private readonly World _world;
    private Entity _prefab;
    private Entity _key;
    private bool _open;

    internal WordBake(World world) => _world = world;

    /// <summary>
    /// Sets <paramref name="value"/> on the prefab. For a keyed word it's the pair with the key's
    /// entity, <c>(NeedValue, hunger)</c>. The component's mark decides the rest (decision 42): each
    /// unit gets its own copy of a <c>[State]</c> or <c>[Trait]</c>, and reads a <c>[SharedTrait]</c>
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

    /// <summary>Runs one <c>Bake</c> on the prefab given to <see cref="Target"/>, with <paramref name="key"/>'s entity for a keyed word.</summary>
    internal void Run<T>(WordBaker<T> baker, in T data, Entity key)
        where T : struct, IWordData<T>
    {
        _key = key;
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
