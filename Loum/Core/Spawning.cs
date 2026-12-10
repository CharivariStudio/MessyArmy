using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The Spawning system (decision 507): what anything that wants an entity in play asks, and what removes one. A system
/// takes it from its setup (<see cref="SystemSetup.Spawning"/>) and asks in a command's handler: the <see cref="SimId"/>
/// is given at once, from the sim's counter, in asking order, so the handler can say "42 placed" on its tick; the
/// entity is made, or removed, at the system's own slot in the tick, right after the commands and before any other
/// system, so nothing appears or vanishes in the middle of a query. Every sim has it, every game's systems sharing it.
/// </summary>
/// <remarks>
/// <para>
/// The requests are applied in id order, each spawn from its entry's prefab (decision 77) with its id, as the start
/// spawns, each despawn removed. The stats system sees the new entities by <see cref="World.Spawned"/> moving
/// (decision 146), as it sees the start's: their stats are computed on their first tick. A spawned entity is saved
/// like any other, by its template's table, and spawned again by a load; a request never waits across a save, being
/// applied on the tick it's asked.
/// </para>
/// <para>
/// It keeps every entity by its id (decision 141, <see cref="EntitiesBySimId"/>), written as the start spawns, as its
/// slot spawns and removes, and by a load: so a removal finds its entity in one read, never a pass over every one.
/// </para>
/// <para>
/// Only a command's handler asks, until a system first spawns mid-tick: a second slot, after the passes, then takes
/// those requests (decision 507). A system's pass asking, or anything between two ticks, is refused.
/// </para>
/// </remarks>
public sealed class Spawning : ISystem
{
    private readonly World _world;
    private readonly SimContent _content;
    private readonly SimStateCell _state;

    [NotSimState(
        "derived from the entities' SimIds (decision 141): kept in step with every spawn and removal, filled again by a load"
    )]
    private readonly EntitiesBySimId _bySimId;

    [NotSimState("scratch: the tick's requests, applied at the slot, none between two ticks")]
    private Request[] _requests = new Request[8];

    [NotSimState("scratch: how many of _requests are asked")]
    private int _count;

    [NotSimState("scratch: the starting values the tick's spawns were given, as bytes")]
    private byte[] _values = new byte[64];

    [NotSimState("scratch: how many bytes of _values are used")]
    private int _used;

    [NotSimState("the part of the tick the sim is in, set by the sim: what may ask")]
    private SpawnPhase _phase;

    /// <summary>The sim's, the start spawned already and written in <paramref name="bySimId"/>.</summary>
    internal Spawning(World world, SimContent content, SimStateCell state, EntitiesBySimId bySimId)
    {
        _world = world;
        _content = content;
        _state = state;
        _bySimId = bySimId;
    }

    /// <summary>
    /// Asks for an entity of <paramref name="entry"/>, made from its prefab at the system's slot in this tick, and gives
    /// its id now: the sim's next (decision 139), never given again.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The entry comes from another load of the data, or nothing may ask now: only a command's handler asks (decision 507).</exception>
    public SimId Spawn<T>(Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        var prefab = Prefab(entry);
        return Ask(prefab, Entity.None, 0, []);
    }

    /// <summary>
    /// As <see cref="Spawn{T}(Id{T})"/>, the entity starting with <paramref name="value"/> in place of its prefab's: a
    /// per-unit component the prefab gives, as a <c>Position</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException"><typeparamref name="TValue"/> is <see cref="SimId"/>, the system's to give.</exception>
    /// <exception cref="InvalidOperationException">As the other's, or <typeparamref name="TValue"/> isn't a per-unit component (a [State], a [Derived] or a [Fixed]) the entry's prefab gives.</exception>
    public SimId Spawn<T, TValue>(Id<T> entry, in TValue value)
        where T : struct, ISpawnData<T>
        where TValue : unmanaged
    {
        var prefab = Prefab(entry);
        if (typeof(TValue) == typeof(SimId))
        {
            throw new ArgumentException(
                "A spawn's SimId is the Spawning system's to give: ask without one.",
                nameof(value)
            );
        }
        if (_world.KindOf<TValue>() is not (ComponentKind.State or ComponentKind.Derived or ComponentKind.Fixed))
        {
            throw new InvalidOperationException(
                $"{typeof(TValue).Name} isn't a [State], a [Derived] or a [Fixed]: a spawn starts an entity with its own value of a per-unit component."
            );
        }
        if (!_world.Has<TValue>(prefab))
        {
            throw new InvalidOperationException(
                $"This `{T.Shape.Key}` entry's prefab gives no {typeof(TValue).Name}: a spawn starts an entity with its own value of what its prefab gives, never adds one (decision 140)."
            );
        }
        return Ask(prefab, Entity.None, _world.Id<TValue>(), MemoryMarshal.AsBytes(new ReadOnlySpan<TValue>(in value)));
    }

    /// <summary>
    /// Asks for the entity of <paramref name="id"/> to be removed at the system's slot in this tick: one alive, or one
    /// asked for this tick, which is then made and removed in turn.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing may ask now, or no entity alive or asked for has that id, or its removal is asked already.</exception>
    public void Despawn(SimId id)
    {
        CheckAsking();
        var target = Entity.None;
        var asked = false;
        foreach (ref readonly var request in _requests.AsSpan(0, _count))
        {
            if (request.Id != id.Value)
                continue;
            if (request.IsDespawn)
            {
                throw new InvalidOperationException(
                    $"The removal of {id.Value} is asked already this tick: ask once (decision 507)."
                );
            }
            asked = true;
        }
        if (!asked)
        {
            target = Find(id);
            if (target.IsNone)
            {
                throw new InvalidOperationException(
                    $"No entity alive or asked for has id {id.Value}: only one is removed (decision 507)."
                );
            }
        }
        Add(new Request(id.Value, _count, Entity.None, target, 0, 0, 0));
    }

    /// <summary>
    /// True when the removal of <paramref name="id"/> is asked already this tick: what a handler asks before
    /// <see cref="Despawn"/>, which refuses a second, when two commands may name the same entity (decision 507). Its
    /// entity still stands until the slot applies it, so a query still finds it meanwhile.
    /// </summary>
    public bool DespawnAsked(SimId id)
    {
        foreach (ref readonly var request in _requests.AsSpan(0, _count))
        {
            if (request.Id == id.Value && request.IsDespawn)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The entry of <typeparamref name="T"/>'s section the entity of <paramref name="id"/> was spawned from, the mirror
    /// of <see cref="Spawn{T}(Id{T})"/>: what a handler reads before <see cref="Despawn"/> to undo what the spawn's
    /// entry put elsewhere, a building's map object (decision 507). Its own entry along an <c>is</c> chain, not its
    /// base's. Null when no entity alive has that id (one asked this tick is made only at the slot), or it was spawned
    /// from another section's entry. A read, asked at any time: the entity found by <see cref="Find"/>, its lookup
    /// (decision 141).
    /// </summary>
    public Id<T>? EntryOf<T>(SimId id)
        where T : struct, ISpawnData<T>
    {
        var entity = Find(id);
        return entity.IsNone ? null : _content.EntryOf<T>(_world, entity);
    }

    /// <summary>The system's slot: what the tick's commands asked, applied, after which nothing asks until the next tick.</summary>
    void ISystem.Run(in Tick tick)
    {
        if (_phase != SpawnPhase.Commands)
        {
            throw new InvalidOperationException(
                "The Spawning system runs at its own slot, right after the commands, run by the sim: never add it as a system nor run it (decision 507)."
            );
        }
        _phase = SpawnPhase.Passes;
        Apply();
    }

    /// <summary>Opens the asking for the tick's commands: the sim's, before it runs them.</summary>
    internal void OpenForCommands() => _phase = SpawnPhase.Commands;

    /// <summary>Closes it, the tick ended: the sim's, whether it ended well or not.</summary>
    internal void Close()
    {
        _phase = SpawnPhase.Between;
        _count = 0; // a tick that threw leaves no request for a later one
        _used = 0;
    }

    /// <summary>
    /// Spawns an entity of <paramref name="entry"/> between two ticks, at once: the tests' door (<c>SimUnits</c>),
    /// through the same requests as a command's handler.
    /// </summary>
    internal SimId SpawnNow<T>(Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        var phase = _phase;
        _phase = SpawnPhase.Commands;
        try
        {
            var id = Spawn(entry);
            Apply();
            return id;
        }
        finally
        {
            _phase = phase;
            _count = 0;
            _used = 0;
        }
    }

    /// <summary>Removes the entity of <paramref name="id"/> between two ticks, at once: the tests' door (<c>SimUnits</c>).</summary>
    internal void DespawnNow(SimId id)
    {
        var phase = _phase;
        _phase = SpawnPhase.Commands;
        try
        {
            Despawn(id);
            Apply();
        }
        finally
        {
            _phase = phase;
            _count = 0;
            _used = 0;
        }
    }

    private Entity Prefab<T>(Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        ArgumentNullException.ThrowIfNull(entry);
        CheckAsking();
        return _content.PrefabOf(entry); // refuses an entry from another load of the data
    }

    private void CheckAsking()
    {
        switch (_phase)
        {
            case SpawnPhase.Commands:
                return;
            case SpawnPhase.Passes:
                throw new InvalidOperationException(
                    "A system's pass can't spawn or remove an entity yet (decision 507): ask in a command's handler. A second slot, after the passes, comes with the first system that spawns mid-tick."
                );
            default:
                throw new InvalidOperationException(
                    "Nothing spawns or removes an entity between two ticks (decision 507): send a command, whose handler asks on its tick."
                );
        }
    }

    private SimId Ask(Entity prefab, Entity target, ulong component, ReadOnlySpan<byte> value)
    {
        var state = _state.Read();
        var id = state.NextSimId++;
        _state.Write(state);
        if (_used + value.Length > _values.Length)
            Array.Resize(ref _values, Math.Max(_values.Length * 2, _used + value.Length));
        value.CopyTo(_values.AsSpan(_used));
        Add(new Request(id, _count, prefab, target, component, _used, value.Length));
        _used += value.Length;
        return new SimId(id);
    }

    private void Add(in Request request)
    {
        if (_count == _requests.Length)
            Array.Resize(ref _requests, _requests.Length * 2);
        _requests[_count++] = request;
    }

    /// <summary>
    /// The living entity whose own SimId is <paramref name="id"/>, or none: one read of the lookup (decision 141), then
    /// a native call checking the entity is alive and holds that id still (a second when it's dead), so an entity
    /// removed some other way, as a test's <c>World.Delete</c>, can't answer from a stale slot.
    /// </summary>
    internal Entity Find(SimId id)
    {
        var entity = _bySimId.EntityOf(id);
        return !entity.IsNone && _world.TryLookup<SimId>(entity, out var held, out _) && held == id
            ? entity
            : Entity.None;
    }

    /// <summary>The lookup's slot of <paramref name="id"/> as written, unchecked: for tests that see a removal clear it, which <see cref="Find"/>'s check hides.</summary>
    internal Entity SlotOf(SimId id) => _bySimId.EntityOf(id);

    /// <summary>
    /// Fills the lookup from every entity's SimId, ids up to <paramref name="highest"/>: a load's, once its units are
    /// spawned (decision 141), in one pass over the SimId columns. A unit a Dev load dropped with its template
    /// (decision 396) is never spawned, so its id has none.
    /// </summary>
    internal void Fill(long highest)
    {
        _bySimId.Reserve(highest);
        using var ids = _world.Query().With<SimId>(Access.Read, Source.Self).BuildTransient(); // once a load: not cached
        foreach (var chunk in ids)
            _bySimId.Add(chunk.ReadField<SimId>(0), chunk.Entities); // B2: copied, the entities' ids, nothing kept
    }

    // The requests, in id order, a spawn before the removal asked of it: the order each was asked breaks the tie (D5).
    private void Apply()
    {
        if (_count == 0)
            return;
        var requests = _requests.AsSpan(0, _count);
        requests.Sort(static (a, b) => a.Id != b.Id ? a.Id.CompareTo(b.Id) : a.Order.CompareTo(b.Order));
        try
        {
            _bySimId.Reserve(requests[^1].Id); // the highest id asked: room before any entity is made, so none lacks a slot
            var made = Entity.None; // the last spawn's: what a removal of an id asked this tick removes
            foreach (ref readonly var request in requests)
            {
                if (!request.IsDespawn)
                {
                    var id = new SimId(request.Id);
                    _world.Spawn(request.Prefab, new Span<Entity>(ref made), new ReadOnlySpan<SimId>(in id));
                    _bySimId.Add(id, made);
                    if (request.Size > 0)
                        _world.SetBytes(made, request.Component, 0, _values.AsSpan(request.Offset, request.Size));
                }
                else
                {
                    _world.Delete(request.Target.IsNone ? made : request.Target);
                    _bySimId.Remove(new SimId(request.Id));
                }
            }
        }
        finally
        {
            _count = 0;
            _used = 0;
        }
    }

    // One request: a spawn of `Prefab` as `Id`, its starting value `Size` bytes at `Offset` of `Component`; or the
    // removal of `Target`, none for an id asked this tick. `Order` is the asking's, which breaks an id's tie.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Request(
        long Id,
        int Order,
        Entity Prefab,
        Entity Target,
        ulong Component,
        int Offset,
        int Size
    )
    {
        public bool IsDespawn => Prefab.IsNone;
    }

    private enum SpawnPhase
    {
        Between,
        Commands,
        Passes,
    }
}
