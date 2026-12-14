namespace Loum.Presentation;

/// <summary>
/// A question asked of the sim through the session, and its answer once it has come: what an ask returns,
/// <c>session.CrewOf(site)</c>. Read it with <see cref="TryGet"/>. Its answer may be ready in the frame it was asked or
/// only by the next one, so a view keeps the handle while it's <see cref="Waiting"/>, and asks again once it's neither
/// waiting nor <see cref="Ready"/>. An answer lasts until the session's next <see cref="SimSession.Step"/>: read it in
/// the frame it's ready in.
/// </summary>
/// <remarks>
/// Decision 517: one API for every way the sim may run. On the main thread an ask is answered at once; on a worker
/// thread, between its ticks, so by the next frame unless a tick runs longer (#402, decision B2-2). Dev builds can
/// delay every answer by a frame,
/// <c>SimSession.DelayAnswers</c>, so the waiting path of every view runs on the main thread too. A default
/// handle was never asked: neither waiting nor ready.
/// </remarks>
/// <typeparam name="T">What one item of the answer is: <see cref="CrewMember"/> for <see cref="CrewOf"/>.</typeparam>
/// <example>
/// A site's crew asked by a view each frame, the waiting path shown as such:
/// <code source="Docs/Presenter/Snippets/Queries/CrewOf.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly struct QueryHandle<T> : IEquatable<QueryHandle<T>>
    where T : unmanaged
{
    private readonly AskedAnswers<T>? _answers; // null: never asked
    private readonly long _ticket;

    /// <summary>The ask numbered <paramref name="ticket"/> of <paramref name="answers"/>' query kind.</summary>
    internal QueryHandle(AskedAnswers<T> answers, long ticket)
    {
        _answers = answers;
        _ticket = ticket;
    }

    /// <summary>
    /// True when its answer has come and is still current: <see cref="TryGet"/> gives it, until the session's next
    /// <see cref="SimSession.Step"/>.
    /// </summary>
    public bool Ready => _answers is not null && _answers.Ready(_ticket);

    /// <summary>
    /// True while its answer hasn't come yet: it will be ready after a later <see cref="SimSession.Step"/>, the next one
    /// unless the sim runs on a worker whose tick is longer than a frame. Keep the handle meanwhile; asking again would
    /// wait as long.
    /// </summary>
    public bool Waiting => _answers is not null && _answers.Waiting(_ticket);

    /// <summary>
    /// Gives its answer when it's <see cref="Ready"/>. False while it's <see cref="Waiting"/>: show what the view showed
    /// before, or that it's coming.
    /// </summary>
    /// <param name="answer">Its answer when ready; empty otherwise.</param>
    /// <exception cref="InvalidOperationException">
    /// The handle was never asked (a default one), or its answer came before the session's last step, which let it go:
    /// ask again each frame the answer is needed. Or, in a dev build delaying answers, answering it threw, as the step
    /// did.
    /// </exception>
    /// <exception cref="ObjectDisposedException">Its session is disposed.</exception>
    public bool TryGet(out QueryAnswer<T> answer)
    {
        if (_answers is null)
        {
            throw new InvalidOperationException(
                "This query handle was never asked: take one from an ask, session.CrewOf(site) say."
            );
        }
        return _answers.TryGet(_ticket, out answer);
    }

    /// <summary>True when <paramref name="other"/> is the same ask.</summary>
    public bool Equals(QueryHandle<T> other) => ReferenceEquals(_answers, other._answers) && _ticket == other._ticket;

    /// <summary>True when <paramref name="obj"/> is a handle of the same ask.</summary>
    public override bool Equals(object? obj) => obj is QueryHandle<T> other && Equals(other);

    /// <summary>A hash of the ask.</summary>
    public override int GetHashCode() => HashCode.Combine(_answers, _ticket);

    /// <summary>True when both are the same ask.</summary>
    public static bool operator ==(QueryHandle<T> left, QueryHandle<T> right) => left.Equals(right);

    /// <summary>True when they're different asks.</summary>
    public static bool operator !=(QueryHandle<T> left, QueryHandle<T> right) => !left.Equals(right);
}

/// <summary>
/// The answer to a question asked of the sim: its items, none or several, and the tick it was taken at. A question of
/// one value answers with one item, or none for "nothing there". Loop over it with <c>foreach</c>. It reads the
/// session's own memory, valid until the session's next <see cref="SimSession.Step"/>: copy what a view keeps longer.
/// </summary>
/// <typeparam name="T">What one item is.</typeparam>
public readonly ref struct QueryAnswer<T>
    where T : unmanaged
{
    /// <summary>The answer of <paramref name="items"/>, taken at <paramref name="tick"/>.</summary>
    internal QueryAnswer(ReadOnlySpan<T> items, long tick)
    {
        Items = items;
        Tick = tick;
    }

    /// <summary>Its items, in the order the sim gave them.</summary>
    public ReadOnlySpan<T> Items { get; }

    /// <summary>
    /// The tick it was taken at: how many ticks the sim had run, as <see cref="SimSession.Tick"/> said then. When it's
    /// older than the snapshot's tick, what it says may have changed since.
    /// </summary>
    public long Tick { get; }

    /// <summary>How many items it has: 0 for none.</summary>
    public int Length => Items.Length;

    /// <summary>True when it has no item.</summary>
    public bool IsEmpty => Items.IsEmpty;

    /// <summary>The item at <paramref name="index"/>, from 0.</summary>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> isn't below <see cref="Length"/>.</exception>
    public T this[int index] => Items[index];

    /// <summary>Loops over its items, for <c>foreach</c>.</summary>
    public ReadOnlySpan<T>.Enumerator GetEnumerator() => Items.GetEnumerator();
}
