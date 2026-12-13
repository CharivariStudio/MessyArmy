using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Game;

namespace Messy.Tests.Game;

/// <summary>
/// Messy's need layer (decision 513), on a need of the tests' own, <c>sleep</c>, that doesn't decay: a unit whose need
/// enters a zone interrupting what it does (an order from <c>exhausted</c>, work or nothing from <c>tired</c>) gets an
/// <see cref="ImproveNeedJob"/> above its task, sent to the test's target, the task paused; a zone that no longer would
/// completes it and the task resumes; a lazy unit leaves its order sooner and a diligent one its work later; a move
/// order under a need waits, resumes and completes. The need's target is the test's until #326's PR 4 picks one.
/// </summary>
public sealed class NeedLayerTests
{
    internal const string Text = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 32, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        map_objects:
          types:
            tree: { traits: {} }
            boulder: { traits: {} }
        footprints:
          types:
            tree: { shapes: [ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ], rows: [ ".....", ".....", "..x..", ".....", "....." ] }
            boulder: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], rows: [ ".....", ".xxx.", ".xxx.", ".xxx.", "....." ] }
        families: { types: { folk: { traits: {} } } }
        factions:
          types:
            band: { is: folk, recruits: { walker: 1, lazy_walker: 1, diligent_walker: 1, sitter: 1 }, traits: {} }
        units:
          traits: { placed: {} }
          types:
            walker: { is: band, traits: { include: [ sleep, thirst ], mobile: { speed: 2.5 } } }
            lazy_walker: { is: band, traits: { include: [ sleep, lazy ], mobile: { speed: 2.5 } } }
            diligent_walker: { is: band, traits: { include: [ sleep, diligent ], mobile: { speed: 2.5 } } }
            sitter: { is: band, traits: {} }
        traits:
          types:
            sleep:
              stats:
                value:
                  start: 100
                  max: 100
                  zones:
                    exhausted: { from: 0, interrupts: order }
                    tired: { from: 30, interrupts: work }
                    rested: { from: 60 }
            thirst:
              stats:
                value:
                  start: 100
                  max: 100
                  zones:
                    parched: { from: 0, interrupts: order }
                    quenched: { from: 50 }
            lazy: { interrupts_at: { sleep: { order: tired } } }
            diligent: { interrupts_at: { sleep: { work: exhausted } } }
        """;

    internal static readonly GameData Data = LoadData();

    private static GameData LoadData()
    {
        var load = MovementTests.LoadText(Text);
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    private static readonly StatKey Sleep = new("sleep", "value");

    /// <summary>A point far from where the units start, the map's centre: 14 tiles each way.</summary>
    internal static readonly Position Far = MessyMap.Centre(2, 2);

    /// <summary>A point a tile or so from where the units start.</summary>
    internal static readonly Position Near = MessyMap.Centre(17, 17);

    /// <summary>Where a need seen to sends its unit: the far corner's other side.</summary>
    internal static readonly Position Spot = MessyMap.Centre(29, 29);

    private static Ref<JobEntry> Improve => Data.Find<JobEntry>("improve_need").AsRef;

    private static Ref<JobEntry> Move => Data.Find<JobEntry>("move").AsRef;

    private static Ref<TraitEntry> SleepNeed => Data.Find<TraitEntry>("sleep").AsRef;

    private const int Need = 0;
    private const int Task = 1;

    // Messy's systems on an open grid of the data's size, a need seen to sent to Spot at the sitter; its job events and
    // what a presenter sees watched.
    internal static (Sim Sim, Jobs Jobs, MovementTests.Look Look) New(GameData data, int threads = 1)
    {
        var sim = SimColumns.NewSplit(
            1,
            data,
            MessyStart.Of(data, new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") }),
            threads,
            rowsPerWorker: 1,
            pathWorkers: threads - 1
        );
        try
        {
            AddSystems(sim);
        }
        catch
        {
            sim.Dispose(); // a test of a refusal: the world freed
            throw;
        }
        Jobs? jobs = null;
        sim.Watch(setup => jobs = new Jobs(setup));
        return (sim, jobs!, MovementTests.Look.On(sim)); // !: Watch ran the factory
    }

    private static void AddSystems(Sim sim) =>
        MessySystems.Add(sim, MovementTests.Map(32, static (_, _) => "grass", MessyTerrains.Of(Data)), needs: Target);

    // The test's seam: every need seen to sent to Spot, its target the unit itself, any id doing.
    private static (SimId Target, Position Spot)? Target(SimId unit, Ref<TraitEntry> need) => (unit, Spot);

    /// <summary>The unit of the template <paramref name="key"/>, the start spawning one of each.</summary>
    internal static SimId Unit(Sim sim, string key)
    {
        foreach (var id in MovementTests.Ids(sim))
        {
            if (SimUnits.TemplateOf(sim, id) == $"units.{key}")
                return id;
        }
        throw new InvalidOperationException($"No unit of units.{key}.");
    }

    private static void Steps(Sim sim, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
    }

    // A need's zone change is seen on the tick after the threshold pass that found it: two ticks after a set.
    private static void SetSleep(Sim sim, SimId unit, int percent)
    {
        SimStats.Set(sim, unit, Sleep, percent * 100);
        Steps(sim, 2);
    }

    private static (SimId Id, Position At, Walk Walk) At(MovementTests.Look look, SimId unit) =>
        look.Units().AsValueEnumerable().Single(u => u.Id == unit);

    [Fact]
    public void A_need_entering_a_zone_that_interrupts_what_the_unit_does_gives_it_a_need_job_sent_to_the_target()
    {
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Step();

        SetSleep(sim, walker, 40); // tired: it does nothing, which tired interrupts as work
        sim.Step(); // the walk sent, given

        Assert.Equal([new JobStarted(walker, Improve, walker, Need)], jobs.Started);
        Assert.Equal(Spot, At(look, walker).Walk.Goal);
    }

    [Fact]
    public void A_zone_that_interrupts_nothing_the_unit_does_gives_no_job()
    {
        var (sim, jobs, _) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Step();

        SetSleep(sim, walker, 40); // tired: its order isn't work

        Assert.Equal([new JobStarted(walker, Move, default, Task)], jobs.Started);
    }

    [Fact]
    public void An_order_paused_under_a_need_resumes_once_the_need_no_longer_interrupts_it_and_walks_on()
    {
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Step();

        SetSleep(sim, walker, 10); // exhausted: its order interrupted
        sim.Step();
        var seeing = (At(look, walker).Walk.Goal, jobs.Started.ToArray());
        Steps(sim, 10);
        SetSleep(sim, walker, 90); // rested: done
        var ended = jobs.Ended.ToArray();
        for (var tick = 0; tick < 400 && jobs.Ended.Count < 2; tick++)
            sim.Step();

        Assert.Equal(Spot, seeing.Goal); // sent to see to it, its order left
        Assert.Equal(
            [new JobStarted(walker, Move, default, Task), new JobStarted(walker, Improve, walker, Need)],
            seeing.Item2
        );
        Assert.Equal([new JobEnded(walker, Improve, walker, JobEnd.Completed, Need)], ended);
        Assert.Equal(new JobEnded(walker, Move, default, JobEnd.Completed, Task), jobs.Ended[1]); // resumed, arrived
        Assert.Equal((Far, Far), (At(look, walker).At, At(look, walker).Walk.Goal));
    }

    [Fact]
    public void A_lazy_unit_leaves_its_order_sooner_and_a_diligent_one_its_work_later()
    {
        // Decision 513: the need's zones say tired interrupts work and exhausted an order; lazy moves the order to
        // tired, diligent the work to exhausted.
        var (sim, jobs, _) = New(Data);
        using var _ = sim;
        var (walker, lazy, diligent) = (Unit(sim, "walker"), Unit(sim, "lazy_walker"), Unit(sim, "diligent_walker"));
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Send(0, new MoveUnit(lazy, Far));
        sim.Step();

        SimStats.Set(sim, walker, Sleep, 4_000);
        SimStats.Set(sim, lazy, Sleep, 4_000);
        SimStats.Set(sim, diligent, Sleep, 4_000); // idle: work
        Steps(sim, 2);
        var tired = jobs.Started.AsValueEnumerable().Where(s => s.Layer == Need).Select(s => s.Unit).ToArray();
        SimStats.Set(sim, diligent, Sleep, 1_000);
        Steps(sim, 2);

        Assert.Equal([lazy], tired); // the walker keeps its order, the diligent one its idling
        Assert.Contains(new JobStarted(diligent, Improve, diligent, Need), jobs.Started); // exhausted: work left
    }

    [Fact]
    public void A_move_ordered_under_a_need_waits_then_walks_once_the_need_is_seen_to()
    {
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Step();
        SetSleep(sim, walker, 10); // exhausted, idle: seeing to it
        sim.Step();

        sim.Send(0, new MoveUnit(walker, Far)); // waits under the need: no walk
        Steps(sim, 3);
        var waiting = At(look, walker).Walk.Goal;
        SetSleep(sim, walker, 90);
        for (var tick = 0; tick < 400 && jobs.Ended.Count < 2; tick++)
            sim.Step();

        Assert.Equal(Spot, waiting); // still going to see to its need
        Assert.Contains(new JobStarted(walker, Move, default, Task), jobs.Started);
        Assert.Equal(
            [
                new JobEnded(walker, Improve, walker, JobEnd.Completed, Need),
                new JobEnded(walker, Move, default, JobEnd.Completed, Task),
            ],
            jobs.Ended
        );
        Assert.Equal(Far, At(look, walker).At);
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void Unassigning_a_move_paused_under_a_need_leaves_the_needs_walk_going()
    {
        // The paused order's walk was left already: its cancel stops nothing, the need's walk taking the unit on.
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Step();
        SetSleep(sim, walker, 10);
        sim.Step(); // the need's walk given

        sim.Send(0, new Unassign(walker));
        Steps(sim, 3);

        Assert.Contains(new JobEnded(walker, Move, default, JobEnd.Cancelled, Task), jobs.Ended);
        Assert.Equal(Spot, At(look, walker).Walk.Goal);
        Assert.NotEqual(At(look, walker).At, At(look, walker).Walk.Goal); // still walking there
    }

    [Fact]
    public void A_move_resumed_and_unassigned_before_its_walk_is_given_stops_where_it_is()
    {
        // Decision 513: the need seen to, the move resumes and its pass sends the unit on, the walk given the tick after;
        // unassigned on that tick, the unit stops before the walk is given, which then isn't.
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Step();
        SetSleep(sim, walker, 10);
        Steps(sim, 3);
        SimStats.Set(sim, walker, Sleep, 9_000);
        for (var tick = 0; tick < 10 && jobs.Ended.Count == 0; tick++)
            sim.Step(); // the need's job completed on the last tick
        sim.Step(); // the move resumed, its walk sent

        sim.Send(0, new Unassign(walker));
        sim.Step();
        var stopped = At(look, walker).At;
        Steps(sim, 5);

        Assert.Equal(
            [
                new JobEnded(walker, Improve, walker, JobEnd.Completed, Need),
                new JobEnded(walker, Move, default, JobEnd.Cancelled, Task),
            ],
            jobs.Ended
        );
        Assert.Equal((stopped, stopped), (At(look, walker).At, At(look, walker).Walk.Goal));
    }

    [Fact]
    public void A_new_move_under_a_need_replaces_the_waiting_one()
    {
        var (sim, jobs, _) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Step();
        SetSleep(sim, walker, 10);
        sim.Step();

        sim.Send(0, new MoveUnit(walker, Near));
        sim.Step();

        Assert.Equal([new JobEnded(walker, Move, default, JobEnd.Replaced, Task)], jobs.Ended);
    }

    [Fact]
    public void Two_needs_interrupting_on_one_tick_give_one_need_job()
    {
        // One need at a time: the second sees the first's job asked that tick, not yet in the index.
        var (sim, jobs, _) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Step();

        SimStats.Set(sim, walker, Sleep, 1_000);
        SimStats.Set(sim, walker, new StatKey("thirst", "value"), 1_000);
        Steps(sim, 3);

        Assert.Equal([new JobStarted(walker, Improve, walker, Need)], jobs.Started);
        Assert.Empty(jobs.Ended);
    }

    [Fact]
    public void A_unit_gone_before_its_need_is_checked_is_passed_over()
    {
        var (sim, jobs, _) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Step();
        SimStats.Set(sim, walker, Sleep, 1_000);
        sim.Step(); // the zone changed, read next tick

        SimUnits.Delete(sim, walker);
        sim.Step();

        Assert.Empty(jobs.Started);
    }

    [Fact]
    public void A_move_resumed_whose_walk_is_refused_ends_cancelled()
    {
        // Its point walled off while it waited under the need: sent on, refused, it went nowhere.
        var (sim, jobs, look) = New(Data);
        using var _ = sim;
        var walker = Unit(sim, "walker");
        sim.Step();
        SetSleep(sim, walker, 10);
        sim.Step();
        sim.Send(0, new MoveUnit(walker, Far)); // waits
        sim.Send(0, SetTerrain.Of(Data, new EntryKey<TerrainEntry>("rock"), 5, 0, 1, 6));
        sim.Send(0, SetTerrain.Of(Data, new EntryKey<TerrainEntry>("rock"), 0, 5, 5, 1));
        Steps(sim, 3);

        SetSleep(sim, walker, 90);
        Steps(sim, 3);

        Assert.Contains(new JobEnded(walker, Move, default, JobEnd.Cancelled, Task), jobs.Ended);
        Assert.DoesNotContain(jobs.Ended, e => e.Kind == Move && e.How == JobEnd.Completed);
        Assert.NotEqual(Far, At(look, walker).At);
    }

    [Fact]
    public void A_run_seeing_to_needs_under_orders_gives_the_same_checksum_at_1_and_4_threads()
    {
        using var one = Played(threads: 1);
        using var four = Played(threads: 4);
        Steps(one, 80);
        Steps(four, 80);

        Assert.Equal(one.Checksum(), four.Checksum());
    }

    [Fact]
    public void Jobs_on_both_layers_carry_on_across_a_load_as_in_the_run_that_saved_them()
    {
        Assert.Empty(SaveKit.Continuation(Data, Played, AddSystems, ticks: 80));
    }

    // Orders, needs seen to above them, a move waiting under one: at `threads`.
    private static Sim Played(int threads)
    {
        var (sim, _, _) = New(Data, threads);
        var (walker, lazy, diligent) = (Unit(sim, "walker"), Unit(sim, "lazy_walker"), Unit(sim, "diligent_walker"));
        sim.Send(0, new MoveUnit(walker, Far));
        sim.Send(0, new MoveUnit(lazy, Near));
        sim.Step();
        SimStats.Set(sim, walker, Sleep, 1_000);
        SimStats.Set(sim, lazy, Sleep, 4_000);
        SimStats.Set(sim, diligent, Sleep, 1_000);
        Steps(sim, 3);
        sim.Send(0, new MoveUnit(diligent, Far));
        Steps(sim, 5);
        SimStats.Set(sim, walker, Sleep, 9_000);
        sim.Step();
        return sim;
    }

    /// <summary>Every job started and ended, in order, as a presenter's watcher reads them.</summary>
    internal sealed class Jobs(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<JobStarted> _started = setup.Events<JobStarted>();
        private readonly WatchReader<JobEnded> _ended = setup.Events<JobEnded>();

        public List<JobStarted> Started { get; } = [];

        public List<JobEnded> Ended { get; } = [];

        public void Watch(in Tick tick)
        {
            Started.AddRange(_started.Read());
            Ended.AddRange(_ended.Read());
        }
    }
}
