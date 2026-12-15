using System.Diagnostics;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A snapshot's moments of one kind, in the order the ticks made them, each stamped with its tick (decision 517,
/// amended, #401): a job started, a rejection, a map's change. Stamps never go down, so forgetting those up to a tick
/// drops the first ones.
/// </summary>
internal sealed class Moments<T>
    where T : struct
{
    private T[] _values;
    private long[] _ticks;
    private int _count;

    /// <summary>Room for <paramref name="capacity"/> moments before the lists grow: 8 unless said.</summary>
    public Moments(int capacity = 8)
    {
        _values = new T[capacity];
        _ticks = new long[capacity];
    }

    /// <summary>The moments, in order.</summary>
    public ReadOnlySpan<T> Values => _values.AsSpan(0, _count);

    /// <summary>How many it holds.</summary>
    public int Count => _count;

    /// <summary>Adds <paramref name="value"/>, made in <paramref name="tick"/>, after the others.</summary>
    public void Add(in T value, long tick)
    {
        Debug.Assert(_count == 0 || _ticks[_count - 1] <= tick, "moments come in the order of their ticks");
        Grow(_count + 1);
        _values[_count] = value;
        _ticks[_count] = tick;
        _count++;
    }

    /// <summary>Forgets every moment.</summary>
    public void Clear() => _count = 0;

    /// <summary>Forgets the moments made at <paramref name="tick"/> or before: the first ones.</summary>
    public void DropThrough(long tick)
    {
        var first = 0;
        while (first < _count && _ticks[first] <= tick)
            first++;
        DropFirst(first);
    }

    /// <summary>Forgets the first moments past the last <paramref name="most"/>, the oldest.</summary>
    public void KeepLast(int most) => DropFirst(Math.Max(0, _count - most));

    private void DropFirst(int first)
    {
        if (first == 0)
            return;
        _count -= first;
        Array.Copy(_values, first, _values, 0, _count);
        Array.Copy(_ticks, first, _ticks, 0, _count);
    }

    /// <summary>Makes <paramref name="into"/> hold the same moments, with their ticks.</summary>
    public void CopyTo(Moments<T> into)
    {
        into.Grow(_count);
        Array.Copy(_values, into._values, _count);
        Array.Copy(_ticks, into._ticks, _count);
        into._count = _count;
    }

    private void Grow(int count)
    {
        if (_values.Length >= count)
            return;
        var length = Math.Max(count, _values.Length * 2);
        Array.Resize(ref _values, length);
        Array.Resize(ref _ticks, length);
    }
}

/// <summary>
/// Everything one frame of the presenter reads of the snapshot (decision 517, amended, #401): each channel's columns,
/// the ids by slot, the moments and the map's changes, the tick and when it was due. Mode A has one, whose columns are
/// the writers' own; mode B three, handed between the sim's thread and the presenter's by <see cref="SnapshotBuffers"/>,
/// each with copies of its own. Whoever holds a buffer is the only one to touch it.
/// </summary>
internal sealed class SnapshotBuffer
{
    /// <summary>Each channel's columns, by the channel's place among the snapshot's.</summary>
    public readonly List<ChannelColumns> Columns = [];

    /// <summary>The jobs started since the buffer before, in order.</summary>
    public readonly Moments<JobMoment> Started = new();

    /// <summary>The jobs ended since the buffer before, in order.</summary>
    public readonly Moments<JobMoment> Ended = new();

    /// <summary>The player's commands refused since the buffer before, in order.</summary>
    public readonly Moments<Rejection> Rejections = new();

    /// <summary>The map's changes since the buffer before, in order.</summary>
    public readonly Moments<MapChange> MapChanges = new();

    /// <summary>
    /// Mode B: the player's commands the sim's thread took since the buffer before, each with the tick it runs on: what
    /// the presenter's pending commands learn their tick by (#407). Room for those taken between two takes known taken,
    /// a slow run's too, made at once: grown later, on the sim's thread, it would allocate in a tick.
    /// </summary>
    public readonly Moments<CommandStamp> Commands = new(capacity: 64);

    /// <summary>Mode B: each slot's entity, the first <see cref="IdCount"/> slots, appended as slots are given.</summary>
    public SimId[] Ids = [];

    /// <summary>Mode B: how many slots <see cref="Ids"/> holds.</summary>
    public int IdCount;

    /// <summary>The tick the buffer was built after.</summary>
    public long Tick;

    /// <summary>
    /// Mode B: the publish it was filled by, one more each, from 1, never going down: what its changes and moments are
    /// stamped with, and the presenter drops what it has seen by. A sim's tick can't, which a restart sets back (#403).
    /// </summary>
    public long Stamp;

    /// <summary>The game it shows: another than the frame before's after a restart (#403).</summary>
    public RunningGame? Game;

    /// <summary>
    /// Mode B: when its tick was due, in <see cref="Stopwatch"/> ticks, by the clock that ran it: what the presenter
    /// interpolates against (#402).
    /// </summary>
    public long Due;

    /// <summary>How many changes the map has taken since the session started, those of this buffer included.</summary>
    public long Edits;

    /// <summary>
    /// The number of the last command the sim had taken for the session's player when the buffer was built: 0 for
    /// none. A command numbered up to it has run.
    /// </summary>
    public long Sequence;

    /// <summary>
    /// How many of the ticks the session's steps asked for the sim had run when the buffer was built, those a restart
    /// dropped counted run: a step's number up to it has run (#415).
    /// </summary>
    public long StepsRun;

    /// <summary>Empties every change list and moment, the values kept: a frame that took no new buffer.</summary>
    public void ClearChanges()
    {
        foreach (var columns in Columns)
            columns.Changes = 0;
        Started.Clear();
        Ended.Clear();
        Rejections.Clear();
        MapChanges.Clear();
        Commands.Clear();
    }

    /// <summary>
    /// Drops every change and moment of <paramref name="tick"/> or before: those the presenter took in an earlier
    /// buffer, which the sim's thread may carry again when it couldn't know they were taken.
    /// </summary>
    public void DropThrough(long tick)
    {
        foreach (var columns in Columns)
            columns.DropThrough(tick);
        Started.DropThrough(tick);
        Ended.DropThrough(tick);
        Rejections.DropThrough(tick);
        MapChanges.DropThrough(tick);
        Commands.DropThrough(tick);
    }
}

/// <summary>
/// Three <see cref="SnapshotBuffer"/>s and the slot they're handed over through, with no lock (decision 517, amended,
/// #401, its B1-1): the sim's thread fills its back buffer and swaps it into the shared slot, marked fresh; the
/// presenter swaps its front buffer for the shared one when it's fresh. A buffer changes hands by one
/// <see cref="Interlocked.Exchange(ref int, int)"/>, a full fence, so neither thread ever reads one the other writes,
/// and neither ever waits.
/// </summary>
internal sealed class SnapshotBuffers
{
    private const int Fresh = 4; // beside the buffer's index, 0 to 2
    private const int Index = 3;

    private readonly SnapshotBuffer[] _all;
    private int _shared; // the shared slot's buffer, and whether the presenter has yet to take it
    private int _back; // the sim's thread's
    private int _front; // the presenter's

    /// <summary>
    /// Three buffers: the presenter's holding <paramref name="front"/>, already filled, and two more the sim's thread
    /// fills, one of them in the shared slot, not fresh.
    /// </summary>
    public SnapshotBuffers(SnapshotBuffer front)
    {
        _all = [front, new SnapshotBuffer(), new SnapshotBuffer()];
        _front = 0;
        _back = 1;
        _shared = 2;
    }

    /// <summary>The sim's thread's buffer, to fill before <see cref="Publish"/>.</summary>
    public SnapshotBuffer Back => _all[_back];

    /// <summary>The presenter's buffer, the one its frame reads.</summary>
    public SnapshotBuffer Front => _all[_front];

    /// <summary>
    /// On the sim's thread: true when the presenter has taken the last buffer published, or none was. Once true it stays
    /// so until the next <see cref="Publish"/>, the presenter taking only a fresh one; false may turn true at any time.
    /// </summary>
    public bool Taken => (Volatile.Read(ref _shared) & Fresh) == 0;

    /// <summary>
    /// On the sim's thread: hands the back buffer over, fresh, and takes the shared slot's in its place.
    /// </summary>
    /// <returns>True when the presenter had taken the buffer the slot held, or the slot held none published.</returns>
    public bool Publish()
    {
        var old = Interlocked.Exchange(ref _shared, _back | Fresh);
        _back = old & Index;
        return (old & Fresh) == 0;
    }

    /// <summary>On the presenter's thread: takes the shared buffer when it's fresh, handing the front one back.</summary>
    /// <returns>True when it took one: <see cref="Front"/> is then that buffer.</returns>
    public bool TryTake()
    {
        if ((Volatile.Read(ref _shared) & Fresh) == 0)
            return false; // only the sim's thread makes it fresh: nothing to take until it publishes
        var old = Interlocked.Exchange(ref _shared, _front);
        _front = old & Index;
        return true;
    }
}
