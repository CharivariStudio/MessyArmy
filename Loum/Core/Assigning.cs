using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// The sim's jobs (decision 512), every game's, as Spawning is: a system takes it from its setup
/// (<see cref="SystemSetup.Assigning"/>), registers its job's component (<see cref="Register{T}"/>), and its command's
/// handler gives a unit its job (<see cref="Assign{T}"/>), the unit's old one ending <c>replaced</c>; any other order of
/// the player's takes it away (<see cref="Cancel"/>, the <see cref="Unassign"/> command it handles itself); the job's
/// system ends it once it's done (<see cref="Complete"/>). A unit holds at most one job, a [State] tied to its
/// <c>jobs:</c> entry by <c>[Job]</c>, so no game code names another system's job: <c>Walking</c> cancels whatever a
/// unit holds. Named for what it does (CSharpRules A6), not the section: <c>Jobs</c> is the bake's handles' class.
/// </summary>
/// <remarks>
/// <para>
/// Every ask goes through Spawning's slot (decisions 507 and 510): the component is added or taken off there, in id
/// order, and this service is told each of its asks right after the changes it rode on (<see cref="Spawning.Notice"/>),
/// so its index and its events (<see cref="JobStarted"/>, then <see cref="JobEnded"/>) follow the slot in order. A
/// unit's asks of one tick see each other: a cancel after an assignment on the same tick takes the new job off.
/// </para>
/// <para>
/// The index, <see cref="Of"/> and <see cref="On"/>, is derived: filled again from the job components after a load or
/// a hot reload, never saved; the components are what's saved. It says what the last slot left: during the commands
/// of a tick, the tick before's.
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
        "derived from the job components, filled again by a load: each unit's kind and target; looked up only (D2)"
    )]
    private readonly Dictionary<long, (int Kind, SimId Target)> _byUnit = [];

    [NotSimState("derived: who works on each target, by its crew's number; looked up only (D2)")]
    private readonly Dictionary<long, int> _crewOf = [];

    [NotSimState("derived: each crew's units by SimId, reused once emptied")]
    private SimId[][] _crews = [];

    [NotSimState("derived: how many units each crew holds")]
    private int[] _sizes = [];

    [NotSimState("derived: the crews emptied, given again first")]
    private int[] _free = [];

    [NotSimState("derived: how many of _free are free")]
    private int _frees;

    [NotSimState("scratch: this tick's asks, told back by the slot, none between ticks")]
    private Asked[] _asks = new Asked[8];

    [NotSimState("scratch: how many of _asks are asked")]
    private int _asked;

    [NotSimState("scratch: each unit's job as this tick's asks leave it, its kind or -1; looked up only (D2)")]
    private readonly Dictionary<long, int> _pending = [];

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
    }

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
    /// Gives <paramref name="unit"/> <paramref name="job"/> at the Spawning slot of this tick, from a command's handler:
    /// the job it holds then, if any, ends <c>replaced</c> first, then the new one starts. Its system checks what the
    /// job needs (<see cref="CanTake{T}"/>, its target) before.
    /// </summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered job's component; or Spawning refuses the ask: nothing asks now, no unit alive or asked for has that id, or its removal is asked (decisions 507 and 510); or, in a dev build, the job held has a target other than the one it was given (decision 512).</exception>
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
        CheckTarget(unit);
#endif
        var old = Current(unit);
        if (old >= 0 && old != kind.Entry)
            _spawning.RemoveJob(unit, _kinds[old].Component); // another kind's component: the new one replaces none
        _spawning.AddJob(unit, job); // the same kind's: its value replaced
        Ask(unit, new Asked(unit, kind.Entry, job.Target, Starts: true, JobEnd.Replaced));
    }

    /// <summary>
    /// Ends <paramref name="unit"/>'s job <c>cancelled</c> at the Spawning slot of this tick: what any order of the
    /// player's but a job's own does first (a move, <see cref="Unassign"/>), the last order winning. Nothing when it
    /// holds none, as this tick's asks before leave it, or when its removal is asked: its job goes with it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Spawning refuses the ask: nothing asks now (decisions 507 and 510); or, in a dev build, the job held has a target other than the one it was given (decision 512).</exception>
    public void Cancel(SimId unit) => End(unit, JobEnd.Cancelled);

    /// <summary>
    /// Ends <paramref name="unit"/>'s job <c>completed</c>: its system saw it done (a site built). Asked from its pass,
    /// on the sim's thread, applied at Spawning's second slot, after the game's systems and before Loum's passes, so its
    /// grant goes on that tick (decision 512); from a command's handler, at the first. Nothing when it holds none, as
    /// <see cref="Cancel"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Spawning refuses the ask: nothing asks now (decisions 507 and 510); or, in a dev build, the job held has a target other than the one it was given (decision 512).</exception>
    public void Complete(SimId unit) => End(unit, JobEnd.Completed);

    /// <summary>
    /// <paramref name="unit"/>'s job, its kind and target, as the last Spawning slot left it; none when it holds none.
    /// One lookup.
    /// </summary>
    public JobRef Of(SimId unit) =>
        _byUnit.TryGetValue(unit.Value, out var held) ? new JobRef(_kinds[held.Kind].Ref, held.Target) : default;

    /// <summary>
    /// The units whose job works on <paramref name="target"/>, by <see cref="SimId"/>, as the last Spawning slot left
    /// them: valid until the next slot changes a job, so a pass loops over it and asks <see cref="Complete"/> of each.
    /// </summary>
    public ReadOnlySpan<SimId> On(SimId target) =>
        _crewOf.TryGetValue(target.Value, out var crew) ? _crews[crew].AsSpan(0, _sizes[crew]) : default;

    /// <summary>The kind of <typeparamref name="T"/>, a job's component, as events and <see cref="Of"/> carry it.</summary>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a job's component.</exception>
    public Ref<JobEntry> KindRef<T>()
        where T : unmanaged, IJob => KindOf<T>().Ref;

    /// <inheritdoc/>
    void ICommandHandler<Unassign>.Handle(in Tick tick, in Command<Unassign> command)
    {
        var unit = command.Value.Unit;
        if (Current(unit) < 0)
        {
            var reason = _spawning.Find(unit).IsNone ? UnassignRefusal.NoSuchUnit : UnassignRefusal.NoJob;
            _rejections!.Reject(command.Stamp, (int)reason); // !: made by the registration that made this the handler
            return;
        }
        Cancel(unit);
    }

    /// <summary>The registered job kinds, by entry: the snapshot's, which reads each unit's job.</summary>
    internal IReadOnlyList<JobKind> Kinds => _kinds;

    /// <summary>
    /// Spawning's, at its slot: the ask numbered <paramref name="ask"/> applied, its component changed. The unit's job
    /// as the index holds it ends (<c>replaced</c> by an assignment), then the assigned one starts.
    /// </summary>
    internal void Applied(int ask)
    {
        var (unit, kind, target, starts, how) = _asks[ask];
        if (_byUnit.Remove(unit.Value, out var held))
        {
            Leave(held.Target, unit);
            _ended?.Publish(new JobEnded(unit, _kinds[held.Kind].Ref, held.Target, how)); // an assignment's: replaced
        }
        if (!starts)
            return;
        _byUnit.Add(unit.Value, (kind, target));
        Join(target, unit);
        _started?.Publish(new JobStarted(unit, _kinds[kind].Ref, target));
    }

    /// <summary>Spawning's, at its slot: the entity of <paramref name="unit"/> removed, its job, if any, with it.</summary>
    internal void Removed(SimId unit)
    {
        if (_byUnit.Remove(unit.Value, out var held))
            Leave(held.Target, unit);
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
    /// hot reload's. False when a unit holds two jobs, which no sim saves.
    /// </summary>
    internal bool Fill()
    {
        _byUnit.Clear();
        _crewOf.Clear();
        _frees = 0;
        for (var crew = 0; crew < _sizes.Length; crew++)
        {
            _sizes[crew] = 0;
            Free(crew);
        }
        var held = new List<(SimId Unit, SimId Target)>();
        foreach (var kind in _kinds)
        {
            held.Clear();
            kind.Holders(_world, held);
            foreach (var (unit, target) in held)
            {
                if (!_byUnit.TryAdd(unit.Value, (kind.Entry, target)))
                    return false;
                Join(target, unit);
            }
        }
        return true;
    }

    private JobKind KindOf<T>()
        where T : unmanaged, IJob =>
        _byType.TryGetValue(typeof(T), out var kind)
            ? kind
            : throw new InvalidOperationException(
                $"{typeof(T).Name} isn't a job's component: tie it to its entry in the data's `jobs:`, [State, Job(Jobs.X)] (decision 512)."
            );

    // The kind of the job the unit holds as this tick's asks leave it, else as the index does; -1 for none.
    private int Current(SimId unit)
    {
        if (_pending.TryGetValue(unit.Value, out var kind))
            return kind;
        return _byUnit.TryGetValue(unit.Value, out var held) ? held.Kind : -1;
    }

    private void End(SimId unit, JobEnd how)
    {
#if LOUM_NAMES
        CheckTarget(unit);
#endif
        var old = Current(unit);
        if (old < 0 || _spawning.DespawnAsked(unit))
            return;
        _spawning.RemoveJob(unit, _kinds[old].Component);
        Ask(unit, new Asked(unit, -1, default, Starts: false, how));
    }

#if LOUM_NAMES
    // Decision 512: a job's target is fixed for its life, what the index the slot keeps and the events say; a system
    // writing it in the component would part the index from a load's, which a dev build says as the job's asked of. A
    // job's steps are its other fields.
    private void CheckTarget(SimId unit)
    {
        if (_pending.ContainsKey(unit.Value) || !_byUnit.TryGetValue(unit.Value, out var held))
            return; // asked of this tick: what the asks say, the component not changed yet
        var entity = _spawning.Find(unit);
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
#endif

    // Keeps the ask and has Spawning tell it back at the slot, right after the changes asked before it.
    private void Ask(SimId unit, in Asked ask)
    {
        if (_asked == _asks.Length)
            Array.Resize(ref _asks, _asks.Length * 2);
        _spawning.Notice(unit, _asked);
        _asks[_asked++] = ask;
        _pending[unit.Value] = ask.Starts ? ask.Kind : -1;
    }

    // The unit added to the target's crew, kept in SimId order (D5).
    private void Join(SimId target, SimId unit)
    {
        if (!_crewOf.TryGetValue(target.Value, out var crew))
        {
            crew = Crew();
            _crewOf.Add(target.Value, crew);
        }
        var units = _crews[crew];
        var size = _sizes[crew];
        if (size == units.Length)
        {
            Array.Resize(ref units, units.Length * 2);
            _crews[crew] = units;
        }
        var at = size;
        while (at > 0 && units[at - 1].Value > unit.Value)
        {
            units[at] = units[at - 1];
            at--;
        }
        units[at] = unit;
        _sizes[crew] = size + 1;
    }

    // The unit taken out of the target's crew, the crew freed once empty.
    private void Leave(SimId target, SimId unit)
    {
        if (!_crewOf.TryGetValue(target.Value, out var crew))
            return;
        var units = _crews[crew];
        var size = _sizes[crew];
        var at = 0;
        while (at < size && units[at] != unit)
            at++;
        if (at == size)
            return;
        Array.Copy(units, at + 1, units, at, size - at - 1);
        _sizes[crew] = --size;
        if (size > 0)
            return;
        _crewOf.Remove(target.Value);
        Free(crew);
    }

    // A crew's number, an emptied one first, else a new one.
    private int Crew()
    {
        if (_frees > 0)
            return _free[--_frees];
        var crew = _crews.Length;
        Array.Resize(ref _crews, Math.Max(8, crew * 2));
        Array.Resize(ref _sizes, _crews.Length);
        for (var made = crew; made < _crews.Length; made++)
            _crews[made] = new SimId[4];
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

    // One ask of this tick: a job started, `Kind` its entry, `Target` what it works on, the one held before ending
    // replaced; or the job held ending `How`.
    private readonly record struct Asked(SimId Unit, int Kind, SimId Target, bool Starts, JobEnd How);
}
