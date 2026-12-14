using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// The sim's state as a presenter reads it, built again after each frame's ticks: what to draw comes from here, never
/// from the live sim. Each entity it has seen has a slot, a number from 0 below <see cref="Count"/>, kept for the whole
/// session. Its values come in channels, one value per slot (<see cref="Templates"/>, <see cref="Component{T}"/>,
/// <see cref="Jobs"/>), each with the slots whose value changed since the snapshot before, so a view updates only
/// those; the map's changes come in <see cref="Map"/>, the player's orders the sim refused in
/// <see cref="Rejections"/>. Read it from the session's <see cref="SimSession.Snapshot"/>,
/// after the frame's last <see cref="SimSession.Step"/>: a second step in a frame leaves only its own changes.
/// </summary>
/// <remarks>
/// #104; "Output: events and the snapshot" and "Reading the snapshot" in Docs/Architecture.md. Built at most once per
/// tick, after a frame's steps, as flat columns, one per channel, indexed by an entity's slot, each with the slots
/// whose value changed since the snapshot before; and the game's map's changes, its door opened by the first snapshot
/// (decisions 506 and 517). Building it allocates nothing, but for its columns growing past the most entities seen so far, and
/// the map's changes past the most a snapshot took.
/// </remarks>
/// <example>
/// Each unit's position, drawn between the last two ticks:
/// <code source="Docs/Presenter/Snippets/SnapshotChannels.cs" region="Positions" lang="csharp"/>
/// The jobs started in the frame's ticks, and each unit's active job:
/// <code source="Docs/Presenter/Snippets/SnapshotChannels.cs" region="Jobs" lang="csharp"/>
/// The units holding a named trait:
/// <code source="Docs/Presenter/Snippets/SnapshotChannels.cs" region="Traits" lang="csharp"/>
/// </example>
public sealed class Snapshot
{
    private readonly Sim _sim;
    private readonly int _perSecond;
    private readonly SnapshotSlots _slots = new();
    private readonly List<Channel> _channels = [];
    private readonly Dictionary<Type, Channel> _components = []; // each component's one channel; looked up only (D2)
    private readonly JobMoments _moments; // decision 512: the job events since the snapshot before
    private readonly SnapshotRejections _rejections; // decision 515: the player's, since the snapshot before
    private readonly Channel<UnitJob>[] _jobs; // decision 513: each layer's, top first
    private SnapshotTraits? _traits; // decision 512: made when first asked, a pass over every unit a snapshot
    private bool _previousTaken;
    private bool _built;

    /// <summary>
    /// The snapshot of <paramref name="sim"/>, with its template channel, and <paramref name="player"/>'s rejections,
    /// their commands' kinds from <paramref name="sent"/>; built by its session.
    /// </summary>
    internal Snapshot(Sim sim, ContentLooks looks, int player, SentKinds sent)
    {
        _sim = sim;
        _perSecond = sim.Content.Data.TicksPerSecond;
        Templates = Add(new TemplateSource(looks.Templates));
        var layers = new Channel<UnitJob>[sim.Assigning.Layers];
        for (var layer = 0; layer < layers.Length; layer++)
        {
            var on = layer;
            JobKind[] kinds = [.. sim.Assigning.Kinds.AsValueEnumerable().Where(kind => kind.Layer == on)];
            layers[layer] = Add(new JobSource(kinds, _slots));
        }
        _jobs = layers;
        JobMoments? moments = null;
        sim.Watch(setup => moments = new JobMoments(setup));
        _moments = moments!; // !: Watch made it, or threw
        SnapshotRejections? rejections = null;
        sim.Watch(setup => rejections = new SnapshotRejections(setup, player, sent));
        _rejections = rejections!; // !: Watch made it, or threw
    }

    /// <summary>
    /// The game's time at this snapshot, that of the tick it was built after: unchanged after a frame that ran no tick.
    /// </summary>
    public SimTime Time { get; private set; }

    /// <summary>
    /// How many entities the snapshot has seen since the session started, the removed ones included: every slot is a
    /// number from 0 below it. A view sizes its arrays by it.
    /// </summary>
    public int Count => _slots.Count;

    /// <summary>
    /// Each entity's template, the data entry it was made from (a unit type, a building), as its number in
    /// <see cref="ContentLooks"/>: the session's <see cref="SimSession.Looks"/> gives that template's colors and the
    /// entry above it, a unit type's faction say. An entity made from no entry holds <see cref="ContentLooks.None"/>.
    /// </summary>
    /// <remarks>#104.</remarks>
    public Channel<int> Templates { get; }

    /// <summary>
    /// How many job layers the game's data declares: a unit holds one job at most on each, and <see cref="Jobs"/> takes
    /// a layer from 0 below this.
    /// </summary>
    /// <remarks>Decision 513.</remarks>
    public int JobLayers => _jobs.Length;

    /// <summary>
    /// Each unit's job on one layer: what kind of job it is and what it works on, its target's slot. A unit with no job
    /// on that layer has no value there (<see cref="Channel{T}.Has"/> false); <see cref="Channel{T}.Changed"/> lists
    /// the units whose job there started, ended or changed. Which layer's job a unit is doing now is
    /// <see cref="ActiveLayer"/>.
    /// </summary>
    /// <remarks>Decisions 512 and 513.</remarks>
    /// <param name="layer">The layer, by its place in the data's <c>jobs.layers</c>, from 0, the top one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="layer"/> is no layer of the data.</exception>
    public Channel<UnitJob> Jobs(int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, _jobs.Length);
        return _jobs[layer];
    }

    /// <summary>
    /// The layer of the job the unit in <paramref name="slot"/> is doing now: the highest layer it holds a job on,
    /// "eating at kitchen 9" over "then: build warehouse 40". -1 when it holds no job: the unit is available.
    /// </summary>
    /// <remarks>Decision 513.</remarks>
    public int ActiveLayer(int slot)
    {
        for (var layer = 0; layer < _jobs.Length; layer++)
        {
            if (_jobs[layer].Has(slot))
                return layer;
        }
        return -1;
    }

    /// <summary>
    /// Each unit's named traits, as the game's data names them (<c>builder</c>), for a UI's filters: which units may
    /// take a job. Made the first time it's asked for, filled at once, then built with the other channels.
    /// </summary>
    /// <remarks>Decision 512.</remarks>
    public SnapshotTraits Traits
    {
        get
        {
            if (_traits is not null)
                return _traits;
            var traits = new SnapshotTraits(_sim);
            if (_built)
                traits.Copy(_slots, previousTaken: false);
            _channels.Add(traits);
            return _traits = traits;
        }
    }

    /// <summary>
    /// No slot: what a job's target or unit is when no snapshot has held its entity, a target that never existed, or
    /// one made and removed within a frame. An entity removed after a snapshot held it keeps its slot, whose channels
    /// then hold no value.
    /// </summary>
    public const int NoSlot = -1;

    /// <summary>
    /// The jobs that started during the ticks this snapshot covers, in order: the moments, for a log line or a sound.
    /// Empty after a frame that ran no tick. What a unit holds is <see cref="Jobs"/>.
    /// </summary>
    /// <remarks>Decision 512's <c>JobStarted</c> events.</remarks>
    public ReadOnlySpan<JobMoment> JobsStarted => _moments.Started;

    /// <summary>
    /// The jobs that ended during the ticks this snapshot covers, in order, each saying how: completed, cancelled or
    /// replaced. Empty after a frame that ran no tick.
    /// </summary>
    /// <remarks>Decision 512's <c>JobEnded</c> events.</remarks>
    public ReadOnlySpan<JobMoment> JobsEnded => _moments.Ended;

    /// <summary>
    /// The player's commands the sim refused during the ticks this snapshot covers, in the order it refused them: each
    /// says which order it answers, the number <see cref="SimSession.Send{T}"/> returned, and why. Read it every frame,
    /// after the frame's last step, to tell the player why an order did nothing, or to undo what was shown ahead of
    /// the answer. Empty after a frame that ran no tick. A command is refused in the frame whose ticks include the one
    /// it ran on (Messy refuses a move no route answers there too); a game that refuses one some ticks later has it
    /// come in a later frame's list, by the same number. For one order of your own, <see cref="Rejected{TRefusal}"/>.
    /// </summary>
    /// <remarks>
    /// Decision 515: the sim's <c>CommandRejected</c> events of the session's player, another player's never. Between
    /// two snapshots the last 1024 are kept, the oldest dropped first. Building it allocates nothing, but for the list
    /// growing past the most a snapshot took.
    /// </remarks>
    /// <example>
    /// Every rejection said in one loop, a move's own reaction in it, and the answer to one order its sender kept:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Rejection" lang="csharp"/>
    /// </example>
    public ReadOnlySpan<Rejection> Rejections => _rejections.Taken;

    /// <summary>
    /// Whether the order sent as <paramref name="sequence"/>, the number <see cref="SimSession.Send{T}"/> returned, was
    /// refused during the ticks this snapshot covers, and why, as its command's refusal enum: for the code that sent
    /// it, <c>Rejected(order, out PlaceRefusal why)</c>, the enum inferred from the variable. False for an order that
    /// ran, that waits for its tick, or that was refused in another frame. Allocates nothing for a reason its enum
    /// declares.
    /// </summary>
    /// <remarks>Decision 515: a search of <see cref="Rejections"/>, a frame's few.</remarks>
    /// <typeparam name="TRefusal">The order's refusal enum, Messy's <c>PlaceRefusal</c> say.</typeparam>
    /// <param name="sequence">The order's number, as <see cref="SimSession.Send{T}"/> returned it.</param>
    /// <param name="reason">Why it was refused, when it was; its default otherwise.</param>
    /// <returns>
    /// True when this snapshot holds the order's rejection, its reason a <typeparamref name="TRefusal"/>.
    /// </returns>
    public bool Rejected<TRefusal>(long sequence, out TRefusal reason)
        where TRefusal : struct, Enum
    {
        foreach (var rejection in _rejections.Taken)
        {
            if (rejection.Sequence == sequence)
                return rejection.Is(out reason);
        }
        reason = default;
        return false;
    }

    /// <summary>
    /// How many times the snapshot has been built or emptied, one more each step of its session: a reader of the
    /// change lists called twice for one step tells it has read them.
    /// </summary>
    internal long Frame { get; private set; }

    /// <summary>
    /// What changed on the game's map since the snapshot before, its moments: a terrain edited, an object placed or
    /// taken off. Built with the channels, so the units and the map's changes always come from the same tick. A view
    /// asks the map again when they say it changed (<see cref="TilesOf"/>, <see cref="PlacedOf"/>); what can't change
    /// about it is the session's <see cref="SimSession.Map"/>.
    /// </summary>
    /// <remarks>Decisions 506 and 517.</remarks>
    public SnapshotMap Map { get; } = new();

    /// <summary>
    /// A channel of one of the game's component types, <typeparamref name="T"/>, for every entity that holds one: a
    /// unit's position, say. Filled at once; asking again gives the same channel, so ask once and keep it. It holds
    /// only what each entity owns: a value its entities share from their template isn't in it.
    /// </summary>
    /// <remarks>
    /// A value shared from the prefab is a <c>[SharedFixed]</c> or a <c>[SharedState]</c>. Generated channels
    /// (<c>Channels.*</c>), planned for m2b and moved to m2c, aren't written yet.
    /// </remarks>
    /// <typeparam name="T">The component: Messy's <c>Position</c>, say.</typeparam>
    public Channel<T> Component<T>()
        where T : unmanaged, IEquatable<T>
    {
        if (_components.TryGetValue(typeof(T), out var made))
            return (Channel<T>)made;
        var channel = Add(new ComponentSource<T>());
        _components.Add(typeof(T), channel);
        return channel;
    }

    /// <summary>
    /// The id of the entity in <paramref name="slot"/>, its <see cref="SimId"/>: what a command sent with
    /// <see cref="SimSession.Send{T}"/> names it by.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No entity has that slot.</exception>
    public SimId IdOf(int slot) => _slots.IdOf(slot);

    /// <summary>
    /// The slot of the entity whose id is <paramref name="id"/>, <see cref="IdOf"/>'s other way: where a query's answer
    /// names a unit, <see cref="CrewMember.Unit"/> say, the slot its channels hold it at. <see cref="NoSlot"/> when no
    /// snapshot has held it: made and removed within a frame, or made since this snapshot was built.
    /// </summary>
    public int SlotOf(SimId id) => SlotOrNone(_slots, id);

    /// <summary>The slots whose entity is in the snapshot: every slot from 0 below <see cref="Count"/>.</summary>
    internal SnapshotSlots Slots => _slots;

    /// <summary>
    /// The slot of <paramref name="id"/>, or <see cref="NoSlot"/> when no snapshot has held its entity: a value naming an
    /// entity (a job's target) gives no slot of its own, so every slot holds an entity a channel has seen.
    /// </summary>
    internal static int SlotOrNone(SnapshotSlots slots, SimId id) => slots.TryGetSlot(id, out var slot) ? slot : NoSlot;

    /// <summary>A channel of one stat's value, by its key's entity, in sim units (#104's tests).</summary>
    internal Channel<int> Stat(Entity key) => Add(new StatSource(key));

    /// <summary>
    /// Adds a channel read from <paramref name="source"/>, filled at once once a snapshot is built: every entity is new
    /// to it, so in its change list, its previous value its current one.
    /// </summary>
    internal Channel<T> Add<T>(IChannelSource<T> source)
        where T : unmanaged, IEquatable<T>
    {
        var channel = new Channel<T>(_sim.World, source);
        if (_built)
            channel.Copy(_slots, previousTaken: false);
        _channels.Add(channel);
        return channel;
    }

    /// <summary>Reads the tick before the frame's last into each channel's previous column: before that last step.</summary>
    internal void TakePrevious()
    {
        foreach (var channel in _channels)
            channel.TakePrevious(_slots);
        _previousTaken = true;
    }

    /// <summary>
    /// Empties every channel's change list: after a frame that ran no tick. The map's are those it recorded since,
    /// none since no tick ran.
    /// </summary>
    internal void ClearChanges()
    {
        foreach (var channel in _channels)
            channel.ClearChanges();
        _moments.Clear();
        _rejections.Clear();
        Map.Take();
        Frame++;
    }

    /// <summary>Copies every channel from the sim, with what changed: after a frame's steps.</summary>
    internal void Build()
    {
        foreach (var channel in _channels)
            channel.Copy(_slots, _previousTaken);
        _moments.Take(_slots);
        _rejections.Take();
        if (_built)
            Map.Take();
        else
            Map.Open(_sim); // decisions 506 and 517: the door opened, the map's fixed facts read once
        _previousTaken = false;
        _built = true;
        Frame++;
        Time = new SimTime(_sim.Tick, _perSecond);
    }

    /// <summary>Frees every channel's query, and closes the map's door.</summary>
    internal void Free()
    {
        foreach (var channel in _channels)
            channel.Free();
        Map.Close();
    }
}
