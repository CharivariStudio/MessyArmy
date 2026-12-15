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
}
