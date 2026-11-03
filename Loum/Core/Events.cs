namespace Loum.Core;

/// <summary>
/// One kind of event (decision 162): systems publish, others read. It keeps two ticks of events,
/// the last one's and this one's so far, so a reader sees each event once, whether it runs after
/// the publisher in the same tick or before it in the next. Events keep their publishing order.
/// One buffer, reused: a tick allocates nothing once it's large enough. A pass split over workers
/// (decision 183) publishes from each into its own buffer, worker 0 (the sim's thread) into the
/// stream itself, and <see cref="Merge"/> appends the others in worker order: each worker has the
/// rows after the one before, so the order is the sequential one.
/// </summary>
internal sealed class Events<T> : ITicked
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
        return events;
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

    /// <summary>Moves every kind to the next tick.</summary>
    public void NextTick()
    {
        foreach (var events in _all)
            events.NextTick();
    }
}

/// <summary>Reads an <see cref="Events{T}"/>: each <see cref="Read"/> gives the events published since the last.</summary>
public sealed class EventReader<T>
    where T : unmanaged
{
    private readonly Events<T> _stream;
    private long _seen;

    internal EventReader(Events<T> stream)
    {
        _stream = stream;
        _seen = stream.End;
    }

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
