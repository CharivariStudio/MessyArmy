using Loum.Ecs;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

// Every unit's SimId: a query with no variable, whose loop Flecs serves from its cache.
[Read<Loum.Core.SimId>]
internal readonly partial struct UnitIdsQuery;

/// <summary>
/// What a system does every tick allocates nothing, managed or native (C# rule X5, C++ rule A1,
/// decisions 49 and 51): a generated query's loop with its writes, reads and writes of existing values,
/// nested loops. A failure here is a rule broken, found before any profiler.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public partial class AllocationTests
{
    private static World NewWorld(out Entity hunger, out Entity[] units)
    {
        var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        hunger = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new HungerLimits { Max = 10_000 });
        world.Set(goblin, hunger, new Hunger { Value = 0 });
        world.Set(goblin, new Speed { MilliTilesPerTick = 5 });
        units = new Entity[1_000];
        world.Spawn(goblin, units);
        return world;
    }

    [Fact]
    public void The_guard_sees_a_managed_allocation()
    {
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            AllocationGuard.AssertNone(() => GC.KeepAlive(new int[4]), times: 10) // escapes: never on the stack
        );
        Assert.Contains("managed bytes", error.Message);
        Assert.DoesNotContain(" 0 managed bytes", error.Message);
    }

    [Fact]
    public void The_guard_names_the_step_that_allocated()
    {
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            AllocationGuard.AssertNone(
                10,
                ("quiet", static () => { }),
                ("allocating", static () => GC.KeepAlive(new int[4])) // escapes: never on the stack
            )
        );
        Assert.Contains("allocating (step 2) allocated", error.Message);
        Assert.DoesNotContain("quiet", error.Message);
    }

    [Fact]
    public void A_threads_first_reading_of_its_managed_bytes_counts_none_of_its_own()
    {
        // #235: a thread's first access to the workers' count can make its storage, 32 bytes, when .NET doesn't inline
        // Allocations' thread statics, which hangs on how many thread-static types took a slot before it: a reading
        // taken before that would count them. A fresh thread has none yet. Only a suite's order that leaves the slot
        // out of line can catch the old order (2 full Loum.Tests runs of 9 did here, none alone): a pass alone proves
        // nothing, and a failure is always this bug, never noise.
        var counted = -1L;
        var reader = new Thread(() =>
        {
            var before = Allocations.ManagedBytes;
            counted = Allocations.ManagedBytes - before;
        });
        reader.Start();
        reader.Join();

        Assert.Equal(0, counted);
    }

    [Fact]
    public void The_guard_sees_a_Flecs_allocation()
    {
        using var world = new World();
        Loum.Tests.LoumComponents.Register(world);

        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            AllocationGuard.AssertNone(() => world.CreateEntity(), times: 10_000)
        );
        Assert.Contains("Flecs allocations", error.Message);
        Assert.DoesNotContain(" 0 Flecs allocations", error.Message);
    }

    [Fact]
    public void The_guard_sees_an_allocation_of_our_own_cpp()
    {
        using var world = NewWorld(out var hunger, out _);

        // A query records what it uses in a std::map (QueryUses): an allocation of ours, not Flecs'.
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() =>
            AllocationGuard.AssertNone(() => FoodQuery.Build(world, hunger).Dispose(), times: 10)
        );
        Assert.Contains("loum_native allocations", error.Message);
        Assert.DoesNotContain(" 0 loum_native allocations", error.Message);
    }

    // A real system: each tick, every hunger grows by its stream's roll.
    private sealed class GrowingHunger(Loum.Core.SystemSetup setup) : Loum.Core.ISystem
    {
        private readonly NeedsQuery _needs = NeedsQuery.Build(setup.World);

        public void Run(in Loum.Core.Tick tick)
        {
            foreach (var chunk in _needs.Chunks)
            {
                foreach (ref var hunger in chunk.Hunger)
                    hunger.Value += setup.Random.Next(3);
            }
        }
    }

    [Fact]
    public void A_sim_step_allocates_nothing()
    {
        using var sim = Loum.Tests.Core.TestSims.New(9);
        var world = sim.World;
        var hunger = world.CreateEntity();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new HungerLimits { Max = 10_000 });
        world.Set(goblin, hunger, new Hunger());
        world.Spawn(goblin, new Entity[1_000]);
        sim.Add(setup => new GrowingHunger(setup));

        AllocationGuard.AssertNone(sim.Step, times: 200);
    }

    [Fact]
    public void A_sim_step_with_stats_allocates_nothing()
    {
        // Two stats a unit, one decaying, one still: the stats system's quiet pass and the decay.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker:
                  is: orc
                  traits:
                    vitals:
                      stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } }
                      calm: { start: 50, max: 100 }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("walker"), 1_000)
        );
        sim.Step(); // the first tick computes every unit: not every tick's work

        AllocationGuard.AssertNone(sim.Step, times: 200);
    }

#if LOUM_NAMES && LOUM_EXPLORER
    [Fact]
    public void A_served_sim_step_allocates_nothing_once_flecs_statistics_have_their_windows()
    {
        // Decision 358: while serving, Flecs' statistics run around each tick. Their windows are
        // made in the first second; a tick after that, a window's turn included, allocates nothing.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker:
                  is: orc
                  traits:
                    vitals:
                      stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("walker"), 1_000)
        );
        _ = ExplorerHttp.Open(p => sim.ServeExplorer(p));
        var warm = System.Diagnostics.Stopwatch.StartNew();
        while (warm.Elapsed < TimeSpan.FromSeconds(1.2))
            sim.Step(); // past the first second: every window made

        AllocationGuard.AssertNone(
            () =>
            {
                sim.Step();
                Thread.Sleep(4); // a second and more of ticks: a window turns
            },
            times: 300
        );
    }
#endif

    [Fact]
    public void A_search_of_a_path_grid_allocates_nothing()
    {
        // Decision 420: what a walker asks each time it reaches a waypoint, and the whole route into a span the
        // caller holds, on terrain changing tile by tile, where a search touches the most tiles; with and without
        // a route. Everything a search writes was reserved when the grid was made (CppRules A1).
        var map = PathMaps.Regions(64, 64, [0, 1, 1, 1, 2], rounds: 0, seed: 5, pairs: 64);
        using var grid = new Loum.Core.PathGrid(map.Width, map.Height, map.Costs);
        // And a pair that surely has no route: to a tile nothing crosses.
        (int, int)[] pairs = [.. map.Pairs, (map.Pairs[0].From, Array.IndexOf(map.Costs, (byte)0))];
        var tiles = new int[map.Costs.Length];
        var routes = 0;
        var none = 0;
        var disagreed = 0;
        var searched = 0;

        AllocationGuard.AssertNone(
            () =>
            {
                var (from, goal) = pairs[searched++ % pairs.Length];
                var next = grid.NextWaypoint(from, goal);
                var count = grid.Route(from, goal, tiles, out _);
                if (count == 0 && next == Loum.Core.PathGrid.NoTile)
                    none++;
                else if (count > 0 && next == (count > 1 ? tiles[1] : goal))
                    routes++;
                else
                    disagreed++;
            },
            times: 650
        );

        Assert.True(routes > 300 && none >= 10, $"{routes} routes, {none} pairs with none");
        Assert.Equal(0, disagreed); // the waypoint is the route's second tile, or neither is there
    }

    [Fact]
    public void A_search_of_a_mosaic_allocates_nothing()
    {
        // Decisions 427 and 429: what a walker asks each time it reaches a waypoint, the whole route into a span
        // the caller holds, and what it reaches, on terrain changing tile by tile, where a piece has the most
        // portals; with and without a route. Each search's state was reserved when the mosaic was made, sized to a
        // storage tile and the portals (CppRules A1): the search, each leg and what it remembers write only that,
        // and the wrapper's pool of states, each with room for a route's points (#228).
        var map = PathMaps.Regions(64, 64, [0, 1, 1, 1, 2], rounds: 0, seed: 5, pairs: 64);
        using var mosaic = new Loum.Core.Mosaic(map.Width, map.Height, 1, map.Costs);
        // And a pair that surely has no route: to a tile nothing crosses.
        (int, int)[] pairs = [.. map.Pairs, (map.Pairs[0].From, Array.IndexOf(map.Costs, (byte)0))];
        var turns = new Loum.Core.MapPoint[Loum.Core.PathSearches.MostTurns];
        var points = new Loum.Core.MapPoint[64];
        var routes = 0;
        var none = 0;
        var disagreed = 0;
        var searched = 0;
        Loum.Core.MapPoint Centre(int tile) =>
            new(((tile % map.Width) * 1_000) + 500, ((tile / map.Width) * 1_000) + 500);

        AllocationGuard.AssertNone(
            () =>
            {
                var (from, goal) = pairs[searched++ % pairs.Length];
                var given = mosaic.WayOn(0, Centre(from), Centre(goal), turns);
                var count = mosaic.Route(0, Centre(from), Centre(goal), points, out _);
                var reaches = mosaic.Reaches(0, Centre(from), Centre(goal));
                if (given == 0 && count == 0 && !reaches)
                    none++;
                else if (given > 0 && count >= given && reaches && turns[0] == points[0])
                    routes++;
                else
                    disagreed++;
            },
            times: 650
        );

        Assert.True(routes > 300 && none >= 10, $"{routes} routes, {none} pairs with none");
        Assert.Equal(0, disagreed); // the way on is the route's start, or neither is there
    }

    [Fact]
    public void A_whole_route_into_room_for_more_than_64_turns_and_the_callers_numbers_allocates_nothing()
    {
        // #381: the debug view's ChainOf asks whole routes again and again into room grown to the longest; past 64
        // turns, the search's numbers can't go on the stack, so they go in the caller's.
        var map = PathMaps.Regions(64, 64, [0, 1, 1, 1, 2], rounds: 0, seed: 5, pairs: 64);
        using var mosaic = new Loum.Core.Mosaic(map.Width, map.Height, 1, map.Costs);
        var points = new Loum.Core.MapPoint[256];
        var numbers = new int[(points.Length * 2) + 1];
        var routes = 0;
        var searched = 0;
        Loum.Core.MapPoint Centre(int tile) =>
            new(((tile % map.Width) * 1_000) + 500, ((tile / map.Width) * 1_000) + 500);

        AllocationGuard.AssertNone(
            () =>
            {
                var (from, goal) = map.Pairs[searched++ % map.Pairs.Length];
                routes += mosaic.Route(0, Centre(from), Centre(goal), points, numbers, out _) > 0 ? 1 : 0;
            },
            times: 200
        );

        Assert.True(routes > 100, $"{routes} routes");
    }

    [Fact]
    public void A_tick_searching_300_long_routes_on_the_sims_thread_allocates_nothing()
    {
        // #196: with no path worker, the sim's thread searches every route itself when its answer is due, 300 a tick
        // on the routes benchmark's 512 by 512 Mosaic map (RouteDraws), its pairs drawn as the benchmark draws its own:
        // at least 16 tiles apart and joined by a route, here the Mosaic's. BenchmarkDotNet read 400 to 730 B/op there,
        // counting the whole process over ops of about 100 ms; a tick here, read on the sim's thread alone, allocates
        // nothing.
        const int Asks = 300;
        var side = Loum.Benchmarks.RouteDraws.Side;
        var costs = Loum.Benchmarks.RouteDraws.Costs(Loum.Benchmarks.RouteDraws.Seed, side, out var random);
        using var mosaic = new Loum.Core.Mosaic(side, side, 1, costs);
        Loum.Core.MapPoint Centre(int tile) => new(((tile % side) * 1_000) + 500, ((tile / side) * 1_000) + 500);
        var pairs = new (Loum.Core.MapPoint From, Loum.Core.MapPoint Goal)[Asks * 2]; // a tick's asks, then the next's
        for (var made = 0; made < pairs.Length; )
        {
            int from = random.Next(costs.Length),
                goal = random.Next(costs.Length);
            var far = Math.Max(Math.Abs((from % side) - (goal % side)), Math.Abs((from / side) - (goal / side)));
            if (far >= 16 && costs[from] != 0 && costs[goal] != 0 && mosaic.Reaches(0, Centre(from), Centre(goal)))
                pairs[made++] = (Centre(from), Centre(goal));
        }
        using var searches = new Loum.Core.PathSearches(0);
        var turns = new Loum.Core.MapPoint[Loum.Core.PathSearches.MostTurns];
        var tick = 0L;
        var routes = 0;
        // The pair unit `i` asks on `asked`: the two halves in turn, so each tick's routes are other than the last's.
        (Loum.Core.MapPoint From, Loum.Core.MapPoint Goal) Pair(long asked, int i) => pairs[((asked % 2) * Asks) + i];
        // A tick: the last tick's asks answered, searched now on this thread, and as many asked for the next.
        void Ticked()
        {
            tick++;
            searches.Deliver(new Loum.Core.Tick(tick));
            for (var i = 0; i < Asks && tick > 1; i++)
            {
                var (from, goal) = Pair(tick - 1, i);
                routes += searches.Answer(new Loum.Core.SimId(i + 1), mosaic, 0, from, goal, turns) > 0 ? 1 : 0;
            }
            for (var i = 0; i < Asks; i++)
            {
                var (from, goal) = Pair(tick, i);
                searches.Ask(tick + 1, new Loum.Core.SimId(i + 1), mosaic, 0, from, goal);
            }
        }
        Ticked();
        Ticked(); // the requests' room grown to 300, every answer's too

        AllocationGuard.AssertNone(Ticked, times: 6);

        Assert.Equal(Asks * 8, routes); // every route of the 8 ticks with answers found
        Assert.Equal(0, searches.UnaskedAnswers); // each searched as Deliver's, on this thread, none as Answer's
    }

    [Theory]
    [InlineData(0, Loum.Core.Search.Mosaic)]
    [InlineData(3, Loum.Core.Search.Mosaic)]
    [InlineData(3, Loum.Core.Search.Mosaic, true)] // two route kinds of one kind of movement, an edit's costs collapsed
    [InlineData(0, Loum.Core.Search.Jpsw)]
    [InlineData(3, Loum.Core.Search.Jpsw)]
    public void Ticks_after_an_edit_allocate_nothing_and_no_check_of_the_edit_runs_unless_the_sim_asked(
        int workers,
        Loum.Core.Search search,
        bool shared = false
    )
    {
        // Decisions 430 and 432. An edit rebuilds tables, and allocates as it does: once, never a tick's work. The
        // ticks after it are what ticks were: each search on a state the edit made to fit the tables it left, and
        // behind them nothing. No check of the edit is queued, and no fresh build runs on a path worker, which the
        // native count would show, a mosaic made anew allocating its tables: the Dev check is off unless the sim
        // turns it on, which a release build has no way to (PathSearchesTests has it on).
        var map = PathMaps.Regions(64, 64, [0, 1, 1, 1, 2], rounds: 0, seed: 5, pairs: 64);
        // Shared: a map of one kind of movement and two route kinds, a point and a body (#228), whose edits each route
        // kind's costs hand on once, in a list of its own grown at the first edit and reused after.
        using Loum.Core.Map routes = (search, shared) switch
        {
            (Loum.Core.Search.Mosaic, true) => new Loum.Core.Mosaic(
                map.Width,
                map.Height,
                1,
                map.Costs,
                [0, 0],
                workers + 1,
                new Loum.Core.MapGround(5, [], [0, 300]),
                [],
                []
            ),
            (Loum.Core.Search.Mosaic, _) => new Loum.Core.Mosaic(map.Width, map.Height, 1, map.Costs, workers + 1),
            _ => new Loum.Core.GridMap(map.Width, map.Height, 1, map.Costs, workers + 1),
        };
        // Each route kind's rectangle of `one`, a route kind's after another's.
        byte[] Each(byte[] one) => [.. one, .. shared ? one : []];
        using var searches = new Loum.Core.PathSearches(workers);
        var turns = new Loum.Core.MapPoint[Loum.Core.PathSearches.MostTurns];
        var tick = 0L;
        var answered = 0;
        Loum.Core.MapPoint Centre(int tile) =>
            new(((tile % map.Width) * 1_000) + 500, ((tile / map.Width) * 1_000) + 500);
        // 64 requests a tick, each taken 2 ticks later, as a walk asks and takes.
        void Ticked()
        {
            tick++;
            searches.Deliver(new Loum.Core.Tick(tick));
            for (var i = 0; i < map.Pairs.Length && tick > 2; i++)
            {
                var (from, goal) = map.Pairs[i];
                answered +=
                    searches.Answer(
                        new Loum.Core.SimId(i + 1),
                        routes,
                        i % routes.Kinds,
                        Centre(from),
                        Centre(goal),
                        turns
                    ) > 0
                        ? 1
                        : 0;
            }
            for (var i = 0; i < map.Pairs.Length; i++)
            {
                var (from, goal) = map.Pairs[i];
                searches.Ask(
                    tick + 2,
                    new Loum.Core.SimId(i + 1),
                    routes,
                    i % routes.Kinds,
                    Centre(from),
                    Centre(goal)
                );
            }
        }
        Ticked();
        Ticked();
        Ticked();
        // Two edits with requests in flight: a wall across the middle, which changes the nodes there are, then a
        // block of the dearest terrain.
        searches.Edit(routes, 4, 30, 56, 1, Each(new byte[56]));
        Ticked();
        var dear = new byte[10 * 10];
        Array.Fill(dear, (byte)2);
        searches.Edit(routes, 20, 40, 10, 10, Each(dear));
        Ticked();
        Ticked();
        var before = answered;

        AllocationGuard.AssertNone(Ticked, times: 300);

        Assert.True(answered - before > 300 * 30, $"{answered - before} answers with a route in 301 ticks.");
        Assert.Equal((2L, 0L), (searches.Edits, searches.UnaskedAnswers));
        Assert.Equal(workers, searches.StartedWorkers);
#if LOUM_NAMES
        Assert.Equal(0L, searches.Checked); // a release build has no check to count
#endif
    }

    [Fact]
    public void A_system_timing_its_parts_allocates_nothing()
    {
        // Decision 371: Profile.Zone times a system's parts in the Profile build (its locations made
        // the first time each runs) and is nothing in every other build.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker: { is: orc, traits: { vitals: { stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } } } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("walker"), 100)
        );
        var zoned = new Zoned();
        sim.Add(_ => zoned);
        sim.Step();

        AllocationGuard.AssertNone(sim.Step, times: 200);
        Assert.Equal(202 * 3, zoned.Parts); // every part ran, each tick
    }

    private sealed class Zoned : Loum.Core.ISystem
    {
        public long Parts { get; private set; }

        public void Run(in Loum.Core.Tick tick)
        {
            using (Loum.Core.Profile.Zone())
                Parts++;
            using (Loum.Core.Profile.Zone())
            {
                using var inner = Loum.Core.Profile.Zone(); // nested in the one above
                Parts += 2;
            }
        }
    }

    [Fact]
    public void A_sim_step_with_gauges_allocates_nothing()
    {
        // A gauge over a decaying stat, the threshold pass on every unit, and a reader of its events.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000)
        );
        sim.Add(setup => new ZoneReader(setup));
        for (var tick = 0; tick < 235; tick++)
            sim.Step(); // the first tick places every unit, growing the events once: not every tick's work

        // calm loses 5 a tick: on tick 241 every sage leaves serene, 1 000 changes published and read.
        AllocationGuard.AssertNone(sim.Step, times: 10);
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)] // what each worker published merged first (decision 183), its allocations counted too (decision 188)
    public void A_tick_sorting_every_units_zone_change_by_SimId_allocates_nothing(int threads, int rowsPerWorker)
    {
        // Decision 402: rows out of order, so the scan finds them so and the pass sorts what it published.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        ZoneReader? reader = null;
        sim.Add(setup => reader = new ZoneReader(setup));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        var doomed = new List<Entity>();
        foreach (var chunk in units)
        {
            var entities = chunk.Entities;
            for (var i = 0; i < entities.Length; i += 2)
                doomed.Add(entities[i]);
        }
        foreach (var unit in doomed)
            sim.World.Delete(unit); // half of them: a row in two filled from the end
        for (var tick = 0; tick < 235; tick++)
            sim.Step(); // the first tick places every unit, growing the events and the sort's own once

        var outOfOrder = false;
        var last = default(Loum.Core.SimId);
        foreach (var chunk in units)
        {
            foreach (var id in chunk.Field<Loum.Core.SimId>(0))
            {
                outOfOrder |= id < last;
                last = id;
            }
        }
        Assert.True(outOfOrder, "The rows are in SimId order: no sort to measure.");

        // Tick 241 is one of these: all 500 leave serene.
        var seen = reader!.Seen; // !: Add ran the factory
        var sorts = sim.EventSorts.Sorts;
        AllocationGuard.AssertNone(sim.Step, times: 10);
        Assert.True(reader.Seen >= seen + 500, $"Only {reader.Seen - seen} changes: none of the ticks sorted much.");
        Assert.True(sim.EventSorts.Sorts > sorts, "The reader's reads sorted nothing."); // decision 405
    }

    // Decision 405: 16 units, every one changing zone on one tick, `hook` answering it or not.
    private static (Loum.Core.Sim Sim, Loum.Authoring.GameData Data) Hooked(string hook, int threads, int rowsPerWorker)
    {
        var data = Loum.Tests.Core.TestSims.Load(
            $$"""
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ] } } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, pride ], {{hook}} } }
            traits:
              types:
                morale: { stats: { value: { start: 50, max: 100000 } } }
                pride: { stats: { value: { start: 50, max: 100000 } } }
                calm: { stats: { value: { start: 70, max: 100, zones: { tense: { from: 0 }, serene: { from: 60 } } } } }
            """
        );
        var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 16),
            threads,
            rowsPerWorker
        );
        return (sim, data);
    }

    // Half of them deleted: a row in two filled from the end, so rows are out of SimId order.
    private static void DeleteHalf(Loum.Core.Sim sim)
    {
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        var doomed = new List<Entity>();
        foreach (var chunk in units)
        {
            var entities = chunk.Entities;
            for (var i = 0; i < entities.Length; i += 2)
                doomed.Add(entities[i]);
        }
        foreach (var unit in doomed)
            sim.World.Delete(unit);
    }

    // Moves every unit across calm's bound, so a Step publishes all of them.
    private static void Flip(Query values)
    {
        foreach (var chunk in values)
        {
            foreach (ref var value in chunk.Ints<Loum.Ecs.StatValue>(0))
                value = value >= 6_000 ? 1_000 : 9_000;
        }
    }

    [Theory]
    [InlineData(
        "on_enter_tense: [ add: { stat: pride.value, amount: 1 } ], on_enter_serene: [ add: { stat: pride.value, amount: 1 } ]",
        1,
        16_384
    )]
    [InlineData(
        "on_enter_tense: [ add: { stat: pride.value, amount: 1 } ], on_enter_serene: [ add: { stat: pride.value, amount: 1 } ]",
        4,
        1
    )]
    [InlineData(
        "on_enter_tense: [ add: { stat: morale.value, amount: 1, scope: faction } ], on_enter_serene: [ add: { stat: morale.value, amount: 1, scope: faction } ]",
        1,
        16_384
    )]
    [InlineData(
        "on_enter_tense: [ add: { stat: morale.value, amount: 1, scope: faction } ], on_enter_serene: [ add: { stat: morale.value, amount: 1, scope: faction } ]",
        4,
        1
    )]
    public void A_tick_of_hooks_answering_zone_changes_allocates_nothing_past_the_first_sort(
        string hook,
        int threads,
        int rowsPerWorker
    )
    {
        var (sim, data) = Hooked(hook, threads, rowsPerWorker);
        using (sim)
        {
            DeleteHalf(sim);
            using var values = sim
                .World.Query()
                .With<Loum.Ecs.StatValue>(
                    sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("calm", "value"))),
                    Access.ReadWrite
                )
                .Build();
            sim.Step(); // placed: the only sort's buffer its hook grows, the shared one's
            var sorts = sim.EventSorts.Sorts;
            AllocationGuard.AssertNone(
                () =>
                {
                    Flip(values);
                    sim.Step();
                },
                times: 10
            );
            // Decision 405: a hook aiming at the faction sorts what it keeps; one on the unit, nothing.
            Assert.Equal(hook.Contains("faction", StringComparison.Ordinal), sim.EventSorts.Sorts > sorts);
        }
    }

    [Theory]
    [InlineData(1, 16_384)] // one thread: a first split pass grows the workers' own room, 816 bytes at 4, no sort's
    public void A_tick_with_rows_out_of_order_nobody_answers_allocates_nothing_from_its_first(
        int threads,
        int rowsPerWorker
    )
    {
        // Decision 405's case with no warm-up of its own: a pass only says where it is, so a sim's first
        // tick grows no buffer of the sort's, and a stream's own room is enough for these 8. Another sim
        // runs the same code first, so the JIT's own allocations are counted by neither.
        var (warm, warmData) = Hooked("on_enter_tense: []", threads, rowsPerWorker);
        using (warm)
        {
            DeleteHalf(warm);
            using var warmValues = CalmValues(warm, warmData);
            Flip(warmValues);
            warm.Step();
            Flip(warmValues);
            warm.Step();
        }
        var (sim, data) = Hooked("on_enter_tense: []", threads, rowsPerWorker);
        using (sim)
        {
            DeleteHalf(sim);
            using var values = CalmValues(sim, data);
            Flip(values);
            GC.Collect(); // as the guard does before its first reading (decision 485): no context left to void
            var managed = Allocations.ManagedBytes;

            sim.Step(); // the first: every unit placed, each a zone change
            Flip(values);
            sim.Step(); // and every unit moved

            Assert.Equal(0, Allocations.ManagedBytes - managed);
            Assert.Equal(0, sim.EventSorts.Scans);
        }
    }

    private static Query CalmValues(Loum.Core.Sim sim, Loum.Authoring.GameData data) =>
        sim
            .World.Query()
            .With<Loum.Ecs.StatValue>(
                sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("calm", "value"))),
                Access.ReadWrite
            )
            .Build();

    [Theory]
    [InlineData(1, 16_384, 0)]
    [InlineData(4, 50, 0)] // every pass split over 4 threads (decision 182): their allocations counted too (decision 188)
    [InlineData(1, 16_384, 70)] // 76 traits: two words of bits, the evaluation's path past one word
    [InlineData(4, 50, 70)]
    public void A_tick_where_every_unit_changes_zone_and_grants_allocates_nothing(
        int threads,
        int rowsPerWorker,
        int fillers
    )
    {
        // A famine's tick (decisions 173, 175 and 181): on tick 241 every sage leaves serene, whose
        // grant goes, for tense's: 1 000 marks, own sums and stats computed again. Its `while` stops
        // holding, its grant's trait goes, and the `while` reading that trait follows in a second
        // pass of the same tick (decisions 216 and 223): every unit's bits compared and evaluated,
        // twice. Calm drops below 60 minus 2 that tick too: its threshold's bit flips (decision 217).
        var filler = string.Concat(ValueEnumerable.Range(0, fillers).Select(static i => $"    f{i}: {{}}\n").ToArray());
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute:
                  traits:
                    while:
                      - { when: { has: serene }, grants: { include: [proud] } }
                      - { when: [ { has: proud }, { not: { has: raging } } ], grants: { include: [bold] } }
                      - { when: { stat: calm.value, at_least: 60, margin: 2 }, grants: { include: [bold] } }
            traits:
              types:
                calm:
                  stats:
                    value:
                      start: 0
                      max: 100
                      margin: 2
                      zones:
                        raging: { from: 0 }
                        tense: { from: 40, modifiers: [ { stat: grit.value, flat: -5 } ] }
                        serene: { from: 60, modifiers: [ { stat: grit.value, flat: 5 } ] }
                proud: { modifiers: [ { stat: grit.value, flat: 2 } ] }
                bold: { modifiers: [ { stat: grit.value, flat: 1 } ] }
                grit: { stats: { value: { start: 0, max: 100 } } }
            FILLER
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } } } }
            """.Replace("FILLER", filler, StringComparison.Ordinal)
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        sim.Add(setup => new ZoneReader(setup));
        for (var tick = 0; tick < 235; tick++)
            sim.Step(); // the first tick places every unit, growing the events and buffers once

        AllocationGuard.AssertNone(sim.Step, times: 10);
    }

    [Theory]
    [InlineData(1, 16_384, 0)]
    [InlineData(4, 50, 0)]
    [InlineData(1, 16_384, 70)] // two words of bits: the masked decay lane by lane (decision 305)
    [InlineData(4, 50, 70)]
    public void A_tick_where_every_unit_gains_a_linked_stat_allocates_nothing(
        int threads,
        int rowsPerWorker,
        int fillers
    )
    {
        // Decision 305: every sage's calm flips between serene and tense every 4 ticks, so all 1 000
        // gain berserk at once, its rage started (decision 279), decaying masked by its trait's bit
        // and placed in its zones the tick after with frenzy's grant, then lose it and leave them.
        var filler = string.Concat(ValueEnumerable.Range(0, fillers).Select(static i => $"    f{i}: {{}}\n").ToArray());
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute:
                  traits:
                    while:
                      - { when: { has: tense }, grants: { include: [berserk] } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                grit: { stats: { value: { start: 0, max: 100 } } }
                berserk:
                  stats:
                    rage:
                      start: 100
                      max: 100
                      decay: { amount: 20, every: 1s }
                      zones:
                        spent: { from: 0 }
                        frenzy: { from: 50, modifiers: [ { stat: grit.value, flat: 5 } ] }
            FILLER
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, grit: { stats: { value: { start: 20 } } } } }
            """.Replace("FILLER", filler, StringComparison.Ordinal)
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        var calm = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("calm", "value")));
        var rage = data.GaugeOf(data.Stat(new Loum.Authoring.StatKey("berserk", "rage")));
        RageReader? reader = null;
        sim.Add(setup => reader = new RageReader(setup, rage));
        sim.Add(setup => new Flipper(setup, calm));
        for (var tick = 0; tick < 20; tick++)
            sim.Step(); // gains and losses, growing the events and buffers once
        var (placed, left) = (reader!.Placed, reader.Left); // !: Add ran the factory

        AllocationGuard.AssertNone(sim.Step, times: 10);
        Assert.True(
            reader.Placed - placed >= 1_000 && reader.Left - left >= 1_000,
            "The guarded ticks gained and lost the rage on every unit."
        );
    }

    // Counts the rage's zone changes: placed from none when berserk comes, left to none when it goes.
    private sealed class RageReader(Loum.Core.SystemSetup setup, int gauge) : Loum.Core.ISystem
    {
        private readonly Loum.Core.EventReader<Loum.Core.ZoneChanged> _changes = setup.Events<Loum.Core.ZoneChanged>();

        public int Placed { get; private set; }

        public int Left { get; private set; }

        public void Run(in Loum.Core.Tick tick)
        {
            foreach (var change in _changes.Read())
            {
                if (change.Gauge.Index != gauge)
                    continue;
                if (change.From.IsNone)
                    Placed++;
                if (change.To.IsNone)
                    Left++;
            }
        }
    }

    // Every 4 ticks, every unit's calm set to serene, then to tense: written in its column, as a game's system would.
    private sealed class Flipper(Loum.Core.SystemSetup setup, Entity calm) : Loum.Core.ISystem
    {
        private readonly Query _units = setup.World.Query().With<StatValue>(calm, Access.ReadWrite).Build();

        public void Run(in Loum.Core.Tick tick)
        {
            if (tick.Number % 4 != 0)
                return;
            var to = tick.Number % 8 == 0 ? 7_000 : 4_500;
            foreach (var chunk in _units)
                chunk.Ints<StatValue>(0).Fill(to);
        }
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)] // the averages' sums taken over 4 workers and added (decision 197)
    public void A_tick_where_a_templates_average_changes_zone_allocates_nothing(int threads, int rowsPerWorker)
    {
        // orc averages calm (decision 310), and its unit type with it: every tick its units' values
        // are summed, added on the sim's thread, averaged level by level and written to their
        // companions; on tick 61 it leaves serene, its trait and event with it, read by a system.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: { while: [ { when: { has: serene, scope: faction }, grants: { include: [focus] } } ] }, shared: { average: [ calm.value ] } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                focus: {}
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        var reader = default(AverageReader);
        sim.Add(setup => reader = new AverageReader(setup));
        for (var tick = 0; tick < 55; tick++)
            sim.Step(); // the first tick places every unit, growing the events and buffers once

        AllocationGuard.AssertNone(sim.Step, times: 10);
        Assert.Equal(2, reader!.Seen); // !: Add ran the factory; orc's and sage's averages left serene, read (none to serene before)
        AllocationGuard.AssertNone(sim.Step); // then a thousand ticks of averages taken, through tense to raging
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_factions_flip_takes_its_units_grant_allocates_nothing(int threads, int rowsPerWorker)
    {
        // Decisions 238 and 246: every sage holds `fear` while orc's average is serene, read at its
        // scope; on tick 61 the average leaves serene, the views refreshed on the sim's thread, the
        // chunks reaching orc up their faction evaluated again, a thousand grants and sums gone in
        // the same tick.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute: { traits: { while: [ { when: { has: serene, scope: faction }, grants: { include: [fear] } } ] } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { average: [ calm.value ] } } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
                grit: { stats: { value: { start: 0, max: 100 } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        for (var tick = 0; tick < 55; tick++)
            sim.Step(); // the first tick evaluates every scoped `while`, growing the buffers once

        AllocationGuard.AssertNone(sim.Step, times: 10);
        AllocationGuard.AssertNone(sim.Step); // then a thousand ticks of views refreshed, the average moving on to raging
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_types_shared_while_flips_and_passes_down_allocates_nothing(
        int threads,
        int rowsPerWorker
    )
    {
        // Decisions 287 and 331 to 333: orc holds `fear` while its average is serene, evaluated on
        // its companion and passed down to every sage; on tick 61 it leaves serene, `fear` and its
        // sums gone from the companion, a thousand units' stats computed again from them.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {}, shared: { average: [ calm.value ], while: [ { when: { has: serene }, grants: { include: [fear] } } ] } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
                grit: { stats: { value: { start: 0, max: 100 } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        for (var tick = 0; tick < 55; tick++)
            sim.Step(); // the first tick composes what passes down and evaluates every unit, growing the buffers once
        var grit = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("grit", "value")));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        var sage = Entity.None;
        foreach (var chunk in units)
        {
            sage = chunk.Entities[0];
            break;
        }
        var afraid = sim.World.GetStat(sage, grit).Value;

        AllocationGuard.AssertNone(sim.Step, times: 10);
        AllocationGuard.AssertNone(sim.Step); // then ticks with nothing passing down flipping
        Assert.Equal((3_000, 2_000), (afraid, sim.World.GetStat(sage, grit).Value)); // `fear` went within the guarded ticks
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_types_own_stat_changes_zone_and_its_grant_passes_down_allocates_nothing(
        int threads,
        int rowsPerWorker
    )
    {
        // Decisions 332 and 334 to 336: orc's own morale, from 52 losing 1 a second, leaves high on
        // tick 81 (below 48); while high orc holds `fear`, passed down to every sage's grit, its
        // settling after the `while`s computing its columns again each tick. brute averages its
        // factions, orc's own value its part; every sage reads orc's value at its faction's scope,
        // `brave` from tick 85 (below 47.8).
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { shared: { average: [ morale.value ] }, types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {}, shared: { include: [ morale ], morale: { stats: { value: { start: 52, decay: { amount: 1, every: 1s } } } }, while: [ { when: { has: high }, grants: { include: [fear] } } ] } }
            units:
              types:
                sage: { is: orc, traits: { include: [ grit ], grit: { stats: { value: { start: 20 } } }, while: [ { when: { stat: morale.value, below: 47.8, scope: faction }, grants: { include: [brave] } } ] } }
            traits:
              types:
                morale: { stats: { value: { start: 0, max: 100, margin: 2, zones: { low: { from: 0 }, high: { from: 50 } } } } }
                fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
                brave: { modifiers: [ { stat: grit.value, flat: 1 } ] }
                grit: { stats: { value: { start: 0, max: 100 } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        for (var tick = 0; tick < 75; tick++)
            sim.Step(); // the first tick places orc's zone and evaluates every unit, growing the buffers once
        var grit = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("grit", "value")));
        var orc = sim.Content.CompanionOf(data.Find<Loum.Tests.Authoring.FactionEntry>("orc"));
        var zone = sim.Content.GaugeOf(data.Stat(new Loum.Authoring.StatKey("morale", "value")));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        var sage = Entity.None;
        foreach (var chunk in units)
        {
            sage = chunk.Entities[0];
            break;
        }
        var brute = sim.Content.CompanionOf(data.Find<Loum.Tests.Authoring.FamilyEntry>("brute"));
        var afraid = (
            sim.World.Get<Loum.Core.GaugeZone>(orc, zone).Index,
            sim.World.GetStat(sage, grit).Value,
            sim.World.Get<Loum.Core.TemplateAverage>(brute, zone).Value
        );

        AllocationGuard.AssertNone(sim.Step, times: 10);
        AllocationGuard.AssertNone(sim.Step); // then ticks with its stat decaying in low, nothing flipping

        Assert.Equal((1, 3_000, 4_825), afraid); // brute: orc's 48.25 after 75 ticks
        Assert.Equal(
            (0, 2_100),
            (sim.World.Get<Loum.Core.GaugeZone>(orc, zone).Index, sim.World.GetStat(sage, grit).Value)
        ); // low, `fear` gone and `brave` come within the guarded ticks
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_thousand_units_fire_hooks_allocates_nothing(int threads, int rowsPerWorker)
    {
        // Decisions 248 and 338 to 340: every sage leaves serene on tick 61 (below 58), and so does
        // orc's average: each sage's `on_exit_serene` draws a range, its `on_enter_tense` a chance;
        // orc's `shared` one adds to every sage's grit, a pass over its units.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {}, shared: { average: [ calm.value ], on_exit_serene: [ add: { stat: grit.value, amount: 1 } ] } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } }, on_enter_serene: [ add: { stat: grit.value, amount: 0 }, add: { stat: grit.value, amount: 0 } ], on_exit_serene: [ add: { stat: grit.value, amount: { min: 1, max: 5 } } ], on_enter_tense: [ add: { stat: grit.value, amount: 1, chance: 50 } ] } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                grit: { stats: { value: { start: 20, max: 100 } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        for (var tick = 0; tick < 55; tick++)
            sim.Step(); // the first tick places every sage in serene, two effects each: the buffers grown once
        var grit = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("grit", "value")));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        long Total()
        {
            long total = 0;
            foreach (var chunk in units)
            {
                foreach (var unit in chunk.Entities)
                    total += sim.World.GetStat(unit, grit).Value;
            }
            return total;
        }
        var before = Total();

        AllocationGuard.AssertNone(sim.Step, times: 10);
        AllocationGuard.AssertNone(sim.Step); // then ticks with nothing to fire

        Assert.Equal(2_000L * 1_000, before);
        Assert.InRange(Total() - before, 1_000L * 300, 1_000L * 700); // each sage +1 from orc, +1 to +5, half +1
    }

    // Swings every unit's calm between serene (70) and tense (50), a tick each: a game's system.
    private sealed class Swing(Loum.Core.SystemSetup setup, Entity calm) : Loum.Core.ISystem
    {
        private readonly Query _units = setup.World.Query().With<Loum.Ecs.StatValue>(calm, Access.ReadWrite).Build();
        private bool _serene = true; // the units start serene: the first swing is down

        public void Run(in Loum.Core.Tick tick)
        {
            _serene = !_serene;
            foreach (var chunk in _units)
            {
                foreach (ref var value in chunk.Ints<Loum.Ecs.StatValue>(0))
                    value = _serene ? 7_000 : 5_000;
            }
        }
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_thousand_units_add_and_remove_traits_allocates_nothing(int threads, int rowsPerWorker)
    {
        // Decisions 347, 348 and 351: every sage swings between serene and tense each tick, taking
        // `bold` twice (two stacks) entering serene and losing it leaving; orc's average with them,
        // orc taking `steady` and losing it. Once each has happened, the pairs and buffers grown.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {}, shared: { average: [ calm.value ], on_enter_serene: [ add: { traits: [ steady ] } ], on_exit_serene: [ remove: { traits: [ steady ] } ] } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, on_enter_serene: [ add: { traits: [ bold ] }, add: { traits: [ bold ] } ], on_exit_serene: [ remove: { traits: [ bold ] } ] } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                grit: { stats: { value: { start: 20, max: 100 } } }
                bold: { modifiers: [ { stat: grit.value, flat: 10 } ] }
                steady: { modifiers: [ { stat: grit.value, flat: 1 } ] }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        var calm = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("calm", "value")));
        sim.Add(setup => new Swing(setup, calm));
        for (var tick = 0; tick < 20; tick++)
            sim.Step(); // ten swings each way: every pair and buffer at its size
        var grit = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("grit", "value")));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        long Total()
        {
            long total = 0;
            foreach (var chunk in units)
            {
                foreach (var unit in chunk.Entities)
                    total += sim.World.GetStat(unit, grit).Value;
            }
            return total;
        }
        var serene = Total(); // the 20th swing, up
        sim.Step();
        var tense = Total();

        AllocationGuard.AssertNone(sim.Step, times: 10);

        Assert.Equal(1_000 * 4_100L, serene); // `bold` twice, 20, and orc's `steady`, 1
        Assert.Equal(1_000 * 2_000L, tense); // nothing held
        Assert.Equal(1_000 * 4_100L, Total()); // serene again after the 11 guarded swings
    }

    [Theory]
    [InlineData(1, 16_384)]
    [InlineData(4, 50)]
    public void A_tick_where_a_thousand_units_gain_permanent_modifiers_allocates_nothing(int threads, int rowsPerWorker)
    {
        // Decision 253: every sage swings between serene and tense each tick; entering serene, it
        // gains a permanent +1 of its own and gives orc +0.01, a stack more of each line every time.
        // Once each has happened, the pairs and buffers grown.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions:
              types:
                orc: { is: brute, traits: {} }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, on_enter_serene: [ add: { stat: grit.value, flat: 1 }, add: { stat: grit.value, flat: 0.01, scope: faction } ] } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
                grit: { stats: { value: { start: 20, max: 100000 } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads,
            rowsPerWorker
        );
        var calm = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("calm", "value")));
        sim.Add(setup => new Swing(setup, calm));
        for (var tick = 0; tick < 20; tick++)
            sim.Step(); // ten swings each way: every pair and buffer at its size
        var grit = sim.Content.KeyOf(data.Stat(new Loum.Authoring.StatKey("grit", "value")));
        using var units = sim.World.Query().With<Loum.Core.SimId>(Access.Read).Build();
        long Total()
        {
            long total = 0;
            foreach (var chunk in units)
            {
                foreach (var unit in chunk.Entities)
                    total += sim.World.GetStat(unit, grit).Value;
            }
            return total;
        }
        sim.Step();
        var tense = Total();

        AllocationGuard.AssertNone(sim.Step, times: 10);

        Assert.Equal(tense + (1_000L * 6 * (100 + 1_000)), Total()); // the 11 guarded swings enter serene 6 times: its own +1, orc's +10 each
    }

    private sealed class AverageReader(Loum.Core.SystemSetup setup) : Loum.Core.ISystem
    {
        private readonly Loum.Core.EventReader<Loum.Core.TemplateZoneChanged> _changes =
            setup.Events<Loum.Core.TemplateZoneChanged>();

        private int _ticks;

        public int Seen { get; private set; }

        public void Run(in Loum.Core.Tick tick)
        {
            var read = _changes.Read().Length;
            if (++_ticks > 56)
                Seen += read; // only those during the guarded steps
        }
    }

    [Fact]
    public void A_sim_step_reading_values_with_modifiers_allocates_nothing()
    {
        // A value modifier on every sage: the threshold pass reads each value as read (decision 152).
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: { modifiers: [ { stat: calm.value, flat: 5 } ] } } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            """
        );
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000)
        );
        sim.Step();

        AllocationGuard.AssertNone(sim.Step, times: 100);
    }

    // A gauge over a decaying stat: calm loses 5 a tick, so on tick 241 every sage leaves serene.
    private static Loum.Authoring.GameData GaugeData() =>
        Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                sage: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } } } }
            traits:
              types:
                calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            """
        );

    // Decision 406: a watcher reading the tick's zone changes and every unit's stats, after the tick.
    private sealed class Watcher(Loum.Core.WatchSetup setup) : Loum.Core.IWatcher
    {
        private readonly Loum.Core.WatchReader<Loum.Core.ZoneChanged> _changes = setup.Events<Loum.Core.ZoneChanged>();
        private readonly Loum.Core.WatchReader<Loum.Core.ZoneChanged> _sorted = setup.Events<Loum.Core.ZoneChanged>();
        private readonly UnitIdsQuery _units = UnitIdsQuery.Build(setup.View);

        public long Changes { get; private set; }

        public long Sum { get; private set; }

        public long Sorted { get; private set; }

        public void Watch(in Loum.Core.Tick tick)
        {
            Changes += _changes.Read().Length;
            Sorted += _sorted.ReadSorted().Length; // its copy grown on the first tick with changes, not every tick
            foreach (var chunk in _units.Chunks)
            {
                foreach (var id in chunk.SimId)
                    Sum += id.Value;
            }
        }
    }

    [Fact]
    public void A_watchers_tick_allocates_nothing()
    {
        var data = GaugeData();
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000)
        );
        Watcher? watcher = null;
        sim.Watch(setup => watcher = new Watcher(setup));
        for (var tick = 0; tick < 235; tick++)
            sim.Step(); // the first tick places every unit, growing the events once: not every tick's work

        // On tick 241 every sage leaves serene: the watcher reads the 1 000 changes.
        var before = watcher!.Changes;
        AllocationGuard.AssertNone(sim.Step, times: 10);
        Assert.True(watcher.Changes - before >= 1_000);
        Assert.Equal(watcher.Changes, watcher.Sorted);
    }

    // A system that delivers its tick's searches and asks one for the next tick, as a game's walk does.
    private sealed class Asker : Loum.Core.ISystem
    {
        private readonly Loum.Core.Map _grid;

        public Asker(Loum.Core.SystemSetup setup)
        {
            Searches = setup.PathSearches();
            _grid = setup.Map(2, 1, 1, [1, 1], Loum.Core.Search.Jpsw);
        }

        public Loum.Core.PathSearches Searches { get; }

        public void Run(in Loum.Core.Tick tick)
        {
            Searches.Deliver(tick);
            Searches.Ask(
                tick.Number + 1,
                new Loum.Core.SimId(1),
                _grid,
                0,
                new Loum.Core.MapPoint(500, 500),
                new Loum.Core.MapPoint(1_500, 500)
            );
        }
    }

    [Fact]
    public void A_sims_first_tick_on_a_thread_it_moved_to_allocates_nothing()
    {
        // Decision 482 (#243): a sim handed to a fresh thread, as a runner hands it to its own (decision 59), ticks
        // there from its first tick allocating nothing: MoveToCurrentThread prepares the thread (Wakes.Prepare), its
        // wait state and its count of the workers' bytes, which the tick would make otherwise. Each tick splits its
        // passes and waits in its delivery for a held path worker, spinning long enough to sleep: a fresh thread's
        // first sleep makes its wait state, 192 bytes on .NET 11, which the first tick counted shows without the
        // preparing (every run did here). The count's storage it can't show: the guard's first reading makes it, out of
        // the count (#235), and only when .NET doesn't inline the count's thread static. In the Profile build the
        // first tick would make the thread's Tracy state too, its name, its owners' table and loum_native's state for
        // its zones (decision 484), which MoveToCurrentThread makes beforehand as well.
        var data = GaugeData();
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000),
            threads: 4,
            rowsPerWorker: 50,
            pathWorkers: 1
        );
        Asker? asker = null;
        sim.Add(setup => asker = new Asker(setup));
        var searches = asker!.Searches; // !: Add ran the factory
        searches.HoldWorkers();
        for (var tick = 0; tick < 5; tick++)
            sim.Step(); // the first tick places every unit, growing the events once
        Assert.True(
            SpinWait.SpinUntil(() => searches.Searching == 1, TimeSpan.FromSeconds(60)),
            "No worker took the next tick's search."
        );
        var (split, waits) = (sim.SplitPasses, searches.Waits);
        Exception? failure = null;
        var moved = false;
        var ticker = new Thread(() =>
        {
            try
            {
                // The guard's warm-up run is a wait and the move, so its first tick counted is the sim's first. Before
                // each tick, the worker has taken the search the last one asked (#417): held, it can't end it before
                // the tick's delivery waits for it, so every delivery waits, however loaded the machine. Without this,
                // a worker woken late left the search to the tick's own thread, which searched it without waiting.
                AllocationGuard.AssertNone(
                    20,
                    ("the worker taking the next search", () => WaitUntilSearching(searches)),
                    (
                        "a tick",
                        () =>
                        {
                            if (moved)
                                sim.Step();
                            else
                                sim.MoveToCurrentThread();
                            moved = true;
                        }
                    )
                );
            }
            catch (Exception error)
            {
                failure = error; // thrown on the test's thread, once the sim is back
            }
        });
        ticker.Start();
        ticker.Join();
        sim.MoveToCurrentThread(); // back, to dispose it here

        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        Assert.True(sim.SplitPasses - split >= 20, $"Only {sim.SplitPasses - split} passes split in 20 ticks.");
        Assert.True(searches.Waits - waits >= 20, $"Only {searches.Waits - waits} deliveries waited in 20 ticks.");
    }

    // Until a held worker has taken the search asked, failing after a minute. Never sleeping itself: in the guard's
    // warm-up this step runs before MoveToCurrentThread, and a sleep there would make the thread's wait state the move
    // must make. That run finds the search taken at once (checked before the ticker starts), its worker held outside
    // the lock, so its one read of Searching takes the lock uncontended.
    private static void WaitUntilSearching(Loum.Core.PathSearches searches)
    {
        var until = System.Diagnostics.Stopwatch.GetTimestamp() + (60 * System.Diagnostics.Stopwatch.Frequency);
        while (searches.Searching != 1)
        {
            if (System.Diagnostics.Stopwatch.GetTimestamp() > until)
                Assert.Fail("No worker took the next tick's search.");
            Thread.SpinWait(20);
        }
    }

    [Fact]
    public void Ticks_after_a_loads_first_allocate_nothing()
    {
        var data = GaugeData();
        var path = Path.Combine(Path.GetTempPath(), $"loum-load-{Environment.ProcessId}-{Guid.NewGuid():N}.sav");
        try
        {
            using (
                var sim = new Loum.Core.Sim(
                    9,
                    data,
                    Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000)
                )
            )
            {
                for (var tick = 0; tick < 245; tick++)
                    sim.Step(); // past tick 241, when every sage left serene
                Save(sim, path);
            }
            var load = Loum.Core.Sim.Load(path, data, Loum.Core.SaveCheck.Strict, static _ => { });
            using var loaded = load.Sim!; // !: a save of this data, or the next line fails

            Assert.Null(load.Refusal);
            // The guard's warm-up is the first tick after the load: as any sim's first, it grows a few buffers its
            // passes made empty (about 200 bytes, measured by hand), nothing native. A save keeps no buffer's room, so
            // the first burst of events past what the loaded sim holds grows its stream once, as a new sim's does.
            AllocationGuard.AssertNone(loaded.Step, times: 10);
            Assert.Equal(256, loaded.Tick);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // On the sim's thread, which an await would leave.
    private static void Save(Loum.Core.Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    // Decision 409: a draw per row, keyed by its unit and the tick.
    private sealed class KeyedDrawer(Loum.Core.SystemSetup setup) : Loum.Core.ISystem
    {
        private static readonly Loum.Core.DrawPurpose Roll = Loum.Core.DrawPurpose.Of("roll");
        private readonly Loum.Core.SimRandom _random = setup.Random;
        private readonly UnitIdsQuery _units = UnitIdsQuery.Build(setup.World);

        public long Drawn { get; private set; }

        public void Run(in Loum.Core.Tick tick)
        {
            foreach (var chunk in _units.Chunks)
            {
                var ids = chunk.SimId;
                for (var row = 0; row < ids.Length; row++)
                {
                    var draws = _random.For(ids[row], tick, Roll);
                    for (var i = 0; i < 40; i++) // past s4a's 64 words, a block read every 16
                        Drawn += draws.Next(6) + draws.Range(1, 1L << 40) + (draws.Chance(10) ? 1 : 0);
                    Drawn += _random.For(ids[row], tick, Roll).And(ids[0]).Next(6); // a pair
                }
            }
        }
    }

    [Fact]
    public void A_keyed_draw_per_row_allocates_nothing()
    {
        var data = GaugeData();
        using var sim = new Loum.Core.Sim(
            9,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("sage"), 1_000)
        );
        KeyedDrawer? drawer = null;
        sim.Add(setup => drawer = new KeyedDrawer(setup));
        sim.Step();

        AllocationGuard.AssertNone(sim.Step, times: 50);
        Assert.NotEqual(0, drawer!.Drawn);
    }

    private sealed class ZoneReader(Loum.Core.SystemSetup setup) : Loum.Core.ISystem
    {
        private readonly Loum.Core.EventReader<Loum.Core.ZoneChanged> _changes = setup.Events<Loum.Core.ZoneChanged>();

        public int Seen { get; private set; }

        public void Run(in Loum.Core.Tick tick) => Seen += _changes.Read().Length;
    }

    [Fact]
    public void A_generated_query_loop_with_writes_allocates_nothing()
    {
        using var world = NewWorld(out _, out _);
        var needs = NeedsQuery.Build(world);

        AllocationGuard.AssertNone(() =>
        {
            foreach (var chunk in needs.Chunks)
            {
                foreach (ref var value in chunk.Hunger)
                    value.Value = Math.Min(value.Value + 1, chunk.HungerLimits.Max);
            }
        });
    }

    [Fact]
    public void A_generated_query_loop_by_row_allocates_nothing()
    {
        // Decision 510: each row's terms by reference into its chunk's columns, read once a chunk, with a variable's
        // target, a written term and a shared one.
        using var world = NewWorld(out _, out _);
        var needs = NeedsQuery.Build(world);

        AllocationGuard.AssertNone(() =>
        {
            foreach (var row in needs)
                row.Hunger.Value = Math.Min(row.Hunger.Value + 1, row.HungerLimits.Max);
        });
        foreach (var row in needs)
            Assert.NotEqual(0, row.Hunger.Value); // the loop wrote: it wasn't optimised away
    }

    [Fact]
    public void A_loop_by_row_over_a_named_trait_allocates_nothing_whatever_its_storage()
    {
        // Decision 511: a table trait's stats taken once a chunk; a bits trait's rows walked by runs, kept or left out.
        var data = Core.TestSims.Load(Core.TraitComponentsTests.Text);
        using var sim = new Loum.Core.Sim(
            1,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("mason"), 500)
                .Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("idler"), 500),
            threads: 1
        );
        sim.Step(); // the zones placed
        var builders = Core.BuilderQuery.Build(sim.World);
        var serene = Core.SereneQuery.Build(sim.World);
        var tense = Core.NotSereneQuery.Build(sim.World);
        var maybe = Core.MaybeBuilderQuery.Build(sim.World);

        AllocationGuard.AssertNone(() =>
        {
            var sum = 0L;
            foreach (var row in builders)
                sum += row.Builder.Rate.Value;
            foreach (var row in serene)
                sum += row.SimId.Value;
            foreach (var row in tense)
                sum -= row.SimId.Value;
            foreach (var row in maybe)
                sum += row.HasBuilder ? 1 : 0;
            _sink = sum;
        });
        Assert.NotEqual(0, _sink); // the loops ran: they weren't optimised away
    }

    // Each tick a mason gains a job and a rush, granting busy, and a tag held as bits, and the one before loses them.
    [Loum.Core.ConsoleHidden]
    internal readonly record struct Grant(long Give, long Take);

    private sealed class Granting : Loum.Core.ISystem, Loum.Core.ICommandHandler<Grant>
    {
        private readonly Loum.Core.SpawnSystem _spawning;

        public Granting(Loum.Core.SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            setup.Handle(this);
        }

        public void Handle(in Loum.Core.Tick tick, in Loum.Core.Command<Grant> command)
        {
            var (give, take) = (new Loum.Core.SimId(command.Value.Give), new Loum.Core.SimId(command.Value.Take));
            _spawning.Add(give, new Core.Job(1));
            _spawning.Add<Core.Rushed>(give);
            _spawning.Add<Core.Marked>(give);
            _spawning.Remove<Core.Job>(take);
            _spawning.Remove<Core.Rushed>(take);
            _spawning.Remove<Core.Marked>(take);
        }

        public void Run(in Loum.Core.Tick tick) { }
    }

    [Fact]
    public void Ticks_granting_traits_and_flipping_bits_allocate_nothing_once_their_tables_are_made()
    {
        // Decision 511: each tick six requests, a grant computed again for two masons, their bits and tags in step, and
        // the while system and the stats summing what busy gives. The first ticks make Flecs' tables, the world's.
        var data = Core.TestSims.Load(Core.TraitComponentsTests.Text);
        using var sim = new Loum.Core.Sim(
            1,
            data,
            Loum.Core.SimStart.Empty.Spawn(data.Find<Loum.Tests.Authoring.UnitEntry>("mason"), 1_000),
            threads: 1
        );
        sim.Add(static setup => new Granting(setup));
        sim.Step();
        var next = 1L;
        for (var i = 0; i < 3; i++)
        {
            sim.Send(0, new Grant(next + 1, next));
            next++;
            sim.Step();
        }

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                sim.Send(0, new Grant(next + 1, next));
                next++;
                sim.Step();
            },
            times: 200
        );

        Assert.Equal(0, managedBytes);
        var busy = 0;
        foreach (var _ in Core.BusyQuery.Build(sim.World))
            busy++;
        Assert.Equal(1, busy);
    }

    [Loum.Core.ConsoleHidden] // the allocation test's, no console's: kept out of this assembly's catalogue
    internal readonly record struct Tally(int Value);

    // Sums the tallies it runs.
    private sealed class Tallying : Loum.Core.ISystem, Loum.Core.ICommandHandler<Tally>
    {
        public Tallying(Loum.Core.SystemSetup setup) => setup.Handle(this);

        public long Sum { get; private set; }

        public void Handle(in Loum.Core.Tick tick, in Loum.Core.Command<Tally> command) => Sum += command.Value.Value;

        public void Run(in Loum.Core.Tick tick) { }
    }

    [Fact]
    public void Sends_through_a_relay_with_an_input_delay_allocate_nothing_once_the_queue_has_grown()
    {
        // #384: four ticks' commands always kept in the relay, two players' a tick, each tick's handed to the sim and
        // its slots taken again by the next sent.
        var data = Loum
            .Authoring.GameData.Load(
                [("beasts.yaml", Loum.TestGame.Beasts.Text)],
                Loum.TestGame.LoumGame.Definition,
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            )
            .Data!; // !: the game's data has no error
        using var sim = new Loum.Core.Sim(1, data, Loum.Core.SimStart.Empty, threads: 1);
        Tallying? tallying = null;
        sim.Add(setup => tallying = new Tallying(setup));
        var relay = new Loum.Presentation.CommandRelay(sim, inputDelay: 3);
        void Turn()
        {
            relay.Send(1, new Tally(1));
            relay.Send(0, new Tally(2));
            relay.Deliver();
            sim.Step();
        }
        for (var i = 0; i < 8; i++)
            Turn();
        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(Turn, times: 200);

        Assert.Equal(0, managedBytes);
        // !: Add ran the factory. Each turn's commands ran 4 ticks on, but the last 3 turns': still waiting.
        Assert.Equal(3 * (sim.Tick - 3), tallying!.Sum);
        Assert.Equal(6, relay.Waiting);
    }

    [Fact]
    public void A_grouped_loop_reading_up_a_relationship_allocates_nothing()
    {
        // Decisions 255 and 256: units grouped by their faction, each reading its faction's value up
        // the relationship, every group visited alone, then the whole query with each chunk's group.
        using var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        var faction = world.CreateRelationship("Tests::Faction");
        var factions = new Entity[4];
        for (var f = 0; f < factions.Length; f++)
        {
            factions[f] = world.CreateEntity();
            world.Set(factions[f], new Speed { MilliTilesPerTick = f });
            var prefab = world.CreatePrefab($"units::u{f}");
            world.Set(prefab, new Hunger { Value = 1 });
            world.Add(prefab, faction, factions[f]);
            world.Spawn(prefab, new Entity[250]);
        }
        using var query = world.Query().With<Hunger>(Access.Read).With<Speed>(faction).GroupBy(faction).Build();

        AllocationGuard.AssertNone(() =>
        {
            var sum = 0L;
            foreach (var group in factions)
            {
                foreach (var chunk in query.InGroup(group))
                    sum += chunk.Shared<Speed>(1).MilliTilesPerTick * chunk.Count;
            }
            foreach (var chunk in query)
                sum += chunk.Group.IsNone ? 0 : chunk.Field<Hunger>(0)[0].Value;
            _sink = sum; // kept, unboxed: the loops aren't optimised away
        });
        Assert.Equal((250 * (0 + 1 + 2 + 3)) + 4, _sink); // each faction's speed per unit, then one hunger a chunk
    }

    private static long _sink;

    [Fact]
    public void Reading_and_writing_existing_values_allocates_nothing()
    {
        using var world = NewWorld(out var hunger, out var units);

        AllocationGuard.AssertNone(() =>
        {
            var value = world.Get<Hunger>(units[0], hunger);
            world.Set(units[0], hunger, new Hunger { Value = value.Value + 1 });
            _ = world.Has<Speed>(units[1]);
        });
    }

    [Fact]
    public void Nested_loops_allocate_nothing()
    {
        using var world = NewWorld(out _, out _);
        var needs = NeedsQuery.Build(world);
        var moving = MovingQuery.Build(world);

        AllocationGuard.AssertNone(
            () =>
            {
                foreach (var outer in moving.Chunks)
                {
                    foreach (var inner in needs.Chunks)
                        _ = outer.Count + inner.Count;
                }
            },
            times: 100
        );
    }

    [Fact]
    public void Reading_and_writing_a_component_of_words_allocates_nothing()
    {
        // Decision 203: a component sized at load, read and written as each row's words.
        using var world = new World();
        var bits = world.RegisterWords("Tests::Bits", 2, ComponentKind.State);
        var prefab = world.CreatePrefab("units::goblin");
        world.SetWords(prefab, bits, [1, 0]);
        world.Spawn(prefab, new Entity[1_000]);
        using var query = world.Query().With(bits, Access.ReadWrite).Build();

        AllocationGuard.AssertNone(
            () =>
            {
                foreach (var chunk in query)
                {
                    var words = chunk.Words(0, bits);
                    for (var i = 0; i < words.Length; i += 2)
                        words[i + 1] ^= words[i];
                }
            },
            times: 100
        );
    }

    // A walker spawned each tick its command comes, and a unit removed with it (decision 507).
    [Loum.Core.ConsoleHidden]
    internal readonly record struct Hatch(long Remove);

    private sealed class Hatching : Loum.Core.ISystem, Loum.Core.ICommandHandler<Hatch>
    {
        private readonly Loum.Core.SpawnSystem _spawning;
        private readonly Loum.Authoring.Id<Loum.Tests.Authoring.UnitEntry> _walker;

        public Hatching(Loum.Core.SystemSetup setup, Loum.Authoring.Id<Loum.Tests.Authoring.UnitEntry> walker)
        {
            _spawning = setup.SpawnSystem();
            _walker = walker;
            setup.Handle(this);
        }

        public void Handle(in Loum.Core.Tick tick, in Loum.Core.Command<Hatch> command)
        {
            _ = _spawning.Spawn(_walker);
            _spawning.Despawn(new Loum.Core.SimId(command.Value.Remove));
        }

        public void Run(in Loum.Core.Tick tick) { }
    }

    [Fact]
    public void A_tick_with_no_spawn_asked_allocates_nothing_and_ticks_with_spawns_no_managed_byte()
    {
        // Two stats a unit, one decaying, one still, as A_sim_step_with_stats_allocates_nothing has: no zone, no hook.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker:
                  is: orc
                  traits:
                    vitals:
                      stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } }
                      calm: { start: 50, max: 100 }
            """
        );
        var walker = data.Find<Loum.Tests.Authoring.UnitEntry>("walker");
        using var sim = new Loum.Core.Sim(9, data, Loum.Core.SimStart.Empty.Spawn(walker, 1_000), threads: 1);
        sim.Add(setup => new Hatching(setup, walker));
        sim.Step(); // the first tick computes every unit: not every tick's work

        AllocationGuard.AssertNone(sim.Step, times: 200);

        // Each tick a walker spawned and the oldest unit removed: the system's buffers hold them from the start.
        // Flecs' tables are the world's, not the system's: only the managed bytes are its.
        var oldest = 1L;
        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                sim.Send(0, new Hatch(oldest++));
                sim.Step();
            },
            times: 200
        );
        Assert.Equal(0, managedBytes);
    }

    // 1,000 walkers, a stat decaying, and the system spawning one and removing one by id for each Hatch.
    private static Loum.Core.Sim Walkers()
    {
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker:
                  is: orc
                  traits:
                    vitals:
                      stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } }
            """
        );
        var walker = data.Find<Loum.Tests.Authoring.UnitEntry>("walker");
        var sim = new Loum.Core.Sim(9, data, Loum.Core.SimStart.Empty.Spawn(walker, 1_000), threads: 1);
        sim.Add(setup => new Hatching(setup, walker));
        sim.Add(static setup => new Turning(setup));
        sim.Step();
        return sim;
    }

    // A unit given a Facing and Asleep each tick its command comes, and another's taken off (decision 510).
    [Loum.Core.ConsoleHidden]
    internal readonly record struct Turn(long Give, long Take);

    private sealed class Turning : Loum.Core.ISystem, Loum.Core.ICommandHandler<Turn>
    {
        private readonly Loum.Core.SpawnSystem _spawning;

        public Turning(Loum.Core.SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            setup.Handle(this);
        }

        public void Handle(in Loum.Core.Tick tick, in Loum.Core.Command<Turn> command)
        {
            var (give, take) = (new Loum.Core.SimId(command.Value.Give), new Loum.Core.SimId(command.Value.Take));
            _spawning.Add(give, new Facing(1, 0));
            _spawning.Add<Asleep>(give);
            _spawning.Remove<Facing>(take);
            _spawning.Remove<Asleep>(take);
        }

        public void Run(in Loum.Core.Tick tick) { }
    }

    [Fact]
    public void Ticks_with_adds_and_removes_allocate_no_managed_byte_once_their_tables_are_made()
    {
        // Each tick a unit gains a [State] and a [Tag] and the one before loses them: four requests, the system's
        // buffers holding them from the start. The first ticks make Flecs' tables, the world's, not the system's.
        using var sim = Walkers();
        var next = 1L;
        for (var i = 0; i < 3; i++)
        {
            sim.Send(0, new Turn(next + 1, next));
            next++;
            sim.Step();
        }

        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                sim.Send(0, new Turn(next + 1, next));
                next++;
                sim.Step();
            },
            times: 200
        );

        Assert.Equal(0, managedBytes);
        var holder = sim.SpawnSystem.Find(new Loum.Core.SimId(next));
        Assert.True(sim.World.Has<Asleep>(holder) && sim.World.Get<Facing>(holder) == new Facing(1, 0));
        Assert.False(sim.World.Has<Asleep>(sim.SpawnSystem.Find(new Loum.Core.SimId(next - 1))));
    }

    // Each tick, in its pass, a unit given a Facing and Asleep and the one before it losing them, and every tenth tick a
    // walker spawned and the oldest unit removed: what the second slot applies (decision 512).
    private sealed class Shifting : Loum.Core.ISystem
    {
        private readonly Loum.Core.SpawnSystem _spawning;
        private readonly Loum.Authoring.Id<Loum.Tests.Authoring.UnitEntry> _walker;

        public Shifting(Loum.Core.SystemSetup setup, Loum.Authoring.Id<Loum.Tests.Authoring.UnitEntry> walker)
        {
            _spawning = setup.SpawnSystem();
            _walker = walker;
        }

        public void Run(in Loum.Core.Tick tick)
        {
            var next = 500 + tick.Number; // ids 501 and on, alive whatever the removals below take, from 1
            _spawning.Add(new Loum.Core.SimId(next), new Facing(1, 0));
            _spawning.Add<Asleep>(new Loum.Core.SimId(next));
            _spawning.Remove<Facing>(new Loum.Core.SimId(next - 1));
            _spawning.Remove<Asleep>(new Loum.Core.SimId(next - 1));
            if (tick.Number % 10 != 0)
                return;
            _ = _spawning.Spawn(_walker);
            _spawning.Despawn(new Loum.Core.SimId(tick.Number / 10));
        }
    }

    [Fact]
    public void Ticks_whose_pass_asks_changes_spawns_and_removals_allocate_no_managed_byte_once_their_tables_are_made()
    {
        // The second slot's requests in the same buffers as the first's, grown in the warm-up: a tick's four changes, and a
        // spawn and a removal every tenth tick, applied after the pass. The first ticks make Flecs' tables, the world's.
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units:
              types:
                walker:
                  is: orc
                  traits:
                    vitals:
                      stamina: { start: 1000, max: 1000, decay: { amount: 3, every: 1s } }
            """
        );
        var walker = data.Find<Loum.Tests.Authoring.UnitEntry>("walker");
        using var sim = new Loum.Core.Sim(9, data, Loum.Core.SimStart.Empty.Spawn(walker, 1_000), threads: 1);
        sim.Add(setup => new Shifting(setup, walker));
        for (var i = 0; i < 30; i++)
            sim.Step();

        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(sim.Step, times: 200);

        Assert.Equal(0, managedBytes);
        var holder = sim.SpawnSystem.Find(new Loum.Core.SimId(500 + sim.Tick));
        Assert.True(sim.World.Has<Asleep>(holder) && sim.World.Get<Facing>(holder) == new Facing(1, 0));
        Assert.False(sim.World.Has<Asleep>(sim.SpawnSystem.Find(new Loum.Core.SimId(500 + sim.Tick - 1))));
        Assert.Equal(1_000 + 23, sim.State.Read().NextSimId - 1); // a walker every tenth tick: 23 in 230 ticks
        Assert.True(sim.SpawnSystem.Find(new Loum.Core.SimId(23)).IsNone); // and as many removed
    }

    [Fact]
    public void Ticks_with_spawns_and_removals_by_id_allocate_no_managed_byte_once_the_lookup_has_room()
    {
        // Decision 141: the start fills the lookup to its 1,000 ids exactly; the warm-up's spawns double it, so the
        // ticks counted write and clear its slots without growing it, and each removal finds its unit in it.
        using var sim = Walkers();

        var oldest = 1L;
        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        var (managedBytes, _, _) = Loum.TestSupport.Allocated.By(
            () =>
            {
                sim.Send(0, new Hatch(oldest++));
                sim.Send(0, new Hatch(oldest++)); // two spawns and two removals a tick, ids 1,001 to 1,402
                sim.Step();
            },
            times: 200
        );

        Assert.Equal(0, managedBytes);
        Assert.Equal(1_403, sim.State.Read().NextSimId); // every tick spawned: past the start's room
    }

    [Fact]
    public void Finding_an_entity_by_its_id_allocates_nothing()
    {
        using var sim = Walkers();

        AllocationGuard.AssertNone(() => _ = sim.SpawnSystem.Find(new Loum.Core.SimId(1_000)), times: 1_000);
    }
}
