using Loum.Core;
using Loum.Interop;
using Loum.Tests.Support;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// A map's routes behind the one interface (decisions 429 and 433): the Mosaic and JPSW answer the same calls, on
/// points in milli-tiles, and the Mosaic's own, its tables' hash and its debug views. What a route must cost, a way on
/// be and a walker reach is checked natively against a plain Dijkstra on maps of every shape (the Mosaic library's
/// routes_tests.cpp); here is what C# sees.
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
            // JPSW's is the cheapest there is; the Mosaic's the cheapest through its portals, never less, and on
            // this map 12.1 % more at worst (0.9 % on average, #137): 15 % is the bound, a guard against dearer routes.
            if (search == Search.Jpsw)
                Assert.Equal(cheapest, cost);
            else
                Assert.InRange(cost, cheapest, cheapest * 115 / 100);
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
        // And 40 more pairs a route joins whose start is outside the box round their goal (decision 447), so the
        // portals' routes are walked too.
        var far = Wide
            .Pairs.AsValueEnumerable()
            .Where(pair =>
                Math.Max(
                    Math.Abs((pair.From % Wide.Width) - (pair.Goal % Wide.Width)),
                    Math.Abs((pair.From / Wide.Width) - (pair.Goal / Wide.Width))
                ) > Mosaic.BoxHalf
                && map.Reaches(0, map.Centre(pair.From), map.Centre(pair.Goal))
            )
            .Take(40)
            .ToArray();
        Assert.Equal(40, far.Length);
        foreach (var (from, goal) in (ReadOnlySpan<(int From, int Goal)>)[.. Wide.Pairs.AsSpan(0, 40), .. far])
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
    public void A_short_routes_box_is_the_square_round_its_goal_and_a_long_ones_none()
    {
        using var map = New(Search.Mosaic, Wide);
        var mosaic = (Mosaic)map;
        int boxed = 0,
            far = 0;
        foreach (var (from, goal) in Wide.Pairs)
        {
            var box = mosaic.Box(0, map.Centre(from), map.Centre(goal));
            int x = goal % Wide.Width,
                y = goal / Wide.Width;
            var apart = Math.Max(Math.Abs((from % Wide.Width) - x), Math.Abs((from / Wide.Width) - y));
            if (apart > Mosaic.BoxHalf)
            {
                // Decision 447: a start outside the box round the goal is the portals' alone.
                Assert.Null(box);
                far++;
                continue;
            }
            if (box is not { } found)
                continue; // the portals' route was cheaper, or there's none
            boxed++;
            Assert.Equal(
                (
                    Math.Max(0, x - Mosaic.BoxHalf),
                    Math.Max(0, y - Mosaic.BoxHalf),
                    Math.Min(Wide.Width - 1, x + Mosaic.BoxHalf),
                    Math.Min(Wide.Height - 1, y + Mosaic.BoxHalf)
                ),
                found
            );
        }
        Assert.True(boxed > 100 && far > 10, $"{boxed} pairs boxed, {far} too far apart.");
    }

    // The centre of the tile at place `tile`, row by row, of `map`.
    private static MapPoint Centre(PathMap map, int tile) =>
        new(
            ((tile % map.Width) * Map.PerTile) + (Map.PerTile / 2),
            ((tile / map.Width) * Map.PerTile) + (Map.PerTile / 2)
        );

    // Every route of `map`'s pairs, and whether one leads there, answered alike by `edited` and `anew`, kind `kind`.
    private static void AnswersAlike(Map edited, Map anew, PathMap map, int kind)
    {
        var mine = new MapPoint[256];
        var theirs = new MapPoint[256];
        foreach (var (from, goal) in map.Pairs)
        {
            MapPoint start = Centre(map, from),
                end = Centre(map, goal);
            var count = edited.Route(kind, start, end, mine, out var cost);
            Assert.Equal((anew.Route(kind, start, end, theirs, out var other), other), (count, cost));
            Assert.Equal(theirs[..Math.Min(count, theirs.Length)], mine[..Math.Min(count, mine.Length)]);
            Assert.Equal(anew.Reaches(kind, start, end), edited.Reaches(kind, start, end));
            var turns = edited.WayOn(kind, start, end, mine.AsSpan(0, PathSearches.MostTurns));
            Assert.Equal(anew.WayOn(kind, start, end, theirs.AsSpan(0, PathSearches.MostTurns)), turns);
            Assert.Equal(theirs[..turns], mine[..turns]);
        }
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void An_edited_map_answers_as_one_made_anew_from_the_edited_costs(Search search)
    {
        // Decisions 430, 432 and 433: rectangles of a map of two kinds given other costs, one after another, across
        // a storage tile's edge among them; after each, every route, way on and reach is what a map made anew from
        // the costs as they then are gives, and under the Mosaic so are the tables' hash, each storage tile's own
        // and the costs read back. The second kind crosses what the first doesn't, so each kind's rectangle is its
        // own.
        var tiles = Wide.Width * Wide.Height;
        var costs = new byte[tiles * 2];
        Wide.Costs.CopyTo(costs, 0);
        for (var tile = 0; tile < tiles; tile++)
            costs[tiles + tile] = (byte)(Wide.Costs[tile] == 0 ? 1 : 0);
        using var edited = New(search, costs, kinds: 2);
        var random = new Mt19937(11);
        (int Left, int Top, int Width, int Height)[] drawn =
        [
            (60, 30, 9, 9), // across the edge between two storage tiles, and the corner four meet at
            (0, 0, 1, 1),
            (Wide.Width - 5, Wide.Height - 3, 5, 3),
            (20, 70, 30, 2),
            (100, 10, 3, 40),
            (60, 30, 9, 9),
        ];

        foreach (var (left, top, width, height) in drawn)
        {
            var patch = new byte[width * height * 2];
            for (var i = 0; i < patch.Length; i++)
                patch[i] = (byte)random.Below(4);
            edited.Edit(left, top, width, height, patch);
            for (var kind = 0; kind < 2; kind++)
            {
                for (var y = 0; y < height; y++)
                {
                    patch
                        .AsSpan(((kind * height) + y) * width, width)
                        .CopyTo(costs.AsSpan((kind * tiles) + ((top + y) * Wide.Width) + left, width));
                }
            }

            using var anew = New(search, costs, kinds: 2);
            AnswersAlike(edited, anew, Wide, 0);
            AnswersAlike(edited, anew, Wide, 1);
            Assert.Equal((anew.TablesHash(0), anew.TablesHash(1)), (edited.TablesHash(0), edited.TablesHash(1)));
            if (edited is not Mosaic mosaic || anew is not Mosaic fresh)
                continue;
            Assert.Equal(fresh.StorageHashes(0), mosaic.StorageHashes(0));
            Assert.Equal(fresh.StorageHashes(1), mosaic.StorageHashes(1));
            Assert.Equal(costs, mosaic.Costs());
        }
    }

    [Fact]
    public void After_each_of_many_edits_a_mosaics_tables_hash_as_one_made_anew_tile_by_tile()
    {
        // Decision 430, the many: the library's tests compare a few edits table by table (routes_tests.cpp); here forty
        // rectangles drawn on a map of three storage tiles by two, one in two against or across a storage tile's edge,
        // then each of the four tiles round each of the two corners where four storage tiles meet, shut, made dear and
        // put back. After each, the tables' hash and every storage tile's own, worked out again from its tables, are
        // those of a mosaic made anew from the costs.
        var costs = (byte[])Wide.Costs.Clone();
        using var edited = new Mosaic(Wide.Width, Wide.Height, 1, costs);
        var random = new Mt19937(23);
        var rebuilt = 0;
        void Edit(int left, int top, int width, int height, Func<byte> cost)
        {
            var patch = new byte[width * height];
            for (var i = 0; i < patch.Length; i++)
                patch[i] = cost();
            edited.Edit(left, top, width, height, patch);
            rebuilt += edited.Rebuilt(0).Tiles;
            for (var y = 0; y < height; y++)
                patch.AsSpan(y * width, width).CopyTo(costs.AsSpan(((top + y) * Wide.Width) + left, width));
            using var anew = new Mosaic(Wide.Width, Wide.Height, 1, costs);
            Assert.Equal(anew.TablesHash(0), edited.TablesHash(0));
            Assert.Equal(anew.StorageHashes(0), edited.StorageHashes(0));
        }
        // Where a rectangle `length` long starts along an axis `side` long: anywhere, or against or across an edge.
        int Start(int length, int side, bool atAnEdge)
        {
            if (!atAnEdge)
                return random.Below(side - length + 1);
            var edge = (random.Below(side / Mosaic.StorageSide) + 1) * Mosaic.StorageSide;
            return Math.Clamp(edge - random.Below(length + 1), 0, side - length);
        }

        for (var edit = 0; edit < 40; edit++)
        {
            int width = random.Below(12) + 1,
                height = random.Below(12) + 1;
            var one = (byte)random.Below(4);
            var each = random.Below(2) == 0;
            Edit(
                Start(width, Wide.Width, edit % 2 == 1),
                Start(height, Wide.Height, edit % 4 == 1),
                width,
                height,
                () => each ? (byte)random.Below(4) : one
            );
        }
        foreach (var cornerX in new[] { Mosaic.StorageSide, 2 * Mosaic.StorageSide })
        {
            for (var tile = 0; tile < 4; tile++)
            {
                foreach (var cost in new byte[] { 0, 2, 1 })
                    Edit(cornerX - 1 + (tile % 2), Mosaic.StorageSide - 1 + (tile / 2), 1, 1, () => cost);
            }
        }

        Assert.True(rebuilt >= 64, $"{rebuilt} storage tiles rebuilt by 64 edits."); // and the edits did rebuild
    }

    private static Map New(Search search, byte[] costs, int kinds) =>
        search == Search.Mosaic
            ? new Mosaic(Wide.Width, Wide.Height, kinds, costs)
            : new GridMap(Wide.Width, Wide.Height, kinds, costs);

    [Fact]
    public void A_mosaic_says_what_its_last_edit_rebuilt_and_an_edit_to_the_costs_it_has_rebuilds_nothing()
    {
        // Decision 432: one tile well inside a storage tile and a piece rebuilds that storage tile; the same cost
        // again, none; a block across the corner four storage tiles meet at, the four at least.
        var costs = new byte[150 * 150];
        Array.Fill(costs, (byte)1);
        using var mosaic = new Mosaic(150, 150, 1, costs);
        Assert.Equal((0, TimeSpan.Zero, TimeSpan.Zero), mosaic.Rebuilt(0));
        Assert.Equal(9, mosaic.StorageHashes(0).Length); // three storage tiles a side
        var before = mosaic.TablesHash(0);

        mosaic.Edit(20, 20, 1, 1, [0]);
        var (tiles, tilesTook, wholeTook) = mosaic.Rebuilt(0);
        Assert.Equal(1, tiles);
        Assert.True(tilesTook > TimeSpan.Zero && wholeTook > TimeSpan.Zero, $"{tilesTook}, {wholeTook}");
        Assert.NotEqual(before, mosaic.TablesHash(0));

        mosaic.Edit(20, 20, 1, 1, [0]);
        Assert.Equal((0, TimeSpan.Zero, TimeSpan.Zero), mosaic.Rebuilt(0));

        mosaic.Edit(62, 62, 4, 4, new byte[16]);
        Assert.True(mosaic.Rebuilt(0).Tiles >= 4, $"{mosaic.Rebuilt(0).Tiles} storage tiles rebuilt.");

        mosaic.Edit(20, 20, 1, 1, [1]);
        var open = new byte[16];
        Array.Fill(open, (byte)1);
        mosaic.Edit(62, 62, 4, 4, open);
        Assert.Equal(before, mosaic.TablesHash(0)); // as it began: the hash it began with
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void An_edit_of_a_rectangle_off_the_map_or_with_other_costs_than_one_a_tile_and_kind_is_refused(
        Search search
    )
    {
        using var map = New(search, Wide);
        var hash = map.TablesHash(0);
        var patch = new byte[6];

        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(-1, 0, 3, 2, patch));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, -1, 3, 2, patch));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, 0, 0, 2, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, 0, 3, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(Wide.Width - 2, 0, 3, 2, patch));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, Wide.Height - 1, 3, 2, patch));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, 0, int.MaxValue, 1, patch));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, 0, 3, 2, new byte[5]));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.Edit(0, 0, 3, 2, new byte[12])); // two kinds' worth for one
        Assert.Equal(hash, map.TablesHash(0));
        map.Edit(Wide.Width - 3, Wide.Height - 2, 3, 2, patch); // against the map's last corner: whole on it
    }

    [Fact]
    public void A_mosaic_edited_while_more_threads_search_it_than_it_has_searches_answers_each_on_the_map_before_or_after()
    {
        // The header's promise (decision 432): an edit waits for the searches running and none starts until it's
        // done, so a search reads the tables before the edit or after it, never between. Eight threads on two
        // states search the pairs while this one walls a strip of the map and opens it again, two hundred times:
        // each answer is the route of the map open or of the map walled, to the unit. Under the sanitizers, a table
        // rebuilt under a search would show.
        var map = PathMaps.Regions(96, 96, [0, 1, 1, 2], rounds: 1, seed: 21, pairs: 300);
        const int Left = 10,
            Top = 60,
            Width = 70;
        var open = map.Costs.AsSpan((Top * map.Width) + Left, Width).ToArray();
        var walled = new byte[Width];
        using var mosaic = new Mosaic(map.Width, map.Height, 1, map.Costs, searches: 2);
        long Asked(int pair) =>
            mosaic.Route(0, Centre(map, map.Pairs[pair].From), Centre(map, map.Pairs[pair].Goal), [], out var cost)
            + cost;
        long[] before = ValueEnumerable.Range(0, map.Pairs.Length).Select(Asked).ToArray();
        mosaic.Edit(Left, Top, Width, 1, walled);
        long[] after = ValueEnumerable.Range(0, map.Pairs.Length).Select(Asked).ToArray();
        mosaic.Edit(Left, Top, Width, 1, open);
        Assert.NotEqual(before, after); // the wall does change routes
        var searched = 0;
        var wrong = 0;
        var done = false;
        using var start = new Barrier(9);
        var threads = new Thread[8];
        for (var t = 0; t < threads.Length; t++)
        {
            var mine = t;
            threads[t] = new Thread(() =>
            {
                start.SignalAndWait();
                while (!Volatile.Read(ref done))
                {
                    for (var i = mine; i < map.Pairs.Length; i += 8)
                    {
                        var found = Asked(i);
                        Interlocked.Increment(ref found == before[i] || found == after[i] ? ref searched : ref wrong);
                    }
                }
            });
        }
        foreach (var thread in threads)
            thread.Start();
        start.SignalAndWait();

        for (var edit = 0; edit < 200; edit++)
            mosaic.Edit(Left, Top, Width, 1, edit % 2 == 0 ? walled : open);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref searched) > 200, TimeSpan.FromSeconds(60)));
        Volatile.Write(ref done, true);
        foreach (var thread in threads)
            thread.Join();

        Assert.Equal(0, wrong);
        Assert.Equal(before, ValueEnumerable.Range(0, map.Pairs.Length).Select(Asked).ToArray()); // open again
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
        // pieces, and one portal for their one stretch of border, the diagonal at its middle (routes_tests.cpp).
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
        Assert.Equal((-1, 64), (Mosaic.NoPiece, Mosaic.LeavesPerTile));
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
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Edit(0, 0, 1, 1, [0])));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Rebuilt(0)));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.StorageHashes(0)));
        Assert.Equal(LoumStatus.BadMosaic, PathGridTests.StatusOf(() => mosaic.Costs()));
        using var live = new Mosaic(2, 1, 1, [1, 1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Rebuilt(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => live.StorageHashes(-1));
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
    // loum_mosaic_new of a map nothing stands on, at five sub-tiles a side: one route kind a kind of movement, each a
    // point, as many as `kinds`.
    private static LoumStatus New(
        int width,
        int height,
        int movements,
        byte* costs,
        long length,
        int searches,
        ulong* mosaic
    )
    {
        var kinds = Math.Clamp(movements, 1, Native.MosaicMaxMovements);
        var each = stackalloc int[kinds];
        var radii = stackalloc int[kinds];
        for (var kind = 0; kind < kinds; kind++)
            (each[kind], radii[kind]) = (kind, 0);
        return RawNative.loum_mosaic_new(
            width,
            height,
            movements,
            costs,
            length,
            kinds,
            each,
            radii,
            5,
            null,
            0,
            0,
            null,
            0,
            null,
            0,
            searches,
            mosaic
        );
    }

    // loum_mosaic_new of a 3 by 2 map of one kind of movement and one route kind, with what's given standing on it.
    private static LoumStatus Standing(
        byte* costs,
        int subTiles,
        ulong* masks,
        long masksLength,
        int objectKinds,
        int* shapes,
        long shapesLength,
        int* objects,
        long objectsLength,
        int* radii,
        ulong* mosaic
    )
    {
        var kinds = stackalloc int[1] { 0 };
        return RawNative.loum_mosaic_new(
            3,
            2,
            1,
            costs,
            6,
            1,
            kinds,
            radii,
            subTiles,
            masks,
            masksLength,
            objectKinds,
            shapes,
            shapesLength,
            objects,
            objectsLength,
            1,
            mosaic
        );
    }

    // loum_mosaic_edit of a rectangle nothing stands on.
    private static LoumStatus Edit(ulong mosaic, int left, int top, int width, int height, byte* costs, long length) =>
        RawNative.loum_mosaic_edit(mosaic, left, top, width, height, costs, length, null, 0, null, 0);

    [Fact]
    public void A_mosaic_refuses_null_pointers_sides_movements_kinds_searches_or_a_length_out_of_range()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[12] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
        var side = Native.MosaicMaxSide + 1;
        var one = stackalloc int[1] { 0 };
        var past = stackalloc int[1] { 1 }; // a kind of movement the map hasn't
        var below = stackalloc int[1] { -1 };
        var many = stackalloc int[Native.MosaicMaxKinds + 1];
        var still = stackalloc int[Native.MosaicMaxKinds + 1];

        LoumStatus[] statuses =
        [
            New(3, 2, 1, null, 6, 1, &mosaic),
            New(3, 2, 1, costs, 6, 1, null),
            New(0, 2, 1, costs, 0, 1, &mosaic),
            New(3, 0, 1, costs, 0, 1, &mosaic),
            New(-3, -2, 1, costs, 6, 1, &mosaic),
            New(side, 1, 1, costs, side, 1, &mosaic),
            New(1, side, 1, costs, side, 1, &mosaic),
            New(3, 2, 0, costs, 0, 1, &mosaic),
            New(3, 2, -1, costs, 6, 1, &mosaic),
            New(1, 1, Native.MosaicMaxMovements + 1, costs, Native.MosaicMaxMovements + 1, 1, &mosaic),
            New(3, 2, 2, costs, 6, 1, &mosaic), // one kind of movement's worth for two
            New(3, 2, 1, costs, 7, 1, &mosaic),
            New(3, 2, 1, costs, -6, 1, &mosaic),
            New(3, 2, 1, costs, 6, 0, &mosaic), // made for no search
            New(3, 2, 1, costs, 6, Native.MosaicMaxSearches + 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, 0, one, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, 1, null, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, 1, one, null, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, 1, past, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic_new(3, 2, 1, costs, 6, 1, below, still, 5, null, 0, 0, null, 0, null, 0, 1, &mosaic),
            RawNative.loum_mosaic_new(
                1,
                1,
                1,
                costs,
                1,
                Native.MosaicMaxKinds + 1,
                many,
                still,
                5,
                null,
                0,
                0,
                null,
                0,
                null,
                0,
                1,
                &mosaic
            ),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, New(3, 2, 2, costs, 12, 1, &mosaic));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_mosaic_refuses_sub_tiles_masks_shapes_objects_and_radii_not_as_said()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        var masks = stackalloc ulong[6];
        var past = stackalloc ulong[6] { 1UL << 25, 0, 0, 0, 0, 0 }; // a bit past five by five
        // One kind of one shape of one ring: a triangle; one of two vertices; counts below 0 and past the stream.
        var shapes = stackalloc int[] { 1, 1, 3, 0, 0, 100, 0, 0, 100, 7 };
        var flat = stackalloc int[] { 1, 1, 2, 0, 0, 100, 0 };
        var noShapes = stackalloc int[] { -1 };
        var noRings = stackalloc int[] { 1, -1 };
        var noVertices = stackalloc int[] { 1, 1, -3 };
        var longRing = stackalloc int[] { 1, 1, 4, 0, 0, 100, 0, 0, 100 };
        var objects = stackalloc int[] { 500, 500, 0 };
        var offMap = stackalloc int[] { 3_000, 500, 0 };
        var noKind = stackalloc int[] { 500, 500, 1 };
        var radii = stackalloc int[] { 0 };
        var wide = stackalloc int[] { Native.MosaicMaxRadius + 1 };
        var below = stackalloc int[] { -1 };

        LoumStatus[] statuses =
        [
            Standing(costs, 3, null, 0, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, past, 6, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, masks, 5, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 6, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, masks, -1, 0, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, flat, 7, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 8, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 10, null, 0, radii, &mosaic), // a number past the shapes
            Standing(costs, 5, null, 0, 1, noShapes, 1, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, noRings, 2, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, noVertices, 3, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, longRing, 9, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 2, shapes, 9, null, 0, radii, &mosaic), // two kinds of one's shapes
            Standing(costs, 5, null, 0, 1, null, 9, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, -1, null, 0, null, 0, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, offMap, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, noKind, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, objects, 2, radii, &mosaic),
            Standing(costs, 5, null, 0, 1, shapes, 9, null, 3, radii, &mosaic),
            Standing(costs, 5, null, 0, 0, null, 0, null, 0, wide, &mosaic),
            Standing(costs, 5, null, 0, 0, null, 0, null, 0, below, &mosaic),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal(0UL, mosaic);
        Assert.Equal(LoumStatus.Ok, Standing(costs, 5, masks, 6, 1, shapes, 9, objects, 3, radii, &mosaic));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void The_line_test_the_leaves_and_the_ground_refuse_null_pointers_kinds_tiles_and_rooms_not_as_said()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var pieces = stackalloc int[1];
        var regions = stackalloc byte[1];
        var masks = stackalloc ulong[6];
        var objects = stackalloc int[3];
        int clear = -5,
            count = -5;

        LoumStatus[] statuses =
        [
            RawNative.loum_mosaic_clear(mosaic, 0, 500, 500, 2_500, 1_500, null),
            RawNative.loum_mosaic_clear(mosaic, 1, 500, 500, 2_500, 1_500, &clear),
            RawNative.loum_mosaic_clear(mosaic, 0, -1, 500, 2_500, 1_500, &clear),
            RawNative.loum_mosaic_clear(mosaic, 0, 500, 500, 2_500, 2_000, &clear),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 0, 0, pieces, regions, 1, null),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 0, 0, null, regions, 1, &count),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 0, 0, pieces, null, 1, &count),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 0, 0, pieces, regions, -1, &count),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 1, 0, 0, pieces, regions, 1, &count),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 3, 0, pieces, regions, 1, &count),
            RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 0, -1, pieces, regions, 1, &count),
            RawNative.loum_mosaic_masks(mosaic, null, 6),
            RawNative.loum_mosaic_masks(mosaic, masks, 5),
            RawNative.loum_mosaic_objects(mosaic, objects, 1, null),
            RawNative.loum_mosaic_objects(mosaic, null, 1, &count),
            RawNative.loum_mosaic_objects(mosaic, objects, -1, &count),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5), (clear, count)); // a refused call writes nothing
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_clear(mosaic, 0, 500, 500, 2_500, 1_500, &clear));
        Assert.Equal(1, clear);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_leaf_pieces(mosaic, 0, 2, 1, pieces, regions, 1, &count));
        Assert.Equal((1, (byte)1), (count, regions[0]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_masks(mosaic, masks, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_objects(mosaic, null, 0, &count));
        Assert.Equal(0, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_search_refuses_null_pointers_a_negative_room_a_kind_it_hasnt_and_points_off_the_map()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var turns = stackalloc int[8];
        int count = -5,
            reaches = -5,
            left = -5;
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
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 1_500, null, &count, &count, &count),
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, null, &count, &count),
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &count, null, &count),
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &count, &count, null),
            RawNative.loum_mosaic_box(mosaic, 1, 500, 500, 2_500, 1_500, &left, &count, &count, &count),
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 2_000, &left, &count, &count, &count),
            RawNative.loum_mosaic_reaches(mosaic, 0, 500, 500, 2_500, 1_500, null),
            RawNative.loum_mosaic_reaches(mosaic, 1, 500, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic_reaches(mosaic, 0, -1, 500, 2_500, 1_500, &reaches),
            RawNative.loum_mosaic_reaches(mosaic, 0, 500, 500, 2_500, 2_000, &reaches),
            RawNative.loum_mosaic_tables_hash(mosaic, 0, null),
            RawNative.loum_mosaic_tables_hash(mosaic, 1, &hash),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5, -5L, 5UL), (count, reaches, left, cost, hash)); // a refused call writes nothing
        // No turns asked for: a null span is fine. The route's count and cost still come; the way on writes none.
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count, &cost)
        );
        Assert.Equal((2, (4 * 707) + 2_000L), (count, cost));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_way_on(mosaic, 0, 500, 500, 2_500, 1_500, null, 0, &count));
        Assert.Equal(0, count);
        // More room than a state keeps (64 points): it grows, and the route is the same.
        var room = new int[2 * 200];
        fixed (int* points = room)
        {
            Assert.Equal(
                LoumStatus.Ok,
                RawNative.loum_mosaic_route(mosaic, 0, 500, 500, 2_500, 1_500, points, 200, &count, &cost)
            );
        }
        Assert.Equal((2, 1_500, 500, 2_500, 1_500), (count, room[0], room[1], room[2], room[3]));
        // The route found in the box round the goal (decision 447): the whole map, clipped to it.
        int top = -5,
            right = -5,
            bottom = -5;
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_mosaic_box(mosaic, 0, 500, 500, 2_500, 1_500, &left, &top, &right, &bottom)
        );
        Assert.Equal((0, 0, 2, 1), (left, top, right, bottom));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_view_refuses_null_pointers_a_kind_it_hasnt_and_a_room_that_isnt_the_maps()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 2, 2, 2 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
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
        // times 64 (loum_mosaic.h), the step from (1, 0) down to (1, 1), the middle of the border.
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_portals(mosaic, 0, null, 0, &count));
        Assert.Equal(1, count);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_portals(mosaic, 0, leaves, 1, &count));
        Assert.Equal((1 * 64L, 4 * 64L), (leaves[0], leaves[1]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_pieces(mosaic, 0, pieces, regions, 6));
        Assert.Equal((0, 1, (byte)1, (byte)2), (pieces[0], pieces[5], regions[0], regions[5]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void An_edit_and_what_reads_it_refuse_null_pointers_masks_objects_a_rectangle_off_the_map_and_a_wrong_length()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        Assert.Equal(LoumStatus.Ok, New(3, 2, 1, costs, 6, 1, &mosaic));
        var past = stackalloc ulong[6] { 1UL << 25, 0, 0, 0, 0, 0 }; // a bit past five by five
        var objects = stackalloc int[] { 500, 500, 0 }; // of a kind the mosaic hasn't
        var read = stackalloc byte[6];
        var hashes = stackalloc ulong[1];
        int count = -5,
            tiles = -5;
        long took = -5;
        ulong before = 0,
            after = 0;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_tables_hash(mosaic, 0, &before));

        LoumStatus[] statuses =
        [
            Edit(mosaic, 0, 0, 3, 2, null, 6),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, past, 6, null, 0),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 6, null, 0),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, past, 5, null, 0),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, objects, 3),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, objects, 2),
            RawNative.loum_mosaic_edit(mosaic, 0, 0, 3, 2, costs, 6, null, 0, null, 3),
            Edit(mosaic, -1, 0, 3, 2, costs, 6),
            Edit(mosaic, 0, -1, 3, 2, costs, 6),
            Edit(mosaic, 0, 0, 0, 2, costs, 0),
            Edit(mosaic, 0, 0, 3, 0, costs, 0),
            Edit(mosaic, 1, 0, 3, 2, costs, 6), // a column past the map's last
            Edit(mosaic, 0, 1, 3, 2, costs, 6),
            Edit(mosaic, int.MaxValue, 0, int.MaxValue, 1, costs, int.MaxValue),
            Edit(mosaic, 0, 0, 3, 2, costs, 5),
            Edit(mosaic, 0, 0, 3, 2, costs, -6),
            RawNative.loum_mosaic_rebuilt(mosaic, 1, &tiles, &took, &took),
            RawNative.loum_mosaic_rebuilt(mosaic, -1, &tiles, &took, &took),
            RawNative.loum_mosaic_rebuilt(mosaic, 0, null, &took, &took),
            RawNative.loum_mosaic_rebuilt(mosaic, 0, &tiles, null, &took),
            RawNative.loum_mosaic_rebuilt(mosaic, 0, &tiles, &took, null),
            RawNative.loum_mosaic_storage_hashes(mosaic, 1, hashes, 1, &count),
            RawNative.loum_mosaic_storage_hashes(mosaic, 0, null, 1, &count),
            RawNative.loum_mosaic_storage_hashes(mosaic, 0, hashes, -1, &count),
            RawNative.loum_mosaic_storage_hashes(mosaic, 0, hashes, 1, null),
            RawNative.loum_mosaic_costs(mosaic, 1, read, 6), // a kind of movement the map hasn't
            RawNative.loum_mosaic_costs(mosaic, -1, read, 6),
            RawNative.loum_mosaic_costs(mosaic, 0, null, 6),
            RawNative.loum_mosaic_costs(mosaic, 0, read, 5),
            RawNative.loum_mosaic_costs(mosaic, 0, read, 7),
        ];

        Assert.All(statuses, static status => Assert.Equal(LoumStatus.BadArgument, status));
        Assert.Equal((-5, -5, -5L), (count, tiles, took));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_tables_hash(mosaic, 0, &after));
        Assert.Equal(before, after); // a refused edit changes nothing
        // And answered: an edit of the whole map, its costs read back, its one storage tile's hash.
        costs[4] = 0;
        Assert.Equal(LoumStatus.Ok, Edit(mosaic, 0, 0, 3, 2, costs, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_rebuilt(mosaic, 0, &tiles, &took, &took));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_costs(mosaic, 0, read, 6));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_storage_hashes(mosaic, 0, null, 0, &count));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_storage_hashes(mosaic, 0, hashes, 1, &count));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_tables_hash(mosaic, 0, &after));
        Assert.Equal((1, 1, (byte)0, (byte)1), (tiles, count, read[4], read[5]));
        Assert.NotEqual(before, after);
        Assert.NotEqual(0UL, hashes[0]);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void Objects_read_back_as_many_as_the_room_holds_and_a_count_of_all()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[6] { 1, 1, 1, 1, 1, 1 };
        var shapes = stackalloc int[] { 1, 1, 3, 0, 0, 100, 0, 0, 100 };
        var objects = stackalloc int[] { 500, 500, 0, 2_500, 1_500, 0 };
        var radii = stackalloc int[] { 0 };
        Assert.Equal(LoumStatus.Ok, Standing(costs, 5, null, 0, 1, shapes, 9, objects, 6, radii, &mosaic));
        var read = stackalloc int[3];
        var count = -5;

        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_objects(mosaic, read, 1, &count));

        Assert.Equal((2, 500, 500, 0), (count, read[0], read[1], read[2]));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
    }

    [Fact]
    public void A_handle_never_made_or_freed_is_no_mosaic()
    {
        ulong mosaic = 0;
        var costs = stackalloc byte[1] { 1 };
        Assert.Equal(LoumStatus.Ok, New(1, 1, 1, costs, 1, 1, &mosaic));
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
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic_box(handle, 0, 0, 0, 0, 0, &count, &count, &count, &count)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_tables_hash(handle, 0, &hash));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_pieces(handle, 0, null, null, 0));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_portals(handle, 0, null, 0, &count));
            Assert.Equal(LoumStatus.BadMosaic, Edit(handle, 0, 0, 1, 1, costs, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_rebuilt(handle, 0, &count, &cost, &cost));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_storage_hashes(handle, 0, &hash, 1, &count));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_costs(handle, 0, costs, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_clear(handle, 0, 0, 0, 0, 0, &count));
            Assert.Equal(
                LoumStatus.BadMosaic,
                RawNative.loum_mosaic_leaf_pieces(handle, 0, 0, 0, null, null, 0, &count)
            );
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_masks(handle, &hash, 1));
            Assert.Equal(LoumStatus.BadMosaic, RawNative.loum_mosaic_objects(handle, null, 0, &count));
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
            Assert.Equal(LoumStatus.Ok, New(1, 1, 1, costs, 1, 1, &mosaic));
            Assert.True(handles.Add(mosaic));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_mosaic_free(mosaic));
        }
    }
}
