using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// A session's worker (decision 517 as amended, mode B, #402): the thread a <see cref="SimThread.Worker"/> session's
/// sim runs on, ticking on its own clock at the data's rate, so the presenter's frames never delay the sim, and the
/// orders the presenter's thread hands it.
/// <list type="bullet">
/// <item>The clock (decision B2-1): each tick is due a tick's length after the one before, waited for on a timed wait
/// (<see cref="Wakes.Wait(int)"/>), and stamped on its snapshot with when it was due, which the session interpolates
/// against. A worker more than <see cref="MostWaiting"/> ticks behind drops the rest (B2-4), as a slow frame does on the
/// presenter's thread. Paused, it runs only the ticks asked.</item>
/// <item>The orders (<see cref="WorkerOrders"/>): two sets, the presenter filling one while the worker carries the other
/// out. The presenter holds its set only while it writes one order (<see cref="BeginOrders"/>) and wakes the worker
/// after; the worker, at each turn of its loop between two ticks, swaps the sets when the presenter isn't writing and
/// its set holds something, so an order reaches it as soon as it's made, or as the tick it's in ends: nothing is lost,
/// and neither thread waits for more than the other's few writes. It keeps each command in the relay for its own next
/// tick plus the input delay, answers each ask at the tick it's at, and adds the ticks asked, counting those it runs
/// on each snapshot it publishes (#415), so a step is answered by its own ticks, never by the clock's.</item>
/// <item>The answers: the worker writes them only while it holds the session's answers, and the presenter's step takes
/// them only while it does (<see cref="EnterAnswers"/>); a step that finds the worker answering leaves them a frame
/// more (B2-2).</item>
/// <item>A fault, a tick's, an answer's or a publish's, is caught and kept for the presenter's next step; the worker then
/// waits for the stop. The stop ends the loop at its next turn, after the tick it's in.</item>
/// </list>
/// </summary>
internal sealed class SimWorker : IDisposable
{
    /// <summary>The most ticks the clock runs to catch up when it fell behind: the rest are dropped (decision B2-4).</summary>
    public const int MostWaiting = 5;

    // How often a worker serving the Explorer answers it while idle: about a frame (decision 357).
    private const int ExplorerEvery = 16;

    // Who holds the presenter's set: no one, the presenter writing an order, or the worker swapping the sets.
    private const int Free = 0;
    private const int Writing = 1;
    private const int Swapping = 2;

    // What the worker is doing, for a settle or a stop that gives up.
    private const int Starting = 0;
    private const int Taking = 1;
    private const int Ticking = 2;
    private const int Idle = 3;
    private const int Failed = 4;
    private const int Stopped = 5;
    private const int Restarting = 6;

    // How the worker's thread ends: running, returned, or given up on by the session, the sim then freed by the worker.
    private const int Running = 0;
    private const int Returned = 1;
    private const int GivenUp = 2;

    private readonly SimSession _session;
    private readonly SentKinds _sent;
    private readonly int _player;
    private readonly long _tickLength; // in Stopwatch ticks
    private readonly Wakes _wakes = new();
    private readonly WorkerOrders[] _sets; // the two, sharing one store a kind
    private readonly Thread _thread;

    private int _mine; // the presenter's set, read and swapped only under _filling
    private int _filling = Free;
    private volatile bool _carrying; // the worker carries a set out: set as it swaps, under _filling
    private int _answers; // who holds the answers: 0 no one, 1 the worker, 2 the presenter
    private long _stepsAsked; // the presenter's: the ticks it asked, all told
    private long _stepsRun; // the worker's: the asked ones it ran
    private volatile bool _stop;
    private ExceptionDispatchInfo? _fault;
    private int _faultSaid;
    private int _doing = Starting;
    private long _doingTick; // the tick the worker was at as it began what it's doing
    private long _allocated; // the worker's thread's managed bytes, as it last gave work back
    private int _end = Running;

    // The worker's own.
    private bool _paused;
    private long _stepsDue;
    private long _next; // when the clock's next tick is due, in Stopwatch ticks

    /// <summary>
    /// The worker of <paramref name="session"/>'s sim, its commands kept in the session's relay
    /// as <paramref name="player"/>'s, their kinds noted in <paramref name="sent"/>; a tick each
    /// <paramref name="tickLength"/>. Not started yet.
    /// </summary>
    public SimWorker(SimSession session, SentKinds sent, int player, TimeSpan tickLength)
    {
        _session = session;
        _sent = sent;
        _player = player;
        _tickLength = Math.Max(1, tickLength.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);
        Dictionary<Type, WorkerOrders.IKindOrders> stores = []; // the presenter's alone, looked up only (D2)
        _sets = [new WorkerOrders(0, stores), new WorkerOrders(1, stores)];
        _thread = new Thread(Run) { Name = "Loum sim worker", IsBackground = true }; // never keeps a process alive
    }

    /// <summary>Whether <see cref="Start"/> has run.</summary>
    public bool Started { get; private set; }

    /// <summary>The worker's thread, for the tests: gone once the session is disposed.</summary>
    public Thread Thread => _thread;

    /// <summary>
    /// The managed bytes the worker's thread had allocated as it last gave work back, Loum's workers' for its passes
    /// with them: read after a settle, two readings' difference is what the worker allocated between (decision 49).
    /// </summary>
    public long Allocated => Volatile.Read(ref _allocated);

    /// <summary>
    /// On the presenter's thread, the sim idle on it: starts the worker, which takes the sim to its own thread, the
    /// clock paused or not as <paramref name="paused"/> says.
    /// </summary>
    public void Start(bool paused)
    {
        _paused = paused;
        Started = true;
        _thread.Start();
    }

    /// <summary>
    /// On the presenter's thread: asks <paramref name="ticks"/> ticks more of the worker, run at once whatever its clock,
    /// carried by the next set handed over.
    /// </summary>
    public void AskTicks(int ticks)
    {
        var set = BeginOrders();
        if (set.Restarts.Count > 0)
            set.TicksAfterRestart += ticks; // #403: run on the new game, as the presenter's thread runs them
        else
            set.Ticks += ticks;
        _stepsAsked += ticks;
        EndOrders();
    }

    /// <summary>
    /// On the presenter's thread: the set to write one order into, held until <see cref="EndOrders"/>, which follows
    /// at once. The worker holds it only to swap the two sets: a few writes.
    /// </summary>
    public WorkerOrders BeginOrders()
    {
        var spinner = new SpinWait();
        while (Interlocked.CompareExchange(ref _filling, Writing, Free) != Free)
            spinner.SpinOnce(sleep1Threshold: -1); // the worker swapping: a few writes
        return _sets[_mine];
    }

    /// <summary>On the presenter's thread: lets the set go after <see cref="BeginOrders"/>, and wakes the worker.</summary>
    public void EndOrders()
    {
        Volatile.Write(ref _filling, Free); // after the order's last write: the worker reads it whole
        _wakes.Wake();
    }

    /// <summary>
    /// On the presenter's thread: takes the answers the worker gave since the last take, unless the worker is giving
    /// some now; <see cref="ExitAnswers"/> after.
    /// </summary>
    /// <returns>True when the presenter holds them.</returns>
    public bool EnterAnswers() => Interlocked.CompareExchange(ref _answers, 2, 0) == 0;

    /// <summary>On the presenter's thread: gives the answers back, after <see cref="EnterAnswers"/>.</summary>
    public void ExitAnswers() => Volatile.Write(ref _answers, 0);

    /// <summary>
    /// On the presenter's thread: throws what failed on the worker, if anything has: its own exception the first time,
    /// as the presenter's own step would have thrown it, then one saying the sim failed.
    /// </summary>
    public void ThrowIfFaulted()
    {
        var fault = Volatile.Read(ref _fault);
        if (fault is null)
            return;
        if (Interlocked.Exchange(ref _faultSaid, 1) == 0)
            fault.Throw();
        throw new InvalidOperationException(
            "The sim failed on its worker thread, which a step threw already: dispose the session.",
            fault.SourceException
        );
    }

    /// <summary>
    /// On the presenter's thread: true when the worker has taken every order and carried each out, and ran every tick
    /// asked.
    /// </summary>
    public bool Settled
    {
        get
        {
            var spinner = new SpinWait();
            while (Interlocked.CompareExchange(ref _filling, Writing, Free) != Free)
                spinner.SpinOnce(sleep1Threshold: -1);
            var taken = _sets[_mine].IsEmpty && !_carrying; // read together: the worker swaps and starts as one
            Volatile.Write(ref _filling, Free);
            return taken && Volatile.Read(ref _stepsRun) == _stepsAsked;
        }
    }

    /// <summary>
    /// On the presenter's thread: waits until the worker has carried out every order and run every tick asked, or
    /// <paramref name="bound"/> has passed.
    /// </summary>
    /// <exception cref="TimeoutException">The bound passed first: the message says what the worker was doing.</exception>
    /// <exception cref="Exception">What failed on the worker, as <see cref="ThrowIfFaulted"/> throws it.</exception>
    public void Settle(TimeSpan bound)
    {
        var start = Stopwatch.GetTimestamp();
        var spinner = new SpinWait();
        while (true)
        {
            ThrowIfFaulted();
            if (Settled)
                return;
            if (Stopwatch.GetElapsedTime(start) > bound)
                throw new TimeoutException($"The sim's worker didn't settle within {bound}: {Doing()}.");
            spinner.SpinOnce(); // a short wait spins, a long one sleeps
        }
    }

    /// <summary>
    /// On the presenter's thread: stops the worker and waits for its thread to end, at most <paramref name="bound"/>.
    /// The sim is then idle (or failed) and its own to move. When the bound passes first, the worker is given up on: it
    /// frees the sim itself, on its own thread, once the tick it's in ends.
    /// </summary>
    /// <returns>Null when the thread ended; otherwise what the worker was doing, said by the session.</returns>
    public string? Stop(TimeSpan bound)
    {
        _stop = true;
        _wakes.Wake();
        if (_thread.Join(bound) || Interlocked.CompareExchange(ref _end, GivenUp, Running) != Running)
        {
            _thread.Join(); // it returned, or is returning past the bound: gone in a moment
            Dispose();
            return null;
        }
        return Doing();
    }

    /// <summary>
    /// Frees what the worker waits on: once its thread has ended, or was never started. <see cref="Stop"/> calls it, or
    /// the worker itself when given up on.
    /// </summary>
    public void Dispose() => _wakes.Dispose();

    // What the worker is doing, in words.
    private string Doing() =>
        Volatile.Read(ref _doing) switch
        {
            Starting => "starting",
            Taking => $"taking the frame's orders at tick {Volatile.Read(ref _doingTick)}",
            Ticking => $"in tick {Volatile.Read(ref _doingTick) + 1}",
            Idle => $"waiting at tick {Volatile.Read(ref _doingTick)}",
            Failed => "failed",
            Restarting => $"restarting the game at tick {Volatile.Read(ref _doingTick)}",
            _ => "stopped",
        };

    // The thread's body: the sim made this thread's, then orders and ticks until told to stop.
    private void Run()
    {
        try
        {
            // Its first act: this thread prepared, so its first tick allocates nothing.
            _session.Sim.MoveToCurrentThread();
            _next = Stopwatch.GetTimestamp() + _tickLength; // the first tick due a tick after the start
        }
        catch (Exception e)
        {
            Fail(e);
        }
        while (!_stop)
        {
            try
            {
                Take();
                if (!Tick())
                    Wait();
            }
            catch (Exception e) // caught whatever it is: an exception left on a thread of its own ends the process
            {
                Fail(e);
            }
        }
        End();
    }

    // Takes the presenter's set when it holds something, the other given it to fill, and carries it out. The presenter
    // holds its set for a few writes only, so the worker spins those out rather than skip the set: a wake the presenter
    // gave while it held the set would otherwise be spent on a turn that took nothing, and the set left until the next.
    private void Take()
    {
        var spinner = new SpinWait();
        while (Interlocked.CompareExchange(ref _filling, Swapping, Free) != Free)
            spinner.SpinOnce(sleep1Threshold: -1);
        var set = _sets[_mine];
        if (set.IsEmpty)
        {
            Volatile.Write(ref _filling, Free);
            return;
        }
        _mine ^= 1; // the other, emptied as the last one carried out ended
        _carrying = true;
        Volatile.Write(ref _filling, Free);
        try
        {
            if (Volatile.Read(ref _fault) is null)
                Carry(set);
        }
        finally
        {
            set.Clear();
            Volatile.Write(ref _allocated, Allocations.ManagedBytes);
            _carrying = false; // last: its answers are given, and the set empty for the next swap
        }
    }

    private void Carry(WorkerOrders set)
    {
        Doing(Taking);
        _stepsDue += set.Ticks;
        if (set.Pause != WorkerOrders.Unchanged)
        {
            var paused = set.Pause == WorkerOrders.Paused;
            if (_paused && !paused)
                _next = Stopwatch.GetTimestamp() + _tickLength; // the clock runs on from now, a tick away
            _paused = paused;
        }
        if (set.Asks)
        {
            var spinner = new SpinWait();
            while (Interlocked.CompareExchange(ref _answers, 1, 0) != 0)
                spinner.SpinOnce(sleep1Threshold: -1); // the presenter's take: a few swaps
            Tracy.BeginZone(Tracy.Zone.Answers);
            try
            {
                set.Carry(_session.Sim, _session.Running, _session.Relay, _sent, _player, _session.Snapshot.Writer);
            }
            finally
            {
                Tracy.EndZone();
                Volatile.Write(ref _answers, 0);
            }
        }
        else
        {
            set.Carry(_session.Sim, _session.Running, _session.Relay, _sent, _player, _session.Snapshot.Writer);
        }
        if (set.Restarts.Count > 0)
            Restart(set.Restarts);
        _stepsDue += set.TicksAfterRestart;
        set.Read?.Invoke(_session.Sim);
    }

    // The restarts ordered (#403), between two ticks, after the set's commands and asks, which go with the old game.
    // One that ran publishes the new game at once, and the ticks still due go: the asked ones counted run, so a settle
    // ends, and the clock's next a tick from now. The outcome is said after the publish, so a take that reads it finds
    // the new game's buffer handed over already.
    private void Restart(List<Func<Sim, RestartResult>> orders)
    {
        var ran = false;
        string? refusal = null;
        try
        {
            foreach (var order in orders)
            {
                Doing(Restarting);
                if (_session.CarryRestart(order, out refusal))
                    ran = true;
            }
        }
        finally // a restart that ran is published even when what came after it threw: the old sim's dispose, say
        {
            if (ran)
            {
                var now = Stopwatch.GetTimestamp();
                _next = now + _tickLength;
                _session.Snapshot.Writer.StepsRun += _stepsDue; // #415: a step's number reached, its game gone
                _session.PublishRestart(now);
                Interlocked.Add(ref _stepsRun, _stepsDue); // after the publish: a settle sees it
                _stepsDue = 0;
            }
            _session.Carried(refusal);
        }
        _session.ThrowIfFreeing(); // the new game published: the worker faults, as on a tick's failure
    }

    // Runs one tick when one is due: one asked first, else the clock's. False when none is.
    private bool Tick()
    {
        if (Volatile.Read(ref _fault) is not null)
            return false;
        var now = Stopwatch.GetTimestamp();
        long due;
        var asked = _stepsDue > 0;
        if (asked)
        {
            due = now;
        }
        else if (!_paused && now >= _next)
        {
            var waiting = (now - _next) / _tickLength + 1;
            if (waiting > MostWaiting)
                _next += (waiting - MostWaiting) * _tickLength; // decision B2-4: the rest dropped, the game slowed
            due = _next;
            _next += _tickLength;
        }
        else
        {
            return false;
        }
        Doing(Ticking);
        if (asked)
            _session.Snapshot.Writer.StepsRun++; // #415: an asked tick counted, carried by its publish; the clock's never
        _session.PublishTick(due);
        if (asked)
        {
            _stepsDue--;
            _next = now + _tickLength; // the clock runs on from the tick asked
        }
        Volatile.Write(ref _allocated, Allocations.ManagedBytes);
        if (asked)
            Interlocked.Increment(ref _stepsRun); // last: a settle sees the tick published
        return true;
    }

    // Idle until a set comes, the clock's next tick is due, or the Explorer is to be answered.
    private void Wait()
    {
        var failed = Volatile.Read(ref _fault) is not null;
        if (!failed)
        {
            Doing(Idle);
            if (_session.Sim.Serving)
                _session.Sim.AnswerExplorer(); // decision 357: between two ticks, on each idle turn
            Volatile.Write(ref _allocated, Allocations.ManagedBytes);
        }
        var timeout = Timeout.Infinite;
        if (!failed && !_paused)
        {
            var left = _next - Stopwatch.GetTimestamp();
            if (left <= 0)
                return;
            timeout = (int)Math.Min(int.MaxValue, (left * 1_000 + Stopwatch.Frequency - 1) / Stopwatch.Frequency);
        }
        if (!failed && _session.Sim.Serving)
            timeout = timeout == Timeout.Infinite ? ExplorerEvery : Math.Min(timeout, ExplorerEvery);
        _wakes.Wait(timeout);
    }

    private void Doing(int doing)
    {
        Volatile.Write(ref _doingTick, _session.Sim.Tick);
        Volatile.Write(ref _doing, doing);
    }

    private void Fail(Exception e)
    {
        Interlocked.CompareExchange(ref _fault, ExceptionDispatchInfo.Capture(e), null); // the first said
        Volatile.Write(ref _doing, Failed);
    }

    // The thread's end: the sim left idle or failed for the session to take back, or, when the session gave up waiting,
    // freed here, on its own thread.
    private void End()
    {
        Volatile.Write(ref _doing, Stopped);
        if (Interlocked.CompareExchange(ref _end, Returned, Running) != GivenUp)
            return;
        try
        {
            _session.Free();
        }
        catch (Exception) // no one to tell: the session's dispose said it gave up, and nothing waits on this thread
        {
            // The sim stays as Dispose left it.
        }
        Dispose();
    }
}
