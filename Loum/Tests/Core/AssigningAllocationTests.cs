using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// Jobs in play allocate no managed byte once their buffers have grown (C# rule X5, decisions 49 and 512): a tick that
/// assigns, one that replaces, one that cancels, each through Spawning's slot with its index and events; and reading the
/// index. The first ticks make Flecs' tables and grow the index's dictionaries and crews, the world's and the service's.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class AssigningAllocationTests
{
    private const int Diggers = 200;
    private const int Sites = 7;

    private static readonly GameData Data = Load();

    private static GameData Load()
    {
        var load = GameData.Load(
            [("beasts.yaml", AssigningTests.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    private static SimId Id(long value) => new(value);

    // The site a digger works on at a turn: one of a few, so crews come and go.
    private static SimId Site(long unit, int turn) => Id(1_000 + ((unit + turn) % Sites));

    // Every digger on a job, replaced, then off it, twice: Flecs' tables made, the index and crews grown to the most.
    private static Sim Warm()
    {
        var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), Diggers), threads: 1);
        sim.Add(static setup => new Digging(setup));
        for (var round = 0; round < 2; round++)
        {
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new AssignDigger(Id(unit), Site(unit, 0)));
            sim.Step();
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new AssignDigger(Id(unit), Site(unit, 1)));
            sim.Step();
            for (var unit = 1; unit <= Diggers; unit++)
                sim.Send(0, new Unassign(Id(unit)));
            sim.Step();
        }
        return sim;
    }

    [Fact]
    public void Ticks_assigning_jobs_allocate_no_managed_byte()
    {
        using var sim = Warm();
        var next = 0;

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++, next++)
                    sim.Send(0, new AssignDigger(Id(1 + (next % Diggers)), Site(next, 0)));
                sim.Step();
            },
            times: 15 // 150 of the 200 diggers, each on a job once
        );

        Assert.Equal(0, managedBytes);
        Assert.False(sim.Assigning.Of(Id(150)).IsNone);
    }

    [Fact]
    public void Ticks_replacing_jobs_allocate_no_managed_byte()
    {
        using var sim = Warm();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(Id(unit), Site(unit, 0)));
        sim.Step();
        var turn = 1;

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var unit = 1; unit <= 20; unit++)
                    sim.Send(0, new AssignDigger(Id(unit), Site(unit, turn)));
                turn++;
                sim.Step();
            },
            times: 100
        );

        Assert.Equal(0, managedBytes);
        Assert.Equal(new JobRef(Data.Find<JobEntry>("dig").AsRef, Site(1, turn - 1)), sim.Assigning.Of(Id(1)));
    }

    [Fact]
    public void Ticks_cancelling_jobs_allocate_no_managed_byte()
    {
        using var sim = Warm();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(Id(unit), Site(unit, 0)));
        sim.Step();
        var next = 1;

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                for (var i = 0; i < 10; i++)
                    sim.Send(0, new Unassign(Id(next++)));
                sim.Step();
            },
            times: 20
        );

        Assert.Equal(0, managedBytes);
        Assert.True(sim.Assigning.Of(Id(Diggers)).IsNone);
    }

    [Fact]
    public void Reading_the_index_allocates_nothing()
    {
        using var sim = Warm();
        for (var unit = 1; unit <= Diggers; unit++)
            sim.Send(0, new AssignDigger(Id(unit), Site(unit, 0)));
        sim.Step();
        var read = 0;
        var seen = 0;

        AllocationGuard.AssertNone(
            () =>
            {
                read = 1 + (read % Diggers);
                seen += sim.Assigning.Of(Id(read)).IsNone ? 0 : 1;
                seen += sim.Assigning.On(Site(read, 0)).Length;
            },
            times: 1_000
        );

        Assert.True(seen > 1_000);
    }
}
