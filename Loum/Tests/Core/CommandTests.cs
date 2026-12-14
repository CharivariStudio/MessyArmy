using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.TestGame;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// The command queue (decisions 374 and 414): <c>sim.Send</c> stamps a command for the next tick, in the envelope (tick,
/// player, sequence), and the system handling its kind runs it first in that tick, in that order; a relay stamps it with
/// an input delay (decision 517, #384).
/// </summary>
public sealed partial class CommandTests
{
    private static readonly GameData Data = GameData
        .Load(
            [("beasts.yaml", Beasts.Text)],
            TestSims.TestGame, // with this assembly's command kinds, which a save logs (decision 414)
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        )
        .Data!; // !: the game's data has no error

    // A game's command kind.
    [ConsoleHidden]
    internal readonly record struct Poke(int Value);

    // Another, which no system handles.
    private readonly record struct Prod(int Value);

    // What the handler and the system saw, in the order they saw it: a command's stamp and value, or "run" for a tick.
    private sealed class Poking : ISystem, ICommandHandler<Poke>
    {
        private readonly CommandRejections _rejections;

        public Poking(SystemSetup setup)
        {
            _rejections = setup.Rejections();
            setup.Handle(this);
        }

        public List<string> Seen { get; } = [];

        public void Handle(in Tick tick, in Command<Poke> command)
        {
            if (command.Value.Value < 0)
            {
                _rejections.Reject(command.Stamp, -command.Value.Value);
                return;
            }
            if (command.Value.Value == 666)
                throw new InvalidOperationException("A handler's bug.");
            var (at, player, sequence) = command.Stamp;
            Seen.Add($"{tick.Number}: {at} {player} {sequence} {command.Value.Value}");
        }

        public void Run(in Tick tick) => Seen.Add($"{tick.Number}: run");
    }

    // What a watcher reads of the rejections.
    private sealed class Rejected(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<CommandRejected> _rejected = setup.Events<CommandRejected>();

        public List<CommandRejected> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.AddRange(_rejected.Read());
    }

    private static Sim New(out Poking poking)
    {
        var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Poking? made = null;
        sim.Add(setup => made = new Poking(setup));
        poking = made!; // !: Add ran the factory
        return sim;
    }

    [Fact]
    public void A_command_runs_first_in_the_next_tick_by_player_then_sequence()
    {
        using var sim = New(out var poking);

        sim.Send(2, new Poke(1));
        sim.Send(0, new Poke(2));
        sim.Send(2, new Poke(3));
        sim.Send(0, new Poke(4));
        sim.Step();

        Assert.Equal(["1: 1 0 1 2", "1: 1 0 2 4", "1: 1 2 1 1", "1: 1 2 2 3", "1: run"], poking.Seen);
    }

    [Fact]
    public void A_send_returns_its_stamp_the_next_tick_and_the_players_next_sequence()
    {
        using var sim = New(out _);

        Assert.Equal(new CommandStamp(1, 3, 1), sim.Send(3, new Poke(1)));
        Assert.Equal(new CommandStamp(1, 3, 2), sim.Send(3, new Poke(1)));
        Assert.Equal(new CommandStamp(1, 4, 1), sim.Send(4, new Poke(1)));
        sim.Step();
        Assert.Equal(new CommandStamp(2, 3, 3), sim.Send(3, new Poke(1)));
    }

    [Fact]
    public void A_tick_runs_only_the_commands_sent_for_it()
    {
        using var sim = New(out var poking);

        sim.Send(0, new Poke(1));
        sim.Step();
        sim.Step();

        Assert.Equal(["1: 1 0 1 1", "1: run", "2: run"], poking.Seen);
    }

    [Fact]
    public void A_queue_grown_past_its_first_room_keeps_every_command_in_order()
    {
        using var sim = New(out var poking);

        for (var i = 0; i < 40; i++)
            sim.Send(40 - i, new Poke(i));
        sim.Step();

        Assert.Equal(41, poking.Seen.Count);
        Assert.Equal("1: 1 1 1 39", poking.Seen[0]);
        Assert.Equal("1: 1 40 1 0", poking.Seen[39]);
    }

    [Fact]
    public void A_rejected_command_is_read_by_its_player_and_sequence()
    {
        using var sim = New(out _);
        Rejected? rejected = null;
        sim.Watch(setup => rejected = new Rejected(setup));

        sim.Send(1, new Poke(5));
        sim.Send(1, new Poke(-7));
        sim.Send(0, new Poke(-3));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, 3), new CommandRejected(1, 2, 7)], rejected!.Seen); // !: Watch ran the factory
    }

    // A watcher that sends a command from inside a tick, once: what the sim refuses (decision 374: between two ticks).
    private sealed class SendingWithin(Sim sim) : IWatcher
    {
        private bool _sent;

        public void Watch(in Tick tick)
        {
            if (_sent)
                return;
            _sent = true;
            sim.Send(0, new Poke(9));
        }
    }

    [Fact]
    public void A_send_from_a_watcher_during_a_tick_is_refused_and_the_tick_stays_whole()
    {
        using var sim = New(out var poking);
        sim.Watch(setup => new SendingWithin(sim));

        var error = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.StartsWith("The sim is busy", error.Message);
        sim.Step(); // the tick ran whole, the error being the watcher's own: the sim goes on
        Assert.Equal(["1: run", "2: run"], poking.Seen);
        Assert.Equal(new CommandStamp(3, 0, 1), sim.Send(0, new Poke(1))); // nothing was stamped from within
    }

    private static void AddPoking(Sim sim) => sim.Add(setup => new Poking(setup));

    // `sim` saved to a file in `folder` and that file loaded, strictly, with a Poking of its own.
    private static Sim Loaded(Sim sim, DirectoryInfo folder)
    {
        var path = Path.Combine(folder.FullName, "a.sav");
        using (var capture = sim.Capture())
            capture.WriteAsync(path).GetAwaiter().GetResult(); // on the sim's thread, as an await wouldn't be
        var load = Sim.Load(path, Data, SaveCheck.Strict, AddPoking, threads: 1);
        return load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");
    }

    [Fact]
    public void A_command_sent_after_a_load_gets_the_sequence_the_run_that_never_saved_gives()
    {
        // #108: each player's next sequence number is sim state, so a load stamps on from where the save left off, a
        // command waiting at the save counted, and saved to run on its tick (decision 414), and a player new to it starts
        // at 1.
        var folder = Directory.CreateTempSubdirectory("loum-sequences-");
        try
        {
            using var played = New(out _);
            played.Send(0, new Poke(1));
            played.Send(0, new Poke(2));
            played.Send(3, new Poke(3));
            played.Step();
            played.Send(0, new Poke(4));
            using var loaded = Loaded(played, folder);

            Assert.Equal(played.Checksum(), loaded.Checksum());
            Assert.Equal(new CommandStamp(2, 0, 4), played.Send(0, new Poke(5)));
            Assert.Equal(new CommandStamp(2, 0, 4), loaded.Send(0, new Poke(5)));
            Assert.Equal(new CommandStamp(2, 3, 2), loaded.Send(3, new Poke(6)));
            Assert.Equal(new CommandStamp(2, 7, 1), loaded.Send(7, new Poke(7)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_command_sent_through_a_relay_with_an_input_delay_runs_that_many_ticks_after_the_next()
    {
        // Decision 517, #384: sent before tick 2, run on 2 + 3, the relay keeping it until then.
        using var sim = New(out var poking);
        var relay = new CommandRelay(sim, inputDelay: 3);
        Step(relay, sim);

        Assert.Equal(5, relay.RunsOn);
        Assert.Equal(new CommandStamp(5, 0, 1), relay.Send(0, new Poke(1)));
        for (var tick = 0; tick < 4; tick++)
            Step(relay, sim);

        Assert.Equal(["1: run", "2: run", "3: run", "4: run", "5: 5 0 1 1", "5: run"], poking.Seen);
        Assert.Equal(0, relay.Waiting);
    }

    // A tick of a sim whose commands go through relays: each hands over its commands for it first.
    private static void Step(CommandRelay relay, Sim sim, params CommandRelay[] others)
    {
        relay.Deliver();
        foreach (var other in others)
            other.Deliver();
        sim.Step();
    }

    [Fact]
    public void Commands_meeting_on_a_tick_from_relays_of_other_delays_run_by_player_then_sequence()
    {
        // Player 1's, sent first with the longer delay, and player 0's, sent a tick later with the shorter, both run on
        // tick 3, player 0's first; player 2's, sent with none, runs on tick 2.
        using var sim = New(out var poking);
        var later = new CommandRelay(sim, inputDelay: 2);
        var sooner = new CommandRelay(sim, inputDelay: 1);
        later.Send(1, new Poke(10));
        Step(later, sim, sooner);
        sooner.Send(0, new Poke(20));
        sim.Send(2, new Poke(30));
        Step(later, sim, sooner);
        Step(later, sim, sooner);

        Assert.Equal(["1: run", "2: 2 2 1 30", "2: run", "3: 3 0 1 20", "3: 3 1 1 10", "3: run"], poking.Seen);
    }

    [Fact]
    public void A_player_s_commands_through_a_relay_keep_their_numbers_and_their_order()
    {
        // #384: numbered on from the sim's own as they're sent, so a rejection names the number Send returned, and
        // the sim numbers on after them.
        using var sim = New(out var poking);
        Rejected? rejected = null;
        sim.Watch(setup => rejected = new Rejected(setup));
        sim.Send(0, new Poke(1));
        var relay = new CommandRelay(sim, inputDelay: 2);
        var first = relay.Send(0, new Poke(2));
        var refused = relay.Send(0, new Poke(-4));
        for (var tick = 0; tick < 3; tick++)
            Step(relay, sim);

        Assert.Equal((2L, 3L), (first.Sequence, refused.Sequence));
        Assert.Equal(["1: 1 0 1 1", "1: run", "2: run", "3: 3 0 2 2", "3: run"], poking.Seen);
        Assert.Equal([new CommandRejected(0, 3, 4)], rejected!.Seen); // !: Watch ran the factory
        Assert.Equal(new CommandStamp(4, 0, 4), sim.Send(0, new Poke(5)));
    }

    [Fact]
    public void A_relay_s_commands_are_no_part_of_the_sim()
    {
        // #384: kept by the relay, like network traffic, they're in neither the sim's checksum nor its save: a load
        // numbers the player's commands from 1 again, the relay's dropped.
        var folder = Directory.CreateTempSubdirectory("loum-relay-");
        try
        {
            using var sent = New(out _);
            using var quiet = New(out _);
            sent.Step();
            quiet.Step();

            new CommandRelay(sent, inputDelay: 4).Send(0, new Poke(1));
            using var loaded = Loaded(sent, folder);

            Assert.Equal(quiet.Checksum(), sent.Checksum());
            Assert.Equal(new CommandStamp(2, 0, 1), loaded.Send(0, new Poke(2)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_sim_stepped_past_a_relay_s_command_without_it_is_refused_at_the_next_delivery()
    {
        using var sim = New(out _);
        var relay = new CommandRelay(sim, inputDelay: 1);
        relay.Send(0, new Poke(1));
        sim.Step();
        sim.Step();

        var error = Assert.Throws<InvalidOperationException>(relay.Deliver);

        Assert.StartsWith("The sim stepped past tick 2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_number_a_relay_gave_that_the_sim_has_given_since_is_refused_on_delivery()
    {
        // One player sending both through a relay and straight to the sim: the sim took the relay's number first.
        using var sim = New(out _);
        var relay = new CommandRelay(sim, inputDelay: 1);
        relay.Send(0, new Poke(1));
        sim.Send(0, new Poke(2));
        sim.Step();

        var error = Assert.Throws<InvalidOperationException>(relay.Deliver);

        Assert.StartsWith("Player 0's command 1 was sent before", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, relay.Waiting); // dropped, not handed again
    }

    [Fact]
    public void A_relay_refuses_a_kind_no_system_handles_as_it_s_sent()
    {
        using var sim = New(out _);

        var error = Assert.Throws<InvalidOperationException>(() => new CommandRelay(sim, 2).Send(0, new Prod(1)));

        Assert.StartsWith("No system handles Prod", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_relay_s_input_delay_is_never_negative()
    {
        using var sim = New(out _);

        Assert.Throws<ArgumentOutOfRangeException>(() => new CommandRelay(sim, inputDelay: -1));
    }

    [Fact]
    public void A_relay_refuses_a_negative_player()
    {
        using var sim = New(out _);

        Assert.Throws<ArgumentOutOfRangeException>(() => new CommandRelay(sim, inputDelay: 2).Send(-1, new Poke(1)));
    }

    [Fact]
    public void A_command_rejected_after_a_save_and_a_round_trip_names_the_sequence_the_run_that_never_saved_does()
    {
        var folder = Directory.CreateTempSubdirectory("loum-sequences-");
        try
        {
            using var played = New(out _);
            played.Send(1, new Poke(5));
            played.Send(1, new Poke(-7));
            played.Step();
            Assert.Empty(SaveKit.RoundTrip(played, Data, AddPoking)); // the sequence numbers survive the file as it is
            using var loaded = Loaded(played, folder);
            Rejected? playedRejected = null,
                loadedRejected = null;
            played.Watch(setup => playedRejected = new Rejected(setup));
            loaded.Watch(setup => loadedRejected = new Rejected(setup));
            played.Send(1, new Poke(-3));
            loaded.Send(1, new Poke(-3));
            played.Step();
            loaded.Step();

            Assert.Equal([new CommandRejected(1, 3, 3)], loadedRejected!.Seen); // !: Watch ran the factory
            Assert.Equal(playedRejected!.Seen, loadedRejected.Seen); // !: the same
            Assert.Equal(played.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_kind_no_system_handles_is_refused()
    {
        using var sim = New(out _);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Send(0, new Prod(1)));

        Assert.StartsWith("No system handles Prod", error.Message);
    }

    [Fact]
    public void A_negative_player_is_refused()
    {
        using var sim = New(out _);

        Assert.Throws<ArgumentOutOfRangeException>(() => sim.Send(-1, new Poke(1)));
    }

    // A second system handling the same kind.
    private sealed class Poking2 : ISystem, ICommandHandler<Poke>
    {
        public Poking2(SystemSetup setup) => setup.Handle(this);

        public void Handle(in Tick tick, in Command<Poke> command) { }

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_kind_is_handled_by_one_system()
    {
        using var sim = New(out _);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Poking2(setup)));

        Assert.StartsWith("Poke has a handler already", error.Message);
    }

    // A system whose factory makes another object the handler.
    private sealed class Lending : ISystem
    {
        public Lending(SystemSetup setup) => setup.Handle(new Poking2Handler());

        public void Run(in Tick tick) { }
    }

    private sealed class Poking2Handler : ICommandHandler<Poke>
    {
        public void Handle(in Tick tick, in Command<Poke> command) { }
    }

    [Fact]
    public void A_handler_that_isnt_its_system_is_refused_and_forgotten()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Lending(setup)));

        Assert.Contains("isn't the system", error.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => sim.Send(0, new Poke(1))); // no handler left
        Poking? poking = null;
        sim.Add(setup => poking = new Poking(setup)); // the kind is free again
        sim.Send(0, new Poke(1));
        sim.Step();
        Assert.Equal(["1: 1 0 1 1", "1: run"], poking!.Seen); // !: Add ran the factory
    }

    // A system whose factory makes the rejections' stream, then fails.
    private sealed class Failing : ISystem
    {
        public Failing(SystemSetup setup)
        {
            _ = setup.Rejections();
            throw new InvalidOperationException("A factory's bug.");
        }

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_failed_factory_leaves_no_rejections_stream()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);

        Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Failing(setup)));

        Assert.Throws<InvalidOperationException>(() => sim.Watch(setup => new Rejected(setup))); // no such stream
        Assert.DoesNotContain(sim.DescribeSave().Events, static e => e.Name == "Loum::Core::CommandRejected"); // no saved kind
    }

    [Fact]
    public void A_handler_that_throws_faults_the_sim()
    {
        using var sim = New(out _);

        sim.Send(0, new Poke(666));

        Assert.Throws<InvalidOperationException>(sim.Step);
        var error = Assert.Throws<InvalidOperationException>(() => sim.Send(0, new Poke(1)));
        Assert.Contains("during tick 1", error.Message, StringComparison.Ordinal);
    }

    // A system that keeps its setup, to register after it's made.
    private sealed class Keeping(SystemSetup setup) : ISystem
    {
        public SystemSetup Setup { get; } = setup;

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_setup_registers_nothing_once_its_system_is_made()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);
        Keeping? keeping = null;
        sim.Add(setup => keeping = new Keeping(setup));

        Assert.Throws<InvalidOperationException>(() => keeping!.Setup.Handle(new Poking2Handler())); // !: Add ran the factory
        Assert.Throws<InvalidOperationException>(() => keeping!.Setup.Rejections());
    }

    [Fact]
    public void A_sim_with_no_handler_has_no_rejections_stream()
    {
        using var sim = new Sim(1, Data, Beasts.Start(Data), threads: 1);

        Assert.Throws<InvalidOperationException>(() => sim.Watch(setup => new Rejected(setup)));
    }

    // A handler that only counts what it ran.
    private sealed class Counting : ISystem, ICommandHandler<Poke>
    {
        public Counting(SystemSetup setup) => setup.Handle(this);

        public long Handled { get; private set; }

        public void Handle(in Tick tick, in Command<Poke> command) => Handled += command.Value.Value;

        public void Run(in Tick tick) { }
    }

    [Collection(AllocationGuardCollection.Name)]
    public sealed partial class Allocations
    {
        [Fact]
        public void A_tick_with_commands_or_none_allocates_nothing_once_the_queue_has_grown()
        {
            using var sim = new Sim(1, Data, SimStart.Empty, threads: 1); // no unit: what Loum does with units is tested apart
            Counting? counting = null;
            sim.Add(setup => counting = new Counting(setup));
            CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

            AllocationGuard.AssertNone(
                100,
                ("player 1's Send", () => sim.Send(1, new Poke(1))),
                ("player 0's Send", () => sim.Send(0, new Poke(1))),
                ("the tick with commands", sim.Step),
                ("the tick with none", sim.Step)
            );
            Assert.Equal(202, counting!.Handled); // !: Add ran the factory
        }
    }
}
