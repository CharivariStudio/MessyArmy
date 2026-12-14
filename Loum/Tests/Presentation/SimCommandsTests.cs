using System.Globalization;
using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Tests.Authoring;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// A unit nudged along, a command of these tests' own (#226): its catalogue entry is what Loum.Generators writes for
/// this assembly, its handler <see cref="SimCommandsTests"/>'s. This summary is long on purpose: the list of commands
/// shows only its start, and help on the command shows it whole.
/// </summary>
/// <param name="Unit">The unit, by its id.</param>
/// <param name="By">How far: below 0 refused in its tick, 0 refused two ticks later, 9 refused for a reason with no
/// name.</param>
/// <param name="Way">Which way.</param>
/// <param name="Kind">The unit's template.</param>
[Refusals(typeof(NudgeRefusal))]
public readonly record struct Nudge(SimId Unit, int By, NudgeWay Way, Ref<UnitEntry> Kind);

/// <summary>Which way a <see cref="Nudge"/> goes.</summary>
public enum NudgeWay
{
    /// <summary>Left.</summary>
    Left,

    /// <summary>Right.</summary>
    Right,
}

/// <summary>Why a <see cref="Nudge"/> was rejected.</summary>
public enum NudgeRefusal
{
    /// <summary>Below 0.</summary>
    TooFar = 1,

    /// <summary>0: found out two ticks after it ran.</summary>
    Late = 2,
}

/// <summary>A cheat, for dev builds only.</summary>
[DevOnly]
public readonly record struct Cheat(int Amount);

/// <summary>A command no console shows.</summary>
[ConsoleHidden]
public readonly record struct Secret(int Code);

/// <summary>
/// The game's commands in the console (#226): typed, sent through the session, answered once their tick has run, by
/// "ran" or the rejection's reason by name, a later rejection on a line of its own; the catalogue Loum.Generators
/// writes from the handlers.
/// </summary>
public sealed class SimCommandsTests : IDisposable
{
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          look_schema: { color: color }
          types:
            brute: { look: { color: "#102030" }, traits: {} }
        factions:
          look_schema: { color: color }
          types:
            orc: { look: { color: "#8C3C3C" }, is: brute, traits: {} }
        units:
          types:
            walker: { is: orc, traits: {} }
            runner: { is: orc, traits: {} }
        """;

    internal static readonly GameData Loaded = TestSims.Load(Data);

    private readonly Nudging _nudging;
    private readonly SimSession _session;
    private readonly CommandConsole _console = new();
    private readonly SimCommands _commands;

    public SimCommandsTests()
    {
        var sim = new Sim(1, Loaded, SimStart.Empty);
        Nudging? nudging = null;
        sim.Add(setup => nudging = new Nudging(setup));
        _nudging = nudging!; // !: Add made it
        _session = new SimSession(sim);
        _console.Context.Data = Loaded;
        _commands = new SimCommands(LoumCommands.Catalogue, _session, _console);
        _console.Add(_commands);
    }

    public void Dispose() => _session.Dispose();

    private string LastText => _console.Log.Last?.Text ?? "";

    // A step of the session, then the console's answers, as a presenter's frame does.
    private void Step(int ticks = 1)
    {
        _session.Step(ticks);
        _commands.Answer();
    }

    [Fact]
    public void The_catalogue_lists_each_handled_command_but_a_hidden_one_with_its_fields_and_reasons()
    {
        var names = new List<string>();
        foreach (var command in LoumCommands.Catalogue.Commands)
            names.Add(command.Name);
#if LOUM_NAMES
        Assert.Equal(["cheat", "nudge"], names);
#else
        Assert.Equal(["nudge"], names);
#endif
        var nudge = Info("nudge");
        var fields = new List<string>();
        foreach (var field in nudge.Fields)
            fields.Add($"{field.Name}: {field.Summary}");
        Assert.Equal(
            [
                "unit: The unit, by its id.",
                "by: How far: below 0 refused in its tick, 0 refused two ticks later, 9 refused for a reason with no name.",
                "way: Which way.",
                "kind: The unit's template.",
            ],
            fields
        );
        Assert.Equal(("TooFar", "Late", null), (nudge.Reason(1), nudge.Reason(2), nudge.Reason(9)));
    }

    [Fact]
    public async Task A_command_typed_is_sent_and_says_it_ran_once_its_tick_has_run()
    {
        var run = _console.Submit("nudge 4 3 right runner");
        Assert.False(run.IsCompleted);

        Step();

        Assert.Equal(ConsoleStatus.Done, await run);
        Assert.Equal("ran", LastText);
        Assert.Equal(["1: unit 4 by 3 Right runner"], _nudging.Seen);
    }

    [Fact]
    public async Task A_command_typed_in_a_session_with_an_input_delay_waits_for_its_later_tick()
    {
        // Decision 517, #384: a session that runs its commands 2 ticks after the next answers the line once that has run.
        var sim = new Sim(1, Loaded, SimStart.Empty);
        Nudging? nudging = null;
        sim.Add(setup => nudging = new Nudging(setup));
        using var session = new SimSession(sim, inputDelay: 2);
        var console = new CommandConsole();
        console.Context.Data = Loaded;
        var commands = new SimCommands(LoumCommands.Catalogue, session, console);
        console.Add(commands);

        var run = console.Submit("nudge 4 3 right runner");
        session.Step(2);
        commands.Answer();
        Assert.False(run.IsCompleted);
        session.Step(1);
        commands.Answer();

        Assert.Equal(ConsoleStatus.Done, await run);
        Assert.Equal(["3: unit 4 by 3 Right runner"], nudging!.Seen); // !: Add ran the factory
    }

    [Fact]
    public async Task A_command_waits_for_its_tick_however_often_it_is_asked()
    {
        var run = _console.Submit("nudge 4 3 right runner");

        _commands.Answer();
        _session.Step(0);
        _commands.Answer();
        Assert.False(run.IsCompleted);

        Step();
        Assert.Equal(ConsoleStatus.Done, await run);
    }

    [Fact]
    public async Task A_command_refused_in_its_tick_says_why_by_its_reasons_name_or_its_code()
    {
        var refused = _console.Submit("nudge 4 -1 left walker");
        var unnamed = _console.Submit("nudge 4 9 left walker");

        Step();

        Assert.Equal(ConsoleStatus.Failed, await refused);
        Assert.Equal(ConsoleStatus.Failed, await unnamed);
        var entries = new List<ConsoleEntry>();
        _console.Log.CopyTo(entries);
        Assert.Equal(["rejected: TooFar", "rejected: 9"], [entries[1].Text, entries[3].Text]);
    }

    [Fact]
    public async Task A_rejection_after_its_tick_is_a_line_of_its_own_naming_the_line_typed()
    {
        var run = _console.Submit("nudge 4 0 left walker");
        Step();
        Assert.Equal(ConsoleStatus.Done, await run);

        Step(2);

        Assert.Equal(
            (ConsoleStatus.Failed, "nudge 4 0 left walker: rejected: Late"),
            (_console.Log.Last?.Status, LastText)
        );
    }

    [Fact]
    public async Task A_step_the_console_doesnt_answer_after_leaves_its_rejections_unread_so_it_answers_after_each()
    {
        // Answered after each step, it says "rejected: TooFar" (A_command_refused_in_its_tick_...); skipping one:
        var unread = _console.Submit("nudge 4 -1 left walker");
        _session.Step(1);
        _session.Step(1); // a second step's snapshot holds only its own rejections: the first's are gone unread
        _commands.Answer();

        Assert.Equal((ConsoleStatus.Done, "ran"), (await unread, LastText));
    }

    [Fact]
    public async Task An_answer_called_twice_after_one_step_says_a_late_rejection_once()
    {
        var run = _console.Submit("nudge 4 0 left walker");
        Step();
        Assert.Equal(ConsoleStatus.Done, await run);
        Step(2);
        Assert.Equal("nudge 4 0 left walker: rejected: Late", LastText);
        var said = _console.Log.Count;

        _commands.Answer();

        Assert.Equal(said, _console.Log.Count);
    }

    [Fact]
    public async Task Two_sim_commands_on_one_session_each_answer_their_own_commands()
    {
        var other = new CommandConsole();
        other.Context.Data = Loaded;
        var second = new SimCommands(LoumCommands.Catalogue, _session, other);
        other.Add(second);
        var mine = _console.Submit("nudge 4 -1 left walker");
        var theirs = other.Submit("nudge 4 3 left walker");
        var theirsRefused = other.Submit("nudge 4 9 left walker");

        _session.Step(1);
        _commands.Answer();
        second.Answer();

        Assert.Equal(ConsoleStatus.Failed, await mine);
        Assert.Equal("rejected: TooFar", LastText);
        Assert.Equal((ConsoleStatus.Done, ConsoleStatus.Failed), (await theirs, await theirsRefused));
        var said = new List<ConsoleEntry>();
        other.Log.CopyTo(said);
        Assert.Equal(["ran", "rejected: 9"], [said[1].Text, said[3].Text]);
    }

    [Fact]
    public async Task Abandoning_fails_every_command_still_waiting_for_its_tick()
    {
        var run = _console.Submit("nudge 4 3 left walker");

        _commands.Abandon("the game was reloaded");

        Assert.Equal(ConsoleStatus.Failed, await run);
        Assert.Equal("the game was reloaded", LastText);
        Step();
        Assert.Equal("the game was reloaded", LastText); // its tick ran, and nothing more is said
    }

    [Fact]
    public async Task An_answer_whose_continuation_steps_and_answers_again_gives_each_answer_once()
    {
        // No synchronization context: a continuation runs inside the answer that completes it.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            var first = _console.Submit("nudge 4 3 left walker").AsTask();
            var second = _console.Submit("nudge 4 5 right walker").AsTask();
            var again = first.ContinueWith(
                _ => Step(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );

            Step();

            Assert.True(again.IsCompletedSuccessfully);
            Assert.Equal((ConsoleStatus.Done, ConsoleStatus.Done), (await first, await second));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    [Fact]
    public void A_command_sent_another_way_is_no_lines_and_nothing_is_said_of_it()
    {
        _session.Send(new Nudge(new SimId(4), -1, NudgeWay.Left, Loaded.Find<UnitEntry>("walker").AsRef));

        Step();

        Assert.Equal(0, _console.Log.Count);
    }

    [Fact]
    public async Task Only_the_last_commands_that_ran_are_remembered_for_a_late_rejection()
    {
        var late = _console.Submit("nudge 4 0 left walker");
        var after = new List<Task<ConsoleStatus>>();
        for (var i = 0; i < SimCommands.Remembered; i++)
        {
            var by = (i + 10).ToString(CultureInfo.InvariantCulture);
            after.Add(_console.Submit($"nudge 4 {by} left walker").AsTask());
        }
        Step();
        Assert.Equal(ConsoleStatus.Done, await late);
        Assert.All(await Task.WhenAll(after), status => Assert.Equal(ConsoleStatus.Done, status));
        var said = _console.Log.Count;

        Step(2);

        Assert.Equal(said, _console.Log.Count); // the late one was dropped: nothing to name
    }

    [Fact]
    public async Task A_command_with_a_field_its_parser_refuses_is_never_sent()
    {
        Assert.Equal(ConsoleStatus.Failed, await _console.Submit("nudge 4 3 up walker"));

        Step();

        Assert.Empty(_nudging.Seen);
    }

    [Fact]
    public async Task The_list_of_commands_shows_a_long_summary_cut_and_help_on_it_shows_it_whole()
    {
        await _console.Submit("help");
        var listed = Array.Find(LastText.Split('\n'), line => line.StartsWith("nudge", StringComparison.Ordinal));
        Assert.NotNull(listed);
        Assert.EndsWith("…", listed, StringComparison.Ordinal);
        Assert.True(listed.Length < "nudge — ".Length + CommandConsole.ListedSummary + 2);

        await _console.Submit("help nudge");
        Assert.Contains("help on the command shows it whole.", LastText, StringComparison.Ordinal);
        Assert.StartsWith(
            "nudge <unit: unit> <by: int> <way: NudgeWay> <kind: UnitEntry>",
            LastText,
            StringComparison.Ordinal
        );
    }

    private static CommandInfo Info(string name)
    {
        foreach (var command in LoumCommands.Catalogue.Commands)
        {
            if (command.Name == name)
                return command;
        }

        throw new InvalidOperationException($"no command {name}");
    }

    // Nudge's handler: what it ran, in order; below 0 refused at once, 0 refused two ticks later, 9 for code 9.
    internal sealed class Nudging : ISystem, ICommandHandler<Nudge>, ICommandHandler<Cheat>, ICommandHandler<Secret>
    {
        private readonly CommandRejections _rejections;
        private readonly List<(CommandStamp Stamp, long Due)> _late = [];

        public Nudging(SystemSetup setup)
        {
            _rejections = setup.Rejections();
            setup.Handle<Nudge>(this);
            setup.Handle<Cheat>(this);
            setup.Handle<Secret>(this);
        }

        public List<string> Seen { get; } = [];

        public void Handle(in Tick tick, in Command<Nudge> command)
        {
            var (unit, by, way, kind) = command.Value;
            if (by < 0)
            {
                _rejections.Reject(command.Stamp, (int)NudgeRefusal.TooFar);
                return;
            }

            if (by == 9)
            {
                _rejections.Reject(command.Stamp, 9);
                return;
            }

            if (by == 0)
                _late.Add((command.Stamp, tick.Number + 2));
            Seen.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{tick.Number}: unit {unit.Value} by {by} {way} {Loaded.Key(Loaded.IdOf(kind))}"
                )
            );
        }

        public void Handle(in Tick tick, in Command<Cheat> command) { }

        public void Handle(in Tick tick, in Command<Secret> command) { }

        public void Run(in Tick tick)
        {
            for (var i = _late.Count - 1; i >= 0; i--)
            {
                if (_late[i].Due == tick.Number)
                {
                    _rejections.Reject(_late[i].Stamp, (int)NudgeRefusal.Late);
                    _late.RemoveAt(i);
                }
            }
        }
    }
}

/// <summary>
/// A step whose rejections the snapshot holds, and the console's answers, allocate nothing once their lists have grown
/// (#226, decisions 49 and 515); nor does reading a rejection.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SimCommandsAllocationTests
{
    [Fact]
    public void A_step_with_a_rejection_and_the_consoles_answers_allocates_nothing_once_grown()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        using var session = new SimSession(sim);
        var console = new CommandConsole();
        var commands = new SimCommands(LoumCommands.Catalogue, session, console);
        var refused = new Nudge(
            new SimId(4),
            -1,
            NudgeWay.Left,
            SimCommandsTests.Loaded.Find<UnitEntry>("walker").AsRef
        );
        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        AllocationGuard.AssertNone(
            () =>
            {
                session.Send(refused);
                session.Step(1);
                commands.Answer();
            },
            times: 100
        );
        Assert.Equal(1, session.Snapshot.Rejections.Length); // each step's own, read by the console's answers
    }

    [Fact]
    public void A_frame_with_no_rejection_allocates_nothing()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        using var session = new SimSession(sim);

        AllocationGuard.AssertNone(
            () =>
            {
                session.Step(1);
                session.Step(0);
            },
            times: 100
        );
        Assert.Equal(0, session.Snapshot.Rejections.Length);
    }

    [Fact]
    public void Reading_a_rejection_its_name_and_its_typed_reason_allocates_nothing()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        using var session = new SimSession(sim);
        var walker = SimCommandsTests.Loaded.Find<UnitEntry>("walker").AsRef;
        var order = session.Send(new Nudge(new SimId(4), -1, NudgeWay.Left, walker));
        session.Step(1);
        var (named, typed, found) = (0, 0, 0);

        AllocationGuard.AssertNone(
            () =>
            {
                var snapshot = session.Snapshot;
                foreach (var rejection in snapshot.Rejections)
                {
                    named += rejection.Name.Length;
                    if (rejection.Is(out NudgeRefusal why) && why == NudgeRefusal.TooFar)
                        typed++;
                }
                if (snapshot.Rejected(order, out NudgeRefusal _))
                    found++;
            },
            times: 100
        );
        Assert.Equal((101 * "TooFar".Length, 101, 101), (named, typed, found)); // the guard's run, then its 100
    }
}
