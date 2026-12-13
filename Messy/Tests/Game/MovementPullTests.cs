using Messy.Game;
using Messy.Game.Systems;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// String pulling (decision 420's note, #114, the user's B): a unit's pace is the tile under it, so a straight line
/// at any angle is walked stretch by stretch, each tile's part at that tile's cost; a route is pulled straight only
/// where the line costs no more in that effort than the turns it replaces, never through a tile the unit can't cross,
/// nor past such a tile's corner or along its edge, as the search cuts no corner.
/// </summary>
public sealed class MovementPullTests
{
    private const int Delay = MovementTests.Delay;

    // A grass map of `size` tiles a side with `dirt` and `rock` where their keys say.
    private static MessyMap Map(int size, Func<int, int, string> terrain) => MovementTests.Map(size, terrain);

    private static long Line(MessyMap map, (int X, int Y) from, (int X, int Y) to) =>
        MovementTests.Line(map, new Position(from.X, from.Y), new Position(to.X, to.Y));

    [Fact]
    public void A_row_or_a_column_centre_to_centre_costs_what_the_search_counts_twice()
    {
        // A straight step's two halves, each at its tile's cost: 2,000 for each 1 of the two costs added, as the
        // search counts it (1,000 each), twice.
        var map = Map(4, static (x, _) => x >= 2 ? "dirt" : "grass");

        Assert.Equal(4_000, Line(map, (500, 500), (1_500, 500)));
        Assert.Equal(6_000, Line(map, (1_500, 500), (2_500, 500))); // grass onto dirt
        Assert.Equal(8_000, Line(map, (2_500, 500), (3_500, 500)));
        Assert.Equal(4_000, Line(map, (500, 500), (500, 1_500)));
        Assert.Equal(18_000, Line(map, (500, 500), (3_500, 500))); // the row, three steps
        Assert.Equal(18_000, Line(map, (3_500, 500), (500, 500))); // and back
    }

    [Fact]
    public void A_diagonal_through_a_corner_costs_the_two_tiles_it_joins_and_not_the_two_beside_it()
    {
        // 707 milli-tiles in each of the two tiles: 5,656 on grass, whatever the tiles beside the corner cost, where
        // the search counts the four; 11,312 between two of dirt.
        var open = Map(4, static (_, _) => "grass");
        var sides = Map(4, static (x, y) => (x, y) is (1, 0) or (0, 1) ? "dirt" : "grass");
        var dirt = Map(4, static (x, y) => (x, y) is (0, 0) or (1, 1) ? "dirt" : "grass");

        Assert.Equal(5_656, Line(open, (500, 500), (1_500, 1_500)));
        Assert.Equal(5_656, Line(sides, (500, 500), (1_500, 1_500)));
        Assert.Equal(11_312, Line(dirt, (500, 500), (1_500, 1_500)));
        Assert.Equal(5_656, Line(open, (1_500, 1_500), (500, 500)));
    }

    [Fact]
    public void A_line_at_an_angle_is_walked_stretch_by_stretch_each_at_its_tiles_cost()
    {
        // From (0, 0)'s centre to (2, 1)'s, 2,236 milli-tiles: four stretches of 559, in (0, 0), (1, 0), (1, 1) and
        // (2, 1), each ending where the line crosses a tile's edge, that edge's other coordinate rounded to the
        // milli-tile; 8,944 on grass, and 11,180 with (1, 0) dirt, its stretch at 8.
        var grass = Map(4, static (_, _) => "grass");
        var dirt = Map(4, static (x, y) => (x, y) == (1, 0) ? "dirt" : "grass");
        var from = new Position(500, 500);
        var to = new Position(2_500, 1_500);

        MovementSystem.Stretch(from, to, out var first, out var x, out var y);
        Assert.Equal((new Position(1_000, 750), 0, 0), (first, x, y));
        MovementSystem.Stretch(first, to, out var second, out x, out y);
        Assert.Equal((new Position(1_500, 1_000), 1, 0), (second, x, y));
        MovementSystem.Stretch(second, to, out var third, out x, out y);
        Assert.Equal((new Position(2_000, 1_250), 1, 1), (third, x, y));
        MovementSystem.Stretch(third, to, out var last, out x, out y);
        Assert.Equal((to, 2, 1), (last, x, y));
        Assert.Equal(8_944, MovementTests.Line(grass, from, to));
        Assert.Equal(11_180, MovementTests.Line(dirt, from, to));
        // Walking it, a goblin at 500 a tick arrives on the 18th tick on grass. Past the dirt the line, 11,180, costs
        // more than the route's turns, a diagonal to (1, 1) and a step east, 9,656: the unit walks those, 20 ticks,
        // its turn unwrapped; wrapped round the dirt's corner (decision 470), a milli-tile off it, 19.
        Assert.Equal(Delay + 18, Arrives(grass, from, to));
        Assert.Equal(Delay + 20, Arrives(dirt, from, to, wraps: false));
        Assert.Equal(Delay + 19, Arrives(dirt, from, to));
    }

    // The tick unit 1, put at `from` on `map` and sent to `to`, stands on it: through a map of 4 a side, where the
    // start is a tile the unit is moved to by an order first; its turns wrapped unless `wraps` says not.
    private static int Arrives(MessyMap map, Position from, Position to, bool wraps = true)
    {
        using var sim = MovementTests.New(map: map, wraps: wraps);
        var look = MovementTests.Look.On(sim);
        var unit = look.Units()[0].Id;
        sim.Send(0, new MoveUnit(unit, from));
        for (var tick = 0; tick < 200 && look.Units()[0].At != from; tick++)
            sim.Step();
        Assert.Equal(from, look.Units()[0].At);
        sim.Send(0, new MoveUnit(unit, to));
        for (var tick = 1; tick <= 200; tick++)
        {
            sim.Step();
            if (look.Units()[0].At == to)
                return tick;
        }
        return -1;
    }

    [Fact]
    public void A_line_through_a_blocked_tiles_corner_or_along_its_edge_isnt_open_but_its_ends_may_touch_one()
    {
        var corner = Map(4, static (x, y) => (x, y) == (1, 1) ? "rock" : "grass");
        var left = Map(4, static (x, y) => (x, y) == (0, 1) ? "rock" : "grass");
        var right = Map(4, static (x, y) => (x, y) == (1, 1) ? "rock" : "grass");
        var open = Map(4, static (_, _) => "grass");

        // Through the corner at (1,000, 1,000), the rock's: refused, as the search refuses that diagonal.
        Assert.Equal(-1, Line(corner, (500, 1_500), (1_500, 500)));
        Assert.Equal(5_656, Line(open, (500, 1_500), (1_500, 500)));
        // Along the edge at x = 1,000, with the rock on either side of it.
        Assert.Equal(-1, Line(left, (1_000, 500), (1_000, 2_500)));
        Assert.Equal(-1, Line(right, (1_000, 500), (1_000, 2_500)));
        Assert.Equal(8_000, Line(open, (1_000, 500), (1_000, 2_500)));
        // Ending on the rock's corner, from inside the tile across from it: open, the ends being exempt.
        Assert.Equal(2_828, Line(corner, (500, 500), (1_000, 1_000)));
        Assert.Equal(2_828, Line(corner, (1_000, 1_000), (500, 500)));
        // Through the rock itself.
        Assert.Equal(-1, Line(corner, (500, 1_500), (2_500, 1_500)));
        // From a point on an edge, the line going down the axis: its stretch is in the tile before the edge, the one
        // the point is on by the floor rule being across it. The rock at (0, 1), west of the edge at x = 1,000.
        Assert.Equal(-1, Line(left, (1_000, 1_500), (200, 1_500)));
        Assert.Equal(3_200, Line(open, (1_000, 1_500), (200, 1_500)));
        MovementSystem.Stretch(new Position(1_000, 1_500), new Position(200, 1_500), out _, out var x, out var y);
        Assert.Equal((0, 1), (x, y));
        // A stretch's end rounded onto a corner the line passes within half a milli-tile of: the four tiles round it
        // are checked, the rock among them.
        Assert.Equal(-1, Line(corner, (500, 999), (1_500, 1_001)));
        MovementSystem.Stretch(new Position(500, 999), new Position(1_500, 1_001), out var end, out _, out _);
        Assert.Equal(new Position(1_000, 1_000), end);
        Assert.Equal(4_000, Line(open, (500, 999), (1_500, 1_001)));
    }

    [Fact]
    public void A_sim_of_one_thread_has_a_path_worker_unless_told_otherwise_and_a_test_sim_none()
    {
        using var game = new Loum.Core.Sim(1, GameDataFileTests.Points, Loum.Core.SimStart.Empty, threads: 1);
        using var test = MovementTests.New(threads: 1);
        using var more = MovementTests.New(threads: 1, workers: 5);

        Assert.Equal((1, 0, 5), (game.PathWorkers, test.PathWorkers, more.PathWorkers));
        Assert.Equal(1, Loum.Core.Sim.DefaultPathWorkers);
    }
}
