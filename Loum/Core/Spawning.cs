using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The Spawning system (decision 507): what anything that wants an entity in play asks, and what removes one, or adds a
/// component to one or removes one from it (decision 510). A system takes it from its setup
/// (<see cref="SystemSetup.Spawning"/>) and asks in a command's handler or in its pass: a spawn's <see cref="SimId"/> is
/// given at once, from the sim's counter, in asking order, so the handler can say "42 placed" on its tick; the entity is
/// made, removed or changed at one of the system's two slots in the tick, so nothing appears, vanishes or changes table
/// in the middle of a query. What the commands asked is applied at the first, right after them and before any other
/// system; what the game's systems' passes asked, at the second, after the last of them and before Loum's own passes
/// (decision 512). Every sim has it, every game's systems sharing it.
/// </summary>
/// <remarks>
/// <para>
/// Each slot applies its requests in id order, those of one id in the order they were asked: each spawn from its
/// entry's prefab (decision 77) with its id, as the start spawns, each despawn removed, each component added, set or
/// taken off. The stats system sees the new entities by <see cref="World.Spawned"/> moving (decision 146), as it sees
/// the start's: their stats are computed on their first tick, and a pass's on the tick it asked them, Loum's passes
/// coming after the second slot, as its grants are summed then (decision 511). A spawned entity is saved like any other,
/// by its template's table, and spawned again by a load, with what it gained and lost in play (decision 397's note on
/// #94); a request never waits across a save, being applied on the tick it's asked.
/// </para>
/// <para>
/// A pass asks of the world the first slot left: an entity it made is alive, one it removed is neither alive nor asked
/// for, so a second removal of it is refused as one of an id never given. Within a slot the rules are the same, its
/// asks checked against its own: a change after a removal asked in it refused, a removal asked twice refused.
/// </para>
/// <para>
/// A pass asks on the sim's thread, the one its system runs on, in the order its rows come, which is the chunks'
/// whatever the threads: so its requests, sorted by id then by asking, are the same at any thread count. Loum's workers
/// run Loum's own passes only, and an ask from any other thread is refused: a split pass that one day asks keeps its
/// requests per worker, merged in worker order before the sort (decision 507), each worker's rows a range of the
/// chunks' order.
/// </para>
/// <para>
/// Rows come in another order after a load (decision 402), so what a pass asks mustn't hang on theirs, as its draws are
/// keyed and its events sorted (decisions 409 and 418). An id's requests from one row keep their order whatever the
/// rows'; but a pass asking of one id from several rows, the last asked winning, or spawning from several rows, the ids
/// given in asking order, orders those asks itself, by <see cref="SimId"/>, or asks once. The continuation test sees one
/// that doesn't.
/// </para>
/// <para>
/// It keeps every entity by its id (decision 141, <see cref="EntitiesBySimId"/>), written as the start spawns, as its
/// slots spawn and remove, and by a load: so a removal finds its entity in one read, never a pass over every one.
/// </para>
/// <para>
/// Nothing asks after the second slot until the next tick's commands: neither Loum's own passes nor anything between
/// two ticks.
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

    [NotSimState("scratch: the starting values the tick's spawns and adds were given, as bytes")]
    private byte[] _values = new byte[64];

    [NotSimState("scratch: how many bytes of _values are used")]
    private int _used;

    [NotSimState("scratch: how many of _requests are removals, so a tick with none asks DespawnAsked with no scan")]
    private int _despawns;

    [NotSimState("scratch: whether a request was asked of an id below the one asked before it, so the slot sorts them")]
    private bool _unsorted;

    [NotSimState("the part of the tick the sim is in, set by the sim: what may ask")]
    private SpawnPhase _phase;

    [NotSimState("the thread the sim opened the tick on, the one a pass asks on: set as each tick opens")]
    private int _thread;

    [NotSimState("scratch: the entities the slot's requests changed, each computed again after them (decision 511)")]
    private readonly List<Entity> _touched = [];

    /// <summary>
    /// Decision 511's derived state kept in step after the slot's changes: each changed unit's grants computed again, its
    /// table traits' tags with them; null on a sim whose game names no trait and grants none. Set by the sim once its
    /// while service is made.
    /// </summary>
    [NotSimState("the sim's own service, made with it: derived state lives in the components")]
    internal TraitHolding? Holding { get; set; }

    /// <summary>
    /// Decision 512's jobs: told each job's change as the slot applies it, and each removal, so its index and events
    /// follow; set by the sim once it makes them.
    /// </summary>
    [NotSimState("the sim's own service, made with it: what it keeps is derived from the components")]
    internal Assigning? Assigning { get; set; }

    /// <summary>The sim's, the start spawned already and written in <paramref name="bySimId"/>.</summary>
    internal Spawning(World world, SimContent content, SimStateCell state, EntitiesBySimId bySimId)
    {
        _world = world;
        _content = content;
        _state = state;
        _bySimId = bySimId;
    }

    /// <summary>
    /// Asks for an entity of <paramref name="entry"/>, made from its prefab at the system's next slot in this tick, and gives
    /// its id now: the sim's next (decision 139), never given again.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The entry comes from another load of the data, or nothing may ask now: a command's handler or a system's pass asks, on the sim's thread (decisions 507 and 512).</exception>
    public SimId Spawn<T>(Id<T> entry)
        where T : struct, ISpawnData<T>
    {
        var prefab = Prefab(entry);
        return Ask(prefab, 0, []);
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
        return Ask(prefab, _world.Id<TValue>(), MemoryMarshal.AsBytes(new ReadOnlySpan<TValue>(in value)));
    }

    /// <summary>
    /// Asks for the entity of <paramref name="id"/> to be removed at the system's next slot in this tick: one alive, or one
    /// asked for this tick, which is then made and removed in turn.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing may ask now, or no entity alive or asked for has that id, or its removal is asked already.</exception>
    public void Despawn(SimId id)
    {
        CheckAsking();
        if (Target(id) is not { } target)
        {
            throw new InvalidOperationException(
                $"No entity alive or asked for has id {id.Value}: only one is removed (decision 507)."
            );
        }
        if (DespawnAsked(id))
        {
            throw new InvalidOperationException(
                $"The removal of {id.Value} is asked already this tick: ask once (decision 507)."
            );
        }
        Queue(new Request(id.Value, _count, RequestKind.Despawn, Entity.None, target, 0, 0, 0));
    }

    /// <summary>
    /// Asks for the entity of <paramref name="id"/> to hold <paramref name="value"/> of a [State] at the system's next slot in
    /// this tick (decision 510): added when it holds none, its own value replaced when it does, whether play gave it or its
    /// template, so the last asked is what it holds. A unit's state gained in play: saved as any component, a load giving it
    /// back. A job's component goes through <see cref="Loum.Core.Assigning"/> instead (decision 512).
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing may ask now (a command's handler or a system's pass asks, on the sim's thread: decisions 507 and 512); <typeparamref name="T"/> isn't a [State], or is Loum's own, or a job's component (<see cref="Loum.Core.Assigning"/>'s); no entity alive or asked for has that id, or its removal is asked already this tick (ask <see cref="DespawnAsked"/> first).</exception>
    public void Add<T>(SimId id, in T value)
        where T : unmanaged
    {
        CheckAsking();
        if (_world.KindOf<T>() != ComponentKind.State)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [State]: Add(id, value) gives an entity a [State] (decision 510), a [Tag] is added with Add<T>(id)."
            );
        }
        RefuseJob<T>();
        var target = ChangeTarget<T>(id);
        Push(id, RequestKind.Add, target, _world.Id<T>(), MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));
    }

    /// <summary>
    /// Asks for the entity of <paramref name="id"/> to hold the [Tag] <typeparamref name="T"/> at the system's next slot in this
    /// tick (decision 510): added when it lacks it, nothing done when it holds it.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Add{T}(SimId, in T)"/>'s, <typeparamref name="T"/> a [Tag].</exception>
    public void Add<T>(SimId id)
        where T : unmanaged
    {
        CheckAsking();
        if (_world.KindOf<T>() != ComponentKind.Tag)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [Tag]: Add<T>(id) gives an entity a [Tag] (decision 510), a [State] is added with its value, Add(id, value)."
            );
        }
        RefuseTrait<T>();
        RefuseJob<T>();
        var target = ChangeTarget<T>(id);
        if (_world.IsBitsTag<T>())
            Push(id, RequestKind.SetBit, target, (ulong)_world.HeldOf<T>()!.Bit, []); // !: a code tag held as bits has its bit
        else
            Push(id, RequestKind.Add, target, _world.Id<T>(), []);
    }

    // Decision 512: a job's component comes and goes through Assigning alone, so its index and events follow each change.
    private void RefuseJob<T>()
        where T : unmanaged
    {
        if (_world.IsJob<T>())
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is a job's component: Assigning gives and takes it (setup.Assigning(): Assign, Cancel, Complete), so its index and its events follow (decision 512)."
            );
        }
        if (_world.IsJobLayer<T>())
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is a job layer's bit: Assigning sets it on the unit whose active job is on that layer and on no other, as jobs start and end (decision 513)."
            );
        }
    }

    // Decision 511: a named trait comes from the data or a component granting it, its bit the one truth; code never
    // adds or removes its component.
    private void RefuseTrait<T>()
        where T : unmanaged
    {
        if (_world.IsTraitComponent<T>())
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is a named trait's component: a unit holds the trait through the data or a component granting it ([Grants<{typeof(T).Name}>]), never added or removed by code (decision 511)."
            );
        }
    }

    /// <summary>
    /// Asks for the entity of <paramref name="id"/> to lose the [State] or [Tag] <typeparamref name="T"/> that play gave
    /// it, at the system's next slot in this tick (decision 510): taken off when it holds it, nothing done when it doesn't,
    /// so a handler or a pass takes it off a unit that may have none; a job's component goes through <see cref="Loum.Core.Assigning"/>
    /// (decision 512). What its template gives it is never taken off, the bake being the truth about what a unit has
    /// (decision 510, on decision 508): its value is replaced with <see cref="Add{T}(SimId, in T)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Add{T}(SimId, in T)"/>'s, <typeparamref name="T"/> a [State] or a [Tag]; or the entity's template gives <typeparamref name="T"/>.</exception>
    public void Remove<T>(SimId id)
        where T : unmanaged
    {
        CheckAsking();
        if (_world.KindOf<T>() is not (ComponentKind.State or ComponentKind.Tag))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a [State] or a [Tag]: only those are added and removed in play (decision 510)."
            );
        }
        RefuseTrait<T>();
        RefuseJob<T>();
        var target = ChangeTarget<T>(id);
        if (_world.IsBitsTag<T>())
        {
            // A bake gives no tag (TraitBake.Set refuses one), so a code tag held as bits is play's whenever it's held.
            Push(id, RequestKind.ClearBit, target, (ulong)_world.HeldOf<T>()!.Bit, []); // !: as Add's
            return;
        }
        var prefab = PrefabOf(id, target);
        if (!prefab.IsNone && _world.Has<T>(prefab))
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is given by the template of {id.Value}: what the bake gives a unit is never taken off, only what play added (decision 510, on decision 508); a [State] the bake gives has its value replaced with Add."
            );
        }
        Push(id, RequestKind.Remove, target, _world.Id<T>(), []);
    }

    /// <summary>
    /// Assigning's (decisions 512 and 513): the entity an ask of <paramref name="id"/> changes, checked once for all its
    /// requests (<see cref="AddJob"/>, <see cref="RemoveJob"/>, the layer bits, <see cref="Notice"/>): something may ask
    /// now, and the living entity, or none for one asked this tick, as <see cref="Add{T}(SimId, in T)"/> checks it.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Add{T}(SimId, in T)"/>'s: nothing may ask now; no entity alive or asked for has that id, or its removal is asked.</exception>
    internal Entity JobTarget(SimId id)
    {
        CheckAsking();
        return ChangeTarget(id);
    }

    /// <summary>
    /// Assigning's (decision 512): <paramref name="value"/>, a job's component, added to <paramref name="id"/>, its entity
    /// <paramref name="target"/> as <see cref="JobTarget"/> gave it, or its value replaced, as
    /// <see cref="Add{T}(SimId, in T)"/> does.
    /// </summary>
    internal void AddJob<T>(SimId id, Entity target, in T value)
        where T : unmanaged =>
        Push(id, RequestKind.Add, target, _world.Id<T>(), MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

    /// <summary>
    /// Assigning's (decision 512): the job's component <paramref name="component"/> taken off <paramref name="id"/>, its
    /// entity <paramref name="target"/> as <see cref="JobTarget"/> gave it, as <see cref="Remove{T}"/> does.
    /// </summary>
    internal void RemoveJob(SimId id, Entity target, ulong component) =>
        Push(id, RequestKind.Remove, target, component, []);

    /// <summary>Assigning's (decision 513): the job layer bit <paramref name="bit"/> set on <paramref name="id"/>, its entity <paramref name="target"/> as <see cref="JobTarget"/> gave it, as <see cref="Add{T}(SimId)"/> sets a tag held as bits.</summary>
    internal void SetLayerBit(SimId id, Entity target, int bit) => Push(id, RequestKind.SetBit, target, (ulong)bit, []);

    /// <summary>Assigning's (decision 513): the job layer bit <paramref name="bit"/> cleared on <paramref name="id"/>, its entity <paramref name="target"/> as <see cref="JobTarget"/> gave it, as <see cref="Remove{T}"/> clears a tag held as bits.</summary>
    internal void ClearLayerBit(SimId id, Entity target, int bit) =>
        Push(id, RequestKind.ClearBit, target, (ulong)bit, []);

    /// <summary>
    /// Assigning's (decision 512): tells it its ask numbered <paramref name="ask"/>, of <paramref name="id"/>, its entity
    /// <paramref name="target"/> as <see cref="JobTarget"/> gave it, at the slot, right after the changes asked before it
    /// of that id, so its index and events follow them in order.
    /// </summary>
    internal void Notice(SimId id, Entity target, int ask) => Push(id, RequestKind.Notice, target, (ulong)ask, []);

    /// <summary>
    /// True when the living entity of <paramref name="id"/> holds the named trait <paramref name="trait"/> as conditions
    /// read it (decision 331): its own bits, its template's, or what its type passes down, a grant in play among them.
    /// What a game's system asks of one unit when something happens to it (decision 513: a quirk moving a need's
    /// thresholds, read as a need enters a zone), a few native calls, never a pass over every unit. False for no living
    /// entity.
    /// </summary>
    public bool Holds(SimId id, Ref<TraitEntry> trait)
    {
        var entity = Find(id);
        return !entity.IsNone && !trait.IsNone && _content.Holds(_world, entity, trait.Index);
    }

    /// <summary>
    /// True when a living entity has <paramref name="id"/>, as the last slot left them: what a system's pass asks of a
    /// unit an event names, which may be gone since (decision 513). One lookup.
    /// </summary>
    public bool IsAlive(SimId id) => !Find(id).IsNone;

    /// <summary>
    /// True when a living entity has <paramref name="id"/> or its spawn is asked already this tick (decisions 507 and
    /// 513): what a handler asks before it gives the unit a job, a unit spawned by an earlier command of the tick taking
    /// it at the slot right after it's made, its requests coming after its spawn's. The tick's requests scanned only for
    /// an id no living entity has.
    /// </summary>
    public bool IsAliveOrAsked(SimId id) => Target(id) is not null;

    /// <summary>
    /// True when the removal of <paramref name="id"/> is asked already for the next slot: what a handler or a pass asks
    /// before <see cref="Despawn"/>, which refuses a second, when two commands or two passes may name the same entity
    /// (decisions 507 and 512). Its entity still stands until the slot applies it, so a query still finds it meanwhile.
    /// A removal the first slot applied is no longer asked: in a pass, its id is neither alive nor asked for.
    /// </summary>
    public bool DespawnAsked(SimId id)
    {
        if (_despawns == 0)
            return false; // the common case, a tick of adds and removes: no scan
        foreach (ref readonly var request in _requests.AsSpan(0, _count))
        {
            if (request.Id == id.Value && request.Kind == RequestKind.Despawn)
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

    /// <summary>The system's first slot: what the tick's commands asked, applied, after which the game's systems' passes ask.</summary>
    void ISystem.Run(in Tick tick)
    {
        if (_phase != SpawnPhase.Commands)
        {
            throw new InvalidOperationException(
                "The Spawning system runs at its own slots, right after the commands and after the game's systems, run by the sim: never add it as a system nor run it (decisions 507 and 512)."
            );
        }
        _phase = SpawnPhase.Passes;
        Apply();
    }

    /// <summary>
    /// The system's second slot (decision 512): what the game's systems' passes asked, applied after the last of them and
    /// before Loum's own passes, so the stats, zones and grants see it on the tick it was asked. Nothing asks after it
    /// until the next tick. The sim's, after its first slot.
    /// </summary>
    internal void RunSecond()
    {
        _phase = SpawnPhase.Between;
        Apply();
    }

    /// <summary>Opens the asking for the tick's commands, on the thread its passes will ask on: the sim's, before it runs them.</summary>
    internal void OpenForCommands()
    {
        _phase = SpawnPhase.Commands;
        _thread = Environment.CurrentManagedThreadId;
    }

    /// <summary>Closes it, the tick ended: the sim's, whether it ended well or not.</summary>
    internal void Close()
    {
        _phase = SpawnPhase.Between;
        Clear(); // a tick that threw leaves no request for a later one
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
            Clear();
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
            Clear();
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
            case SpawnPhase.Passes when Environment.CurrentManagedThreadId == _thread:
                return;
            case SpawnPhase.Passes:
                throw new InvalidOperationException(
                    "A system's pass asks on the sim's thread, the one it runs on (decision 512): its rows' order is then the chunks', whatever the threads. Ask from the pass itself."
                );
            default:
                throw new InvalidOperationException(
                    "Nothing spawns, removes or changes an entity after the tick's second slot nor between two ticks (decisions 507 and 512): ask in a command's handler or a system's pass."
                );
        }
    }

    // A spawn of `prefab`, starting with `value` of `component` when it's given: its id, the sim's next.
    private SimId Ask(Entity prefab, ulong component, ReadOnlySpan<byte> value)
    {
        var state = _state.Read();
        var id = new SimId(state.NextSimId++);
        _state.Write(state);
        Push(id, RequestKind.Spawn, prefab, component, value);
        return id;
    }

    // The entity a component of `T` is added to or removed from as `id`: the living one, or none for one whose spawn is
    // asked this tick, made at the slot before any other request of its id. Refused for Loum's own components, which its
    // systems give and take, for an id neither alive nor asked for, and for one whose removal is asked: a change asked
    // after it would reach nothing, and one asked before it is applied first (decision 510).
    private Entity ChangeTarget<T>(SimId id)
        where T : unmanaged
    {
        if (typeof(T).Assembly == typeof(Spawning).Assembly)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is Loum's own: its systems give it and take it off, never a game's handler (decision 510)."
            );
        }
        return ChangeTarget(id);
    }

    // As ChangeTarget<T>, for a component Loum gives itself: a job's, through Assigning (decision 512).
    private Entity ChangeTarget(SimId id)
    {
        if (Target(id) is not { } target)
        {
            throw new InvalidOperationException(
                $"No entity alive or asked for has id {id.Value}: a component is added to or removed from one (decision 510)."
            );
        }
        if (DespawnAsked(id))
        {
            throw new InvalidOperationException(
                $"The removal of {id.Value} is asked already this tick: nothing is added to it nor removed from it after (decision 510). Ask DespawnAsked first."
            );
        }
        return target;
    }

    // The entity of `id`: the living one, none for one whose spawn is asked this tick, or null for neither. A spawn's
    // id is new, so no living entity holds it: the requests are scanned only when none is found.
    private Entity? Target(SimId id)
    {
        var alive = Find(id);
        if (!alive.IsNone)
            return alive;
        foreach (ref readonly var request in _requests.AsSpan(0, _count))
        {
            if (request.Id == id.Value && request.Kind == RequestKind.Spawn)
                return Entity.None;
        }
        return null;
    }

    // The prefab the entity of `id` is or will be made from: the living one's own (`alive`, its OwnPrefab, decision
    // 153), or the spawn's asked this tick when `alive` is none; none for an entity made from no prefab.
    private Entity PrefabOf(SimId id, Entity alive)
    {
        if (!alive.IsNone)
            return _world.TryLookup<OwnPrefab>(alive, out var own, out _) ? own.Prefab : Entity.None; // one native call
        foreach (ref readonly var request in _requests.AsSpan(0, _count))
        {
            if (request.Id == id.Value && request.Kind == RequestKind.Spawn)
                return request.Prefab;
        }
        return Entity.None;
    }

    // A request for `id`, with `value`'s bytes kept for the slot: a spawn of `on`, its prefab, or a change of `on`, the
    // living entity or none for one asked this tick.
    private void Push(SimId id, RequestKind kind, Entity on, ulong component, ReadOnlySpan<byte> value)
    {
        if (_used + value.Length > _values.Length)
            Array.Resize(ref _values, Math.Max(_values.Length * 2, _used + value.Length));
        value.CopyTo(_values.AsSpan(_used));
        var (prefab, target) = kind == RequestKind.Spawn ? (on, Entity.None) : (Entity.None, on);
        Queue(new Request(id.Value, _count, kind, prefab, target, component, _used, value.Length));
        _used += value.Length;
    }

    private void Queue(in Request request)
    {
        if (_count == _requests.Length)
            Array.Resize(ref _requests, _requests.Length * 2);
        if (_count > 0 && request.Id < _requests[_count - 1].Id)
            _unsorted = true;
        _requests[_count++] = request;
        if (request.Kind == RequestKind.Despawn)
            _despawns++;
    }

    // No request left: after the slot, and when a tick ends however it ends.
    private void Clear()
    {
        _count = 0;
        _used = 0;
        _despawns = 0;
        _unsorted = false;
        Assigning?.ClearAsks(); // its asks are this tick's, as the requests they ride on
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

    // The requests, in id order, those of one id in the order they were asked (D5): its spawn, asked when its id was
    // given, before any other, so a change or a removal of an id asked this tick reaches the entity just made.
    private void Apply()
    {
        if (_count == 0)
            return;
        var requests = _requests.AsSpan(0, _count);
        if (_unsorted) // asked in id order, commands sent so or a pass over rows in id order: already the slot's
            requests.Sort(static (a, b) => a.Id != b.Id ? a.Id.CompareTo(b.Id) : a.Order.CompareTo(b.Order));
        try
        {
            _bySimId.Reserve(requests[^1].Id); // the highest id asked: room before any entity is made, so none lacks a slot
            var made = Entity.None; // the last spawn's: what a later request of an id asked this tick reaches
            foreach (ref readonly var request in requests)
            {
                var entity = request.Target.IsNone ? made : request.Target;
                var value = _values.AsSpan(request.Offset, request.Size);
                switch (request.Kind)
                {
                    case RequestKind.Spawn:
                        var id = new SimId(request.Id);
                        _world.Spawn(request.Prefab, new Span<Entity>(ref made), new ReadOnlySpan<SimId>(in id));
                        _bySimId.Add(id, made);
                        if (request.Size > 0)
                            _world.SetBytes(made, request.Component, 0, value);
                        break;
                    case RequestKind.Despawn:
                        _world.Delete(entity);
                        _bySimId.Remove(new SimId(request.Id));
                        Assigning?.Removed(new SimId(request.Id)); // decision 512: its job, if any, goes with it
                        break;
                    case RequestKind.Notice:
                        Assigning!.Applied((int)request.Component); // !: only Assigning asks one
                        break;
                    case RequestKind.Add when request.Size > 0:
                        _world.SetBytes(entity, request.Component, 0, value); // added, or its value replaced
                        break;
                    case RequestKind.Add:
                        _world.AddId(entity, request.Component); // a tag: nothing done when it's held
                        break;
                    case RequestKind.Remove:
                        _world.RemoveId(entity, request.Component); // nothing done when it isn't held
                        break;
                    case RequestKind.SetBit or RequestKind.ClearBit:
                        FlipTag(entity, (int)request.Component, request.Kind == RequestKind.SetBit);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"A request of kind {request.Kind} has no way to be applied: give it its case in Apply."
                        );
                }
                if (Holding is not null && request.Kind is not (RequestKind.Despawn or RequestKind.Notice))
                {
                    var changed = request.Kind == RequestKind.Spawn ? made : entity;
                    if (_touched.Count == 0 || _touched[^1] != changed)
                        _touched.Add(changed); // an id's requests come together: each entity once, mostly
                }
            }
            // Decision 511: each changed unit's grants from what it holds now, its tags with them, after every change so
            // a trait another component or source gives stays when one goes.
            foreach (var entity in _touched)
            {
                if (_world.IsAlive(entity))
                    Holding!.Grant(entity); // !: touched only with it
            }
        }
        finally
        {
            _touched.Clear();
            Clear();
        }
    }

    // Decision 511: a code tag held as bits flipped in place, its bit in the tag words, no table moving.
    private void FlipTag(Entity entity, int bit, bool held)
    {
        var tags = _world.TagWords!.Value; // !: a code tag held as bits comes with the word set
        Span<ulong> words = stackalloc ulong[tags.Words];
        if (_world.HasWords(entity, tags))
            _world.GetWords(entity, tags, words);
        else
            words.Clear(); // an entity of no prefab: given the words now, once
        if (held)
            TraitBits.Set(words, bit);
        else
            TraitBits.Clear(words, bit);
        _world.SetWords(entity, tags, words);
    }

    // One request of `Id`: a spawn of `Prefab`, its starting value `Size` bytes at `Offset` of `Component`; the removal
    // of `Target`; or `Component` added to `Target`, with its value when it holds data, or removed from it; `Target` none
    // for an id asked this tick. `Order` is the asking's, which breaks an id's tie.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Request(
        long Id,
        int Order,
        RequestKind Kind,
        Entity Prefab,
        Entity Target,
        ulong Component,
        int Offset,
        int Size
    );

    private enum RequestKind : byte
    {
        Spawn,
        Despawn,
        Add,
        Remove,
        SetBit, // decision 511: a code tag held as bits, its bit in Component
        ClearBit,
        Notice, // decision 512: Assigning told its ask, numbered in Component, once the changes asked before it are applied
    }

    private enum SpawnPhase
    {
        Between,
        Commands,
        Passes,
    }
}
