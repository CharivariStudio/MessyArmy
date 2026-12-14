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
/// hands it over (<see cref="SnapshotBuffers"/>).</item>
/// </list>
/// </summary>
internal sealed class SnapshotWriter
{
    private const long NonePublished = -1;

    private readonly Sim _sim;
    private readonly int _player;
    private readonly List<ChannelWriter> _writers = [];
    private readonly ConcurrentQueue<ChannelWriter> _asked = new(); // mode B: channels asked on the presenter's thread
    private readonly JobMoments _moments; // decision 512: the job events since the last take
    private readonly SnapshotRejections _rejections; // decision 515: the player's, since the last take
    private readonly MapChanges _map = new();
    private readonly SnapshotBuffer _kept = new(); // mode B: every moment since the last buffer known taken
    private SnapshotBuffers? _buffers; // mode B's, once started
    private long _unconfirmed = NonePublished; // mode B: the tick of the last buffer published not known taken
    private long _published; // mode B: the tick of the last buffer filled, the first the one mode B started at
    private ExceptionDispatchInfo? _refused; // mode B: why a channel asked for couldn't be made, for the next take
    private bool _built;

    /// <summary>
    /// The sim's side of <paramref name="sim"/>'s snapshot, with <paramref name="player"/>'s rejections, their commands'
    /// kinds from <paramref name="sent"/>.
    /// </summary>
    public SnapshotWriter(Sim sim, int player, SentKinds sent)
    {
        _sim = sim;
        _player = player;
        JobMoments? moments = null;
        sim.Watch(setup => moments = new JobMoments(setup));
        _moments = moments!; // !: Watch made it, or threw
        SnapshotRejections? rejections = null;
        sim.Watch(setup => rejections = new SnapshotRejections(setup, player, sent));
        _rejections = rejections!; // !: Watch made it, or threw
    }

    /// <summary>The slots the writers give, on the sim's thread: mode A's presenter reads them too.</summary>
    public SnapshotSlots Slots { get; } = new();

    /// <summary>The map's door and the changes taken through it.</summary>
    public MapChanges Map => _map;

    /// <summary>Mode A's one buffer, its columns the writers' own.</summary>
    public SnapshotBuffer Built { get; } = new();

    /// <summary>Whether the first snapshot was built: a channel added since fills at once.</summary>
    public bool HasBuilt => _built;

    /// <summary>Mode B's buffers; null in mode A.</summary>
    public SnapshotBuffers? Buffers => _buffers;

    /// <summary>
    /// For the tests alone: called by <see cref="Publish"/> once the back buffer is filled, before it's handed over,
    /// where a take on the presenter's thread makes the race the tick stamps are there for.
    /// </summary>
    public Action? Filled { get; set; }

    /// <summary>
    /// Adds <paramref name="writer"/>, its query built at once, and fills it when a snapshot was built: mode A, or mode B
    /// before its worker runs. On the sim's thread.
    /// </summary>
    /// <exception cref="InvalidOperationException">This isn't the sim's thread.</exception>
    public void Add(ChannelWriter writer)
    {
        _ = _sim.Tick; // checks the thread: a query is built on the world's own (decision 59)
        writer.Open(_sim.World);
        if (_built)
            writer.Copy(Slots, previousTaken: false);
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
        _built = true;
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
            Array.Fill(copy.ChangedAt, Built.Tick, 0, own.Changes);
            copy.Changes = own.Changes;
        }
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
        var buffers =
            _buffers ?? throw new InvalidOperationException("Start the buffers (mode B) before publishing a tick.");
        var tick = _sim.Tick; // checks the thread before a channel asked for is opened on the world
        if (tick <= _published)
        {
            throw new InvalidOperationException(
                $"Tick {tick} was published already: publish once after each tick, the tick stamps telling the presenter what it has seen."
            );
        }
        while (_asked.TryDequeue(out var asked))
        {
            try
            {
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
        foreach (var writer in _writers)
        {
            writer.Copy(Slots, previousTaken: false); // current moves to previous every tick: a buffer's are the last two
            writer.Keep(tick);
        }
        _moments.Take(Slots, _kept.Started, _kept.Ended, tick);
        _rejections.Take(_kept.Rejections, tick);
        _kept.Rejections.KeepLast(SnapshotRejections.Kept); // as between two frames in mode A: the oldest go first
        _map.Take(_kept.MapChanges, tick);
        if (_unconfirmed != NonePublished && buffers.Taken)
        {
            Drop(_unconfirmed); // the presenter took the last one: what it held needn't go again
            _unconfirmed = NonePublished;
        }
        _kept.Tick = tick;
        _kept.Edits = _map.Edits;
        Fill(buffers.Back, _kept, due);
        Filled?.Invoke();
        if (buffers.Publish() && _unconfirmed != NonePublished)
            Drop(_unconfirmed); // taken after the check above: the buffer just handed over carries it again, stamped
        _unconfirmed = tick;
        _published = tick;
    }

    /// <summary>
    /// Mode B, on the presenter's thread: throws why a channel it asked for couldn't be made, once; nothing when every
    /// one was.
    /// </summary>
    public void ThrowIfRefused() => Interlocked.Exchange(ref _refused, null)?.Throw();

    /// <summary>Frees every writer's query, and closes the map's door: on the sim's thread.</summary>
    public void Free()
    {
        foreach (var writer in _writers)
            writer.Free();
        _map.Close();
    }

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

    // Forgets every change and moment of `tick` or before: a buffer holding them was taken.
    private void Drop(long tick)
    {
        foreach (var writer in _writers)
            writer.Drop(tick);
        _kept.DropThrough(tick);
    }

    // Fills `into` from the writers and `moments`' lists: every column whole, the slots' ids it doesn't hold yet, the
    // kept changes and moments with their ticks.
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
        into.Tick = moments.Tick;
        into.Edits = moments.Edits;
        into.Due = due;
        into.Sequence = _sim.NextSequence(_player) - 1;
    }
}
