using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

// Jobs in play allocate no managed byte once their buffers have grown (C# rule X5, decisions 49 and 512): a tick that
// assigns, one that replaces, one that cancels, each through SpawnSystem's slot with its index and events; and reading the
// index. The first ticks make Flecs' tables and grow the index's dictionaries and crews, the world's and the service's.
public partial class AllocationTests
{
    private const int Diggers = 200; // the jobs' cases (decision 512)
    private const int JobSites = 7;

    private static readonly GameData JobsData = LoadJobs();

    private static GameData LoadJobs()
    {
        var load = GameData.Load(
            [("beasts.yaml", AssigningTests.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    private static SimId JobId(long value) => new(value);

    // The site a digger works on at a turn: one of a few, so crews come and go.
    private static SimId JobSite(long unit, int turn) => JobId(1_000 + ((unit + turn) % JobSites));

    // Every digger on a job, replaced, then off it, twice: Flecs' tables made, the index and crews grown to the most.
    private static Sim WarmJobs(Action<Sim>? more = null)
    {
        var sim = new Sim(1, JobsData, SimStart.Empty.Spawn(JobsData.Find<BeastEntry>("digger"), Diggers), threads: 1);
        sim.Add(static setup => new Digging(setup));
        more?.Invoke(sim);
        for (var round = 0; round < 2; round++)
        {
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
            sim.Step();
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 1)));
            sim.Step();
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new Unassign(JobId(unit)));
            sim.Step();
        }
        return sim;
    }

    [Fact]
    public void Ticks_assigning_jobs_allocate_no_managed_byte()
    {
        using var sim = WarmJobs();
        var next = 0;

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++, next++)
                    sim.Send(0, new AssignDigger(JobId(1 + (next % Diggers)), JobSite(next, 0)));
                sim.Step();
            },
            times: 15 // 150 of the 200 diggers, each on a job once
        );

        Assert.Equal(0, managedBytes);
        Assert.False(sim.Assigning.Of(JobId(150)).IsNone);
    }

    [Fact]
    public void Ticks_replacing_jobs_allocate_no_managed_byte()
    {
        using var sim = WarmJobs();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
        sim.Step();
        var turn = 1;

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var unit = 1; unit <= 20; unit++)
                    sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, turn)));
                turn++;
                sim.Step();
            },
            times: 100
        );

        Assert.Equal(0, managedBytes);
        Assert.Equal(
            new JobRef(JobsData.Find<JobEntry>("dig").AsRef, JobSite(1, turn - 1), 1),
            sim.Assigning.Of(JobId(1))
        );
    }

    [Fact]
    public void Ticks_cancelling_jobs_allocate_no_managed_byte()
    {
        using var sim = WarmJobs();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
        sim.Step();
        var next = 1;

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++)
                    sim.Send(0, new Unassign(JobId(next++)));
                sim.Step();
            },
            times: 20
        );

        Assert.Equal(0, managedBytes);
        Assert.True(sim.Assigning.Of(JobId(Diggers)).IsNone);
    }

    [Fact]
    public void Ticks_pausing_jobs_under_a_job_above_and_resuming_them_allocate_no_managed_byte()
    {
        // Decision 513: a rest above each dig, its bits flipped, the dig paused; the rest done in its pass, the dig
        // resuming at the second slot; every tick some starting and some ending.
        using var sim = WarmJobs(static s => s.Add(static setup => new Resting(setup)));
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
        sim.Step();
        for (var round = 0; round < 2; round++)
        {
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new GoRest(JobId(unit), JobSite(unit, 1), 0));
            for (var tick = 0; tick < Resting.Restful; tick++)
                sim.Step(); // every rest done, every dig resumed
        }
        var next = 0;

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++, next++)
                    sim.Send(0, new GoRest(JobId(1 + (next % Diggers)), JobSite(next, 1), 0));
                sim.Step();
            },
            times: 30
        );

        Assert.Equal(0, managedBytes);
        Assert.Equal(1, sim.Assigning.Of(JobId(1)).Layer); // its rest done, its dig active again
        Assert.Equal(0, sim.Assigning.Of(JobId(300 % Diggers)).Layer); // given last: resting
    }

    [Fact]
    public void Reading_the_index_allocates_nothing()
    {
        using var sim = WarmJobs();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
        sim.Step();
        var read = 0;
        var seen = 0;

        AllocationGuard.AssertNone(
            () =>
            {
                read = 1 + (read % Diggers);
                seen += sim.Assigning.Of(JobId(read)).IsNone ? 0 : 1;
                seen += sim.Assigning.On(JobSite(read, 0)).Length;
            },
            times: 1_000
        );

        Assert.True(seen > 1_000);
    }

    [Fact]
    public void Ticks_completing_jobs_from_a_pass_allocate_no_managed_byte()
    {
        // Decision 512: a pass completing a site's crew, read through On, applied at SpawnSystem's second slot.
        var completed = 0;
        using var sim = WarmJobs(s => s.Add(setup => new Finishing(setup, () => completed++)));
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(JobId(unit), JobSite(unit, 0)));
        sim.Step(); // every crew completed in this tick's pass
        var next = 0;
        var before = completed;

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++, next++)
                    sim.Send(0, new AssignDigger(JobId(1 + (next % Diggers)), JobSite(next, 0)));
                sim.Step();
            },
            times: 20
        );

        Assert.Equal(0, managedBytes);
        Assert.Equal(next, completed - before); // each job given was completed on its tick
        Assert.True(sim.Assigning.On(JobSite(0, 0)).IsEmpty);
    }

    // Completes every job on each site in its pass, the crew read through Assigning.On, counting each.
    private sealed class Finishing(Loum.Core.SystemSetup setup, Action counted) : Loum.Core.ISystem
    {
        private readonly Assigning _assigning = setup.Assigning();

        public void Run(in Loum.Core.Tick tick)
        {
            for (var site = 0; site < JobSites; site++)
            {
                foreach (var holder in _assigning.On(JobId(1_000 + site)))
                {
                    _assigning.Complete<DigJob>(holder.Unit);
                    counted();
                }
            }
        }
    }
}
