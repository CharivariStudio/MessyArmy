using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// A walk's turns wrapped round the obstacle corners they bend at (decision 470): the taut chain round the corners in
/// the turn's triangle, its first corner's bend a milli-tile off it at radius 0 or its arc past it, and decision 420's
/// rule that a wrap is kept only clear and no dearer, on planes a test lays out with walls and dear ground. Messy's walk
/// takes them on its maps (Messy's <c>MovementWrapTests</c>).
/// </summary>
public sealed class TurnWrapsTests
{
    private const int Pace = 125; // a goblin's tick at 2.5 tiles a second

    // What a distance worked out in doubles may fall short of the whole number the wrap checked it against.
    private const double Rounding = 1e-6;

    // A plane every line crosses but where it touches a wall, closed rectangles, a line costing its length, twice inside
    // `dear`, sampled every milli-tile; its corners each of `cornered`'s four, the walls' and the dear ground's unless
    // said.
    private struct Plane(Box[] walls, Box[]? dear = null, Box[]? cornered = null) : ILineCost, IObstacleCorners
    {
        private readonly Box[] _dear = dear ?? [];
        private readonly Box[] _cornered = cornered ?? [.. walls, .. dear ?? []];

        // How many lines it was asked, where a test reads it.
        public int Asked { get; private set; }

        // How many times each corner is given: a game giving many over the same few.
        public int Repeats { get; init; }

        public readonly ReadOnlySpan<MapPoint> Corners(MapPoint walker, MapPoint turn, MapPoint after)
        {
            var corners = new MapPoint[_cornered.Length * 4 * Math.Max(1, Repeats)];
            for (var i = 0; i < corners.Length; i += 4)
            {
                var box = _cornered[(i / 4) % _cornered.Length];
                corners[i] = new(box.Left, box.Top);
                corners[i + 1] = new(box.Right, box.Top);
                corners[i + 2] = new(box.Left, box.Bottom);
                corners[i + 3] = new(box.Right, box.Bottom);
            }
            return corners;
        }

        public bool Line(MapPoint from, MapPoint onto, out long effort)
        {
            Asked++;
            effort = 0;
            foreach (var wall in walls)
            {
                if (wall.Touches(from, onto))
                    return false;
            }
            long dx = (long)onto.X - from.X,
                dy = (long)onto.Y - from.Y;
            var steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
            var length = Math.Sqrt((double)((dx * dx) + (dy * dy)));
            double cost = 0;
            for (var step = 0; step <= steps; step++)
            {
                double x = from.X + (dx * (double)step / steps),
                    y = from.Y + (dy * (double)step / steps);
                var dearer = false;
                foreach (var box in _dear)
                    dearer |= box.Holds(x, y);
                cost += (dearer ? 2 : 1) * length / (steps + 1);
            }
            effort = (long)Math.Round(cost * 4);
            return true;
        }
    }

    // A rectangle of the plane, closed.
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Holds(double x, double y) => x >= Left && x <= Right && y >= Top && y <= Bottom;

        // True when the segment from `a` to `b` meets the rectangle, touching it among: exactly, by separating axes.
        public bool Touches(MapPoint a, MapPoint b)
        {
            if (Math.Max(a.X, b.X) < Left || Math.Min(a.X, b.X) > Right)
                return false;
            if (Math.Max(a.Y, b.Y) < Top || Math.Min(a.Y, b.Y) > Bottom)
                return false;
            long dx = (long)b.X - a.X,
                dy = (long)b.Y - a.Y;
            int above = 0,
                below = 0;
            foreach (var (x, y) in new[] { (Left, Top), (Right, Top), (Left, Bottom), (Right, Bottom) })
            {
                var side = (dx * ((long)y - a.Y)) - (dy * ((long)x - a.X));
                above += side > 0 ? 1 : 0;
                below += side < 0 ? 1 : 0;
            }
            return above < 4 && below < 4;
        }
    }

    private static MapPoint[] Wrap(
        Plane plane,
        MapPoint from,
        MapPoint turn,
        MapPoint after,
        int radius = 0,
        int pace = Pace
    )
    {
        var points = new MapPoint[TurnCuts.MostPoints];
        var count = TurnWraps.Wrap(ref plane, ref plane, from, turn, after, radius, pace, points);
        return points[..count];
    }

    private static Plane Walls(params Box[] walls) => new(walls);

    // A tile at (x, y), in tiles, as a closed rectangle of milli-tiles.
    private static Box Tile(int x, int y) => new(x * 1_000, y * 1_000, (x + 1) * 1_000, (y + 1) * 1_000);

    private static double Apart(MapPoint a, MapPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    // How far `point` is from the segment from `a` to `b`.
    private static double FromSegment(MapPoint point, MapPoint a, MapPoint b)
    {
        double dx = b.X - a.X,
            dy = b.Y - a.Y,
            length = (dx * dx) + (dy * dy);
        var along = length == 0 ? 0 : Math.Clamp((((point.X - a.X) * dx) + ((point.Y - a.Y) * dy)) / length, 0, 1);
        return Math.Sqrt(Math.Pow(a.X + (along * dx) - point.X, 2) + Math.Pow(a.Y + (along * dy) - point.Y, 2));
    }

    [Fact]
    public void A_turn_past_a_blocked_tile_on_a_diagonal_bends_a_milli_tile_off_its_corner()
    {
        // The diagram's first case: from tile (0, 4) to (4, 0) of a 5 by 5 grid, tile (2, 2) blocked; the line between
        // runs through it, corner to corner, and the route turns at (1, 1)'s centre. The wrap bends once, just off the
        // tile's corner (2000, 2000), outside it each way.
        var walls = Walls(Tile(2, 2));

        Assert.Equal([new MapPoint(1_999, 1_999)], Wrap(walls, new(500, 4_500), new(1_500, 1_500), new(4_500, 500)));
    }

    [Fact]
    public void A_turn_round_a_blocks_side_bends_off_its_near_corner_first()
    {
        // The diagram's second and third cases: tile (1, 1) of a 3 by 3 grid blocked. Top to bottom, the route goes out
        // to the corner tiles' centres (0, 0) and (0, 2); the walker's first turn is (500, 500), the one after it
        // (500, 2500), and the wrap bends just off the block's top-left corner. Right to left, over the top, just off
        // its top-right corner first.
        var walls = Walls(Tile(1, 1));

        Assert.Equal([new MapPoint(999, 999)], Wrap(walls, new(1_500, 500), new(500, 500), new(500, 2_500)));
        Assert.Equal([new MapPoint(2_001, 999)], Wrap(walls, new(2_500, 1_500), new(2_500, 500), new(500, 500)));
    }

    [Fact]
    public void A_chain_of_corners_is_given_as_many_corners_whole_as_a_walk_holds()
    {
        // A turn far out west of a block, the turn after it south-east of its bottom-left corner: the chain bends off
        // the block's top-left corner and then its bottom-left one, walking down its side, and the walk is given both
        // (decision 471). At a radius each corner's arc is three points: the first's alone fits the walk's four whole,
        // the second's coming when it asks its way on from the first's last.
        var walls = Walls(Tile(1, 1));

        Assert.Equal(
            [new MapPoint(999, 999), new MapPoint(999, 2_001)],
            Wrap(walls, new(1_500, 500), new(0, 1_900), new(1_500, 2_500))
        );
        var arcs = Wrap(walls, new(1_500, 500), new(0, 1_900), new(1_500, 2_500), radius: 250, pace: 1);
        Assert.Equal(3, arcs.Length);
        Assert.All(arcs, point => Assert.True(point.Y <= 1_000, $"{point} past the first corner's arc"));
    }

    [Fact]
    public void A_chain_of_more_corners_than_a_walk_holds_gives_the_first_four()
    {
        // Five posts across the line between the walker and the turn after, their tops a convex arc: the chain bends
        // over six of their top corners, and at radius 0 the walk holds the first four, a milli-tile off each.
        var posts = new Box[5];
        int[] heights = [500, 800, 900, 800, 500];
        for (var i = 0; i < posts.Length; i++)
            posts[i] = new Box(11_000 + (2_000 * i), 9_000, 11_200 + (2_000 * i), 10_000 + heights[i]);

        var held = Wrap(Walls(posts), new(10_000, 10_000), new(15_000, 20_000), new(20_000, 10_000));

        MapPoint[] corners = [new(11_000, 10_500), new(13_000, 10_800), new(15_000, 10_900), new(15_200, 10_900)];
        Assert.Equal(corners.Length, held.Length);
        for (var i = 0; i < corners.Length; i++)
        {
            Assert.InRange(held[i].X - corners[i].X, -1, 1);
            Assert.Equal(corners[i].Y + 1, held[i].Y);
        }
    }

    [Fact]
    public void A_turn_with_no_corner_in_its_triangle_is_no_wrap()
    {
        // The open field, a wall beside the triangle but not in it, and a turn straight on or straight back.
        var walls = Walls(new Box(5_000, 0, 6_000, 1_000));

        Assert.Empty(Wrap(walls, new(0, 0), new(4_000, 0), new(4_000, 2_000)));
        Assert.Empty(Wrap(walls, new(0, 3_000), new(2_000, 3_000), new(4_000, 3_000)));
        Assert.Empty(Wrap(walls, new(0, 3_000), new(2_000, 3_000), new(0, 3_000)));
    }

    [Fact]
    public void A_wrap_through_a_wall_it_was_told_nothing_of_or_dearer_than_its_turn_is_none()
    {
        // Right to left over the block, the wrap bends just off its top-right corner. A post on the line to that bend,
        // which the legs skirt and whose corners the plane doesn't say, isn't clear; nor is dear ground the legs skirt
        // on the line from the bend on, its corners unsaid, no dearer than the sharp turn.
        var block = Tile(1, 1);
        MapPoint from = new(2_500, 1_500),
            turn = new(2_500, 500),
            after = new(500, 500);

        Assert.Equal([new MapPoint(2_001, 999)], Wrap(Walls(block), from, turn, after));
        Assert.Empty(
            Wrap(new Plane([block, new Box(2_200, 1_200, 2_300, 1_300)], cornered: [block]), from, turn, after)
        );
        Assert.Empty(Wrap(new Plane([block], [new Box(600, 550, 1_900, 950)], [block]), from, turn, after));
    }

    [Fact]
    public void A_wrap_with_a_radius_meets_its_arc_at_a_tangent_and_keeps_the_radius_off_its_corner()
    {
        // The second case with a radius of a quarter tile: the line from the walker touches the arc round the block's
        // corner and leaves it the same way, the arc's points between, and no line comes nearer the corner than 250.
        const int Radius = 250;
        var walls = Walls(Tile(1, 1));
        var from = new MapPoint(1_500, 500);
        var corner = new MapPoint(1_000, 1_000);

        var wrap = Wrap(walls, from, new(500, 500), new(500, 2_500), Radius, pace: 1);

        Assert.InRange(wrap.Length, 2, TurnCuts.MostPoints);
        MapPoint[] walked = [from, .. wrap];
        for (var i = 1; i < walked.Length; i++)
        {
            Assert.True(
                FromSegment(corner, walked[i - 1], walked[i]) >= Radius - Rounding,
                $"{walked[i - 1]} to {walked[i]}"
            );
        }
        // Tangent: the line in comes nearest the corner at its end, a hair off the arc it meets.
        Assert.InRange(FromSegment(corner, from, wrap[0]), Radius, Radius * 1.2);
        Assert.InRange(Apart(corner, wrap[0]), Radius, Radius * 1.2);
        Assert.InRange(Apart(corner, wrap[^1]), Radius, Radius * 1.2);
    }

    [Fact]
    public void Every_wrap_is_clear_no_dearer_than_its_turn_and_keeps_its_radius_off_its_corner()
    {
        // Turns of every angle round a block, its corner inside each turn's triangle, at radii 0 to a tile: each wrap
        // given is clear from the walker through its points, past radius 0 keeps the radius off the corner it wraps,
        // and with the straight line on from its last point to the turn after, where that's clear, costs no more than
        // the sharp turn: the chain it holds the rest of costs no less than that line, on a plane a line costs its
        // length on.
        var random = new Random(470);
        var block = new Box(10_000, 10_000, 12_000, 12_000);
        var plane = Walls(block);
        var made = 0;
        for (var trial = 0; trial < 2_000; trial++)
        {
            var radius = trial % 4 == 0 ? 0 : random.Next(1, 1_000);
            var from = new MapPoint(random.Next(10_000, 20_000), random.Next(0, 10_000));
            var turn = new MapPoint(random.Next(0, 10_000), random.Next(0, 10_000));
            var after = new MapPoint(random.Next(0, 10_000), random.Next(10_000, 20_000));
            if (!plane.Line(from, turn, out var into) || !plane.Line(turn, after, out var onto))
                continue;
            var wrap = Wrap(plane, from, turn, after, radius, pace: 1);
            if (wrap.Length == 0)
                continue;
            made++;
            var at = from;
            long effort = 0;
            foreach (var point in wrap)
            {
                Assert.True(plane.Line(at, point, out var piece), $"{at} to {point} isn't clear");
                effort += piece;
                if (radius > 0)
                {
                    Assert.True(
                        FromSegment(new(10_000, 10_000), at, point) >= radius - Rounding,
                        $"{at} to {point} within {radius}"
                    );
                }
                at = point;
            }
            Assert.True(effort <= into + onto, $"a wrap of {effort} on a sharp turn of {into + onto}");
            if (plane.Line(at, after, out var rest))
                Assert.True(effort + rest <= into + onto, $"a wrap of {effort} and {rest} on to the turn after");
        }
        Assert.True(made > 500, $"Only {made} turns wrapped.");
    }

    [Fact]
    public void At_a_radius_a_corner_just_outside_the_turns_triangle_is_held_off_the_wraps_lines_too()
    {
        // #186's review: the second case at a quarter tile, and a post just outside the turn's triangle, two milli-tiles
        // past its side from the walker to the turn, where the bare wrap's line in from the walker comes nearest it,
        // within the radius. With its corners given, held off every line as the chain's own are (decision 474), the wrap
        // keeps the radius off them, or is none; the plane's line test, which knows no radius, can't catch it.
        const int Radius = 250;
        var block = Tile(1, 1);
        MapPoint from = new(1_500, 500),
            turn = new(500, 500),
            after = new(500, 2_500);
        var bare = Wrap(Walls(block), from, turn, after, Radius, pace: 1);
        Assert.NotEmpty(bare);
        // The point just above the triangle's top side, y = 500, that the bare wrap comes nearest.
        var spot = ValueEnumerable
            .Range(0, 81)
            .Select(static i => new MapPoint(600 + (i * 10), 498))
            .OrderBy(point => Nearest([point], from, bare))
            .First();
        Assert.True(Nearest([spot], from, bare) < Radius, $"The bare wrap stays {Radius} off {spot}: no test.");
        var post = new Box(spot.X, spot.Y - 2, spot.X + 2, spot.Y);
        MapPoint[] corners =
        [
            new(post.Left, post.Top),
            new(post.Right, post.Top),
            new(post.Left, post.Bottom),
            new(post.Right, post.Bottom),
        ];

        var held = Wrap(Walls(block, post), from, turn, after, Radius, pace: 1);

        Assert.True(
            held.Length == 0 || Nearest(corners, from, held) >= Radius - Rounding,
            $"The wrap comes {Nearest(corners, from, held):F1} from the post."
        );
    }

    [Fact]
    public void At_a_radius_every_wrap_keeps_its_radius_off_every_corner_it_was_given()
    {
        // Decision 474: turns round a block among posts, in its turn's triangle or beside it, at radii up to a tile:
        // every line of every wrap given keeps the radius off every corner the plane gave, the chain's own and the rest;
        // but the first, from a walker standing nearer than the radius to a post's corner, moves no nearer to it (the
        // way out, PR #198's review), which some of these turns start beside.
        var random = new Random(474);
        var block = new Box(10_000, 10_000, 12_000, 12_000);
        var made = 0;
        var left = 0;
        for (var trial = 0; trial < 1_500; trial++)
        {
            var posts = new Box[3];
            for (var i = 0; i < posts.Length; i++)
            {
                var (x, y) = (random.Next(6_000, 13_000), random.Next(6_000, 13_000));
                posts[i] = new Box(x, y, x + random.Next(10, 300), y + random.Next(10, 300));
            }
            Box[] walls = [block, .. posts];
            var plane = Walls(walls);
            var radius = random.Next(1, 1_000);
            var from = new MapPoint(random.Next(10_000, 20_000), random.Next(0, 10_000));
            var turn = new MapPoint(random.Next(0, 10_000), random.Next(0, 10_000));
            var after = new MapPoint(random.Next(0, 10_000), random.Next(10_000, 20_000));
            if (!plane.Line(from, turn, out _) || !plane.Line(turn, after, out _))
                continue;
            var wrap = Wrap(plane, from, turn, after, radius, pace: 1);
            if (wrap.Length == 0)
                continue;
            made++;
            var corners = plane.Corners(from, turn, after).ToArray();
            Assert.True(
                Nearest(corners, from, wrap, radius) >= radius - Rounding,
                $"A wrap of radius {radius} comes {Nearest(corners, from, wrap, radius):F1} from a corner."
            );
            left += Array.Exists(corners, c => Distance(from, c) < radius) ? 1 : 0;
        }
        Assert.True(made > 300, $"Only {made} turns wrapped.");
        Assert.True(left > 0, "No wrap started nearer a corner than its radius.");
    }

    [Theory]
    [InlineData(300, 250, 0, 750, true)] // straight away from the corner
    [InlineData(300, 250, 1_000, 250, true)] // along it, the corner its nearest point all the way
    [InlineData(300, 250, 100, 100, false)] // toward it
    [InlineData(300, 300, 0, 800, false)] // from the radius exactly: nothing to leave
    [InlineData(300, 0, 0, 500, false)] // from the corner itself
    [InlineData(0, 250, 0, 750, false)] // at a radius of 0
    public void A_first_line_leaves_a_corner_it_starts_too_near(int radius, int fromY, int toX, int toY, bool leaves)
    {
        // Decision 474's way out, as the routes' line test has it: from `fromY` milli-tiles under a corner at (0, 0).
        MapPoint corner = new(0, 0),
            from = new(0, fromY),
            to = new(toX, toY);
        Assert.Equal(leaves, TurnWraps.Leaves(corner, from, to, (long)radius * radius));
        Assert.False(TurnWraps.Leaves(corner, from, from, (long)radius * radius)); // a point leaves nothing
    }

    // The least distance from one of `corners` to a line of the wrap from `from` through `wrap`, in milli-tiles. Past a
    // radius of 0, a corner `from` is nearer than the radius to counts on the first line as how much nearer the line
    // comes to it than `from` is, taken off the radius: 0 nearer, the radius.
    private static double Nearest(MapPoint[] corners, MapPoint from, MapPoint[] wrap, int radius = 0)
    {
        var nearest = double.MaxValue;
        var at = from;
        foreach (var point in wrap)
        {
            foreach (var corner in corners)
            {
                var line = FromSegment(corner, at, point);
                var start = Distance(at, corner);
                nearest =
                    at == from && start > 0 && start < radius
                        ? Math.Min(nearest, radius - (start - line))
                        : Math.Min(nearest, line);
            }
            at = point;
        }
        return nearest;
    }

    private static double Distance(MapPoint a, MapPoint b) => Math.Sqrt(Squared(a, b));

    private static double Squared(MapPoint a, MapPoint b) =>
        (((double)a.X - b.X) * ((double)a.X - b.X)) + (((double)a.Y - b.Y) * ((double)a.Y - b.Y));

    [Fact]
    public void Given_the_sharp_legs_effort_a_wrap_asks_neither_leg_and_keeps_to_that_effort()
    {
        // The second case's turn, its legs priced as the walk priced them pulling: the wrap asks only its own lines, the
        // line in to the bend and the line on from it. Given less than the legs cost, the wrap kept otherwise is dearer
        // than that and no wrap.
        var plane = Walls(Tile(1, 1));
        MapPoint from = new(1_500, 500),
            turn = new(500, 500),
            after = new(500, 2_500);
        Assert.True(plane.Line(from, turn, out var into));
        Assert.True(plane.Line(turn, after, out var onto));
        plane = Walls(Tile(1, 1));
        var points = new MapPoint[TurnCuts.MostPoints];

        Assert.Equal(1, TurnWraps.Wrap(ref plane, ref plane, from, turn, after, into + onto, 0, Pace, points));
        Assert.Equal(new MapPoint(999, 999), points[0]);
        Assert.Equal(2, plane.Asked);
        Assert.Equal(0, TurnWraps.Wrap(ref plane, ref plane, from, turn, after, (into + onto) / 2, 0, Pace, points));
    }

    [Fact]
    public void A_wrap_given_a_negative_effort_for_its_sharp_legs_is_refused()
    {
        var plane = Walls(Tile(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnWraps.Wrap(
                ref plane,
                ref plane,
                new(1_500, 500),
                new(500, 500),
                new(500, 2_500),
                -1L,
                0,
                Pace,
                new MapPoint[4]
            )
        );
    }

    [Fact]
    public void A_turn_given_more_corners_than_a_wrap_looks_at_is_no_wrap()
    {
        // The block's four corners given over and over, 4,100 corners in all, past the 4,096 a wrap looks at; given once
        // each, the same turn is wrapped.
        MapPoint from = new(1_500, 500),
            turn = new(500, 500),
            after = new(500, 2_500);

        Assert.Empty(Wrap(new Plane([Tile(1, 1)]) { Repeats = 1_025 }, from, turn, after));
        Assert.Equal([new MapPoint(999, 999)], Wrap(new Plane([Tile(1, 1)]) { Repeats = 1_024 }, from, turn, after));
    }

    [Fact]
    public void A_wrap_without_room_or_pace_or_with_a_radius_out_of_range_or_a_point_off_a_map_is_refused()
    {
        var plane = Walls(Tile(1, 1));
        var points = new MapPoint[TurnCuts.MostPoints];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnWraps.Wrap(ref plane, ref plane, new(1_500, 500), new(500, 500), new(500, 2_500), 0, 0, points)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnWraps.Wrap(ref plane, ref plane, new(1_500, 500), new(500, 500), new(500, 2_500), -1, Pace, points)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnWraps.Wrap(
                ref plane,
                ref plane,
                new(1_500, 500),
                new(500, 500),
                new(500, 2_500),
                TurnWraps.MostRadius + 1,
                Pace,
                points
            )
        );
        Assert.Throws<ArgumentException>(() =>
            TurnWraps.Wrap(
                ref plane,
                ref plane,
                new(1_500, 500),
                new(500, 500),
                new(500, 2_500),
                0,
                Pace,
                new MapPoint[3]
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnWraps.Wrap(ref plane, ref plane, new(-1, 500), new(500, 500), new(500, 2_500), 0, Pace, points)
        );
    }
}
