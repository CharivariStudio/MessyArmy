using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// What a presenter reads of the sim ("Output: events and the snapshot", "Reading the snapshot" in
/// Docs/Architecture.md, #104): built at most once per tick, after a frame's steps, as flat columns, one per channel,
/// indexed by an entity's slot, each with the slots whose value changed since the snapshot before; and the game's map,
/// whole in the first snapshot, then its changes (<see cref="Map"/>, decision 506). A presenter reads only the snapshot,
/// never the live sim. Building it allocates nothing, but for its columns growing past the most entities seen so far,
/// and the map's changes past the most a snapshot took.
/// </summary>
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
    private readonly Channel<UnitJob>[] _jobs; // decision 513: each layer's, top first
    private SnapshotTraits? _traits; // decision 512: made when first asked, a pass over every unit a snapshot
    private bool _previousTaken;
    private bool _built;

    /// <summary>The snapshot of <paramref name="sim"/>, with its template channel; built by its session.</summary>
    internal Snapshot(Sim sim, ContentLooks looks)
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
    }

    /// <summary>The sim's time at this snapshot: the tick it was built after.</summary>
    public SimTime Time { get; private set; }

    /// <summary>The entities seen so far: each has a slot below it, for the session.</summary>
    public int Count => _slots.Count;

    /// <summary>Each unit's template (#104): its number in <see cref="ContentLooks"/>, for its look.</summary>
    public Channel<int> Templates { get; }

    /// <summary>How many job layers the data declares (decision 513): <see cref="Jobs"/> takes one below it.</summary>
    public int JobLayers => _jobs.Length;

    /// <summary>
    /// Each unit's job on <paramref name="layer"/> (decisions 512 and 513), its place in <c>jobs.layers</c> from 0, the
    /// top one: its kind and its target's slot, <see cref="Channel{T}.Has"/> false for a unit with none there;
    /// <see cref="Channel{T}.Changed"/> the units whose job there started, ended or changed. Which of a unit's jobs is
    /// active is <see cref="ActiveLayer"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="layer"/> is no layer of the data.</exception>
    public Channel<UnitJob> Jobs(int layer)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, _jobs.Length);
        return _jobs[layer];
    }

    /// <summary>
    /// The layer of the active job of the unit at <paramref name="slot"/> (decision 513), the highest it holds: "eating at
    /// kitchen 9" above "then: build warehouse 40". -1 when it holds none, an available unit.
    /// </summary>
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
    /// Each unit's named traits (decision 512), for the UI's filters: who may take a job. Made when first asked, filled
    /// at once, then built with the other channels.
    /// </summary>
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
    /// No slot: what a job's target or unit is when no snapshot has held its entity (a target that never existed, or one
    /// made and removed within a frame); a removed target keeps its slot, whose channels then hold no value.
    /// </summary>
    public const int NoSlot = -1;

    /// <summary>
    /// The jobs started in the ticks this snapshot covers (decision 512's <c>JobStarted</c>), in order: the moments, a
    /// log line or a sound; empty after a frame that ran no tick.
    /// </summary>
    public ReadOnlySpan<JobMoment> JobsStarted => _moments.Started;

    /// <summary>The jobs ended in the ticks this snapshot covers (decision 512's <c>JobEnded</c>), in order, each saying how.</summary>
    public ReadOnlySpan<JobMoment> JobsEnded => _moments.Ended;

    /// <summary>
    /// The game's map (decision 506): the whole map in the first snapshot, if the game shows one, then the map's changes
    /// since the snapshot before, built with the channels, so units and the map always come from the same tick.
    /// </summary>
    public SnapshotMap Map { get; } = new();

    /// <summary>
    /// A channel of the game's component <typeparamref name="T"/>, as each entity holding it has it (a unit's
    /// position), filled at once; asked again, the same channel. Only a value each entity owns: one it shares from its
    /// prefab (a <c>[SharedFixed]</c>, a <c>[SharedState]</c>) isn't in it. Generated channels (<c>Channels.*</c>) come in m2b.
    /// </summary>
    public Channel<T> Component<T>()
        where T : unmanaged, IEquatable<T>
    {
        if (_components.TryGetValue(typeof(T), out var made))
            return (Channel<T>)made;
        var channel = Add(new ComponentSource<T>());
        _components.Add(typeof(T), channel);
        return channel;
    }

    /// <summary>The entity in <paramref name="slot"/>, by its <see cref="SimId"/>: what a command names it by.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No entity has that slot.</exception>
    public SimId IdOf(int slot) => _slots.IdOf(slot);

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
        Map.Take();
    }

    /// <summary>Copies every channel from the sim, with what changed: after a frame's steps.</summary>
    internal void Build()
    {
        foreach (var channel in _channels)
            channel.Copy(_slots, _previousTaken);
        _moments.Take(_slots);
        if (_built)
            Map.Take();
        else
            Map.Open(_sim); // decision 506: the first snapshot holds the whole map, as it is now
        _previousTaken = false;
        _built = true;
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
