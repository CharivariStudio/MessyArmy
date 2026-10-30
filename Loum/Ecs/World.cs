using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Loum.Interop;

namespace Loum.Ecs;

/// <summary>
/// A Flecs world: holds every component of a simulation. <c>Sim</c> owns one and disposes it;
/// gameplay never creates or frees a world. Every call is checked on the native side too: a dead
/// entity or a wrong size throws <see cref="LoumNativeException"/>, in every build.
/// </summary>
public sealed unsafe class World : IDisposable
{
    private ulong _handle;   // a checked handle; 0 once disposed

    // This world's Flecs id and kind for each component, indexed by ComponentIndex<T>.Value; id 0 =
    // not registered.
    private ulong[] _ids = new ulong[Math.Max(16, ComponentIndex.Count)];
    private ComponentKind[] _kinds = new ComponentKind[Math.Max(16, ComponentIndex.Count)];

    /// <param name="maxLoops">
    /// How many query loops may run at once, nested, from 1 to 256. Their memory is reserved now,
    /// so looping never allocates; one loop too many throws.
    /// </param>
    /// <param name="maxPendingDeletes">
    /// How many deletes may wait for the running loops to end, from 1 to 65536 (every unit that
    /// dies in a tick). Reserved now too; one more throws: delete after the loop.
    /// </param>
    internal World(int maxLoops = Native.DefaultLoops, int maxPendingDeletes = Native.DefaultPendingDeletes)
    {
        LoumNative.EnsureCompatible();
        ulong handle;
        Status.Check(Native.loum_ecs_world_new(maxLoops, maxPendingDeletes, &handle), "Creating a world");
        _handle = handle;
    }

    /// <summary>The native world, for the binding's calls. Throws once the world is disposed.</summary>
    internal ulong Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            return _handle;
        }
    }

    public bool IsDisposed => _handle == 0;

    /// <summary>
    /// Registers <typeparamref name="T"/> in this world as <paramref name="kind"/> (decision 42):
    /// shared kinds live on prefabs and are read from them, the others are copied into each
    /// instance at spawn, and a tag has no data. Games register through their generated
    /// <c>LoumComponents.Register</c>, which calls <see cref="ComponentRegistration"/>.
    /// </summary>
    internal void Register<T>(ComponentKind kind) where T : unmanaged
    {
        var index = ComponentIndex<T>.Value;
        if (index >= _ids.Length)
        {
            var length = Math.Max(index + 1, _ids.Length * 2);
            Array.Resize(ref _ids, length);
            Array.Resize(ref _kinds, length);
        }
        if (_ids[index] != 0) throw new InvalidOperationException($"{typeof(T).Name} is already registered in this world.");

        var tag = kind == ComponentKind.Tag;
        var shared = kind is ComponentKind.SharedTrait or ComponentKind.SharedState;
        var bytes = NameBytes(PathOf(typeof(T)));
        ulong id;
        fixed (byte* text = bytes)
            Status.Check(Native.loum_ecs_component_new(Handle, bytes.Length == 0 ? null : text, bytes.Length,
                tag ? 0 : sizeof(T), tag ? 0 : AlignmentOf<T>(),
                shared ? Native.InstantiateInherit : Native.InstantiateOverride, &id),
                $"Registering {typeof(T).Name}");
        _ids[index] = id;
        _kinds[index] = kind;
    }

    /// <summary>The kind <typeparamref name="T"/> was registered as; throws if it never was.</summary>
    internal ComponentKind KindOf<T>() where T : unmanaged
    {
        Id<T>();   // throws for an unregistered type
        return _kinds[ComponentIndex<T>.Value];
    }

    /// <summary>This world's id for <typeparamref name="T"/>; throws if it was never registered.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ulong Id<T>() where T : unmanaged
    {
        var index = ComponentIndex<T>.Value;
        var id = index < _ids.Length ? _ids[index] : 0;
        if (id == 0) NotRegistered<T>();
        return id;
    }

    internal Entity CreateEntity()
    {
        ulong entity;
        Status.Check(Native.loum_ecs_entity_new(Handle, &entity), "Creating an entity");
        return new Entity(entity);
    }

    /// <summary>
    /// A prefab: a template that queries skip and <see cref="Spawn"/> copies. <paramref name="base"/>
    /// is the prefab it inherits from (its <c>is</c>), or <see cref="Entity.None"/>. The name is a
    /// "::" path, kept in dev builds only.
    /// </summary>
    internal Entity CreatePrefab(string name, Entity @base = default)
    {
        var bytes = NameBytes(name);
        ulong prefab;
        fixed (byte* text = bytes)
            Status.Check(Native.loum_ecs_prefab_new(Handle, bytes.Length == 0 ? null : text, bytes.Length, @base.Id, &prefab),
                $"Creating prefab {name}");
        return new Entity(prefab);
    }

    /// <summary>
    /// Spawns one instance of <paramref name="prefab"/> per element of <paramref name="into"/>, in one
    /// native call. Each instance gets its own copy of the chain's per-entity components and reads
    /// the shared ones from the prefabs.
    /// </summary>
    internal void Spawn(Entity prefab, Span<Entity> into)
    {
        if (into.IsEmpty) return;
        fixed (Entity* entities = into)   // an Entity is exactly its ulong id
            Status.Check(Native.loum_ecs_spawn(Handle, prefab.Id, into.Length, (ulong*)entities, into.Length), "Spawning");
    }

    internal Entity Spawn(Entity prefab)
    {
        Entity entity = default;
        Spawn(prefab, new Span<Entity>(ref entity));
        return entity;
    }

    /// <summary>Starts a query of this world; see <see cref="QueryBuilder"/>.</summary>
    internal QueryBuilder Query() => new(this);

    internal void Delete(Entity entity) => Status.Check(Native.loum_ecs_entity_delete(Handle, entity.Id), "Deleting an entity");

    internal bool IsAlive(Entity entity)
    {
        byte alive;
        Status.Check(Native.loum_ecs_is_alive(Handle, entity.Id, &alive), "Checking an entity");
        return alive != 0;
    }

    /// <summary>
    /// The id of the pair (<typeparamref name="T"/>, <paramref name="target"/>), such as
    /// (NeedValue, hunger). Built natively and checked; systems build theirs once and keep them.
    /// </summary>
    internal ulong Pair<T>(Entity target) where T : unmanaged
    {
        ulong pair;
        Status.Check(Native.loum_ecs_pair(Handle, Id<T>(), target.Id, &pair), $"Pairing {typeof(T).Name}");
        return pair;
    }

    internal void Set<T>(Entity entity, in T value) where T : unmanaged => SetId(entity, Id<T>(), value);

    internal void Set<T>(Entity entity, Entity target, in T value) where T : unmanaged => SetId(entity, Pair<T>(target), value);

    /// <summary>Adds the tag <typeparamref name="T"/> (a <see cref="TagAttribute"/> struct: no data).</summary>
    internal void Add<T>(Entity entity) where T : unmanaged
    {
        if (KindOf<T>() != ComponentKind.Tag)
            throw new InvalidOperationException($"{typeof(T).Name} holds data: set it with its value.");
        Status.Check(Native.loum_ecs_add(Handle, entity.Id, Id<T>()), $"Adding {typeof(T).Name}");
    }

    /// <summary>
    /// Changes a <see cref="SharedStateAttribute"/> value on <paramref name="prefab"/>: every unit of
    /// the prefab, and of the prefabs below it, sees it at once. The only way to write a shared
    /// value: never from a query, where one prefab value would be rewritten per unit.
    /// </summary>
    internal void SetShared<T>(Entity prefab, in T value) where T : unmanaged
    {
        if (KindOf<T>() != ComponentKind.SharedState)
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't [SharedState]: only a shared state changes during play (decision 42).");
        SetId(prefab, Id<T>(), value);
    }

    /// <summary>The value on the entity, owned or inherited from its prefab; throws if it has none.</summary>
    internal T Get<T>(Entity entity) where T : unmanaged => GetId<T>(entity, Id<T>());
    internal T Get<T>(Entity entity, Entity target) where T : unmanaged => GetId<T>(entity, Pair<T>(target));

    internal bool Has<T>(Entity entity) where T : unmanaged => HasId<T>(entity, Id<T>());
    internal bool Has<T>(Entity entity, Entity target) where T : unmanaged => HasId<T>(entity, Pair<T>(target));

    internal void Remove<T>(Entity entity) where T : unmanaged => RemoveId<T>(entity, Id<T>());
    internal void Remove<T>(Entity entity, Entity target) where T : unmanaged => RemoveId<T>(entity, Pair<T>(target));

    // `id` is T's component or a pair whose first is T; the native side checks the size against it.
    private void SetId<T>(Entity entity, ulong id, in T value) where T : unmanaged
    {
        fixed (T* pointer = &value)
            Status.Check(Native.loum_ecs_set(Handle, entity.Id, id, sizeof(T), pointer), $"Setting {typeof(T).Name}");
    }

    private T GetId<T>(Entity entity, ulong id) where T : unmanaged
    {
        T value;
        Status.Check(Native.loum_ecs_get(Handle, entity.Id, id, sizeof(T), &value), $"Getting {typeof(T).Name}");
        return value;
    }

    private bool HasId<T>(Entity entity, ulong id) where T : unmanaged
    {
        byte has;
        Status.Check(Native.loum_ecs_has(Handle, entity.Id, id, &has), $"Checking {typeof(T).Name}");
        return has != 0;
    }

    private void RemoveId<T>(Entity entity, ulong id) where T : unmanaged =>
        Status.Check(Native.loum_ecs_remove(Handle, entity.Id, id), $"Removing {typeof(T).Name}");

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    // A world nobody disposed is still freed, but in debug builds it's reported: every world has
    // an owner that should have disposed it.
    ~World()
    {
#if DEBUG
        Console.Error.WriteLine("Loum: a World was never disposed. Dispose it (`using var world = ...`).");
#endif
        Free();
    }

    private void Free()
    {
        if (_handle == 0) return;
        _ = Native.loum_ecs_world_free(_handle);   // can only fail on a handle that's already gone
        _handle = 0;
    }

    private static string PathOf(Type type) => type.FullName!.Replace(".", "::").Replace("+", "::");

    // Flecs names exist in dev builds only (Messy::Game::NeedValue); release entities are anonymous.
    private static byte[] NameBytes(string name)
    {
#if LOUM_NAMES
        return Encoding.UTF8.GetBytes(name);
#else
        return [];
#endif
    }

    private static int AlignmentOf<T>() where T : unmanaged => sizeof(AlignmentProbe<T>) - sizeof(T);

    [StructLayout(LayoutKind.Sequential)]
    private struct AlignmentProbe<T> where T : unmanaged
    {
        private byte _first;
        private T _value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NotRegistered<T>() =>
        throw new InvalidOperationException($"{typeof(T).Name} isn't registered in this world.");
}
