using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// The sim's state as a presenter reads it, built again after each frame's ticks: what to draw comes from here, never
/// from the live sim. Each entity it has seen has a slot, a number from 0 below <see cref="Count"/>, kept for the whole
/// session. Its values come in channels, one value per slot (<see cref="Templates"/>, <see cref="Component{T}"/>,
/// <see cref="Jobs"/>), each with the slots whose value changed since the snapshot before, so a view updates only
/// those; the map's changes come in <see cref="Map"/>, the player's orders the sim ran in <see cref="Ran"/> and those
/// it refused in <see cref="Rejections"/>. Read it from the session's <see cref="SimSession.Snapshot"/>,
/// after the frame's last <see cref="SimSession.Step"/>: a second step in a frame leaves only its own changes.
/// </summary>
/// <remarks>
/// #104; "Output: events and the snapshot" and "Reading the snapshot" in Docs/Architecture.md. Built at most once per
/// tick, after a frame's steps, as flat columns, one per channel, indexed by an entity's slot, each with the slots
/// whose value changed since the snapshot before; and the game's map's changes, its door opened by the first snapshot
/// (decisions 506 and 517). Building it allocates nothing, but for its columns growing past the most entities seen so far, and
/// the map's changes past the most a snapshot took.
/// <para>
/// Decision 517, amended (#401): what reads the sim, on the sim's thread, is apart from what the views read. With the
/// sim on the presenter's thread, the views read the sim's side's columns as they are, nothing copied; with the sim on
/// a worker thread, the sim's side publishes a copy after every tick into one of three buffers, and each frame takes
/// the newest, the moments of every tick since the frame before carried in it, each once: every job moment and map
/// change, however long the presenter goes without a frame, and the last 1024 rejections. There an entity made and
/// removed between two frames may get a slot that holds no value, where the presenter's thread would give it none.
/// </para>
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
    private readonly SnapshotWriter _writer; // what reads the sim, on its thread (decision 517, amended, #401)
    private readonly PendingCommands _pending; // the session's commands sent and not run yet, settled each frame (#407)
    private readonly List<Channel> _channels = []; // by place, each its writer's
    private readonly Dictionary<Type, Channel> _components = []; // each component's one channel; looked up only (D2)
    private SimContent _content; // the shown game's, read here from any thread: another after a restart (#403)
    private int _perSecond;
    private Channel<UnitJob>[] _jobs; // decision 513: each layer's, top first; those a restart's data dropped kept
    private int _jobLayers; // the shown game's data's layers
    private SnapshotTraits? _traits; // decision 512: made when first asked, a pass over every unit a snapshot
    private SnapshotBuffer _shown; // what the frame reads: mode A's built buffer, or mode B's front
    private SnapshotSlots _slots; // the slots the frame reads: the writer's in mode A, the presenter's own in mode B
    private RunningGame? _game; // the game the frame shows, once the first snapshot is built (#403)
    private long _taken; // mode B: the stamp of the last buffer taken, whose changes and moments a later one may carry
    private bool _previousTaken;

    /// <summary>
    /// The snapshot of <paramref name="sim"/>, with its template channel, and <paramref name="player"/>'s rejections,
    /// their commands' kinds from <paramref name="sent"/>; built by its session, whose commands sent and not run yet,
    /// <paramref name="pending"/>, each frame's snapshot settles.
    /// </summary>
    internal Snapshot(Sim sim, ContentLooks looks, int player, SentKinds sent, PendingCommands pending)
    {
        _pending = pending;
        _content = sim.Content;
        _perSecond = sim.Content.Data.TicksPerSecond;
        _writer = new SnapshotWriter(sim, player, sent);
        _shown = _writer.Built;
        _slots = _writer.Slots;
        Map = new SnapshotMap(_shown, _writer.Map);
        Templates = Add(new TemplateSource(looks.Templates));
        _jobLayers = sim.Assigning.Layers;
        _jobs = new Channel<UnitJob>[_jobLayers];
        for (var layer = 0; layer < _jobs.Length; layer++)
            _jobs[layer] = Add(new JobSource(layer, JobSource.KindsOf(sim, layer), _writer.Slots));
    }

    /// <summary>
    /// The game's time at this snapshot, that of the tick it was built after: unchanged after a frame that ran no tick.
    /// </summary>
    public SimTime Time => new(_shown.Tick, _perSecond);

    /// <summary>
    /// How many entities the snapshot has seen since the session started, the removed ones included, and those of the
    /// games before a restart: every slot is a number from 0 below it. A view sizes its arrays by it.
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
    /// <remarks>
    /// Decision 513. A restart reads the new game's data (#403): a dev build's reload may change it, a layer it dropped
    /// left with no value.
    /// </remarks>
    public int JobLayers => _jobLayers;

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
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, _jobLayers);
        return _jobs[layer];
    }

    /// <summary>
    /// The layer of the job the unit in <paramref name="slot"/> is doing now: the highest layer it holds a job on,
    /// "eating at kitchen 9" over "then: build warehouse 40". -1 when it holds no job: the unit is available.
    /// </summary>
    /// <remarks>Decision 513.</remarks>
    public int ActiveLayer(int slot)
    {
        for (var layer = 0; layer < _jobLayers; layer++)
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
    /// <remarks>
    /// Decision 512. Where the sim runs on a worker thread, a channel asked for once it runs comes empty, and fills from
    /// a later frame, every unit in its first change list (decision 517, amended, #401).
    /// </remarks>
    public SnapshotTraits Traits
    {
        get
        {
            if (_traits is not null)
                return _traits;
            var writer = new TraitsWriter(_content);
            var traits = new SnapshotTraits(_content, writer.Columns);
            Add(traits, writer, new TraitColumns(writer.Columns.Words));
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
    public ReadOnlySpan<JobMoment> JobsStarted => _shown.Started.Values;

    /// <summary>
    /// The jobs that ended during the ticks this snapshot covers, in order, each saying how: completed, cancelled or
    /// replaced. Empty after a frame that ran no tick.
    /// </summary>
    /// <remarks>Decision 512's <c>JobEnded</c> events.</remarks>
    public ReadOnlySpan<JobMoment> JobsEnded => _shown.Ended.Values;

    /// <summary>
    /// The player's commands the sim refused during the ticks this snapshot covers, in the order it refused them: each
    /// says which order it answers, the number <see cref="SimSession.Send{T}(in T)"/> returned, and why. Read it every
    /// frame, after the frame's last step, to tell the player why an order did nothing, or to undo what was shown ahead
    /// of the answer. Empty after a frame that ran no tick. A command is refused in the frame whose ticks include the
    /// one it ran on (Messy refuses a move no route answers there too); a game that refuses one some ticks later has it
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
    public ReadOnlySpan<Rejection> Rejections => _shown.Rejections.Values;

    /// <summary>
    /// Whether the order sent as <paramref name="sequence"/>, the number <see cref="SimSession.Send{T}(in T)"/>
    /// returned, was refused during the ticks this snapshot covers, and why, as its command's refusal enum: for the code
    /// that sent it, <c>Rejected(order, out PlaceRefusal why)</c>, the enum inferred from the variable. False for an
    /// order that ran, that waits for its tick, or that was refused in another frame. Allocates nothing for a reason its
    /// enum declares.
    /// </summary>
    /// <remarks>Decision 515: a search of <see cref="Rejections"/>, a frame's few.</remarks>
    /// <typeparam name="TRefusal">The order's refusal enum, Messy's <c>PlaceRefusal</c> say.</typeparam>
    /// <param name="sequence">The order's number, as <see cref="SimSession.Send{T}(in T)"/> returned it.</param>
    /// <param name="reason">Why it was refused, when it was; its default otherwise.</param>
    /// <returns>
    /// True when this snapshot holds the order's rejection, its reason a <typeparamref name="TRefusal"/>.
    /// </returns>
    public bool Rejected<TRefusal>(long sequence, out TRefusal reason)
        where TRefusal : struct, Enum
    {
        foreach (var rejection in Rejections)
        {
            if (rejection.Sequence == sequence)
                return rejection.Is(out reason);
        }
        reason = default;
        return false;
    }

    /// <summary>
    /// The player's orders the sim ran during the ticks this snapshot covers, by the numbers
    /// <see cref="SimSession.Send{T}(in T)"/> returned, in the order they ran: the answer to "has my order run",
    /// whichever way the sim runs and whatever the input delay. An order the sim refused on its tick is in it too, its
    /// rejection in <see cref="Rejections"/> in the same frame. One not in it still waits for its tick, in
    /// <see cref="SimSession.Pending{T}"/>, or ran in an earlier frame. Empty after a frame that ran no tick, and for
    /// the orders sent to a game a restart replaced. Read it after the frame's last step, as the change lists: a second
    /// step in a frame leaves only its own.
    /// </summary>
    /// <remarks>
    /// #407, decision 517 as amended: the orders this session sent, each leaving the session's pending ones in the
    /// frame whose snapshot shows the sim had taken it, by its number (#402's last command taken), which every mode
    /// carries.
    /// </remarks>
    /// <example>
    /// An order's answer, read in the frame it ran:
    /// <code source="Docs/Presenter/Snippets/Commands/MoveUnit.cs" region="Answer" lang="csharp"/>
    /// </example>
    public ReadOnlySpan<long> Ran => _pending.Ran;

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
    public SnapshotMap Map { get; }

    /// <summary>
    /// A channel of one of the game's component types, <typeparamref name="T"/>, for every entity that holds one: a
    /// unit's position, say. Filled at once; asking again gives the same channel, so ask once and keep it. It holds
    /// only what each entity owns: a value its entities share from their template isn't in it.
    /// </summary>
    /// <remarks>
    /// A value shared from the prefab is a <c>[SharedFixed]</c> or a <c>[SharedState]</c>. Generated channels
    /// (<c>Channels.*</c>), planned for m2b and moved to m2c, aren't written yet. Where the sim runs on a worker thread,
    /// a channel asked for once it runs comes empty, and fills from a later frame, every entity holding the component in
    /// its first change list (decision 517, amended, #401). There a type no query can read, which throws here on the
    /// presenter's thread, throws at that later frame's step instead, its channel left empty for good.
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
    /// <see cref="SimSession.Send{T}(in T)"/> names it by. <c>default</c>, no entity, for a slot of a game before a
    /// restart: a command naming it is refused, never run on the new game's entity of the same id.
    /// </summary>
    /// <remarks>#403: the slots of the game before a restart are never given again.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">No entity has that slot.</exception>
    public SimId IdOf(int slot) => _slots.IdOf(slot);

    /// <summary>
    /// True for the frame whose step took the first snapshot of a new game, after a restart
    /// (<see cref="SimSession.Restart(Func{Sim, Sim})"/>): drop what the view keeps of the game before, a selection, an
    /// order under way, a ghost. The channels need nothing: every entity of the game before is in their change lists,
    /// with no value from then on, and the new game's entities take new slots. Ask the map again, its facts
    /// (<see cref="SimSession.Map"/>) and the looks (<see cref="SimSession.Looks"/>) being the new game's from this
    /// frame on. False on every other frame, and after a second step in the same frame, as the change lists are: code
    /// that may miss a step, or steps twice in a frame, tells a new game by <see cref="SimSession.Looks"/> being
    /// another object.
    /// </summary>
    /// <remarks>
    /// #403, decisions B3-1 and B3-2: the session, the snapshot and its channels stay the same objects, each reading
    /// the new game, and a slot is never given twice, so a view's arrays by slot stay right.
    /// </remarks>
    public bool Restarted { get; private set; }

    /// <summary>
    /// The slot of the entity whose id is <paramref name="id"/>, <see cref="IdOf"/>'s other way: where a query's answer
    /// names a unit, <see cref="CrewMember.Unit"/> say, the slot its channels hold it at. <see cref="NoSlot"/> when no
    /// snapshot has held it: made and removed within a frame, or made since this snapshot was built.
    /// </summary>
    public int SlotOf(SimId id) => SlotOrNone(_slots, id);

    /// <summary>The slots the frame reads: every slot from 0 below <see cref="Count"/> holds an entity.</summary>
    internal SnapshotSlots Slots => _slots;

    /// <summary>
    /// The slot of <paramref name="id"/>, or <see cref="NoSlot"/> when no snapshot has held its entity: a value naming an
    /// entity (a job's target) gives no slot of its own, so every slot holds an entity a channel has seen.
    /// </summary>
    internal static int SlotOrNone(SnapshotSlots slots, SimId id) => slots.TryGetSlot(id, out var slot) ? slot : NoSlot;

    /// <summary>
    /// Whether the snapshot is published tick by tick on the sim's thread and taken a frame at a time on the
    /// presenter's (mode B, <see cref="StartBuffers"/>), rather than built after a frame's ticks (mode A).
    /// </summary>
    internal bool Buffered => _writer.Buffers is not null;

    /// <summary>The tick the frame reads: the one built after in mode A, the buffer's taken in mode B.</summary>
    internal long Tick => _shown.Tick;

    /// <summary>Mode B: when the tick of the buffer the frame reads was due, in <see cref="System.Diagnostics.Stopwatch"/> ticks (#402).</summary>
    internal long Due => _shown.Due;

    /// <summary>
    /// The number of the last command the sim had taken for the session's player at the tick the frame reads: a
    /// command sent through the session and numbered up to it has run, in every mode, so the console says "ran" by it
    /// (#402). Unchanged by a frame that ran no tick: a command the sim takes as it's sent, with no delay, hasn't run
    /// until a tick has.
    /// </summary>
    internal long Sequence => _shown.Sequence;

    /// <summary>
    /// How many of the ticks the session's steps asked for the sim had run at the tick the frame reads, those a restart
    /// dropped counted run: a step's number up to it has run (#415).
    /// </summary>
    internal long StepsRun => _shown.StepsRun;

    /// <summary>The sim's side, for the tests: its hook between a buffer filled and handed over among them.</summary>
    internal SnapshotWriter Writer => _writer;

    /// <summary>
    /// The game the frame shows: the session's first, or the last a restart started that a step took (#403).
    /// </summary>
    internal RunningGame? Game => _game;

    /// <summary>A channel of one stat's value, by its key's entity, in sim units (#104's tests).</summary>
    internal Channel<int> Stat(Entity key) => Add(new StatSource(key));

    /// <summary>
    /// Adds a channel read from <paramref name="source"/>, filled at once once a snapshot is built: every entity is new
    /// to it, so in its change list, its previous value its current one. Mode B fills it at the sim's next publish.
    /// </summary>
    internal Channel<T> Add<T>(IChannelSource<T> source)
        where T : unmanaged, IEquatable<T>
    {
        var writer = new ChannelWriter<T>(source);
        var channel = new Channel<T>(writer.Columns);
        Add(channel, writer, new ChannelColumns<T>());
        return channel;
    }

    // Mode A, or mode B before its worker runs: the writer opened and filled now, on the sim's thread, the channel
    // reading its columns. Mode B: the channel empty until a buffer holds its columns, the writer queued for the sim's
    // thread, the one a world's query is built on (decision 59).
    private void Add(Channel channel, ChannelWriter writer, ChannelColumns empty)
    {
        if (Buffered)
        {
            channel.Show(empty);
            _writer.Ask(writer);
        }
        else
        {
            _writer.Add(writer);
        }
        _channels.Add(channel);
    }

    /// <summary>Mode A: reads the tick before the frame's last into each channel's previous column: before that last step.</summary>
    internal void TakePrevious()
    {
        _writer.TakePrevious();
        _previousTaken = true;
    }

    /// <summary>
    /// Mode A: empties every channel's change list: after a frame that ran no tick. The map's are those it recorded
    /// since, none since no tick ran.
    /// </summary>
    internal void ClearChanges()
    {
        _writer.ClearChanges();
        _pending.ClearRan();
        Frame++;
    }

    /// <summary>
    /// Mode A: copies every channel from the sim, with what changed: after a frame's steps. The session's commands the
    /// sim took meanwhile leave its pending ones for <see cref="Ran"/>.
    /// </summary>
    internal void Build()
    {
        if (_writer.Build(_previousTaken) is { } facts)
            Map.Facts = facts;
        _previousTaken = false;
        if (_game is { } game) // none before the session's first build, which no command precedes
            _pending.Settle(game.Number, _shown.Sequence, _shown.Commands.Values);
        Frame++;
    }

    /// <summary>
    /// The game its first build found, given once that build has run: the session's first (#403). The writer's buffers
    /// carry it from then on.
    /// </summary>
    internal void Begin(RunningGame game)
    {
        _writer.Game = game;
        _game = game;
    }

    /// <summary>
    /// A step of the presenter's that starts a frame, the sim on its thread: the frame before's restart said.
    /// </summary>
    internal void StartFrame() => Restarted = false;

    /// <summary>
    /// A restart's first half, on the sim's thread (#403): what reads the game that goes freed, its map's door closed,
    /// before its sim is disposed.
    /// </summary>
    internal void Leave() => _writer.Leave();

    /// <summary>
    /// A restart's second half, on the sim's thread (#403): every channel reads <paramref name="game"/>, the map's
    /// changes come through <paramref name="door"/>. The sim on the presenter's thread, the frame shows the new game at
    /// once, its next build listing every entity of the game before gone; on a worker, the next publish carries it to
    /// the presenter's take. Its events come through <paramref name="watchers"/>, added to the new sim already.
    /// </summary>
    internal void Enter(RunningGame game, MapDoor door, SnapshotWatchers watchers)
    {
        _writer.Enter(game, door, watchers);
        if (!Buffered)
            Seen(game);
    }

    // The presenter's side of a restart (#403), as the frame takes the new game: what it reads of the game's data, the
    // job layers its data declares, and the frame's flag.
    private void Seen(RunningGame game)
    {
        _game = game;
        Map.Facts = game.Map;
        _content = game.Sim.Content;
        _perSecond = _content.Data.TicksPerSecond;
        _traits?.Read(_content);
        var layers = game.Sim.Assigning.Layers;
        if (layers > _jobs.Length)
        {
            var jobs = new Channel<UnitJob>[layers];
            Array.Copy(_jobs, jobs, _jobs.Length);
            for (var layer = _jobs.Length; layer < layers; layer++)
                jobs[layer] = Add(new JobSource(layer, JobSource.KindsOf(game.Sim, layer), _writer.Slots));
            _jobs = jobs;
        }
        _jobLayers = layers;
        Restarted = true;
    }

    /// <summary>
    /// Starts mode B (decision 517, amended, #401), between two ticks on the sim's thread, once the snapshot was built
    /// and before the worker runs: from then on the sim's thread publishes after each tick (<see cref="Publish"/>) and
    /// the presenter's takes the newest at each frame (<see cref="Take()"/>). The frame reads a copy of what it read.
    /// </summary>
    /// <exception cref="InvalidOperationException">The snapshot wasn't built yet, or mode B has started already.</exception>
    internal void StartBuffers()
    {
        var front = _writer.StartBuffers();
        var slots = new SnapshotSlots();
        slots.Restart(_slots.First); // the slots of the games before a restart run on this thread: none of their ids
        for (var slot = slots.Count; slot < front.IdCount; slot++)
            slots.SlotOf(front.Ids[slot]);
        _slots = slots;
        _taken = front.Stamp;
        Show(front);
    }

    /// <summary>
    /// Mode B, on the sim's thread after each tick: copies the sim into the back buffer and hands it over, stamped with
    /// <paramref name="due"/>, when its tick was due in <see cref="System.Diagnostics.Stopwatch"/> ticks.
    /// </summary>
    /// <exception cref="InvalidOperationException">Mode B wasn't started, or no tick ran since the last publish.</exception>
    internal void Publish(long due) => _writer.Publish(due);

    /// <summary>
    /// Mode B, on the presenter's thread at each frame's step: takes the newest buffer the sim's thread published, the
    /// changes and moments of the ticks it already took dropped, its new slots added; when none is new, empties the
    /// frame's change lists and moments and keeps the values, as a frame that ran no tick does in mode A.
    /// </summary>
    /// <returns>True when it took a new buffer.</returns>
    /// <exception cref="InvalidOperationException">
    /// Mode B wasn't started; or the sim's thread couldn't make a channel asked for (<see cref="Component{T}"/> of a type
    /// that isn't a component, or a sparse one), which stays empty: thrown once, after the frame's buffer is taken.
    /// </exception>
    internal bool Take() => Take(emptyWhenNone: true);

    /// <summary>
    /// As <see cref="Take()"/>; when <paramref name="emptyWhenNone"/> is false and none is new, the frame's lists are
    /// left as they are: a settle within the frame a step began (#402), which must not empty what that step took.
    /// </summary>
    internal bool Take(bool emptyWhenNone)
    {
        var buffers =
            _writer.Buffers ?? throw new InvalidOperationException("Start the buffers (mode B) before taking one.");
        var taken = buffers.TryTake();
        if (taken || emptyWhenNone)
            Frame++;
        if (emptyWhenNone)
            Restarted = false; // a frame starts
        if (taken)
        {
            var front = buffers.Front;
            front.DropThrough(_taken); // carried by the sim's thread, which couldn't know the last buffer was taken
            _taken = front.Stamp;
            if (front.Game is { } game && !ReferenceEquals(game, _game))
            {
                _slots.Restart(game.FirstSlot); // #403: the old game's ids forgotten, their slots never given again
                Seen(game);
            }
            for (var slot = _slots.Count; slot < front.IdCount; slot++)
                _slots.SlotOf(front.Ids[slot]); // slots only grow, and in order: each gets the slot it has there
            Show(front);
            _pending.Settle(_game!.Number, front.Sequence, front.Commands.Values); // !: begun by the first build
        }
        else if (emptyWhenNone)
        {
            buffers.Front.ClearChanges();
            _pending.ClearRan();
        }
        _writer.ThrowIfRefused();
        return taken;
    }

    // The frame reads `buffer` from now on: every channel's columns it holds, and its moments.
    private void Show(SnapshotBuffer buffer)
    {
        _shown = buffer;
        Map.Show(buffer);
        var held = Math.Min(_channels.Count, buffer.Columns.Count); // a channel asked since: empty until its buffer
        for (var i = 0; i < held; i++)
            _channels[i].Show(buffer.Columns[i]);
    }

    /// <summary>Frees every channel's query, and closes the map's door: on the sim's thread.</summary>
    internal void Free() => _writer.Free();
}
