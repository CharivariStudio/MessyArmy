using System.Globalization;
using Godot;
using Loum.Interop;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace Loum.GodotKit;

/// <summary>
/// The kit's sim node (#104, "Presenter layers" in Docs/Architecture.md): it starts the game's session, steps the sim
/// at the data's tick rate from a fixed-step clock in <see cref="_Process"/>, and builds the snapshot once after a
/// frame's steps, its change lists emptied after a frame with none. The presenter's nodes read <see cref="Session"/>'s
/// snapshot and <see cref="Alpha"/> in their own
/// <c>_Process</c>, which runs after this one (<see cref="Node.ProcessPriority"/>). A game makes its session in
/// <see cref="Start"/>, and there its <see cref="Commands"/>, the sim's commands in the console (#227), which the host
/// adds, answers after each step and abandons when the game ends; and its <see cref="GameCommands"/>, console commands of
/// the game's over the session, which the host adds and removes with the sim's. Its own commands: <c>pause</c> and
/// <c>step</c>.
/// </summary>
public abstract partial class SimHost : Node
{
    private TickClock? _clock;

    /// <summary>
    /// The game's seed, so a demo is repeatable: set in the inspector, or on the command line after Godot's own
    /// arguments, <c>godot-mono --path . -- --seed 7</c>, which wins.
    /// </summary>
    [Export]
    public ulong Seed { get; set; } = 1;

    /// <summary>Whether the sim stands still: no tick runs, the snapshot keeps its values, its change lists empty.</summary>
    [Export]
    public bool Paused { get; set; }

    /// <summary>The session, from <see cref="_Ready"/> on, while <see cref="Running"/>.</summary>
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
    /// The sim's commands in the console, made by the game in <see cref="Start"/> with its catalogue,
    /// <c>new SimCommands(LoumCommands.Catalogue, session, Console)</c>; none when the game shows them nowhere.
    /// </summary>
    protected SimCommands? Commands { get; set; }

    /// <summary>
    /// The game's console commands over its session, not the sim's: one object, made by the game in <see cref="Start"/>
    /// (Messy's <c>can_place</c>, computed from the session's copy of the map), added after the sim's, and removed with
    /// them when the game ends or the sim fails, so none outlives its session; none when the game has none.
    /// </summary>
    protected IConsoleCommands? GameCommands { get; set; }

    /// <summary>Whether the session runs: false before <see cref="_Ready"/>, and after a start or a tick that failed.</summary>
    public bool Running => _session is not null;

    /// <summary>How far the frame is from the last tick to the next, 0 to 1: interpolate between a channel's previous and current values by it.</summary>
    public float Alpha => _clock?.Alpha ?? 0;

    /// <summary>The game's session, its sim made from <paramref name="seed"/>, the game's systems added: the session owns the sim.</summary>
    protected abstract SimSession Start(ulong seed);

    /// <summary>
    /// Starts the game: makes its session through <see cref="Start"/>, with the command line's <c>--seed</c> or else
    /// <see cref="Seed"/>, sets its clock at the data's tick rate, and adds to the console the host's commands, the
    /// sim's and the game's. A start that fails quits Godot with exit code 1, the error in its output. The host
    /// processes before every other node from then on, so the presenter's nodes read the frame's snapshot.
    /// </summary>
    /// <remarks>
    /// It tells <c>LoumNative</c> where <c>loum_native</c> is first, beside the game's assemblies: Godot loads them
    /// from memory, and .NET's probing misses it.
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
    /// most, a slower frame dropping the rest, then builds the snapshot and answers the console's commands whose tick
    /// has run. Every frame steps, 0 ticks included, so a node reading the change lists never sees a frame before's
    /// again. A tick that fails quits Godot with exit code 1, the error in its output.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_session is null || _clock is null)
            return;
        // Every frame steps, 0 ticks when paused or between two ticks, which empties the snapshot's change lists: a
        // node reading them each frame never sees a frame before's changes again.
        var ticks = Paused ? 0 : _clock.Advance(TimeSpan.FromSeconds(delta));
        try
        {
            StepAndAnswer(ticks);
        }
        catch (Exception error) // a faulted sim refuses every step after: the game stops saying so
        {
            Fail("stopped", error);
        }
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

    /// <summary>Runs <paramref name="ticks"/> ticks at once, outside the clock, and builds the snapshot: for a headless check.</summary>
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

    /// <summary>Stops the sim, no tick running until <c>pause off</c>; the game draws on.</summary>
    /// <param name="on">True to pause, false to run again.</param>
    [ConsoleCommand("pause")]
    public string Pause(bool on = true)
    {
        Paused = on;
        return on ? "paused" : "running";
    }

    /// <summary>Runs ticks at once while paused, then says the tick it's at.</summary>
    /// <param name="ticks">How many, 1 unless said.</param>
    [ConsoleCommand("step")]
    public ConsoleResult StepCommand(int ticks = 1)
    {
        if (!Paused)
            return ConsoleResult.Failed("the sim is running: pause first");
        if (ticks < 1)
            return ConsoleResult.Failed("step runs 1 tick at least");
        try
        {
            StepNow(ticks);
        }
        catch (Exception error) // a faulted sim stops the game, as a tick of the clock's would
        {
            Fail("stopped", error);
            return ConsoleResult.Failed("the sim stopped: see the error");
        }

        return string.Create(CultureInfo.InvariantCulture, $"tick {Session.Tick}");
    }

    // The host's commands and the sim's out of the console, those still waiting failed: no tick will answer them.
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
