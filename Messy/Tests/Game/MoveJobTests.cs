using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Game;

namespace Messy.Tests.Game;

/// <summary>
/// A player's move is a job on the task layer (decision 513), <c>jobs.move</c>: <see cref="MoveUnit"/> gives it,
/// replacing the unit's task as the last order wins, and the walk follows it; it completes once its walk ends, and ends
/// cancelled when the walk refuses its order. Under a need it waits: <see cref="NeedLayerTests"/>.
/// </summary>
public sealed class MoveJobTests
{
    // Messy's systems on the need layer's data, its job events watched.
    private static (Sim Sim, NeedLayerTests.Jobs Jobs, MovementTests.Look Look) New() =>
        NeedLayerTests.New(NeedLayerTests.Data);

    private static Ref<JobEntry> Move => NeedLayerTests.Data.Find<JobEntry>("move").AsRef;

    private const int Task = 1;

    [Fact]
    public void A_move_gives_its_unit_a_move_job_which_completes_once_it_arrives()
    {
        var (sim, jobs, look) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");
        var to = NeedLayerTests.Far;

        sim.Send(0, new MoveUnit(walker, to));
        sim.Step();
        var started = jobs.Started.ToArray();
        for (var tick = 0; tick < 200 && jobs.Ended.Count == 0; tick++)
            sim.Step();

        Assert.Equal([new JobStarted(walker, Move, default, Task)], started);
        Assert.Equal([new JobEnded(walker, Move, default, JobEnd.Completed, Task)], jobs.Ended);
        var unit = look.Units().AsValueEnumerable().Single(u => u.Id == walker);
        Assert.Equal((to, to), (unit.At, unit.Walk.Goal)); // arrived when it completed
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_new_move_replaces_the_last_the_last_order_winning()
    {
        var (sim, jobs, _) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Far));
        sim.Step();

        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Near));
        sim.Step();

        Assert.Equal([new JobEnded(walker, Move, default, JobEnd.Replaced, Task)], jobs.Ended);
        Assert.Equal(2, jobs.Started.Count);
    }

    [Fact]
    public void A_move_its_handler_refuses_gives_no_job()
    {
        var (sim, jobs, look) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");

        sim.Send(0, new MoveUnit(walker, new Position(-5_000, 1_000)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.OffMap)], look.Rejected);
        Assert.Empty(jobs.Started);
    }

    [Fact]
    public void A_move_the_walk_refuses_later_ends_its_job_cancelled()
    {
        // Decision 513: given first, the last order, then cancelled as the walk's pass finds the sitter can't walk.
        var (sim, jobs, look) = New();
        using var _ = sim;
        var sitter = NeedLayerTests.Unit(sim, "sitter");

        sim.Send(0, new MoveUnit(sitter, NeedLayerTests.Far));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.NotMobile)], look.Rejected);
        Assert.Equal([new JobStarted(sitter, Move, default, Task)], jobs.Started);
        Assert.Equal([new JobEnded(sitter, Move, default, JobEnd.Cancelled, Task)], jobs.Ended);
    }

    [Fact]
    public void A_move_of_no_living_unit_gives_no_job_and_is_refused()
    {
        var (sim, jobs, look) = New();
        using var _ = sim;

        sim.Send(0, new MoveUnit(default, NeedLayerTests.Far));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)MoveRefusal.NoSuchUnit)], look.Rejected);
        Assert.Empty(jobs.Started);
    }

    [Fact]
    public void Unassigning_a_move_stops_its_unit_where_it_is()
    {
        // Decision 513: the move's walk is the order's; the order cancelled, the unit stops on that tick.
        var (sim, jobs, look) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Far));
        MovementTests.Steps(sim, 20);
        var walking = Unit(look, walker);

        sim.Send(0, new Unassign(walker));
        sim.Step();
        var stopped = Unit(look, walker);
        MovementTests.Steps(sim, 10);

        Assert.NotEqual(walking.At, walking.Walk.Goal); // under way when unassigned
        Assert.Equal(walking.At, stopped.At); // no step on the tick it's unassigned
        Assert.Equal((stopped.At, stopped.At), (stopped.Walk.Goal, Unit(look, walker).At));
        Assert.Equal([new JobEnded(walker, Move, default, JobEnd.Cancelled, Task)], jobs.Ended);
    }

    [Fact]
    public void A_move_unassigned_on_the_tick_it_is_given_never_walks()
    {
        // Its job ended by a later command of the tick: the order is no order, neither given nor rejected.
        var (sim, jobs, look) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");
        sim.Step();
        var standing = Unit(look, walker).At;

        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Far));
        sim.Send(0, new Unassign(walker));
        MovementTests.Steps(sim, 5);

        Assert.Equal((standing, standing), (Unit(look, walker).At, Unit(look, walker).Walk.Goal));
        Assert.Equal([new JobEnded(walker, Move, default, JobEnd.Cancelled, Task)], jobs.Ended);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_new_move_replacing_a_move_takes_over_its_walk_from_the_step_its_on()
    {
        // Not a stop: the last order wins, its walk going on from where the unit is, as an order replacing one always did.
        var (sim, jobs, look) = New();
        using var _ = sim;
        var walker = NeedLayerTests.Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Far));
        MovementTests.Steps(sim, 20);

        var before = Unit(look, walker);
        sim.Send(0, new MoveUnit(walker, NeedLayerTests.Near));
        sim.Step();
        var after = Unit(look, walker);
        for (var tick = 0; tick < 400 && jobs.Ended.Count < 2; tick++)
            sim.Step();

        Assert.NotEqual(before.At, after.At); // its step walked out on the new order's tick: not stood first
        Assert.Equal(NeedLayerTests.Near, Unit(look, walker).At);
        Assert.Equal(JobEnd.Completed, jobs.Ended[^1].How);
    }

    [Fact]
    public void A_unit_spawned_by_a_command_before_its_move_takes_its_move_job_on_that_tick()
    {
        // Decision 513, on decision 507's slot: its spawn asked first, its move job's asks after it, applied in that order.
        var (sim, jobs, look) = New();
        using var _ = sim;
        sim.Add(setup => new Spawner(setup, NeedLayerTests.Data.Find<UnitEntry>("walker")));
        var born = SimUnits.Next(sim);

        sim.Send(0, new SpawnWalker(1));
        sim.Send(0, new MoveUnit(born, NeedLayerTests.Far));
        sim.Step();
        var started = jobs.Started.ToArray();
        for (var tick = 0; tick < 400 && jobs.Ended.Count == 0; tick++)
            sim.Step();

        Assert.Equal([new JobStarted(born, Move, default, Task)], started);
        Assert.Equal([new JobEnded(born, Move, default, JobEnd.Completed, Task)], jobs.Ended);
        Assert.Equal(NeedLayerTests.Far, Unit(look, born).At);
        Assert.Empty(look.Rejected);
    }

    private static (SimId Id, Position At, Walk Walk) Unit(MovementTests.Look look, SimId unit) =>
        look.Units().AsValueEnumerable().Single(u => u.Id == unit);

    /// <summary>A test's command: a walker spawned by its handler.</summary>
    internal readonly record struct SpawnWalker(int Count);

    // Spawns the walkers its command asks for, as a command's handler does (decision 507).
    private sealed class Spawner : ISystem, ICommandHandler<SpawnWalker>
    {
        private readonly SpawnSystem _spawning;
        private readonly Id<UnitEntry> _walker;

        public Spawner(SystemSetup setup, Id<UnitEntry> walker)
        {
            _spawning = setup.SpawnSystem();
            _walker = walker;
            setup.Handle(this);
        }

        public void Handle(in Tick tick, in Command<SpawnWalker> command)
        {
            for (var i = 0; i < command.Value.Count; i++)
                _ = _spawning.Spawn(_walker);
        }

        public void Run(in Tick tick) { }
    }
}
