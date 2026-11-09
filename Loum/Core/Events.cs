using System.Runtime.InteropServices;

namespace Loum.Core;

/// <summary>What a save reads of one kind's events, between two ticks (decision 392).</summary>
internal interface ISavedEvents
{
    /// <summary>The kind.</summary>
    Type Kind { get; }

    /// <summary>The sequence number of the first event kept.</summary>
    long First { get; }

    /// <summary>Where this tick's events start among those kept.</summary>
    long ThisTick { get; }

    /// <summary>The events kept, the last tick's then this tick's, as their bytes.</summary>
    ReadOnlySpan<byte> Rows { get; }
}

/// <summary>Where a reader is in its stream, for a save (decision 162).</summary>
internal interface IReaderPlace
{
    /// <summary>The number of the first event it hasn't read.</summary>
    long Seen { get; }
}

/// <summary>
/// One kind of event (decision 162): systems publish, others read. It keeps two ticks of events,
/// the last one's and this one's so far, so a reader sees each event once, whether it runs after
/// the publisher in the same tick or before it in the next. Events keep their publishing order.
/// One buffer, reused: a tick allocates nothing once it's large enough. A pass split over workers
/// (decision 183) publishes from each into its own buffer, worker 0 (the sim's thread) into the
/// stream itself, and <see cref="Merge"/> appends the others in worker order: each worker has the
/// rows after the one before, so the order is the sequential one.
/// </summary>
internal sealed class Events<T> : ITicked, ISavedEvents
    where T : unmanaged
{
    private T[] _events = new T[64]; // the last tick's events, then this tick's
    private int _count;
    private int _thisTick; // where this tick's events start
    private long _first; // the sequence number of _events[0]
    private readonly T[][] _pending; // workers 1 and on: what each published during the pass
    private readonly int[] _pendingCount;

    /// <summary>A stream that <paramref name="workers"/> may publish into at once.</summary>
    /// <param name="workers">How many workers may publish: the sim's pool (decision 187).</param>
    internal Events(int workers = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        _pending = new T[workers][];
        _pendingCount = new int[workers];
        for (var w = 1; w < workers; w++)
            _pending[w] = new T[16];
    }

    /// <summary>How many workers may publish into it.</summary>
    internal int Workers => _pending.Length;

    /// <inheritdoc/>
    public Type Kind => typeof(T);

    /// <inheritdoc/>
    public long First => _first;

    /// <inheritdoc/>
    public long ThisTick => _thisTick;

    /// <inheritdoc/>
    public ReadOnlySpan<byte> Rows => MemoryMarshal.AsBytes(_events.AsSpan(0, _count));

    /// <summary>The number the next event will get: a reader made now starts there.</summary>
    internal long End => _first + _count;

    /// <summary>Adds an event to this tick's.</summary>
    internal void Publish(in T value)
    {
        if (_count == _events.Length)
            Array.Resize(ref _events, _events.Length * 2);
        _events[_count++] = value;
    }

    /// <summary>
    /// Adds an event from worker <paramref name="worker"/> of a split pass: worker 0's goes in at
    /// once, the others' wait for <see cref="Merge"/>. Each worker calls it for itself only.
    /// </summary>
    internal void Publish(int worker, in T value)
    {
        if (worker == 0)
        {
            Publish(value);
            return;
        }

        ref var pending = ref _pending[worker];
        ref var count = ref _pendingCount[worker];
        if (count == pending.Length)
            Array.Resize(ref pending, pending.Length * 2);
        pending[count++] = value;
    }

    /// <summary>After a split pass's barrier: every worker's events after worker 0's, in worker order.</summary>
    internal void Merge()
    {
        for (var w = 1; w < _pending.Length; w++)
        {
            var count = _pendingCount[w];
            if (count == 0)
                continue;
            while (_count + count > _events.Length)
                Array.Resize(ref _events, _events.Length * 2);
            _pending[w].AsSpan(0, count).CopyTo(_events.AsSpan(_count));
            _count += count;
            _pendingCount[w] = 0;
        }
    }

    void ITicked.NextTick()
    {
        var kept = _count - _thisTick;
        Array.Copy(_events, _thisTick, _events, 0, kept);
        _first += _thisTick;
        _count = kept;
        _thisTick = kept;
    }

    /// <summary>The events from <paramref name="seen"/> on, as far as the two ticks kept reach.</summary>
    internal ReadOnlySpan<T> From(long seen)
    {
        var start = (int)(Math.Max(seen, _first) - _first);
        return _events.AsSpan(start, _count - start);
    }

    /// <summary>A reader of this stream, seeing what's published from now on.</summary>
    internal EventReader<T> Reader() => new(this);
}

/// <summary>Moved on by the sim at the start of each tick.</summary>
internal interface ITicked
{
    /// <summary>A new tick: the last tick's events go, this tick's become the last's.</summary>
    void NextTick();
}

/// <summary>
/// The sim's kinds of event (decision 162), one <see cref="Events{T}"/> each, made when the sim is,
/// and moved on together at the start of each tick.
/// </summary>
internal sealed class SimEvents(int workers = 1)
{
    private readonly Dictionary<Type, object> _byType = []; // looked up only: never iterated (D2)
    private readonly List<ITicked> _all = [];
    private readonly List<Type> _kinds = [];
    private readonly List<ISavedEvents> _saved = [];
    private readonly List<(string System, Type Kind, IReaderPlace Place)> _readers = [];

    /// <summary>The kinds of event, in the order they were added: what a save lists (decision 392).</summary>
    public IReadOnlyList<Type> Kinds => _kinds;

    /// <summary>Every system's readers, in the order made: a reader's place is the sim's (decision 162), keyed by its system's type.</summary>
    public IReadOnlyList<(string System, Type Kind, IReaderPlace Place)> Readers => _readers;

    /// <summary>Every kind's events as a save reads them, in the order added.</summary>
    public IReadOnlyList<ISavedEvents> Saved => _saved;

    /// <summary>Adds a kind of event: once each.</summary>
    /// <exception cref="InvalidOperationException">The kind is there already.</exception>
    public Events<T> Add<T>()
        where T : unmanaged
    {
        var events = new Events<T>(workers);
        if (!_byType.TryAdd(typeof(T), events))
        {
            throw new InvalidOperationException(
                $"The sim has events of {typeof(T).Name} already: each kind is added once."
            );
        }

        _all.Add(events);
        _kinds.Add(typeof(T));
        _saved.Add(events);
        return events;
    }

    /// <summary>A reader of kind <typeparamref name="T"/> for the system named <paramref name="system"/>: from now on, each event once.</summary>
    /// <exception cref="InvalidOperationException">The sim has no such kind.</exception>
    public EventReader<T> Reader<T>(string system)
        where T : unmanaged
    {
        var reader = Of<T>().Reader();
        _readers.Add((system, typeof(T), reader));
        return reader;
    }

    /// <summary>The events of kind <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">The sim has no such kind.</exception>
    public Events<T> Of<T>()
        where T : unmanaged =>
        _byType.TryGetValue(typeof(T), out var events)
            ? (Events<T>)events
            : throw new InvalidOperationException(
                $"The sim has no events of {typeof(T).Name}: read a kind it publishes, such as ZoneChanged."
            );

    /// <summary>Forgets the readers made since there were <paramref name="count"/>: a system's whose factory failed.</summary>
    public void ForgetReaders(int count) => _readers.RemoveRange(count, _readers.Count - count);

    /// <summary>Moves every kind to the next tick.</summary>
    public void NextTick()
    {
        foreach (var events in _all)
            events.NextTick();
    }
}

/// <summary>Reads an <see cref="Events{T}"/>: each <see cref="Read"/> gives the events published since the last.</summary>
public sealed class EventReader<T> : IReaderPlace
    where T : unmanaged
{
    private readonly Events<T> _stream;
    private long _seen;

    internal EventReader(Events<T> stream)
    {
        _stream = stream;
        _seen = stream.End;
    }

    long IReaderPlace.Seen => _seen;

    /// <summary>
    /// The events published since the last call, in their order: valid until the next tick, so
    /// read them within this one. Events older than the last tick are gone.
    /// </summary>
    public ReadOnlySpan<T> Read()
    {
        var events = _stream.From(_seen);
        _seen = _stream.End;
        return events;
    }
}
