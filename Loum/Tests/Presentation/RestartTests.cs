using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Tests.Authoring;

namespace Loum.Tests.Presentation;

/// <summary>
/// A session's restart (#403, decisions B3-1 to B3-3), in both modes: an order carried out between two ticks, the
/// session, its snapshot and its channels kept, every slot of the game before emptied and never given again, the new
/// game's entities in slots after them; what goes with the game before (the relay's commands, the asks waiting, the
/// console's lines); a refusal that changes nothing; and, with the sim on a worker, a restart between two ticks and a
/// dispose during one. Messy's tests restart on its map, from a save and by a reload (its <c>RestartTests</c>).
/// </summary>
public sealed class RestartTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static GameData Data => SimCommandsTests.Loaded;

    /// <summary>Both modes: the sim on the caller's thread, and on a worker.</summary>
    public static TheoryData<SimThread> Threads => [SimThread.Caller, SimThread.Worker];

    // A game of `walkers` walkers with the tests' systems, its control the gate of its ticks and the count of its
    // knocks.
    private static (Sim Sim, SimWorkerTests.Control Control) Game(int walkers, ulong seed = 1)
    {
        var sim = new Sim(seed, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), walkers), threads: 1);
        var control = new SimWorkerTests.Control();
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        sim.Add(setup => new SimWorkerTests.Working(setup, control));
        return (sim, control);
    }

    // A session on `sim`, its worker's clock paused.
    private static SimSession Session(Sim sim, SimThread thread, int inputDelay = 0)
    {
        var session = new SimSession(sim, inputDelay: inputDelay, thread: thread);
        if (thread == SimThread.Worker)
            session.Paused = true;
        return session;
    }

    // A frame: a step asking `ticks`, then, with the sim on a worker, everything it was handed carried out and taken.
    private static void Frame(SimSession session, int ticks = 0)
    {
        session.Step(ticks);
        session.Settle(Patience);
    }

    // Whether the sim is disposed: what any thread's call says first.
    private static bool Disposed(Sim sim)
    {
        try
        {
            _ = sim.Checksum();
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
        catch (InvalidOperationException) // busy, or another thread's
        {
            return false;
        }
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_new_game_empties_every_old_slot_and_takes_slots_after_them(SimThread thread)
    {
        var (old, _) = Game(3);
        using var session = Session(old, thread);
        var snapshot = session.Snapshot;
        var templates = snapshot.Templates;
        Frame(session, 2);
        var (next, _) = Game(5, seed: 2);

        session.Restart(_ => next);
        var ordered = session.Restarting;
        Frame(session);

        Assert.True(ordered);
        Assert.False(session.Restarting);
        Assert.Null(session.LastRestart);
        Assert.True(snapshot.Restarted);
        Assert.True(Disposed(old));
        Assert.Same(snapshot, session.Snapshot);
        Assert.Same(templates, snapshot.Templates);
        Assert.Equal(8, snapshot.Count);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], templates.Changed.ToArray().AsValueEnumerable().Order().ToArray());
        for (var slot = 0; slot < 3; slot++)
        {
            Assert.False(templates.Has(slot));
            Assert.Equal(default, snapshot.IdOf(slot)); // a command naming it is refused, never run on a new unit
        }
        for (var slot = 3; slot < 8; slot++)
        {
            Assert.True(templates.Has(slot));
            Assert.Equal(slot - 2, snapshot.IdOf(slot).Value);
            Assert.Equal(slot, snapshot.SlotOf(snapshot.IdOf(slot)));
        }
        Assert.Equal(0, session.Tick);

        Frame(session, 1);

        Assert.False(snapshot.Restarted);
        Assert.Empty(templates.Changed.ToArray());
        Assert.Equal(1, session.Tick);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Restarts_ordered_together_run_in_order_and_a_slot_is_never_given_twice(SimThread thread)
    {
        using var session = Session(Game(3).Sim, thread);
        var snapshot = session.Snapshot;
        var templates = snapshot.Templates;
        var (second, _) = Game(4, seed: 2);
        var (third, _) = Game(2, seed: 3);
        Sim? handed = null;

        session.Restart(_ => second);
        session.Restart(old =>
        {
            handed = old;
            return third;
        });
        Frame(session);
        var afterTwo = snapshot.Count;
        session.Restart(_ => Game(1, seed: 4).Sim);
        Frame(session);

        Assert.Same(second, handed); // the second order was given the first's game
        Assert.True(Disposed(second));
        Assert.Equal(5, afterTwo); // the second's game took no slot: no snapshot held it
        Assert.Equal(6, snapshot.Count);
        Assert.Equal(new SimId(1), snapshot.IdOf(5));
        for (var slot = 0; slot < 5; slot++)
            Assert.False(templates.Has(slot));
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_refused_restart_changes_nothing_and_says_why(SimThread thread)
    {
        var (sim, _) = Game(3);
        using var session = Session(sim, thread);
        var snapshot = session.Snapshot;
        var folder = Directory.CreateTempSubdirectory("loum-restart-");
        try
        {
            var broken = Path.Combine(folder.FullName, "broken.sav");
            File.WriteAllBytes(broken, [1, 2, 3, 4]);
            Frame(session, 1);
            List<string?> said = [];

            session.Restart(_ => (Sim?)null);
            Frame(session);
            said.Add(session.LastRestart);
            session.Restart((Func<Sim, Sim?>)(_ => throw new InvalidOperationException("no game today")));
            Frame(session);
            said.Add(session.LastRestart);
            session.Restart(old => old);
            Frame(session);
            said.Add(session.LastRestart);
            session.Restart(_ => Sim.Load(broken, Data, SaveCheck.Strict, static _ => { }, threads: 1));
            Frame(session);
            said.Add(session.LastRestart);
            var restarted = snapshot.Restarted;
            Frame(session, 1);

            Assert.Equal("no game was made", said[0]);
            Assert.Equal("no game today", said[1]);
            Assert.StartsWith("next gave back the running sim", said[2], StringComparison.Ordinal);
            Assert.StartsWith("refused, ", said[3], StringComparison.Ordinal);
            Assert.False(restarted);
            Assert.False(session.Restarting);
            Assert.Equal(2, session.Tick); // the game before ran on
            Assert.Equal(3, snapshot.Count);
            Assert.True(snapshot.Templates.Has(0));
            Assert.False(Disposed(sim));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Commands_kept_for_a_later_tick_go_with_the_old_game_and_numbers_go_on_from_the_new_sim(SimThread thread)
    {
        var (old, before) = Game(3);
        using var session = Session(old, thread, inputDelay: 3);
        var (next, control) = Game(3, seed: 2);
        using var fresh = Session(Game(3, seed: 2).Sim, thread, inputDelay: 3);
        Frame(session, 1);

        session.Send(new Knock(1));
        session.Send(new Knock(2));
        session.Restart(_ => next);
        session.Send(new Knock(4)); // sent before the frame shows the new game: it goes with the old
        Frame(session);
        Frame(session, 6);
        var numbered = session.Send(new Knock(1));

        Assert.Equal(0, control.Knocks); // no command of the game before ran on the new one
        Assert.Equal(0, before.Knocks); // nor on the game before, gone before their tick
        Assert.Equal(fresh.Send(new Knock(1)), numbered); // as a new session on the new game numbers it
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Commands_sent_while_a_restart_is_refused_run_on_the_game_before_by_their_numbers(SimThread thread)
    {
        var (sim, control) = Game(3);
        using var session = Session(sim, thread);
        Frame(session, 1);

        var first = session.Send(new Knock(1));
        session.Restart(_ => (Sim?)null);
        var second = session.Send(new Knock(2)); // while it's under way: it names the game before, which runs on
        Frame(session, 1);
        var restarting = session.Restarting;
        Frame(session, 1);

        Assert.False(restarting);
        Assert.Equal("no game was made", session.LastRestart);
        Assert.Equal(3, control.Knocks);
        Assert.Equal(first + 1, second);
        Assert.True(session.Snapshot.Sequence >= second); // both ran, by their numbers
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Ticks_asked_after_a_restart_run_on_the_new_game(SimThread thread)
    {
        using var session = Session(Game(3).Sim, thread);
        Frame(session, 2);

        session.Restart(_ => Game(3, seed: 2).Sim);
        Frame(session, 1); // the same frame: the restart first, then its tick, on the sim's thread as on a worker

        Assert.True(session.Snapshot.Restarted);
        Assert.Equal(1, session.Tick);
    }

    [Fact]
    public void An_ask_waiting_on_a_worker_at_a_restart_is_neither_waiting_nor_ready_and_the_next_asks_the_new_game() =>
        AskedAcross(Session(Game(3).Sim, SimThread.Worker));

#if LOUM_NAMES
    [Fact]
    public void An_ask_delayed_at_a_restart_is_neither_waiting_nor_ready_and_the_next_asks_the_new_game()
    {
        var session = Session(Game(3).Sim, SimThread.Caller);
        session.DelayAnswers = true; // mode A's waiting path, a dev build's
        AskedAcross(session);
    }
#endif

    // An ask waiting as `session` restarts, then one asked of the new game; the session disposed after.
    private static void AskedAcross(SimSession session)
    {
        using var owned = session;
        Frame(session);
        var asked = session.Ask<Echo, int>(new Echo(7, 2));
        var waiting = asked.Waiting;

        session.Restart(_ => Game(2, seed: 2).Sim);
        Frame(session);
        var again = session.Ask<Echo, int>(new Echo(8, 1));
        Frame(session);

        Assert.True(waiting);
        Assert.False(asked.Waiting);
        Assert.False(asked.Ready);
        Assert.Throws<InvalidOperationException>(() => asked.TryGet(out _));
        Assert.True(again.TryGet(out var answer));
        Assert.Equal([8], answer.Items.ToArray());
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public async Task A_console_line_waiting_at_a_restart_fails_saying_the_game_restarted(SimThread thread)
    {
        using var session = Session(Game(3).Sim, thread, inputDelay: 3);
        var console = new CommandConsole();
        console.Context.Data = Data;
        var commands = new SimCommands(LoumCommands.Catalogue, session, console);
        console.Add(commands);
        Frame(session);
        commands.Answer();

        var run = console.Submit("nudge 4 3 right runner");
        session.Restart(_ => Game(3, seed: 2).Sim);
        Frame(session);
        commands.Answer();

        Assert.Equal(ConsoleStatus.Failed, await run);
        Assert.Equal("the game restarted", console.Log.Last?.Text);
    }

    [Fact]
    public void A_restart_ordered_while_the_worker_ticks_runs_between_two_of_its_ticks()
    {
        var (old, control) = Game(3);
        using var session = Session(old, SimThread.Worker);
        control.HoldAt = 2;
        long? handedAt = null;
        session.Step(3); // asked at once: the worker runs ticks 1 and 2, held in tick 2
        Assert.True(control.Held.Wait(Patience), "The worker never reached the tick it's held in.");

        session.Restart(sim =>
        {
            handedAt = sim.Tick; // throws mid-tick: the sim is idle between two ticks only
            return Game(3, seed: 2).Sim;
        });
        control.Open.Set();
        session.Settle(Patience);

        Assert.Equal(2, handedAt); // after tick 2 ended; the third tick asked, still due, went with the old game
        Assert.True(session.Snapshot.Restarted);
        Assert.Equal(0, session.Tick);
    }

    [Fact]
    public async Task A_dispose_during_a_restart_leaves_both_sims_disposed_and_no_thread()
    {
        var (old, _) = Game(3);
        var session = Session(old, SimThread.Worker);
        var (next, _) = Game(3, seed: 2);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.Restart(_ =>
        {
            entered.Set();
            release.Wait(Patience);
            return next;
        });
        session.Step(0); // the worker starts, and takes the order
        Assert.True(entered.Wait(Patience), "The worker never carried out the restart.");
        var worker = WorkerOf(session);

        var releasing = Task.Run(async () =>
        {
            await Task.Delay(50);
            release.Set();
        });
        session.Dispose(); // waits for the restart, which runs on to its end
        await releasing.WaitAsync(Patience);

        Assert.Null(session.GaveUp);
        Assert.False(worker.IsAlive);
        Assert.True(Disposed(old));
        Assert.True(Disposed(next));
    }

    private static Thread WorkerOf(SimSession session) =>
        session.WorkerThread ?? throw new InvalidOperationException("The worker never started.");
}
