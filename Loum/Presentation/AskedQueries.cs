using System.Runtime.ExceptionServices;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// One query kind's asks in a session and their answers (decision 517), whatever its query: what a step goes through.
/// </summary>
internal abstract class AskedQueries(Sim sim)
{
    /// <summary>
    /// The sim the presenter's thread asks: the game the frame shows, another once it shows a restart's (#403). The
    /// worker answers from the sim it holds, which it hands its kind's <c>Give</c>.
    /// </summary>
    public Sim Sim { get; set; } = sim;

    /// <summary>
    /// The session's step, the sim on the presenter's thread: the answers given so far let go, then each ask waiting
    /// answered, as of the frame <paramref name="frame"/> that starts.
    /// </summary>
    public abstract void Step(long frame);

    /// <summary>
    /// The session's step, the sim on its worker (#402): the answers given so far let go when
    /// <paramref name="letGo"/> says a frame starts, then, when <paramref name="given"/> says the presenter holds the
    /// worker's answers, those it gave since taken, as frame <paramref name="frame"/>'s.
    /// </summary>
    /// <returns>What the first handler that threw among those taken threw; null when none did.</returns>
    public abstract ExceptionDispatchInfo? Take(long frame, bool given, bool letGo);

    /// <summary>
    /// A restart (#403): every ask held let go, answered or waiting, so its handle is neither waiting nor ready and a
    /// view asks again; an answer the worker gives one later is dropped as the step takes it.
    /// </summary>
    public abstract void Drop();

    /// <summary>The session is disposed: every handle of it refused from now on.</summary>
    public abstract void Close();
}

/// <summary>One query kind's asks, as a handle reads them: by its answer's type alone.</summary>
/// <typeparam name="T">What one item of an answer is.</typeparam>
internal abstract class AskedAnswers<T>(Sim sim) : AskedQueries(sim)
    where T : unmanaged
{
    /// <summary>True when ask <paramref name="ticket"/> has its answer and it's this frame's.</summary>
    public abstract bool Ready(long ticket);

    /// <summary>True when ask <paramref name="ticket"/> waits for a later step.</summary>
    public abstract bool Waiting(long ticket);

    /// <summary>Ask <paramref name="ticket"/>'s answer, when it has one and it's this frame's.</summary>
    /// <exception cref="InvalidOperationException">Its answer came before the last step, or answering it threw.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public abstract bool TryGet(long ticket, out QueryAnswer<T> answer);
}

/// <summary>
/// The asks of query kind <typeparamref name="TQuery"/> in a session (decision 517), each by the number it was given in
/// order (its ticket). With the sim on the presenter's thread, answered at once by the sim or, with the dev delay, by
/// the next step; with the sim on a worker (#402), noted waiting, answered by the worker as it takes the frame's orders,
/// and taken by the first step after. Their answers' items share one buffer, grown once and emptied by each step, so
/// asking allocates nothing once grown. Those a step answered are held until the next, and those waiting, the asks of
/// one frame or, the sim on a worker mid-tick, of a few.
/// </summary>
internal sealed class AskedAnswers<TQuery, TAnswer>(Sim sim) : AskedAnswers<TAnswer>(sim)
    where TQuery : unmanaged, IQuery<TAnswer>
    where TAnswer : unmanaged
{
    private Answer<TAnswer> _buffer = new(); // the frame's answers' items
    private Entry[] _entries = new Entry[8]; // the asks held, from ticket _first on
    private int _count;
    private long _first = 1;
    private long _frame;
    private bool _closed;

    // The worker's side (#402): the answers it gave since the presenter last took them, their items in _back, written
    // only while the worker holds the session's answers and read only while the presenter does.
    private Answer<TAnswer> _back = new();
    private Given[] _given = new Given[8];
    private int _givenCount;
    private ExceptionDispatchInfo? _givenThrown;
    private long _givenThrownTicket; // its ask's: said only while the ask is held, not dropped by a restart (#403)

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
            if (!Sim.Answers<TQuery>())
                throw QueryBook.NoHandler<TQuery>(); // said now, not by a step a frame later
        }
        else
        {
            entry.Start = _buffer.Count;
            entry.Tick = Sim.Answer(query, _buffer);
            entry.Count = _buffer.Count - entry.Start;
            entry.Answered = true;
        }
        return Hold(entry);
    }

    /// <summary>
    /// The sim on a worker (#402): notes <paramref name="query"/> waiting, for the worker to answer
    /// (<see cref="Give"/>) once the frame's orders carry it there.
    /// </summary>
    /// <param name="query">The question.</param>
    /// <param name="ticket">Its number, which the worker answers it by.</param>
    /// <exception cref="InvalidOperationException">No system answers the kind.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public QueryHandle<TAnswer> Note(in TQuery query, out long ticket)
    {
        ObjectDisposedException.ThrowIf(_closed, typeof(SimSession));
        if (!Sim.Answers<TQuery>()) // its handlers are fixed once the sim has ticked: read from any thread
            throw QueryBook.NoHandler<TQuery>(); // said now, not by a step a frame later
        var handle = Hold(new Entry { Query = query, Frame = _frame });
        ticket = _first + _count - 1;
        return handle;
    }

    /// <summary>
    /// On the sim's worker, holding the session's answers (#402): answers ask <paramref name="ticket"/>,
    /// <paramref name="query"/>, from the sim as its last tick left it, for the presenter's next step to take. A handler
    /// that throws fails that ask alone, and the step that takes it says why.
    /// </summary>
    public void Give(Sim sim, in TQuery query, long ticket)
    {
        if (_givenCount == _given.Length)
            Array.Resize(ref _given, _given.Length * 2);
        var start = _back.Count;
        var given = new Given { Ticket = ticket, Start = start };
        try
        {
            given.Tick = sim.Answer(query, _back);
        }
        catch (Exception e)
        {
            given.Failed = true;
            if (_givenThrown is null)
            {
                _givenThrown = ExceptionDispatchInfo.Capture(e); // the first goes on, at the step that takes it
                _givenThrownTicket = ticket;
            }
        }
        given.Count = _back.Count - start;
        _given[_givenCount++] = given;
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
        LetGo(frame);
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
                entry.Tick = Sim.Answer(entry.Query, _buffer);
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
    public override ExceptionDispatchInfo? Take(long frame, bool given, bool letGo)
    {
        if (letGo)
            LetGo(frame);
        if (!given || _givenCount == 0)
            return null;
        // A frame that starts: the worker's items become the frame's, and the frame's emptied buffer the worker's next.
        // Within a frame (a settle after its step): the worker's items after those the frame holds, which stay.
        var offset = 0;
        if (letGo)
        {
            (_buffer, _back) = (_back, _buffer);
        }
        else
        {
            offset = _buffer.Count;
            _buffer.Append(_back);
            _back.Truncate(0);
        }
        for (var i = 0; i < _givenCount; i++)
        {
            ref readonly var answer = ref _given[i];
            var at = At(answer.Ticket);
            if (at < 0)
                continue; // dropped by a restart (#403): an ask otherwise waits until it's taken
            ref var entry = ref _entries[at];
            entry.Answered = true;
            entry.Failed = answer.Failed;
            entry.Frame = frame;
            entry.Start = offset + answer.Start;
            entry.Count = answer.Count;
            entry.Tick = answer.Tick;
        }
        _givenCount = 0;
        var thrown = _givenThrown is not null && At(_givenThrownTicket) >= 0 ? _givenThrown : null;
        _givenThrown = null;
        return thrown;
    }

    /// <inheritdoc/>
    public override void Drop()
    {
        _first += _count;
        _count = 0;
        _buffer.Truncate(0);
    }

    /// <inheritdoc/>
    public override void Close() => _closed = true;

    // Every ask answered is let go, its items with it: those answered come first, the worker answering in the order
    // asked, and those that wait after them.
    private void LetGo(long frame)
    {
        _frame = frame;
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
    }

    // Holds `entry` as the next ask, its handle returned.
    private QueryHandle<TAnswer> Hold(in Entry entry)
    {
        if (_count == _entries.Length)
            Array.Resize(ref _entries, _entries.Length * 2);
        _entries[_count++] = entry;
        return new QueryHandle<TAnswer>(this, _first + _count - 1);
    }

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

    // An answer the worker gave: its ask's ticket, where its items are in the worker's buffer, the tick it was taken at,
    // and whether its handler threw.
    private struct Given
    {
        public long Ticket;
        public int Start;
        public int Count;
        public long Tick;
        public bool Failed;
    }
}
