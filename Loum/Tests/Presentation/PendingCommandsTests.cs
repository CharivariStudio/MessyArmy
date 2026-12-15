using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Authoring;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Presentation;

/// <summary>
/// The session's pending commands and the snapshot's <c>Ran</c> (#407, decision 517 as amended): an order is pending
/// from its send, with the tick it runs on, and leaves in the frame that tick runs, listed in <c>Ran</c>, refused or
/// not; the same with the sim on the caller's thread and on a worker, with no input delay and with one; and the orders
/// of a game a restart replaced go with it.
/// </summary>
public sealed class PendingCommandsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static GameData Data => SimCommandsTests.Loaded;

    /// <summary>Both modes, each with no input delay and with one of 3 ticks.</summary>
    public static TheoryData<SimThread, int> Modes =>
        new()
        {
            { SimThread.Caller, 0 },
            { SimThread.Caller, 3 },
            { SimThread.Worker, 0 },
            { SimThread.Worker, 3 },
        };

    /// <summary>Both modes.</summary>
    public static TheoryData<SimThread> Threads => [SimThread.Caller, SimThread.Worker];

    // A game of three walkers with the tests' systems, in a session, its worker's clock paused.
    private static SimSession Session(SimThread thread, int inputDelay = 0, ulong seed = 1)
    {
        var session = new SimSession(Game(seed), inputDelay: inputDelay, thread: thread);
        if (thread == SimThread.Worker)
            session.Paused = true;
        return session;
    }

    private static Sim Game(ulong seed = 1)
    {
        var sim = new Sim(seed, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), 3), threads: 1);
        sim.Add(setup => new SimCommandsTests.Nudging(setup));
        sim.Add(setup => new SimWorkerTests.Working(setup, new SimWorkerTests.Control()));
        return sim;
    }

    // A frame: a step asking `ticks`, then, with the sim on a worker, everything it was handed carried out and taken.
    private static void Frame(SimSession session, int ticks = 0)
    {
        session.Step(ticks);
        session.Settle(Patience);
    }

    private static Nudge Nudge(int by) => new(new SimId(2), by, NudgeWay.Right, Data.Find<UnitEntry>("walker").AsRef);

    private static long[] Pending<T>(SimSession session)
        where T : unmanaged => session.Pending<T>().ToArray().AsValueEnumerable().Select(p => p.Sequence).ToArray();

    [Theory]
    [MemberData(nameof(Modes))]
    public void An_order_is_pending_from_its_send_with_its_tick_and_leaves_for_Ran_the_frame_it_runs(
        SimThread thread,
        int delay
    )
    {
        using var session = Session(thread, delay);
        Frame(session, 2);

        var knock = session.Send(new Knock(5));
        var nudge = session.Send(Nudge(1));
        var sent = session.Pending<Knock>().ToArray();
        Frame(session, 1);
        var (knocks, nudges, ranFirst) = (
            Pending<Knock>(session),
            Pending<Nudge>(session),
            session.Snapshot.Ran.ToArray()
        );
        var runsOn = session.Pending<Knock>().ToArray().AsValueEnumerable().Select(p => p.RunsOn).ToArray();
        for (var tick = 4; tick < 3 + delay; tick++)
        {
            Frame(session, 1);
            Assert.Empty(session.Snapshot.Ran.ToArray());
        }
        if (delay > 0)
            Frame(session, 1);

        // The tick it runs on, known at once on the caller's thread; on a worker, once a snapshot says it.
        var told = thread == SimThread.Caller ? 3 + delay : 0;
        Assert.Equal([new PendingCommand<Knock>(knock, told, new Knock(5))], sent);
        Assert.Equal(knock + 1, nudge);
        if (delay == 0)
        {
            Assert.Empty(knocks);
            Assert.Empty(nudges);
            Assert.Equal([knock, nudge], ranFirst);
        }
        else
        {
            Assert.Equal([knock], knocks);
            Assert.Equal([nudge], nudges);
            Assert.Empty(ranFirst);
            Assert.Equal([3L + delay], runsOn); // a worker's said by the snapshot after it took it
            Assert.Equal([knock, nudge], session.Snapshot.Ran.ToArray());
        }
        Assert.Empty(session.Pending<Knock>().ToArray());
        Assert.Empty(session.Pending<Nudge>().ToArray());
        Assert.Equal(3 + delay, session.Tick);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void A_refused_order_leaves_pending_with_its_rejection_in_the_same_frame(SimThread thread, int delay)
    {
        using var session = Session(thread, delay);
        Frame(session);

        var refused = session.Send(new Knock(-1));
        var waited = new List<bool>();
        while (session.Snapshot.Ran.Length == 0 && session.Tick < 10)
        {
            waited.Add(session.Pending<Knock>().Length == 1 && session.Snapshot.Rejections.Length == 0);
            Frame(session, 1);
        }

        Assert.Equal(delay + 1, waited.Count);
        Assert.All(waited, Assert.True);
        Assert.Equal([refused], session.Snapshot.Ran.ToArray());
        Assert.True(session.Snapshot.Rejected(refused, out KnockRefusal why));
        Assert.Equal(KnockRefusal.Negative, why);
        Assert.Empty(session.Pending<Knock>().ToArray());
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Ran_is_empty_after_a_frame_that_ran_no_tick_and_lists_a_frame_s_orders_by_number(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session);
        var first = session.Send(Nudge(2));
        var second = session.Send(new Knock(1));
        var third = session.Send(Nudge(-1)); // refused: listed all the same

        Frame(session, 1);
        var ran = session.Snapshot.Ran.ToArray();
        Frame(session);

        Assert.Equal([first, second, third], ran); // in the order they ran, whatever their kinds
        Assert.Empty(session.Snapshot.Ran.ToArray());
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_kind_never_sent_has_no_pending_order(SimThread thread)
    {
        using var session = Session(thread);
        session.Send(new Knock(1));

        Assert.True(session.Pending<Nudge>().IsEmpty);
        Assert.True(session.Pending<Echo>().IsEmpty); // not even a command's kind: nothing was sent of it
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void The_orders_pending_at_a_restart_go_with_the_game_before_and_the_new_game_s_run_on(SimThread thread)
    {
        using var session = Session(thread, inputDelay: 3);
        Frame(session, 1);
        session.Send(new Knock(1));
        Frame(session, 1);
        var kept = Pending<Knock>(session);

        session.Restart(_ => Game(seed: 2));
        var whileRestarting = session.Send(Nudge(1)); // names the game before: goes with it
        Frame(session);
        var (restarted, knocks, nudges) = (
            session.Snapshot.Restarted,
            Pending<Knock>(session),
            Pending<Nudge>(session)
        );
        var fresh = session.Send(new Knock(2));
        for (var tick = 0; tick < 4; tick++)
        {
            Assert.DoesNotContain(whileRestarting, session.Snapshot.Ran.ToArray());
            Frame(session, 1);
        }

        Assert.Single(kept);
        Assert.True(restarted);
        Assert.Empty(knocks);
        Assert.Empty(nudges);
        Assert.Equal([fresh], session.Snapshot.Ran.ToArray());
        Assert.Empty(session.Pending<Knock>().ToArray());
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void The_orders_sent_while_a_restart_is_refused_stay_pending_and_run_on_the_game_before(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session, 1);

        session.Restart((Func<Sim, Sim?>)(_ => null));
        var sent = session.Send(new Knock(3));
        Frame(session);
        var pending = Pending<Knock>(session);
        Frame(session, 1);

        Assert.Equal("no game was made", session.LastRestart);
        Assert.Equal([sent], pending);
        Assert.Equal([sent], session.Snapshot.Ran.ToArray());
    }

    // A callback's record: the outcome, and whether the snapshot it was called with listed the order in Ran, and its
    // rejection when it was refused.
    private sealed record Called(CommandOutcome Outcome, bool InRan, bool Rejected);

    private static Action<CommandOutcome> Recorder(SimSession session, List<Called> into) =>
        outcome =>
            into.Add(
                new Called(
                    outcome,
                    session.Snapshot.Ran.Contains(outcome.Sequence),
                    session.Snapshot.Rejected(outcome.Sequence, out KnockRefusal _)
                )
            );

    [Theory]
    [MemberData(nameof(Modes))]
    public void A_callback_is_called_once_with_its_order_s_outcome_by_the_step_whose_snapshot_shows_it(
        SimThread thread,
        int delay
    )
    {
        using var session = Session(thread, delay);
        Frame(session);
        var called = new List<Called>();

        var ran = session.Send(new Knock(2), Recorder(session, called));
        var refused = session.Send(new Knock(-1), Recorder(session, called));
        var before = new List<int>();
        for (var frame = 0; frame < delay; frame++)
        {
            Frame(session, 1);
            before.Add(called.Count);
        }
        Frame(session, 1);
        var at = called.Count;
        Frame(session, 1);

        Assert.All(before, count => Assert.Equal(0, count));
        Assert.Equal(2, at);
        Assert.Equal(
            [
                new Called(new CommandOutcome(ran, CommandHow.Ran, 1 + delay, default), InRan: true, Rejected: false),
                new Called(called[1].Outcome, InRan: true, Rejected: true),
            ],
            called
        );
        Assert.Equal(
            (refused, CommandHow.Refused, 1L + delay),
            (called[1].Outcome.Sequence, called[1].Outcome.How, called[1].Outcome.Tick)
        );
        Assert.True(called[1].Outcome.Is(out KnockRefusal why) && why == KnockRefusal.Negative);
        Assert.False(called[0].Outcome.Is(out KnockRefusal _));
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_restart_calls_back_the_orders_of_the_game_before_as_dropped(SimThread thread)
    {
        using var session = Session(thread, inputDelay: 3);
        Frame(session, 1);
        var called = new List<Called>();
        var sent = session.Send(new Knock(1), Recorder(session, called));
        Frame(session, 1);
        var waiting = called.Count;

        session.Restart(_ => Game(seed: 2));
        Frame(session);
        var restarted = session.Snapshot.Restarted;
        for (var tick = 0; tick < 5; tick++)
            Frame(session, 1);

        Assert.Equal(0, waiting);
        Assert.True(restarted);
        Assert.Equal([new Called(new CommandOutcome(sent, CommandHow.Dropped, 0, default), false, false)], called);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_step_s_callbacks_are_called_in_the_orders_order_whatever_their_kinds_and_states(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session);
        var order = new List<long>();

        var first = session.Send(Nudge(1), order, static (into, outcome) => into.Add(outcome.Sequence));
        var second = session.Send(new Knock(1), outcome => order.Add(outcome.Sequence));
        var third = session.Send(
            new Knock(-1),
            (order, 3),
            static (state, outcome) => state.order.Add(outcome.Sequence)
        );
        var fourth = session.Send(Nudge(-1), order, static (into, outcome) => into.Add(outcome.Sequence));
        Frame(session, 1);

        Assert.Equal([first, second, third, fourth], order);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_callback_may_send_but_not_step_and_one_that_throws_leaves_the_others_called(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session);
        var called = new List<CommandOutcome>();
        Exception? stepped = null;

        var throwing = session.Send(
            new Knock(1),
            outcome =>
            {
                stepped = Record.Exception(() => session.Step(0));
                session.Send(new Knock(4), called.Add); // sent from a callback: called back in a later step
                throw new InvalidOperationException("the view failed");
            }
        );
        session.Send(new Knock(2), called.Add);
        var thrown = Assert.Throws<CommandCallbackException>(() => Frame(session, 1));
        var afterThrow = called.Count;
        Frame(session, 1);

        Assert.Equal("the view failed", thrown.InnerException?.Message);
        Assert.Equal((1, throwing), (thrown.Count, thrown.Sequence)); // one threw: that order's
        Assert.Contains(
            "can't step",
            Assert.IsType<InvalidOperationException>(stepped).Message,
            StringComparison.Ordinal
        );
        Assert.Equal(1, afterThrow); // the one after the throwing one, called all the same
        Assert.Equal([CommandHow.Ran, CommandHow.Ran], called.ConvertAll(outcome => outcome.How));
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void Callbacks_that_throw_come_as_one_exception_after_every_callback_and_the_session_steps_on(
        SimThread thread
    )
    {
        using var session = Session(thread);
        Frame(session);
        var called = 0;

        var first = session.Send(new Knock(1), _ => throw new InvalidOperationException("first view"));
        session.Send(new Knock(2), _ => called++);
        session.Send(new Knock(3), _ => throw new ArgumentException("second view"));
        var thrown = Assert.Throws<CommandCallbackException>(() => Frame(session, 1));
        session.Send(new Knock(4), _ => called++);
        Frame(session, 1); // the session steps on

        Assert.Equal((first, 2), (thrown.Sequence, thrown.Count));
        Assert.Equal("first view", Assert.IsType<InvalidOperationException>(thrown.InnerException).Message);
        Assert.Contains($"command {first}", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(2, called);
        Assert.Equal(2, session.Tick);
    }

    [Fact]
    public void A_worker_s_query_fault_in_the_same_step_throws_as_itself_after_the_callbacks_ran()
    {
        using var session = Session(SimThread.Worker);
        Frame(session);
        var called = 0;
        session.Send(
            new Knock(1),
            _ =>
            {
                called++;
                throw new InvalidOperationException("a view");
            }
        );
        session.Step(1); // the worker runs the order's tick; no frame takes it yet
        Assert.True(SpinWait.SpinUntil(session.CarriedAll, Patience), "The worker never ran the tick.");
        _ = session.Ask<Echo, int>(new Echo(9, -1)); // its handler throws, answered before the next take
        Assert.True(SpinWait.SpinUntil(session.CarriedAll, Patience), "The worker never answered.");

        var thrown = Record.Exception(() => session.Settle(Patience)); // the take holding both

        Assert.Equal(1, called); // the callback ran, and threw
        Assert.IsNotType<CommandCallbackException>(thrown); // the sim's side won: a host stops on it
        Assert.Equal("Echo threw.", thrown?.Message);
    }

#if LOUM_NAMES
    [Fact]
    public void A_query_fault_in_the_same_step_throws_as_itself_after_the_callbacks_ran()
    {
        using var session = Session(SimThread.Caller);
        session.DelayAnswers = true; // the ask answered by the step, beside the callbacks
        Frame(session);
        var called = 0;
        session.Send(
            new Knock(1),
            _ =>
            {
                called++;
                throw new InvalidOperationException("a view");
            }
        );
        _ = session.Ask<Echo, int>(new Echo(9, -1));

        var thrown = Record.Exception(() => session.Step(1));

        Assert.Equal(1, called);
        Assert.IsNotType<CommandCallbackException>(thrown);
        Assert.Equal("Echo threw.", thrown?.Message);
    }
#endif

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_callback_may_ask_and_its_answer_comes_as_any_ask_s(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session);
        QueryHandle<int> asked = default;

        session.Send(new Knock(1), _ => asked = session.Ask<Echo, int>(new Echo(9, 2)));
        Frame(session, 1);
        if (!asked.Ready)
            Frame(session); // with the sim on a worker, by a later frame
        var answered = asked.TryGet(out var answer) ? answer.Items.ToArray() : [];

        Assert.Equal([9, 9], answered);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_callback_may_restart_and_the_orders_sent_meanwhile_come_back_dropped(SimThread thread)
    {
        using var session = Session(thread);
        Frame(session);
        var called = new List<CommandHow>();

        session.Send(
            new Knock(1),
            _ =>
            {
                session.Restart(_ => Game(seed: 2));
                session.Send(new Knock(2), outcome => called.Add(outcome.How)); // names the game before
            }
        );
        Frame(session, 1);
        Frame(session);

        Assert.Null(session.LastRestart); // it ran
        Assert.False(session.Restarting);
        Assert.Equal([CommandHow.Dropped], called);
    }

    [Theory]
    [MemberData(nameof(Threads))]
    public void A_callback_that_disposes_the_session_ends_the_step_s_calls(SimThread thread)
    {
        using var session = Session(thread); // disposed twice when the callback runs: the second does nothing
        Frame(session);
        var called = new List<long>();

        var first = session.Send(
            new Knock(1),
            outcome =>
            {
                called.Add(outcome.Sequence);
                session.Dispose();
            }
        );
        session.Send(new Knock(2), outcome => called.Add(outcome.Sequence));
        session.Step(1);
        if (thread == SimThread.Worker)
            session.Settle(Patience); // where a worker's callbacks come

        Assert.Equal([first], called); // the one after it, due in the same step, never called
        Assert.Throws<ObjectDisposedException>(() => session.Step(0));
    }

    [Fact]
    public void A_worker_s_order_run_in_a_game_a_restart_replaced_before_a_frame_showed_it_comes_back_dropped()
    {
        using var session = Session(SimThread.Worker);
        Frame(session);
        var called = new List<CommandOutcome>();

        session.Send(new Knock(1), called.Add);
        session.Step(1); // the worker runs it and publishes; no frame takes that snapshot
        Assert.True(SpinWait.SpinUntil(session.CarriedAll, Patience), "The worker never ran the tick.");
        session.Restart(_ => Game(seed: 2));
        session.Settle(Patience); // takes the newest: the new game's

        Assert.True(session.Snapshot.Restarted);
        Assert.Equal([CommandHow.Dropped], called.ConvertAll(outcome => outcome.How));
        Assert.Equal(0, called[0].Tick);
    }

    [Fact]
    public void A_callback_s_outcome_reads_as_a_log_line()
    {
        var refusal = new CommandRefusal(RefusalNames.Of<Knock>(), (int)KnockRefusal.Negative);

        Assert.Equal("4 ran at 7", new CommandOutcome(4, CommandHow.Ran, 7, default).ToString());
        Assert.Equal("5 refused at 7: Negative", new CommandOutcome(5, CommandHow.Refused, 7, refusal).ToString());
        Assert.Equal("6 dropped", new CommandOutcome(6, CommandHow.Dropped, 0, default).ToString());
        Assert.True(
            new CommandOutcome(6, CommandHow.Dropped, 0, default) != new CommandOutcome(6, CommandHow.Ran, 1, default)
        );
        Assert.False(new CommandOutcome(5, CommandHow.Ran, 7, refusal).Is(out KnockRefusal _));
    }
}

/// <summary>
/// Sending, reading the pending orders and the snapshot's <c>Ran</c> allocate nothing once their lists have grown
/// (#407, decision 49), with the sim on the caller's thread; a worker's are in <see cref="SimWorkerAllocationTests"/>.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class PendingCommandsAllocationTests
{
    [Fact]
    public void Frames_sending_and_reading_pending_orders_and_those_that_ran_allocate_nothing_once_grown()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimWorkerTests.Working(setup, new SimWorkerTests.Control()));
        CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        using var session = new SimSession(sim, inputDelay: 3);
        var (pending, ran) = (0L, 0L);
        void Frame()
        {
            session.Send(new Knock(1));
            session.Send(new Knock(-1));
            session.Step(1);
            foreach (var order in session.Pending<Knock>())
                pending += order.RunsOn;
            ran += session.Snapshot.Ran.Length;
        }
        for (var frame = 0; frame < 10; frame++)
            Frame(); // the most orders pending at once, the delay's, reached: every list grown
        ran = 0;

        AllocationGuard.AssertNone(Frame, times: 100);
        Assert.True(pending > 0);
        Assert.Equal(2 * 101, ran); // every frame's two, the guard's first run among them
    }

    [Fact]
    public void Frames_sending_with_a_callback_and_its_state_allocate_nothing_once_grown()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimWorkerTests.Working(setup, new SimWorkerTests.Control()));
        CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        using var session = new SimSession(sim, inputDelay: 3);
        var counts = new Counts();
        void Frame()
        {
            session.Send(new Knock(1), counts, static (state, outcome) => state.Add(outcome));
            session.Send(new Knock(-1), counts, static (state, outcome) => state.Add(outcome));
            session.Step(1);
        }
        for (var frame = 0; frame < 10; frame++)
            Frame(); // the most callbacks waiting at once, the delay's, reached: every list grown
        counts.Ran = counts.Refused = 0;

        AllocationGuard.AssertNone(Frame, times: 100);
        Assert.Equal((101, 101), (counts.Ran, counts.Refused)); // every frame's two, the guard's first run among them
    }

    [Fact]
    public void Frames_sending_with_a_callback_and_a_struct_state_allocate_nothing_once_grown()
    {
        var sim = new Sim(1, SimCommandsTests.Loaded, SimStart.Empty);
        sim.Add(setup => new SimWorkerTests.Working(setup, new SimWorkerTests.Control()));
        CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        using var session = new SimSession(sim, inputDelay: 3);
        var counts = new Counts();
        Action<Counts, CommandOutcome> count = static (state, outcome) => state.Add(outcome);
        void Frame()
        {
            // A tuple of a reference and a delegate, the shape the Godot kit's SendFor gives: held unboxed.
            session.Send(
                new Knock(1),
                (Counts: counts, Count: count),
                static (s, outcome) => s.Count(s.Counts, outcome)
            );
            session.Step(1);
        }
        for (var frame = 0; frame < 10; frame++)
            Frame(); // every list grown
        counts.Ran = 0;

        AllocationGuard.AssertNone(Frame, times: 100);
        Assert.Equal(101, counts.Ran);
    }

    // What the callbacks counted: a class, the callbacks' one state, given without a capture.
    private sealed class Counts
    {
        public int Ran { get; set; }

        public int Refused { get; set; }

        public void Add(CommandOutcome outcome)
        {
            if (outcome.How == CommandHow.Ran)
                Ran++;
            else
                Refused++;
        }
    }
}
