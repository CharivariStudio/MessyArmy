using System.Diagnostics;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Tests.Authoring;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Presentation;

/// <summary>A knock at the worker tests' system (#402): it counts them, allocating nothing.</summary>
/// <param name="By">How much it counts for: below 0, refused in its tick.</param>
[ConsoleHidden]
[Refusals(typeof(KnockRefusal))]
internal readonly record struct Knock(int By);

/// <summary>Why a <see cref="Knock"/> was rejected.</summary>
internal enum KnockRefusal
{
    /// <summary>Below 0.</summary>
    Negative = 1,
}

/// <summary>
/// A session whose sim runs on a worker (decision 517 as amended, mode B, #402): the worker ticks on its own clock, the
/// presenter's steps take what it published and hand it the frame's orders, never waiting; commands are numbered as
/// they're sent and stamped by the worker, asks answered between its ticks, pause and step orders to it; a fault, a stop
/// and a stuck tick each end cleanly.
/// </summary>
public sealed class SimWorkerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static GameData Data => SimCommandsTests.Loaded; // 20 ticks a second: a tick every 50 ms

    // A session of three walkers on a worker, its clock paused unless said, with the tests' system and Nudging added.
    private static (SimSession Session, Control Control, SimCommandsTests.Nudging Nudging) Worker(
        int inputDelay = 0,
        bool paused = true
    )
    {
        var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), 3), threads: 1);
        var control = new Control();
        SimCommandsTests.Nudging? nudging = null;
        sim.Add(setup => nudging = new SimCommandsTests.Nudging(setup));
        sim.Add(setup => new Working(setup, control));
        var session = new SimSession(sim, inputDelay: inputDelay, thread: SimThread.Worker) { Paused = paused };
        return (session, control, nudging!); // !: Add ran the factory
    }

    // The same game on the caller's thread.
    private static (SimSession Session, Control Control, SimCommandsTests.Nudging Nudging) Caller(int inputDelay = 0)
    {
        var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), 3), threads: 1);
        var control = new Control();
        SimCommandsTests.Nudging? nudging = null;
        sim.Add(setup => nudging = new SimCommandsTests.Nudging(setup));
        sim.Add(setup => new Working(setup, control));
        return (new SimSession(sim, inputDelay: inputDelay), control, nudging!); // !: Add ran the factory
    }

    private static Nudge Nudge(int by) => new(new SimId(4), by, NudgeWay.Right, Data.Find<UnitEntry>("walker").AsRef);

    // A step asking `ticks`, then the worker settled and its snapshot taken.
    private static void StepSettled(SimSession session, int ticks = 1)
    {
        session.Step(ticks);
        session.Settle(Patience);
    }

    // Waits until the worker has carried out every order handed over, without taking anything: the next step takes it.
    private static void UntilCarried(SimSession session) =>
        Assert.True(SpinWait.SpinUntil(session.CarriedAll, Patience), "The worker never carried the orders.");

    // Frames until the worker is held in its tick: a step's orders may wait for the next frame's to reach it.
    private static void UntilHeld(SimSession session, Control control)
    {
        var clock = Stopwatch.StartNew();
        while (!control.Held.Wait(1))
        {
            Assert.True(clock.Elapsed < Patience, "The worker never reached the tick it's held in.");
            session.Step(0);
        }
    }

    private static int[] Items(QueryHandle<int> handle)
    {
        Assert.True(handle.TryGet(out var answer), "The answer isn't ready.");
        return answer.Items.ToArray();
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

    [Fact]
    public void A_worker_session_starts_its_worker_at_the_first_step_and_ends_it_when_disposed()
    {
        var (session, _, _) = Worker();
        var sim = session.Sim;
        var before = session.WorkerThread;

        session.Step(0);
        var thread = session.WorkerThread!; // !: started by the step
        Assert.True(thread.IsAlive);
        session.Dispose();

        Assert.Null(before);
        Assert.Equal(SimThread.Worker, session.Thread);
        Assert.Equal("Loum sim worker", thread.Name);
        Assert.False(thread.IsAlive);
        Assert.True(Disposed(sim));
    }

    [Fact]
    public void Sends_on_a_worker_return_the_numbers_the_caller_s_thread_returns_and_each_rejection_its_own()
    {
        var (caller, _, _) = Caller();
        using var a = caller;
        var (worker, _, _) = Worker();
        using var b = worker;

        long[] numbersA = [a.Send(Nudge(1)), a.Send(Nudge(-1)), a.Send(new Knock(1)), a.Send(new Knock(-1))];
        a.Step(1);
        long[] numbersB = [b.Send(Nudge(1)), b.Send(Nudge(-1)), b.Send(new Knock(1)), b.Send(new Knock(-1))];
        StepSettled(b);

        Assert.Equal([1L, 2, 3, 4], numbersA);
        Assert.Equal(numbersA, numbersB);
        var rejectedA = a.Snapshot.Rejections.ToArray().AsValueEnumerable().Select(r => (r.Sequence, r.Name)).ToArray();
        var rejectedB = b.Snapshot.Rejections.ToArray().AsValueEnumerable().Select(r => (r.Sequence, r.Name)).ToArray();
        Assert.Equal([(2L, "TooFar"), (4L, "Negative")], rejectedA);
        Assert.Equal(rejectedA, rejectedB);
        Assert.True(b.Snapshot.Rejected(4, out KnockRefusal why));
        Assert.Equal(KnockRefusal.Negative, why);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void A_command_sent_before_a_settled_tick_runs_on_the_tick_the_caller_s_thread_runs_it_on(int delay)
    {
        var (caller, _, nudgedA) = Caller(delay);
        using var a = caller;
        var (worker, _, nudgedB) = Worker(delay);
        using var b = worker;

        a.Step(2);
        a.Send(Nudge(3));
        a.Step(delay + 2);
        StepSettled(b, 2);
        b.Send(Nudge(3));
        StepSettled(b, delay + 2);

        Assert.Equal([$"{3 + delay}: unit 4 by 3 Right walker"], nudgedA.Seen);
        Assert.Equal(nudgedA.Seen, nudgedB.Seen);
        Assert.Equal(4 + delay, b.Tick);
    }

    [Fact]
    public void An_ask_is_answered_by_the_next_step_once_the_idle_worker_has_carried_it()
    {
        var (worker, _, _) = Worker();
        using var session = worker;
        StepSettled(session, 2);

        var echo = session.Ask<Echo, int>(new Echo(7, 2));
        var crew = session.CrewOf(new SimId(1));
        var waiting = (echo.Waiting, echo.Ready);
        UntilCarried(session);
        session.Step(0);

        Assert.Equal((true, false), waiting);
        Assert.Equal([7, 7], Items(echo));
        Assert.True(crew.TryGet(out var none) && none.IsEmpty);
        Assert.True(echo.TryGet(out var answer));
        Assert.Equal(2, answer.Tick);
        session.Step(0);
        Assert.False(echo.Ready || echo.Waiting); // let go by the step after, as on the caller's thread
    }

    [Fact]
    public void An_ask_made_while_the_worker_is_held_in_a_tick_waits_and_is_ready_at_the_first_step_after()
    {
        var (worker, control, _) = Worker();
        using var session = worker;
        control.HoldAt = 1;
        session.Step(1);
        UntilHeld(session, control);

        var echo = session.Ask<Echo, int>(new Echo(5, 1));
        session.Send(new Knock(2)); // the frame's orders go on filling while the worker can't take them
        var held = new List<bool>();
        for (var frame = 0; frame < 5; frame++)
        {
            session.Step(0);
            held.Add(echo.Waiting);
        }
        control.Open.Set();
        UntilCarried(session);
        session.Step(0);

        Assert.Equal([true, true, true, true, true], held);
        Assert.Equal([5], Items(echo));
        Assert.True(echo.TryGet(out var answer));
        Assert.Equal(1, answer.Tick); // answered as the tick it waited for left the sim
        StepSettled(session);
        Assert.Equal((2L, 2), (control.Knocked, control.Knocks)); // kept for the tick after the one it waited behind
    }

    [Fact]
    public void A_handler_that_throws_on_the_worker_fails_its_ask_and_the_step_that_takes_it()
    {
        var (worker, _, _) = Worker();
        using var session = worker;
        session.Step(0);

        var failing = session.Ask<Echo, int>(new Echo(1, -1));
        var fine = session.Ask<Echo, int>(new Echo(2, 1));
        UntilCarried(session);
        var thrown = Assert.Throws<InvalidOperationException>(() => session.Step(0));

        Assert.Equal("Echo threw.", thrown.Message);
        Assert.Equal([2], Items(fine));
        Assert.False(failing.Ready);
        Assert.Contains("threw", Assert.Throws<InvalidOperationException>(() => failing.TryGet(out _)).Message);
        session.Step(0); // only that step: the sim is whole
    }

    [Fact]
    public void A_paused_worker_runs_no_tick_however_many_frames_pass_and_still_answers()
    {
        var (worker, _, _) = Worker();
        using var session = worker;
        var answered = 0;

        for (var frame = 0; frame < 20; frame++)
        {
            var echo = session.Ask<Echo, int>(new Echo(frame, 1));
            session.Step(0);
            session.Settle(Patience);
            if (echo.TryGet(out var answer) && answer.Items[0] == frame)
                answered++;
            Thread.Sleep(5);
        }

        Assert.Equal(0, session.Tick);
        Assert.Equal(20, answered);
        Assert.Equal(1f, session.Alpha); // a tick's length past the last tick's due time: the current values
    }

    [Fact]
    public void A_running_worker_ticks_on_its_own_clock_each_snapshot_due_a_whole_number_of_ticks_after_the_last()
    {
        var (worker, _, _) = Worker(paused: false);
        using var session = worker;
        var length = session.TickLength.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        var dues = new List<(long Tick, long Due)>();
        var alphas = new List<float>();
        var clock = Stopwatch.StartNew();

        while (session.Tick < 6 && clock.Elapsed < Patience)
        {
            session.Step(0); // a frame never asks a tick: the worker's clock runs them
            if (dues.Count == 0 || dues[^1].Tick != session.Tick)
                dues.Add((session.Tick, session.Snapshot.Due));
            alphas.Add(session.Alpha);
            Thread.Sleep(3);
        }

        Assert.True(session.Tick >= 6, "The worker's clock ran no tick.");
        for (var i = 2; i < dues.Count; i++) // the first is the session's start, due at no time
        {
            var (tick, due) = dues[i];
            var (before, beforeDue) = dues[i - 1];
            // A tick's length apart a tick, or more where a loaded machine held the worker back and it dropped some.
            Assert.Equal(0, (due - beforeDue) % length);
            Assert.True(due - beforeDue >= (tick - before) * length, $"Ticks {before} and {tick} due too close.");
        }
        Assert.True(alphas.AsValueEnumerable().All(alpha => alpha is >= 0 and <= 1));
        Assert.True(alphas.AsValueEnumerable().Any(alpha => alpha is > 0 and < 1), "No frame fell between two ticks.");
        Assert.True(
            clock.Elapsed >= 5 * session.TickLength,
            $"6 ticks in {clock.Elapsed}: faster than the data's rate."
        );
    }

    [Fact]
    public void A_worker_held_past_several_ticks_runs_five_of_them_and_drops_the_rest()
    {
        var (worker, control, _) = Worker(paused: false);
        using var session = worker;
        var length = session.TickLength.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        control.HoldAt = 3;
        var started = Stopwatch.StartNew();
        while (session.Tick < 2)
        {
            Assert.True(started.Elapsed < Patience, "The worker's clock ran no tick.");
            session.Step(0);
            Thread.Sleep(3);
        }
        var secondDue = session.Snapshot.Due; // the next is due a tick after it
        UntilHeld(session, control);
        Thread.Sleep(20 * session.TickLength); // 20 ticks fall due meanwhile

        control.Open.Set();
        var clock = Stopwatch.StartNew();
        while (session.Tick < 3 + SimWorker.MostWaiting && clock.Elapsed < Patience)
            session.Step(0); // the ticks it catches up on, run at once
        session.Paused = true;
        session.Settle(Patience);

        var ran = session.Tick - 2;
        var dropped = (session.Snapshot.Due - secondDue) / length - ran;
        Assert.True(dropped >= 10, $"{dropped} ticks dropped of the 20 due behind the held one: it caught up on all.");
        Assert.True(ran >= 1 + SimWorker.MostWaiting, $"Only {ran} ticks ran after the hold.");
    }

    [Fact]
    public void A_tick_that_throws_on_the_worker_makes_the_next_step_throw_then_every_step_and_the_session_disposes()
    {
        var (worker, control, _) = Worker();
        var sim = worker.Sim;
        control.ThrowAt = 5;
        worker.Step(9);
        Exception? first = null;
        var clock = Stopwatch.StartNew();
        while (first is null && clock.Elapsed < Patience)
        {
            first = Record.Exception(() => worker.Step(0));
            Thread.Sleep(1);
        }
        var thread = worker.WorkerThread!; // !: started

        var next = Assert.Throws<InvalidOperationException>(() => worker.Step(0));
        Assert.Equal("Tick 5 threw.", first?.Message);
        Assert.Same(first, next.InnerException);
        Assert.Throws<InvalidOperationException>(() => worker.Settle(Patience));
        Assert.True(worker.Tick <= 4, $"Tick {worker.Tick} taken: the tick that threw was published.");
        worker.Dispose();

        Assert.False(thread.IsAlive);
        Assert.True(Disposed(sim));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_session_disposed_while_its_worker_ticks_or_waits_ends_it_and_frees_the_sim(bool paused)
    {
        var (session, _, _) = Worker(paused: paused);
        var sim = session.Sim;
        session.Step(0);
        var thread = session.WorkerThread!; // !: started
        var clock = Stopwatch.StartNew();
        while (!paused && session.Tick < 2 && clock.Elapsed < Patience)
            session.Step(0); // the clock's ticks, the worker going on with them
        Thread.Sleep(30); // a paused worker asleep, a running one past its spin or in its next tick
        session.Step(0);

        session.Dispose();

        Assert.False(thread.IsAlive);
        Assert.True(Disposed(sim));
        Assert.Equal(!paused, session.Snapshot.Time.Elapsed > TimeSpan.Zero);
    }

    [Fact]
    public void A_worker_held_past_the_bound_leaves_the_sim_undisposed_says_so_and_frees_it_once_its_tick_ends()
    {
        var (session, control, _) = Worker();
        var sim = session.Sim;
        control.HoldAt = 1;
        session.StopBound = TimeSpan.FromMilliseconds(200);
        session.Step(1);
        UntilHeld(session, control);
        var thread = session.WorkerThread!; // !: started

        session.Dispose(); // said on the standard error, not thrown
        var heldDisposed = Disposed(sim);
        control.Open.Set();

        Assert.Equal("in tick 1", session.GaveUp);
        Assert.False(heldDisposed);
        Assert.True(thread.Join(Patience), "The worker never ended once its tick did.");
        Assert.True(Disposed(sim)); // freed by the worker, on its own thread
        session.Dispose(); // once is enough
    }

    [Fact]
    public void A_caller_s_session_refuses_a_pause_its_presenter_s_clock_would_make()
    {
        var (caller, _, _) = Caller();
        using var a = caller;

        Assert.Throws<InvalidOperationException>(() => a.Paused = true);
        a.Paused = false; // nothing to do
        Assert.False(a.Paused);
    }

    [Fact]
    public void A_caller_s_session_s_alpha_is_the_current_values()
    {
        var (caller, _, _) = Caller();
        using var a = caller;
        a.Step(1);

        Assert.Equal(1f, a.Alpha);
    }

    [Fact]
    public void A_session_refuses_a_thread_that_is_none_of_SimThread_s() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SimSession(new Sim(1, Data, SimStart.Empty), thread: (SimThread)7)
        );

    [Fact]
    public void Orders_made_in_one_frame_reach_the_worker_as_they_re_made_and_are_answered_by_the_next_step()
    {
        var (worker, control, _) = Worker();
        using var session = worker;
        StepSettled(session, 0);

        var echoes = new List<QueryHandle<int>>();
        for (var order = 1; order <= 5; order++)
        {
            session.Send(new Knock(order));
            echoes.Add(session.Ask<Echo, int>(new Echo(order, 1)));
        }
        Thread.Sleep(200); // a frame or more, nothing handed by the test: the worker took each as it was made
        session.Step(1); // the next frame

        Assert.Equal([1, 2, 3, 4, 5], echoes.AsValueEnumerable().Select(echo => Items(echo)[0]).ToArray());
        session.Settle(Patience);
        Assert.Equal((1L, 15), (control.Knocked, control.Knocks)); // every knock kept and run
    }

    [Theory]
    [InlineData(SimThread.Caller, 0)]
    [InlineData(SimThread.Caller, 3)]
    [InlineData(SimThread.Worker, 0)]
    [InlineData(SimThread.Worker, 3)]
    public async Task The_console_says_a_command_ran_or_why_it_was_refused_by_its_number(SimThread thread, int delay)
    {
        var (session, _, _) = thread == SimThread.Worker ? Worker(delay) : Caller(delay);
        using var owned = session;
        var console = new CommandConsole();
        console.Context.Data = Data;
        var commands = new SimCommands(LoumCommands.Catalogue, session, console);
        console.Add(commands);

        var ran = console.Submit("nudge 4 3 right runner");
        var refused = console.Submit("nudge 4 -1 left walker");
        void Frame(int ticks)
        {
            session.Step(ticks);
            session.Settle(Patience); // nothing to wait for on the caller's thread
            commands.Answer();
        }
        Frame(delay);
        var early = (ran.IsCompleted, refused.IsCompleted);
        Frame(1);

        Assert.Equal((false, false), early);
        Assert.Equal(ConsoleStatus.Done, await ran);
        Assert.Equal(ConsoleStatus.Failed, await refused);
        var lines = new List<ConsoleEntry>();
        console.Log.CopyTo(lines);
        Assert.Contains(lines, line => line.Text == "ran");
        Assert.Contains(lines, line => line.Text == "rejected: TooFar");
    }

    [Theory]
    [InlineData(SimThread.Caller)]
    [InlineData(SimThread.Worker)]
    public void A_step_s_number_counts_the_ticks_asked_and_has_run_once_the_snapshot_shows_them(SimThread thread)
    {
        var (session, _, _) = thread == SimThread.Worker ? Worker() : Caller();
        using var owned = session;

        long[] numbers = [session.Step(0), session.Step(2), session.Step(0), session.Step(3)];
        var atOnce = session.HasRun(numbers[3]); // a worker's step takes its snapshot before asking its ticks
        session.Settle(Patience); // nothing to wait for on the caller's thread

        Assert.Equal([0L, 2, 2, 5], numbers);
        Assert.Equal(thread == SimThread.Caller, atOnce);
        Assert.True(session.HasRun(5));
        Assert.False(session.HasRun(6));
        Assert.Equal(5, session.Tick);
    }

    // A step whose command's callback throws returns nothing, its ticks asked all the same: its number is LastStep.
    [Theory]
    [InlineData(SimThread.Caller)]
    [InlineData(SimThread.Worker)]
    public void A_step_whose_callback_throws_leaves_the_number_it_would_have_returned_in_LastStep(SimThread thread)
    {
        var (session, _, _) = thread == SimThread.Worker ? Worker() : Caller();
        using var owned = session;
        var first = session.Step(2);
        session.Settle(Patience);

        session.Send(new Knock(1), _ => throw new InvalidOperationException("A callback thrown on purpose."));
        if (thread == SimThread.Worker)
        {
            session.Step(1); // the knock's tick, run by the worker and taken by the next step, whose callback throws
            UntilCarried(session);
        }
        _ = Assert.Throws<CommandCallbackException>(() => session.Step(3));
        var last = session.LastStep;
        session.Settle(Patience);

        Assert.Equal(2, first);
        Assert.Equal(thread == SimThread.Worker ? 6 : 5, last);
        Assert.True(session.HasRun(last));
        Assert.Equal(last, session.Step(0));
        session.Dispose(); // as a callback may: the number still read
        Assert.Equal(last, session.LastStep);
    }

    // #415: a step asked in the frame that pauses a worker held in its clock's tick 2. Its 3 ticks run after that one,
    // so the snapshot reaches tick 4, the snapshot's tick then plus 3, before they all have: the step has run at 5 alone.
    // The worker is held again in tick 5, so a frame surely reads tick 4.
    [Fact]
    public void A_step_asked_as_the_pause_finds_the_worker_in_its_clock_s_tick_has_run_once_its_own_ticks_have()
    {
        var (worker, control, _) = Worker(paused: false);
        using var session = worker;
        control.HoldAt = 2;
        control.HoldAgainAt = 5;
        UntilHeld(session, control);

        session.Paused = true;
        var number = session.Step(3);
        var shown = session.Tick; // the clock's tick 2 still running
        control.Open.Set();
        Assert.True(control.HeldAgain.Wait(Patience), "The worker never reached the step's last tick.");
        session.Step(0); // the newest snapshot: tick 4, published before tick 5 began
        var atFour = (session.Tick, session.HasRun(number));
        control.OpenAgain.Set();
        var frames = new List<(long Tick, bool Ran)>();
        var clock = Stopwatch.StartNew();
        do
        {
            Assert.True(clock.Elapsed < Patience, "The worker never ran the step's ticks.");
            session.Step(0);
            frames.Add((session.Tick, session.HasRun(number)));
        } while (!frames[^1].Ran);
        session.Settle(Patience);

        Assert.True(shown <= 1, $"The snapshot showed tick {shown} while the worker was held in tick 2.");
        Assert.Equal((4L, false), atFour); // the tick a target counted from the snapshot's would have answered at
        Assert.All(frames, frame => Assert.Equal(frame.Tick >= 5, frame.Ran));
        Assert.Equal((5L, true), (session.Tick, session.HasRun(number))); // the clock's 2, then the step's 3
    }

    // A restart carried out while a step's ticks are still due drops them with their game: counted run, the new game at
    // its start, so a step waiting on them is answered and the restart tells it apart.
    [Fact]
    public void Ticks_a_restart_drops_with_their_game_count_as_run()
    {
        var (worker, control, _) = Worker();
        using var session = worker;
        control.HoldAt = 1;
        var number = session.Step(3);
        UntilHeld(session, control);

        session.Restart(_ => new Sim(2, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), 3), threads: 1));
        control.Open.Set();
        session.Settle(Patience);

        Assert.Equal(3, number);
        Assert.True(session.HasRun(number));
        Assert.Equal((0L, null), (session.Tick, session.LastRestart)); // the new game, none of the step's ticks run on it
    }

#if LOUM_NAMES && LOUM_EXPLORER
    [Fact]
    public void A_paused_worker_serving_the_Explorer_answers_it()
    {
        var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<UnitEntry>("walker"), 3), threads: 1);
        var port = ExplorerHttp.Open(p => sim.ServeExplorer(p));
        using var session = new SimSession(sim, thread: SimThread.Worker) { Paused = true };
        session.Step(0);

        var body = ExplorerHttp.Get(port, "/entity/units::walker", () => session.Step(0));

        Assert.Contains("walker", body, StringComparison.Ordinal);
        Assert.Equal(0, session.Tick);
    }
#endif

    // What the tests' system does at which tick, and what it saw.
    internal sealed class Control
    {
        private long _knocked;
        private int _knocks;

        public int HoldAt { get; set; } = -1;

        public int ThrowAt { get; set; } = -1;

        public ManualResetEventSlim Held { get; } = new();

        public ManualResetEventSlim Open { get; } = new();

        // A second hold, later in the same run, on gates of its own.
        public int HoldAgainAt { get; set; } = -1;

        public ManualResetEventSlim HeldAgain { get; } = new();

        public ManualResetEventSlim OpenAgain { get; } = new();

        public long Knocked
        {
            get => Volatile.Read(ref _knocked);
            set => Volatile.Write(ref _knocked, value);
        }

        public int Knocks
        {
            get => Volatile.Read(ref _knocks);
            set => Volatile.Write(ref _knocks, value);
        }
    }

    // Holds a tick on a gate, throws in one, counts knocks and echoes questions, as its control says.
    internal sealed class Working : ISystem, ICommandHandler<Knock>, IQueryHandler<Echo, int>
    {
        private readonly Control _control;
        private readonly CommandRejections _rejections;

        public Working(SystemSetup setup, Control control)
        {
            _control = control;
            _rejections = setup.Rejections();
            setup.Handle<Knock>(this);
            setup.Answer<Echo, int>(this);
        }

        public void Run(in Tick tick)
        {
            if (tick.Number == _control.ThrowAt)
                throw new InvalidOperationException($"Tick {tick.Number} threw.");
            if (tick.Number == _control.HoldAgainAt)
            {
                _control.HeldAgain.Set();
                _control.OpenAgain.Wait();
                return;
            }
            if (tick.Number != _control.HoldAt)
                return;
            _control.Held.Set();
            _control.Open.Wait();
        }

        public void Handle(in Tick tick, in Command<Knock> command)
        {
            if (command.Value.By < 0)
            {
                _rejections.Reject(command.Stamp, (int)KnockRefusal.Negative);
                return;
            }
            _control.Knocked = tick.Number;
            _control.Knocks += command.Value.By;
        }

        public void Answer(in Echo query, Answer<int> answer)
        {
            if (query.Times < 0)
                throw new InvalidOperationException("Echo threw.");
            for (var i = 0; i < query.Times; i++)
                answer.Add(query.Value);
        }
    }
}

/// <summary>
/// A worker session's frames and ticks allocate nothing (decision 49, #402): each thread counted on its own, the
/// presenter's sending a command and asking every query each frame, the worker carrying them out and ticking, its clock
/// paused or running (its timed waits giving up between its ticks). The native counts are process-wide, so alone.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SimWorkerAllocationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Steady_frames_and_the_ticks_they_run_allocate_nothing_on_the_presenter_s_thread_nor_the_worker_s(
        bool paused
    )
    {
        var data = SimCommandsTests.Loaded;
        var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("walker"), 200), threads: 1);
        var control = new SimWorkerTests.Control();
        sim.Add(setup => new SimWorkerTests.Working(setup, control));
        CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        using var session = new SimSession(sim, thread: SimThread.Worker) { Paused = paused };
        var templates = session.Snapshot.Templates;
        var id = new SimId(3);
        var waited = 0L;
        var read = 0;
        var (ran, pending) = (0, 0L);
        var outcomes = new long[1]; // the callbacks' count, their one state
        QueryHandle<int> echo = default;
        QueryHandle<CrewMember> crew = default;
        QueryHandle<MadeFrom> entry = default;
        QueryHandle<byte> tiles = default;
        QueryHandle<MapPlacement> placed = default;

        // A frame as a presenter runs it: its step first, which takes what the worker gave and asks a tick of it, then
        // the views reading the snapshot and the last frame's answers, sending and asking again.
        void Frame(int frame)
        {
            // The test waiting for the worker, which no frame does; running, past a tick's length now and then, the clock
            // ticking on its own between frames that ask none.
            waited += Carried(
                session,
                paused ? 0
                    : frame % 10 == 0 ? 60
                    : 2
            );
            session.Step(paused ? 1 : 0);
            if (crew.Ready && entry.Ready && echo.TryGet(out var echoed)) // none before the first frame
                read += echoed.Length;
            _ = tiles.Ready && placed.Ready;
            _ = templates.Current(frame % 200);
            _ = session.Snapshot.Rejections.Length;
            ran += session.Snapshot.Ran.Length; // #407: the orders that ran, and those still to run
            foreach (var order in session.Pending<Knock>())
                pending += order.RunsOn; // read as a view reads it
            // Refused now and then; called back with a state and a static lambda (#407).
            session.Send(new Knock(frame % 3 - 1), outcomes, static (counted, _) => counted[0]++);
            echo = session.Ask<Echo, int>(new Echo(frame, 3));
            crew = session.CrewOf(id);
            entry = session.EntryOf(id);
            tiles = session.TilesOf();
            placed = session.PlacedOf();
        }

        for (var frame = 0; frame < 100; frame++)
            Frame(frame); // every buffer grown, on both threads
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect(); // as Allocated.By: no background collection ends in the window
        var (flecs, own) = (Allocations.Flecs, Allocations.OwnNative);
        var worker = session.WorkerAllocated;
        waited = 0;
        read = 0;
        ran = 0;
        outcomes[0] = 0;
        var presenter = Allocations.ManagedBytes;
        for (var frame = 0; frame < 300; frame++)
            Frame(frame);
        presenter = Allocations.ManagedBytes - presenter - waited;
        _ = Carried(session, 0); // the last frame's tick
        worker = session.WorkerAllocated - worker;

        Assert.Equal(3 * 300, read); // every answer read the frame after its ask
        // Paused, each frame takes the tick the one before asked, which ran its knock or, sent after it, the next does:
        // the window's first tick may run the warm-up's last two knocks, and its last leave one for the frame after.
        Assert.True(paused ? ran is >= 299 and <= 301 : ran > 0, $"{ran} orders ran");
        Assert.Equal((long)ran, outcomes[0]); // each order that ran called back in the step that showed it
        // Paused, a frame takes the tick the one before asked; running, the clock ticked on its own through 3 s.
        Assert.True(paused ? session.Tick == 399 : session.Tick > 20, $"tick {session.Tick}");
        Assert.Equal((0L, 0L, 0L, 0L), (presenter, worker, Allocations.Flecs - flecs, Allocations.OwnNative - own));
    }

    // Sleeps `sleep` ms, the clock running meanwhile, then waits until the worker has carried out every order, taking
    // nothing: what the sleep and the waiting allocated, a thread's first sleep among it.
    private static long Carried(SimSession session, int sleep)
    {
        var before = Allocations.ManagedBytes;
        if (sleep > 0)
            Thread.Sleep(sleep);
        var since = Stopwatch.GetTimestamp();
        var spinner = new SpinWait();
        while (!session.CarriedAll())
        {
            if (Stopwatch.GetElapsedTime(since) > TimeSpan.FromMinutes(1))
                Assert.Fail("The worker never carried the frame's orders.");
            spinner.SpinOnce();
        }
        return Allocations.ManagedBytes - before;
    }
}
