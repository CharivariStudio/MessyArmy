using System.Runtime.ExceptionServices;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A presenter's link to one running sim: it runs the sim's ticks, gives what there is to draw, and takes the
/// player's orders. Each frame, call <see cref="Step"/> once with the ticks the frame's clock gives, then read
/// <see cref="Snapshot"/> for the units and the map's changes, <see cref="Map"/> for what can't change about the map
/// and <see cref="Looks"/> for what each entry of the data shows, send the player's orders with <see cref="Send{T}"/>,
/// the ones the sim refuses coming back in <see cref="Snapshot.Rejections"/>, and ask the sim what a view needs to know
/// with the game's queries, <c>session.CrewOf(site)</c> or the map's own tiles, <c>session.TilesOf()</c>, which
/// <see cref="Ask{TQuery, TAnswer}"/> answers. The session owns the sim it's given:
/// dispose the session, never the sim. Use it from the sim's thread, the one that made it. In Godot, the kit's
/// <c>SimHost</c> holds the game's session and steps it every frame.
/// </summary>
/// <remarks>
/// #104; "Presenter layers" in Docs/Architecture.md. It builds the snapshot once after a frame's steps, and hands out
/// what a presenter reads (decision 506). A presenter only passes the sim to it, never uses it: the presenter profile
/// refuses <c>Loum.Core</c>'s members. Its one thread is the sim's.
/// </remarks>
/// <example>
/// A session started from a new game, stepped once a frame by a fixed-step clock, its snapshot read after the steps:
/// <code source="Docs/Presenter/Snippets/Session.cs" region="StartAndStep" lang="csharp"/>
/// </example>
public sealed class SimSession : IDisposable, ICommandSink
{
    private readonly Sim _sim;
    private readonly SentKinds _sent = new(); // decision 515: which command each rejection answers
    private readonly CommandRelay _relay; // decision 517: the loopback, with the session's input delay
    private readonly Dictionary<Type, AskedQueries> _askedByKind = []; // decision 517: by query kind; looked up only
    private readonly List<AskedQueries> _asked = []; // the same, in the order first asked, for each step
    private long _frame; // one more each step: an answer is its frame's
    private bool _disposed;

    /// <summary>
    /// Starts a session on <paramref name="sim"/> and builds its first snapshot, of the sim's current tick. The session
    /// owns the sim from then on, even when this throws: the sim is then disposed. The one exception is a sim whose map
    /// another session already shows: refused before it's taken, and left to that session.
    /// </summary>
    /// <remarks>
    /// One session sees a sim's map at a time (decision 506): its first snapshot opens the map's door, through which
    /// the game's map pushes its fixed facts (decision 517, amended), read here once. If building that snapshot fails,
    /// the sim is disposed and the exception goes on: it's owned either way.
    /// </remarks>
    /// <param name="sim">A sim with the game's systems added, before or after its first step.</param>
    /// <param name="player">The player it sends commands as: 0 for the one player of a game on one machine.</param>
    /// <param name="inputDelay">
    /// How many ticks later than the next one a command sent runs: 0, the default, for the next tick. A game played over
    /// a network delays its commands to hide the network's latency; on one machine, a delay lets you feel what players
    /// would.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="sim"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="player"/> or <paramref name="inputDelay"/> is negative: the sim is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Another session shows the sim's map: the sim is left to it, not disposed. Or the game's map gave no facts when
    /// the session first read it: the sim is disposed.
    /// </exception>
    public SimSession(Sim sim, int player = 0, int inputDelay = 0)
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
            Player = player;
            _relay = new CommandRelay(sim, inputDelay);
            var data = sim.Content.Data;
            TickLength = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / data.TicksPerSecond);
            Looks = new ContentLooks(data, sim.Content.Prefabs());
            snapshot = new Snapshot(sim, Looks, player, _sent);
            if (!sim.Answers<CrewOf>())
                sim.AddAnswer(new CrewAnswers(sim.Assigning)); // decision 517: Loum's own question, of its jobs
            if (!sim.Answers<EntryOf>())
                sim.AddAnswer(new EntryAnswers(sim.SpawnSystem, sim.World, Looks)); // and of its templates (#382)
            MapStateAnswers.AddTo(sim); // the map's grid and objects, what changes of it (#383)
#if LOUM_NAMES
            MapAnswers.AddTo(sim); // the debug views' questions of the map and its walkers (#381)
#endif
            snapshot.Build();
            Map = snapshot.Map.Facts; // read once: what can't change about the map (decision 517, amended)
            Snapshot = snapshot;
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
    /// a second. A presenter's clock runs ticks at this pace (<see cref="TickClock"/>).
    /// </summary>
    public TimeSpan TickLength { get; }

    /// <summary>
    /// What the data's entries show, read once as the session starts: each template, an entry a unit or a building is
    /// made from or one above it (a unit type, its faction), with the entry above it and its look's colors; and the
    /// jobs, each one's kind and look. An entity's template is its value in <see cref="Snapshot.Templates"/>.
    /// </summary>
    public ContentLooks Looks { get; }

    /// <summary>
    /// What there is to draw: the sim as the last <see cref="Step"/> left it, or as the session found it before the
    /// first. The same object for the whole session, built again by each step that runs a tick.
    /// </summary>
    public Snapshot Snapshot { get; }

    /// <summary>
    /// What can't change about the game's map while the session runs: its size, its terrains' and kinds' names with
    /// each kind's shapes, its route kinds, whether it takes edits. Read once as the session starts, like
    /// <see cref="Looks"/>. What changes in play is asked: each tile's terrain with <see cref="TilesOf"/>, the objects
    /// standing on it with <see cref="PlacedOf"/>, again when the snapshot's <see cref="Snapshot.Map"/> says the map
    /// changed. Empty while the game shows no map.
    /// </summary>
    /// <remarks>
    /// Decision 517, amended (#383): the game's map pushes these facts when the session's first snapshot opens its
    /// door, never its grid nor its objects. A session made on a loaded or reloaded sim reads them again.
    /// </remarks>
    public MapFacts Map { get; } = MapFacts.None;

    /// <summary>The sim, for Loum's own code beside the session (its command envelope, its tests).</summary>
    internal Sim Sim => _sim;

    /// <summary>
    /// Runs <paramref name="ticks"/> ticks of the sim, then builds <see cref="Snapshot"/> once. Call it once every
    /// frame with the ticks the frame's clock gives (<see cref="TickClock.Advance"/>), 0 included: then no tick runs,
    /// the snapshot keeps its values, and only its change lists are emptied, so a view never sees a frame before's
    /// changes again. However many ticks ran, each value's previous one is that of the tick before the last, for
    /// interpolation, and the change lists cover every tick run. A second call in a frame replaces the first's changes
    /// with its own: a view reading after the frame's last call never sees the first's. Each call also lets go of the
    /// answers to the frame's queries, and answers those still waiting (<see cref="Ask{TQuery, TAnswer}"/>).
    /// </summary>
    /// <remarks>
    /// A change of the map the snapshot can't say is one its door couldn't take (decision 506): one off the map, or of
    /// a terrain or kind its facts don't name.
    /// </remarks>
    /// <param name="ticks">How many ticks to run: 0 on most frames, between two ticks or while paused.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The game's map changed in a way the snapshot can't say: its changes would lie about the map, so this step and
    /// every one after throw. The ticks ran as they would with no presenter.
    /// </exception>
    public void Step(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Snapshot.Buffered) // refused before a tick runs: its snapshot would miss it
        {
            throw new InvalidOperationException(
                "The snapshot is published tick by tick (mode B): the sim's thread runs the ticks, not Step."
            );
        }
        if (ticks == 0)
        {
            Snapshot.ClearChanges();
            AnswerWaiting();
            return;
        }
        for (var t = 1; t < ticks; t++)
            StepSim();
        if (ticks > 1)
            Snapshot.TakePrevious();
        StepSim();
        Snapshot.Build();
        AnswerWaiting();
    }

    // One tick, the relay's commands for it handed over first (decision 517).
    private void StepSim()
    {
        _relay.Deliver();
        _sim.Step();
    }

    /// <summary>
    /// Mode B's tick (decision 517, amended, #401), on the sim's thread, once <see cref="Snapshot.StartBuffers"/> has
    /// run: the relay's commands for it, the tick, then the snapshot published, stamped with <paramref name="due"/>,
    /// when the tick was due in <see cref="System.Diagnostics.Stopwatch"/> ticks. The worker's (#402); the tests run it
    /// by hand.
    /// </summary>
    /// <exception cref="InvalidOperationException">Mode B wasn't started: refused before the tick runs.</exception>
    internal void PublishTick(long due)
    {
        if (!Snapshot.Buffered)
            throw new InvalidOperationException("Start the buffers (mode B) before publishing a tick.");
        StepSim();
        Snapshot.Publish(due);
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
    /// How many ticks the sim has run: 0 before the first. A command sent now runs on the next, or
    /// <see cref="InputDelay"/> ticks after it.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public long Tick
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _sim.Tick;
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
    public int InputDelay => _relay.InputDelay;

    /// <summary>
    /// Sends one of the game's commands, a player's order such as moving a unit, as <see cref="Player"/>. It runs first
    /// in the next tick, or <see cref="InputDelay"/> ticks after it, where the sim checks it again and may reject it.
    /// Commands for the same tick run in the order sent. A command names an entity by <see cref="Snapshot.IdOf"/> and a
    /// point in milli-tiles (<see cref="Space"/>).
    /// </summary>
    /// <remarks>
    /// Decision 374, #104: the command goes in an envelope (tick, player, sequence) the sim stamps, through the
    /// session's relay (decision 517, <see cref="CommandRelay"/>). Decision 515: the session notes the command's kind by
    /// its sequence, for its last 1024 commands, so a rejection names the command's own refusal; that costs nothing per
    /// send once a kind has been sent once.
    /// </remarks>
    /// <typeparam name="T">One of the game's command types: Messy's <c>MoveUnit</c>, say.</typeparam>
    /// <param name="command">The command, naming what it acts on.</param>
    /// <returns>
    /// The command's number among the player's: keep it to find the command's rejection, if the sim refuses it, in
    /// <see cref="Snapshot.Rejections"/> or with <see cref="Snapshot.Rejected{TRefusal}"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    /// <example>
    /// A move order sent for a unit the snapshot holds, by its slot:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Send" lang="csharp"/>
    /// Its rejection read in the snapshot once its tick has run, by the number it returned, beside every other
    /// rejection said in one loop:
    /// <code source="Docs/Presenter/Snippets/Commands.cs" region="Rejection" lang="csharp"/>
    /// </example>
    public long Send<T>(in T command)
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sequence = _relay.Send(Player, command).Sequence;
        _sent.Add(sequence, RefusalNames.Of<T>());
        return sequence;
    }

    /// <summary>
    /// Asks the sim a question, one of the game's queries, and returns the handle its answer comes by. Prefer the method
    /// written for each query, <c>session.CrewOf(site)</c>, which calls this one with the query's types. The answer
    /// reads the sim as the last step left it, and changes nothing in it. It's ready at once, or by the next frame:
    /// read it with <see cref="QueryHandle{T}.TryGet"/>, and handle "not yet", as every way the sim runs may need it.
    /// It lasts until the next <see cref="Step"/>: ask again in each frame its answer is needed.
    /// </summary>
    /// <remarks>
    /// Decision 517: a query is answered by the system that already knows, read-only, on this machine only; it's never
    /// sent to another peer nor recorded. On the sim's thread, as today, it's answered at once; a sim on a worker thread
    /// answers between its ticks. Asking allocates nothing once the query kind's buffers have grown.
    /// </remarks>
    /// <typeparam name="TQuery">The query, <see cref="CrewOf"/> say.</typeparam>
    /// <typeparam name="TAnswer">What one item of its answer is, <see cref="CrewMember"/> for <see cref="CrewOf"/>.</typeparam>
    /// <param name="query">The question, naming what it's about.</param>
    /// <exception cref="InvalidOperationException">
    /// No system of the game answers that kind of query, or the sim can't answer now: it's stepping, it has failed, or
    /// this isn't its thread.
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
            asked = new AskedAnswers<TQuery, TAnswer>(_sim);
            asked.Step(_frame);
            _askedByKind.Add(typeof(TQuery), asked);
            _asked.Add(asked);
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
    /// path where answers otherwise come at once. False unless set.
    /// </summary>
    /// <remarks>
    /// Decision 517. A query whose handler throws while the step answers it makes that <see cref="Step"/> throw, once
    /// every other ask is answered, and its handle's <see cref="QueryHandle{T}.TryGet"/> throw after.
    /// </remarks>
    public bool DelayAnswers { get; set; }
#endif

    /// <summary>
    /// Ends the session: frees the snapshot's queries, then the sim it owns. Calling it again does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var asked in _asked)
            asked.Close();
        Snapshot.Free();
        _sim.Dispose();
    }
}
