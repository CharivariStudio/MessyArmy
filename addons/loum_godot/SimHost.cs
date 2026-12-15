using System.Globalization;
using Godot;
using Loum.Interop;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace Loum.GodotKit;

/// <summary>
/// The node that runs the game's sim in Godot: it starts the game's session when it's ready, runs the sim's ticks
/// every frame at the data's tick rate, and ends the session when it leaves the tree. A game derives it once, as a
/// node of its game scene, and makes its session in <see cref="Start"/>. The game's other nodes read
/// <see cref="Session"/>'s snapshot and <see cref="Alpha"/> in their own <c>_Process</c>, which runs after this one's,
/// and send the player's orders through <see cref="Session"/>. It puts its own <c>pause</c>, <c>step</c> and
/// <c>restart</c> in the in-game console, with the sim's commands (<see cref="Commands"/>) and the game's
/// (<see cref="GameCommands"/>).
/// </summary>
/// <remarks>
/// #104; "Presenter layers" in Docs/Architecture.md. The ticks come from a fixed-step clock (<c>TickClock</c>) in
/// <see cref="_Process"/>; the snapshot is built once after a frame's steps, its change lists emptied after a frame
/// with none. It processes before the presenter's nodes through <see cref="Node.ProcessPriority"/>. The sim's commands
/// in the console are #227's: the host adds them, answers them after each step and abandons them when the game ends.
/// The console's <c>step</c> runs its ticks in the next <see cref="_Process"/> (#351): run as it's typed, during the
/// frame's input, its snapshot's changes were emptied by that frame's own step before any view read them.
/// </remarks>
public abstract partial class SimHost : Node
{
    // The most ticks the console's steps typed in one frame ask together: the clock's own ticks added to them still an
    // int. Not a pace: a frame runs all it's asked, however long that takes, as the step run at once did.
    private const int MostAsked = int.MaxValue / 2;

    private TickClock? _clock;

    // The console's steps since the last frame (#351): their ticks, added to the next frame's, and each one's answer, in
    // the order typed.
    private int _asked;
    private readonly List<TaskCompletionSource<ConsoleResult>> _steps = [];

    // The console's restart under way (#403), answered once the session has taken how it went; one at a time.
    private (TaskCompletionSource<ConsoleResult> Answer, ulong Seed)? _restart;

    /// <summary>
    /// The seed the game starts from: the same seed gives the same game, so a demo is repeatable. Set it in the
    /// inspector; a seed on the command line after Godot's own arguments, <c>godot-mono --path . -- --seed 7</c>, wins
    /// over it. From <see cref="_Ready"/> on, it holds the seed the game started from.
    /// </summary>
    [Export]
    public ulong Seed { get; set; } = 1;

    /// <summary>
    /// Whether the sim is paused: the clock runs no tick while it's true, and the game draws on, the snapshot keeping its
    /// values and its change lists empty, but on a frame that runs the console's <c>step</c>. The console's
    /// <c>pause</c> sets it.
    /// </summary>
    [Export]
    public bool Paused { get; set; }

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
    /// How far the frame is between the last tick and the next, from 0 to 1: interpolate a channel's previous and
    /// current values by it, so that what moves on screen moves smoothly between ticks. 0 before the game starts.
    /// </summary>
    public float Alpha => _clock?.Alpha ?? 0;

    /// <summary>
    /// Makes the game's session, once, as the node gets ready: the sim made from the data and <paramref name="seed"/>,
    /// the game's systems added, handed to a new <see cref="SimSession"/>, which owns it from then on. Set
    /// <see cref="Commands"/> and <see cref="GameCommands"/> here too, when the game has them.
    /// </summary>
    /// <param name="seed">The seed to start from: the command line's, or else <see cref="Seed"/>.</param>
    /// <returns>The game's session.</returns>
    protected abstract SimSession Start(ulong seed);

    /// <summary>
    /// Starts the game: makes its session through <see cref="Start"/>, with the command line's <c>--seed</c> or else
    /// <see cref="Seed"/>, sets its clock at the data's tick rate, and adds the host's commands, the sim's and the
    /// game's to the console. A start that fails quits Godot with exit code 1, the error in its output. From then on
    /// the host processes before every other node, so the game's nodes read the frame's snapshot. In a dev build,
    /// <c>-- --delay-answers</c> on the command line turns on the session's <c>SimSession.DelayAnswers</c>, so
    /// that every view's "not yet" path runs.
    /// </summary>
    /// <remarks>
    /// It tells <c>LoumNative</c> where <c>loum_native</c> is first, beside the game's assemblies: Godot loads them
    /// from memory, and .NET's probing misses it. <c>--delay-answers</c> is decision 517's, #385.
    /// </remarks>
    public override void _Ready()
    {
        ProcessPriority = int.MinValue; // before the presenter's nodes, which read the snapshot
        // Godot loads the game's assemblies from memory, and .NET's probing misses loum_native beside them in the game's
        // folder (its AppContext.BaseDirectory): it's said here, before the first world, as LoumNative asks of a host.
        LoumNative.SetDirectory(AppContext.BaseDirectory);
        var seed = SeedArgument() ?? Seed;
        Seed = seed;
        try
        {
            _session = Start(seed); // first, so a failure after it frees it
#if LOUM_NAMES
            if (OS.GetCmdlineUserArgs().AsSpan().Contains("--delay-answers"))
                _session.DelayAnswers = true; // before any view asks
#endif
            _clock = new TickClock(_session.TickLength);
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
    /// Runs the ticks the frame's real time gives at the data's tick rate, none while <see cref="Paused"/> and 5 at
    /// most, a slower frame dropping the rest, plus those the console's <c>step</c> asked since the frame before; then
    /// builds the snapshot and answers the console's commands whose tick has run, its <c>step</c>s among them. Every
    /// frame steps, 0 ticks included, so a node reading the change lists never sees a frame before's again. A tick that
    /// fails quits Godot with exit code 1, the error in its output.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_session is null || _clock is null)
            return;
        // Every frame steps, 0 ticks when paused or between two ticks, which empties the snapshot's change lists: a
        // node reading them each frame never sees a frame before's changes again. The console's steps run here, so the
        // views read their changes this frame. A step typed while this one answers waits for the next frame.
        var steps = _steps.Count;
        var ticks = (Paused ? 0 : _clock.Advance(TimeSpan.FromSeconds(delta))) + _asked;
        _asked = 0;
        try
        {
            StepAndAnswer(ticks);
        }
        catch (Exception error) // a faulted sim refuses every step after: the game stops saying so
        {
            Fail("stopped", error);
            return;
        }

        // None when an answer's continuation ended the game meanwhile: leaving the console failed them.
        if (steps > 0 && _session is not null)
            AnswerSteps(steps);
        if (_restart is not null && _session is { Restarting: false })
            AnswerRestart();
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

    // The console's first `count` steps answered with the tick the sim is at. They're taken off the list first: an
    // answer may run a continuation that types another step, which waits for the next frame.
    private void AnswerSteps(int count)
    {
        var answers = _steps.GetRange(0, count);
        _steps.RemoveRange(0, count);
        var said = ConsoleResult.Done(string.Create(CultureInfo.InvariantCulture, $"tick {Session.Tick}"));
        foreach (var answer in answers)
            answer.TrySetResult(said);
    }

    // The ticks, then the console's answers to its commands whose tick has run.
    private void StepAndAnswer(int ticks)
    {
        Session.Step(ticks);
        Commands?.Answer();
    }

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
    /// Runs <paramref name="ticks"/> ticks at once, outside the frame's clock, then builds the snapshot and answers the
    /// console's commands whose tick has run: for a headless check that drives the sim itself, as the smoke run does.
    /// The game's views don't see its changes: the next frame's <see cref="_Process"/> steps again before they read,
    /// which replaces the change lists (empties them on a frame with no tick). Read them yourself before then; for the
    /// views to read them, pause and ask the ticks of the console's <c>step</c> (<see cref="StepCommand"/>), which the
    /// next frame runs before the views.
    /// </summary>
    /// <remarks>
    /// The console's <c>step</c> no longer calls it (#351): called during the frame's input, the change lists it built
    /// were gone by the time the views read them.
    /// </remarks>
    /// <param name="ticks">How many ticks to run; 0 runs none and only empties the snapshot's change lists.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticks"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">
    /// The node isn't ready yet, or its sim failed: check <see cref="Running"/> first. Or the session refused the
    /// step, as <see cref="SimSession.Step"/> says. What a tick throws here is the caller's: unlike a frame's tick, it
    /// doesn't quit the game.
    /// </exception>
    public void StepNow(int ticks) => StepAndAnswer(ticks);

    /// <summary>
    /// Ends the game: takes the host's commands, the sim's and the game's out of the console, those still waiting
    /// answered as failed, then disposes the session and its sim.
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

    /// <summary>Runs ticks while paused, on the next frame, then says the tick it's at.</summary>
    /// <remarks>
    /// The console's <c>step</c>: this summary is its help. Its ticks are added to the next <see cref="_Process"/>'s
    /// (#351), so the views read their changes in that frame as they read a clock's tick; several steps typed in one
    /// frame run in one step of the session, each answered with the same tick.
    /// </remarks>
    /// <param name="ticks">How many, 1 unless said.</param>
    /// <returns>
    /// <c>tick N</c>, the tick the sim is at once they ran; a failure when the sim isn't paused, when
    /// <paramref name="ticks"/> is below 1 or, with the other steps typed in the frame, past a billion, or when the sim
    /// stops or the game ends first.
    /// </returns>
    [ConsoleCommand("step")]
    public ValueTask<ConsoleResult> StepCommand(int ticks = 1)
    {
        if (!Paused)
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
        _steps.Add(answer);
        return new(answer.Task);
    }

    /// <summary>
    /// Starts a new game in this one's place, from a seed, the same one unless said; then says the seed.
    /// </summary>
    /// <remarks>
    /// The console's <c>restart</c>: this summary is its help. #403: the game's <see cref="Restart(ulong)"/> orders it
    /// of the session, which carries it out at the next frame's step, before its ticks; the line is answered once the
    /// session has taken how it went, <c>restarted, seed 11</c>, or why it was refused. The views see
    /// <see cref="SimSession.Restarting"/> meanwhile, then <see cref="Snapshot.Restarted"/> for one frame.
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
    /// they are: the views see the new game from the frame whose snapshot says <see cref="Snapshot.Restarted"/>. Unless
    /// a game overrides it, it throws, and the console says the game has no restart.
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
            step.TrySetResult(ConsoleResult.Failed(why));
        if (_restart is { } restart)
        {
            _restart = null;
            restart.Answer.TrySetResult(ConsoleResult.Failed(why));
        }
    }

    // `-- --seed 7` on Godot's command line.
    private static ulong? SeedArgument()
    {
        var args = OS.GetCmdlineUserArgs();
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
