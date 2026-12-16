using System.Globalization;
using Godot;
using Loum.Interop;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace Loum.GodotKit;

/// <summary>
/// The node that runs the game's sim in Godot: it starts the game's session when it's ready, steps it every frame,
/// and ends the session when it leaves the tree. A game derives it once, as a node of its game scene, and makes its
/// session in <see cref="Start"/>. The game's other nodes read <see cref="Session"/>'s snapshot and
/// <see cref="Alpha"/> in their own <c>_Process</c>, which runs after this one's, and send the player's orders through
/// <see cref="Session"/>. The sim runs on Godot's main thread, the host running the ticks the frame's time gives, or on
/// a thread of its own (<see cref="Thread"/>), ticking on its own clock: the views read, send and ask the same way. It
/// puts its own <c>pause</c>, <c>step</c> and <c>restart</c> in the in-game console, with the sim's commands
/// (<see cref="Commands"/>) and the game's (<see cref="GameCommands"/>).
/// </summary>
/// <remarks>
/// #104; "Presenter layers" in Docs/Architecture.md. With the sim on this thread the ticks come from a fixed-step clock
/// (<c>TickClock</c>) in <see cref="_Process"/>; the snapshot is built once after a frame's steps, its change lists
/// emptied after a frame with none. With the sim on a worker (decision 517, mode B, #404) the worker's own clock runs
/// them (#402's decision B2-1): the host's clock is gone, a pause and the console's steps are orders to the worker, and
/// the alpha is the session's. It processes before the presenter's nodes through <see cref="Node.ProcessPriority"/>.
/// The sim's commands in the console are #227's: the host adds them, answers them after each step and abandons them
/// when the game ends. The console's <c>step</c> runs its ticks in the next <see cref="_Process"/> (#351): run as it's
/// typed, during the frame's input, its snapshot's changes were emptied by that frame's own step before any view read
/// them.
/// </remarks>
public abstract partial class SimHost : Node
{
    // The most ticks the console's steps typed in one frame ask together: the clock's own ticks added to them still an
    // int. Not a pace: a frame runs all it's asked, however long that takes, as the step run at once did.
    private const int MostAsked = int.MaxValue / 2;

    private TickClock? _clock; // the sim on this thread's: none with the sim on a worker

    // The console's steps since the last frame (#351): their ticks, added to the next frame's, and each one's answer
    // with the number of the session's step that asked its ticks (#415) and the game it was asked of (its looks, a new
    // object a game), null until the frame that asks its ticks, in the order typed.
    private int _asked;
    private readonly List<(TaskCompletionSource<ConsoleResult> Answer, long Number, ContentLooks? Game)> _steps = [];

    // The console's restart under way (#403), answered once the session has taken how it went; one at a time.
    private (TaskCompletionSource<ConsoleResult> Answer, ulong Seed)? _restart;

    private bool _paused;

    // With the sim on a worker: true from a settled StepNow until the worker is given ticks to run, a pause to take or
    // a restart; the smoke runs read the sim's own state only then (#404).
    private bool _settled;

    /// <summary>
    /// The seed the game starts from: the same seed gives the same game, so a demo is repeatable. Set it in the
    /// inspector; a seed on the command line after Godot's own arguments, <c>godot-mono --path MessyArmy -- --seed 7</c>, wins
    /// over it. From <see cref="_Ready"/> on, it holds the seed the game started from.
    /// </summary>
    [Export]
    public ulong Seed { get; set; } = 1;

    /// <summary>
    /// Where the game's sim runs: <see cref="SimThread.Caller"/>, the default, on Godot's main thread, each frame
    /// running the ticks its time gives; or <see cref="SimThread.Worker"/>, on a thread of its own, ticking on its own
    /// clock, so that a tick longer than a frame never makes the game stutter. The views draw the same either way, a
    /// frame later with the sim on a worker. Set it in the inspector; <c>-- --worker</c> on the command line after
    /// Godot's own arguments picks the worker over it. Give it to the session <see cref="Start"/> makes,
    /// <c>new SimSession(game.Sim, thread: Thread)</c>: a start that doesn't stops the game, saying so.
    /// </summary>
    /// <remarks>
    /// Decision 517, mode B (#404, its decision B4-1): off by default until a profile of the game's frames shows the
    /// worker's better on its maps; the smoke runs check both.
    /// </remarks>
    [Export]
    public SimThread Thread { get; set; }

    /// <summary>
    /// Whether the sim is paused: no tick runs while it's true but those the console's <c>step</c> asks, and the game
    /// draws on, the snapshot keeping its values and its change lists empty. With the sim on a worker, setting it is
    /// an order to the worker, which takes it at once or as the tick it's running ends. The console's <c>pause</c> sets
    /// it.
    /// </summary>
    [Export]
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value)
                return;
            _paused = value;
            if (_session is { Thread: SimThread.Worker } session)
            {
                session.Paused = value;
                _settled = false;
            }
        }
    }

    /// <summary>
    /// The game's session: read its snapshot, its map and its looks, and send the player's orders through it. There
    /// from <see cref="_Ready"/> on, while <see cref="Running"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The node isn't ready yet, or its sim failed: check <see cref="Running"/> first.</exception>
    public SimSession Session =>
        _session
        ?? throw new InvalidOperationException(
            "The SimHost has no session: it isn't ready yet, or its sim failed (see the error above). Check Running first."
        );

    private SimSession? _session;

    /// <summary>The game's console, where the host's commands and the sim's go.</summary>
    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <summary>
    /// The sim's commands in the in-game console, each typed by its name and its values (<c>move_unit 1 40,30</c>). Set
    /// it in <see cref="Start"/> from Loum's catalogue and the game's,
    /// <c>new SimCommands([Loum.LoumCommands.Catalogue, LoumCommands.Catalogue], session, Console)</c>: the host adds
    /// them to the console, answers each once its tick has run, and abandons those still waiting when the game ends.
    /// Leave it null, the default, for a game that shows them nowhere.
    /// </summary>
    protected SimCommands? Commands { get; set; }

    /// <summary>
    /// The game's own console commands, worked out on its session rather than sent to the sim: one object with
    /// <c>[ConsoleCommand]</c> methods, set in <see cref="Start"/>, a game's tools that read its views, say. A question
    /// of the sim is a query instead, which the sim's commands put in the console. The host adds it after the sim's
    /// commands and removes it with them when the game ends or the sim fails, so none outlives its session. Leave it
    /// null, the default, for none.
    /// </summary>
    protected IConsoleCommands? GameCommands { get; set; }

    /// <summary>
    /// Whether the sim runs: false before <see cref="_Ready"/>, after a start or a tick that failed, the game then
    /// quitting, and once the node has left the tree. Check it before reading <see cref="Session"/> from a node that
    /// may come first.
    /// </summary>
    public bool Running => _session is not null;

    /// <summary>
    /// How far the frame is between the snapshot's last two ticks, from 0 to 1: interpolate a channel's previous and
    /// current values by it, so that what moves on screen moves smoothly between ticks. The same for every view of a
    /// frame. 0 before the game starts.
    /// </summary>
    /// <remarks>
    /// With the sim on this thread, the host's clock's (<c>TickClock.Alpha</c>); on a worker, the session's
    /// (<see cref="SimSession.Alpha"/>), from when the worker's clock had each tick due (#402's decision B2-1).
    /// </remarks>
    public float Alpha =>
        _session is { Thread: SimThread.Worker } session ? session.Alpha
        : _clock is { } clock ? clock.Alpha
        : 0;

    /// <summary>
    /// With the sim on a worker, whether it's idle and stays so until the host gives it work: paused, every order and
    /// asked tick carried out as a <see cref="StepNow"/> last found it, with no step, pause or restart asked since.
    /// True with the sim on this thread, which only runs inside the host's steps. For a headless check reading the
    /// sim's own state beside the session, as the smoke runs do: never while the worker may tick.
    /// </summary>
    /// <remarks>#404: a read racing a tick would read a half-edited sim.</remarks>
    internal bool SimIdle => _session is not { Thread: SimThread.Worker } || (_paused && _settled);

    /// <summary>
    /// Makes the game's session, once, as the node gets ready: the sim made from the data and <paramref name="seed"/>,
    /// the game's systems added, handed to a new <see cref="SimSession"/> on <see cref="Thread"/>,
    /// <c>new SimSession(game.Sim, thread: Thread)</c>, which owns it from then on. Set <see cref="Commands"/> and
    /// <see cref="GameCommands"/> here too, when the game has them.
    /// </summary>
    /// <param name="seed">The seed to start from: the command line's, or else <see cref="Seed"/>.</param>
    /// <returns>The game's session.</returns>
    protected abstract SimSession Start(ulong seed);

    /// <summary>
    /// Starts the game: makes its session through <see cref="Start"/>, with the command line's <c>--seed</c> or else
    /// <see cref="Seed"/>, on the worker when <c>--worker</c> is on the command line or else on <see cref="Thread"/>;
    /// sets its clock at the data's tick rate with the sim on this thread, or passes <see cref="Paused"/> on to the
    /// worker; and adds the host's commands, the sim's and the game's to the console. A start that fails, or makes its
    /// session on another thread than <see cref="Thread"/>, quits Godot with exit code 1, the error in its output. From
    /// then on the host processes before every other node, so the game's nodes read the frame's snapshot. In a dev
    /// build, <c>-- --delay-answers</c> on the command line turns on the session's <c>SimSession.DelayAnswers</c>, so
    /// that every view's "not yet" path runs; with the sim on a worker it changes nothing, the answers coming a frame
    /// late already.
    /// </summary>
    /// <remarks>
    /// It tells <c>LoumNative</c> where <c>loum_native</c> is first, beside the game's assemblies: Godot loads them
    /// from memory, and .NET's probing misses it. <c>--delay-answers</c> is decision 517's, #385; its no effect on a
    /// worker, #404's decision B4-2.
    /// </remarks>
    public override void _Ready()
    {
        ProcessPriority = int.MinValue; // before the presenter's nodes, which read the snapshot
        // Godot loads the game's assemblies from memory, and .NET's probing misses loum_native beside them in the game's
        // folder (its AppContext.BaseDirectory): it's said here, before the first world, as LoumNative asks of a host.
        LoumNative.SetDirectory(AppContext.BaseDirectory);
        var args = OS.GetCmdlineUserArgs();
        var seed = SeedArgument(args) ?? Seed;
        Seed = seed;
        if (args.AsSpan().Contains("--worker"))
            Thread = SimThread.Worker;
        try
        {
            _session = Start(seed); // first, so a failure after it frees it
            if (_session.Thread != Thread)
            {
                throw new InvalidOperationException(
                    $"The game's Start made its session on {_session.Thread}, where the host's Thread is {Thread}: give it to the session, new SimSession(game.Sim, thread: Thread)."
                );
            }
#if LOUM_NAMES
            if (args.AsSpan().Contains("--delay-answers"))
                _session.DelayAnswers = true; // before any view asks; nothing on a worker, whose answers come late
#endif
            if (_session.Thread == SimThread.Caller)
                _clock = new TickClock(_session.TickLength);
            else
                _session.Paused = _paused; // before the first step, which starts the worker
            Console.Add(this);
            if (Commands is not null)
                Console.Add(Commands);
            if (GameCommands is not null)
                Console.Add(GameCommands);
        }
        catch (Exception error) // whatever failed, the game stops saying so, rather than running on without a sim
        {
            Fail("couldn't start", error);
        }
    }

    /// <summary>
    /// Steps the session, once a frame, then answers the console's commands whose tick has run, its <c>step</c>s among
    /// them. With the sim on this thread, it runs the ticks the frame's real time gives at the data's tick rate, none
    /// while <see cref="Paused"/> and 5 at most, a slower frame dropping the rest, plus those the console's
    /// <c>step</c> asked since the frame before, then builds the snapshot. With the sim on a worker, which ticks on its
    /// own clock, it takes the newest snapshot the worker published and asks it for the console's steps' ticks. Every
    /// frame steps, 0 ticks included, so a node reading the change lists never sees a frame before's again. A
    /// command's callback that throws (<c>SimSession.Send</c> with one, <see cref="NodeSends.SendFor{T, TNode}"/>) is a
    /// view's bug: it's logged as an error, with its command's number, and the game runs on. Any other failure of the
    /// step, a tick that failed, quits Godot with exit code 1, the error in its output.
    /// </summary>
    public override void _Process(double delta)
    {
        using var zone = FrameProfile.Zone(this); // the frame's first: the step, a worker's take or this thread's ticks
        if (_session is null)
            return;
        // Every frame steps, 0 ticks when paused or between two ticks, which empties the snapshot's change lists: a
        // node reading them each frame never sees a frame before's changes again. The console's steps run here, so the
        // views read their changes this frame, or with the sim on a worker the frame that takes them. A step typed
        // while this one answers waits for the next frame.
        var ticks = (_clock is null || _paused ? 0 : _clock.Advance(TimeSpan.FromSeconds(delta))) + _asked;
        var asking = _asked > 0 ? _session.Looks : null; // the game the console's steps are asked of, before a restart
        var typed = _steps.Count; // those after, typed by an answer's continuation as the step answers, wait a frame
        _asked = 0;
        if (ticks > 0 && _clock is null)
            _settled = false; // the worker has ticks to run
        long number;
        try
        {
            number = StepAndAnswer(ticks);
        }
        catch (Exception error) // a faulted sim refuses every step after: the game stops saying so
        {
            Fail("stopped", error);
            return;
        }
        if (asking is not null)
            AskSteps(typed, number, asking);

        // None when an answer's continuation ended the game meanwhile: leaving the console failed them.
        if (_steps.Count > 0 && _session is not null)
            AnswerSteps();
        if (_restart is not null && _session is { Restarting: false })
            AnswerRestart();
    }

    // The console's steps typed before the frame's step, the first `typed`, given the number of the session's step that
    // asked their ticks, the frame's clock's with them, and the game they were asked of.
    private void AskSteps(int typed, long number, ContentLooks game)
    {
        for (var i = 0; i < Math.Min(typed, _steps.Count); i++)
        {
            if (_steps[i].Game is null)
                _steps[i] = (_steps[i].Answer, number, game);
        }
    }

    // The console's restart answered as the session took how it went: the game restarted from its seed, which the host
    // then holds, or why not. Taken off first, as the steps are: an answer's continuation may type another.
    private void AnswerRestart()
    {
        if (_restart is not (var answer, var seed))
            return;
        _restart = null;
        if (Session.LastRestart is { } refusal)
        {
            answer.TrySetResult(ConsoleResult.Failed(refusal));
            return;
        }
        Seed = seed;
        answer.TrySetResult(ConsoleResult.Done(string.Create(CultureInfo.InvariantCulture, $"restarted, seed {seed}")));
    }

    // The console's steps answered whose ticks the snapshot shows run, with its tick, or failed when the frame shows
    // another game than they were asked of. They're taken off the list first: an answer may run a continuation that
    // types another step, which waits for the next frame.
    private void AnswerSteps()
    {
        var session = Session;
        var game = session.Looks;
        var due = 0;
        foreach (var step in _steps)
            due += Due(step, session, game) ? 1 : 0;
        if (due == 0)
            return; // a worker's ticks still to come: the frames that take them answer
        var answers = new (TaskCompletionSource<ConsoleResult> Answer, bool Restarted)[due];
        var (kept, given) = (0, 0);
        for (var i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            if (Due(step, session, game))
                answers[given++] = (step.Answer, !ReferenceEquals(step.Game, game));
            else
                _steps[kept++] = step;
        }
        _steps.RemoveRange(kept, _steps.Count - kept);
        var ran = ConsoleResult.Done(string.Create(CultureInfo.InvariantCulture, $"tick {session.Tick}"));
        foreach (var (answer, restarted) in answers)
            answer.TrySetResult(restarted ? ConsoleResult.Failed("the game restarted") : ran);
    }

    // Whether a console step is answered now: asked, and its game gone or its ticks run, by its step's number (#415).
    private static bool Due(
        (TaskCompletionSource<ConsoleResult> Answer, long Number, ContentLooks? Game) step,
        SimSession session,
        ContentLooks game
    ) => step.Game is not null && (!ReferenceEquals(step.Game, game) || session.HasRun(step.Number));

    // The step, then the console's answers to its commands whose tick has run. Returns the step's number.
    private long StepAndAnswer(int ticks)
    {
        var number = StepSession(Session, ticks);
        Commands?.Answer();
        return number;
    }

    // The session's step, and its number: when a command's callback threw, the session's LastStep, its ticks asked all
    // the same.
    private long StepSession(SimSession session, int ticks)
    {
        try
        {
            return session.Step(ticks);
        }
        catch (CommandCallbackException error) // a view's bug, the step whole: said, and the game runs on (#407)
        {
            CallbackFailed(error);
            return session.LastStep;
        }
    }

    // A command's callback that threw, logged with its command's number and what it threw.
    private void CallbackFailed(CommandCallbackException error)
    {
        CallbacksFailed += error.Count;
        GD.PushError($"{error.Message}\n{error.InnerException}"); // the message names its command
    }

    /// <summary>How many commands' callbacks threw and were logged, the game running on: for the smoke run.</summary>
    internal int CallbacksFailed { get; private set; }

    // Says what failed and quits with 1: Godot would log it and run on, the sim gone or faulted.
    private void Fail(string what, Exception error)
    {
        GD.PushError($"The sim {what}: {error}");
        LeaveConsole($"the sim {what}");
        var session = _session;
        _session = null;
        GetTree().Quit(1); // first: freeing a faulted sim may refuse too
        try
        {
            session?.Dispose();
        }
        catch (Exception freeing) // it's quitting either way: say it, and go on
        {
            GD.PushError($"The sim couldn't be freed: {freeing}");
        }
    }

    /// <summary>
    /// Runs <paramref name="ticks"/> ticks of the paused game at once, outside the frame's step, then takes the
    /// snapshot and answers the console's commands whose tick has run: for a headless check that drives the sim
    /// itself, as the smoke run does. With the sim on a worker, it waits for the worker to run them and to carry out
    /// every order and question sent before, then takes what it published: a dev build's alone. The game's views don't
    /// see its changes: the next frame's <see cref="_Process"/> steps again before they read, which replaces the change
    /// lists (empties them on a frame with no tick). Read them yourself before then; for the views to read them, ask
    /// the ticks of the console's <c>step</c> (<see cref="StepCommand"/>), which the next frame asks before the views.
    /// A command's callback that throws is logged, as a frame's step logs it, and the step goes on.
    /// </summary>
    /// <remarks>
    /// The console's <c>step</c> no longer calls it (#351): called during the frame's input, the change lists it built
    /// were gone by the time the views read them. On a worker (#404) it settles the session (<c>SimSession.Settle</c>,
    /// dev builds), and leaves the worker idle: the smoke runs then read the sim's own map.
    /// </remarks>
    /// <param name="ticks">How many ticks to run; 0 runs none and only empties the snapshot's change lists.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// The node isn't ready yet, or its sim failed: check <see cref="Running"/> first. The game isn't
    /// <see cref="Paused"/>, so its own clock would run ticks beside these. The sim is on a worker in a release build,
    /// which can't wait for it. Or the session refused the step, as <see cref="SimSession.Step"/> says. What a tick
    /// throws here is the caller's: unlike a frame's tick, it doesn't quit the game.
    /// </exception>
    public void StepNow(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        var session = Session;
        if (!_paused)
            throw new InvalidOperationException("The game runs on its clock: pause it (Paused) before StepNow.");
        if (session.Thread == SimThread.Caller)
        {
            StepAndAnswer(ticks);
            return;
        }
#if LOUM_NAMES
        _settled = false; // until the worker has run them
        _ = StepSession(session, ticks);
        try
        {
            session.Settle();
        }
        catch (CommandCallbackException error) // the callbacks the settle's snapshot shows: as the step's
        {
            CallbackFailed(error);
        }
        Commands?.Answer();
        _settled = true;
#else
        throw new InvalidOperationException(
            "StepNow waits for the sim's worker, which only a dev build can: run the check in a dev build."
        );
#endif
    }

    /// <summary>
    /// Ends the game: takes the host's commands, the sim's and the game's out of the console, those still waiting
    /// answered as failed, then disposes the session and its sim, waiting for a worker's tick to end.
    /// </summary>
    public override void _ExitTree()
    {
        LeaveConsole("the game ended");
        _session?.Dispose();
        _session = null;
    }

    /// <summary>Pauses the sim, no tick running until <c>pause off</c>; the game draws on.</summary>
    /// <remarks>The console's <c>pause</c>: this summary is its help. It sets <see cref="Paused"/>.</remarks>
    /// <param name="on">True to pause, false to run again.</param>
    /// <returns>What the console says: <c>paused</c> or <c>running</c>.</returns>
    [ConsoleCommand("pause")]
    public string Pause(bool on = true)
    {
        Paused = on;
        return on ? "paused" : "running";
    }

    /// <summary>Runs ticks while paused, from the next frame, then says the tick it's at.</summary>
    /// <remarks>
    /// The console's <c>step</c>: this summary is its help. Its ticks are added to the next <see cref="_Process"/>'s
    /// (#351), so the views read their changes in that frame as they read a clock's tick; several steps typed in one
    /// frame run in one step of the session, each answered with the same tick. Each is answered once the session says
    /// that step's ticks have run (<see cref="SimSession.HasRun"/>, #415): that frame with the sim on this thread, a
    /// later one on a worker (#404), whose snapshot comes a frame later. A worker paused by that frame's input may run
    /// the tick it was in first: the step still runs all its own, and the tick it says is the snapshot's, after them. A
    /// step asked of a game a restart replaced fails.
    /// </remarks>
    /// <param name="ticks">How many, 1 unless said.</param>
    /// <returns>
    /// <c>tick N</c>, the tick the snapshot is at once they ran; a failure when the sim isn't paused, when
    /// <paramref name="ticks"/> is below 1 or, with the other steps typed in the frame, past a billion, or when the sim
    /// stops, the game ends or a new game starts first.
    /// </returns>
    [ConsoleCommand("step")]
    public ValueTask<ConsoleResult> StepCommand(int ticks = 1)
    {
        if (!_paused)
            return new(ConsoleResult.Failed("the sim is running: pause first"));
        if (ticks < 1)
            return new(ConsoleResult.Failed("step runs 1 tick at least"));
        if (ticks > MostAsked - _asked)
        {
            return new(
                ConsoleResult.Failed(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"the steps typed in one frame ask {MostAsked} ticks at most"
                    )
                )
            );
        }

        _asked += ticks;
        var answer = new TaskCompletionSource<ConsoleResult>();
        _steps.Add((answer, 0, null));
        return new(answer.Task);
    }

    /// <summary>
    /// Starts a new game in this one's place, from a seed, the same one unless said; then says the seed.
    /// </summary>
    /// <remarks>
    /// The console's <c>restart</c>: this summary is its help. #403: the game's <see cref="Restart(ulong)"/> orders it
    /// of the session, which carries it out at the next frame's step, before its ticks, or with the sim on a worker
    /// between two of its ticks; the line is answered once the session has taken how it went, <c>restarted, seed
    /// 11</c>, or why it was refused. The views see <see cref="SimSession.Restarting"/> meanwhile, then
    /// <see cref="Snapshot.Restarted"/> for one frame.
    /// </remarks>
    /// <param name="seed">The new game's seed, 0 or more; below 0, the default, the seed the game started from.</param>
    /// <returns>
    /// <c>restarted, seed N</c>; or a failure when the game has no restart, when another restart is under way, when the
    /// session refused it, saying why, or when the game ends first.
    /// </returns>
    [ConsoleCommand("restart")]
    public ValueTask<ConsoleResult> RestartCommand(long seed = -1)
    {
        if (_restart is not null || Session.Restarting)
            return new(ConsoleResult.Failed("a restart is under way"));
        var from = seed < 0 ? Seed : (ulong)seed;
        try
        {
            _settled = false; // the worker makes the new game
            Restart(from);
        }
        catch (NotSupportedException)
        {
            return new(ConsoleResult.Failed("this game has no restart"));
        }
        var answer = new TaskCompletionSource<ConsoleResult>();
        _restart = (answer, from);
        return new(answer.Task);
    }

    /// <summary>
    /// Orders a new game from <paramref name="seed"/> in the running one's place, with the session's
    /// <c>Restart</c>, its sim made as <see cref="Start"/> makes it: Messy's,
    /// <c>Session.Restart(_ =&gt; MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc).Sim)</c>. The
    /// console's <c>restart</c> calls it. The session, its snapshot and channels, and the console's commands stay as
    /// they are: the views see the new game from the frame whose snapshot says <see cref="Snapshot.Restarted"/>. With
    /// the sim on a worker, the new sim is made on the worker's thread. Unless a game overrides it, it throws, and the
    /// console says the game has no restart.
    /// </summary>
    /// <remarks>#403, decision B3-1: a restart keeps the session.</remarks>
    /// <param name="seed">The new game's seed.</param>
    /// <exception cref="NotSupportedException">The game has no restart: it doesn't override this.</exception>
    protected virtual void Restart(ulong seed) =>
        throw new NotSupportedException("This game has no restart: its host doesn't override SimHost.Restart.");

    // The host's commands and the sim's out of the console, those still waiting failed: no tick will answer them. The
    // steps waiting are failed last, the host out of the console: an answer's continuation can't type another.
    private void LeaveConsole(string why)
    {
        if (Commands is not null)
        {
            Commands.Abandon(why);
            Console.Remove(Commands);
            Commands = null;
        }

        if (GameCommands is not null)
        {
            Console.Remove(GameCommands);
            GameCommands = null;
        }

        Console.Remove(this);
        _asked = 0;
        var steps = _steps.ToArray();
        _steps.Clear();
        foreach (var step in steps)
            step.Answer.TrySetResult(ConsoleResult.Failed(why));
        if (_restart is { } restart)
        {
            _restart = null;
            restart.Answer.TrySetResult(ConsoleResult.Failed(why));
        }
    }

    // `-- --seed 7` on Godot's command line.
    private static ulong? SeedArgument(string[] args)
    {
        for (var i = 0; i + 1 < args.Length; i++)
        {
            if (
                args[i] == "--seed"
                && ulong.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var seed)
            )
            {
                return seed;
            }
        }
        return null;
    }
}
