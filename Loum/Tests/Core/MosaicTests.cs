using Loum.Core;
using Loum.Interop;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// A map's routes behind the one interface (decisions 429 and 433): the Mosaic and JPSW answer the same calls, on
/// points in milli-tiles, and the Mosaic's own, its tables' hash and its debug views. What a route must cost, a way on
/// be and a walker reach is checked natively against a plain Dijkstra on maps of every shape (mosaic_tests.cpp); here
/// is what C# sees.
/// </summary>
public sealed class MosaicTests
{
    private static readonly PathMap Wide = PathMaps.Regions(150, 100, [0, 1, 1, 2, 3], rounds: 2, seed: 7, pairs: 300);

    private static Map New(Search search, PathMap map, int searches = 1) =>
        search == Search.Mosaic
            ? new Mosaic(map.Width, map.Height, 1, map.Costs, searches)
            : new GridMap(map.Width, map.Height, 1, map.Costs, searches);

    // What crossing tile (x, y) of `map` costs; 0 off it.
    private static long Cost(PathMap map, int x, int y) =>
        x < 0 || y < 0 || x >= map.Width || y >= map.Height ? 0 : map.Costs[(y * map.Width) + x];

    // What walking straight from `from` to `turn` costs by loum_path.h's steps, tile centre to tile centre, worked
    // out here from the costs alone; fails when the two aren't on a row, a column or a diagonal, or a step between
    // them can't be made: a tile nothing crosses, or a corner cut.
    private static long Walked(PathMap map, MapPoint from, MapPoint turn)
    {
        int x = from.X / Map.PerTile,
            y = from.Y / Map.PerTile;
        int dx = (turn.X / Map.PerTile) - x,
            dy = (turn.Y / Map.PerTile) - y;
        Assert.True(dx == 0 || dy == 0 || Math.Abs(dx) == Math.Abs(dy), $"{from} to {turn} is no straight walk.");
        long cost = 0;
        for (var left = Math.Max(Math.Abs(dx), Math.Abs(dy)); left > 0; left--)
        {
            var (nx, ny) = (x + Math.Sign(dx), y + Math.Sign(dy));
            long here = Cost(map, x, y),
                there = Cost(map, nx, ny);
            Assert.True(here > 0 && there > 0, $"No step from ({x}, {y}) to ({nx}, {ny}).");
            if (dx == 0 || dy == 0)
            {
                cost += (here + there) * Map.Straight;
            }
            else
            {
                long beside = Cost(map, nx, y),
                    above = Cost(map, x, ny);
                Assert.True(beside > 0 && above > 0, $"A corner cut from ({x}, {y}) to ({nx}, {ny}).");
                cost += (here + there + beside + above) * Map.Diagonal;
            }
            (x, y) = (nx, ny);
        }
        return cost;
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_route_is_straight_walks_from_turn_to_turn_ending_on_the_goal_and_costs_what_they_do(Search search)
    {
        using var map = New(search, Wide);
        var reference = new PathReference(Wide.Width, Wide.Height, Wide.Costs);
        var points = new MapPoint[Wide.Costs.Length];
        var routes = 0;
        foreach (var (from, goal) in Wide.Pairs)
        {
            // Off its tile's centre at both ends: a point is floored to its tile, and the goal comes back as given.
            var start = map.Centre(from) with
            {
                X = (from % Wide.Width * Map.PerTile) + 1,
            };
            var end = map.Centre(goal) with { Y = (goal / Wide.Width * Map.PerTile) + 999 };
            var count = map.Route(0, start, end, points, out var cost);
            var cheapest = reference.Cost(from, goal);
            Assert.Equal(cheapest >= 0, count > 0);
            Assert.Equal(cheapest >= 0, map.Reaches(0, start, end));
            if (count == 0)
            {
                Assert.Equal(0, cost);
                continue;
            }
            routes++;
            Assert.Equal(end, points[count - 1]);
            long walked = 0;
            var at = map.Centre(from);
            foreach (var turn in points.AsSpan(0, count))
            {
                walked += Walked(Wide, at, turn);
                at = turn;
            }
            Assert.Equal(cost, walked);
            // JPSW's is the cheapest there is; the Mosaic's the cheapest through its portals, never less.
            if (search == Search.Jpsw)
                Assert.Equal(cheapest, cost);
            else
                Assert.InRange(cost, cheapest, cheapest * 2);
        }
        Assert.True(routes > 100, $"{routes} of the pairs have a route.");
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_way_on_is_the_routes_first_turns_and_a_unit_asking_on_from_the_last_arrives(Search search)
    {
        using var map = New(search, Wide);
        var points = new MapPoint[Wide.Costs.Length];
        var turns = new MapPoint[PathSearches.MostTurns];
        foreach (var (from, goal) in Wide.Pairs.AsSpan(0, 80))
        {
            var end = map.Centre(goal);
            var count = map.Route(0, map.Centre(from), end, points, out _);
            var given = map.WayOn(0, map.Centre(from), end, turns);
            Assert.Equal(count > 0, given > 0);
            if (count == 0)
                continue;
            Assert.InRange(given, 1, Math.Min(count, turns.Length));
            Assert.Equal(points[..given], turns[..given]); // the start of the whole route
            // Asked again from the last turn each time, as a walker asks: on its goal within the map's tiles.
            var at = turns[given - 1];
            for (var asked = 0; at != end; asked++)
            {
                Assert.True(asked < Wide.Costs.Length, "The unit never arrives.");
                given = map.WayOn(0, at, end, turns);
                Assert.True(given > 0, $"No way on from {at}, a turn of the route.");
                at = turns[given - 1];
            }
        }
        // Two points of one tile: the goal alone.
        var corner = map.Centre(Wide.Pairs[0].From) with
        {
            X = Wide.Pairs[0].From % Wide.Width * Map.PerTile,
        };
        var other = new MapPoint(corner.X + 999, corner.Y + 499);
        Assert.Equal(1, map.WayOn(0, corner, other, turns));
        Assert.Equal(other, turns[0]);
    }

    [Fact]
    public void A_map_holds_each_kind_of_movement_its_own_routes()
    {
        // Decision 429: a kind's tiles after another's. A walker crosses the land, a swimmer the lake in its
        // middle: each reaches what the other can't, and their tables aren't alike.
        const int Side = 12;
        var costs = new byte[2 * Side * Side];
        for (var tile = 0; tile < Side * Side; tile++)
        {
            var lake = tile % Side is >= 4 and < 8 && tile / Side is >= 4 and < 8;
            costs[tile] = (byte)(lake ? 0 : 1);
            costs[(Side * Side) + tile] = (byte)(lake ? 2 : 0);
        }
        using var mosaic = new Mosaic(Side, Side, 2, costs);
        using var jpsw = new GridMap(Side, Side, 2, costs);
        var (shore, far, water, deep) = (
            new MapPoint(500, 500),
            new MapPoint(11_500, 11_500),
            new MapPoint(4_500, 4_500),
            new MapPoint(7_500, 7_500)
        );

        foreach (var map in new Map[] { mosaic, jpsw })
        {
            Assert.Equal((2, Side, Side), (map.Kinds, map.Width, map.Height));
            Assert.True(map.Reaches(0, shore, far) && map.Reaches(1, water, deep));
            Assert.False(map.Reaches(0, shore, water) || map.Reaches(1, water, far) || map.Reaches(1, shore, far));
            Assert.Equal(0, map.WayOn(0, shore, water, new MapPoint[4]));
            Assert.Equal(1, map.Route(1, water, deep, new MapPoint[4], out var swum)); // across the lake, one diagonal
            Assert.Equal(3 * 4 * 2 * (long)Map.Diagonal, swum);
        }
        Assert.Equal((Search.Mosaic, Search.Jpsw), (mosaic.Search, jpsw.Search));
        Assert.NotEqual(mosaic.TablesHash(0), mosaic.TablesHash(1));
        Assert.Equal((0UL, 0UL), (jpsw.TablesHash(0), jpsw.TablesHash(1))); // decision 433: JPSW keeps no tables
    }

    [Fact]
    public void The_tables_hash_is_the_maps_whatever_its_searches_and_anothers_for_another_map()
    {
        // Decisions 428 and 430: a function of the costs alone.
        using var one = new Mosaic(Wide.Width, Wide.Height, 1, Wide.Costs, searches: 1);
        using var many = new Mosaic(Wide.Width, Wide.Height, 1, Wide.Costs, searches: 8);
        var edited = (byte[])Wide.Costs.Clone();
        edited[^1] = (byte)(edited[^1] == 1 ? 2 : 1);
        using var other = new Mosaic(Wide.Width, Wide.Height, 1, edited);

        Assert.NotEqual(0UL, one.TablesHash(0));
        Assert.Equal(one.TablesHash(0), many.TablesHash(0));
        Assert.NotEqual(one.TablesHash(0), other.TablesHash(0));
        Assert.Equal((1, 8), (one.Searches, many.Searches));
    }

    [Fact]
    public void A_mosaics_pieces_and_portals_are_given_for_a_view()
    {
        // Decision 434's F3. Sixteen columns by four rows, the left eight costing 1 and the right eight 2: two
        // pieces, and one portal for their one stretch of border, the diagonal at its middle (mosaic_tests.cpp).
        var costs = new byte[16 * 4];
        for (var tile = 0; tile < costs.Length; tile++)
            costs[tile] = (byte)(tile % 16 < 8 ? 1 : 2);
        using var mosaic = new Mosaic(16, 4, 1, costs);
        var pieces = new int[costs.Length];
        var regions = new byte[costs.Length];

        mosaic.Pieces(0, pieces, regions);

        Assert.Equal(costs, regions);
        for (var tile = 0; tile < pieces.Length; tile++)
            Assert.Equal(tile % 16 < 8 ? 0 : 1, pieces[tile]);
        Assert.Equal([(new MapPoint(7_500, 1_500), new MapPoint(8_500, 2_500))], mosaic.Portals(0));
        // A tile nothing crosses is of no piece.
        using var walled = new Mosaic(2, 1, 1, [1, 0]);
        walled.Pieces(0, pieces.AsSpan(0, 2), regions.AsSpan(0, 2));
        Assert.Equal((0, Mosaic.NoPiece, 1, 0), (pieces[0], pieces[1], regions[0], regions[1]));
        Assert.Empty(walled.Portals(0));
        Assert.Equal((-1, 16), (Mosaic.NoPiece, Mosaic.LeavesPerTile));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_kind_that_isnt_the_maps_or_a_point_off_it_is_refused(Search search)
    {
        using var map = New(search, Wide);
        var (on, off) = (new MapPoint(500, 500), new MapPoint(Wide.Width * Map.PerTile, 500));
        var turns = new MapPoint[4];

        Assert.Throws<ArgumentOutOfRangeException>(() => map.WayOn(1, on, on, turns));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.WayOn(-1, on, on, turns));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.WayOn(0, off, on, turns));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.WayOn(0, on, new MapPoint(500, -1), turns));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            map.Route(0, on, new MapPoint(0, Wide.Height * 1_000), turns, out _)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Route(2, on, on, turns, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Reaches(0, new MapPoint(-1, 0), on));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Reaches(1, on, on));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.TablesHash(1));
        Assert.True(map.Holds(on) && !map.Holds(off) && !map.Holds(new MapPoint(-1, 0)));
        Assert.Equal(0, map.WayOn(0, on, on, [])); // no room: nothing written
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_map_refuses_sides_kinds_costs_or_searches_it_cant_be_made_of(Search search)
    {
        Map Made(int width, int height, int kinds, byte[] costs, int searches) =>
            search == Search.Mosaic
                ? new Mosaic(width, height, kinds, costs, searches)
                : new GridMap(width, height, kinds, costs, searches);

        Assert.Throws<ArgumentOutOfRangeException>(() => Made(0, 1, 1, [], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(1, 0, 1, [], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(Map.MaxSide + 1, 1, 1, new byte[Map.MaxSide + 1], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(1, 1, 0, [], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(1, 1, Map.MaxKinds + 1, new byte[Map.MaxKinds + 1], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(2, 2, 2, new byte[4], 1)); // one kind's worth
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(2, 2, 1, new byte[4], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Made(2, 2, 1, new byte[4], Map.MaxSearches + 1));
        using var most = Made(1, 1, Map.MaxKinds, new byte[Map.MaxKinds], Map.MaxSearches);
        Assert.Equal(
            (16, 64, 32_768, 255, 1_000),
            (Map.MaxKinds, Map.MaxSearches, Map.MaxSide, Map.MaxCost, Map.PerTile)
        );
        Assert.Equal((1_000, 707), (Map.Straight, Map.Diagonal));
    }

    [Fact]
    public void A_freed_mosaic_refuses_every_call_and_a_second_free_does_nothing()
    {
        var mosaic = new Mosaic(2, 1, 1, [1, 1]);
        var (a, b) = (new MapPoint(500, 500), new MapPoint(1_500, 500));
        mosaic.Dispose();
        mosaic.Dispose();

        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.WayOn(0, a, b, new MapPoint[2])));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Route(0, a, b, [], out _)));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Reaches(0, a, b)));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.TablesHash(0)));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Pieces(0, new int[2], new byte[2])));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Portals(0)));
        using var live = new Mosaic(2, 1, 1, [1, 1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Pieces(0, new int[3], new byte[2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Pieces(0, new int[2], new byte[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Pieces(1, new int[2], new byte[2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Portals(1));
    }

    // A system that makes its map at setup, as a game's walk does.
    private sealed class Mapped(SystemSetup setup, Search search) : ISystem
    {
        public Map Map { get; } = setup.Map(2, 1, 1, [1, 1], search);

        public SystemSetup Setup { get; } = setup;

        public void Run(in Tick tick) { }
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_systems_map_is_made_at_setup_under_the_search_asked_and_freed_with_its_sim(Search search)
    {
        var freed = search == Search.Mosaic ? LoumStatus.BadMosaic : LoumStatus.BadGrid;
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty, 1, Sim.DefaultRowsPerWorker, pathWorkers: 2);
        Mapped? mapped = null;
        sim.Add(setup => mapped = new Mapped(setup, search));
        var map = mapped!.Map; // !: Add ran the factory
        var (a, b) = (new MapPoint(500, 500), new MapPoint(1_500, 500));

        Assert.Equal((search, 3), (map.Search, map.Searches)); // the sim's path workers and its own thread
        Assert.Same(map, Assert.Single(SimColumns.Maps(sim)));
        Assert.True(map.Reaches(0, a, b));
        // Setup has ended: a map is the factory's to make.
        Assert.Throws<InvalidOperationException>(() => mapped.Setup.Map(1, 1, 1, [1], search));

        sim.Dispose();

        Assert.Equal(freed, PathGridTests.StatusOf(() => map.WayOn(0, a, b, new MapPoint[2])));
    }

    // A system that makes a map or none, by what it's told: two sims alike but for their maps.
    private sealed class Sometimes : ISystem
    {
        public Sometimes(SystemSetup setup, bool mapped)
        {
            if (mapped)
                _ = setup.Map(2, 1, 1, [1, 1]);
        }

        public void Run(in Tick tick) { }
    }

    // What loading a sim with or without a map says, into one with or without.
    private static SimLoad Loaded(bool savedMapped, bool loadedMapped)
    {
        var path = Path.Combine(Path.GetTempPath(), $"loum-map-tables-{Guid.NewGuid():N}.sav");
        try
        {
            using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty, threads: 1);
            sim.Add(setup => new Sometimes(setup, savedMapped));
            using (var capture = sim.Capture())
                capture.WriteAsync(path).GetAwaiter().GetResult();
            var load = Sim.Load(
                path,
                TestSims.Minimal,
                SaveCheck.Strict,
                loaded => loaded.Add(setup => new Sometimes(setup, loadedMapped)),
                threads: 1
            );
            load.Sim?.Dispose();
            return load;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_save_holds_a_hash_for_each_of_its_maps_kinds_and_a_load_with_more_or_fewer_is_refused()
    {
        // Decision 428: the save's hashes are its maps', a map's kinds after another's. A sim that makes a map the
        // save has none of, or none where the save has one, isn't the save's: refused, saying which.
        Assert.Null(Loaded(savedMapped: true, loadedMapped: true).Refusal);
        Assert.Null(Loaded(savedMapped: false, loadedMapped: false).Refusal);

        var more = Loaded(savedMapped: false, loadedMapped: true);
        var fewer = Loaded(savedMapped: true, loadedMapped: false);

        Assert.Equal(SaveRefusal.MapTablesMismatch, more.Refusal);
        Assert.StartsWith("map 0, kind 0: the save holds none, built ", more.Subject, StringComparison.Ordinal);
        Assert.Equal(SaveRefusal.MapTablesMismatch, fewer.Refusal);
        Assert.Equal("the save holds 1 tables' hashes, the sim's maps 0", fewer.Subject);
    }

    [Fact]
    public void A_map_asked_of_no_search_or_made_by_a_factory_that_fails_is_none()
    {
        using var sim = TestSims.New();
        Map? made = null;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            sim.Add(setup =>
            {
                _ = setup.Map(1, 1, 1, [1], (Search)7);
                return new Mapped(setup, Search.Mosaic);
            })
        );
        Assert.Throws<InvalidOperationException>(() =>
            sim.Add<Mapped>(setup =>
            {
                made = setup.Map(2, 1, 1, [1, 1]); // the Mosaic unless said
                throw new InvalidOperationException("The factory failed.");
            })
        );

        Assert.Empty(SimColumns.Maps(sim));
        Assert.Equal(Search.Mosaic, made!.Search); // !: the factory ran that far
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => made.TablesHash(0)));
    }
}

/// <summary>The mosaic ABI called as C# never calls it (CppRules T1): null pointers, sizes that disagree, handles never made.</summary>
public sealed unsafe class MosaicRawTests
{
    [Fact]
    public void A_mosaic_refuses_null_pointers_any_footprints_and_sides_kinds_searches_or_a_length_out_of_range()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[12] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
        var footprints = stackalloc ushort[6];
        var side = Native.MosaicMaxSide + 1;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic_new(3, 2, 1, null, 6, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, null, 1, null),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, footprints, 1, &mosaic), // none is read before m5b
            RawNative.loum_mosaic_new(0, 2, 1, costs, 0, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 0, 1, costs, 0, null, 1, &mosaic),
            RawNative.loum_mosaic_new(-3, -2, 1, costs, 6, null, 1, &mosaic),
            RawNative.loum_mosaic_new(side, 1, 1, costs, side, null, 1, &mosaic),
            RawNative.loum_mosaic_new(1, side, 1, costs, side, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 0, costs, 0, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, -1, costs, 6, null, 1, &mosaic),
            RawNative.loum_mosaic_new(
                1,
                1,
                Native.MosaicMaxKinds + 1,
                costs,
                Native.MosaicMaxKinds + 1,
                null,
                1,
                &mosaic
            ),
            RawNative.loum_mosaic_new(3, 2, 2, costs, 6, null, 1, &mosaic), // one kind's worth for two
            RawNative.loum_mosaic_new(3, 2, 1, costs, 7, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, -6, null, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, null, 0, &mosaic), // made for no search
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, null, Native.MosaicMaxSearches + 1, &mosaic),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_new(3, 2, 2, costs, 12, null, 1, &mosaic));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_search_refuses_null_pointers_a_negative_room_a_kind_it_hasnt_and_points_off_the_map()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_new(3, 2, 1, costs, 6, null, 1, &mosaic));
        var turns = stackalloc int[8];
        int count = -5,
            reaches = -5;
        long cost = -5;
        ulong hash = 5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, null),
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, 1_500, null, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, 1_500, turns, -1, &count),
            RawNative.loum_mosaic_way_on(mosaic, 1, 500, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, -1, 500, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, 0, -1, 500, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 2_000, 2_500, 1_500, turns, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 3_000, 1_500, turns, 4, &count),
            RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, -1, turns, 4, &count),
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, null, &cost),
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, 4, &count, null),
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, null, 4, &count, &cost),
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, turns, -1, &count, &cost),
            RawNative.loum_mosaic_route(mosaic, 1, 500, 500, 2_500, 1_500, turns, 4, &count, &cost),
            RawNative.loum_mosaic_route(mosaic, 0, 3_000, 500, 2_500, 1_500, turns, 4, &count, &cost),
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 2_000, turns, 4, &count, &cost),
            RawNative.loum_mosaic_reaches(mosaic, 0, 500, 500, 2_500, 1_500, null),
            RawNative.loum_mosaic_reaches(mosaic, 1, 500, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic_reaches(mosaic, 0, -1, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic_reaches(mosaic, 0, 500, 500, 2_500, 2_000, &reaches),
            RawNative.loum_mosaic_tables_hash(mosaic, 0, null),
            RawNative.loum_mosaic_tables_hash(mosaic, 1, &hash),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5L, 5UL), (count, reaches, cost, hash)); // a refused call writes nothing
        // No turns asked for: a null span is fine. The route's count and cost still come; the way on writes none.
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count, &cost)
        );
        Assert.Equal((2, (4 * 707) + 2_000L), (count, cost));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count));
        Assert.Equal(0, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_view_refuses_null_pointers_a_kind_it_hasnt_and_a_room_that_isnt_the_maps()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 2, 2, 2 };
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_new(3, 2, 1, costs, 6, null, 1, &mosaic));
        var pieces = stackalloc int[6];
        var regions = stackalloc byte[6];
        var leaves = stackalloc long[2];
        var count = -5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic_pieces(mosaic, 0, null, regions, 6),
            RawNative.loum_mosaic_pieces(mosaic, 0, pieces, null, 6),
            RawNative.loum_mosaic_pieces(mosaic, 0, pieces, regions, 5),
            RawNative.loum_mosaic_pieces(mosaic, 0, pieces, regions, 7),
            RawNative.loum_mosaic_pieces(mosaic, 1, pieces, regions, 6),
            RawNative.loum_mosaic_portals(mosaic, 0, leaves, 1, null),
            RawNative.loum_mosaic_portals(mosaic, 0, null, 1, &count),
            RawNative.loum_mosaic_portals(mosaic, 0, leaves, -1, &count),
            RawNative.loum_mosaic_portals(mosaic, -1, leaves, 1, &count),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(-5, count);
        // No room asked for: the count still comes. With room for one, the one portal: a leaf is its tile's place
        // times 16 (loum_mosaic.h), the step from (1, 0) down to (1, 1), the middle of the border.
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_portals(mosaic, 0, null, 0, &count));
        Assert.Equal(1, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_portals(mosaic, 0, leaves, 1, &count));
        Assert.Equal((1 * 16L, 4 * 16L), (leaves[0], leaves[1]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_handle_never_made_or_freed_is_no_mosaic()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[1] { 1 };
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_new(1, 1, 1, costs, 1, null, 1, &mosaic));
        Assert.NotEqual(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
        int count;
        long cost;
        ulong hash;

        foreach (var handle in new[] { mosaic, 0UL, ulong.MaxValue })
        {
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_free(handle));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_way_on(handle, 0, 0, 0, 0, 0, null, 0, &count));
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic_route(handle, 0, 0, 0, 0, 0, null, 0, &count, &cost)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_reaches(handle, 0, 0, 0, 0, 0, &count));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_tables_hash(handle, 0, &hash));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_pieces(handle, 0, null, null, 0));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_portals(handle, 0, null, 0, &count));
            // A mosaic that isn't one is said before its arguments are looked at.
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_way_on(handle, 0, 0, 0, 0, 0, null, 0, null));
        }
    }

    [Fact]
    public void A_new_mosaics_handle_is_never_one_used_before()
    {
        var costs = stackalloc byte[1] { 1 };
        var handles = new HashSet<ulong>();
        for (var i = 0; i < 50; i++)
        {
            ulong mosaic = 0;
            Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_new(1, 1, 1, costs, 1, null, 1, &mosaic));
            Assert.True(handles.Add(mosaic));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
        }
    }
}
