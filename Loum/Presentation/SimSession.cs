using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A presenter's link to one running sim: it runs the sim's ticks, gives what there is to draw, and takes the
/// player's orders. Each frame, call <see cref="Step"/> once, then read <see cref="Snapshot"/> for the units and the
/// map's changes, <see cref="Map"/> for what can't change about the map and <see cref="Looks"/> for what each entry of
/// the data shows, send the player's orders with <see cref="Send{T}(in T)"/>, those still to run in
/// <see cref="Pending{T}"/> and the ones the sim refuses coming back in <see cref="Snapshot.Rejections"/>, and ask the
/// sim what a view needs to know with the game's queries, <c>session.CrewOf(site)</c> or the map's own tiles,
/// <c>session.TilesOf()</c>, which <see cref="Ask{TQuery, TAnswer}"/> answers. The sim runs on the thread that made the
/// session, each step running the ticks the frame's clock gives, or on a thread of its own, ticking on its own clock
/// (<see cref="SimThread"/>): the views read, send and ask the same way. The session owns the sim it's given: dispose
/// the session, never the sim. A new game, a load or a reload runs in the same session, the views keeping what they
/// took (<see cref="Restart(Func{Sim, Sim})"/>). Use it from the thread that made it. In Godot, the kit's
/// <c>SimHost</c> holds the game's session and steps it every frame.
/// </summary>
/// <remarks>
/// #104; "Presenter layers" in Docs/Architecture.md; decision 517's run modes, A on the caller's thread and B on a
/// worker (#402). It builds the snapshot once after a frame's steps, or, on a worker, after every tick, and hands out
/// what a presenter reads (decision 506). A presenter only passes the sim to it, never uses it: the presenter profile
/// refuses <c>Loum.Core</c>'s members.
/// </remarks>
/// <example>
/// A session started from a new game, stepped once a frame by a fixed-step clock, its snapshot read after the steps:
/// <code source="Docs/Presenter/Snippets/Session.cs" region="StartAndStep" lang="csharp"/>
/// The same game's sim on a thread of its own, ticking on its own clock, each frame taking what it published:
/// <code source="Docs/Presenter/Snippets/Session.cs" region="Worker" lang="csharp"/>
/// </example>
public sealed class SimSession : IDisposable, ICommandSink
{
    private readonly SentKinds _sent = new(); // decision 515: which command each rejection answers
    private readonly PendingCommands _pending = new(); // #407: the commands sent and not run yet, the presenter's
    private readonly CommandCallbacks _callbacks = new(); // #407: commands sent with a callback, until their outcome
    private readonly Dictionary<Type, AskedQueries> _askedByKind = []; // decision 517: by query kind; looked up only
    private readonly List<AskedQueries> _asked = []; // the same, in the order first asked, for each step
    private readonly SimWorker? _worker; // mode B's (#402); null in mode A
    private readonly List<Func<Sim, RestartResult>> _restarts = []; // mode A: ordered, carried out by the next step
    private readonly int _inputDelay; // the relay's, the same for every game's

    // The sim's side, on its thread alone: another game's after a restart (#403).
    private Sim _sim;
    private CommandRelay _relay; // decision 517: the loopback, with the session's input delay
    private long _carried; // the restart orders carried out, ran or refused
    private long _ran; // the restarts that ran
    private RestartOutcome? _outcome; // mode B: the last orders' outcome, written by the worker after its publish
    private ExceptionDispatchInfo? _freeing; // what an old sim's dispose threw, said once the new game runs

    // The presenter's side.
    private RunningGame _shown; // the game the frame shows
    private long _restartsAsked; // the restart orders made
    private long _restartsTaken; // the orders whose outcome a step took
    private long _nextSequence; // mode B: the player's next command's number, given as it's sent
    private bool _paused;
    private float _alpha = 1;
    private long _frame; // one more each step: an answer is its frame's
    private long _stepsAsked; // #415: the ticks the steps asked, all told: the last step's number
    private bool _disposed;
    private bool _calling; // #407: the commands' callbacks are being called, which may not step

    /// <summary>
    /// Starts a session on <paramref name="sim"/> and builds its first snapshot, of the sim's current tick. The session
    /// owns the sim from then on, even when this throws: the sim is then disposed. The one exception is a sim whose map
    /// another session already shows: refused before it's taken, and left to that session.
    /// </summary>
    /// <remarks>
    /// One session sees a sim's map at a time (decision 506): its first snapshot opens the map's door, through which
    /// the game's map pushes its fixed facts (decision 517, amended), read here once. If building that snapshot fails,
    /// the sim is disposed and the exception goes on: it's owned either way. On a worker (#402), the sim stays on this
    /// thread until the first <see cref="Step"/>, so the channels a game takes as it starts fill at once: the worker
    /// and its clock start there.
    /// </remarks>
    /// <param name="sim">A sim with the game's systems added, before or after its first step.</param>
    /// <param name="player">The player it sends commands as: 0 for the one player of a game on one machine.</param>
    /// <param name="inputDelay">
    /// How many ticks later than the next one a command sent runs: 0, the default, for the next tick. A game played over
    /// a network delays its commands to hide the network's latency; on one machine, a delay lets you feel what players
    /// would.
    /// </param>
    /// <param name="thread">
    /// Where the sim runs: <see cref="SimThread.Caller"/>, the default, on this thread, each step running its ticks; or
    /// <see cref="SimThread.Worker"/>, on a thread of its own, ticking on its own clock.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="sim"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="player"/> or <paramref name="inputDelay"/> is negative, or <paramref name="thread"/> isn't one of
    /// <see cref="SimThread"/>'s: the sim is disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Another session shows the sim's map: the sim is left to it, not disposed. Or the game's map gave no facts when
    /// the session first read it: the sim is disposed.
    /// </exception>
    public SimSession(Sim sim, int player = 0, int inputDelay = 0, SimThread thread = SimThread.Caller)
    {
        ArgumentNullException.ThrowIfNull(sim);
        if (sim.MapOpen)
        {
            throw new InvalidOperationException(
                "Another session sees this sim's map: one session sees it at a time (decision 506), so the sim is left to that one."
            );
        }
        _sim = sim;
        Snapshot? snapshot = null;
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegative(player);
            if (thread is not (SimThread.Caller or SimThread.Worker))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(thread),
                    thread,
                    "A sim runs on the caller's thread or a worker."
                );
            }
            Player = player;
            Thread = thread;
            _relay = new CommandRelay(sim, inputDelay);
            _inputDelay = inputDelay;
            var data = sim.Content.Data;
            TickLength = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / data.TicksPerSecond);
            Looks = new ContentLooks(data, sim.Content.Prefabs());
            snapshot = new Snapshot(sim, Looks, player, _sent, _pending);
            AddLoumAnswers(sim, Looks);
            snapshot.Build();
            Map = snapshot.Map.Facts; // read once: what can't change about the map (decision 517, amended)
            _shown = new RunningGame(sim, Looks, Map, 0, 0, sim.NextSequence(player), 0);
            snapshot.Begin(_shown);
            Snapshot = snapshot;
            if (thread == SimThread.Worker)
            {
                _nextSequence = _shown.NextSequence; // numbered here from now on, as the sim would (#402)
                _worker = new SimWorker(this, _sent, player, TickLength);
            }
        }
        catch
        {
            snapshot?.Free();
            sim.Dispose();
            throw;
        }
    }

    /// <summary>
    /// How long one tick lasts in real time at the game's speed: a second over the data's tick rate, 50 ms at 20 ticks
    /// a second. A presenter's clock runs ticks at this pace (<see cref="TickClock"/>), as a sim on a worker does on its
    /// own.
    /// </summary>
    public TimeSpan TickLength { get; }

    /// <summary>Where the sim runs, as the session was started: on the thread that made it, or on a worker.</summary>
    public SimThread Thread { get; }

    /// <summary>
    /// What the data's entries show, read as the session starts and again for each game a restart starts: each
    /// template, an entry a unit or a building is made from or one above it (a unit type, its faction), with the entry
    /// above it and its look's colors; and the jobs, each one's kind and look. An entity's template is its value in
    /// <see cref="Snapshot.Templates"/>. A new object from the frame whose snapshot says <see
    /// cref="Snapshot.Restarted"/>, never mid-frame: a view keeping what it read compares the object.
    /// </summary>
    public ContentLooks Looks { get; private set; }

    /// <summary>
    /// What there is to draw: the sim as the last <see cref="Step"/> left it, or as the session found it before the
    /// first. The same object for the whole session, built again by each step that runs a tick, or, on a worker, taken
    /// again by each step that finds a tick the worker ran.
    /// </summary>
    public Snapshot Snapshot { get; }

    /// <summary>
    /// What can't change about the game's map while the session runs: its size, its terrains' and kinds' names with
    /// each kind's shapes, its route kinds, whether it takes edits. Read as the session starts and again for each game
    /// a restart starts, like <see cref="Looks"/>: a new object from the frame whose snapshot says
    /// <see cref="Snapshot.Restarted"/>, never mid-frame. What changes in play is asked: each tile's terrain with
    /// <see cref="TilesOf"/>, the objects standing on it with <see cref="PlacedOf"/>, again when the snapshot's
    /// <see cref="Snapshot.Map"/> says the map changed. Empty while the game shows no map.
    /// </summary>
    /// <remarks>
    /// Decision 517, amended (#383): the game's map pushes these facts when the session's first snapshot opens its
    /// door, never its grid nor its objects; a restart opens the new game's map's door and reads them again (#403).
    /// </remarks>
    public MapFacts Map { get; private set; } = MapFacts.None;

    /// <summary>
    /// True from a <see cref="Restart(Func{Sim, Sim})"/> until the step that takes how it went: the new game's first
    /// snapshot, which says <see cref="Snapshot.Restarted"/>, or a refusal, which <see cref="LastRestart"/> says. With
    /// the sim on this thread that is the next <see cref="Step"/>; with the sim on a worker, the step after the worker
    /// has built the new game, a load at a million units taking a second or so, while the frames draw the game before.
    /// Show that a game is coming meanwhile. An order sent now names the game before and goes with it: dropped when the
    /// restart runs, run when it's refused.
    /// </summary>
    /// <remarks>#403, decision B3-3: a restart is an order, its outcome a moment.</remarks>
    public bool Restarting => _restartsAsked > _restartsTaken;

    /// <summary>
    /// How the last restart a step took went: null when it ran, or before any, and otherwise why it was refused, a
    /// load's or a reload's reason as the command line says it (<c>refused, Corrupt</c>), or what <c>next</c> threw. A
    /// refused restart changes nothing: the game before runs on.
    /// </summary>
    /// <remarks>#403.</remarks>
    public string? LastRestart { get; private set; }

    /// <summary>
    /// Orders a new game in this session's place of the one running: <paramref name="next"/> makes its sim, given the
    /// running one, which a new game ignores. Carried out between two ticks, on the sim's thread: with the sim on this
    /// thread by the next <see cref="Step"/>, before its ticks; with the sim on a worker, as the worker takes the
    /// frame's orders, the frames drawing the game before until it's built. Then the old sim is disposed, and the
    /// snapshot that follows says <see cref="Snapshot.Restarted"/>: the session, the snapshot and every channel stay
    /// the same objects, each now reading the new game, while <see cref="Map"/> and <see cref="Looks"/> are the new
    /// game's. What goes with the old game: the commands sent before the new game's first snapshot, the answers still
    /// to come (their handles neither waiting nor ready), and the ticks the clock still owed. <see cref="Restarting"/>
    /// is true until then. A null from <paramref name="next"/>, or what it throws, is a refusal, which
    /// <see cref="LastRestart"/> says, the game before running on with the commands sent meanwhile. Several restarts
    /// ordered before they're carried out run in order.
    /// </summary>
    /// <remarks>
    /// #403, decisions B3-1 to B3-3. Two sims are in memory while <paramref name="next"/> runs, as a reload reads the
    /// old one.
    /// </remarks>
    /// <param name="next">
    /// Makes the new game's sim, with the game's systems added, on the thread it's called on: Messy's
    /// <c>_ =&gt; MessyGame.New(...).Sim</c>. It owns the sim it returns no longer: the session does. It must not
    /// dispose the running sim it's given.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A new game from a seed, its first snapshot told apart by the views:
    /// <code source="Docs/Presenter/Snippets/Session.cs" region="Restart" lang="csharp"/>
    /// </example>
    public void Restart(Func<Sim, Sim?> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        Order(old => next(old) is { } sim ? new RestartResult(sim, null) : new RestartResult(null, "no game was made"));
    }

    /// <summary>
    /// Orders a saved game, or a reload of the data, in this session's place of the one running:
    /// <paramref name="next"/> loads its sim, given the running one, which a reload reads
    /// (<c>old.Reload(data, addSystems)</c>) and a load ignores. Carried out as a new game's restart is
    /// (<see cref="Restart(Func{Sim, Sim})"/>); a load refused, a broken file or one of another build, restarts
    /// nothing, and <see cref="LastRestart"/> says why.
    /// </summary>
    /// <remarks>#403, decisions B3-1 to B3-3.</remarks>
    /// <param name="next">
    /// Loads the game's sim, its systems added by the load, on the thread it's called on: the game's own load of a save
    /// or reload of its data, over Loum's <c>Sim.Load</c> and <c>old.Reload</c>. The session owns the sim it gives. It
    /// must not dispose the running sim it's given.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="next"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public void Restart(Func<Sim, SimLoad> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        Order(old =>
        {
            var load = next(old);
            return load.Sim is { } sim ? new RestartResult(sim, null) : new RestartResult(null, Refused(load));
        });
    }

    // A refused load, as the command line says it (#403): the refusal, then what it's about.
    private static string Refused(SimLoad load)
    {
        var about =
            load.Subject is null ? ""
            : load.Field is null ? $" ({load.Subject})"
            : $" ({load.Subject}: {load.Field})";
        return $"refused, {load.Refusal}{about}";
    }

    // A restart ordered: kept for the next step, or handed to the worker as it's made.
    private void Order(Func<Sim, RestartResult> restart)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _restartsAsked++;
        if (_worker is null)
        {
            _restarts.Add(restart);
            return;
        }
        var orders = _worker.BeginOrders();
        try
        {
            orders.Restarts.Add(restart);
        }
        finally
        {
            _worker.EndOrders();
        }
    }

    /// <summary>The relay commands go through, on the sim's thread: another game's after a restart (#403).</summary>
    internal CommandRelay Relay => _relay;

    /// <summary>
    /// On the sim's thread: the number of the game running, as <see cref="RunningGame.Number"/> counts them: a command
    /// numbered for another goes with it (#403).
    /// </summary>
    internal long Running => _ran;

    /// <summary>
    /// On the sim's thread, once a restart's outcome is said (#403): throws what disposing the old sim threw, once.
    /// </summary>
    internal void ThrowIfFreeing() => Interlocked.Exchange(ref _freeing, null)?.Throw();

    /// <summary>
    /// On the sim's thread, between two ticks (#403): carries out one restart order. <c>next</c> makes the new sim;
    /// then what the presenter shows of it is made, its map's door opened, Loum's answers and the snapshot's watchers
    /// added, before anything of the old game is touched, so a refusal leaves it running whole. Then what reads the old
    /// game is freed, every channel reads the new one, the relay is the new sim's, and the old sim is disposed. With
    /// the sim on this thread, the frame shows the new game at once; on a worker, its next publish carries it.
    /// </summary>
    /// <param name="order">The order, as <see cref="Order"/> kept it.</param>
    /// <param name="refusal">Why it was refused; null when it ran.</param>
    /// <returns>True when the new game runs.</returns>
    internal bool CarryRestart(Func<Sim, RestartResult> order, out string? refusal)
    {
        _carried++;
        var old = _sim;
        RestartResult made;
        try
        {
            made = order(old);
        }
        catch (Exception e) // what `next` threw is a refusal: the game before runs on, as a refused reload's
        {
            refusal = e.Message;
            return false;
        }
        if (made.Sim is not { } fresh)
        {
            refusal = made.Refusal;
            return false;
        }
        if (ReferenceEquals(fresh, old))
        {
            refusal = "next gave back the running sim: a restart runs a new one";
            return false;
        }
        if (fresh.MapOpen)
        {
            refusal = "another session sees the new sim's map: one session sees it at a time (decision 506)";
            return false; // left to that session, as the constructor leaves it
        }
        RunningGame game;
        MapDoor door;
        SnapshotWatchers watchers;
        try
        {
            fresh.MoveToCurrentThread(); // a sim loaded on another thread is this one's now
            var looks = new ContentLooks(fresh.Content.Data, fresh.Content.Prefabs());
            AddLoumAnswers(fresh, looks);
            (door, var facts) = MapChanges.OpenOn(fresh);
            watchers = Snapshot.Writer.WatchOn(fresh);
            game = new RunningGame(
                fresh,
                looks,
                facts,
                _ran + 1,
                _carried,
                fresh.NextSequence(Player),
                Snapshot.Writer.Slots.Count
            );
        }
        catch (Exception e) // its map gave no facts, say: the new sim goes, the game before runs on
        {
            fresh.Dispose();
            refusal = e.Message;
            return false;
        }
        // From here nothing of the swap throws: a channel the new world can't read is left empty and said by the next
        // step, and the old sim's dispose failing is said once the new game runs.
        Snapshot.Leave(); // what reads the old game freed while its world is whole
        _sim = fresh;
        _relay = new CommandRelay(fresh, _inputDelay); // the commands it kept go with the old game
        _ran++;
        Snapshot.Enter(game, door, watchers);
        try
        {
            old.Dispose();
        }
        catch (Exception e) // a loop it left running, say: the new game runs, and the step after says it
        {
            _freeing ??= ExceptionDispatchInfo.Capture(e);
        }
        refusal = null;
        return true;
    }

    /// <summary>
    /// Mode B, on the worker once a restart ran (#403): the new game published at once, stamped with
    /// <paramref name="due"/>.
    /// </summary>
    internal void PublishRestart(long due) => Snapshot.Writer.PublishRestart(due);

    /// <summary>
    /// Mode B, on the worker once a set's restart orders were carried out (#403): their outcome for the presenter's
    /// next take, <paramref name="refusal"/> the last one's. Written after the new game's publish, if one ran.
    /// </summary>
    internal void Carried(string? refusal) => Volatile.Write(ref _outcome, new RestartOutcome(_carried, refusal));

    // Mode A, at a step's start: the restarts ordered since the last carried out in order. True when one ran.
    private bool CarryRestarts()
    {
        if (_restarts.Count == 0)
            return false;
        Func<Sim, RestartResult>[] orders = [.. _restarts]; // a restart's: once a game
        _restarts.Clear();
        var ran = false;
        string? refusal = null;
        foreach (var order in orders)
        {
            if (CarryRestart(order, out refusal))
                ran = true;
        }
        if (ran)
            Swap(Snapshot.Game!); // !: given by the first build
        _restartsTaken = _restartsAsked;
        LastRestart = refusal;
        return ran;
    }

    // Mode B, at a take: the outcome the worker said before the take, and the game the buffer taken shows. A buffer of
    // a new game carries the orders carried out as it started, which the outcome may not count yet.
    private void TakeRestarts(RestartOutcome? outcome)
    {
        var game = Snapshot.Game!; // !: given by the first build
        var swapped = !ReferenceEquals(game, _shown);
        if (swapped)
            Swap(game);
        var carried = Math.Max(outcome?.Carried ?? 0, game.Carried);
        if (carried <= _restartsTaken)
            return;
        _restartsTaken = carried;
        LastRestart = outcome is { } said && said.Carried >= game.Carried ? said.Refusal : null;
    }

    // The presenter's side of a restart that ran (#403), as the frame takes the new game: its facts and looks, the
    // numbers its commands take, and every ask let go, those answered and those waiting, which were of the game before.
    private void Swap(RunningGame game)
    {
        _shown = game;
        Looks = game.Looks;
        Map = game.Map;
        _nextSequence = game.NextSequence;
        foreach (var asked in _asked)
        {
            asked.Drop();
            asked.Sim = game.Sim;
        }
    }

    // Loum's own answers, added to a sim as a session takes it (decision 517): its jobs' crews, its entries, and its
    // map's grid and objects; the debug views' questions too in a dev build.
    private static void AddLoumAnswers(Sim sim, ContentLooks looks)
    {
        if (!sim.Answers<CrewOf>())
            sim.AddAnswer(new CrewAnswers(sim.Assigning)); // decision 517: Loum's own question, of its jobs
        if (!sim.Answers<EntryOf>())
            sim.AddAnswer(new EntryAnswers(sim.SpawnSystem, sim.World, looks)); // and of its templates (#382)
        MapStateAnswers.AddTo(sim); // the map's grid and objects, what changes of it (#383)
#if LOUM_NAMES
        MapAnswers.AddTo(sim); // the debug views' questions of the map and its walkers (#381)
#endif
    }

    /// <summary>
    /// With the sim on a worker, how far the frame is between the snapshot's last two ticks, from 0 to 1, by the time
    /// each tick was due on the worker's clock: draw a value at <c>Previous + (Current - Previous) * Alpha</c>. Read as
    /// each <see cref="Step"/> starts the frame, so every view draws the frame at the same point. It reaches 1 once a
    /// tick's length has passed since the last tick was due, and holds there while the worker is paused or a tick runs
    /// late. With the sim on this thread the session has no clock: the presenter's own gives the alpha
    /// (<see cref="TickClock.Alpha"/>), and this is 1, the current values.
    /// </summary>
    /// <remarks>
    /// Decision 517, its decision B2-1 (#402): the worker's clock stamps each snapshot with when its tick was due, and the
    /// alpha is the frame's time past it, over a tick's length. The picture is then a tick behind the sim's time, as with
    /// a presenter's clock, and late by no more than a tick's own run: no frame of lag is added.
    /// </remarks>
    public float Alpha => _alpha;

    /// <summary>
    /// With the sim on a worker, whether its clock is stopped: while it's true the worker runs no tick but those
    /// <see cref="Step"/> asks for, and the views draw on, answers still coming. Setting it reaches the worker at once,
    /// or as the tick it's running ends; once it runs again, its next tick comes a tick's length later.
    /// False unless set. With the sim on this thread the presenter's clock runs the ticks, so the presenter pauses it
    /// there, stepping with 0 ticks.
    /// </summary>
    /// <remarks>Decision 517, its decision B2-1 (#402): a pause is an order to the worker, as a command is.</remarks>
    /// <exception cref="InvalidOperationException">Set to true with the sim on this thread.</exception>
    /// <exception cref="ObjectDisposedException">Set once the session is disposed.</exception>
    public bool Paused
    {
        get => _paused;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_worker is null)
            {
                if (value)
                {
                    throw new InvalidOperationException(
                        "The sim runs on this thread: its ticks are those Step is given, so pause the clock that gives them."
                    );
                }
                return;
            }
            if (_paused == value)
                return;
            _paused = value;
            var orders = _worker.BeginOrders();
            try
            {
                orders.Pause = value ? WorkerOrders.Paused : WorkerOrders.Running;
            }
            finally
            {
                _worker.EndOrders(); // whatever happens: a set held for good would stop both threads
            }
        }
    }

    /// <summary>The sim, for Loum's own code beside the session (its command envelope, its tests).</summary>
    internal Sim Sim => _sim;

    /// <summary>The worker's thread, for the tests; null in mode A or before the worker starts.</summary>
    internal System.Threading.Thread? WorkerThread => _worker is { Started: true } ? _worker.Thread : null;

    /// <summary>
    /// The managed bytes the worker's thread had allocated as it last gave work back, for the tests: two readings, each
    /// after a <see cref="Settle(TimeSpan)"/>, tell what the worker allocated between (decision 49). 0 in mode A.
    /// </summary>
    internal long WorkerAllocated => _worker?.Allocated ?? 0;

    /// <summary>
    /// How long <see cref="Dispose"/> waits for the worker to end its tick before giving up on it (#402): 10 seconds, a
    /// tick's run at a million units many times over. The tests shorten it.
    /// </summary>
    internal TimeSpan StopBound { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What the worker was doing when <see cref="Dispose"/> gave up waiting for it, for the tests; null when it didn't.
    /// </summary>
    internal string? GaveUp { get; private set; }

    /// <summary>
    /// Call it once every frame, as the frame starts, before any view reads the snapshot; 0 ticks on most frames.
    /// <list type="bullet">
    /// <item>With the sim on this thread, it runs <paramref name="ticks"/> ticks, those the frame's clock gives
    /// (<see cref="TickClock.Advance"/>), then builds <see cref="Snapshot"/> once. With 0 no tick runs, the snapshot
    /// keeps its values, and only its change lists are emptied, so a view never sees a frame before's changes again.
    /// However many ticks ran, each value's previous one is that of the tick before the last, for interpolation, and
    /// the change lists cover every tick run. A second call in a frame replaces the first's changes with its own: a
    /// view reading after the frame's last call never sees the first's. Each call also lets go of the answers to the
    /// frame's queries, and answers those still waiting (<see cref="Ask{TQuery, TAnswer}"/>).</item>
    /// <item>With the sim on a worker, the worker runs the ticks on its own clock: the step takes the newest snapshot it
    /// published, the change lists and moments of every tick since the last one taken, or, when it ran none since,
    /// empties them; takes the answers it gave, letting go of those of the frame before; sets <see cref="Alpha"/>; and
    /// returns, never waiting for a tick. Orders and questions don't wait for it: each reaches the worker as it's made.
    /// <paramref name="ticks"/> asks the worker for that many ticks more, run at once: a step of a game
    /// <see cref="Paused"/>, whose snapshot a later frame takes.</item>
    /// <item>Either way, last, once the snapshot is whole, it calls back the commands sent with a callback whose outcome
    /// that snapshot shows (<see cref="Send{T, TState}"/>), in the commands' order.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// A change of the map the snapshot can't say is one its door couldn't take (decision 506): one off the map, or of
    /// a terrain or kind its facts don't name. Decision 517, its decision B2-2 (#402): with the sim on a worker, an
    /// answer the worker is giving as the step runs is taken by the step after.
    /// </remarks>
    /// <param name="ticks">How many ticks to run, or with the sim on a worker to ask for: 0 on most frames.</param>
    /// <returns>
    /// The step's number: keep it to tell when the ticks it asked for have run, with <see cref="HasRun"/>, as a
    /// command's number tells when the command ran. It counts the ticks the session's steps have asked for, this one's
    /// included, the same in every way the sim runs; a step of 0 ticks returns the number of the step before.
    /// <see cref="LastStep"/> holds it until the next step that asks a tick.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The game's map changed in a way the snapshot can't say: its changes would lie about the map, so this step and
    /// every one after throw. The ticks ran as they would with no presenter. Or it was called from a command's callback,
    /// which the step that called it is still running.
    /// </exception>
    /// <exception cref="Exception">
    /// What a tick or a query's handler threw, on this thread or the worker's: a tick that failed fails every step after.
    /// </exception>
    /// <exception cref="CommandCallbackException">
    /// A command's callback threw: a view's bug, the step whole and its other callbacks called all the same, so log it
    /// and step on. Thrown only when nothing else failed; what a callback does itself, an ask answered at once or a
    /// dispose, counts as that callback's failure. The step's ticks were asked all the same: read its number from
    /// <see cref="LastStep"/>.
    /// </exception>
    public long Step(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfCalling();
        if (_worker is not null)
            return StepWorker(ticks);
        if (Snapshot.Buffered) // refused before a tick runs: its snapshot would miss it
        {
            throw new InvalidOperationException(
                "The snapshot is published tick by tick (mode B): the sim's thread runs the ticks, not Step."
            );
        }
        Snapshot.StartFrame();
        var restarted = CarryRestarts(); // #403: before the ticks, which run the new game
        if (ticks == 0 && !restarted)
        {
            Snapshot.ClearChanges();
            AnswerWaiting();
            return _stepsAsked;
        }
        for (var t = 1; t < ticks; t++)
            StepSim();
        if (ticks > 1)
            Snapshot.TakePrevious();
        if (ticks > 0)
            StepSim();
        _stepsAsked += ticks; // #415: counted as they run, as the worker counts them
        Snapshot.Writer.StepsRun = _stepsAsked;
        Tracy.BeginZone(Tracy.Zone.Build); // mode A's take, beside mode B's (#416)
        try
        {
            Snapshot.Build(); // after a restart with no tick, the new game as it starts
        }
        finally
        {
            Tracy.EndZone();
        }
        ExceptionDispatchInfo? thrown = null;
        try
        {
            AnswerWaiting();
        }
        catch (Exception e) // said after the restart's faults are taken, so none is said by a later restart
        {
            thrown = ExceptionDispatchInfo.Capture(e);
        }
        if (restarted) // a channel the new world can't read, left empty; the old sim's dispose failing: both taken
        {
            var refused = Snapshot.Writer.TakeRefused();
            var freeing = Interlocked.Exchange(ref _freeing, null);
            thrown ??= refused ?? freeing;
        }
        var called = CallBack(); // last, the snapshot fully taken: the callbacks see the frame that shows them
        thrown?.Throw(); // a fault of the sim, or of a query's handler, before a view's
        if (called is not null)
            throw called; // the callbacks', told apart: the session steps on (#407)
        return _stepsAsked;
    }

    // Mode B's step (#402): the worker started at the first, its fault thrown; the newest snapshot and answers taken;
    // the ticks asked, counted toward the step's number (#415); then what the take threw.
    private long StepWorker(int ticks)
    {
        var worker = Start();
        worker.ThrowIfFaulted();
        var thrown = TakeFromWorker(letGo: true);
        if (ticks > 0)
        {
            worker.AskTicks(ticks);
            _stepsAsked += ticks;
        }
        var called = CallBack(); // last, the snapshot fully taken: the callbacks see the frame that shows them
        thrown?.Throw(); // a fault of the sim, or of a query's handler, before a view's
        if (called is not null)
            throw called; // the callbacks', told apart: the session steps on (#407)
        return _stepsAsked;
    }

    /// <summary>
    /// Whether the ticks the <see cref="Step"/> that returned <paramref name="number"/> asked for have run, those of
    /// every step before it with them, as the snapshot shows the sim: true once the snapshot reads the tick that ran
    /// the last of them. With the sim on this thread that is the step itself; with the sim on a worker, a later frame,
    /// whatever ticks the worker's own clock ran meanwhile. A paused game's step answered "done" by it has run all its
    /// own ticks, never one of the clock's in their place. Ticks a restart dropped with the game they were asked of
    /// count as run: tell that apart by <see cref="Snapshot.Restarted"/>, or by keeping the game a step was asked of.
    /// </summary>
    /// <remarks>
    /// #415, decision 517 as amended: a step's number, as a command's (<see cref="Send{T}(in T)"/>), so a step is
    /// answered the same in every way the sim runs. The worker counts the asked ticks it runs on each snapshot it
    /// publishes; a tick worked out from the snapshot's could be one the worker's clock ran before the step's reached
    /// it.
    /// </remarks>
    /// <param name="number">What <see cref="Step"/> returned.</param>
    /// <returns>True when the snapshot shows the step's ticks run.</returns>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A paused game's step, said once its own ticks have run, a frame or more later with the sim on a worker:
    /// <code source="Docs/Presenter/Snippets/Session.cs" region="StepAnswered" lang="csharp"/>
    /// </example>
    public bool HasRun(long number)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Snapshot.StepsRun >= number;
    }

    /// <summary>
    /// The number of the last <see cref="Step"/>, as it returned it, or would have: a step that throws
    /// <see cref="CommandCallbackException"/> has asked its ticks all the same, and its number is here. 0 before the
    /// first step that asks a tick. Give it to <see cref="HasRun"/>, as the number <see cref="Step"/> returns. Read it
    /// in the <c>catch</c> of a step whose callback threw: it stays readable once the session is disposed, by a
    /// callback say.
    /// </summary>
    /// <remarks>#415: a step's number kept by the session, so a caller never works it out.</remarks>
    /// <example>
    /// A paused game's step kept by its number, a callback's failure said:
    /// <code source="Docs/Presenter/Snippets/Session.cs" region="StepAnswered" lang="csharp"/>
    /// </example>
    public long LastStep => _stepsAsked;

    // Mode B: the worker, started at the session's first step or settle, the sim leaving this thread for its.
    private SimWorker Start()
    {
        var worker = _worker!; // !: mode B's alone
        if (!worker.Started)
        {
            Snapshot.StartBuffers(); // on this thread, the sim's until the worker takes it
            worker.Start(_paused);
        }
        return worker;
    }

    // Mode B: the newest snapshot, and the answers the worker gave since the last take, unless it's giving some now
    // (decision B2-2); when a frame starts (`letGo`), those of the frame before let go first, else (a settle) those the
    // frame holds kept beside them. The alpha from when the snapshot's tick was due. Returns the first exception a
    // handler or the take threw.
    private ExceptionDispatchInfo? TakeFromWorker(bool letGo)
    {
        var worker = _worker!; // !: mode B's alone
        if (letGo)
            _frame++;
        ExceptionDispatchInfo? thrown = null;
        ExceptionDispatchInfo? answering = null; // an ask's handler's: of the game before when a restart is taken
        var outcome = Volatile.Read(ref _outcome); // before the take: the buffer of a game it says ran is published
        Tracy.BeginZone(Tracy.Zone.Take);
        try
        {
            var given = worker.EnterAnswers();
            try
            {
                foreach (var asked in _asked)
                    answering ??= asked.Take(_frame, given, letGo);
            }
            finally
            {
                if (given)
                    worker.ExitAnswers();
            }
            try
            {
                Snapshot.Take(emptyWhenNone: letGo);
            }
            catch (InvalidOperationException e) // a channel the worker couldn't make: said once the orders are handed
            {
                thrown ??= ExceptionDispatchInfo.Capture(e);
            }
            var shown = _shown;
            TakeRestarts(outcome);
            if (ReferenceEquals(shown, _shown))
                thrown = answering ?? thrown;
        }
        finally
        {
            Tracy.EndZone();
        }
        var past = (double)(Stopwatch.GetTimestamp() - Snapshot.Due) / Stopwatch.Frequency;
        _alpha = (float)Math.Clamp(past / TickLength.TotalSeconds, 0, 1);
        return thrown;
    }

    /// <summary>
    /// For the tests and a headless check, with the sim on a worker: waits until the worker has carried out every order
    /// and run every tick <see cref="Step"/> asked for, then takes its snapshot and the answers it gave, within the frame
    /// the last step began: the answers that step took stay ready, and a newer snapshot's change lists and moments
    /// replace the step's, as a second step in a frame does; then calls back the commands the newer snapshot shows the
    /// outcome of, as a step does. Nothing to do with the sim on this thread, whose steps run their ticks.
    /// </summary>
    /// <param name="bound">How long to wait before giving up.</param>
    /// <exception cref="TimeoutException">The worker didn't settle within the bound: the message says what it was doing.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from a command's callback, with the sim on a worker.
    /// </exception>
    /// <exception cref="Exception">
    /// What failed on the worker, as <see cref="Step"/> throws it.
    /// </exception>
    /// <exception cref="CommandCallbackException">
    /// A command's callback threw, as <see cref="Step"/> throws it.
    /// </exception>
    internal void Settle(TimeSpan bound)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_worker is null)
            return;
        ThrowIfCalling();
        Start().Settle(bound);
        var thrown = TakeFromWorker(letGo: false); // the frame its step began: its answers kept
        var called = CallBack(); // the commands the newer snapshot shows, called back with it
        thrown?.Throw(); // a fault of the sim, or of a query's handler, before a view's
        if (called is not null)
            throw called; // the callbacks', told apart: the session steps on (#407)
    }

#if LOUM_NAMES
    /// <summary>
    /// Dev builds only: with the sim on a worker, waits until the worker has carried out every order sent and asked and
    /// run every tick <see cref="Step"/> asked for, then takes its snapshot and the answers it gave, as part of the frame
    /// the last step began: that step's answers stay ready, and a newer snapshot's change lists and moments replace the
    /// step's, as a second step in a frame does, and the commands that snapshot shows the outcome of are called back,
    /// as a step calls them. For a headless check that steps a paused game and reads what came of it at once; a game's
    /// frames never call it. Nothing to do with the sim on this thread, whose steps run their ticks. It gives up after a
    /// minute.
    /// </summary>
    /// <remarks>Decision 517 (#402): the smoke run's steps, and the tests'.</remarks>
    /// <exception cref="TimeoutException">The worker didn't settle within a minute: the message says what it was doing.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from a command's callback, with the sim on a worker.
    /// </exception>
    /// <exception cref="Exception">
    /// What failed on the worker, as <see cref="Step"/> throws it.
    /// </exception>
    /// <exception cref="CommandCallbackException">
    /// A command's callback threw, as <see cref="Step"/> throws it.
    /// </exception>
    public void Settle() => Settle(TimeSpan.FromMinutes(1));
#endif

    /// <summary>
    /// For the tests: whether the worker has carried out every order and run every tick asked, taking nothing, so the
    /// next <see cref="Step"/> takes what it gave. True in mode A, and before the worker
    /// starts, which nothing has asked of yet.
    /// </summary>
    /// <exception cref="Exception">What failed on the worker, as <see cref="Step"/> throws it.</exception>
    internal bool CarriedAll()
    {
        if (_worker is not { Started: true })
            return true;
        _worker.ThrowIfFaulted();
        return _worker.Settled;
    }

    /// <summary>
    /// For the tests, with the sim settled: <paramref name="read"/>'s result, read from the sim on its own thread, the
    /// worker's between two ticks, or this one in mode A.
    /// </summary>
    internal T OnSim<T>(Func<Sim, T> read)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_worker is null)
            return read(_sim);
        var worker = Start();
        var result = default(T);
        var orders = worker.BeginOrders();
        try
        {
            orders.Read = sim => result = read(sim);
        }
        finally
        {
            worker.EndOrders();
        }
        worker.Settle(TimeSpan.FromMinutes(1));
        return result!; // !: the read ran, settled
    }

    /// <summary>
    /// Mode B's tick (decision 517, amended, #401), on the sim's thread, once <see cref="Snapshot.StartBuffers"/> has
    /// run: the relay's commands for it, the tick, then the snapshot published, stamped with <paramref name="due"/>,
    /// when the tick was due in <see cref="Stopwatch"/> ticks. The worker's (#402); the tests run it by hand.
    /// </summary>
    /// <exception cref="InvalidOperationException">Mode B wasn't started: refused before the tick runs.</exception>
    internal void PublishTick(long due)
    {
        if (!Snapshot.Buffered)
            throw new InvalidOperationException("Start the buffers (mode B) before publishing a tick.");
        StepSim();
        Tracy.BeginZone(Tracy.Zone.Publish);
        try
        {
            Snapshot.Publish(due);
        }
        finally
        {
            Tracy.EndZone();
        }
    }

    // One tick, the relay's commands for it handed over first (decision 517).
    private void StepSim()
    {
        _relay.Deliver();
        _sim.Step();
    }

    // Decision 517: the frame's answers let go and the asks waiting answered, every kind's, as the sim now is; a
    // handler that throws leaves every other ask answered, then its exception goes on.
    private void AnswerWaiting()
    {
        _frame++;
        ExceptionDispatchInfo? thrown = null;
        foreach (var asked in _asked)
        {
            try
            {
                asked.Step(_frame);
            }
            catch (Exception e)
            {
                thrown ??= ExceptionDispatchInfo.Capture(e); // the first goes on, once every kind has stepped
            }
        }
        thrown?.Throw();
    }

    /// <summary>
    /// How many ticks the sim has run as the snapshot shows it: 0 before the first. With the sim on this thread, a
    /// command sent now runs on the next, or <see cref="InputDelay"/> ticks after it; with the sim on a worker, the sim
    /// may have run further, and the tick a command runs on is set as the worker takes it, so find a command's outcome
    /// by the number <see cref="Send{T}(in T)"/> returned, in <see cref="Snapshot.Ran"/>, never by a tick worked out as
    /// it's sent.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public long Tick
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _worker is null ? _sim.Tick : Snapshot.Tick;
        }
    }

    /// <summary>The player this presenter sends commands as: 0, the one player of a game on one machine.</summary>
    public int Player { get; }

    /// <summary>
    /// How many ticks later than the next one a command sent runs, as the session was started with: 0 for the next
    /// tick. The player sees an order taken that many ticks later. Until its tick a command is the session's, not the
    /// game's: a save taken meanwhile doesn't hold it, so a game saved within the delay of an order loses that order.
    /// </summary>
    /// <remarks>
    /// Decision 517, #384: every game on Loum is lockstep, so a command goes through a relay that orders each tick's
    /// commands for every peer; the session's is the loopback (<see cref="CommandRelay"/>), and its input delay is what
    /// a relay over the network will need to hide the latency.
    /// </remarks>
    public int InputDelay => _inputDelay;

    /// <summary>
    /// Sends one of the game's commands, a player's order such as moving a unit, as <see cref="Player"/>. It runs first
    /// in the sim's next tick, or <see cref="InputDelay"/> ticks after it, where the sim checks it again and may reject
    /// it; with the sim on a worker, the next tick after the worker takes it, which it does as it's sent, or as the tick
    /// it's running ends.
    /// Commands for the same tick run in the order sent. A command names an entity by <see cref="Snapshot.IdOf"/> and a
    /// point in milli-tiles (<see cref="Space"/>).
    /// </summary>
    /// <remarks>
    /// Decision 374, #104: the command goes in an envelope (tick, player, sequence) the sim stamps, through the
    /// session's relay (decision 517, <see cref="CommandRelay"/>). Decision 515: the session notes the command's kind by
    /// its sequence, for its last 1024 commands, so a rejection names the command's own refusal; that costs nothing per
    /// send once a kind has been sent once. On a worker (#402) the session numbers the command as it's sent, and the
    /// worker stamps its tick as it takes it: a tick worked out at sending could be one the worker already ran.
    /// </remarks>
    /// <typeparam name="T">One of the game's command types: Messy's <c>MoveUnit</c>, say.</typeparam>
    /// <param name="command">The command, naming what it acts on.</param>
    /// <returns>
    /// The command's number among the player's: keep it to tell when it ran, in <see cref="Snapshot.Ran"/>, and whether
    /// the sim refused it, in <see cref="Snapshot.Rejections"/> or with <see cref="Snapshot.Rejected{TRefusal}"/>. Until
    /// its tick it's in <see cref="Pending{T}"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A move order sent for a unit the snapshot holds, by its slot:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Send" lang="csharp"/>
    /// Its rejection read in the snapshot of the frame it ran in, by the number it returned, beside every other
    /// rejection said in one loop:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Rejection" lang="csharp"/>
    /// </example>
    public long Send<T>(in T command)
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_worker is null)
        {
            var stamp = _relay.Send(Player, command);
            _sent.Add(stamp.Sequence, RefusalNames.Of<T>());
            _pending.Add(stamp.Sequence, stamp.Tick, command, _shown.Number);
            return stamp.Sequence;
        }
        if (!_shown.Sim.Handles<T>()) // its handlers are fixed once the sim has ticked: read from any thread
        {
            throw new InvalidOperationException(
                $"No system handles {typeof(T).Name}: a game's system says it does in its constructor, setup.Handle<{typeof(T).Name}>(this)."
            );
        }
        var sequence = _nextSequence++;

        var orders = _worker.BeginOrders();
        try
        {
            orders.Command(command, sequence, _shown.Number); // #403: dropped once a restart replaced that game
        }
        finally
        {
            _worker.EndOrders();
        }
        _pending.Add(sequence, runsOn: 0, command, _shown.Number); // its tick the worker's, said by a later snapshot
        return sequence;
    }

    /// <summary>
    /// Sends one of the game's commands as <see cref="Send{T}(in T)"/> does, and calls <paramref name="onDone"/> once
    /// with what became of it: it ran, the sim refused it, or a restart dropped it with its game
    /// (<see cref="CommandOutcome"/>). Called by the <see cref="Step"/> whose snapshot shows it, at the step's end, on
    /// this thread, as <see cref="Send{T, TState}"/> calls its callback. A lambda that captures allocates as it's made:
    /// where a view sends every frame, give its state to <see cref="Send{T, TState}"/> and a static lambda.
    /// </summary>
    /// <remarks>#407: <see cref="Send{T, TState}"/> with the callback as its own state.</remarks>
    /// <typeparam name="T">One of the game's command types: Messy's <c>MoveUnit</c>, say.</typeparam>
    /// <param name="command">The command, naming what it acts on.</param>
    /// <param name="onDone">What to do once the command has run, been refused, or been dropped.</param>
    /// <returns>The command's number among the player's, as <see cref="Send{T}(in T)"/> returns it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="onDone"/> is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public long Send<T>(in T command, Action<CommandOutcome> onDone)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(onDone);
        return Send(command, onDone, CallItself);
    }

    // The callback of Send's overload with none of its own state: the callback is its state, called as it is.
    private static readonly Action<Action<CommandOutcome>, CommandOutcome> CallItself = static (onDone, outcome) =>
        onDone(outcome);

    /// <summary>
    /// Sends one of the game's commands as <see cref="Send{T}(in T)"/> does, and calls <paramref name="onDone"/> once
    /// with <paramref name="state"/> and what became of it (<see cref="CommandOutcome"/>): it ran on its tick, the sim
    /// refused it there, or a restart dropped it with the game it was sent to, so take back the ghost or the flag drawn
    /// for it. Give a static lambda, <c>static (view, outcome) =&gt; view.Placed(outcome)</c>, and what it needs as the
    /// state: sending then allocates nothing once the session's lists have grown.
    /// <list type="bullet">
    /// <item>When: at the end of the <see cref="Step"/> whose snapshot shows the outcome, the number in
    /// <see cref="Snapshot.Ran"/> and a refusal in <see cref="Snapshot.Rejections"/>, once that snapshot is whole, so
    /// the callback reads the frame it's about; on this thread; the step's callbacks in the commands' order, those a
    /// restart dropped first. With the sim on a worker, that's the step that takes the snapshot showing it.</item>
    /// <item>What it may do: send, ask, read the snapshot. It may not step the session: <see cref="Step"/> from a
    /// callback throws.</item>
    /// <item>When it throws: the step calls its other callbacks all the same, then throws a
    /// <see cref="CommandCallbackException"/>, the first callback's exception inside it: a view's bug, told apart from
    /// the sim's faults, so log it and step on. The Godot kit's host does.</item>
    /// <item>A game that refuses a command some ticks after it ran has it called back as run; its rejection comes in a
    /// later frame's <see cref="Snapshot.Rejections"/>. Messy refuses its commands on their tick.</item>
    /// <item>A session disposed before the outcome calls nothing back.</item>
    /// </list>
    /// In Godot, the kit's <c>SendFor</c> skips the callback of a node freed meanwhile.
    /// </summary>
    /// <remarks>
    /// #407, decision 517 as amended: the same signal as <see cref="Snapshot.Ran"/> and the rejections, read from the
    /// same place, by the last command the sim had taken, so it holds the same in every way the sim runs. The state is
    /// kept by its type, never boxed.
    /// </remarks>
    /// <typeparam name="T">One of the game's command types: Messy's <c>MoveUnit</c>, say.</typeparam>
    /// <typeparam name="TState">What the callback needs: the view itself, or a struct of values.</typeparam>
    /// <param name="command">The command, naming what it acts on.</param>
    /// <param name="state">Given back to <paramref name="onDone"/>.</param>
    /// <param name="onDone">What to do once the command has run, been refused, or been dropped.</param>
    /// <returns>The command's number among the player's, as <see cref="Send{T}(in T)"/> returns it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="onDone"/> is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A building's outline kept until its placement runs, taken back when it's refused or dropped:
    /// <code source="Docs/Presenter/Snippets/Commands/PlaceBuilding.cs" region="Callback" lang="csharp"/>
    /// </example>
    public long Send<T, TState>(in T command, TState state, Action<TState, CommandOutcome> onDone)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(onDone);
        var sequence = Send(command);
        _callbacks.Add(sequence, _shown.Number, state, onDone);
        return sequence;
    }

    // At a step's end, the snapshot whole: the commands it shows the outcome of called back. Returns what the callbacks
    // threw, every one called all the same.
    private CommandCallbackException? CallBack()
    {
        if (!_callbacks.Waiting)
            return null;
        _calling = true;
        try
        {
            return _callbacks.Answer(Snapshot, Snapshot.Game!.Number, _pending); // !: given by the first build
        }
        finally
        {
            _calling = false;
        }
    }

    // A step from a command's callback: its own snapshot would replace the one the callbacks are about.
    private void ThrowIfCalling()
    {
        if (_calling)
        {
            throw new InvalidOperationException(
                "A command's callback can't step the session: the step that called it is still running. Send or ask from it, and step in the next frame."
            );
        }
    }

    /// <summary>
    /// The orders of kind <typeparamref name="T"/> this session sent that the sim hasn't run yet, in the order sent:
    /// what a view draws at once, before the sim answers, a flag where a unit was sent or a building's outline where it
    /// was placed, since an order takes effect only on its tick, a tick or more after the click. Each holds the command
    /// as sent, so a view reads its target from it, and the tick it runs on once it's known (0 until then, with the sim
    /// on a worker: <see cref="PendingCommand{T}.RunsOn"/>). An order leaves the list in the frame its
    /// tick runs, refused or not: its number is then in <see cref="Snapshot.Ran"/>, and its rejection, when the sim
    /// refused it, in <see cref="Snapshot.Rejections"/>. The orders sent to a game a restart replaced leave with that
    /// game. Pending is a promise, not the game: draw it apart from what the snapshot shows, and let the snapshot win.
    /// Empty for a kind never sent. Valid until the next <see cref="Step"/> or <see cref="Send{T}(in T)"/>; reading it
    /// allocates nothing.
    /// </summary>
    /// <remarks>
    /// #407, decision 517 as amended: lockstep without rollback, the sim unable to run an order before its tick, so the
    /// screen shows what was sent, as real-time strategy games hide their input delay. Settled by each frame's snapshot,
    /// by the last command the sim had taken (#402), so it holds the same in every way the sim runs.
    /// </remarks>
    /// <typeparam name="T">One of the game's command types: Messy's <c>MoveUnit</c>, say.</typeparam>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A flag drawn where each move still to run goes, from the frame it was sent:
    /// <code source="Docs/Presenter/Snippets/Commands/MoveUnit.cs" region="Pending" lang="csharp"/>
    /// </example>
    public ReadOnlySpan<PendingCommand<T>> Pending<T>()
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _pending.Of<T>();
    }

    /// <summary>
    /// Asks the sim a question, one of the game's queries, and returns the handle its answer comes by. Prefer the method
    /// written for each query, <c>session.CrewOf(site)</c>, which calls this one with the query's types. The answer
    /// reads the sim as a tick left it, and changes nothing in it. With the sim on this thread it's ready at once; with
    /// the sim on a worker, by a later frame, the next one unless a tick runs longer than a frame. Read it with
    /// <see cref="QueryHandle{T}.TryGet"/>, and handle "not yet", as every way the sim runs may need it. It lasts until
    /// the next <see cref="Step"/>: ask again in each frame its answer is needed.
    /// </summary>
    /// <remarks>
    /// Decision 517: a query is answered by the system that already knows, read-only, on this machine only; it's never
    /// sent to another peer nor recorded. On the sim's thread it's answered at once; a sim on a worker answers between
    /// its ticks, at the tick it's at, which may be a tick or so past the snapshot's (its decision B2-2, #402). Asking
    /// allocates nothing once the query kind's buffers have grown.
    /// </remarks>
    /// <typeparam name="TQuery">The query, <see cref="CrewOf"/> say.</typeparam>
    /// <typeparam name="TAnswer">What one item of its answer is, <see cref="CrewMember"/> for <see cref="CrewOf"/>.</typeparam>
    /// <param name="query">The question, naming what it's about.</param>
    /// <exception cref="InvalidOperationException">
    /// No system of the game answers that kind of query, or, with the sim on this thread, the sim can't answer now: it's
    /// stepping, it has failed, or this isn't its thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="Exception">What the query's own code throws while answering, passed on as it is.</exception>
    /// <example>
    /// A site's crew asked by a view each frame, the waiting path shown as such:
    /// <code source="Docs/Presenter/Snippets/Queries/CrewOf.cs" region="Ask" lang="csharp"/>
    /// </example>
    public QueryHandle<TAnswer> Ask<TQuery, TAnswer>(in TQuery query)
        where TQuery : unmanaged, IQuery<TAnswer>
        where TAnswer : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AskedAnswers<TQuery, TAnswer> asked;
        if (_askedByKind.TryGetValue(typeof(TQuery), out var made))
        {
            asked = (AskedAnswers<TQuery, TAnswer>)made;
        }
        else
        {
            asked = new AskedAnswers<TQuery, TAnswer>(_shown.Sim);
            if (_worker is null)
                asked.Step(_frame);
            else
                _ = asked.Take(_frame, given: false, letGo: true);
            _askedByKind.Add(typeof(TQuery), asked);
            _asked.Add(asked);
        }
        if (_worker is not null)
        {
            var handle = asked.Note(query, out var ticket);
            var orders = _worker.BeginOrders();
            try
            {
                orders.Ask(asked, query, ticket);
            }
            finally
            {
                _worker.EndOrders();
            }
            return handle;
        }
#if LOUM_NAMES
        return asked.Ask(query, DelayAnswers);
#else
        return asked.Ask(query, delay: false);
#endif
    }

#if LOUM_NAMES
    /// <summary>
    /// Dev builds only: when true, every answer to <see cref="Ask{TQuery, TAnswer}"/> comes a frame late, after the next
    /// <see cref="Step"/>, as it does where the sim runs on a worker thread. Turn it on to try each view's "not yet"
    /// path where answers otherwise come at once. False unless set. No effect with the sim on a worker, whose answers
    /// come late anyway.
    /// </summary>
    /// <remarks>
    /// Decision 517. A query whose handler throws while the step answers it makes that <see cref="Step"/> throw, once
    /// every other ask is answered, and its handle's <see cref="QueryHandle{T}.TryGet"/> throw after.
    /// </remarks>
    public bool DelayAnswers { get; set; }
#endif

    /// <summary>
    /// Ends the session: frees the snapshot's queries, then the sim it owns, on this thread. With the sim on a worker,
    /// it stops the worker first, waiting for the tick it's in to end; a tick still running after ten seconds isn't
    /// waited for: the worker frees the sim on its own thread once that tick ends, and the session says so on the
    /// standard error. The commands' callbacks still waiting are let go, none called: from a callback, those due in the
    /// same step after it aren't called either. Calling it again does nothing.
    /// </summary>
    /// <remarks>
    /// Decision 517 (#402): the worker's thread is joined, then the sim moved back here and freed, a sim's every part
    /// freed on its own thread. A stuck tick is said rather than thrown: a dispose runs as a scope unwinds, where an
    /// exception would hide the one unwinding it.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _callbacks.End(); // #407: none called back, even from a callback that disposed it
        foreach (var asked in _asked)
            asked.Close();
        if (_worker is { Started: true })
        {
            if (_worker.Stop(StopBound) is { } doing)
            {
                GaveUp = doing;
                System.Console.Error.WriteLine(
                    $"Loum: the sim's worker didn't stop within {StopBound} ({doing}): the session gave up waiting, and the worker frees the sim once its tick ends."
                );
                return;
            }
            _sim.MoveToCurrentThread(); // the worker's thread is gone: this one is the sim's again
        }
        else
        {
            _worker?.Dispose(); // never started: nothing waits on it
        }
        Free();
    }

    /// <summary>
    /// Frees the snapshot's queries, then the sim: on the sim's thread, this one or, when the session gave up waiting
    /// for it, the worker's.
    /// </summary>
    internal void Free()
    {
        Snapshot.Free();
        _sim.Dispose();
    }
}
