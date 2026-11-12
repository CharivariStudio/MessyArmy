using Loum.Core;
using Loum.Interop;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// The path grid (decisions 416 and 420): the cost of a step, the routes it finds and how it gives them, what it
/// refuses, and that a search depends on nothing but the grid and its two tiles.
/// </summary>
public sealed class PathGridTests
{
    // A grid from rows of text: `#` a tile nothing crosses, `.` a tile costing 1, a digit its cost.
    internal static PathGrid Grid(params string[] rows) => new(rows[0].Length, rows.Length, Costs(rows));

    internal static byte[] Costs(params string[] rows)
    {
        var costs = new List<byte>();
        foreach (var row in rows)
        {
            foreach (var tile in row)
                costs.Add(Cost(tile));
        }
        return [.. costs];
    }

    private static void Same(int[] tiles, long cost, (int[] Tiles, long Cost) route)
    {
        Assert.Equal(tiles, route.Tiles);
        Assert.Equal(cost, route.Cost);
    }

    private static byte Cost(char tile) =>
        (byte)(
            tile == '#' ? 0
            : tile == '.' ? 1
            : tile - '0'
        );

    // The whole route, and what it costs.
    private static (int[] Tiles, long Cost) Route(PathGrid grid, int from, int goal)
    {
        var count = grid.Route(from, goal, [], out var cost);
        var tiles = new int[count];
        Assert.Equal(count, grid.Route(from, goal, tiles, out var again));
        Assert.Equal(cost, again);
        return (tiles, cost);
    }

    [Fact]
    public void A_straight_step_costs_its_two_tiles_added_times_1000()
    {
        using var grid = Grid("1239");

        Assert.Equal(3_000, Route(grid, 0, 1).Cost);
        Assert.Equal(5_000, Route(grid, 2, 1).Cost); // the same either way
        Assert.Equal(3_000 + 5_000 + 12_000, Route(grid, 0, 3).Cost);
        Assert.Equal(1_000, PathGrid.Straight);
    }

    [Fact]
    public void A_diagonal_step_costs_its_four_tiles_added_times_707()
    {
        using var grid = Grid("12", "34");

        // 7,070, where the two straight steps round either corner cost 9,000 and 11,000.
        Assert.Equal((1 + 2 + 3 + 4) * 707, Route(grid, 0, 3).Cost);
        Assert.Equal((1 + 2 + 3 + 4) * 707, Route(grid, 3, 0).Cost); // the same either way
        // The other diagonal crosses the same four, but round the corner costing 1 is 3,000 + 4,000: cheaper.
        Assert.Equal(7_000, Route(grid, 1, 2).Cost);
        Assert.Equal(707, PathGrid.Diagonal);
    }

    [Fact]
    public void A_diagonal_is_left_for_two_straight_steps_when_a_tile_beside_it_is_dear()
    {
        using var grid = Grid("19", "11");

        // The diagonal counts the 9 beside it: 12 × 707 = 8,484; down then right is 2,000 + 2,000.
        var (tiles, cost) = Route(grid, 0, 3);

        Assert.Equal(4_000, cost);
        Assert.Equal([0, 2, 3], tiles);
    }

    [Fact]
    public void No_corner_is_cut()
    {
        using var blocked = Grid(".#", "#.");
        using var open = Grid("..", "#.");

        Assert.Equal(0, blocked.Route(0, 3, [], out var none));
        Assert.Equal(0, none);
        Assert.Equal(PathGrid.NoTile, blocked.NextWaypoint(0, 3));
        // One tile beside the diagonal isn't crossed: round the other corner.
        Same([0, 1, 3], 4_000L, Route(open, 0, 3));
    }

    [Fact]
    public void On_open_ground_a_route_goes_diagonally_first_then_straight()
    {
        using var grid = new PathGrid(10, 10, [.. ValueEnumerable.Repeat((byte)1, 100)]);

        // From (0, 0) to (7, 3): three diagonal steps to (3, 3), then four along the row.
        var (tiles, cost) = Route(grid, 0, 37);

        Assert.Equal([0, 33, 37], tiles);
        Assert.Equal((3 * 4 * 707) + (4 * 2_000), cost);
        Assert.Equal(33, grid.NextWaypoint(0, 37)); // the turn is a waypoint: the walk to it is straight
        Assert.Equal(37, grid.NextWaypoint(33, 37)); // then the goal itself, on the last leg
    }

    [Fact]
    public void The_next_turns_are_the_routes_tiles_after_the_first_as_many_as_asked_and_say_how_many_there_are()
    {
        // Decision 420's note: what a walk pulls its route straight across. (0, 2) to (6, 2) round the wall: the
        // route's tiles but the first, into room for two, then for all, then for none; 0 on the goal's own tile, and
        // no tile where no route leads.
        using var grid = Grid("........", "...#....", "...#....", "...#....", "...#....", "........");
        var (tiles, _) = Route(grid, 16, 22);
        var turns = new int[2];

        var count = grid.NextTurns(16, 22, turns);

        Assert.Equal(tiles.Length - 1, count);
        Assert.True(count > 2, $"{count} turns");
        Assert.Equal(tiles[1..3], turns);
        var all = new int[count];
        Assert.Equal(count, grid.NextTurns(16, 22, all));
        Assert.Equal(tiles[1..], all);
        Assert.Equal(count, grid.NextTurns(16, 22, []));
        Assert.Equal(tiles[1], grid.NextWaypoint(16, 22)); // the first turn is the waypoint
        Assert.Equal(0, grid.NextTurns(22, 22, turns));
        Assert.Equal(PathGrid.NoTile, grid.NextTurns(16, 11, turns)); // (3, 1): the wall
    }

    [Fact]
    public void A_route_goes_round_a_wall()
    {
        using var grid = Grid("........", "...#....", "...#....", "...#....", "...#....", "........");
        var reference = new PathReference(
            8,
            6,
            Costs("........", "...#....", "...#....", "...#....", "...#....", "........")
        );

        var (tiles, cost) = Route(grid, 16, 22); // (0, 2) to (6, 2), the wall between

        Assert.Equal(reference.Cost(16, 22), cost);
        Assert.Equal(cost, reference.WalkCost(tiles)); // each leg straight, no tile of the wall crossed
        Assert.Equal(16, tiles[0]);
        Assert.Equal(22, tiles[^1]);
        Assert.True(cost > 6 * 2_000); // dearer than the straight line through the wall
    }

    [Fact]
    public void A_dear_tile_is_gone_round_when_that_costs_less()
    {
        using var grid = Grid("...", ".9.", "...");
        var reference = new PathReference(3, 3, Costs("...", ".9.", "..."));

        // Straight across the 9: 10,000 + 10,000. A diagonal past it counts it too, 12 × 707 each: so round it
        // by the corner, four straight steps.
        var (tiles, cost) = Route(grid, 3, 5);

        Assert.Equal(4 * 2_000, cost);
        Assert.DoesNotContain(4, tiles);
        Assert.Equal(cost, reference.WalkCost(tiles));
    }

    [Fact]
    public void A_dear_tile_is_crossed_when_going_round_costs_more()
    {
        using var grid = Grid("#####", ".121.", "#####");

        var (tiles, cost) = Route(grid, 5, 9);

        Assert.Equal(2_000 + 3_000 + 3_000 + 2_000, cost);
        Assert.Equal((5, 9), (tiles[0], tiles[^1]));
    }

    [Fact]
    public void A_route_from_a_tile_to_itself_is_that_tile_and_costs_nothing()
    {
        using var grid = Grid("..", "..");

        Same([2], 0L, Route(grid, 2, 2));
        Assert.Equal(2, grid.NextWaypoint(2, 2));
    }

    [Fact]
    public void There_is_no_route_from_or_to_a_tile_nothing_crosses_or_past_a_closed_wall()
    {
        using var grid = Grid(".#.", ".#.", ".#.");

        Same([], 0L, Route(grid, 0, 2)); // the wall is closed
        Same([], 0L, Route(grid, 0, 1)); // the goal is in it
        Same([], 0L, Route(grid, 1, 0)); // the start is in it
        Same([], 0L, Route(grid, 1, 1)); // even to itself
        Assert.Equal(PathGrid.NoTile, grid.NextWaypoint(0, 2));
        Assert.Equal(PathGrid.NoTile, grid.NextWaypoint(1, 0));
        Assert.Equal(-1, PathGrid.NoTile);
    }

    [Fact]
    public void A_route_is_given_whole_only_to_a_span_that_holds_it()
    {
        using var grid = Grid("...", "##.", "...");
        var (whole, cost) = Route(grid, 0, 6); // along the top, down the side, back along the bottom
        Assert.True(whole.Length >= 4, $"{whole.Length} tiles");
        Assert.Equal(6 * 2_000, cost);

        int[] two = [-7, -7, -7];
        Assert.Equal(whole.Length, grid.Route(0, 6, two.AsSpan(0, 2), out var again));

        Assert.Equal(cost, again);
        Assert.Equal([whole[0], whole[1], -7], two); // the first two, and nothing past the span
    }

    [Fact]
    public void A_waypoint_is_the_routes_second_tile_and_asking_again_at_each_reaches_the_goal_for_the_routes_cost()
    {
        var map = PathMaps.Regions(40, 30, [0, 1, 1, 2, 5], rounds: 2, seed: 7, pairs: 200);
        using var grid = new PathGrid(map.Width, map.Height, map.Costs);
        var reference = new PathReference(map.Width, map.Height, map.Costs);

        var routes = 0;
        foreach (var (from, goal) in map.Pairs)
        {
            var (tiles, cost) = Route(grid, from, goal);
            if (tiles.Length == 0)
            {
                Assert.Equal(PathGrid.NoTile, grid.NextWaypoint(from, goal));
                continue;
            }
            Assert.Equal(tiles.Length > 1 ? tiles[1] : goal, grid.NextWaypoint(from, goal));
            // Decision 416: a unit holds no route, and asks again at each waypoint.
            var walked = 0L;
            var at = from;
            for (var legs = 0; at != goal; legs++)
            {
                Assert.True(legs < map.Costs.Length, $"{map.Name}: {from} to {goal} never arrives");
                var next = grid.NextWaypoint(at, goal);
                var leg = reference.WalkCost([at, next]);
                Assert.True(leg > 0, $"{map.Name}: {at} to {next} isn't a straight walk");
                walked += leg;
                at = next;
            }
            Assert.Equal(cost, walked);
            routes++;
        }
        Assert.True(routes > 50, $"{routes} routes");
    }

    [Fact]
    public void A_search_gives_the_same_route_whatever_was_searched_before_and_on_another_grid_of_the_same_costs()
    {
        var map = PathMaps.Regions(48, 48, [0, 1, 2, 3], rounds: 1, seed: 3, pairs: 300);
        using var first = new PathGrid(map.Width, map.Height, map.Costs);
        using var second = new PathGrid(map.Width, map.Height, map.Costs);

        var fresh = map.Pairs.AsValueEnumerable().Select(pair => Route(first, pair.From, pair.Goal)).ToArray();
        // The other grid, asked the other way round, each search after different ones.
        for (var i = map.Pairs.Length - 1; i >= 0; i--)
        {
            var (tiles, cost) = Route(second, map.Pairs[i].From, map.Pairs[i].Goal);
            Assert.Equal(fresh[i].Cost, cost);
            Assert.Equal(fresh[i].Tiles, tiles);
        }
        // And the first again, every state of its tiles left by 300 searches.
        for (var i = 0; i < map.Pairs.Length; i += 7)
            Assert.Equal(fresh[i].Tiles, Route(first, map.Pairs[i].From, map.Pairs[i].Goal).Tiles);
    }

    [Fact]
    public void Two_threads_search_one_grid_one_after_the_other()
    {
        var map = PathMaps.Regions(32, 32, [0, 1, 2], rounds: 1, seed: 11, pairs: 400);
        using var grid = new PathGrid(map.Width, map.Height, map.Costs);
        var alone = map
            .Pairs.AsValueEnumerable()
            .Select(pair => grid.Route(pair.From, pair.Goal, [], out var cost) + cost)
            .ToArray();

        var together = new long[2][];
        var threads = new Thread[2];
        for (var t = 0; t < threads.Length; t++)
        {
            var mine = t;
            threads[t] = new Thread(() =>
                together[mine] = [
                    .. map
                        .Pairs.AsValueEnumerable()
                        .Select(pair => grid.Route(pair.From, pair.Goal, [], out var cost) + cost),
                ]
            );
        }
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();

        Assert.Equal(alone, together[0]);
        Assert.Equal(alone, together[1]);
    }

    [Fact]
    public void A_grid_takes_any_shape_and_the_largest_cost()
    {
        using var row = new PathGrid(5, 1, [1, 1, 255, 1, 1]);
        using var column = new PathGrid(1, 4, [1, 2, 3, 4]);
        using var one = new PathGrid(1, 1, [7]);

        Assert.Equal(2_000 + 256_000 + 256_000 + 2_000, Route(row, 0, 4).Cost);
        Assert.Equal(3_000 + 5_000 + 7_000, Route(column, 0, 3).Cost);
        Assert.Equal(3_000 + 5_000 + 7_000, Route(column, 3, 0).Cost);
        Same([0], 0L, Route(one, 0, 0));
        Assert.Equal(255, PathGrid.MaxCost);
    }

    [Fact]
    public void A_grid_whose_sides_or_costs_dont_fit_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(0, 1, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(1, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PathGrid(PathGrid.MaxSide + 1, 1, new byte[PathGrid.MaxSide + 1])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PathGrid(1, PathGrid.MaxSide + 1, new byte[PathGrid.MaxSide + 1])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(2, 2, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(2, 2, new byte[5]));
        Assert.Equal(32_768, PathGrid.MaxSide);
    }

    [Fact]
    public void A_grid_made_for_no_search_or_more_than_the_most_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(1, 1, [1], searches: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(1, 1, [1], searches: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PathGrid(1, 1, [1], PathGrid.MaxSearches + 1));
        using var most = new PathGrid(1, 1, [1], PathGrid.MaxSearches);
        Assert.Equal((64, 64), (PathGrid.MaxSearches, most.Searches));
        using var one = new PathGrid(1, 1, [1]);
        Assert.Equal(1, one.Searches);
    }

    [Fact]
    public void As_many_threads_as_a_grid_has_searches_search_it_at_once_and_find_what_one_alone_does()
    {
        // Decision 415: each search on a state of its own, the grid only read. Four threads, 400 routes each, twice,
        // the second time the other way round, every state left by other searches.
        var map = PathMaps.Regions(32, 32, [0, 1, 2], rounds: 1, seed: 11, pairs: 400);
        using var grid = new PathGrid(map.Width, map.Height, map.Costs, searches: 4);
        long[] alone =
        [
            .. map.Pairs.AsValueEnumerable().Select(pair => grid.Route(pair.From, pair.Goal, [], out var cost) + cost),
        ];

        var together = new long[4][];
        var waypoints = new bool[4];
        using var start = new Barrier(4);
        var threads = new Thread[4];
        for (var t = 0; t < threads.Length; t++)
        {
            var mine = t;
            threads[t] = new Thread(() =>
            {
                start.SignalAndWait();
                var found = new long[map.Pairs.Length];
                var same = true;
                for (var round = 0; round < 2; round++)
                {
                    for (var i = 0; i < found.Length; i++)
                    {
                        var at = round == 0 ? i : found.Length - 1 - i;
                        var (from, goal) = map.Pairs[(at + (mine * 100)) % found.Length];
                        var tiles = new int[2];
                        var count = grid.Route(from, goal, tiles, out var cost);
                        found[(at + (mine * 100)) % found.Length] = count + cost;
                        var next =
                            count == 0 ? PathGrid.NoTile
                            : count > 1 ? tiles[1]
                            : goal;
                        same &= grid.NextWaypoint(from, goal) == next;
                    }
                }
                together[mine] = found;
                waypoints[mine] = same;
            });
        }
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();

        Assert.All(together, found => Assert.Equal(alone, found));
        Assert.All(waypoints, Assert.True);
    }

    [Fact]
    public void A_grid_freed_while_more_threads_search_it_than_it_has_searches_ends_each_call_with_its_route_or_a_refusal()
    {
        // The header's promise: a free while some searches run and others wait for a state returns at once, the
        // handle dead from then, and the grid's memory goes when the last of them ends. Eight threads on two
        // states, so six wait at any time; the grid freed while they search, each going on until it's refused.
        // Under the sanitizers, a state or a lock freed under a call would show.
        var map = PathMaps.Regions(48, 48, [0, 1, 2], rounds: 1, seed: 21, pairs: 300);
        var grid = new PathGrid(map.Width, map.Height, map.Costs, searches: 2);
        long[] alone =
        [
            .. map.Pairs.AsValueEnumerable().Select(pair => grid.Route(pair.From, pair.Goal, [], out var cost) + cost),
        ];
        var searched = 0;
        var refused = 0;
        var wrong = 0;
        var others = 0;
        var calls = 0;
        using var start = new Barrier(9);
        var threads = new Thread[8];
        for (var t = 0; t < threads.Length; t++)
        {
            var mine = t;
            threads[t] = new Thread(() =>
            {
                start.SignalAndWait();
                // Until this thread is refused: the free comes while it searches, however fast it is. The cap is
                // what a free that never came would end on.
                var mineRefused = false;
                for (var round = 0; !mineRefused && round < 1_000_000; round++)
                {
                    for (var i = mine; !mineRefused && i < map.Pairs.Length; i += 8)
                    {
                        Interlocked.Increment(ref calls);
                        try
                        {
                            var found = grid.Route(map.Pairs[i].From, map.Pairs[i].Goal, [], out var cost) + cost;
                            Interlocked.Increment(ref found == alone[i] ? ref searched : ref wrong);
                        }
                        catch (LoumNativeException error)
                        {
                            var bad = error.Message.EndsWith(
                                Status.Describe(LoumStatus.BadGrid),
                                StringComparison.Ordinal
                            );
                            Interlocked.Increment(ref bad ? ref refused : ref others);
                            mineRefused = true;
                        }
                    }
                }
            });
        }
        foreach (var thread in threads)
            thread.Start();
        start.SignalAndWait();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref searched) > 200, TimeSpan.FromSeconds(60)));

        grid.Dispose();

        foreach (var thread in threads)
            thread.Join();
        Assert.Equal((0, 0), (wrong, others)); // each call its route, or the freed grid's refusal: nothing else
        Assert.Equal(8, refused); // every thread went on until the freed grid refused it
        Assert.True(searched > 200, $"{searched} routes");
        Assert.Equal(calls, searched + refused);
    }

    [Fact]
    public void A_grid_knows_without_a_search_whether_a_route_leads_from_a_tile_to_another()
    {
        // Two rooms joined by no straight step: the gap between them is a diagonal past two walls, which no route
        // takes. And an island of one tile.
        using var grid = Grid("..#.", ".#..", "#...", "..#.", "###.", ".###");

        Assert.True(grid.Reaches(0, 4)); // the first room's three tiles
        Assert.True(grid.Reaches(4, 1));
        Assert.True(grid.Reaches(3, 19)); // the second, down to the last open tile of column 3
        Assert.True(grid.Reaches(12, 13)); // and round into the two tiles left of row 3
        Assert.False(grid.Reaches(1, 6)); // across the diagonal gap: (1, 0) to (2, 1)
        Assert.False(grid.Reaches(0, 3));
        Assert.False(grid.Reaches(20, 0)); // the island at (0, 5)
        Assert.True(grid.Reaches(20, 20)); // a tile reaches itself
        Assert.False(grid.Reaches(2, 2)); // but not one nothing crosses
        Assert.False(grid.Reaches(0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Reaches(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Reaches(0, 24));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Reaches(24, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Reaches(0, -1));
    }

    [Fact]
    public void A_route_leads_between_two_tiles_exactly_when_a_search_finds_one()
    {
        // 40 random grids of 12 by 9, a third of their tiles shut, so each has several areas: every pair of tiles.
        var random = new Mt19937(77);
        var joined = 0;
        var apart = 0;
        for (var map = 0; map < 40; map++)
        {
            var costs = new byte[12 * 9];
            for (var i = 0; i < costs.Length; i++)
                costs[i] = (byte)(random.Below(3) == 0 ? 0 : 1 + random.Below(3));
            using var grid = new PathGrid(12, 9, costs);
            for (var from = 0; from < costs.Length; from++)
            {
                for (var goal = 0; goal < costs.Length; goal++)
                {
                    var found = grid.NextWaypoint(from, goal) != PathGrid.NoTile;
                    Assert.True(
                        found == grid.Reaches(from, goal),
                        $"Grid {map}, {from} to {goal}: a search says {found}."
                    );
                    _ = found ? joined++ : apart++;
                }
            }
        }
        Assert.True(joined > 50_000 && apart > 50_000, $"{joined} joined, {apart} apart");
    }

    // The status a refused call says, by its message.
    internal static LoumStatus StatusOf(Action call)
    {
        var error = Assert.Throws<LoumNativeException>(call);
        return Enum.GetValues<LoumStatus>()
            .AsValueEnumerable()
            .First(status => error.Message.EndsWith(Status.Describe(status), StringComparison.Ordinal));
    }

    [Fact]
    public void A_tile_that_isnt_of_the_grid_is_refused()
    {
        using var grid = Grid("...", "...");

        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => grid.NextWaypoint(-1, 0)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => grid.NextWaypoint(0, 6)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => grid.NextWaypoint(int.MinValue, 0)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => grid.Route(6, 0, [], out _)));
        Assert.Equal(LoumStatus.BadArgument, StatusOf(() => grid.Route(0, int.MaxValue, [], out _)));
    }

    [Fact]
    public void A_freed_grid_refuses_every_search_and_a_second_free_does_nothing()
    {
        var grid = Grid("..");
        grid.Dispose();
        grid.Dispose();

        Assert.Equal(LoumStatus.BadGrid, StatusOf(() => grid.NextWaypoint(0, 1)));
        Assert.Equal(LoumStatus.BadGrid, StatusOf(() => grid.Route(0, 1, [], out _)));
    }

    // A system that makes a map of grids at setup (decision 433), and keeps its setup to try again after it.
    private sealed class Pathing : ISystem
    {
        public Pathing(SystemSetup setup, bool fail = false)
        {
            Setup = setup;
            Grid = ((GridMap)setup.Map(2, 1, 1, [1, 1], Search.Jpsw)).Grid(0);
            if (fail)
                throw new InvalidOperationException("The factory failed.");
        }

        public SystemSetup Setup { get; }

        public PathGrid Grid { get; }

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_systems_grid_is_made_at_setup_and_freed_with_its_sim()
    {
        var sim = TestSims.New();
        Pathing? pathing = null;
        sim.Add(setup => pathing = new Pathing(setup));
        var grid = pathing!.Grid; // !: Add ran the factory

        Assert.Equal(1, grid.NextWaypoint(0, 1));
        // Setup has ended: a grid is the factory's to make.
        Assert.Throws<InvalidOperationException>(() => pathing.Setup.Map(1, 1, 1, [1], Search.Jpsw));

        sim.Dispose();

        Assert.Equal(LoumStatus.BadGrid, StatusOf(() => grid.NextWaypoint(0, 1)));
    }

    [Fact]
    public void A_grid_made_by_a_factory_that_fails_is_freed()
    {
        using var sim = TestSims.New();
        PathGrid? made = null;

        Assert.Throws<InvalidOperationException>(() =>
            sim.Add(setup =>
            {
                made = ((GridMap)setup.Map(2, 1, 1, [1, 1], Search.Jpsw)).Grid(0);
                return new Pathing(setup, fail: true);
            })
        );

        Assert.Equal(LoumStatus.BadGrid, StatusOf(() => made!.NextWaypoint(0, 1))); // !: the factory ran that far
    }
}

/// <summary>The path ABI called as C# never calls it (CppRules T1): null pointers, sizes that disagree, handles never made.</summary>
public sealed unsafe class PathGridRawTests
{
    [Fact]
    public void A_grid_refuses_null_pointers_sides_or_searches_out_of_range_and_a_length_that_isnt_its_tiles()
    {
        ulong grid = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };

        LoumStatus[] statuses =
        [
            RawNative.loum_path_grid_new(3, 2, null, 6, 1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, 6, 1, null),
            RawNative.loum_path_grid_new(0, 2, costs, 0, 1, &grid),
            RawNative.loum_path_grid_new(3, 0, costs, 0, 1, &grid),
            RawNative.loum_path_grid_new(-3, -2, costs, 6, 1, &grid),
            RawNative.loum_path_grid_new(Native.PathMaxSide + 1, 1, costs, Native.PathMaxSide + 1, 1, &grid),
            RawNative.loum_path_grid_new(1, Native.PathMaxSide + 1, costs, Native.PathMaxSide + 1, 1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, 5, 1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, 7, 1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, -6, 1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, 6, 0, &grid), // made for no search
            RawNative.loum_path_grid_new(3, 2, costs, 6, -1, &grid),
            RawNative.loum_path_grid_new(3, 2, costs, 6, Native.PathMaxSearches + 1, &grid),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, grid);
    }

    [Fact]
    public void A_search_refuses_null_pointers_a_negative_room_and_tiles_off_the_grid()
    {
        ulong grid = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_new(3, 2, costs, 6, 1, &grid));
        var tiles = stackalloc int[4];
        int count = -5,
            next = -5;
        long cost = -5;

        LoumStatus[] statuses =
        [
            RawNative.loum_path_route(grid, 0, 5, tiles, 4, null, &cost),
            RawNative.loum_path_route(grid, 0, 5, tiles, 4, &count, null),
            RawNative.loum_path_route(grid, 0, 5, null, 4, &count, &cost),
            RawNative.loum_path_route(grid, 0, 5, tiles, -1, &count, &cost),
            RawNative.loum_path_route(grid, -1, 5, tiles, 4, &count, &cost),
            RawNative.loum_path_route(grid, 0, 6, tiles, 4, &count, &cost),
            RawNative.loum_path_next_waypoint(grid, 0, 5, null),
            RawNative.loum_path_next_waypoint(grid, 6, 5, &next),
            RawNative.loum_path_next_waypoint(grid, 0, -1, &next),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5L), (count, next, cost)); // a refused call writes nothing
        // No tiles asked for: a null span is fine, and the count and cost still come.
        Assert.Equal(LoumStatus.Ok, RawNative.loum_path_route(grid, 0, 5, null, 0, &count, &cost));
        Assert.Equal((3, (4 * 707) + 2_000L), (count, cost));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_free(grid));
    }

    [Fact]
    public void A_handle_never_made_or_freed_is_no_grid()
    {
        ulong grid = 0;
        var costs = stackalloc byte[1] { 1 };
        Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_new(1, 1, costs, 1, 1, &grid));
        Assert.NotEqual(0UL, grid);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_free(grid));
        int count,
            next;
        long cost;

        foreach (var handle in new[] { grid, 0UL, ulong.MaxValue })
        {
            Assert.Equal(LoumStatus.BadGrid, RawNative.loum_path_grid_free(handle));
            Assert.Equal(LoumStatus.BadGrid, RawNative.loum_path_route(handle, 0, 0, null, 0, &count, &cost));
            Assert.Equal(LoumStatus.BadGrid, RawNative.loum_path_next_waypoint(handle, 0, 0, &next));
            // A grid that isn't one is said before its arguments are looked at.
            Assert.Equal(LoumStatus.BadGrid, RawNative.loum_path_next_waypoint(handle, 0, 0, null));
        }
    }

    [Fact]
    public void A_new_grids_handle_is_never_one_used_before()
    {
        var costs = stackalloc byte[1] { 1 };
        var handles = new HashSet<ulong>();
        for (var i = 0; i < 50; i++)
        {
            ulong grid = 0;
            Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_new(1, 1, costs, 1, 1, &grid));
            Assert.True(handles.Add(grid));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_path_grid_free(grid));
        }
    }
}

/// <summary>
/// JPSW against the reference, a plain weighted A* (decision 420): on every map of the benchmark that chose it, and
/// on generated maps in the manner of the real ones it ran, every route costs exactly what the reference's does,
/// and is a walk of that cost. A subset of each benchmark grid's pairs by default; with <c>LOUM_PATH_EVERY_PAIR=1</c>
/// in the environment, all 20,000 and 5,000 of them.
/// </summary>
public sealed class PathGridReferenceTests
{
    private static readonly bool EveryPair = Environment.GetEnvironmentVariable("LOUM_PATH_EVERY_PAIR") == "1";

    // Every pair's route: there is one exactly when the reference finds one, it costs the same, and the tiles
    // given are a straight walk each of that cost in all. Returns how many pairs have a route.
    private static int Check(PathMap map, int most)
    {
        using var grid = new PathGrid(map.Width, map.Height, map.Costs);
        var reference = new PathReference(map.Width, map.Height, map.Costs);
        var tiles = new int[map.Costs.Length];
        var routes = 0;
        for (var i = 0; i < Math.Min(most, map.Pairs.Length); i++)
        {
            var (from, goal) = map.Pairs[i];
            var expected = reference.Cost(from, goal);
            var count = grid.Route(from, goal, tiles, out var cost);
            if (expected < 0)
            {
                Assert.True(count == 0 && cost == 0, $"{map.Name}: a route from {from} to {goal}, where there's none");
                continue;
            }
            Assert.True(count > 0, $"{map.Name}: no route from {from} to {goal}, which costs {expected}");
            Assert.True(cost == expected, $"{map.Name}: {from} to {goal} costs {cost}, the cheapest {expected}");
            Assert.True(tiles[0] == from && tiles[count - 1] == goal, $"{map.Name}: {from} to {goal}, wrong ends");
            var walked = from == goal ? 0 : reference.WalkCost(tiles.AsSpan(0, count));
            Assert.True(
                walked == expected,
                $"{map.Name}: the route from {from} to {goal} walks for {walked}, not {expected}"
            );
            routes++;
        }
        return routes;
    }

    [Fact]
    public void The_benchmarks_generator_is_mt19937()
    {
        var generator = new Mt19937(5_489);
        var last = 0u;
        for (var i = 0; i < 10_000; i++)
            last = generator.Next();

        Assert.Equal(4_123_659_995u, last); // the C++ standard's own check of std::mt19937
    }

    // What the benchmark printed of each grid: its open tiles, and the dirt among them in patches and tile by tile.
    [Theory]
    [InlineData(64, 10, 3_693, 1_207, 1_677)]
    [InlineData(64, 25, 3_048, 991, 1_383)]
    [InlineData(256, 10, 58_844, 18_156, 26_520)]
    [InlineData(256, 25, 49_049, 15_112, 22_118)]
    public void The_benchmarks_grids_are_drawn_as_it_drew_them(int size, int rock, int open, int patches, int noise)
    {
        static int Count(PathMap map, byte cost) => map.Costs.AsValueEnumerable().Count(tile => tile == cost);
        var uniform = PathMaps.Benchmark(size, rock, 'U');

        Assert.Equal(open, Count(uniform, 1));
        Assert.Equal(0, Count(uniform, 2));
        Assert.Equal(patches, Count(PathMaps.Benchmark(size, rock, 'P'), 2));
        Assert.Equal(noise, Count(PathMaps.Benchmark(size, rock, 'N'), 2));
        Assert.Equal(20_000 / (size / 64), uniform.Pairs.Length);
    }

    // Each grid's pairs with a route, of all of them, as the benchmark counted them.
    [Theory]
    [InlineData(64, 10, 19_985)]
    [InlineData(64, 25, 19_527)]
    [InlineData(256, 10, 5_000)]
    [InlineData(256, 25, 4_937)]
    public void Every_route_on_the_benchmarks_grids_costs_what_the_references_does(int size, int rock, int found)
    {
        foreach (var layout in PathMaps.Layouts)
        {
            var map = PathMaps.Benchmark(size, rock, layout);
            var routes = Check(
                map,
                EveryPair ? map.Pairs.Length
                    : size == 64 ? 600
                    : 60
            );

            if (EveryPair)
                Assert.Equal(found, routes); // rock alone decides it: the same under each layout of dirt
            else
                Assert.True(routes > 0, map.Name);
        }
    }

    [Theory]
    [InlineData(1, 0)] // the benchmark's city with buildings nothing crosses
    [InlineData(8, 1)] // its buildings at an eighth of the street
    [InlineData(2, 1)] // at half
    [InlineData(1, 2)] // at twice
    [InlineData(1, 8)] // at eight times
    public void Every_route_on_a_city_costs_what_the_references_does(byte street, byte building)
    {
        var routes = 0;
        for (var seed = 1u; seed <= 3; seed++)
            routes += Check(PathMaps.City(96, street, building, seed, pairs: 150), 150);

        Assert.True(routes > 300, $"{routes} routes");
    }

    [Theory]
    [InlineData(new byte[] { 0, 2, 2, 3, 4, 8 }, 4)] // the benchmark's Warcraft III costs, doubled to be whole: ground, trees, shallows, water
    [InlineData(new byte[] { 0, 1, 2, 3, 4, 5 }, 3)] // its islands'
    [InlineData(new byte[] { 0, 1, 1, 1, 2 }, 1)] // Messy's own terrains, nearly tile by tile
    [InlineData(new byte[] { 1, 255, 250, 3 }, 2)] // costs far apart, nothing blocked
    [InlineData(new byte[] { 250, 105, 1, 46 }, 0)] // tile by tile, where a diagonal can cost what two straight steps do
    [InlineData(new byte[] { 0 }, 0)] // nothing to cross at all
    public void Every_route_across_regions_of_terrain_costs_what_the_references_does(byte[] terrains, int rounds)
    {
        var routes = 0;
        for (var seed = 1u; seed <= 3; seed++)
            routes += Check(PathMaps.Regions(110, 80, terrains, rounds, seed, pairs: 150), 150);

        Assert.True(terrains.Length == 1 ? routes == 0 : routes > 200, $"{routes} routes");
    }

    [Fact]
    public void Every_route_on_small_grids_of_every_shape_costs_what_the_references_does()
    {
        var random = new Mt19937(2_024);
        var routes = 0;
        for (var map = 0; map < 300; map++)
        {
            int width = 1 + random.Below(7),
                height = 1 + random.Below(7);
            byte[] terrains =
                map % 3 == 0 ? [0, 1, 1, 2]
                : map % 3 == 1 ? [0, 0, 1, 2, 9]
                : [1, 3];
            routes += Check(PathMaps.Regions(width, height, terrains, 0, (uint)(map + 1), pairs: 40), 40);
        }

        Assert.True(routes > 3_000, $"{routes} routes");
    }
}
