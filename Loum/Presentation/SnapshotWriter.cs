using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// The sim's side of a <see cref="Snapshot"/> (decision 517, amended, #401): what reads the sim, on the sim's thread
/// alone. Each channel's writer, the slots, the job moments, the player's rejections and the map's door.
/// <list type="bullet">
/// <item>Mode A, the sim on the presenter's thread: <see cref="Build"/> after a frame's ticks fills one buffer, whose
/// columns are the writers' own, and the presenter reads it as it is: nothing copied.</item>
/// <item>Mode B, the sim on a worker: <see cref="Publish"/> after every tick fills the back one of three buffers with a
/// copy of every column, the slots' new ids and every moment since the last buffer it knows the presenter took, then
/// hands it over (<see cref="SnapshotBuffers"/>). What it hands over is stamped with the publish's number, never the
/// sim's tick, which a restart sets back.</item>
/// <item>A restart (#403): <see cref="Leave"/> frees what reads the game that goes, then <see cref="Enter"/> points
/// every writer at the new game, the slots going on after the old game's.</item>
/// </list>
/// </summary>
internal sealed class SnapshotWriter
{
    private const long NonePublished = -1;

    private readonly int _player;
    private readonly SentKinds _sent;
    private readonly List<ChannelWriter> _writers = [];
    private readonly ConcurrentQueue<ChannelWriter> _asked = new(); // mode B: channels asked on the presenter's thread
    private readonly MapChanges _map = new();
    private readonly SnapshotBuffer _kept = new(); // mode B: every moment since the last buffer known taken
    private Sim _sim; // the game's: another after a restart (#403)
    private JobMoments _moments; // decision 512: the job events since the last take
    private SnapshotRejections _rejections; // decision 515: the player's, since the last take
    private SnapshotBuffers? _buffers; // mode B's, once started
    private long _stamp; // mode B: the last publish's number
    private long _unconfirmed = NonePublished; // mode B: the stamp of the last buffer published not known taken
    private long _published; // mode B: the tick of the last buffer filled, the first the one mode B started at
    private ExceptionDispatchInfo? _refused; // mode B: why a channel asked for couldn't be made, for the next take
    private bool _built;
    private bool _entered; // mode A: a restart entered since the last build, which copies a channel added meanwhile

    /// <summary>
    /// The sim's side of <paramref name="sim"/>'s snapshot, with <paramref name="player"/>'s rejections, their commands'
    /// kinds from <paramref name="sent"/>.
    /// </summary>
    public SnapshotWriter(Sim sim, int player, SentKinds sent)
    {
        _sim = sim;
        _player = player;
        _sent = sent;
        (_moments, _rejections) = WatchOn(sim);
    }

    /// <summary>The slots the writers give, on the sim's thread: mode A's presenter reads them too.</summary>
    public SnapshotSlots Slots { get; } = new();

    /// <summary>The map's door and the changes taken through it.</summary>
    public MapChanges Map => _map;

    /// <summary>
    /// On the sim's thread: how many of the ticks the session's steps asked for the sim has run, those a restart dropped
    /// counted run; each build and publish carries it (#415).
    /// </summary>
    public long StepsRun { get; set; }

    /// <summary>Mode A's one buffer, its columns the writers' own.</summary>
    public SnapshotBuffer Built { get; } = new();

    /// <summary>Whether the first snapshot was built: a channel added since fills at once.</summary>
    public bool HasBuilt => _built;

    /// <summary>Mode B's buffers; null in mode A.</summary>
    public SnapshotBuffers? Buffers => _buffers;

    /// <summary>
    /// The game the writers read, which every buffer filled carries: set by the session once its first snapshot is
    /// built, and by each restart (#403).
    /// </summary>
    public RunningGame? Game { get; set; }

    /// <summary>
    /// For the tests alone: called by <see cref="Publish"/> once the back buffer is filled, before it's handed over,
    /// where a take on the presenter's thread makes the race the tick stamps are there for.
    /// </summary>
    public Action? Filled { get; set; }

    /// <summary>
    /// The watchers of <paramref name="sim"/>'s job events and of the player's rejections, added after its others: the
    /// session's first game's, and a restart's new game's before the old game is touched (#403). On its thread.
    /// </summary>
    public SnapshotWatchers WatchOn(Sim sim)
    {
        JobMoments? moments = null;
        sim.Watch(setup => moments = new JobMoments(setup));
        SnapshotRejections? rejections = null;
        sim.Watch(setup => rejections = new SnapshotRejections(setup, _player, _sent));
        return new SnapshotWatchers(moments!, rejections!); // !: Watch made them, or threw
    }

    /// <summary>
    /// Adds <paramref name="writer"/>, its query built at once, and fills it when a snapshot was built: mode A, or mode B
    /// before its worker runs. On the sim's thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">This isn't the sim's thread.</exception>
    public void Add(ChannelWriter writer)
    {
        _ = _sim.Tick; // checks the thread: a query is built on the world's own (decision 59)
        if (Game is { } game && writer.Game != game.Number)
            writer.Restart(game, Slots); // made for a game a restart has since replaced
        writer.Open(_sim.World);
        if (_built && !_entered)
            writer.Copy(Slots, previousTaken: false); // after a restart, the step's build copies it first
        _writers.Add(writer);
        Built.Columns.Add(writer.Own);
    }

    /// <summary>
    /// Mode B: queues <paramref name="writer"/>, made on the presenter's thread, for the sim's thread to open and add at
    /// its next publish (decision B1-4): its query is built there, the one thread a world takes (decision 59).
    /// </summary>
    public void Ask(ChannelWriter writer) => _asked.Enqueue(writer);

    /// <summary>Mode A: reads the tick before the frame's last into each writer's previous column.</summary>
    public void TakePrevious()
    {
        ThrowIfBuffered();
        foreach (var writer in _writers)
            writer.TakePrevious(Slots);
    }

    /// <summary>
    /// Mode A: copies every channel from the sim, with what changed, and takes the moments: after a frame's steps. The
    /// first build opens the map's door and reads its fixed facts, which it returns; later ones return null.
    /// </summary>
    public MapFacts? Build(bool previousTaken)
    {
        ThrowIfBuffered();
        var tick = _sim.Tick;
        foreach (var writer in _writers)
            writer.Copy(Slots, previousTaken);
        var built = Built;
        built.Started.Clear();
        built.Ended.Clear();
        built.Rejections.Clear();
        built.MapChanges.Clear();
        _moments.Take(Slots, built.Started, built.Ended, tick);
        _rejections.Take(built.Rejections, tick);
        MapFacts? facts = null;
        if (_built)
            _map.Take(built.MapChanges, tick);
        else
            facts = _map.Open(_sim); // decisions 506 and 517: the door opened, the map's fixed facts read once
        built.Tick = tick;
        built.Edits = _map.Edits;
        built.Sequence = _sim.NextSequence(_player) - 1; // a console's "ran", by sequence in every mode (#402)
        built.StepsRun = StepsRun; // a console's step, by its number in every mode (#415)
        built.Game = Game;
        _built = true;
        _entered = false;
        return facts;
    }

    /// <summary>
    /// Mode A: empties every change list and moment, the values kept: after a frame that ran no tick. The map's changes
    /// are those it recorded since, none since no tick ran.
    /// </summary>
    public void ClearChanges()
    {
        ThrowIfBuffered();
        Built.ClearChanges();
        _map.Take(Built.MapChanges, _sim.Tick);
        Built.Edits = _map.Edits;
    }

    /// <summary>
    /// A restart's first half (#403), on the sim's thread, the game that goes still whole: every writer's query freed
    /// and the map's door closed, before that game's sim is disposed. <see cref="Enter"/> follows.
    /// </summary>
    public void Leave()
    {
        foreach (var writer in _writers)
            writer.Free();
        _map.Close();
    }

    /// <summary>
    /// A restart's second half (#403), on the sim's thread, once <see cref="Leave"/> ran: every writer reads
    /// <paramref name="game"/> from now on, its query built on the new world; the map's changes come through
    /// <paramref name="door"/>, opened on the new map already, and its events through <paramref name="watchers"/>,
    /// added already; the slots forget the old game's ids, so its entities' slots are found gone by the next copy and
    /// never given again. The moments the game before left unpublished go with it. Never throws: a channel whose query
    /// the new world can't build (a component the new data dropped, say) is left empty, and the next take or step
    /// throws why, once (<see cref="ThrowIfRefused"/>).
    /// </summary>
    public void Enter(RunningGame game, MapDoor door, SnapshotWatchers watchers)
    {
        _sim = game.Sim;
        (_moments, _rejections) = (watchers.Moments, watchers.Rejections);
        _map.Restart(door);
        Slots.Restart(game.FirstSlot);
        Game = game;
        for (var i = 0; i < _writers.Count; i++)
        {
            var writer = _writers[i];
            try
            {
                writer.Restart(game, Slots);
                writer.Open(_sim.World);
            }
            catch (InvalidOperationException e) // a type no query can read here, or a job layer too wide
            {
                writer.Free();
                writer.Own.Empty();
                _writers[i] = new RefusedWriter(writer, emptied: true); // the channels after it keep their places
                Interlocked.CompareExchange(ref _refused, ExceptionDispatchInfo.Capture(e), null); // the first said
            }
        }
        _entered = true;
        _kept.Started.Clear();
        _kept.Ended.Clear();
        _kept.Rejections.Clear();
        _kept.MapChanges.Clear();
        _kept.Commands.Clear();
    }

    /// <summary>
    /// Starts mode B, once a snapshot was built, between two ticks on the sim's thread: three buffers, the presenter's
    /// holding a copy of what mode A's buffer holds now, its change lists and moments with it.
    /// </summary>
    /// <returns>The presenter's buffer.</returns>
    /// <exception cref="InvalidOperationException">No snapshot was built yet, or mode B has started already.</exception>
    public SnapshotBuffer StartBuffers()
    {
        if (!_built || _buffers is not null)
        {
            throw new InvalidOperationException(
                "Mode B starts once, after the session's first snapshot is built and before its worker runs."
            );
        }
        var front = new SnapshotBuffer();
        Fill(front, Built, Built.Due); // the values, the ids and the moments; no change kept yet
        for (var i = 0; i < _writers.Count; i++)
        {
            var own = _writers[i].Own; // the last build's changes, which mode A's presenter would read now
            var copy = front.Columns[i];
            copy.GrowChanges(own.Changes);
            Array.Copy(own.Changed, copy.Changed, own.Changes);
            Array.Fill(copy.ChangedAt, 0, 0, own.Changes); // stamp 0: the publishes' come after
            copy.Changes = own.Changes;
        }
        front.Stamp = 0;
        _published = Built.Tick;
        _buffers = new SnapshotBuffers(front);
        return front;
    }

    /// <summary>
    /// Mode B, after each tick on the sim's thread: opens the channels asked for since, copies every channel and takes
    /// the moments, keeping them beside those of the ticks before until a buffer holding them is known taken, then
    /// fills the back buffer and hands it over, stamped with <paramref name="due"/>, when its tick was due.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Mode B wasn't started; no tick ran since the last publish, so its changes and moments would carry a tick the
    /// presenter may have taken already; or the game's map recorded a change its door couldn't take.
    /// </exception>
    public void Publish(long due)
    {
        var tick = _sim.Tick; // checks the thread before a channel asked for is opened on the world
        if (_buffers is not null && tick <= _published)
        {
            throw new InvalidOperationException(
                $"Tick {tick} was published already: publish once after each tick, the tick stamps telling the presenter what it has seen."
            );
        }
        PublishNow(due);
    }

    /// <summary>
    /// Mode B, on the sim's thread once a restart ran (#403): publishes the new game as it starts, no tick run, as
    /// <see cref="Publish"/> does after one; the old game's entities found gone, the new one's first seen.
    /// </summary>
    /// <exception cref="InvalidOperationException">Mode B wasn't started.</exception>
    public void PublishRestart(long due) => PublishNow(due);

    // Mode B's publish, after a tick or a restart.
    private void PublishNow(long due)
    {
        var buffers =
            _buffers ?? throw new InvalidOperationException("Start the buffers (mode B) before publishing a tick.");
        var tick = _sim.Tick;
        while (_asked.TryDequeue(out var asked))
        {
            try
            {
                if (Game is { } game && asked.Game != game.Number)
                    asked.Restart(game, Slots); // made for a game a restart has since replaced
                asked.Open(_sim.World);
                _writers.Add(asked);
            }
            catch (InvalidOperationException e) // a type no query can read: not a component, or a sparse one
            {
                // The presenter asked: it hears why at its next take, and the channels after it keep their places.
                _writers.Add(new RefusedWriter(asked));
                Interlocked.CompareExchange(ref _refused, ExceptionDispatchInfo.Capture(e), null); // the first said
            }
        }
        var stamp = ++_stamp;
        foreach (var writer in _writers)
        {
            writer.Copy(Slots, previousTaken: false); // current moves to previous every tick: a buffer's are the last two
            writer.Keep(stamp);
        }
        _moments.Take(Slots, _kept.Started, _kept.Ended, stamp);
        _rejections.Take(_kept.Rejections, stamp);
        _kept.Rejections.KeepLast(SnapshotRejections.Kept); // as between two frames in mode A: the oldest go first
        _map.Take(_kept.MapChanges, stamp);
        if (_unconfirmed != NonePublished && buffers.Taken)
        {
            Drop(_unconfirmed); // the presenter took the last one: what it held needn't go again
            _unconfirmed = NonePublished;
        }
        _kept.Tick = tick;
        _kept.Stamp = stamp;
        _kept.Edits = _map.Edits;
        Fill(buffers.Back, _kept, due);
        Filled?.Invoke();
        if (buffers.Publish() && _unconfirmed != NonePublished)
            Drop(_unconfirmed); // taken after the check above: the buffer just handed over carries it again, stamped
        _unconfirmed = stamp;
        _published = tick;
    }

    /// <summary>
    /// Mode B, on the sim's thread as it takes the player's command <paramref name="stamp"/> names: kept for the next
    /// publish, which tells the presenter the tick the command runs on (#407).
    /// </summary>
    public void Took(CommandStamp stamp) => _kept.Commands.Add(stamp, _stamp + 1);

    /// <summary>
    /// Mode B, on the presenter's thread: throws why a channel it asked for couldn't be made, once; nothing when every
    /// one was.
    /// </summary>
    public void ThrowIfRefused() => TakeRefused()?.Throw();

    /// <summary>Why a channel couldn't be made, taken once: null when every one was.</summary>
    public ExceptionDispatchInfo? TakeRefused() => Interlocked.Exchange(ref _refused, null);

    /// <summary>Frees every writer's query, and closes the map's door: on the sim's thread.</summary>
    public void Free() => Leave();

    // Mode A's steps would take the changes and moments mode B keeps for its next buffer.
    private void ThrowIfBuffered()
    {
        if (_buffers is not null)
        {
            throw new InvalidOperationException(
                "The snapshot is published tick by tick (mode B): it's no longer built a frame at a time."
            );
        }
    }

    // Forgets every change and moment of publish `stamp` or before: a buffer holding them was taken.
    private void Drop(long stamp)
    {
        foreach (var writer in _writers)
            writer.Drop(stamp);
        _kept.DropThrough(stamp);
    }

    // Fills `into` from the writers and `moments`' lists: every column whole, the slots' ids it doesn't hold yet, the
    // kept changes and moments with their stamps.
    private void Fill(SnapshotBuffer into, SnapshotBuffer moments, long due)
    {
        var count = Slots.Count;
        if (into.Ids.Length < count)
            Array.Resize(ref into.Ids, Math.Max(count, Math.Max(16, into.Ids.Length * 2)));
        for (var slot = into.IdCount; slot < count; slot++)
            into.Ids[slot] = Slots.IdOf(slot); // slots only grow: those it holds stay
        into.IdCount = count;
        while (into.Columns.Count < _writers.Count)
            into.Columns.Add(_writers[into.Columns.Count].NewColumns()); // a channel asked since its last fill
        for (var i = 0; i < _writers.Count; i++)
            _writers[i].Fill(into.Columns[i], count);
        moments.Started.CopyTo(into.Started);
        moments.Ended.CopyTo(into.Ended);
        moments.Rejections.CopyTo(into.Rejections);
        moments.MapChanges.CopyTo(into.MapChanges);
        moments.Commands.CopyTo(into.Commands);
        into.Tick = moments.Tick;
        into.Stamp = moments.Stamp;
        into.Edits = moments.Edits;
        into.Due = due;
        into.Sequence = _sim.NextSequence(_player) - 1;
        into.StepsRun = StepsRun;
        into.Game = Game;
    }
}

/// <summary>
/// A snapshot's watchers of one sim (#403): its job events and the player's rejections, added to a restart's new sim
/// before the old game is touched.
/// </summary>
/// <param name="Moments">The job events since the last take.</param>
/// <param name="Rejections">The player's rejections since the last take.</param>
internal readonly record struct SnapshotWatchers(JobMoments Moments, SnapshotRejections Rejections);
