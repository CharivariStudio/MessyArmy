namespace Loum.Core;

/// <summary>
/// One kind of event (decision 162): systems publish, others read. It keeps two ticks of events,
/// the last one's and this one's so far, so a reader sees each event once, whether it runs after
/// the publisher in the same tick or before it in the next. Events keep their publishing order.
/// One buffer, reused: a tick allocates nothing once it's large enough.
/// </summary>
internal sealed class Events<T> : ITicked
    where T : unmanaged
{
    private T[] _events = new T[64]; // the last tick's events, then this tick's
    private int _count;
    private int _thisTick; // where this tick's events start
    private long _first; // the sequence number of _events[0]

    internal Events() { }

    /// <summary>The number the next event will get: a reader made now starts there.</summary>
    internal long End => _first + _count;

    /// <summary>Adds an event to this tick's.</summary>
    internal void Publish(in T value)
    {
        if (_count == _events.Length)
            Array.Resize(ref _events, _events.Length * 2);
        _events[_count++] = value;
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
internal sealed class SimEvents
{
    private readonly Dictionary<Type, object> _byType = []; // looked up only: never iterated (D2)
    private readonly List<ITicked> _all = [];

    /// <summary>Adds a kind of event: once each.</summary>
    /// <exception cref="InvalidOperationException">The kind is there already.</exception>
    public Events<T> Add<T>()
        where T : unmanaged
    {
        var events = new Events<T>();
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
                $"The sim has no events of {typeof(T).Name}: read a kind it publishes, such as LevelChanged."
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
