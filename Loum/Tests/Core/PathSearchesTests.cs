using Loum.Core;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Core;

/// <summary>
/// Path searches on dedicated workers (decision 415): an answer asked on one tick is there on the tick it's due,
/// whatever the threads and however long a search takes; a tick's answers are kept by unit, then in the order asked;
/// and an answer is the map's own, asked or not. On JPSW's map (decision 433), whose routes are the cheapest, so an
/// answer is checked against the grid behind it; the walk's own tests run both searches.
/// </summary>
public sealed class PathSearchesTests
{
    // Regions of three terrains, 32 tiles a side, and 400 pairs of tiles a route joins.
    private static readonly PathMap Map = PathMaps.Regions(32, 32, [0, 1, 2], rounds: 1, seed: 11, pairs: 400);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static GridMap Grid(int searches) => new(Map.Width, Map.Height, 1, Map.Costs, searches);

    // What the grid itself says for each pair: what every answer must be.
    private static int[] Alone(GridMap grid) =>
        [.. Map.Pairs.AsValueEnumerable().Select(pair => grid.Grid(0).NextWaypoint(pair.From, pair.Goal))];

    // True once a worker has taken a request: held, it keeps it until a delivery waits; not held, it searches it.
    private static bool AWorkerTookOne(PathSearches searches) =>
        SpinWait.SpinUntil(() => searches.Searching > 0 || searches.SearchedByWorkers > 0, Patience);

    // The first tile the answer gives: its first turn's, the goal's on its tile, no tile for no route.
    internal static int First(PathSearches searches, SimId unit, Loum.Core.Map map, int from, int goal)
    {
        Span<MapPoint> turns = stackalloc MapPoint[PathSearches.MostTurns];
        var count = searches.Answer(unit, map, 0, map.Centre(from), map.Centre(goal), turns);
        return count == 0 ? PathGrid.NoTile : map.Tile(turns[0]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, false)]
    [InlineData(3, true)] // each worker holds what it took until the delivery waits for it: never ready when due
    public void An_answer_asked_is_the_grids_own_and_is_there_on_the_tick_its_due(int workers, bool held)
    {
        using var grid = Grid(workers + 1);
        using var searches = new PathSearches(workers);
        if (held)
            searches.HoldWorkers();
        var alone = Alone(grid);

        // 100 requests a tick for 4 ticks, each due 2 ticks after it's asked.
        for (var tick = 1; tick <= 6; tick++)
        {
            searches.Deliver(new Tick(tick));
            for (var i = 0; i < 100 && tick > 2; i++)
            {
                var asked = ((tick - 3) * 100) + i;
                var (from, goal) = Map.Pairs[asked];
                Assert.Equal(alone[asked], First(searches, new SimId(asked + 1), grid, from, goal));
            }
            Assert.Equal(tick > 2 ? 100 : 0, searches.DeliveredTiles(grid).Length);
            for (var i = 0; i < 100 && tick <= 4; i++)
            {
                var asking = ((tick - 1) * 100) + i;
                searches.Ask(tick + 2, new SimId(asking + 1), grid, Map.Pairs[asking].From, Map.Pairs[asking].Goal);
            }
            // Not on to the next tick before a worker has one of these: so the workers do search, on any machine.
            if (workers > 0 && tick == 1)
                Assert.True(AWorkerTookOne(searches), "No worker took a request.");
        }

        Assert.Equal(0, searches.Pending);
        Assert.Equal(workers, searches.Workers);
        if (workers == 0)
            Assert.Equal((0L, 0L), (searches.SearchedByWorkers, searches.Waits)); // every search the sim's thread's
        else
            Assert.True(searches.SearchedByWorkers > 0, "No worker searched.");
        if (held)
            Assert.True(searches.Waits > 0, "No delivery waited for the worker that held a request.");
    }

    [Fact]
    public void A_ticks_answers_are_kept_by_unit_then_in_the_order_asked_whatever_order_the_searches_end_in()
    {
        using var grid = Grid(4);
        using var searches = new PathSearches(3);
        searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        // Units asked out of order, 7 and 3 twice each: 60 requests. The workers hold the first they take until the
        // delivery waits, which by then has searched the others itself: the first asked end last.
        long[] units = [7, 3, 9, 1, 7, 5, 3, 8, 2, 6];
        var expected = new List<(SimId Unit, int From, int Goal, int Next)>();
        for (var i = 0; i < 60; i++)
        {
            var (from, goal) = Map.Pairs[i];
            var unit = new SimId(units[i % units.Length] + (i / units.Length * 10));
            searches.Ask(2, unit, grid, from, goal);
            expected.Add((unit, from, goal, grid.Grid(0).NextWaypoint(from, goal)));
        }
        Assert.True(AWorkerTookOne(searches), "No worker took a request.");

        searches.Deliver(new Tick(2));

        // By unit; a unit's two, in the order it asked them: a stable sort of what was asked.
        var sorted = expected.AsValueEnumerable().OrderBy(static e => e.Unit.Value).ToArray();
        Assert.Equal(sorted, searches.DeliveredTiles(grid));
        Assert.True(searches.SearchedByWorkers > 0 && searches.Waits > 0, "No worker's search was waited for.");
        // The two of unit 7, as asked: places 0 and 4.
        var ofSeven = searches.DeliveredTiles(grid).AsValueEnumerable().Where(static a => a.Unit.Value == 7).ToArray();
        Assert.Equal(
            [(Map.Pairs[0].From, Map.Pairs[0].Goal), (Map.Pairs[4].From, Map.Pairs[4].Goal)],
            [.. ofSeven.AsValueEnumerable().Select(static a => (a.From, a.Goal))]
        );
    }

    [Fact]
    public void A_delivery_waits_for_a_search_a_worker_is_still_running()
    {
        using var grid = Grid(2);
        using var searches = new PathSearches(1);
        searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        var (from, goal) = Map.Pairs[0];
        searches.Ask(2, new SimId(1), grid, from, goal);
        // The worker has it, and holds it: the sim's thread finds nothing left to search itself.
        Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");
        Assert.Equal(0, searches.SearchedByWorkers);

        searches.Deliver(new Tick(2));

        Assert.Equal((1L, 1L), (searches.Waits, searches.SearchedByWorkers));
        Assert.Equal(
            [(new SimId(1), from, goal, grid.Grid(0).NextWaypoint(from, goal))],
            searches.DeliveredTiles(grid)
        );
    }

    [Fact]
    public void A_request_a_worker_holds_for_a_later_tick_is_not_waited_for_before_its_tick()
    {
        using var grid = Grid(2);
        using var searches = new PathSearches(1);
        searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        var (from, goal) = Map.Pairs[0];
        searches.Ask(3, new SimId(1), grid, from, goal);
        Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");

        searches.Deliver(new Tick(2)); // nothing due: the worker's search is another tick's

        Assert.Equal((0L, 0, 1), (searches.Waits, searches.DeliveredTiles(grid).Length, searches.Pending));
        searches.Deliver(new Tick(3));
        Assert.Equal((1L, 1L), (searches.Waits, searches.SearchedByWorkers));
        Assert.Equal(
            [(new SimId(1), from, goal, grid.Grid(0).NextWaypoint(from, goal))],
            searches.DeliveredTiles(grid)
        );
    }

    [Fact]
    public void A_request_never_asked_is_searched_as_its_taken_and_gives_the_same_tile()
    {
        // What a load relies on (decision 415): the answer is the grid's, asked or not.
        using var grid = Grid(1);
        using var searches = new PathSearches(0);
        searches.Deliver(new Tick(1));
        var (from, goal) = Map.Pairs[5];
        searches.Ask(3, new SimId(1), grid, from, goal);
        searches.Deliver(new Tick(2));
        searches.Deliver(new Tick(3));

        Assert.Equal(grid.Grid(0).NextWaypoint(from, goal), First(searches, new SimId(1), grid, from, goal));
        // Another unit, another pair, and the same pair on another grid: none asked, each searched now.
        Assert.Equal(grid.Grid(0).NextWaypoint(from, goal), First(searches, new SimId(2), grid, from, goal));
        var (otherFrom, otherGoal) = Map.Pairs[6];
        Assert.Equal(
            grid.Grid(0).NextWaypoint(otherFrom, otherGoal),
            First(searches, new SimId(1), grid, otherFrom, otherGoal)
        );
        using var walled = new GridMap(Map.Width, Map.Height, 1, new byte[Map.Costs.Length]);
        Assert.Equal(PathGrid.NoTile, First(searches, new SimId(1), walled, from, goal));
    }

    [Fact]
    public void An_answer_carries_the_routes_next_turns_as_the_grid_gives_them_the_most_of_them_at_most()
    {
        // Decision 420's note: asked or not, the turns are the map's; a route of more than MostTurns turns gives
        // the first MostTurns; a room smaller than that takes what fits, and one larger no more than the most.
        using var grid = Grid(1);
        using var searches = new PathSearches(0);
        searches.Deliver(new Tick(1));
        var longest = (From: 0, Goal: 0, Count: 0);
        foreach (var (from, goal) in Map.Pairs)
        {
            var count = grid.Grid(0).NextTurns(from, goal, []);
            if (count > longest.Count)
                longest = (from, goal, count);
        }
        Assert.True(longest.Count > PathSearches.MostTurns, $"{longest.Count} turns at most on the map");
        var (a, b) = Map.Pairs[0];
        searches.Ask(2, new SimId(1), grid, longest.From, longest.Goal);
        searches.Ask(2, new SimId(2), grid, a, b);
        searches.Deliver(new Tick(2));

        var turns = new MapPoint[PathSearches.MostTurns + 4];
        var expected = new int[PathSearches.MostTurns];
        _ = grid.Grid(0).NextTurns(longest.From, longest.Goal, expected);
        var from1 = grid.Centre(longest.From);
        var goal1 = grid.Centre(longest.Goal);
        Assert.Equal(PathSearches.MostTurns, searches.Answer(new SimId(1), grid, 0, from1, goal1, turns));
        int[] tiles = [.. turns[..PathSearches.MostTurns].AsValueEnumerable().Select(grid.Tile)];
        Assert.Equal(expected, tiles);
        Assert.Equal(new MapPoint[4], turns[PathSearches.MostTurns..]); // no more than the most, asked or not
        var few = new MapPoint[3];
        Assert.Equal(PathSearches.MostTurns, searches.Answer(new SimId(1), grid, 0, from1, goal1, few));
        Assert.Equal(turns[..3], few);
        // Unit 2's, and a request never asked: the map's own turns, searched now, with the same room.
        var alone = new MapPoint[PathSearches.MostTurns];
        var ofTwo = new MapPoint[PathSearches.MostTurns + 4];
        var count2 = grid.WayOn(0, grid.Centre(a), grid.Centre(b), alone);
        Assert.Equal(count2, searches.Answer(new SimId(2), grid, 0, grid.Centre(a), grid.Centre(b), ofTwo));
        Assert.Equal(alone, ofTwo[..PathSearches.MostTurns]);
        Assert.Equal(0L, searches.UnaskedAnswers);
        var never = new MapPoint[PathSearches.MostTurns + 4];
        Assert.Equal(count2, searches.Answer(new SimId(3), grid, 0, grid.Centre(a), grid.Centre(b), never));
        Assert.Equal(alone, never[..PathSearches.MostTurns]);
        Assert.Equal(new MapPoint[4], never[PathSearches.MostTurns..]);
        Assert.Equal(1L, searches.UnaskedAnswers);
    }

    [Fact]
    public void The_mosaics_answers_are_its_own_asked_or_not_whichever_thread_searched()
    {
        // Decision 433: the searches know a map, not which search answers it. Each pair asked of the workers, and
        // of the mosaic alone: the same turns.
        using var mosaic = new Mosaic(Map.Width, Map.Height, 1, Map.Costs, searches: 3);
        using var searches = new PathSearches(2);
        searches.Deliver(new Tick(1));
        for (var i = 0; i < Map.Pairs.Length; i++)
            searches.Ask(2, new SimId(i + 1), mosaic, Map.Pairs[i].From, Map.Pairs[i].Goal);
        Assert.True(AWorkerTookOne(searches), "No worker took a request.");
        searches.Deliver(new Tick(2));
        Assert.True(searches.SearchedByWorkers > 0, "No worker searched.");

        using var grid = Grid(1);
        var routes = 0;
        var alone = new MapPoint[PathSearches.MostTurns];
        var asked = new MapPoint[PathSearches.MostTurns];
        for (var i = 0; i < Map.Pairs.Length; i++)
        {
            var from = mosaic.Centre(Map.Pairs[i].From);
            var goal = mosaic.Centre(Map.Pairs[i].Goal);
            var count = mosaic.WayOn(0, from, goal, alone);
            Assert.Equal(grid.Reaches(0, from, goal), count > 0); // a way on exactly where JPSW finds a route
            routes += count > 0 ? 1 : 0;
            Assert.Equal(count, searches.Answer(new SimId(i + 1), mosaic, 0, from, goal, asked));
            Assert.Equal(alone[..count], asked[..count]);
        }
        Assert.Equal(0L, searches.UnaskedAnswers);
        Assert.True(routes > 300, $"{routes} of the pairs have a route.");
    }

    [Fact]
    public void A_request_due_on_a_tick_gone_by_or_for_a_tile_off_its_grid_is_refused()
    {
        using var grid = Grid(1);
        using var searches = new PathSearches(0);
        searches.Deliver(new Tick(5));

        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Ask(5, new SimId(1), grid, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Ask(6, new SimId(1), grid, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Ask(6, new SimId(1), grid, 0, Map.Costs.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Ask(6, new SimId(1), grid, Map.Costs.Length, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Ask(6, new SimId(1), grid, 0, -1));
        Assert.Throws<ArgumentNullException>(() => searches.Ask(6, new SimId(1), null!, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            searches.Ask(6, new SimId(1), grid, 1, grid.Centre(0), grid.Centre(1))
        ); // no such kind
        Assert.Throws<ArgumentNullException>(() => searches.Answer(new SimId(1), null!, 0, default, default, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => searches.Deliver(new Tick(5))); // a tick is delivered once
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathSearches(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathSearches(PathSearches.MostWorkers + 1));
        Assert.Equal(0, searches.Pending);
    }

    [Fact]
    public void A_request_due_on_a_tick_never_delivered_is_dropped_by_the_next_delivery()
    {
        using var grid = Grid(2);
        using var searches = new PathSearches(1);
        searches.Deliver(new Tick(1));
        searches.Ask(2, new SimId(1), grid, Map.Pairs[0].From, Map.Pairs[0].Goal);
        searches.Ask(4, new SimId(2), grid, Map.Pairs[1].From, Map.Pairs[1].Goal);
        searches.Ask(3, new SimId(3), grid, Map.Pairs[2].From, Map.Pairs[2].Goal);

        searches.Deliver(new Tick(3)); // tick 2 skipped: its request goes, and the one due later stays

        Assert.Equal([new SimId(3)], [.. searches.DeliveredTiles(grid).AsValueEnumerable().Select(static a => a.Unit)]);
        Assert.Equal(1, searches.Pending);
        searches.Deliver(new Tick(4));
        Assert.Equal([new SimId(2)], [.. searches.DeliveredTiles(grid).AsValueEnumerable().Select(static a => a.Unit)]);
        Assert.Equal(0, searches.Pending);
    }

    [Fact]
    public void A_request_due_on_a_tick_never_delivered_is_dropped_unsearched()
    {
        // Its grid freed under it, which a sim never does: searched, it would be refused, and counted.
        var grid = Grid(1);
        using var searches = new PathSearches(0);
        searches.Deliver(new Tick(1));
        searches.Ask(2, new SimId(1), grid, Map.Pairs[0].From, Map.Pairs[0].Goal);
        grid.Dispose();

        searches.Deliver(new Tick(3)); // tick 2 skipped

        Assert.Equal((0L, 0, 0), (searches.Failed, searches.DeliveredTiles(grid).Length, searches.Pending));
    }

    [Fact]
    public void A_search_a_worker_began_for_a_tick_never_delivered_is_waited_for_before_its_request_goes()
    {
        using var grid = Grid(2);
        using var searches = new PathSearches(1);
        searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        searches.Ask(2, new SimId(1), grid, Map.Pairs[0].From, Map.Pairs[0].Goal);
        Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");

        searches.Deliver(new Tick(3)); // tick 2 skipped: nobody takes its answer, but a worker is on it

        Assert.Equal((1L, 1L), (searches.Waits, searches.SearchedByWorkers));
        Assert.Equal((0, 0, 0), (searches.DeliveredTiles(grid).Length, searches.Pending, searches.Searching));
    }

    [Fact]
    public void The_workers_are_the_setting_and_with_the_sims_thread_no_more_than_a_grids_searches()
    {
        using var none = new PathSearches(0);
        using var most = new PathSearches(PathSearches.MostWorkers);

        Assert.Equal((0, Loum.Core.Map.MaxSearches - 1), (none.Workers, most.Workers));
        Assert.Equal(PathGrid.MaxSearches, Loum.Core.Map.MaxSearches); // either search's, at once
        Assert.Equal(PathGrid.MaxSide, Loum.Core.Map.MaxSide); // and either's map
        Assert.Equal(PathSearches.MostWorkers, Sim.MostPathWorkers);
    }

    [Fact]
    public void The_workers_start_at_the_first_request_and_stop_when_disposed()
    {
        using var grid = Grid(3);
        var searches = new PathSearches(2);
        searches.Deliver(new Tick(1));
        Assert.Equal((2, 0), (searches.Workers, searches.StartedWorkers)); // a sim nobody walks in makes no thread

        searches.Ask(2, new SimId(1), grid, Map.Pairs[0].From, Map.Pairs[0].Goal);
        Assert.Equal(2, searches.StartedWorkers);

        searches.Dispose();
        searches.Dispose(); // a second does nothing
        Assert.Throws<ObjectDisposedException>(() => searches.Ask(3, new SimId(1), grid, 0, 1));
        Assert.Throws<ObjectDisposedException>(() => searches.Deliver(new Tick(2)));
    }

    [Fact]
    public void Disposed_while_a_worker_holds_a_search_it_stops_only_once_that_search_has_ended_on_its_grid()
    {
        // What a sim's Dispose relies on to free its grids after: no worker is on one once this returns.
        var grid = Grid(2);
        var searches = new PathSearches(1);
        searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        searches.Ask(2, new SimId(1), grid, Map.Pairs[0].From, Map.Pairs[0].Goal);
        Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");

        searches.Dispose();
        grid.Dispose();

        Assert.Equal((1L, 0L), (searches.SearchedByWorkers, searches.Failed)); // searched, on a grid still there
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)] // the worker's, held: thrown on its thread a tick early, told on the tick it's due
    public void What_a_search_throws_comes_out_of_the_delivery_of_the_tick_its_due_on_the_sims_thread(
        int workers,
        bool held
    )
    {
        // A grid freed under its request, which a sim never does: the search is refused on whichever thread ran it.
        var grid = Grid(workers + 1);
        using var other = Grid(1);
        using var searches = new PathSearches(workers);
        if (held)
            searches.HoldWorkers();
        searches.Deliver(new Tick(1));
        grid.Dispose();
        searches.Ask(3, new SimId(1), grid, 0, 1);
        if (held)
        {
            // Let go by a delivery that waits for it, tick 3's own would be: so another request, due on tick 2, is
            // put behind it for the one worker, and tick 2's delivery, searching that one itself, waits for nothing.
            Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");
        }
        searches.Ask(2, new SimId(2), other, 0, 0);

        searches.Deliver(new Tick(2)); // not its tick: nothing is told

        Assert.Equal([new SimId(2)], [.. searches.DeliveredTiles(grid).AsValueEnumerable().Select(static a => a.Unit)]);
        Assert.Equal(LoumStatus.BadGrid, PathGridTests.StatusOf(() => searches.Deliver(new Tick(3))));
        Assert.Equal(1, searches.Failed);
        searches.Deliver(new Tick(4)); // said once
    }

    // A system that takes the sim's path searches and makes a grid, as a game's walk does.
    private sealed class Searching : ISystem
    {
        public Searching(SystemSetup setup)
        {
            Searches = setup.PathSearches();
            Grid = setup.Map(2, 1, 1, [1, 1], Search.Jpsw);
            Assert.Throws<InvalidOperationException>(() => setup.PathSearches()); // one for the sim
        }

        public PathSearches Searches { get; }

        public Loum.Core.Map Grid { get; }

        public void Run(in Tick tick)
        {
            Searches.Deliver(tick);
            Searches.Ask(tick.Number + 1, new SimId(1), Grid, 0, 1);
        }
    }

    private sealed class SearchingToo : ISystem
    {
        public SearchingToo(SystemSetup setup) => setup.PathSearches();

        public void Run(in Tick tick) { }
    }

    private sealed class FailingSearcher : ISystem
    {
        public FailingSearcher(SystemSetup setup)
        {
            Made = setup.PathSearches();
            throw new InvalidOperationException("no");
        }

        public static PathSearches? Made { get; private set; }

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_sims_searches_are_one_systems_have_its_path_workers_whatever_its_threads_and_stop_with_it()
    {
        using var one = new Sim(1, TestSims.Minimal, SimStart.Empty, threads: 1);
        Assert.Equal((Sim.DefaultPathWorkers, 1), (one.PathWorkers, Sim.DefaultPathWorkers)); // at one thread too
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Sim(1, TestSims.Minimal, SimStart.Empty, 1, Sim.DefaultRowsPerWorker, -1)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Sim(1, TestSims.Minimal, SimStart.Empty, 1, Sim.DefaultRowsPerWorker, Sim.MostPathWorkers + 1)
        );
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty, 1, Sim.DefaultRowsPerWorker, pathWorkers: 2);
        Searching? searching = null;
        sim.Add(setup => searching = new Searching(setup));
        var searches = searching!.Searches; // !: Add ran the factory
        Assert.Same(searches, sim.Searches);
        Assert.Equal((2, 3, 2), (searches.Workers, searching.Grid.Searches, sim.PathWorkers));
        // Another system can't take them too: one delivers a tick.
        Assert.Throws<InvalidOperationException>(() => sim.Add(static setup => new SearchingToo(setup)));

        sim.Step();
        sim.Step();
        Assert.Equal(2, searches.StartedWorkers);

        sim.Dispose();

        Assert.Throws<ObjectDisposedException>(() => searches.Ask(9, new SimId(1), searching.Grid, 0, 1));
    }

    [Fact]
    public void A_sim_disposed_while_a_worker_holds_a_search_frees_its_grids_only_once_the_workers_have_stopped()
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty, threads: 2);
        Searching? searching = null;
        sim.Add(setup => searching = new Searching(setup));
        var searches = searching!.Searches; // !: Add ran the factory
        searches.HoldWorkers();
        sim.Step(); // asks, for the next tick
        Assert.True(SpinWait.SpinUntil(() => searches.Searching == 1, Patience), "No worker took it.");

        sim.Dispose();

        // The worker's search ran, and on its grid: freed first, the grid would have refused it.
        Assert.Equal((1L, 0L), (searches.SearchedByWorkers, searches.Failed));
        Assert.Equal(
            LoumStatus.BadGrid,
            PathGridTests.StatusOf(() =>
                searching.Grid.WayOn(0, searching.Grid.Centre(0), searching.Grid.Centre(1), [])
            )
        );
    }

    [Fact]
    public void The_searches_of_a_factory_that_fails_are_stopped_and_the_next_system_can_have_them()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty, threads: 2);

        Assert.Throws<InvalidOperationException>(() => sim.Add(static setup => new FailingSearcher(setup)));

        Assert.Null(sim.Searches);
        using var grid = Grid(1);
        Assert.Throws<ObjectDisposedException>(() => FailingSearcher.Made!.Ask(1, new SimId(1), grid, 0, 1)); // !: the factory ran that far
        sim.Add(static setup => new Searching(setup));
        Assert.NotNull(sim.Searches);
    }
}

/// <summary>
/// A tick's requests and answers allocate nothing (CSharpRules X5, decision 49): asked of the workers, waited for and
/// taken, at one thread and at four, and at four with the workers held, so every tick measured waits for them. The
/// native counts are process-wide, so alone.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class PathSearchesAllocationTests
{
    [Theory]
    [InlineData(0, false, Search.Jpsw)]
    [InlineData(3, false, Search.Jpsw)]
    [InlineData(3, true, Search.Jpsw)] // each worker holds what it took until a delivery waits for it: the ticks do wait
    [InlineData(0, false, Search.Mosaic)]
    [InlineData(3, false, Search.Mosaic)]
    [InlineData(3, true, Search.Mosaic)]
    public void A_tick_that_asks_and_takes_its_answers_allocates_nothing(int workers, bool held, Search search)
    {
        var map = PathMaps.Regions(64, 64, [0, 1, 1, 1, 2], rounds: 0, seed: 5, pairs: 64);
        using Map grid =
            search == Search.Jpsw
                ? new GridMap(map.Width, map.Height, 1, map.Costs, workers + 1)
                : new Mosaic(map.Width, map.Height, 1, map.Costs, workers + 1);
        using var searches = new PathSearches(workers);
        if (held)
            searches.HoldWorkers();
        // What the map itself says for each pair, asked of no worker: what every answer must be.
        var alone = new int[map.Pairs.Length];
        using (var unasked = new PathSearches(0))
        {
            unasked.Deliver(new Tick(1));
            for (var i = 0; i < alone.Length; i++)
            {
                var (from, goal) = map.Pairs[i];
                alone[i] = PathSearchesTests.First(unasked, new SimId(i + 1), grid, from, goal);
            }
        }
        var tick = 0L;
        var wrong = 0;
        var taken = 0;
        // 64 requests a tick, each taken 2 ticks later; the lists grown and the workers started by the warm-up runs.
        void Ticked()
        {
            tick++;
            searches.Deliver(new Tick(tick));
            for (var i = 0; i < map.Pairs.Length && tick > 2; i++)
            {
                var (from, goal) = map.Pairs[i];
                if (PathSearchesTests.First(searches, new SimId(i + 1), grid, from, goal) != alone[i])
                    wrong++;
                taken++;
            }
            for (var i = 0; i < map.Pairs.Length; i++)
                searches.Ask(tick + 2, new SimId(i + 1), grid, map.Pairs[i].From, map.Pairs[i].Goal);
        }
        Ticked();
        Ticked();
        // A worker at work before the measure: held, every one has taken a request and keeps it.
        if (workers > 0)
        {
            Assert.True(
                SpinWait.SpinUntil(
                    () => held ? searches.Searching == workers : searches.SearchedByWorkers > 0,
                    TimeSpan.FromSeconds(60)
                ),
                "The workers didn't take a request."
            );
        }
        var waits = searches.Waits;

        AllocationGuard.AssertNone(Ticked, times: 300);

        Assert.Equal((0, 301 * 64), (wrong, taken));
        // Held, the first of these ticks, the guard's own run before it measures, surely waits for the workers, and
        // of any two after it one does, unless every worker stood still a whole tick: the wait itself was measured.
        if (held)
            Assert.True(searches.Waits - waits > 1, "No measured tick waited for a worker.");
    }
}

/// <summary>
/// A tile named by its place row by row, as the tests' maps give their pairs, turned into the point a search takes
/// (decision 429), and back: its centre, on the first of the map's kinds.
/// </summary>
internal static class TileSearches
{
    /// <summary>The centre of the tile at <paramref name="tile"/>; a point off the map for a place that's no tile's.</summary>
    internal static MapPoint Centre(this Map map, int tile) =>
        tile < 0
            ? new MapPoint(-1, -1)
            : new MapPoint(
                ((tile % map.Width) * Map.PerTile) + (Map.PerTile / 2),
                ((tile / map.Width) * Map.PerTile) + (Map.PerTile / 2)
            );

    /// <summary>The place row by row of the tile <paramref name="point"/> is on.</summary>
    internal static int Tile(this Map map, MapPoint point) =>
        ((point.Y / Map.PerTile) * map.Width) + (point.X / Map.PerTile);

    /// <summary>A request between two tiles' centres, on the map's first kind.</summary>
    internal static void Ask(this PathSearches searches, long due, SimId unit, Map map, int from, int goal) =>
        searches.Ask(
            due,
            unit,
            map,
            0,
            map is null ? default : map.Centre(from),
            map is null ? default : map.Centre(goal)
        );

    /// <summary>This tick's answers by their tiles: each one's unit, its two tiles and the first tile answered, no tile for no route.</summary>
    internal static (SimId Unit, int From, int Goal, int Next)[] DeliveredTiles(this PathSearches searches, Map map) =>
        [
            .. searches
                .Delivered()
                .AsValueEnumerable()
                .Select(a =>
                    (a.Unit, map.Tile(a.From), map.Tile(a.Goal), a.Next is { } next ? map.Tile(next) : PathGrid.NoTile)
                ),
        ];
}
