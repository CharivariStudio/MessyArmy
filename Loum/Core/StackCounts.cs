using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// An entity's stacks of each named trait (decisions 264, 350 and 351), read from its
/// <see cref="Stacks"/> pairs: the sum of what each source gave it. Counting is on the sim's thread
/// only (decision 182: a worker never calls Flecs); <see cref="CompanionOf"/> reads only what the
/// build fixed, so a worker may call it. Holds no state: the pairs are the entities'.
/// </summary>
internal sealed class StackCounts
{
    private readonly World _world;
    private readonly HookTable _hooks;
    private readonly Entity[][] _sourcesOf;
    private readonly int[] _index; // by named trait: its place among those that can stack, -1 for none

    /// <param name="world">The world the pairs are in.</param>
    /// <param name="hooks">The data's hooks: each trait's sources and cap, each prefab's type.</param>
    public StackCounts(World world, HookTable hooks)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(hooks);
        _world = world;
        _hooks = hooks;
        var sourcesOf = hooks.SourcesOf;
        _sourcesOf = sourcesOf;
        Caps = hooks.Caps;
        Stackable = new ulong[TraitBits.WordsFor(sourcesOf.Length)];
        _index = new int[sourcesOf.Length];
        for (var t = 0; t < sourcesOf.Length; t++)
        {
            _index[t] = -1;
            if (sourcesOf[t].Length == 0)
                continue;
            TraitBits.Set(Stackable, t);
            _index[t] = Count++;
        }
    }

    /// <summary>How many named traits can stack: those an effect adds.</summary>
    public int Count { get; }

    /// <summary>The place of <paramref name="trait"/> among those that can stack, -1 for one that can't.</summary>
    public int IndexOf(int trait) => trait >= 0 && trait < _index.Length ? _index[trait] : -1;

    /// <summary>
    /// How many times a held trait's modifiers count (decisions 351 and 353): once for every source
    /// but effects, when <paramref name="based"/>, then once per stack; at least once, since it's
    /// held; at most its cap, whatever holds the stacks.
    /// </summary>
    public int Times(int trait, bool based, int stacks)
    {
        var times = Math.Max(1, (based ? 1 : 0) + stacks);
        var cap = Caps[trait];
        return cap > 0 && times > cap ? cap : times;
    }

    /// <summary>By named trait: its cap, 0 for none (decisions 264 and 353): the most times its modifiers count on an entity, whatever holds its stacks.</summary>
    public int[] Caps { get; }

    /// <summary>The named traits an effect adds, so the ones that can stack: a bit each.</summary>
    public ulong[] Stackable { get; }

    /// <summary>The trait's sources, in the effects' order.</summary>
    public Entity[] SourcesOf(int trait) => trait < _sourcesOf.Length ? _sourcesOf[trait] : [];

    /// <summary>How many stacks effects gave <paramref name="entity"/> of <paramref name="trait"/>, every source's.</summary>
    public int Of(Entity entity, int trait)
    {
        var count = 0;
        foreach (var source in SourcesOf(trait))
        {
            if (_world.TryGet<Stacks>(entity, source, out var stacks))
                count += stacks.Count;
        }
        return count;
    }

    /// <summary>The companion of the type a prefab's units are of (decision 255), what passes down to them; none for no such prefab. Only reads: a worker may ask.</summary>
    public Entity CompanionOf(Entity prefab) =>
        _hooks.TypeOf.TryGetValue(prefab, out var place) ? _hooks.Companions[place] : Entity.None;

    /// <summary>What one source gave <paramref name="entity"/>, 0 for nothing.</summary>
    public int From(Entity entity, Entity source) =>
        _world.TryGet<Stacks>(entity, source, out var stacks) ? stacks.Count : 0;
}
