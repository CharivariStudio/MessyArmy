using Loum.Authoring;
using Loum.Core;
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
}
