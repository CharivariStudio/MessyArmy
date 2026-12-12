using System.Runtime.InteropServices;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The sim's jobs (decisions 512 and 513), every game's, as Spawning is: a system takes it from its setup
/// (<see cref="SystemSetup.Assigning"/>), registers its job's component (<see cref="Register{T}"/>), and its command's
/// handler gives a unit its job (<see cref="Assign{T}"/>); the job's system ends it once it's done
/// (<see cref="Complete{T}"/>), or drops it (<see cref="Cancel{T}"/>); the player takes away the job of the bottom layer,
/// the orders' (<see cref="Unassign"/>, handled here). Each job is a [State] tied to its <c>jobs:</c> entry by
/// <c>[Job]</c>, held on its entry's layer. Named for what it does (CSharpRules A6), not the section: <c>Jobs</c> is the
/// bake's handles' class.
/// </summary>
/// <remarks>
/// <para>
/// Layers (decision 513): the game declares them top first, <c>jobs: { layers: [ need, task ] }</c>. A unit holds at
/// most one job on each; the highest it holds is active, those under it paused, each keeping its component and the trait
/// its entry grants. An assignment replaces the job on its own layer only, and when the active job ends the next one
/// down resumes. Loum keeps one bit set on a unit holding a job, its active layer's (<c>Active.Task</c>, a [Tag] held as
/// bits), so a job system's query takes it and runs the active jobs only; Loum walks no one anywhere: a job system's pass
/// sends its unit off when its job is active, it isn't at its spot and isn't walking, the first walk and the way back
/// alike.
/// </para>
/// <para>
/// Every ask goes through Spawning's slot (decisions 507 and 510): the component is added or taken off there, the bits
/// flipped, in id order, and this service is told each of its asks right after the changes it rode on
/// (<see cref="Spawning.Notice"/>), so its index and its events (<see cref="JobStarted"/>, <see cref="JobEnded"/>) follow
/// the slot in order. A unit's asks of one tick see each other: a cancel after an assignment on the same tick takes the
/// new job off.
/// </para>
/// <para>
/// The index, <see cref="Of(SimId)"/> and <see cref="On"/>, is derived: filled again from the job components after a
/// load or a hot reload, never saved; the components and the bits are what's saved. It says what the last slot left:
/// during the commands of a tick, the tick before's.
/// </para>
/// <para>
/// A unit removed while on a job (<see cref="Spawning.Despawn"/>) leaves the index with no event: it ended none of
/// decision 512's three ways, and the snapshot no longer holds the unit.
/// </para>
/// </remarks>
public sealed class Assigning : ICommandHandler<Unassign>
{
    private readonly World _world;
    private readonly SimContent _content;
    private readonly Spawning _spawning;
    private readonly CommandQueue _commands;
    private readonly SimEvents _events;
    private readonly SimStateCell _state;

    [NotSimState("fixed when the sim is built: each job's component by its entry, then by its type")]
    private readonly JobKind[] _kinds;

    [NotSimState("fixed when the sim is built: looked up only (D2)")]
    private readonly Dictionary<Type, JobKind> _byType = [];

    [NotSimState("fixed when the sim is built: each layer's bit in the tags' words, top first")]
    private readonly int[] _bits;

    [NotSimState("fixed when the sim is built: each layer's place by its bit tag's type; looked up only (D2)")]
    private readonly Dictionary<Type, int> _layerOfTag = [];

    [NotSimState(
        "fixed at setup: the jobs registered, in order, so a system whose factory failed has its own forgotten"
    )]
    private readonly List<JobKind> _registrations = [];

    [NotSimState("the streams the first registration added, the sim's (decision 162)")]
    private Events<JobStarted>? _started;

    [NotSimState("the streams the first registration added, the sim's (decision 162)")]
    private Events<JobEnded>? _ended;

    [NotSimState("the sim's stream of rejections, added with the first registration")]
    private CommandRejections? _rejections;

    [NotSimState(
        "derived from the job components, filled again by a load: each unit's job on each layer, its kind, target and place in its crew; looked up only (D2)"
    )]
    private readonly Dictionary<(long Unit, int Layer), Held> _held = [];

    [NotSimState("derived: each unit holding a job, its active layer, the highest it holds; looked up only (D2)")]
    private readonly Dictionary<long, int> _active = [];

    [NotSimState("derived: who works on each target, by its crew's number; looked up only (D2)")]
    private readonly Dictionary<long, int> _crewOf = [];

    [NotSimState("derived: each crew's holders, by SimId then layer once sorted (when it's read), reused once emptied")]
    private JobHolder[][] _crews = [];

    [NotSimState("derived: whether each crew's holders are out of order since it was last read")]
    private bool[] _unsorted = [];

    [NotSimState("derived: how many holders each crew has")]
    private int[] _sizes = [];

    [NotSimState("derived: the crews emptied, given again first")]
    private int[] _free = [];

    [NotSimState("derived: how many of _free are free")]
    private int _frees;

    [NotSimState("scratch: this tick's asks, told back by the slot, none between ticks")]
    private Asked[] _asks = new Asked[8];

    [NotSimState("scratch: how many of _asks are asked")]
    private int _asked;

    [NotSimState(
        "scratch: each unit's job on a layer as this tick's asks leave it, its kind or -1; looked up only (D2)"
    )]
    private readonly Dictionary<(long Unit, int Layer), int> _pending = [];

    /// <summary>The sim's, made with it once its content is built.</summary>
    internal Assigning(
        World world,
        SimContent content,
        Spawning spawning,
        CommandQueue commands,
        SimEvents events,
        SimStateCell state
    )
    {
        _world = world;
        _content = content;
        _spawning = spawning;
        _commands = commands;
        _events = events;
        _state = state;
        _kinds = [.. content.Jobs];
        foreach (var kind in _kinds)
            _byType.Add(kind.Type, kind);
        var layers = content.JobLayers;
        _bits = new int[layers.Count];
        for (var l = 0; l < layers.Count; l++)
        {
            _bits[l] = world.BitsTagBitOf(layers[l].Index);
            _layerOfTag.Add(layers[l].Type, l);
        }
    }

    /// <summary>How many layers the data declares (decision 513): a job's <see cref="JobRef.Layer"/> is below it.</summary>
    public int Layers => _bits.Length;

    /// <summary>
    /// Registers <typeparamref name="T"/>, a job's component, at its system's setup: from then on it's assigned, and
    /// the sim publishes <see cref="JobStarted"/> and <see cref="JobEnded"/> and handles <see cref="Unassign"/>. A sim
    /// none of whose systems registers a job publishes neither, so its saves are as they were.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component (<c>[Job]</c>), or the sim has ticked: a system registers its job at its setup.</exception>
    public void Register<T>()
        where T : unmanaged, IJob
    {
        var kind = KindOf<T>();
        if (_state.Read().Tick > 0)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} is registered after the sim's first tick: a system registers its job at its setup, so every tick and save knows it (decision 512)."
            );
        }
        if (!kind.Registered)
        {
            kind.Registered = true;
            _registrations.Add(kind);
        }
        // Again on every registration: a system whose factory failed has its kinds and handlers forgotten (Sim.Add).
        _started = _events.Has<JobStarted>() ? _events.Of<JobStarted>() : _events.Add<JobStarted>();
        _ended = _events.Has<JobEnded>() ? _events.Of<JobEnded>() : _events.Add<JobEnded>();
        _rejections = new(
            _events.Has<CommandRejected>() ? _events.Of<CommandRejected>() : _events.Add<CommandRejected>()
        );
        if (!_commands.Handles<Unassign>())
            _commands.Add(this);
    }

    /// <summary>
    /// True when <paramref name="unit"/> holds every trait <typeparamref name="T"/>'s entry <c>requires</c>, as conditions
    /// read them (its own, its template's, its type's): what a job's handler asks before it assigns, and refuses on.
    /// False for no living unit.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component.</exception>
    public bool CanTake<T>(SimId unit)
        where T : unmanaged, IJob
    {
        var kind = KindOf<T>();
        var entity = _spawning.Find(unit);
        if (entity.IsNone)
            return false;
        foreach (var trait in kind.Requires)
        {
            if (!_content.Holds(_world, entity, trait))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Gives <paramref name="unit"/> <paramref name="job"/> at the Spawning slot of this tick, from a command's handler
    /// or a system's pass, on <typeparamref name="T"/>'s layer (decision 513): the job it holds there, if any, ends
    /// <c>replaced</c> first, then the new one starts, active when no job of the unit is above it, else paused under it;
    /// the unit's jobs on other layers stay. Its system checks what the job needs (<see cref="CanTake{T}"/>, its target)
    /// before.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered job's component; or Spawning refuses the ask: nothing asks now, no unit alive or asked for has that id, or its removal is asked (decisions 507 and 510); or, in a dev build, a job held has a target other than the one it was given (decision 512).</exception>
    public void Assign<T>(SimId unit, in T job)
        where T : unmanaged, IJob
    {
        var kind = KindOf<T>();
        if (!kind.Registered)
        {
            throw new InvalidOperationException(
                $"{typeof(T).Name} isn't registered: its system registers it at its setup, setup.Assigning().Register<{typeof(T).Name}>() (decision 512)."
            );
        }
#if LOUM_NAMES
        CheckTargets(unit);
#endif
        var layer = kind.Layer;
        var before = PendingActive(unit);
        var old = Current(unit, layer);
        if (old >= 0 && old != kind.Entry)
            _spawning.RemoveJob(unit, _kinds[old].Component); // another kind's component: the new one replaces none
        _spawning.AddJob(unit, job); // the same kind's: its value replaced
        _pending[(unit.Value, layer)] = kind.Entry;
        Flip(unit, before);
        Ask(unit, new Asked(unit, kind.Entry, layer, job.Target, Starts: true, JobEnd.Replaced));
    }

    /// <summary>
    /// Ends <paramref name="unit"/>'s <typeparamref name="T"/> job <c>cancelled</c> at the Spawning slot of this tick,
    /// whether it's active or paused: its system dropping it, or a game's order other than a job's taking it away.
    /// Nothing when the unit holds no <typeparamref name="T"/> job, as this tick's asks before leave it, or when its
    /// removal is asked: its jobs go with it. When it was the active one, the next one down resumes.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component; or Spawning refuses the ask: nothing asks now (decisions 507 and 510); or, in a dev build, a job held has a target other than the one it was given (decision 512).</exception>
    public void Cancel<T>(SimId unit)
        where T : unmanaged, IJob => End(unit, KindOf<T>(), JobEnd.Cancelled);

    /// <summary>
    /// Ends <paramref name="unit"/>'s <typeparamref name="T"/> job <c>completed</c>, active or paused (decision 513): its
    /// system saw it done, a site built while one of its builders eats. Asked from its pass, on the sim's thread, applied
    /// at Spawning's second slot, after the game's systems and before Loum's passes, so its grant goes on that tick
    /// (decision 512); from a command's handler, at the first. Nothing when it holds none, as <see cref="Cancel{T}"/>.
    /// When it was the active one, the next one down resumes.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="Cancel{T}"/>'s.</exception>
    public void Complete<T>(SimId unit)
        where T : unmanaged, IJob => End(unit, KindOf<T>(), JobEnd.Completed);

    /// <summary>
    /// <paramref name="unit"/>'s active job, the highest it holds (decision 513), its kind, target and layer, as the last
    /// Spawning slot left it; none when it holds none. A lookup a layer above it.
    /// </summary>
    public JobRef Of(SimId unit) => _active.TryGetValue(unit.Value, out var layer) ? Of(unit, layer) : default;

    /// <summary>
    /// <paramref name="unit"/>'s job on <paramref name="layer"/>, active or paused, as the last Spawning slot left it;
    /// none when it holds none there. One lookup.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="layer"/> is no layer of the data.</exception>
    public JobRef Of(SimId unit, int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, _bits.Length);
        return _held.TryGetValue((unit.Value, layer), out var held)
            ? new JobRef(_kinds[held.Kind].Ref, held.Target, layer)
            : default;
    }

    /// <summary>
    /// True when <paramref name="unit"/> holds a <typeparamref name="T"/> job, active or paused, as this tick's asks before
    /// leave it, else as the last slot did: what a system asks before it gives one, so two asks of one tick see each
    /// other (decision 513: one need seen to at a time).
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component.</exception>
    public bool Holds<T>(SimId unit)
        where T : unmanaged, IJob
    {
        var kind = KindOf<T>();
        return Current(unit, kind.Layer) == kind.Entry;
    }

    /// <summary>
    /// The layer of <paramref name="unit"/>'s active job (decision 513), as this tick's asks before leave it, else as the
    /// last slot did: what a handler asks before it starts a walk a job above would pause. -1 when it holds none.
    /// </summary>
    public int ActiveLayer(SimId unit) => PendingActive(unit);

    /// <summary>
    /// The layer of <typeparamref name="T"/> (decision 513), its place in <c>jobs.layers</c> from 0, the top one: a job's
    /// component's, its entry's <c>layer</c>, or a layer's bit tag's, <c>Active.Task</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is neither a job's component nor a layer's bit.</exception>
    public int LayerOf<T>()
        where T : unmanaged
    {
        if (_byType.TryGetValue(typeof(T), out var kind))
            return kind.Layer;
        return _layerOfTag.TryGetValue(typeof(T), out var layer)
            ? layer
            : throw new InvalidOperationException(
                $"{typeof(T).Name} is neither a job's component nor a job layer's bit (decisions 512 and 513)."
            );
    }

    /// <summary>
    /// The units holding a job on <paramref name="target"/>, by <see cref="SimId"/> then layer, each saying whether that
    /// job is its active one (decision 513), as the last Spawning slot left them: valid until the next slot changes a
    /// job, so a pass loops over it and asks <see cref="Complete{T}"/> of each. Progress counts the active ones, a crew
    /// every holder. A job on no target, <c>default</c> (a move order's), is in no crew. A crew changed since it was last
    /// read is sorted as it's read: joining and leaving one cost the same whatever its size.
    /// </summary>
    public ReadOnlySpan<JobHolder> On(SimId target)
    {
        if (!_crewOf.TryGetValue(target.Value, out var crew))
            return default;
        var holders = _crews[crew].AsSpan(0, _sizes[crew]);
        if (_unsorted[crew])
        {
            holders.Sort(ByUnit); // D5: a unit holds one job a layer, so no two holders tie
            for (var slot = 0; slot < holders.Length; slot++)
                Place(holders[slot], slot);
            _unsorted[crew] = false;
        }
        return holders;
    }

    /// <summary>The kind of <typeparamref name="T"/>, a job's component, as events and <see cref="Of(SimId)"/> carry it.</summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component.</exception>
    public Ref<JobEntry> KindRef<T>()
        where T : unmanaged, IJob => KindOf<T>().Ref;

    /// <inheritdoc/>
    /// <remarks>The bottom layer's job, the player's order (decision 513): a job above it is the unit's own.</remarks>
    void ICommandHandler<Unassign>.Handle(in Tick tick, in Command<Unassign> command)
    {
        var unit = command.Value.Unit;
        var bottom = _bits.Length - 1;
        var held = bottom < 0 ? -1 : Current(unit, bottom);
        if (held < 0)
        {
            var reason = _spawning.Find(unit).IsNone ? UnassignRefusal.NoSuchUnit : UnassignRefusal.NoJob;
            _rejections!.Reject(command.Stamp, (int)reason); // !: made by the registration that made this the handler
            return;
        }
        End(unit, _kinds[held], JobEnd.Cancelled);
    }

    /// <summary>The registered job kinds, by entry: the snapshot's, which reads each unit's job.</summary>
    internal IReadOnlyList<JobKind> Kinds => _kinds;

    /// <summary>
    /// Spawning's, at its slot: the ask numbered <paramref name="ask"/> applied, its component changed and its bits
    /// flipped. The unit's job on the ask's layer as the index holds it ends (<c>replaced</c> by an assignment), then the
    /// assigned one starts; then the unit's active layer is settled again.
    /// </summary>
    internal void Applied(int ask)
    {
        var (unit, kind, layer, target, starts, how) = _asks[ask];
        if (_held.Remove((unit.Value, layer), out var held))
        {
            Leave(held.Target, held.Slot);
            _ended?.Publish(new JobEnded(unit, _kinds[held.Kind].Ref, held.Target, how, layer)); // an assignment's: replaced
        }
        if (starts)
        {
            _held.Add(
                (unit.Value, layer),
                new Held(kind, target, Join(target, new JobHolder(unit, layer, Active: false)))
            ); // settled below
            _started?.Publish(new JobStarted(unit, _kinds[kind].Ref, target, layer));
        }
        Settle(unit);
    }

    /// <summary>Spawning's, at its slot: the entity of <paramref name="unit"/> removed, its jobs, if any, with it.</summary>
    internal void Removed(SimId unit)
    {
        if (!_active.Remove(unit.Value))
            return;
        for (var layer = 0; layer < _bits.Length; layer++)
        {
            if (_held.Remove((unit.Value, layer), out var held))
                Leave(held.Target, held.Slot);
        }
    }

    /// <summary>How many jobs systems registered so far: what <see cref="Forget"/> takes, the sim's, around a system's setup.</summary>
    internal int Registrations => _registrations.Count;

    /// <summary>
    /// The registrations made since there were <paramref name="count"/> forgotten: a system's whose factory failed, its
    /// streams and handlers forgotten by the sim with it, so no job of it is assigned, nor published into a stream gone.
    /// </summary>
    internal void Forget(int count)
    {
        for (var i = count; i < _registrations.Count; i++)
            _registrations[i].Registered = false;
        _registrations.RemoveRange(count, _registrations.Count - count);
        if (_registrations.Count > 0)
            return;
        _started = null; // added by the first registration, so forgotten with it
        _ended = null;
        _rejections = null;
    }

    /// <summary>Spawning's, as it clears its requests: the asks were this tick's.</summary>
    internal void ClearAsks()
    {
        _asked = 0;
        _pending.Clear();
    }

    /// <summary>
    /// The index filled again from the job components (decision 512): a load's, once its units are spawned, and so a
    /// hot reload's. False when a unit holds two jobs on one layer, which no sim saves.
    /// </summary>
    internal bool Fill()
    {
        _held.Clear();
        _active.Clear();
        _crewOf.Clear();
        _frees = 0;
        for (var crew = 0; crew < _sizes.Length; crew++)
        {
            _sizes[crew] = 0;
            _unsorted[crew] = false;
            Free(crew);
        }
        var holders = new List<(SimId Unit, SimId Target)>();
        var held = new List<(SimId Unit, int Layer, SimId Target)>(); // by kind, then each kind's rows: no dictionary walked (D2)
        foreach (var kind in _kinds)
        {
            holders.Clear();
            kind.Holders(_world, holders);
            foreach (var (unit, target) in holders)
            {
                if (!_held.TryAdd((unit.Value, kind.Layer), new Held(kind.Entry, target, -1)))
                    return false;
                _active[unit.Value] = _active.TryGetValue(unit.Value, out var active)
                    ? Math.Min(active, kind.Layer)
                    : kind.Layer;
                held.Add((unit, kind.Layer, target));
            }
        }
        foreach (var (unit, layer, target) in held)
        {
            var active = _active[unit.Value] == layer;
            Place(new JobHolder(unit, layer, active), Join(target, new JobHolder(unit, layer, active)));
            if (active)
                SetBits(unit, layer);
        }
        return true;
    }

    // Decision 513: the unit's layer bits set from the index, its active layer's alone, as a load fills it: a save's bits
    // are its own, but a tolerant load or a hot reload across a data edit (a kind moved to another layer, the layers
    // reordered) would leave them out of step with the jobs.
    private void SetBits(SimId unit, int layer)
    {
        var entity = _spawning.Find(unit);
        var tags = _world.TagWords!.Value; // !: a layer's bit is a tag held as bits, which comes with the word set
        Span<ulong> words = stackalloc ulong[tags.Words];
        if (_world.HasWords(entity, tags))
            _world.GetWords(entity, tags, words);
        else
            words.Clear();
        foreach (var bit in _bits)
            TraitBits.Clear(words, bit);
        TraitBits.Set(words, _bits[layer]);
        _world.SetWords(entity, tags, words);
    }

    private JobKind KindOf<T>()
        where T : unmanaged =>
        _byType.TryGetValue(typeof(T), out var kind)
            ? kind
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a job's component: tie it to its entry in the data's `jobs:`, [State, Job(Jobs.X)] (decision 512)."
            );

    // The kind of the job the unit holds on `layer` as this tick's asks leave it, else as the index does; -1 for none.
    private int Current(SimId unit, int layer)
    {
        if (_pending.TryGetValue((unit.Value, layer), out var kind))
            return kind;
        return _held.TryGetValue((unit.Value, layer), out var held) ? held.Kind : -1;
    }

    // The unit's active layer as this tick's asks leave it: the highest it holds a job on; -1 for none. A unit no ask
    // of this tick touched is the index's, one lookup.
    private int PendingActive(SimId unit)
    {
        if (_pending.Count == 0 || !AskedOf(unit))
            return _active.TryGetValue(unit.Value, out var active) ? active : -1;
        for (var layer = 0; layer < _bits.Length; layer++)
        {
            if (Current(unit, layer) >= 0)
                return layer;
        }
        return -1;
    }

    // True when an ask of this tick is the unit's.
    private bool AskedOf(SimId unit)
    {
        for (var layer = 0; layer < _bits.Length; layer++)
        {
            if (_pending.ContainsKey((unit.Value, layer)))
                return true;
        }
        return false;
    }

    // The bits follow the unit's active layer, which was `before` the ask just made: the old one's cleared, the new
    // one's set, so exactly one is set on a unit holding a job.
    private void Flip(SimId unit, int before)
    {
        var after = PendingActive(unit);
        if (after == before)
            return;
        if (before >= 0)
            _spawning.ClearLayerBit(unit, _bits[before]);
        if (after >= 0)
            _spawning.SetLayerBit(unit, _bits[after]);
    }

    private void End(SimId unit, JobKind kind, JobEnd how)
    {
#if LOUM_NAMES
        CheckTargets(unit);
#endif
        var layer = kind.Layer;
        if (Current(unit, layer) != kind.Entry || _spawning.DespawnAsked(unit))
            return;
        var before = PendingActive(unit);
        _spawning.RemoveJob(unit, kind.Component);
        _pending[(unit.Value, layer)] = -1;
        Flip(unit, before);
        Ask(unit, new Asked(unit, -1, layer, default, Starts: false, how));
    }

    // The unit's active layer settled from the index, and each of its holdings told whether it's the active one.
    private void Settle(SimId unit)
    {
        var top = -1;
        for (var layer = 0; layer < _bits.Length && top < 0; layer++)
        {
            if (_held.ContainsKey((unit.Value, layer)))
                top = layer;
        }
        if (top < 0)
        {
            _active.Remove(unit.Value);
            return;
        }
        _active[unit.Value] = top;
        for (var layer = top; layer < _bits.Length; layer++)
        {
            if (_held.TryGetValue((unit.Value, layer), out var held))
                Mark(held.Target, held.Slot, layer == top);
        }
    }

#if LOUM_NAMES
    // Decision 512: a job's target is fixed for its life, what the index the slot keeps and the events say; a system
    // writing it in the component would part the index from a load's, which a dev build says as the unit's jobs are
    // asked of. A job's steps are its other fields.
    private void CheckTargets(SimId unit)
    {
        Entity entity = default;
        for (var layer = 0; layer < _bits.Length; layer++)
        {
            if (_pending.ContainsKey((unit.Value, layer)) || !_held.TryGetValue((unit.Value, layer), out var held))
                continue; // asked of this tick: what the asks say, the component not changed yet
            if (entity.IsNone)
                entity = _spawning.Find(unit);
            if (entity.IsNone)
                return;
            var kind = _kinds[held.Kind];
            var target = kind.TargetOf(_world, entity);
            if (target != held.Target)
            {
                throw new InvalidOperationException(
                    $"Unit {unit.Value}'s {kind.Type.Name} works on {target.Value}, but it was given on {held.Target.Value}: a job's target is fixed for its life, another target another Assign; its steps are its other fields (decision 512)."
                );
            }
        }
    }
#endif

    // Keeps the ask and has Spawning tell it back at the slot, right after the changes asked before it.
    private void Ask(SimId unit, in Asked ask)
    {
        if (_asked == _asks.Length)
            Array.Resize(ref _asks, _asks.Length * 2);
        _spawning.Notice(unit, _asked);
        _asks[_asked++] = ask;
    }

    // The holder added at the end of the target's crew, its place returned; -1 for no target (a move order's), in no
    // crew. Constant time whatever the crew's size: a crew is sorted when it's read (`On`), and marked out of order
    // when a holder comes after one that sorts later.
    private int Join(SimId target, JobHolder holder)
    {
        if (target == default)
            return -1;
        if (!_crewOf.TryGetValue(target.Value, out var crew))
        {
            crew = Crew();
            _crewOf.Add(target.Value, crew);
        }
        var holders = _crews[crew];
        var size = _sizes[crew];
        if (size == holders.Length)
        {
            Array.Resize(ref holders, holders.Length * 2);
            _crews[crew] = holders;
        }
        if (size > 0 && ByUnit(holder, holders[size - 1]) < 0)
            _unsorted[crew] = true;
        holders[size] = holder;
        _sizes[crew] = size + 1;
        return size;
    }

    // D5: a crew's order, by SimId then layer; a unit holds one job a layer, so no two holders tie.
    private static int ByUnit(JobHolder a, JobHolder b) =>
        a.Unit.Value != b.Unit.Value ? a.Unit.Value.CompareTo(b.Unit.Value) : a.Layer.CompareTo(b.Layer);

    // The holder at `slot` of the target's crew taken out, the crew's last moved into its place (its own place told to
    // the index) and the crew marked out of order, or the crew freed once empty. Constant time.
    private void Leave(SimId target, int slot)
    {
        if (slot < 0 || !_crewOf.TryGetValue(target.Value, out var crew))
            return;
        var holders = _crews[crew];
        var last = --_sizes[crew];
        if (slot != last)
        {
            holders[slot] = holders[last];
            Place(holders[slot], slot);
            _unsorted[crew] = true;
        }
        if (last > 0)
            return;
        _crewOf.Remove(target.Value);
        _unsorted[crew] = false;
        Free(crew);
    }

    // The holder at `slot` of the target's crew told whether its job is its unit's active one.
    private void Mark(SimId target, int slot, bool active)
    {
        if (slot < 0 || !_crewOf.TryGetValue(target.Value, out var crew))
            return;
        var holders = _crews[crew];
        holders[slot] = holders[slot] with { Active = active };
    }

    // The index told `holder`'s place in its crew, its unit's job on its layer.
    private void Place(JobHolder holder, int slot)
    {
        var key = (holder.Unit.Value, holder.Layer);
        _held[key] = _held[key] with { Slot = slot };
    }

    // A crew's number, an emptied one first, else a new one.
    private int Crew()
    {
        if (_frees > 0)
            return _free[--_frees];
        var crew = _crews.Length;
        Array.Resize(ref _crews, Math.Max(8, crew * 2));
        Array.Resize(ref _sizes, _crews.Length);
        Array.Resize(ref _unsorted, _crews.Length);
        for (var made = crew; made < _crews.Length; made++)
            _crews[made] = new JobHolder[4];
        for (var made = _crews.Length - 1; made > crew; made--)
            Free(made); // the rest kept for later, the lowest given last
        return crew;
    }

    private void Free(int crew)
    {
        if (_frees == _free.Length)
            Array.Resize(ref _free, Math.Max(8, _free.Length * 2));
        _free[_frees++] = crew;
    }

    // One ask of this tick on one layer: a job started, `Kind` its entry, `Target` what it works on, the one held there
    // before ending replaced; or the job held there ending `How`.
    private readonly record struct Asked(SimId Unit, int Kind, int Layer, SimId Target, bool Starts, JobEnd How);

    // A unit's job on one layer as the index holds it: its kind, its target, and its place in that target's crew, -1
    // for no target.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Held(int Kind, SimId Target, int Slot);
}
