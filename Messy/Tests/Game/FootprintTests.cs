using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The footprints (decisions 435, 437, 444 and 445): trunks and boulders standing anywhere to the milli-tile, each
/// masking the sub-tiles its shapes cover there, N a side, on the map; at 2, 4, 5 and 8 sub-tiles a side. Under JPSW a
/// masked tile is crossed by nothing, whole, an order onto it moved as one onto rock is (decisions 433 and 440); under
/// the Mosaic (m5b, decision 460) a point is closed only where its sub-tile is blocked, an order onto one moved to the
/// nearest free sub-tile, and walkers thread between trunks.
/// </summary>
public sealed class FootprintTests
{
    // A trunk, a diamond 150 milli-tiles each way, the centre sub-tile at five; a boulder, a square 500 a side, nine at
    // five; a log lying along x, a bar 1000 long and 100 tall, from 1100 before its origin to 100 before it.
    private static (string Key, Shapes? Shapes)[] Table() =>
        [
            ("tree", Shape((-150, 0), (0, -150), (150, 0), (0, 150))),
            ("boulder", Shape((-250, -250), (250, -250), (250, 250), (-250, 250))),
            ("log", Shape((-1_100, -50), (-100, -50), (-100, 50), (-1_100, 50))),
            ("bush", null),
        ];

    // One shape of one ring.
    private static Shapes Shape(params (int X, int Y)[] ring) =>
        new([
            [ring],
        ]);

    // Messy's five sub-tiles a side.
    internal static readonly MessyObjects Objects = new(5, Table());

    private const int Tree = 0,
        Boulder = 1,
        Log = 2,
        Bush = 3;

    private static readonly int Walk = MovementTests.Terrains.Kind(MessyTerrains.Walk);

    // `bare`, its terrain as it is, with `placed` on it.
    internal static MessyMap With(MessyMap bare, params PlacedObject[] placed) => With(Objects, bare, placed);

    private static MessyMap With(MessyObjects objects, MessyMap bare, params PlacedObject[] placed) =>
        new(bare.Terrains, bare.Size, bare.Tiles.ToArray(), objects, placed);

    // All grass, 64 tiles a side, with `placed` on it.
    private static MessyMap Grass(params PlacedObject[] placed) => With(MovementTests.Grid(64), placed);

    // An object of the table at `place` standing at (x, y), in milli-tiles.
    private static PlacedObject At(int x, int y, int place) => new(new Position(x, y), place);

    // An object of the table at `place` standing at tile (x, y)'s centre.
    private static PlacedObject OnTile(int x, int y, int place) => new(MessyMap.Centre(x, y), place);

    private static ulong Bit(int sx, int sy) => TileMasks.Bit(5, sx, sy);

    [Fact]
    public void A_footprint_masks_the_sub_tiles_its_shapes_cover_where_it_stands()
    {
        var map = Grass(OnTile(10, 5, Tree), At(20_500, 5_500, Boulder), At(30_500, 5_500, Log));

        Assert.Equal(5, map.SubTiles);
        Assert.Equal(Bit(2, 2), map.Mask(10, 5));
        Assert.Equal(TileMasks.Of(5, ".....", ".xxx.", ".xxx.", ".xxx.", ".....")[0, 0], map.Mask(20, 5));
        // The log from 29,400 to 30,400 along x, at 5,500 along y: the centres of tile 29's last three columns and of
        // tile 30's first two, in their middle row.
        Assert.Equal(Bit(2, 2) | Bit(3, 2) | Bit(4, 2), map.Mask(29, 5));
        Assert.Equal(Bit(0, 2) | Bit(1, 2), map.Mask(30, 5));
        Assert.Equal(0UL, map.Mask(31, 5));
        Assert.Equal(0UL, map.Mask(10, 6));
        Assert.Equal([OnTile(10, 5, Tree), At(20_500, 5_500, Boulder), At(30_500, 5_500, Log)], map.Placed.ToArray());
        Assert.Equal(["tree", "boulder", "log", "bush"], map.Objects.Keys);
    }

    [Fact]
    public void A_footprint_follows_its_point_to_the_milli_tile()
    {
        // At the centre of sub-tile (0, 4): that sub-tile only; on the border of tiles 9 and 10, a sub-tile of each.
        var corner = Grass(At(10_100, 5_900, Tree));
        var border = Grass(At(10_000, 5_500, Tree));

        Assert.Equal(Bit(0, 4), corner.Mask(10, 5));
        Assert.Equal((Bit(4, 2), Bit(0, 2)), (border.Mask(9, 5), border.Mask(10, 5)));
        // Both crossed by nothing on a map no walk routes, as under JPSW (decision 433).
        Assert.Equal((0, 0), (border.Cost(Walk, 9, 5), border.Cost(Walk, 10, 5)));
    }

    [Fact]
    public void Footprints_on_one_tile_join_and_one_past_the_maps_edge_is_cut_there()
    {
        var map = Grass(OnTile(7, 7, Tree), OnTile(7, 7, Boulder), At(500, 3_500, Log));

        Assert.Equal(
            Bit(1, 1) | Bit(2, 1) | Bit(3, 1) | Bit(1, 2) | Bit(2, 2) | Bit(3, 2) | Bit(1, 3) | Bit(2, 3) | Bit(3, 3),
            map.Mask(7, 7)
        );
        Assert.Equal(Bit(0, 2) | Bit(1, 2), map.Mask(0, 3)); // its other half off the map
    }

    [Fact]
    public void A_map_object_without_a_footprint_masks_nothing()
    {
        var map = Grass(OnTile(4, 4, Bush));

        Assert.Equal(0UL, map.Mask(4, 4));
        Assert.Equal(1, map.Cost(Walk, 4, 4));
    }

    [Fact]
    public void A_placed_object_off_the_map_or_of_no_map_object_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(64_000, 0, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(0, -1, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(0, 64_000, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(-1, 0, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(0, 0, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(At(0, 0, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass().Mask(64, 0));
        Grass(At(63_999, 63_999, Tree)); // its last milli-tile
    }

    [Fact]
    public void A_masked_tile_is_costed_by_its_terrain_for_the_routes_and_crossed_whole_by_nothing_under_jpsw()
    {
        // The routes get its terrain's cost and its mask beside it (decision 457): JPSW blocks it whole (decision 433).
        using var sim = MovementTests.New(out var map, map: Grass(OnTile(10, 5, Tree)), search: Search.Jpsw);

        Assert.Equal(1, map.Costs()[(Walk * 64 * 64) + (5 * 64) + 10]);
        Assert.Equal(0, map.Cost(Walk, 10, 5));
        Assert.Equal(0, map.Costs(Walk)[(5 * 64) + 10]);
        Assert.Equal(0, map.Cost(Walk, new Position(10_100, 5_100))); // beside the trunk: the tile whole
        Assert.Equal(1, map.Cost(Walk, 11, 5));
        Assert.False(SimColumns.Maps(sim)[0].Reaches(Walk, new MapPoint(500, 500), new MapPoint(10_100, 5_100)));
    }

    [Fact]
    public void Under_the_mosaic_a_point_on_a_masked_tile_is_closed_only_where_its_sub_tile_is_blocked()
    {
        // Decision 460: the tile is its terrain's, its trunk's sub-tile alone closed; the routes reach beside it.
        using var sim = MovementTests.New(out var map, map: Grass(OnTile(10, 5, Tree)), search: Search.Mosaic);
        var routes = SimColumns.Maps(sim)[0];

        Assert.Equal(1, map.Cost(Walk, 10, 5));
        Assert.Equal(0, map.Cost(Walk, new Position(10_500, 5_500))); // on the trunk's sub-tile
        Assert.Equal(1, map.Cost(Walk, new Position(10_100, 5_100))); // beside it, on the same tile
        Assert.True(routes.Reaches(Walk, new MapPoint(500, 500), new MapPoint(10_100, 5_100)));
        Assert.False(routes.Reaches(Walk, new MapPoint(500, 500), new MapPoint(10_500, 5_500)));
    }

    [Fact]
    public void No_unit_starts_on_a_masked_tile()
    {
        // Every tile within four of the centre a tree's: the units start beyond them.
        var trees = new List<PlacedObject>();
        for (var y = 28; y <= 36; y++)
        {
            for (var x = 28; x <= 36; x++)
                trees.Add(OnTile(x, y, Tree));
        }
        using var sim = MovementTests.New(out var map, map: Grass([.. trees]));
        var look = MovementTests.Look.On(sim);

        Assert.All(look.Units(), unit => Assert.Equal(0UL, map.Mask(unit.At.X / 1_000, unit.At.Y / 1_000)));
        Assert.All(map.SpawnPlaces(), at => Assert.Equal(0UL, map.Mask(at.X / 1_000, at.Y / 1_000)));
    }

    // Where unit 0 is sent by an order to `to` on `map`: its goal once the order ran, and what was rejected.
    private static (Position Goal, int Rejected) Sent(MessyMap map, Position to, Search search = Search.Mosaic)
    {
        using var sim = MovementTests.New(map: map, search: search);
        var look = MovementTests.Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, to));
        sim.Step();
        return (look.Units()[0].Walk.Goal, look.Rejected.Count);
    }

    [Theory]
    [InlineData(40_500, 32_500)] // on the trunk's own sub-tile
    [InlineData(40_600, 32_600)] // on a corner of it
    [InlineData(40_875, 32_875)] // beside it, on the same tile
    public void Under_jpsw_an_order_onto_a_trees_tile_goes_where_one_onto_rock_there_would(int x, int y)
    {
        // Decision 440: moved to the nearest place crossed, never refused, the tile whole (decision 433).
        var to = new Position(x, y);
        var rock = MovementTests.Grid(64, static (tx, ty) => (tx, ty) == (40, 32));

        var onTree = Sent(Grass(OnTile(40, 32, Tree)), to, Search.Jpsw);

        Assert.Equal((Sent(rock, to, Search.Jpsw).Goal, 0), onTree);
        Assert.NotEqual((40, 32), (onTree.Goal.X / 1_000, onTree.Goal.Y / 1_000)); // off the tree's tile
    }

    [Fact]
    public void Under_the_mosaic_a_unit_sent_anywhere_round_two_trunks_arrives_touching_neither()
    {
        // Decisions 440, 454 and 460: a goal off its leaf's centre beside a trunk, or on a trunk, a boulder off its
        // tile's centre among them. Each order, from where the last left the unit, ends where the unit stands still on
        // its goal, a point no shape covers, and no tick finds it on one.
        var placed = new[] { OnTile(40, 32, Tree), At(41_603, 33_278, Boulder) };
        var map = Grass(placed);
        using var sim = MovementTests.New(map: map, search: Search.Mosaic);
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        for (var y = 31_150; y < 35_000; y += 350)
        {
            for (var x = 39_150; x < 43_000; x += 350)
            {
                sim.Send(0, new MoveUnit(unit, new Position(x, y)));
                var arrived = false;
                for (var tick = 0; tick < 600 && !arrived; tick++)
                {
                    sim.Step();
                    var (_, at, walk) = look.Units()[0];
                    Assert.False(Covered(placed, at), $"Sent to {x},{y}: on a shape at {at}, tick {sim.Tick}.");
                    arrived = at == walk.Goal && walk.Left == 0 && tick > MovementTests.Delay;
                }
                Assert.True(
                    arrived,
                    $"Sent to {x},{y}: still at {look.Units()[0].At}, its goal {look.Units()[0].Walk.Goal}."
                );
                Assert.Empty(look.Rejected); // taken, never refused (decision 440): a refusal would stand as arrived
            }
        }
    }

    // The centre of the cell of `map` `point` is on: its sub-tile's on a tile with a mask, floored to the milli-tile,
    // else its tile's.
    private static Position CentreOf(MessyMap map, Position point)
    {
        var side = map.Mask(point.X / 1_000, point.Y / 1_000) == 0 ? 1_000 : 1_000 / map.SubTiles;
        return new((point.X / side * side) + (side / 2), (point.Y / side * side) + (side / 2));
    }

    // True when a shape of one of `placed` covers `point`.
    private static bool Covered(PlacedObject[] placed, Position point) =>
        placed
            .AsValueEnumerable()
            .Any(o => Objects.Shapes(o.Entry)?.Covers(point.X - o.At.X, point.Y - o.At.Y) == true);

    [Theory]
    [InlineData(40_500, 32_500, 40_700, 32_500)] // on the trunk's own sub-tile: to the nearest free one, east first
    [InlineData(40_600, 32_600, 40_600, 32_600)] // on a corner of it, the free sub-tile's: where it is
    [InlineData(40_875, 32_875, 40_875, 32_875)] // beside it, on the same tile: where it is
    public void Under_the_mosaic_an_order_onto_a_trees_tile_goes_to_the_nearest_free_sub_tile(
        int x,
        int y,
        int goalX,
        int goalY
    )
    {
        // Decisions 440 and 460: a click on the trunk goes to the nearest free sub-tile, never refused. The trunk's is
        // the middle one, from 40,400 to 40,599 each way: 40,600 along x and along y are as near, the lower row first;
        // but the diamond covers 40,600, which no line comes to (decision 454), so it's that sub-tile's centre.
        var placed = OnTile(40, 32, Tree);
        var map = Grass(placed);

        var sent = Sent(map, new Position(x, y), Search.Mosaic);

        Assert.Equal((new Position(goalX, goalY), 0), sent);
        var nearest = NearestOpen(map, new Position(x, y));
        Assert.Equal(sent.Goal, Covered([placed], nearest) ? CentreOf(map, nearest) : nearest);
    }

    // The point of a free sub-tile, or of a tile no footprint touches, of `map` nearest `point`, by every one of them
    // within three tiles: the lower tile, then the lower sub-tile row by row, when two are as near. Grass everywhere.
    private static Position NearestOpen(MessyMap map, Position point)
    {
        var (bestKey, bestDistance, best) = (long.MaxValue, long.MaxValue, point);
        var side = 1_000 / map.SubTiles;
        for (var ty = (point.Y / 1_000) - 3; ty <= (point.Y / 1_000) + 3; ty++)
        {
            for (var tx = (point.X / 1_000) - 3; tx <= (point.X / 1_000) + 3; tx++)
            {
                var mask = map.Mask(tx, ty);
                var leaves = mask == 0 ? 1 : map.SubTiles * map.SubTiles;
                for (var sub = 0; sub < leaves; sub++)
                {
                    if (mask != 0 && (mask & (1UL << sub)) != 0)
                        continue;
                    var (left, top, size) =
                        mask == 0
                            ? (tx * 1_000, ty * 1_000, 1_000)
                            : (
                                (tx * 1_000) + (sub % map.SubTiles * side),
                                (ty * 1_000) + (sub / map.SubTiles * side),
                                side
                            );
                    var nearest = new Position(
                        Math.Clamp(point.X, left, left + size - 1),
                        Math.Clamp(point.Y, top, top + size - 1)
                    );
                    long dx = nearest.X - point.X,
                        dy = nearest.Y - point.Y;
                    var key = ((((long)ty * map.Size) + tx) * 64) + sub;
                    var distance = (dx * dx) + (dy * dy);
                    if (distance < bestDistance || (distance == bestDistance && key < bestKey))
                        (bestKey, bestDistance, best) = (key, distance, nearest);
                }
            }
        }
        return best;
    }

    // A walker sent past a wall of `objects`' map object 0 down column 40 but at row 10, each standing at `offset` from
    // its tile's corner: it gets there, nothing refused, never on a closed point. Under JPSW through the gap, never on a
    // masked tile; under the Mosaic between the objects when `between`, crossing the column away from the gap (decision
    // 460), else through it. It crosses where its walk crosses the line its objects stand on, between two ticks' points:
    // through the gap between the objects of rows 9 and 11, or between two others. Not the tiles it stands on, since a
    // turn's cut near the gap (decision 468) may take it over the open sub-tiles of a tile of the column a row off the
    // gap, which is no crossing.
    private static void RoundTheWall(MessyObjects objects, Search search, (int X, int Y) offset, bool between = true)
    {
        var trees = new List<PlacedObject>();
        for (var y = 0; y < 64; y++)
        {
            if (y != 10)
                trees.Add(At((40 * 1_000) + offset.X, (y * 1_000) + offset.Y, 0));
        }
        using var sim = MovementTests.New(
            out var map,
            map: With(objects, MovementTests.Grid(64), [.. trees]),
            search: search
        );
        var look = MovementTests.Look.On(sim);
        var (unit, _, _) = look.Units()[0];
        var goal = new Position(50_500, 32_500);

        sim.Send(0, new MoveUnit(unit, goal));
        var ticks = 0;
        var line = (40 * 1_000) + offset.X;
        var throughGap = new List<bool>(); // each time it crossed the line: through the gap, or not
        var before = look.Units()[0].At;
        while (look.Units()[0].At != goal && ticks < 3_000)
        {
            sim.Step();
            ticks++;
            var at = look.Units()[0].At;
            if (search == Search.Jpsw)
                Assert.Equal(0UL, map.Mask(at.X / 1_000, at.Y / 1_000)); // never on a masked tile
            Assert.NotEqual(0, map.Cost(Walk, at)); // never on a blocked sub-tile
            if (Math.Sign(before.X - line) != Math.Sign(at.X - line))
            {
                var y = before.Y + ((long)(at.Y - before.Y) * (line - before.X) / (at.X - before.X));
                throughGap.Add(y > (9 * 1_000) + offset.Y && y < (11 * 1_000) + offset.Y);
            }
            before = at;
        }

        Assert.Equal(goal, look.Units()[0].At);
        Assert.NotEmpty(throughGap);
        if (search == Search.Jpsw || !between)
            Assert.All(throughGap, static through => Assert.True(through)); // through the gap alone
        else
            Assert.DoesNotContain(true, throughGap); // between the objects, the gap far off its way
        Assert.Empty(look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_goes_round_a_wall_of_trees_through_its_one_gap(Search search) =>
        RoundTheWall(Objects, search, (500, 500));

    // A square of 600 a side: it covers a centre at every size, 2 to 8 sub-tiles a side.
    private static MessyObjects Squares(int n) =>
        new(n, [("square", Shape((-300, -300), (300, -300), (300, 300), (-300, 300)))]);

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void At_every_sub_tiles_a_side_a_map_masks_orders_go_round_and_walkers_go_round(int n)
    {
        // Decision 445: every size, every way it's used. Off a tile's centre, so the square crosses into its neighbours.
        var objects = Squares(n);
        var at = new Position(40_350, 32_800);
        var map = With(objects, MovementTests.Grid(64), new PlacedObject(at, 0));
        var footprint = objects.Footprint(0, at)!; // !: it covers a centre at every size

        Assert.Equal(n, map.SubTiles);
        for (var ty = 31; ty <= 34; ty++)
        {
            for (var tx = 38; tx <= 42; tx++)
            {
                Assert.Equal(footprint.Mask(tx, ty), map.Mask(tx, ty));
                Assert.Equal(footprint.Mask(tx, ty) == 0 ? 1 : 0, map.Cost(Walk, tx, ty));
            }
        }
        Assert.Equal(Loum.Values.Footprints.Of(n, objects.Shapes(0)!, (at.X, at.Y)), footprint); // !: it has shapes
        Assert.NotEqual(0UL, map.Mask(40, 32));
        // An order onto it goes, under JPSW, where one onto rock on the tiles it masks would; under the Mosaic to the
        // nearest free sub-tile or tile (decision 460), its centre where the square covers its nearest point, on its
        // edge.
        var rock = MovementTests.Grid(64, (tx, ty) => footprint.Mask(tx, ty) != 0);
        Assert.Equal((Sent(rock, at, Search.Jpsw).Goal, 0), Sent(map, at, Search.Jpsw));
        var nearest = NearestOpen(map, at);
        var covered = objects.Shapes(0)!.Covers(nearest.X - at.X, nearest.Y - at.Y); // !: as above
        Assert.Equal((covered ? CentreOf(map, nearest) : nearest, 0), Sent(map, at, Search.Mosaic));
        RoundTheWall(objects, Search.Jpsw, (350, 450)); // each within its tile, so the gap stays open
        // Under the Mosaic each leaves a row of sub-tiles open between it and the next, but at two a side, where both
        // rows' centres are under it: there only the gap is left.
        RoundTheWall(objects, Search.Mosaic, (350, 450), between: n != 2);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(8, false)]
    [InlineData(2, true)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    [InlineData(8, true)]
    public void At_every_sub_tiles_a_side_walkers_cut_or_wrap_their_turns_between_posts_touching_none(int n, bool wrap)
    {
        // Decision 468 under the Mosaic: posts 180 milli-tiles a side on every other tile of a block round the start,
        // each off its tile's centre, so the routes through the block turn round them at sub-tiles' centres. A unit
        // sent to points across the block, each from where the last left it: every line it walks, its turns' cuts
        // among them, sampled every milli-tile, and each tick's point, touches no post; and it cuts turns. Wrapped
        // round the posts and their sub-tiles' corners (decision 470), the same, and it bends hugging them, a point it
        // walks to within 2 milli-tiles of a post or a blocked sub-tile each way.
        var objects = new MessyObjects(n, [("post", Shape((-90, -90), (90, -90), (90, 90), (-90, 90)))]);
        var posts = new List<PlacedObject>();
        for (var y = 26; y <= 40; y++)
        {
            for (var x = 26; x <= 40; x++)
            {
                if ((x + y) % 2 == 0)
                    posts.Add(At((x * 1_000) + 300, (y * 1_000) + 650, 0));
            }
        }
        PlacedObject[] placed = [.. posts];
        var map = With(objects, MovementTests.Grid(64), placed);
        using var sim = MovementTests.New(map: map, search: Search.Mosaic, wraps: wrap);
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        int cuts = 0,
            hugs = 0;
        foreach (
            var to in new Position[]
            {
                new(39_200, 37_100),
                new(27_400, 28_100),
                new(38_900, 27_300),
                new(27_300, 39_800),
            }
        )
        {
            sim.Send(0, new MoveUnit(unit, to));
            var points = new List<Position> { look.Units()[0].At };
            for (var tick = 0; tick < 1_000; tick++)
            {
                sim.Step();
                var (_, at, walk) = look.Units()[0];
                Assert.False(Covers(objects, placed, at), $"Sent to {to}: on a post at {at}, tick {sim.Tick}.");
                foreach (var point in new[] { walk.Next, walk.Cut1, walk.Cut2, walk.Cut3 }[..(1 + walk.CutsLeft)])
                {
                    if (!points.AsValueEnumerable().TakeLast(4).Contains(point))
                        points.Add(point);
                }
                cuts += walk.CutsLeft > 0 ? 1 : 0;
                if (at == walk.Goal && walk.Left == 0 && tick > MovementTests.Delay)
                    break;
            }
            Assert.Equal(look.Units()[0].Walk.Goal, look.Units()[0].At);
            foreach (var point in points)
            {
                foreach (var (x, y) in new[] { (-2, -2), (2, -2), (-2, 2), (2, 2) })
                {
                    var near = new Position(point.X + x, point.Y + y);
                    if (map.Cost(walks, near) == 0 || Covers(objects, placed, near))
                    {
                        hugs++;
                        break;
                    }
                }
            }
            for (var i = 1; i < points.Count; i++)
            {
                var (from, onto) = (points[i - 1], points[i]);
                long dx = onto.X - from.X,
                    dy = onto.Y - from.Y;
                var steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                for (var step = 0L; step <= steps; step++)
                {
                    var at = new Position((int)(from.X + (dx * step / steps)), (int)(from.Y + (dy * step / steps)));
                    Assert.False(
                        Covers(objects, placed, at),
                        $"Sent to {to}: the line {from} to {onto} comes to {at}."
                    );
                }
            }
        }
        Assert.Empty(look.Rejected);
        if (wrap)
            Assert.True(hugs > 0, "No turn wrapped.");
        else
            Assert.True(cuts > 0, "No turn cut.");
    }

    // True when a shape of `objects`' standing as `placed` covers `point`.
    private static bool Covers(MessyObjects objects, PlacedObject[] placed, Position point) =>
        placed
            .AsValueEnumerable()
            .Any(o => objects.Shapes(o.Entry)?.Covers(point.X - o.At.X, point.Y - o.At.Y) == true);

    // Decisions 462 and 465: a post, a square 80 milli-tiles a side round the map's middle tile's centre, at `n` a side,
    // under no sub-tile's centre at 2, 4 and 8. Before, the tile was one leaf whose centre lay in the post: no step
    // left it, units started on it, and JPSW was given its mask as any.
    private static MessyMap Post(int n) =>
        With(
            new MessyObjects(n, [("post", Shape((-40, -40), (40, -40), (40, 40), (-40, 40)))]),
            MovementTests.Grid(64),
            new PlacedObject(MessyMap.Centre(32, 32), 0)
        );

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void At_an_even_size_a_tile_whose_centre_a_shape_covers_is_cut_with_mask_0(int n) =>
        Assert.Equal((true, 0UL), (Post(n).Cut(32, 32), Post(n).Mask(32, 32)));

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void No_unit_starts_on_a_tile_cut_by_its_centre(int n)
    {
        var map = Post(n);
        using var sim = MovementTests.New(map: map);

        Assert.DoesNotContain(MessyMap.Centre(32, 32), map.SpawnPlaces());
        Assert.All(
            MovementTests.Look.On(sim).Units(),
            unit => Assert.NotEqual((32, 32), (unit.At.X / 1_000, unit.At.Y / 1_000))
        );
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Under_the_mosaic_a_tile_cut_by_its_centre_is_its_sub_tiles_all_open_and_reached(int n)
    {
        using var sim = MovementTests.New(out var map, map: Post(n), search: Search.Mosaic);
        var corner = new Position(32_000 + (500 / n), 32_000 + (500 / n)); // its first sub-tile's centre, floored

        Assert.Equal(1, map.Cost(Walk, 32, 32));
        Assert.Equal(corner, map.CellCentre(new Position(32_010, 32_010)));
        Assert.True(SimColumns.Maps(sim)[0].Reaches(Walk, new MapPoint(500, 500), new MapPoint(corner.X, corner.Y)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void Under_jpsw_a_tile_cut_by_its_centre_is_whole_and_open(int n)
    {
        using var sim = MovementTests.New(out var map, map: Post(n), search: Search.Jpsw);

        Assert.Equal(1, map.Cost(Walk, 32, 32));
        Assert.Equal(MessyMap.Centre(32, 32), map.CellCentre(new Position(32_010, 32_010)));
        Assert.True(SimColumns.Maps(sim)[0].Reaches(Walk, new MapPoint(500, 500), new MapPoint(32_010, 32_010)));
    }

    // A slab, 20 milli-tiles wide and 160 tall; and a pen, a square ring 120 a side round a hole 80 a side. Neither
    // covers a sub-tile's centre where the tests below stand them.
    private static readonly MessyObjects Walls = new(
        5,
        [
            ("slab", Shape((-10, -80), (10, -80), (10, 80), (-10, 80))),
            (
                "pen",
                new Shapes([
                    [
                        [(-60, -60), (60, -60), (60, 60), (-60, 60)],
                        [(-40, -40), (40, -40), (40, 40), (-40, 40)],
                    ],
                ])
            ),
        ]
    );

    // The walk on `map`, with the map's system that holds its routes (decision 507), on a sim of its own with no unit:
    // what a test asks the way of; its waypoints coming `delay` ticks after they're asked.
    private static MovementSystem WalkOn(Sim sim, MessyMap map, int delay = MovementSystem.SearchDelay)
    {
        MapSystem? mapping = null;
        sim.Add(setup => mapping = new MapSystem(setup, map, saved: false));
        var made = mapping!; // !: Add ran the factory
        MovementSystem? walking = null;
        sim.Add(setup => walking = new MovementSystem(setup, made, delay));
        return walking!; // !: Add ran the factory
    }

    [Fact]
    public void A_walker_cut_off_from_its_way_and_its_cells_centre_steps_to_the_nearest_centre_it_sees()
    {
        // Decision 463: a slab between a unit standing in the west of tile (10, 5) and the tile's centre, the way east
        // to its goal past the slab's far side. It walks to tile (9, 5)'s centre, the nearest it sees, never through
        // the slab, and asks on from there. Before, it walked to the tile's centre through the slab.
        var map = With(Walls, MovementTests.Grid(64), At(10_340, 5_500, 0));
        using var sim = new Sim(1, GameDataFileTests.Points, SimStart.Empty, 1);
        var walk = WalkOn(sim, map);
        var from = new Position(10_320, 5_500);

        var next = walk.NextWaypoint(from, new Position(20_500, 5_500), Walk);

        Assert.False(MovementSystem.Straight(map, Walk, from, map.CellCentre(from), out _)); // the slab between
        Assert.Equal(new Position(9_500, 5_500), next);
        Assert.True(MovementSystem.Straight(map, Walk, from, new Position(9_500, 5_500), out _));
    }

    [Theory]
    [InlineData(MovementSystem.SearchDelay, 1)]
    [InlineData(20, 2)]
    public void A_walker_pulled_to_its_cells_centre_on_a_leg_shorter_than_the_delay_holds_the_point_it_goes_on_to(
        int delay,
        int given
    )
    {
        // A walker in the south-west of tile (10, 5), sent north-east: the straight line to its goal crosses the slab,
        // so its waypoint is its cell's centre, the tile's, 581 milli-tiles off, 2,324 effort, none of the answer's
        // turns. At a delay of 20 ticks that leg is shorter than the delay: the walk holds the point the answer pulls on
        // to from the centre, the goal, and walks on to it with no wait (decision 416 as amended, #311); the way it
        // takes, `Given`, is what `Take` holds. At the game's delay, 2 ticks, it isn't, and nothing is held: the way
        // on is asked from the centre, in time.
        var map = With(Walls, MovementTests.Grid(64), At(10_340, 5_500, 0));
        using var sim = new Sim(1, GameDataFileTests.Points, SimStart.Empty, 1);
        var walk = WalkOn(sim, map, delay);
        var from = new Position(10_005, 5_805);
        var goal = new Position(12_500, 3_500);
        var centre = map.CellCentre(from);
        Span<Position> points = stackalloc Position[TurnCuts.MostPoints];

        var count = walk.Given(from, goal, MovementTests.Goblin(map), points);

        Assert.False(MovementSystem.Straight(map, Walk, from, goal, out _)); // the slab between
        Assert.Equal(new Position(10_500, 5_500), centre);
        Assert.Equal((given, centre), (count, points[0]));
        if (count > 1)
            Assert.Equal(goal, points[1]);
    }

    [Fact]
    public void A_walker_that_sees_no_centre_round_it_stands_for_good()
    {
        // Decision 463: a pen round a unit standing in its hole, every line out of it crossing its walls: no way on,
        // so the walk stands it where it is, its goal let go, rather than walk it through.
        var map = With(Walls, MovementTests.Grid(64), At(10_200, 5_200, 1));
        using var sim = new Sim(1, GameDataFileTests.Points, SimStart.Empty, 1);
        var walk = WalkOn(sim, map);

        Assert.Null(walk.NextWaypoint(new Position(10_200, 5_200), new Position(20_500, 5_500), Walk));
        Assert.True(SimColumns.Maps(sim)[0].Reaches(Walk, new MapPoint(10_200, 5_200), new MapPoint(20_500, 5_500)));
    }

    // Decision 466's case, at eight sub-tiles a side (the review's repro): a rectangle whose east edge lies 62
    // milli-tiles past its point, the floored centre of a column of sub-tiles there (62 for 62.5); and a post, a square
    // 24 milli-tiles a side.
    internal static readonly MessyObjects Edged = new(
        8,
        [
            ("rectangle", Shape((-200, -200), (62, -200), (62, 200), (-200, 200))),
            ("post", Shape((-12, -12), (12, -12), (12, 12), (-12, 12))),
        ]
    );

    // The rectangle at the corner of tile (40, 32), its edge through (40_062, 32_062), the point the routes close that
    // tile's first sub-tile by; the post on the tile's last sub-tile's centre, so the tile is cut into its sub-tiles
    // whatever the rectangle blocks of it, the first a leaf of the routes of its own.
    internal static readonly PlacedObject[] EdgedPlaced =
    [
        new(new Position(40_000, 32_000), 0),
        new(new Position(40_937, 32_937), 1),
    ];

    // The steps of `sim` until its first unit stands on `goal`, its walk done: -1 when it doesn't within 600.
    private static int Arrives(Sim sim, MovementTests.Look look, Position goal)
    {
        for (var tick = 1; tick <= 600; tick++)
        {
            sim.Step();
            if (look.Units()[0].At == goal && look.Units()[0].Walk.Left == 0)
                return tick;
        }
        return -1;
    }

    [Fact]
    public void At_eight_an_order_onto_a_sub_tile_the_routes_close_by_its_floored_centre_goes_to_a_place_they_reach()
    {
        // Decisions 440 and 466: an order onto (40_062, 32_062), on the rectangle's edge, its sub-tile closed by the
        // routes. It goes to the nearest open sub-tile's nearest point, the one east, 63 milli-tiles on, clear of the
        // rectangle, and the unit arrives. Before, the mask left that sub-tile open, the order kept its point, and
        // the routes refused it Unreachable.
        using var sim = MovementTests.New(map: With(Edged, MovementTests.Grid(64), EdgedPlaced), search: Search.Mosaic);
        var look = MovementTests.Look.On(sim);

        sim.Send(0, new MoveUnit(look.Units()[0].Id, new Position(40_062, 32_062)));
        sim.Step();

        var goal = new Position(40_125, 32_062);
        Assert.Empty(look.Rejected);
        Assert.Equal(goal, look.Units()[0].Walk.Goal);
        Assert.True(Arrives(sim, look, goal) > 0, $"It never arrived: at {look.Units()[0].At}."); // by that order
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void At_eight_an_edit_moves_a_unit_off_its_tile_to_a_place_the_routes_reach_never_onto_one_they_close()
    {
        // Decisions 442 and 466: the first unit stands on tile (39, 32), 300 milli-tiles west of tile (40, 32), the
        // rectangle between; its column, three tiles, turned to rock. The nearest open place the mask left it was the
        // point of tile (40, 32)'s first sub-tile nearest it, inside the rectangle, so that sub-tile's centre, which
        // the routes close: it stood there for good. That sub-tile blocked now, it goes to the corner of the one two
        // rows down, which the routes reach, and takes an order from there.
        using var sim = MovementTests.New(map: With(Edged, MovementTests.Grid(64), EdgedPlaced), search: Search.Mosaic);
        var look = MovementTests.Look.On(sim);
        var west = new Position(39_700, 32_050);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, west));
        Assert.True(Arrives(sim, look, west) > 0, "It never reached tile (39, 32).");

        sim.Send(0, SetTerrain.Of(GameDataFileTests.Points, Terrains.Rock, 39, 31, 1, 3));
        sim.Step();

        var moved = new Position(40_000, 32_250);
        Assert.Equal((moved, MovementSystem.Standing(moved)), (look.Units()[0].At, look.Units()[0].Walk));
        Assert.True(SimColumns.Maps(sim)[0].Reaches(Walk, new MapPoint(moved.X, moved.Y), new MapPoint(500, 500)));
        sim.Send(0, new MoveUnit(look.Units()[0].Id, MessyMap.Centre(45, 32)));
        Assert.True(Arrives(sim, look, MessyMap.Centre(45, 32)) > 0, $"It never left: at {look.Units()[0].At}.");
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void The_generator_places_trees_and_boulders_anywhere_on_tiles_any_unit_stands_on_the_same_for_a_seed()
    {
        using var first = MovementTests.New(out var one, seed: 7);
        using var again = MovementTests.New(out var same, seed: 7);
        var objects = one.Objects;
        int tree = objects.Place(MapObjects.Tree),
            boulder = objects.Place(MapObjects.Boulder);

        Assert.Equal(5, one.SubTiles);
        Assert.Equal(one.Placed.ToArray(), same.Placed.ToArray());
        Assert.Contains(one.Placed.ToArray(), at => at.Entry == tree);
        Assert.Contains(one.Placed.ToArray(), at => at.Entry == boulder);
        var offCentre = 0;
        foreach (var placed in one.Placed)
        {
            var (x, y) = (placed.At.X / 1_000, placed.At.Y / 1_000);
            Assert.Contains(one.Terrains.Keys[one.At(x, y)], (string[])["grass", "dirt"]);
            offCentre += placed.At == MessyMap.Centre(x, y) ? 0 : 1;
            // What it blocks there is masked on the map, joined with what the others block.
            var footprint = objects.Footprint(placed.Entry, placed.At);
            if (footprint is null)
                continue;
            for (var ty = 0; ty < footprint.Masks.Height; ty++)
            {
                for (var tx = 0; tx < footprint.Masks.Width; tx++)
                {
                    int mx = footprint.From.X + tx,
                        my = footprint.From.Y + ty;
                    if (mx < 0 || my < 0 || mx >= one.Size || my >= one.Size)
                        continue;
                    var mask = footprint.Masks[tx, ty];
                    Assert.Equal(mask, one.Mask(mx, my) & mask);
                    // Each sub-tile it blocks closed under the Mosaic, the game's (decision 460).
                    for (var sub = 0; sub < 25; sub++)
                    {
                        if ((mask & (1UL << sub)) == 0)
                            continue;
                        var centre = new Position(
                            (mx * 1_000) + (sub % 5 * 200) + 100,
                            (my * 1_000) + (sub / 5 * 200) + 100
                        );
                        Assert.Equal(0, one.Cost(Walk, centre));
                    }
                }
            }
        }
        Assert.True(offCentre > one.Placed.Length / 2, "They stand anywhere on their tiles, not at their centres.");
        // About 5 % and 1 % of the tiles any unit stands on.
        var trees = one.Placed.ToArray().AsValueEnumerable().Count(at => at.Entry == tree);
        var boulders = one.Placed.ToArray().AsValueEnumerable().Count(at => at.Entry == boulder);
        Assert.InRange(trees, 100, 250);
        Assert.InRange(boulders, 10, 70);
    }

    // A system that only keeps its stream: what a map is generated from.
    private sealed class Drawing(SystemSetup setup) : ISystem
    {
        public SimRandom Random { get; } = setup.Random;

        public void Run(in Tick tick) { }
    }

    [Fact]
    public void A_generator_without_a_map_object_it_places_is_refused()
    {
        var terrains = MovementTests.Terrains;
        var lacking = new MessyObjects(5, [("tree", Objects.Shapes(Tree))]);
        var bare = new MessyObjects(5, [("tree", null), ("boulder", null)]);
        using var sim = new Sim(1, GameDataFileTests.Points, SimStart.Empty, 1);
        Drawing? drawing = null;
        sim.Add(setup => drawing = new Drawing(setup));
        var random = drawing!.Random; // !: Add ran the factory

        Assert.Contains(
            "places `boulder`",
            Assert.Throws<InvalidOperationException>(() => MessyMap.Generate(terrains, lacking, 8, random)).Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "places `tree`",
            Assert.Throws<InvalidOperationException>(() => MessyMap.Generate(terrains, bare, 8, random)).Message,
            StringComparison.Ordinal
        );
    }

    // A map of 64 tiles a side with every terrain on it: grass, dirt stripes, a pond of water, a ridge of rock.
    private static MessyMap Mixed() =>
        MovementTests.Map(
            64,
            static (x, y) =>
                (x, y) switch
                {
                    (>= 20 and <= 26, >= 20 and <= 24) => "water",
                    (>= 38 and <= 40, >= 10 and <= 40) when y != 25 => "rock",
                    _ when (x + (2 * y)) % 7 == 0 => "dirt",
                    _ => "grass",
                }
        );

    [Theory]
    [InlineData(Search.Mosaic, false, false, 2_904_562_263_364_715_982UL)]
    [InlineData(Search.Jpsw, false, false, 2_465_725_141_960_430_050UL)]
    [InlineData(Search.Mosaic, true, false, 17_329_882_840_674_274_911UL)]
    [InlineData(Search.Jpsw, true, false, 8_780_118_986_868_554_034UL)]
    [InlineData(Search.Mosaic, true, true, 12_051_474_389_062_806_760UL)]
    [InlineData(Search.Jpsw, true, true, 17_606_132_467_555_670_054UL)]
    public void A_map_without_footprints_walks_as_it_did_before_them(Search search, bool cut, bool wrap, ulong expected)
    {
        // Every unit sent across the map, every unit's position and walk after each of 400 ticks folded into one
        // number, written here from the build before m4: a map with no mask on it is walked exactly as before. (The
        // sim's own checksum holds the data's sections too, which m4 adds one to.) Under the Mosaic, written again
        // when short routes came to be searched in the box round their goal (decision 447), which changed them. With
        // its turns sharp, the walk before decision 468's cuts, still exactly; and with them, as they were written
        // when they came. Each unwrapped, the walk before decision 470's wraps; and wrapped, as written again when a
        // wrap whose bends would stand a milli-tile into a dirt stripe came to be cut instead (#263). And all written
        // again when Messy's systems moved to Messy.Game.Systems, their streams reseeded: the start's units stand
        // elsewhere; and again when they were renamed to <Responsibility>System (#354), reseeded once more.
        using var sim = MovementTests.New(map: Mixed(), search: search, cuts: cut ? null : TurnCuts.None, wraps: wrap);
        var look = MovementTests.Look.On(sim);
        var units = look.Units();
        for (var i = 0; i < units.Length; i++)
            sim.Send(0, new MoveUnit(units[i].Id, new Position(3_000 + (i * 4_321 % 58_000), 60_500 - (i * 977))));
        var walked = 14_695_981_039_346_656_037UL; // FNV-1a
        void Fold(long value)
        {
            walked ^= (ulong)value;
            walked *= 1_099_511_628_211UL;
        }
        for (var tick = 0; tick < 400; tick++)
        {
            sim.Step();
            foreach (var (id, at, walk) in look.Units())
            {
                Fold(id.Value);
                Fold(at.X);
                Fold(at.Y);
                Fold(walk.Goal.X);
                Fold(walk.Goal.Y);
                Fold(walk.Next.X);
                Fold(walk.Next.Y);
                Fold(walk.StepEnd.X);
                Fold(walk.StepEnd.Y);
                Fold(walk.Left);
                Fold(walk.Due);
            }
        }
        Assert.Equal(expected, walked);
    }
}

/// <summary>Orders onto a footprint's tile, moved off it, allocate nothing (CSharpRules X5): the native counts are process-wide, so alone.</summary>
[Collection(MovementAllocations.Name)]
public sealed class FootprintAllocationTests
{
    [Fact]
    public void A_tick_moving_orders_off_masks_allocates_nothing()
    {
        using var sim = MovementTests.New(
            map: FootprintTests.With(MovementTests.Grid(64), new PlacedObject(MessyMap.Centre(40, 32), 1))
        );
        Loum.TestSupport.CommandLogKit.Reserve(sim, 100_000); // decision 414: the log grows by doubling, all logging allocates
        var units = MovementTests.Ids(sim); // no watcher reading the rejections: its list would grow
        var turn = 0;
        void Send()
        {
            // Onto the boulder's tile, on and beside its sub-tiles, a goal each turn apart from the last.
            var to = turn++ % 2 == 0 ? new Position(40_400, 32_600) : new Position(40_950, 32_050);
            foreach (var unit in units)
                sim.Send(0, new MoveUnit(unit, to));
        }
        for (var warm = 0; warm < 2; warm++) // both goals once: the queue, the walk's scratch and the path workers grown
        {
            Send();
            MovementTests.Steps(sim, MovementTests.Delay + 1);
        }

        var moved = Allocated.By(
            () =>
            {
                Send();
                MovementTests.Steps(sim, MovementTests.Delay + 1);
            },
            times: 100
        );

        Assert.Equal((0L, 0L, 0L), moved);
        // Moved off the boulder's sub-tiles, every one: none rejected, each going to a free sub-tile beside them
        // (decision 460).
        var look = MovementTests.Look.On(sim);
        var map = SimColumns.Maps(sim)[0];
        Send();
        sim.Step();
        Assert.Empty(look.Rejected);
        Assert.All(
            look.Units(),
            unit =>
            {
                Assert.Equal((40, 32), (unit.Walk.Goal.X / 1_000, unit.Walk.Goal.Y / 1_000));
                var walk = MovementTests.Terrains.Kind(MessyTerrains.Walk);
                Assert.True(
                    map.Reaches(walk, new MapPoint(500, 500), new MapPoint(unit.Walk.Goal.X, unit.Walk.Goal.Y))
                );
            }
        );
    }
}
