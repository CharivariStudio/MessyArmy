using Loum.Core;
using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;
using Xunit.Abstractions;

namespace Messy.Tests.Game;

/// <summary>
/// A walk's turns wrapped round the obstacle corners they bend at (decision 470): the four cases the user agreed, each
/// bend a milli-tile off the water's corner at radius 0, or on an arc round it at a test's radius, under both searches;
/// a strict save mid-wrap walking on as the sim never saved does; and on six seeds' maps no line any walker walks
/// touching what it can't cross. The wrap's own geometry is Loum's (<c>TurnWrapsTests</c>).
/// </summary>
public sealed class MovementWrapTests(ITestOutputHelper output)
{
    // The cases' grids stand here, far from the start's tiles near the map's centre, so they move no unit's start.
    private const int Left = 10,
        Top = 10;

    // A test's radius: a quarter tile, as the user's diagram draws it.
    private const int Radius = 250;

    // A 64-tile grass map with water on tile (Left + x, Top + y) for each of `water`'s.
    private static MessyMap Water(params (int X, int Y)[] water) =>
        MovementTests.Map(64, (x, y) => water.AsValueEnumerable().Contains((x - Left, y - Top)) ? "water" : "grass");

    // The centre of the case's tile (x, y), in milli-tiles.
    private static Position Centre(int x, int y) => MessyMap.Centre(Left + x, Top + y);

    // The point (x, y) of the case's grid, in milli-tiles from its first tile's first corner.
    private static Position At(int x, int y) => new((Left * 1_000) + x, (Top * 1_000) + y);

    // A new sim on `map` whose unit 1 is walked to `from` and stands there.
    private static Sim Standing(MessyMap map, Position from, Search search, int radius = 0)
    {
        var sim = MovementTests.New(map: map, search: search, radius: radius);
        var look = MovementTests.Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, from));
        for (var tick = 0; tick < 2_000 && !Stands(look.Units()[0], from); tick++)
            sim.Step();
        Assert.True(Stands(look.Units()[0], from), $"Unit 1 never stood on {from}.");
        return sim;
    }

    // Unit 1 of a sim on `map`, walked to `from` and standing there, then sent to `goal`: the points its walk held on
    // its way there, its next and its cut's, each line between them open (MovementCutTests.Walk).
    private static List<Position> Walk(MessyMap map, Position from, Position goal, Search search, int radius = 0)
    {
        using var sim = Standing(map, from, search, radius);
        return MovementCutTests.Walk(sim, map, goal).Points;
    }

    private static bool Stands((SimId Id, Position At, Walk Walk) unit, Position at) =>
        unit.At == at && unit.Walk.Goal == at && unit.Walk.Next == at && unit.Walk.Left == 0;

    // How far `point` is from the segment from `a` to `b`, in milli-tiles.
    private static double FromSegment(Position point, Position a, Position b)
    {
        double dx = b.X - a.X,
            dy = b.Y - a.Y,
            length = (dx * dx) + (dy * dy);
        var along = length == 0 ? 0 : Math.Clamp((((point.X - a.X) * dx) + ((point.Y - a.Y) * dy)) / length, 0, 1);
        return Math.Sqrt(Math.Pow(a.X + (along * dx) - point.X, 2) + Math.Pow(a.Y + (along * dy) - point.Y, 2));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_turn_past_a_blocked_tile_on_a_diagonal_bends_a_milli_tile_off_its_corner(Search search)
    {
        // The first case: from tile (0, 4) of a 5 by 5 grid to (4, 0), water on (2, 2), the line between through it
        // corner to corner. One bend, just off the water's corner (2000, 2000), outside it each way, where the turns
        // stood at the centres of the tiles beside it.
        var walked = Walk(Water((2, 2)), Centre(0, 4), Centre(4, 0), search);

        Assert.Equal([At(1_999, 1_999), Centre(4, 0)], walked);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_route_round_a_blocks_side_hugs_it_bending_off_its_two_corners(Search search)
    {
        // The second case: a 3 by 3 grid, water in the middle, from the top tile to the bottom one. The route went out
        // to the corner tiles' centres and back; wrapped, it bends just off the water's top-left corner, walks down
        // its side a milli-tile off it, and bends just off its bottom-left corner, the second bend the walk's next turn
        // when it asks its way on from the first. The search's own tie picks the side, as before.
        var walked = Walk(Water((1, 1)), Centre(1, 0), Centre(1, 2), search);

        Assert.Equal([At(999, 999), At(999, 2_001), Centre(1, 2)], walked);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void The_same_block_right_to_left_is_hugged_along_its_top(Search search)
    {
        // The third case: the same grid, from the right tile to the left one, over the top: just off the water's
        // top-right corner, then its top-left.
        var walked = Walk(Water((1, 1)), Centre(2, 1), Centre(0, 1), search);

        Assert.Equal([At(2_001, 999), At(999, 999), Centre(0, 1)], walked);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void With_a_radius_each_corner_is_rounded_on_an_arc_that_keeps_the_radius_off_it(Search search)
    {
        // The fourth case: the second's route at a radius of a quarter tile. Each corner rounded on an arc round it, met
        // and left at tangents, a point between for a turn past 45°, every point and every line between them at least
        // the radius off the corner, the arc grown a few milli-tiles past it so the chords between its points keep it
        // too: 259 round the top-left corner, 262 round the bottom-left. The first arc is left toward the walk's next
        // turn, the bottom-left corner's tile's centre, and the second met from its end.
        var top = At(1_000, 1_000);
        var bottom = At(1_000, 2_000);

        var walked = Walk(Water((1, 1)), Centre(1, 0), Centre(1, 2), search, Radius);

        Assert.Equal(
            [At(896, 763), At(795, 841), At(745, 959), At(739, 1_998), At(781, 2_143), At(896, 2_240), Centre(1, 2)],
            walked
        );
        Position[] lines = [Centre(1, 0), .. walked];
        for (var i = 1; i < lines.Length; i++)
        {
            var nearest = Math.Min(
                FromSegment(top, lines[i - 1], lines[i]),
                FromSegment(bottom, lines[i - 1], lines[i])
            );
            Assert.True(
                nearest >= Radius,
                $"The line from {lines[i - 1]} to {lines[i]} comes {nearest:F1} off a corner."
            );
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Radius)]
    public void A_strict_save_mid_wrap_loads_and_walks_on_as_the_sim_never_saved_does(int radius)
    {
        // The second case's walker saved on its way to the first corner's bend, or at a radius on the first corner's
        // arc, its points after its next held: a strict load walks it on through the same points on the same ticks,
        // and its checksum is the one never saved.
        var from = Centre(1, 0);
        var goal = Centre(1, 2);
        using var played = Standing(Water((1, 1)), from, Search.Mosaic, radius);
        var look = MovementTests.Look.On(played);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        Walk walk = default;
        for (var tick = 0; tick < 200; tick++)
        {
            played.Step();
            walk = look.Units()[0].Walk;
            if (walk.Left > 0 && walk.Next != goal && walk.Next.X % 1_000 != 500 && (radius == 0 || walk.CutsLeft > 0))
                break;
        }
        Assert.True(walk.Left > 0 && walk.Next.X % 1_000 != 500, $"Never on a wrap: {walk}.");
        var folder = Directory.CreateTempSubdirectory("messy-wrap-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(played, path);
            var load = Sim.Load(
                path,
                GameDataFileTests.Points,
                SaveCheck.Strict,
                sim => MessySystems.Add(sim, Water((1, 1)), radius: radius),
                1
            );
            using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
            var after = MovementTests.Look.On(loaded);
            Assert.Equal(look.Units(), after.Units());
            for (var tick = 0; tick < 200 && look.Units()[0].At != goal; tick++)
            {
                played.Step();
                loaded.Step();
                Assert.Equal(look.Units(), after.Units());
            }
            Assert.Equal(goal, after.Units()[0].At);
            Assert.Equal(played.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // `sim` saved to `path`, on the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData(1UL, 6L, -1, -1, 12_202, 45_420)]
    [InlineData(6UL, 2L, 37_500, 27_100, 38_108, 19_678)]
    public void A_line_a_stretch_of_would_end_on_a_closed_corner_is_never_taken_so_no_walker_asks_on_for_ever(
        ulong seed,
        long id,
        int fromX,
        int fromY,
        int goalX,
        int goalY
    )
    {
        // Under the Mosaic, a line passing a closed tile's corner by under half a milli-tile is open to the routes'
        // exact test, but a stretch of it ends on the corner rounded to the milli-tile, a point on that tile, where no
        // step may end: the walker stood there asking the same line again every two ticks. Seed 1's unit 6, sent from
        // its start, met it at a wrap's bend off rock's corners; seed 6's unit 2, sent across from (37.5, 27.1), on a
        // line pulled straight with no wrap. Each now arrives.
        using var sim = MovementTests.New(seed: seed, search: Search.Mosaic);
        var look = MovementTests.Look.On(sim);
        var unit = look.Units().AsValueEnumerable().First(u => u.Id.Value == id).Id;
        (SimId Id, Position At, Walk Walk) Unit() => look.Units().AsValueEnumerable().First(u => u.Id == unit);
        if (fromX >= 0)
        {
            var from = new Position(fromX, fromY);
            sim.Send(0, new MoveUnit(unit, from));
            for (var tick = 0; tick < 2_000 && !Stands(Unit(), from); tick++)
                sim.Step();
            Assert.True(Stands(Unit(), from), $"Never stood on {from}: at {Unit().At}.");
        }
        var goal = new Position(goalX, goalY);
        sim.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 2_000 && !Stands(Unit(), goal); tick++)
            sim.Step();

        Assert.True(Stands(Unit(), goal), $"Never arrived at {goal}: at {Unit().At}, {Unit().Walk}.");
        Assert.Empty(look.Rejected);
    }

    [Fact]
    public void A_line_passing_a_closed_tiles_corner_by_under_half_a_milli_tile_is_not_open_and_a_walker_goes_round()
    {
        // Rock on tile (21, 42), a tree far off so the map is the Mosaic's by sub-tile: the line from (24999, 37999) to
        // (20783, 42217) passes the rock's corner (21000, 42000) by under half a milli-tile, so the routes' exact test
        // finds it clear, but its stretch crossing the row 42000 ends rounded onto the corner, a point of the rock, where
        // no step may end: the walk's line test refuses it (decision 460's points by sub-tile). A walker sent along it
        // arrives.
        var map = FootprintTests.With(
            MovementTests.Grid(64, static (x, y) => (x, y) == (21, 42)),
            new PlacedObject(MessyMap.Centre(5, 5), 0)
        );
        using var sim = MovementTests.New(map: map, search: Search.Mosaic);
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        Position from = new(24_999, 37_999),
            to = new(20_783, 42_217);

        Assert.True(map.BySubTile); // the Mosaic's by sub-tile, which the routes' exact test is asked under
        Assert.True(map.LineClear(walks, from, to));
        Assert.False(MovementSystem.Straight(map, walks, from, to, out _));
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        foreach (var point in new[] { from, to })
        {
            sim.Send(0, new MoveUnit(unit, point));
            for (var tick = 0; tick < 2_000 && !Stands(look.Units()[0], point); tick++)
                sim.Step();
            Assert.True(Stands(look.Units()[0], point), $"Never stood on {point}: at {look.Units()[0].At}.");
        }
    }

    // #263's smallest map (s2048_dense's road, cut down): 80 tiles a side, every tile heath, costing 6, but a road
    // costing 1 two tiles wide down the diagonal, x = 77 - y and one more, shifted a column east north of rows 63 and
    // 64, which hold both, so the storage tiles' edge, row 64, runs through the shift.
    private static MessyMap Road()
    {
        var terrains = new MessyTerrains([("road", [("walk", 1)]), ("heath", [("walk", 6)])], ["walk"]);
        static bool On(int x, int y) =>
            (y >= 63 && (x == 77 - y || x == 78 - y)) || (y <= 64 && (x == 78 - y || x == 79 - y));
        return MovementTests.Map(80, static (x, y) => On(x, y) ? "road" : "heath", terrains);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_corner_of_dearer_ground_beyond_the_walkers_leg_is_not_wrapped_into_and_the_walk_arrives(Search search)
    {
        // From the road's tile (10, 67) to its end at (78, 0), more than the box's 64 tiles away: the first leg pulled
        // runs corner to corner along the road's diagonal to the shift, the heath's corners on its far side, and the
        // walk turns on there. Wrapped, those corners were bent round from the wrong side, the last bend a milli-tile
        // into the heath's tile (12, 64): under the Mosaic the way on from there led back through that piece's portal at
        // (10, 66), two tiles behind, and from there into the same wrap, for ever (#263). The walk is cut there instead,
        // every point it holds on the road, and it arrives.
        var map = Road();
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        using var sim = Standing(map, MessyMap.Centre(10, 67), search);

        var walked = MovementCutTests.Walk(sim, map, MessyMap.Centre(78, 0));

        Assert.Equal(MessyMap.Centre(78, 0), walked.At);
        Assert.All(walked.Points, point => Assert.Equal(1, map.Cost(walk, point)));
    }

    [Fact]
    public void Shapes_beside_a_turns_triangle_but_not_in_it_take_no_room_from_its_corners()
    {
        // A thin triangle along the map's diagonal, a rock tile's corner on its edge, and 1,300 trunks beside it but none
        // in it, in its box: their 5,200 vertices, more than the scratch holds, are left out, and the rock's corners in it
        // given, where the turn would otherwise lose its wrap to trees beside it.
        var placed = new List<PlacedObject>();
        for (var y = 2; y < 64 && placed.Count < 1_300; y++)
        {
            for (var x = 0; x < 64 && placed.Count < 1_300; x++)
            {
                if (Math.Abs(x - y) > 4)
                    placed.Add(new PlacedObject(MessyMap.Centre(x, y), 0));
            }
        }
        var map = FootprintTests.With(MovementTests.Grid(64, static (x, y) => (x, y) == (30, 31)), [.. placed]);
        using var sim = MovementTests.New(map: map, search: Search.Mosaic);
        MapPoint walker = new(1_000, 2_000),
            turn = new(30_000, 31_500),
            after = new(62_000, 63_000);

        var corners = map.Corners(map.Terrains.Kind(MessyTerrains.Walk), 0, walker, turn, after).ToArray();

        Assert.Contains(new MapPoint(30_000, 31_000), corners);
        Assert.True(corners.Length < MessyMap.MostCorners, $"{corners.Length} corners");
    }

    [Fact]
    public void Past_a_radius_a_wrap_is_given_the_corners_of_water_just_outside_its_turns_triangle()
    {
        // Decision 474, PR #198's review: water at tile (12, 7), the turn's triangle (0, 0), (20,000, 0), (0, 20,000)
        // passing it, its corner (13,000, 8,000) 707 outside the triangle's long side: given at a radius of 800, which a
        // wrap's arcs then keep off it, not at 0.
        var map = MovementTests.Map(30, static (x, y) => (x, y) == (12, 7) ? "water" : "grass");
        using var sim = MovementTests.New(map: map, search: Search.Mosaic);
        var walk = map.Terrains.Kind(MessyTerrains.Walk);
        MapPoint walker = new(0, 0),
            turn = new(20_000, 0),
            after = new(0, 20_000);

        Assert.Contains(new MapPoint(13_000, 8_000), map.Corners(walk, 800, walker, turn, after).ToArray());
        Assert.DoesNotContain(new MapPoint(13_000, 8_000), map.Corners(walk, 0, walker, turn, after).ToArray());
    }

    public static TheoryData<Search, ulong> Seeds()
    {
        var seeds = new TheoryData<Search, ulong>();
        foreach (var search in new[] { Search.Mosaic, Search.Jpsw })
        {
            for (var seed = 1UL; seed <= 6; seed++)
                seeds.Add(search, seed);
        }
        return seeds;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void On_six_seeds_maps_no_line_a_walker_walks_touches_what_it_cant_cross(Search search, ulong seed)
    {
        // Each seed's generated map, its terrain drawn tile by tile, trees and boulders on it: every unit sent near a
        // corner. After each tick, each unit's point on a cell it crosses, and every line of its walk it can be seen on:
        // the stretch it's on, the rest of the line from there to its next point, and the lines on between the points it
        // holds after it, wraps' bends and cuts' points among them (decisions 469 and 471), each open by the walk's exact
        // test (no tile it can't cross, nor such a tile's corner or edge, nor under the Mosaic a shape) and sampled every
        // milli-tile on no cell it can't cross nor in a shape. A point the walk takes and passes within one tick is seen
        // by none of these, a tick's walk at most. Some turns are wrapped: a point held within 2 milli-tiles of what it
        // can't cross, or of dearer ground. And every unit arrives, standing on its goal: none asks its way on for ever
        // (the walker a closed corner stopped did, 2 ticks a time); the ticks walkers spent waiting for an answer are
        // reported.
        using var sim = MovementTests.New(out var map, seed: seed, search: search);
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        var look = MovementTests.Look.On(sim);
        MovementTests.Send(sim, [.. look.Units().AsValueEnumerable().Select(static u => u.Id)], 0);
        var seen = new HashSet<(Position, Position)>();
        var hugged = new HashSet<Position>();
        var (waited, ticks, still) = (0, 0, false);
        // Each unit's goal once its order ran, moved as an order is (decision 440), or where it stands when refused: a
        // walker that let its goal go, standing where it gave up, isn't on it.
        var goals = new Dictionary<SimId, Position>();
        for (; ticks < 3_000 && !(still && ticks > MovementTests.Delay); ticks++)
        {
            sim.Step();
            if (ticks == 0)
            {
                foreach (var (id, _, walk) in look.Units())
                    goals[id] = walk.Goal;
            }
            still = true;
            foreach (var (_, at, walk) in look.Units())
            {
                // On its cell: an edge of one it can't cross is where a goal moved off it stands (decision 440).
                Assert.True(
                    map.Cost(walks, at) != 0 && !InShape(map, at),
                    $"Seed {seed}: a unit at {at} on what it can't cross."
                );
                Position[] lines =
                [
                    walk.StepStart,
                    walk.StepEnd,
                    walk.Next,
                    .. new[] { walk.Cut1, walk.Cut2, walk.Cut3 }[..walk.CutsLeft],
                ];
                for (var i = 1; i < lines.Length; i++)
                {
                    var (from, onto) = (lines[i - 1], lines[i]);
                    if (from == onto || !seen.Add((from, onto)))
                        continue;
                    Assert.True(MovementTests.Line(map, from, onto) >= 0, $"Seed {seed}: the line {from} to {onto}.");
                    var touched = Touched(map, walks, from, onto);
                    Assert.True(touched is null, $"Seed {seed}: the line {from} to {onto} touches at {touched}.");
                }
                // A goal on a closed tile's edge (decision 440) is near what the walker can't cross but no bend.
                foreach (var point in lines[2..])
                {
                    if (point != walk.Goal && Hugs(map, walks, point))
                        hugged.Add(point);
                }
                still &= at == walk.Goal && walk.Left == 0 && walk.Due == 0;
                waited += at != walk.Goal && walk.Left == 0 && walk.Due != 0 ? 1 : 0;
            }
        }
        output.WriteLine(
            $"Seed {seed}, {search}: every unit still after {ticks} ticks, {waited} ticks waited for answers."
        );
        Assert.True(still, $"Seed {seed}: units still walking after {ticks} ticks, {waited} ticks waited.");
        Assert.All(look.Units(), unit => Assert.Equal(goals[unit.Id], unit.At));
        Assert.True(hugged.Count > 0, $"Seed {seed}: no turn wrapped.");
    }

    // The first point of the line from `from` to `to` that touches what the kind at `moves` can't cross, sampled every
    // milli-tile along its longer axis at the line's exact points: on a cell it can't cross, where a point on a cell's
    // edge is on the cells either side of it but at the line's ends, as the walk's own test has them; or in a shape, a
    // point between two whole milli-tiles taken as in one where both are, which a convex shape's covering both says.
    // Null when none does.
    private static Position? Touched(MessyMap map, int moves, Position from, Position to)
    {
        long dx = to.X - from.X,
            dy = to.Y - from.Y;
        var alongX = Math.Abs(dx) >= Math.Abs(dy);
        var steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
        for (var step = 0L; step <= steps; step++)
        {
            // The whole milli-tile along the longer axis; along the other, `low` and what's left over `steps`.
            var major = alongX ? from.X + (Math.Sign(dx) * step) : from.Y + (Math.Sign(dy) * step);
            var low = Math.DivRem(
                ((alongX ? from.Y : from.X) * steps) + ((alongX ? dy : dx) * step),
                steps,
                out var rest
            );
            if (rest < 0)
                low--; // floored
            Position Point(long minor) =>
                alongX ? new Position((int)major, (int)minor) : new Position((int)minor, (int)major);
            var at = Point(low);
            var whole = rest == 0;
            // Its ends exempt, as the walk's own test has them: a goal on a closed tile's edge (decision 440).
            var inside = step > 0 && step < steps;
            if (!Crossed(map, moves, at, wholeX: inside && (alongX || whole), wholeY: inside && (!alongX || whole)))
                return at;
            if (whole ? InShape(map, at) : InShape(map, at) && InShape(map, Point(low + 1)))
                return at;
        }
        return null;
    }

    // True when the cells `point` is on are all ones the kind at `moves` crosses, both either side of a cell's edge it's
    // on; along an axis it isn't whole on (`wholeX` or `wholeY` false), floored there and so strictly inside its cell,
    // that axis's cell alone.
    private static bool Crossed(MessyMap map, int moves, Position point, bool wholeX = true, bool wholeY = true)
    {
        var cell = map.CellOf(point, 0, 0);
        foreach (var (x, y) in new[] { (0, 0), (-1, 0), (0, -1), (-1, -1) })
        {
            if ((x != 0 && (!wholeX || cell.Left != point.X)) || (y != 0 && (!wholeY || cell.Top != point.Y)))
                continue; // not on that edge
            var near = new Position(point.X + x, point.Y + y);
            if (map.Holds(near) && map.Cost(moves, near) == 0)
                return false;
        }
        return true;
    }

    // True when `point` is in a map object's shape under the Mosaic, where the walk's line test keeps clear of them:
    // those standing within a tile of it, found by row among the placed objects, which are sorted by row.
    private static bool InShape(MessyMap map, Position point)
    {
        if (!map.BySubTile)
            return false;
        var placed = map.Placed;
        int low = 0,
            high = placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (placed[middle].At.Y < point.Y - 1_000)
                low = middle + 1;
            else
                high = middle;
        }
        for (var i = low; i < placed.Length && placed[i].At.Y <= point.Y + 1_000; i++)
        {
            var (at, entry) = (placed[i].At, placed[i].Entry);
            if (
                Math.Abs(at.X - point.X) <= 1_000
                && map.Objects.Shapes(entry)?.Covers(point.X - at.X, point.Y - at.Y) == true
            )
            {
                return true;
            }
        }
        return false;
    }

    // True when a point 2 milli-tiles off `point` each way is on what the kind at `moves` can't cross, in a shape, or
    // on dearer ground than `point`'s: the walk bent there hugging it.
    private static bool Hugs(MessyMap map, int moves, Position point)
    {
        var here = map.Cost(moves, point);
        foreach (var (x, y) in new[] { (-2, -2), (2, -2), (-2, 2), (2, 2) })
        {
            var near = new Position(point.X + x, point.Y + y);
            if (map.Holds(near) && (!Crossed(map, moves, near) || InShape(map, near) || map.Cost(moves, near) > here))
                return true;
        }
        return false;
    }
}
