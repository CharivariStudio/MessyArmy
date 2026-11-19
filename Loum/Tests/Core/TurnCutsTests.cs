using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// A walk's turns cut into short straight pieces (decision 468): where the cut starts and ends, how many pieces a turn
/// gets, the arc they follow, and decision 420's rule that a cut is kept only clear and no dearer, on planes a test
/// prices. Messy's walk takes them on its maps (Messy's <c>MovementCutTests</c>).
/// </summary>
public sealed class TurnCutsTests
{
    private const int Pace = 125; // a goblin's tick at 2.5 tiles a second

    // A plane every line crosses, a line costing its length, sampled every milli-tile: twice as dear inside `dear`, and
    // not clear where it comes into `wall`. Counts the lines it's asked.
    private struct Plane(Box wall = default, Box dear = default) : ILineCost
    {
        public int Asked { get; private set; }

        public bool Line(MapPoint from, MapPoint onto, out long effort)
        {
            Asked++;
            effort = 0;
            long dx = (long)onto.X - from.X,
                dy = (long)onto.Y - from.Y;
            var steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
            var length = Math.Sqrt((double)((dx * dx) + (dy * dy)));
            double cost = 0;
            for (var step = 0; step <= steps; step++)
            {
                double x = from.X + (dx * (double)step / steps),
                    y = from.Y + (dy * (double)step / steps);
                if (wall.Holds(x, y))
                    return false;
                cost += (dear.Holds(x, y) ? 2 : 1) * length / (steps + 1);
            }
            effort = (long)Math.Round(cost * 4);
            return true;
        }
    }

    // A rectangle of the plane, closed; none when empty.
    private readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Holds(double x, double y) => Right > Left && x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    private static MapPoint[] Cut(
        TurnCuts cuts,
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        int pace = Pace,
        Plane plane = default
    )
    {
        var points = new MapPoint[TurnCuts.MostPoints];
        var count = cuts.Cut(ref plane, from, corner, after, pace, points);
        return points[..count];
    }

    private static MapPoint[] Cut(
        MapPoint from,
        MapPoint corner,
        MapPoint after,
        int pace = Pace,
        Plane plane = default
    ) => Cut(TurnCuts.Default, from, corner, after, pace, plane);

    // The turn from the line `a` to `b` onto `b` to `c`, in degrees: 0 straight on.
    private static double Turn(MapPoint a, MapPoint b, MapPoint c)
    {
        double ux = b.X - a.X,
            uy = b.Y - a.Y,
            vx = c.X - b.X,
            vy = c.Y - b.Y;
        return Math.Abs(Math.Atan2((ux * vy) - (uy * vx), (ux * vx) + (uy * vy))) * 180 / Math.PI;
    }

    private static double Apart(MapPoint a, MapPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    [Fact]
    public void A_right_angle_is_cut_from_a_quarter_of_its_shorter_leg_back_through_the_arcs_middle()
    {
        // Legs of 4,000 and 2,000: a quarter of 2,000 is 500, over the 400 at most, so 400 back along each; the turn
        // is 90°, two pieces, through the middle of the quarter circle of radius 400 round (3600, 400).
        var cut = Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000));

        Assert.Equal([new(3_600, 0), new(3_883, 117), new(4_000, 400)], cut);
    }

    [Fact]
    public void A_short_leg_cuts_back_a_quarter_of_it()
    {
        // A zigzag's legs of 300: 75 back along each, so the next turn's cut, 75 from its own corner, never meets it.
        var cut = Cut(new(1_000, 1_000), new(1_300, 1_000), new(1_300, 1_300));

        Assert.Equal(new MapPoint(1_225, 1_000), cut[0]);
        Assert.Equal(new MapPoint(1_300, 1_075), cut[^1]);
    }

    [Theory]
    [InlineData(4_000, 1_000, 2)] // 14°: one piece
    [InlineData(4_000, 4_000, 2)] // 45°: one piece still
    [InlineData(4_000, 4_001, 3)] // just past 45°: two
    [InlineData(0, 4_000, 3)] // 90°: two
    [InlineData(-1, 4_000, 4)] // just past 90°: three
    [InlineData(-4_000, 1_000, 4)] // 166°: three
    public void A_turn_gets_one_piece_up_to_45_degrees_two_up_to_90_and_three_past(int x, int y, int points)
    {
        var cut = Cut(new(0, 0), new(4_000, 0), new(4_000 + x, y), pace: 1);

        Assert.Equal(points, cut.Length);
    }

    [Fact]
    public void A_piece_shorter_than_a_ticks_walk_is_merged_into_fewer()
    {
        // The right angle's two pieces are 306 milli-tiles each: one tick at 300, under one at 400, which takes the
        // single piece from the first point to the last.
        Assert.Equal(3, Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000), pace: 300).Length);
        Assert.Equal([new(3_600, 0), new(4_000, 400)], Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000), pace: 400));
    }

    [Fact]
    public void Every_cut_keeps_within_its_settings_turns_evenly_and_costs_no_more_than_its_sharp_turn()
    {
        // Turns of every angle and legs of every length, on an open plane: the cut's points no further from the corner
        // than the cut-back, which is the share of the shorter leg and the most; its effort no more than the two
        // legs'; and where its pieces are 100 milli-tiles or more, no turn between them, nor onto and off the legs, past
        // the turn over its pieces (the arc's even steps, so a sharp turn is spread), give or take the milli-tile its
        // points are rounded to. On shorter pieces, a short leg's or a turn nearly straight back's, that rounding alone
        // can bend one a few degrees.
        var random = new Random(468);
        var cuts = new TurnCuts(TurnCuts.DefaultShare, TurnCuts.DefaultMost);
        var made = 0;
        for (var trial = 0; trial < 2_000; trial++)
        {
            var from = new MapPoint(random.Next(0, 20_000), random.Next(0, 20_000));
            var corner = new MapPoint(random.Next(0, 20_000), random.Next(0, 20_000));
            var after = new MapPoint(random.Next(0, 20_000), random.Next(0, 20_000));
            var cut = Cut(cuts, from, corner, after, pace: 1);
            if (cut.Length == 0)
                continue;
            made++;
            var back = Math.Min(
                Math.Min(Apart(from, corner), Apart(corner, after)) * cuts.Share / TurnCuts.WholeLeg,
                cuts.Most
            );
            Assert.All(cut, point => Assert.True(Apart(point, corner) <= back + 1, $"{point} past {back} of {corner}"));
            var turn = Turn(from, corner, after);
            var pieces = cut.Length - 1;
            MapPoint[] walked = [from, .. cut, after];
            var shortest = double.MaxValue;
            for (var i = 1; i < cut.Length; i++)
                shortest = Math.Min(shortest, Apart(cut[i - 1], cut[i]));
            for (var i = 1; i < walked.Length - 1 && shortest >= 100; i++)
            {
                var bend = Turn(walked[i - 1], walked[i], walked[i + 1]);
                Assert.True(bend <= (turn / pieces) + 1, $"a bend of {bend}° on a turn of {turn}° in {pieces} pieces");
            }
            var plane = new Plane();
            Assert.True(plane.Line(from, corner, out var into));
            Assert.True(plane.Line(corner, after, out var onto));
            long effort = 0;
            for (var i = 1; i < walked.Length; i++)
            {
                Assert.True(plane.Line(walked[i - 1], walked[i], out var piece));
                effort += piece;
            }
            Assert.True(effort <= into + onto, $"a cut of {effort} on a sharp turn of {into + onto}");
        }
        Assert.True(made > 1_900, $"Only {made} of 2,000 turns cut.");
    }

    [Fact]
    public void A_cut_through_a_wall_leaves_the_turn_sharp()
    {
        // A post inside the corner, clear of both legs but on the cut's middle piece.
        var wall = new Plane(wall: new Box(3_860, 90, 3_900, 140));

        Assert.Empty(Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000), plane: wall));
        Assert.NotEmpty(
            Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000), plane: new Plane(wall: new(100, 100, 200, 200)))
        );
    }

    [Fact]
    public void A_cut_dearer_than_its_sharp_turn_leaves_the_turn_sharp()
    {
        // Dear ground inside the corner, which the legs skirt and the cut crosses.
        var dear = new Plane(dear: new Box(3_610, 10, 3_990, 390));

        Assert.Empty(Cut(new(0, 0), new(4_000, 0), new(4_000, 2_000), plane: dear));
    }

    [Fact]
    public void Every_new_line_is_asked_and_the_sharp_legs_once()
    {
        // Two sharp legs, then from the start to the first point, two pieces, and from the last point on.
        var plane = new Plane();
        var points = new MapPoint[TurnCuts.MostPoints];

        Assert.Equal(3, TurnCuts.Default.Cut(ref plane, new(0, 0), new(4_000, 0), new(4_000, 2_000), Pace, points));
        Assert.Equal(6, plane.Asked);
    }

    [Fact]
    public void Given_the_sharp_legs_effort_a_cut_asks_neither_leg_and_keeps_to_that_effort()
    {
        // The legs priced as the walk priced them pulling: the cut's own four lines asked alone. Given less than the
        // legs cost, the cut that would be kept is dearer than that, and the turn stays sharp.
        var plane = new Plane();
        var points = new MapPoint[TurnCuts.MostPoints];
        MapPoint from = new(0, 0),
            corner = new(4_000, 0),
            after = new(4_000, 2_000);
        Assert.True(plane.Line(from, corner, out var into));
        Assert.True(plane.Line(corner, after, out var onto));
        plane = new Plane();

        Assert.Equal(3, TurnCuts.Default.Cut(ref plane, from, corner, after, into + onto, Pace, points));
        Assert.Equal(4, plane.Asked);
        Assert.Equal(0, TurnCuts.Default.Cut(ref plane, from, corner, after, (into + onto) / 2, Pace, points));
    }

    [Fact]
    public void A_cut_given_a_negative_effort_for_its_sharp_legs_is_refused()
    {
        var plane = new Plane();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnCuts.Default.Cut(ref plane, new(0, 0), new(4_000, 0), new(4_000, 2_000), -1L, Pace, new MapPoint[4])
        );
    }

    [Theory]
    [InlineData(4_000, 0)] // straight on
    [InlineData(-4_000, 0)] // straight back
    [InlineData(0, 0)] // no leg out
    public void A_turn_with_no_corner_or_no_leg_stays_sharp(int x, int y) =>
        Assert.Empty(Cut(new(0, 0), new(4_000, 0), new(4_000 + x, y)));

    [Theory]
    [InlineData(11_000, 10_000, 10_000, 10_001)] // its ends both (10750, 10000)
    [InlineData(15_000, 10_000, 10_000, 10_005)] // its ends both (14600, 10000)
    public void A_turn_nearly_straight_back_whose_ends_round_to_one_point_stays_sharp(int cx, int cy, int ax, int ay) =>
        Assert.Empty(Cut(new(10_000, 10_000), new(cx, cy), new(ax, ay)));

    [Fact]
    public void Legs_too_short_to_cut_a_milli_tile_off_or_no_cut_set_leave_the_turn_sharp()
    {
        Assert.Empty(Cut(new(0, 0), new(3, 0), new(3, 3))); // a quarter of 3 is no milli-tile
        Assert.Empty(Cut(new(0, 0), new(4_000, 0), new(8_000, 1))); // a hair off straight: the cut changes nothing
        Assert.Empty(Cut(TurnCuts.None, new(0, 0), new(4_000, 0), new(4_000, 2_000)));
        Assert.Empty(Cut(new TurnCuts(TurnCuts.DefaultShare, 0), new(0, 0), new(4_000, 0), new(4_000, 2_000)));
        Assert.False(TurnCuts.None.Cuts);
        Assert.False(new TurnCuts(0, TurnCuts.DefaultMost).Cuts);
        Assert.False(new TurnCuts(TurnCuts.DefaultShare, 0).Cuts);
        Assert.True(TurnCuts.Default.Cuts);
    }

    [Fact]
    public void Settings_out_of_their_range_and_a_cut_without_room_or_pace_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurnCuts(-1, 400));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurnCuts(TurnCuts.MostShare + 1, 400));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurnCuts(TurnCuts.DefaultShare, -1));
        var plane = new Plane();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TurnCuts.Default.Cut(ref plane, new(0, 0), new(1, 0), new(1, 1), 0, new MapPoint[TurnCuts.MostPoints])
        );
        Assert.Throws<ArgumentException>(() =>
            TurnCuts.Default.Cut(ref plane, new(0, 0), new(1, 0), new(1, 1), Pace, new MapPoint[3])
        );
        // A point no map has: off its first corner, or past the most tiles a side.
        var past = (Map.MaxSide * Map.PerTile) + 1;
        foreach (var point in new MapPoint[] { new(-1, 0), new(0, -1), new(past, 0), new(0, past) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                TurnCuts.Default.Cut(ref plane, point, new(1, 0), new(1, 1), Pace, new MapPoint[4])
            );
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                TurnCuts.Default.Cut(ref plane, new(0, 0), point, new(1, 1), Pace, new MapPoint[4])
            );
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                TurnCuts.Default.Cut(ref plane, new(0, 0), new(1, 0), point, Pace, new MapPoint[4])
            );
        }
    }
}
