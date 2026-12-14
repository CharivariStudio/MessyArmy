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

    /// <summary>
    /// The events kept, the last tick's then this tick's, as their bytes, each pass sorted as a read
    /// would sort it (decision 405), from a copy when it isn't yet, so reading them changes nothing:
    /// two histories save alike. Valid until the next call.
    /// </summary>
    ReadOnlySpan<byte> Rows { get; }

    /// <summary>
    /// Puts back what a save held (decision 383): <paramref name="rows"/>, the last tick's then this tick's, from
    /// <paramref name="first"/>, this tick's from <paramref name="thisTick"/> among them. Each pass was saved sorted, as a
    /// read sorts it, so <c>Read</c> has nothing left to sort. No pass is noted: a reader of passes
    /// (<c>ReadPasses</c>, the effects pass's) behind its stream's end would find none and throw (#88), so the
    /// load refuses a save that puts one there (<see cref="IReaderPlace.Restore"/>). None is at a real save, the
    /// effects pass running after every publisher of what it reads; the continuation test (s4c) is what would see one
    /// that is.
    /// Between two ticks, before any reader reads.
    /// </summary>
    void Restore(long first, int thisTick, ReadOnlySpan<byte> rows);
}

/// <summary>Where a reader is in its stream, for a save (decision 162).</summary>
internal interface IReaderPlace
{
    /// <summary>The number of the first event it hasn't read.</summary>
    long Seen { get; }

    /// <summary>
    /// Puts the reader where a save had it (decision 162): false, moving nothing, past its stream's last event, or for
    /// a reader of passes anywhere but at it, since a restored stream notes no pass (#88).
    /// </summary>
    bool Restore(long seen);
}

/// <summary>What a stream of <typeparamref name="T"/> is sorted by (<see cref="EventSort"/>): a struct, so no call is indirect.</summary>
internal interface IEventKey<T>
    where T : unmanaged
{
    /// <summary>The event's key, smallest first.</summary>
    ulong Of(in T value);
}

/// <summary>Where a pass's events are in a stream (decision 405): from <see cref="From"/>, up to but not including <see cref="To"/>, by sequence number.</summary>
internal readonly record struct EventPass(long From, long To);

/// <summary>How often events were looked at to be sorted (decision 405): never saved, for what a test or a benchmark asks.</summary>
internal sealed class EventSortCount
{
    /// <summary>How many passes or lists of two events or more were scanned.</summary>
    public long Scans { get; private set; }

    /// <summary>How many of those were out of order, so sorted.</summary>
    public long Sorts { get; private set; }

    /// <summary>Counts one scan, and one sort if it <paramref name="moved"/> anything.</summary>
    public void Add(bool moved)
    {
        Scans++;
        if (moved)
            Sorts++;
    }
}

/// <summary>The stable sort of events by a key (decisions 402 and 405).</summary>
internal static class EventSort
{
    /// <summary>
    /// Puts <paramref name="events"/>, at least two, in the order of <typeparamref name="TKey"/>; false
    /// when they were in it. One scan first, nothing more when they are. A radix sort by the key's
    /// bytes, those that differ only, over a buffer grown once: <c>Span.Sort</c> boxes a struct comparer
    /// and wraps it, 88 bytes a call, and with a static lambda takes 4.4 ms on 100 000 events in random
    /// order where this takes 0.7, whatever their order. Stable, so a tie keeps the order it was
    /// published in; a key that can tie is the caller's to answer for (D5).
    /// </summary>
    public static bool By<T, TKey>(Span<T> events, ref T[] buffer)
        where T : unmanaged
        where TKey : struct, IEventKey<T>
    {
        var key = default(TKey);
        var first = key.Of(events[0]);
        var last = first;
        var inOrder = true;
        ulong differing = 0;
        foreach (ref readonly var value in events)
        {
            var at = key.Of(value);
            inOrder &= at >= last;
            differing |= at ^ first;
            last = at;
        }
        if (inOrder)
            return false;
        if (buffer.Length < events.Length)
            buffer = new T[Math.Max(events.Length, buffer.Length * 2)];
        Span<int> places = stackalloc int[256];
        var source = events;
        var target = buffer.AsSpan(0, events.Length);
        for (var shift = 0; shift < 64; shift += 8)
        {
            if (((differing >> shift) & 255) == 0)
                continue; // the same byte in every key: nothing would move
            places.Clear();
            foreach (ref readonly var value in source)
                places[(int)((key.Of(value) >> shift) & 255)]++;
            var place = 0;
            foreach (ref var count in places)
            {
                var these = count;
                count = place;
                place += these;
            }
            foreach (ref readonly var value in source)
                target[places[(int)((key.Of(value) >> shift) & 255)]++] = value;
            var moved = source;
            source = target;
            target = moved;
        }
        if (source != events)
            source.CopyTo(events);
        return true;
    }
}

/// <summary>How a stream sorts one pass: its key behind one virtual call a pass.</summary>
internal abstract class EventOrder<T>
    where T : unmanaged
{
    /// <summary>Sorts <paramref name="events"/> (<see cref="EventSort.By"/>).</summary>
    public abstract bool Sort(Span<T> events, ref T[] buffer);
}

/// <summary>The order of <typeparamref name="TKey"/>.</summary>
internal sealed class KeyedEventOrder<T, TKey> : EventOrder<T>
    where T : unmanaged
    where TKey : struct, IEventKey<T>
{
    /// <inheritdoc/>
    public override bool Sort(Span<T> events, ref T[] buffer) => EventSort.By<T, TKey>(events, ref buffer);
}

/// <summary>
/// One kind of event (decision 162): systems publish, others read. It keeps two ticks of events,
/// the last one's and this one's so far, so a reader sees each event once, whether it runs after
/// the publisher in the same tick or before it in the next. A stream made with <see cref="SimEvents.Add{T}()"/>
/// keeps its publishing order; one made with <see cref="SimEvents.AddSorted{T, TKey}"/> is sorted pass by
/// pass on its first read, as below. One buffer, reused: a tick allocates nothing once it's large enough. A pass split over workers
/// (decision 183) publishes from each into its own buffer, worker 0 (the sim's thread) into the
/// stream itself, and <see cref="Merge"/> appends the others in worker order: each worker has the
/// rows after the one before, so the order is the sequential one, the rows'. Rows aren't an order a
/// future can follow, since they drift and a load puts them back (decision 402). So a stream with an
/// order is told where each pass is (<see cref="EndPass"/>), with no scan and nothing on a pass that
/// published nothing, and sorted only when something can depend on it (decision 405): each pass
/// still unsorted on the first <see cref="EventReader{T}.Read"/> after it, in place and once, so a
/// stream nobody reads never sorts; a save from a copy (<see cref="Rows"/>). The effects pass reads
/// them as published and sorts what it keeps only when a hook aims at something shared.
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
    private readonly EventOrder<T>? _order; // null: its order is its publishers' (a template's, a game's)
    private readonly EventSortCount _sorts;
    private EventPass[] _passes = []; // the passes of the events kept, in order
    private int _passCount;
    private int _sortedPasses; // how many of them a read has sorted: always the first ones
    private T[] _sorting = []; // scratch of a sort, never read between calls: only a stream sorted grows it
    private T[] _saving = []; // what a save reads, sorted: only a stream saved unsorted grows it

    /// <summary>A stream that <paramref name="workers"/> may publish into at once.</summary>
    /// <param name="workers">How many workers may publish: the sim's pool (decision 187).</param>
    /// <param name="order">What its passes are sorted by, null for none.</param>
    /// <param name="sorts">Where its sorts are counted.</param>
    internal Events(int workers, EventOrder<T>? order, EventSortCount sorts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        _pending = new T[workers][];
        _pendingCount = new int[workers];
        for (var w = 1; w < workers; w++)
            _pending[w] = new T[16];
        _order = order;
        _sorts = sorts;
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
    public ReadOnlySpan<byte> Rows
    {
        get
        {
            if (_order is null || _sortedPasses == _passCount)
                return MemoryMarshal.AsBytes(_events.AsSpan(0, _count));
            if (_saving.Length < _count)
                _saving = new T[Math.Max(_count, _saving.Length * 2)];
            var saving = _saving.AsSpan(0, _count);
            _events.AsSpan(0, _count).CopyTo(saving);
            for (var p = _sortedPasses; p < _passCount; p++)
            {
                var pass = _passes[p];
                if (pass.To - pass.From >= 2)
                    _order.Sort(saving.Slice((int)(pass.From - _first), (int)(pass.To - pass.From)), ref _sorting);
            }
            return MemoryMarshal.AsBytes(saving);
        }
    }

    /// <summary>The number the next event will get: a reader made now starts there.</summary>
    internal long End => _first + _count;

    /// <inheritdoc/>
    public void Restore(long first, int thisTick, ReadOnlySpan<byte> rows)
    {
        var count = rows.Length / System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        if (_events.Length < count)
            _events = new T[System.Numerics.BitOperations.RoundUpToPowerOf2((uint)count)]; // as publishing would grow it
        rows.CopyTo(MemoryMarshal.AsBytes(_events.AsSpan(0, count)));
        _count = count;
        _thisTick = thisTick;
        _first = first;
        _passCount = 0;
        _sortedPasses = 0;
        _pendingCount.AsSpan().Clear();
    }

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

    /// <summary>After a split pass's barrier: every worker's events after worker 0's, in worker order, the rows' order: a pass over rows says so next (<see cref="EndPass"/>).</summary>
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

    /// <summary>Makes room at setup for <paramref name="passes"/> more passes a tick, kept for two ticks: so no tick's passes grow anything.</summary>
    internal void ReservePasses(int passes) => Array.Resize(ref _passes, _passes.Length + (passes * 2));

    /// <summary>
    /// What was published from <paramref name="from"/> on is one pass, to be sorted as one when
    /// something can depend on its order (decision 405). Nothing is scanned; nothing is noted when it
    /// published nothing.
    /// </summary>
    internal void EndPass(long from)
    {
        var end = End;
        if (from == end)
            return;
        if (_passCount == _passes.Length)
            Array.Resize(ref _passes, Math.Max(4, _passes.Length * 2));
        _passes[_passCount++] = new EventPass(from, end);
    }

    /// <summary>Sorts in place each pass still unsorted, once: what a read does first (decision 405).</summary>
    internal void SortPasses()
    {
        if (_order is null)
            return;
        for (; _sortedPasses < _passCount; _sortedPasses++)
        {
            var pass = _passes[_sortedPasses];
            if (pass.To - pass.From < 2)
                continue;
            var events = _events.AsSpan((int)(pass.From - _first), (int)(pass.To - pass.From));
            _sorts.Add(_order.Sort(events, ref _sorting));
        }
    }

    void ITicked.NextTick()
    {
        var kept = _count - _thisTick;
        Array.Copy(_events, _thisTick, _events, 0, kept);
        _first += _thisTick;
        _count = kept;
        _thisTick = kept;
        var gone = 0;
        while (gone < _passCount && _passes[gone].From < _first)
            gone++;
        if (gone == 0)
            return;
        Array.Copy(_passes, gone, _passes, 0, _passCount - gone);
        _passCount -= gone;
        _sortedPasses = Math.Max(_sortedPasses - gone, 0);
    }

    /// <summary>The events from <paramref name="seen"/> on, as far as the two ticks kept reach.</summary>
    internal ReadOnlySpan<T> From(long seen)
    {
        var start = (int)(Math.Max(seen, _first) - _first);
        return _events.AsSpan(start, _count - start);
    }

    /// <summary>
    /// The events from <paramref name="seen"/> on as a read gives them, each pass sorted (decision 405), but sorted in
    /// <paramref name="copy"/>, grown as needed: the stream stays as published and no sort is counted, what a watcher
    /// asks (decision 406). A stream with no order gives its own events.
    /// </summary>
    internal ReadOnlySpan<T> SortedCopyFrom(long seen, ref T[] copy)
    {
        var events = From(seen);
        if (_order is null || _sortedPasses == _passCount)
            return events;
        if (copy.Length < events.Length)
            copy = new T[Math.Max(events.Length, copy.Length * 2)];
        var sorted = copy.AsSpan(0, events.Length);
        events.CopyTo(sorted);
        var start = _first + _count - events.Length;
        for (var p = _sortedPasses; p < _passCount; p++)
        {
            var pass = _passes[p];
            if (pass.From >= start && pass.To - pass.From >= 2) // a reader stops only between passes
                _order.Sort(sorted.Slice((int)(pass.From - start), (int)(pass.To - pass.From)), ref _sorting);
        }
        return sorted;
    }

    /// <summary>The passes from <paramref name="seen"/> on: a reader stops only between passes.</summary>
    internal ReadOnlySpan<EventPass> PassesFrom(long seen)
    {
        var at = _passCount;
        while (at > 0 && _passes[at - 1].From >= seen)
            at--;
        return _passes.AsSpan(at, _passCount - at);
    }

    /// <summary>A pass's events.</summary>
    internal ReadOnlySpan<T> In(EventPass pass) =>
        _events.AsSpan((int)(pass.From - _first), (int)(pass.To - pass.From));

    /// <summary>A reader of this stream, seeing what's published from now on.</summary>
    internal EventReader<T> Reader() => new(this, passes: false);

    /// <summary>
    /// A reader of this stream's passes (<see cref="EventReader{T}.ReadPasses"/>), seeing what's published from now on.
    /// </summary>
    internal EventReader<T> PassesReader() => new(this, passes: true);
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

    /// <summary>How often events were looked at to be sorted, whoever did (decision 405).</summary>
    public EventSortCount Sorts { get; } = new();

    /// <summary>The kinds of event, in the order they were added: what a save lists (decision 392).</summary>
    public IReadOnlyList<Type> Kinds => _kinds;

    /// <summary>Every system's readers, in the order made: a reader's place is the sim's (decision 162), keyed by its system's type.</summary>
    public IReadOnlyList<(string System, Type Kind, IReaderPlace Place)> Readers => _readers;

    /// <summary>Every kind's events as a save reads them, in the order added.</summary>
    public IReadOnlyList<ISavedEvents> Saved => _saved;

    /// <summary>Adds a kind of event: once each.</summary>
    /// <exception cref="InvalidOperationException">The kind is there already.</exception>
    public Events<T> Add<T>()
        where T : unmanaged => Add(new Events<T>(workers, null, Sorts));

    /// <summary>Adds a kind of event whose passes are sorted by <typeparamref name="TKey"/> when something can depend on their order (decision 405): once each.</summary>
    /// <exception cref="InvalidOperationException">The kind is there already.</exception>
    public Events<T> AddSorted<T, TKey>()
        where T : unmanaged
        where TKey : struct, IEventKey<T> => Add(new Events<T>(workers, new KeyedEventOrder<T, TKey>(), Sorts));

    private Events<T> Add<T>(Events<T> events)
        where T : unmanaged
    {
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

    /// <summary>
    /// A reader of the passes of kind <typeparamref name="T"/> for the system named <paramref name="system"/>, the
    /// effects pass's: from now on, each pass once. What it is comes from the build, so a load can refuse a save that
    /// puts it behind its stream's end (#88).
    /// </summary>
    /// <exception cref="InvalidOperationException">The sim has no such kind.</exception>
    public EventReader<T> PassesReader<T>(string system)
        where T : unmanaged
    {
        var reader = Of<T>().PassesReader();
        _readers.Add((system, typeof(T), reader));
        return reader;
    }

    /// <summary>True when the sim has events of kind <typeparamref name="T"/>.</summary>
    public bool Has<T>()
        where T : unmanaged => _byType.ContainsKey(typeof(T));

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

    /// <summary>Forgets the kinds added since there were <paramref name="count"/>: a failed system's, so a save lists none of them.</summary>
    public void ForgetKinds(int count)
    {
        for (var i = count; i < _kinds.Count; i++)
            _byType.Remove(_kinds[i]);
        _all.RemoveRange(count, _all.Count - count);
        _kinds.RemoveRange(count, _kinds.Count - count);
        _saved.RemoveRange(count, _saved.Count - count);
    }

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
    private readonly bool _passes; // reads passes only: made so by its system's build, never by a save
    private long _seen;

    internal EventReader(Events<T> stream, bool passes)
    {
        _stream = stream;
        _passes = passes;
        _seen = stream.End;
    }

    long IReaderPlace.Seen => _seen;

    bool IReaderPlace.Restore(long seen)
    {
        if (seen < 0 || seen > _stream.End || (_passes && seen != _stream.End))
            return false;
        _seen = seen;
        return true;
    }

    /// <summary>
    /// The events published since the last call, valid until the next tick, so read them within this
    /// one. Events older than the last tick are gone. What a pass over rows published, or the effects
    /// pass, comes sorted by <see cref="SimId"/> (decision 405), passes in the order they ran, so they
    /// read alike in any history; any other kind, in the order published.
    /// </summary>
    [ChangesSim] // decision 517: its place moves on, a save holding it
    public ReadOnlySpan<T> Read()
    {
        _stream.SortPasses();
        return ReadAsPublished();
    }

    /// <summary>What <see cref="Read"/> gives, left unsorted when nobody has asked for that yet: for what can do without the order (decision 405).</summary>
    internal ReadOnlySpan<T> ReadAsPublished()
    {
        var events = _stream.From(_seen);
        _seen = _stream.End;
        return events;
    }

    /// <summary>
    /// The passes published since the last call, each to be read with <see cref="Events{T}.In"/>, unsorted when nobody
    /// has asked for that yet. They cover every event since, with no gap: an event published outside a pass would be
    /// skipped silently by what reads only passes (the effects pass's hooks), so it throws instead, a bug in the tick
    /// faulting the sim (#88). What the two ticks kept no longer reach is gone, as for <see cref="Read"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// An event since the last call was outside every pass, or the reader wasn't made to read passes.
    /// </exception>
    internal ReadOnlySpan<EventPass> ReadPasses()
    {
        if (!_passes)
        {
            throw new InvalidOperationException(
                $"This reader of {typeof(T).Name} wasn't made to read passes: "
                    + "make it with PassesReader, so a load can check its place (#88)."
            );
        }
        var passes = _stream.PassesFrom(_seen);
        var covered = Math.Max(_seen, _stream.First);
        foreach (var pass in passes)
        {
            if (pass.From != covered)
                throw OutsideAPass(covered, pass.From);
            covered = pass.To;
        }
        if (covered != _stream.End)
            throw OutsideAPass(covered, _stream.End);
        _seen = _stream.End;
        return passes;
    }

    private static InvalidOperationException OutsideAPass(long from, long to) =>
        new(
            $"Events of {typeof(T).Name} {from} to {to - 1} were published outside a pass: "
                + "whoever publishes them calls EndPass after, or what reads passes skips them (decision 405)."
        );
}
