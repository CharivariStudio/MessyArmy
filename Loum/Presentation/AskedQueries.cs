using System.Runtime.ExceptionServices;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// One query kind's asks in a session and their answers (decision 517), whatever its query: what a step goes through.
/// </summary>
internal abstract class AskedQueries
{
    /// <summary>
    /// The session's step: the answers given so far let go, then each ask waiting answered, as of the frame
    /// <paramref name="frame"/> that starts.
    /// </summary>
    public abstract void Step(long frame);

    /// <summary>The session is disposed: every handle of it refused from now on.</summary>
    public abstract void Close();
}

/// <summary>One query kind's asks, as a handle reads them: by its answer's type alone.</summary>
/// <typeparam name="T">What one item of an answer is.</typeparam>
internal abstract class AskedAnswers<T> : AskedQueries
    where T : unmanaged
{
    /// <summary>True when ask <paramref name="ticket"/> has its answer and it's this frame's.</summary>
    public abstract bool Ready(long ticket);

    /// <summary>True when ask <paramref name="ticket"/> waits for the next step.</summary>
    public abstract bool Waiting(long ticket);

    /// <summary>Ask <paramref name="ticket"/>'s answer, when it has one and it's this frame's.</summary>
    /// <exception cref="InvalidOperationException">Its answer came before the last step, or answering it threw.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public abstract bool TryGet(long ticket, out QueryAnswer<T> answer);
}

/// <summary>
/// The asks of query kind <typeparamref name="TQuery"/> in a session (decision 517), each by the number it was given in
/// order (its ticket), answered at once by the sim or, with the dev delay, by the next step. Their answers' items share
/// one buffer, grown once and emptied by each step, so asking allocates nothing once grown. Two frames' asks at most
/// are held: those the last step answered and this frame's.
/// </summary>
internal sealed class AskedAnswers<TQuery, TAnswer>(Sim sim) : AskedAnswers<TAnswer>
    where TQuery : unmanaged, IQuery<TAnswer>
    where TAnswer : unmanaged
{
    private readonly Answer<TAnswer> _buffer = new();
    private Entry[] _entries = new Entry[8]; // the asks held, from ticket _first on
    private int _count;
    private long _first = 1;
    private long _frame;
    private bool _closed;

    /// <summary>
    /// Asks <paramref name="query"/>: answered now, or, when <paramref name="delay"/> says so, by the next step.
    /// </summary>
    /// <exception cref="InvalidOperationException">No system answers the kind, or the sim refuses to answer now.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public QueryHandle<TAnswer> Ask(in TQuery query, bool delay)
    {
        ObjectDisposedException.ThrowIf(_closed, typeof(SimSession));
        var entry = new Entry { Query = query, Frame = _frame };
        if (delay)
        {
            if (!sim.Answers<TQuery>())
                throw QueryBook.NoHandler<TQuery>(); // said now, not by a step a frame later
        }
        else
        {
            entry.Start = _buffer.Count;
            entry.Tick = sim.Answer(query, _buffer);
            entry.Count = _buffer.Count - entry.Start;
            entry.Answered = true;
        }
        if (_count == _entries.Length)
            Array.Resize(ref _entries, _entries.Length * 2);
        _entries[_count++] = entry;
        return new QueryHandle<TAnswer>(this, _first + _count - 1);
    }

    /// <inheritdoc/>
    public override bool Ready(long ticket) =>
        !_closed
        && At(ticket) is >= 0 and var at
        && _entries[at].Answered
        && !_entries[at].Failed
        && _entries[at].Frame == _frame;

    /// <inheritdoc/>
    public override bool Waiting(long ticket) => !_closed && At(ticket) is >= 0 and var at && !_entries[at].Answered;

    /// <inheritdoc/>
    public override bool TryGet(long ticket, out QueryAnswer<TAnswer> answer)
    {
        ObjectDisposedException.ThrowIf(_closed, typeof(SimSession));
        var at = At(ticket);
        if (at >= 0 && !_entries[at].Answered)
        {
            answer = default;
            return false;
        }
        if (at < 0 || _entries[at].Frame != _frame)
        {
            throw new InvalidOperationException(
                "This answer came before the session's last Step, which let it go: ask again each frame its answer is needed."
            );
        }
        ref readonly var entry = ref _entries[at];
        if (entry.Failed)
        {
            throw new InvalidOperationException(
                "Answering this ask threw as the session stepped: Step threw the exception, its handler's."
            );
        }
        answer = new QueryAnswer<TAnswer>(_buffer.Items(entry.Start, entry.Count), entry.Tick);
        return true;
    }

    /// <inheritdoc/>
    public override void Step(long frame)
    {
        _frame = frame;
        // Every ask answered is let go, its items with it. Those that wait were asked in the frame that ended, after
        // every ask the step before answered, so they're the last held.
        var gone = 0;
        while (gone < _count && _entries[gone].Answered)
            gone++;
        if (gone > 0)
        {
            Array.Copy(_entries, gone, _entries, 0, _count - gone);
            _count -= gone;
            _first += gone;
        }
        _buffer.Truncate(0);
        ExceptionDispatchInfo? thrown = null;
        for (var at = 0; at < _count; at++)
        {
            ref var entry = ref _entries[at];
            if (entry.Answered)
                continue; // answered at once in a frame whose other asks waited, the delay turned off: let go too
            entry.Answered = true;
            entry.Frame = frame;
            entry.Start = _buffer.Count;
            try
            {
                entry.Tick = sim.Answer(entry.Query, _buffer);
            }
            catch (Exception e)
            {
                entry.Failed = true;
                thrown ??= ExceptionDispatchInfo.Capture(e); // the first goes on, once every other ask is answered
            }
            entry.Count = _buffer.Count - entry.Start;
        }
        thrown?.Throw();
    }

    /// <inheritdoc/>
    public override void Close() => _closed = true;

    // A ticket's place among the held asks; -1 for one let go.
    private int At(long ticket) => ticket >= _first ? (int)(ticket - _first) : -1;

    // An ask: its query, whether it's answered and in which frame (the frame it was asked in while it waits), and where
    // its items are in the buffer.
    private struct Entry
    {
        public TQuery Query;
        public bool Answered;
        public bool Failed;
        public long Frame;
        public int Start;
        public int Count;
        public long Tick;
    }
}
