namespace Loum.Core;

/// <summary>
/// A question a presenter asks of the sim (decision 517), a record naming its answer: <c>CrewOf(SimId Target) :
/// IQuery&lt;CrewMember&gt;</c>. A game declares it beside its commands and answers it in the system that already knows
/// (<see cref="IQueryHandler{TQuery, TAnswer}"/>); a presenter asks it through its session, by the method Loum.Generators
/// writes for it, <c>session.CrewOf(site)</c>. It's never sent to another peer, nor kept in a save or a replay.
/// </summary>
/// <remarks>
/// Every answer is a list of <typeparamref name="TAnswer"/>, which a question of one value answers with one item, or
/// none for "nothing there": one interface for both, as one <see cref="ICommandHandler{T}"/> runs every command.
/// </remarks>
/// <typeparam name="TAnswer">What one item of the answer is: <c>CrewMember</c>.</typeparam>
public interface IQuery<TAnswer>
    where TAnswer : unmanaged;

/// <summary>
/// Answers the game's questions of kind <typeparamref name="TQuery"/> (decision 517), read-only: the system that knows
/// says so in its constructor, <c>setup.Answer&lt;CrewOf, CrewMember&gt;(this)</c>, beside its
/// <c>setup.Handle&lt;...&gt;</c>. The sim calls it between two ticks, on its own thread, once for each ask.
/// </summary>
/// <remarks>
/// A query is local to one machine: an answer that changed the sim would make the peers of a lockstep game part. So
/// <see cref="Answer"/> writes nothing: no write term of a query (LOUM2007), no call marked
/// <see cref="ChangesSimAttribute"/>, spawning, jobs, walks and events among them (LOUM2008), no random draw (LOUM2009).
/// </remarks>
/// <typeparam name="TQuery">The game's query kind.</typeparam>
/// <typeparam name="TAnswer">What one item of its answer is.</typeparam>
public interface IQueryHandler<TQuery, TAnswer>
    where TQuery : unmanaged, IQuery<TAnswer>
    where TAnswer : unmanaged
{
    /// <summary>
    /// Answers <paramref name="query"/> into <paramref name="answer"/>, one <see cref="Answer{T}.Add"/> per item, from
    /// what the sim holds as the last tick left it. Read-only, and no allocation (CSharpRules X5).
    /// </summary>
    void Answer(in TQuery query, Answer<TAnswer> answer);
}

/// <summary>
/// Where a query's handler puts its answer (decision 517): the asker's buffer, open for the one call, so answering
/// allocates nothing once it has grown. Keep none past the call.
/// </summary>
/// <typeparam name="T">What one item of the answer is.</typeparam>
public sealed class Answer<T>
    where T : unmanaged
{
    private T[] _items = new T[16];
    private int _count;
    private bool _open;

    /// <summary>The buffer, made once per query kind by the asker.</summary>
    internal Answer() { }

    /// <summary>Adds <paramref name="item"/> to the answer, after those already added.</summary>
    /// <exception cref="InvalidOperationException">No query is being answered: the answer was kept past its call.</exception>
    public void Add(in T item)
    {
        if (!_open)
        {
            throw new InvalidOperationException(
                "This answer is closed: a query's handler adds to it during its Answer call only, and keeps it no longer."
            );
        }
        if (_count == _items.Length)
            Array.Resize(ref _items, _items.Length * 2);
        _items[_count++] = item;
    }

    /// <summary>How many items the buffer holds, every answer's since it was last emptied.</summary>
    internal int Count => _count;

    /// <summary>The items from <paramref name="start"/>, <paramref name="count"/> of them: one ask's answer.</summary>
    internal ReadOnlySpan<T> Items(int start, int count) => _items.AsSpan(start, count);

    /// <summary>Opens it for a handler's call.</summary>
    internal void Open() => _open = true;

    /// <summary>Closes it once the call is over, returned or thrown.</summary>
    internal void Close() => _open = false;

    /// <summary>Drops the items past the first <paramref name="count"/>: what a handler that threw had added.</summary>
    internal void Truncate(int count) => _count = count;

    /// <summary>
    /// Adds <paramref name="other"/>'s items after its own, growing once if they don't fit: a session joining the
    /// answers its worker gave in one frame (#402).
    /// </summary>
    internal void Append(Answer<T> other)
    {
        if (_count + other._count > _items.Length)
            Array.Resize(ref _items, Math.Max(_count + other._count, _items.Length * 2));
        Array.Copy(other._items, 0, _items, _count, other._count);
        _count += other._count;
    }
}

/// <summary>
/// Marks a call that changes the sim (decision 517): a spawn, a job's ask, a walk sent, a map edited, an event
/// published or read (a reader's place is saved). A query's
/// handler never makes one (LOUM2008), so asking leaves every peer's sim as it was. A game marks its own services' such
/// calls the same way, Messy's <c>MovementSystem.Send</c> among them.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ChangesSimAttribute : Attribute;

/// <summary>
/// The sim's query handlers (decision 517), one per query kind, as <see cref="CommandQueue"/> holds one handler per
/// command kind. Not sim state: nothing a load loses, the systems registering theirs again as they're made.
/// </summary>
internal sealed class QueryBook
{
    private readonly Dictionary<Type, object> _handlers = []; // by query kind; looked up only (D2)
    private readonly List<Type> _all = []; // the same, in the order they came

    /// <summary>How many kinds have a handler: what <see cref="Forget"/> goes back to.</summary>
    public int Count => _all.Count;

    /// <summary>True when kind <typeparamref name="TQuery"/> has a handler.</summary>
    public bool Answers<TQuery>()
        where TQuery : unmanaged => _handlers.ContainsKey(typeof(TQuery));

    /// <summary>Makes <paramref name="handler"/> the one that answers kind <typeparamref name="TQuery"/>.</summary>
    /// <exception cref="InvalidOperationException">The kind has a handler already.</exception>
    public void Add<TQuery, TAnswer>(IQueryHandler<TQuery, TAnswer> handler)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        if (!_handlers.TryAdd(typeof(TQuery), handler))
        {
            throw new InvalidOperationException(
                $"{typeof(TQuery).Name} has a handler already: each query kind is answered by one system."
            );
        }
        _all.Add(typeof(TQuery));
    }

    /// <summary>Forgets the handlers added since there were <paramref name="count"/>: a system's whose factory failed.</summary>
    public void Forget(int count)
    {
        for (var i = count; i < _all.Count; i++)
            _handlers.Remove(_all[i]);
        _all.RemoveRange(count, _all.Count - count);
    }

    /// <summary>Answers <paramref name="query"/> into <paramref name="answer"/>, by its kind's handler.</summary>
    /// <exception cref="InvalidOperationException">No handler answers the kind.</exception>
    public void Answer<TQuery, TAnswer>(in TQuery query, Answer<TAnswer> answer)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        if (!_handlers.TryGetValue(typeof(TQuery), out var handler))
            throw NoHandler<TQuery>();
        ((IQueryHandler<TQuery, TAnswer>)handler).Answer(query, answer);
    }

    /// <summary>What an ask of a kind no handler answers throws.</summary>
    public static InvalidOperationException NoHandler<TQuery>() =>
        new(
            $"No system answers {typeof(TQuery).Name}: a game's system says it does in its constructor, setup.Answer<{typeof(TQuery).Name}, ...>(this)."
        );
}
