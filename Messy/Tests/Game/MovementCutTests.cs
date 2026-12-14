using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// A walk's turns cut into short straight pieces (decisions 468 and 469): the cut a walker takes at a turn of its
/// pulled route, held in its walk and walked point by point with no search, the way on asked from the cut's last
/// point; a cut through what the walker can't cross left sharp; and on routes of every kind, each cut within its
/// settings and no route dearer for its cuts. The cut's own geometry is Loum's (<c>TurnCutsTests</c>). Each walk here
/// unwrapped (decision 470), so the turn round the wall's corner is the cut's, as it is where no corner is in its way;
/// the wraps have tests of their own (<c>MovementWrapTests</c>).
/// </summary>
public sealed class MovementCutTests
{
    private const int Delay = MovementTests.Delay;

    // What a walk went through until the unit stood still: the ticks it took, where it ended, the points it walked
    // straight between, its waypoints and its cuts' points, in order, as its walk held them tick by tick (`Walk.Next`,
    // then `Cut1` to `Cut3`), and each cut it took, with the point it took it at.
    internal sealed record Walked(
        int Ticks,
        Position At,
        List<Position> Points,
        List<(Position From, Position[] Cut)> Cuts
    );

    // Unit 1 of `sim` sent to `goal` and watched until it stands still. Fails when it ever stands on a point a walker
    // can't, or a line between two points it walks isn't open.
    internal static Walked Walk(Sim sim, MessyMap map, Position goal)
    {
        var look = MovementTests.Look.On(sim);
        var (unit, origin, _) = look.Units()[0];
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        sim.Send(0, new MoveUnit(unit, goal));
        var points = new List<Position>();
        var cuts = new List<(Position, Position[])>();
        var asked = origin; // where the walk last asked its way on from
        var at = origin;
        var ticks = 0;
        for (; ticks < 5_000; ticks++)
        {
            sim.Step();
            var walk = look.Units()[0].Walk;
            var before = at;
            at = look.Units()[0].At;
            Assert.True(
                map.Cost(walks, at) != 0,
                $"At {at} after {ticks + 1} ticks, on a point a walker can't stand on."
            );
            Position[] held = [walk.Next, .. Cuts(walk)];
            foreach (var point in held)
            {
                // Its start, where it waits for its first waypoint, is no point it walks to.
                if (point != origin && !points.AsValueEnumerable().TakeLast(4).Contains(point))
                    points.Add(point);
            }
            var from = held[^1];
            // A cut taken this tick: the walk asks from its last point now. Its first point is still ahead when the
            // unit stands on the line to it from where it asked, which a leg shorter than a tick can pass.
            if (from != asked && walk.CutsLeft > 0 && OnLine(asked, walk.Next, at, before))
                cuts.Add((asked, held));
            asked = from;
            if (at == walk.Goal && walk.Left == 0 && walk.Next == walk.Goal && ticks >= Delay)
                break;
        }
        var line = origin;
        foreach (var point in points)
        {
            Assert.True(MovementTests.Line(map, line, point) >= 0, $"The line from {line} to {point} isn't open.");
            line = point;
        }
        return new Walked(ticks + 1, at, points, cuts);
    }

    // The cut's points a walk holds after `Next`.
    private static Position[] Cuts(Walk walk) => [.. new[] { walk.Cut1, walk.Cut2, walk.Cut3 }[..walk.CutsLeft]];

    // True when `at` is on the line from `from` to `to`, within a milli-tile, or was at `before` there: the unit
    // walked toward `to` this tick.
    private static bool OnLine(Position from, Position to, Position at, Position before) =>
        Distance(from, to, at) <= 1.5 || Distance(from, to, before) <= 1.5;

    // How far `point` is from the line through `a` and `b`, in milli-tiles.
    private static double Distance(Position a, Position b, Position point)
    {
        double dx = b.X - a.X,
            dy = b.Y - a.Y;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        return length == 0 ? Apart(a, point) : Math.Abs((dx * (point.Y - a.Y)) - (dy * (point.X - a.X))) / length;
    }

    private static double Apart(Position a, Position b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    // The turn from the line `a` to `b` onto `b` to `c`, in degrees: 0 straight on.
    private static double Turn(Position a, Position b, Position c) => Turn(b.X - a.X, b.Y - a.Y, c.X - b.X, c.Y - b.Y);

    private static double Turn(double ux, double uy, double vx, double vy) =>
        Math.Abs(Math.Atan2((ux * vy) - (uy * vx), (ux * vx) + (uy * vy))) * 180 / Math.PI;

    // A grass map with a wall of rock east of where unit 1 starts under `MovementTests.EastSeed`, (x, y), down column
    // x + 1 from row y - 6 to row y + depth - 1: a unit sent from there to the tile 6 east and `depth` south walks down
    // column x, then along row y + depth, the line between cut by the wall, so its route turns once, a right angle at
    // the centre of tile (x, y + depth), the wall's last tile inside its corner. The wall leaves the start's tiles as
    // they are, so unit 1 starts there on it too.
    private static MessyMap Wall(int depth, out Position origin, out Position turn, out Position goal)
    {
        using var probe = MovementTests.New(seed: MovementTests.EastSeed, map: MovementTests.Grid(64));
        var start = MovementTests.Look.On(probe).Units()[0].At;
        int x = start.X / 1000,
            y = start.Y / 1000;
        origin = start;
        turn = MessyMap.Centre(x, y + depth);
        goal = MessyMap.Centre(x + 6, y + depth);
        return MovementTests.Grid(64, (tx, ty) => tx == x + 1 && ty >= y - 6 && ty < y + depth);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_right_angle_is_cut_in_two_pieces_through_its_arc_and_walked_a_tick_sooner(Search search)
    {
        // Legs of 3 and 6 tiles: 400 milli-tiles back along each, the most; a right angle, two pieces through the
        // middle of the quarter circle of radius 400 round (turn + 400, turn - 400), each bending 22.5° onto and off
        // the legs and 45° between them. 2,600 then 306 twice then 5,600 at 4 a milli-tile, 35,248, is 71 ticks at a
        // goblin's 500 where the sharp turn's 36,000 is 72; the way on asked from the cut's last point before it, so
        // no tick lost there.
        var sharpMap = Wall(3, out var origin, out var turn, out var goal);
        var map = Wall(3, out _, out _, out _);
        using var sharp = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: sharpMap,
            search: search,
            cuts: TurnCuts.None,
            wraps: false
        );
        using var cut = MovementTests.New(seed: MovementTests.EastSeed, map: map, search: search, wraps: false);

        var straight = Walk(sharp, sharpMap, goal);
        var walked = Walk(cut, map, goal);

        Assert.Equal([turn, goal], straight.Points);
        Assert.Equal(Delay + 72, straight.Ticks);
        Position[] points =
        [
            turn with
            {
                Y = turn.Y - 400,
            },
            new(turn.X + 117, turn.Y - 117),
            turn with
            {
                X = turn.X + 400,
            },
        ];
        Assert.Equal([.. points, goal], walked.Points);
        var (from, taken) = Assert.Single(walked.Cuts);
        Assert.Equal(origin, from);
        Assert.Equal(points, taken);
        Assert.Equal((Delay + 71, goal), (walked.Ticks, walked.At));
        Assert.Equal(22.5, Turn(origin, points[0], points[1]), 0.5);
        Assert.Equal(45, Turn(points[0], points[1], points[2]), 0.5);
        Assert.Equal(22.5, Turn(points[1], points[2], goal), 0.5);
    }

    [Fact]
    public void The_maps_settings_cut_a_turn_as_they_say_and_none_leaves_it_sharp()
    {
        // Half the shorter leg at most a tile: 1,000 back along each leg of a right angle with legs of 5 and 6 tiles;
        // and no cut at all. The data's own settings are the default, which every other walk here takes.
        var map = Wall(5, out _, out var turn, out var goal);
        using var wide = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            cuts: new TurnCuts(TurnCuts.MostShare, 1_000),
            wraps: false
        );

        var cut = Walk(wide, map, goal).Points;

        Assert.Equal(turn with { Y = turn.Y - 1_000 }, cut[0]);
        Assert.Equal(turn with { X = turn.X + 1_000 }, cut[^2]);
        var sharp = Wall(5, out _, out _, out _);
        using var none = MovementTests.New(seed: MovementTests.EastSeed, map: sharp, cuts: TurnCuts.None, wraps: false);
        Assert.Equal([turn, goal], Walk(none, sharp, goal).Points);
        Assert.Equal(TurnCuts.Default, GameDataFileTests.Points.Settings<MapSettings>().Cuts);
    }

    [Theory]
    [InlineData("turn_cut: 30, turn_cut_most: 0.25", 3_000, 250)]
    [InlineData("turn_cut: 0", 0, TurnCuts.DefaultMost)]
    [InlineData("turn_cut_most: 0", TurnCuts.DefaultShare, 0)]
    [InlineData("turn_cut: 50, turn_cut_most: 16", TurnCuts.MostShare, 16_000)]
    public void The_maps_turn_cut_settings_bake_to_basis_points_and_milli_tiles(string written, int share, int most)
    {
        var load = MovementTests.LoadText(Map($"size: 8, sub_tiles: 5, {written}"));

        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        Assert.Equal(new TurnCuts(share, most), data.Settings<MapSettings>().Cuts);
    }

    [Theory]
    [InlineData("turn_cut: 51", "`turn_cut` is ")]
    [InlineData("turn_cut: -1", "`turn_cut` is ")]
    [InlineData("turn_cut_most: 17", "`turn_cut_most` is ")]
    [InlineData("turn_cut_most: 0.0004", "tiles with at most three decimals")]
    public void A_turn_cut_setting_out_of_its_range_or_not_whole_milli_tiles_is_an_error(string written, string said)
    {
        var load = MovementTests.LoadText(Map($"size: 8, sub_tiles: 5, {written}"));

        Assert.Null(load.Data);
        Assert.Contains(load.Diagnostics, d => d.Message.Contains(said, StringComparison.Ordinal));
    }

    // A one-unit game's data with `map: { <map> }`.
    private static string Map(string map) =>
        $$"""
            sim: { ticks_per_second: 20 }
            start: { factions: 1 }
            map: { {{map}} }
            terrains:
              types:
                grass: { cost: { walk: 1 } }
                dirt: { cost: { walk: 2 } }
                water: { cost: {} }
                rock: { cost: {} }
            families: { types: { folk: { traits: {} } } }
            factions: { types: { band: { is: folk, recruits: { runner: 1 }, traits: {} } } }
            units:
              traits: { placed: {} }   # it stands on the map (decision 508), as the data's units do
              types:
                runner: { is: band, traits: { mobile: { speed: 2.5 } } }
            """;

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_cut_through_rock_leaves_the_turn_sharp(Search search)
    {
        // Cut back 2,000 along each leg, the arc's middle would be 586 milli-tiles inside the corner each way, on the
        // wall's last tile: the walk turns on the corner as it would with no cut.
        var map = Wall(5, out _, out var turn, out var goal);
        using var sim = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            search: search,
            cuts: new TurnCuts(TurnCuts.MostShare, 2_000),
            wraps: false
        );

        var walked = Walk(sim, map, goal);

        Assert.Equal([turn, goal], walked.Points);
        Assert.Empty(walked.Cuts);
    }

    public static TheoryData<string, Search> Routes =>
        new()
        {
            { "zigzag", Search.Mosaic },
            { "zigzag", Search.Jpsw },
            { "lake", Search.Mosaic },
            { "lake", Search.Jpsw },
            { "seed", Search.Mosaic },
            { "seed", Search.Jpsw },
        };

    [Theory]
    [MemberData(nameof(Routes))]
    public void Every_cut_of_a_route_keeps_within_its_settings_bends_evenly_and_the_route_is_no_slower(
        string route,
        Search search
    )
    {
        // Routes of many turns of every angle: the zigzag's walls, round the lake, and across seed 1's generated map of
        // mixed terrain to a far corner and back. Each cut: its corner where its first point's line from where it was
        // taken meets the perpendicular bisector of its first and last points, each as far from it; no further back
        // than the most, nor than a quarter of the leg in; and no bend between its pieces, nor onto them off the leg
        // in, past the turn over its pieces, give or take what rounding to the milli-tile bends a short piece. The
        // walk with its cuts arrives no later than the one with sharp turns, on the same goal.
        Func<MessyMap> made = route switch
        {
            "zigzag" => MovementTests.Zigzag,
            "lake" => MovementTests.Lake,
            _ => Generated,
        };
        var cuts = 0;
        foreach (var (x, y) in route == "seed" ? new[] { (4, 5), (57, 59) } : [(0, 0)])
        {
            var (sharpMap, map) = (made(), made()); // a map a sim: its routes are the sim's
            using var sharp = MovementTests.New(map: sharpMap, search: search, cuts: TurnCuts.None, wraps: false);
            using var sim = MovementTests.New(map: map, search: search, wraps: false);
            var origin = MovementTests.Look.On(sim).Units()[0].At;
            var goal = route switch
            {
                "zigzag" => origin with { Y = origin.Y + 10_000 },
                "lake" => new Position(44_700, origin.Y + 250),
                _ => MovementTests.Reachable(
                    map,
                    new PathReference(64, 64, map.Costs(map.Terrains.Kind(MessyTerrains.Walk))),
                    origin,
                    x,
                    y
                ),
            };

            var straight = Walk(sharp, sharpMap, goal);
            var walked = Walk(sim, map, goal);

            Assert.Equal((goal, goal), (straight.At, walked.At));
            Assert.True(walked.Ticks <= straight.Ticks, $"{walked.Ticks} ticks cut, {straight.Ticks} sharp");
            foreach (var (from, cut) in walked.Cuts)
                Within(from, cut);
            cuts += walked.Cuts.Count;
        }
        Assert.True(cuts >= 2, $"{cuts} cuts"); // the lake's two turns round its end, more on the others
    }

    // The checks of a cut taken at `from` (see above).
    private static void Within(Position from, Position[] cut)
    {
        double ux = cut[0].X - from.X,
            uy = cut[0].Y - from.Y;
        var inward = Math.Sqrt((ux * ux) + (uy * uy));
        (ux, uy) = (ux / inward, uy / inward);
        double cx = cut[^1].X - cut[0].X,
            cy = cut[^1].Y - cut[0].Y;
        var back = ((cx * cx) + (cy * cy)) / (2 * ((ux * cx) + (uy * cy)));
        double tx = cut[0].X + (back * ux),
            ty = cut[0].Y + (back * uy);
        var turn = Turn(ux, uy, cut[^1].X - tx, cut[^1].Y - ty);
        var leg = Math.Sqrt(Math.Pow(tx - from.X, 2) + Math.Pow(ty - from.Y, 2));
        Assert.True(
            back <= TurnCuts.DefaultMost + 1.5,
            $"Cut back {back} at a turn after {from}: {string.Join(" ", cut)}"
        );
        Assert.True(back <= (leg / 4) + 1.5, $"Cut back {back} on a leg of {leg}: {string.Join(" ", cut)}");
        var pieces = cut.Length - 1;
        var shortest = double.MaxValue;
        for (var i = 1; i < cut.Length; i++)
            shortest = Math.Min(shortest, Apart(cut[i - 1], cut[i]));
        if (shortest < 100)
            return; // a milli-tile's rounding bends so short a piece by more than the check holds
        Position[] walked = [from, .. cut];
        for (var i = 1; i < walked.Length - 1; i++)
        {
            var bend = Turn(walked[i - 1], walked[i], walked[i + 1]);
            Assert.True(bend <= (turn / pieces) + 1, $"A bend of {bend}° on a turn of {turn}° in {pieces} pieces");
        }
        var last = Turn(cut[^1].X - cut[^2].X, cut[^1].Y - cut[^2].Y, cut[^1].X - tx, cut[^1].Y - ty);
        Assert.True(last <= (turn / pieces) + 1, $"A bend of {last}° off a turn of {turn}° in {pieces} pieces");
    }

    // Unit 1 of a new sim on `Wall(3, ...)`, its waypoints coming `delay` ticks after they're asked, sent to its goal
    // and stepped until its walk is as `until` says, on its cut, where a save holds the cut's rest: between the cut's
    // first point and its last unless said. The sim, and the goal.
    private static Sim OnItsCut(
        out Position goal,
        Func<Walk, bool>? until = null,
        int delay = Delay,
        Search search = Search.Mosaic
    )
    {
        until ??= static walk => walk.CutsLeft == 1;
        var sim = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: Wall(3, out _, out _, out goal),
            delay: delay,
            search: search,
            wraps: false
        );
        var look = MovementTests.Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 0; tick < 200 && !until(look.Units()[0].Walk); tick++)
            sim.Step();
        Assert.True(until(look.Units()[0].Walk), $"{look.Units()[0].Walk}");
        return sim;
    }

    // `sim` saved to a file and loaded with `check` on `data`, onto a map of its own, `map` or `Wall(3, ...)`, its
    // waypoints coming `delay` ticks after they're asked, as `sim`'s must, its turns cut as `cuts` says, the data's
    // default unless said.
    private static SimLoad Saved(
        Sim sim,
        GameData data,
        SaveCheck check,
        int delay = Delay,
        MessyMap? map = null,
        TurnCuts? cuts = null,
        Search search = Search.Mosaic
    )
    {
        var folder = Directory.CreateTempSubdirectory("messy-cut-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            using (var capture = sim.Capture())
                capture.WriteAsync(path).GetAwaiter().GetResult(); // on the sim's thread, which an await would leave
            return Sim.Load(
                path,
                data,
                check,
                loaded =>
                    MessySystems.Add(
                        loaded,
                        map ?? Wall(3, out _, out _, out _),
                        delay,
                        search,
                        cuts: cuts,
                        wraps: false
                    ),
                1
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The ticks `sim` takes until unit 1 stands still, and where.
    private static (int Ticks, Position At) UntilStill(Sim sim)
    {
        var look = MovementTests.Look.On(sim);
        var ticks = 0;
        while (ticks < 2_000 && look.Units()[0] is var (_, at, walk) && !(at == walk.Goal && at == walk.Next))
        {
            sim.Step();
            ticks++;
        }
        return (ticks, look.Units()[0].At);
    }

    [Theory]
    [InlineData(Delay)]
    [InlineData(4)]
    public void A_save_taken_on_a_cut_loads_and_walks_on_as_the_sim_never_saved_does(int delay)
    {
        // Decision 469: the cut's rest is the walk's, so a save holds it, and a strict load walks it on, with the way
        // on asked again from its last point and taken on its tick (decision 415): the same ticks, the same sim. At a
        // delay of 4 ticks, 500 milli-tiles, the way on is asked from the cut's last point while a piece of 306 is
        // still to walk before it, so the save holds that ask too.
        using var played = OnItsCut(
            out var goal,
            delay == Delay ? null : static walk => walk.CutsLeft == 1 && walk.Due != 0,
            delay
        );
        var load = Saved(played, GameDataFileTests.Points, SaveCheck.Strict, delay);
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

        Assert.Equal(MovementTests.Look.On(played).Units(), MovementTests.Look.On(loaded).Units());
        var left = UntilStill(played);
        var after = UntilStill(loaded);
        Assert.Equal((goal, goal), (left.At, after.At));
        Assert.Equal(left.Ticks, after.Ticks);
        Assert.Equal(played.Checksum(), loaded.Checksum());
    }

    [Fact]
    public void An_order_on_a_cut_lets_it_go_and_asks_its_way_from_the_end_of_its_step()
    {
        // As any order mid-step (#112): it walks its step out and asks from there, the cut's rest let go with the way
        // it asked from the cut's last point, and it walks to its new goal.
        using var sim = OnItsCut(out _);
        var look = MovementTests.Look.On(sim);
        var (unit, _, _) = look.Units()[0];
        _ = Wall(3, out var to, out _, out _); // where unit 1 started: sent back there

        sim.Send(0, new MoveUnit(unit, to));
        sim.Step();

        var walk = look.Units()[0].Walk;
        Assert.Equal(
            (0, default(Position), default(Position), default(Position)),
            (walk.CutsLeft, walk.Cut1, walk.Cut2, walk.Cut3)
        );
        Assert.Equal((walk.StepEnd, to, sim.Tick + Delay), (walk.Next, walk.Goal, walk.Due));
        Assert.Equal(to, UntilStill(sim).At);
        Assert.Empty(look.Rejected);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void An_edit_closing_a_cuts_next_piece_stops_the_walker_at_its_point_to_ask_its_way_on(Search search)
    {
        // A cut 1,000 back along each leg of the right angle round a wall 5 tiles deep: from the corner's tile its last
        // piece runs into the tile east of the corner, made rock while the unit walks the cut's first piece. On the
        // cut's middle point the way to its last is closed: it stands there and asks its way on (decision 432), then
        // walks round the rock to its goal, on no tick on rock.
        var map = Wall(5, out _, out var turn, out var goal);
        using var sim = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            search: search,
            cuts: new TurnCuts(TurnCuts.MostShare, 1_000),
            wraps: false
        );
        var look = MovementTests.Look.On(sim);
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 0; tick < 200 && look.Units()[0].Walk.CutsLeft != 1; tick++)
            sim.Step();
        var middle = look.Units()[0].Walk.Next;
        Assert.Equal(1, look.Units()[0].Walk.CutsLeft);
        Assert.Equal(turn with { X = turn.X + 1_000 }, look.Units()[0].Walk.Cut1);

        sim.Send(0, SetTerrain.Of(GameDataFileTests.Points, Terrains.Rock, (turn.X / 1000) + 1, turn.Y / 1000, 1, 1));
        var stood = false;
        for (var tick = 0; tick < 2_000 && look.Units()[0].At != goal; tick++)
        {
            sim.Step();
            var (_, at, walk) = look.Units()[0];
            Assert.NotEqual(0, map.Cost(walks, at));
            stood |= at == middle && walk.Next == middle && walk.CutsLeft == 0 && walk.Due != 0 && walk.Left == 0;
        }

        Assert.True(stood, $"never stood on {middle} asking its way on");
        Assert.Equal(goal, look.Units()[0].At);
    }

    [Theory]
    [InlineData(Delay)]
    [InlineData(4)]
    public void A_tolerant_load_keeps_a_cut_that_still_holds_and_walks_on_as_the_sim_never_reloaded_does(int delay)
    {
        // Decision 475: across a data edit that changes nothing a walk reads, the cut's rest still passes the line
        // test, so the repair keeps it, and what the walk asked from its last point is asked again on its tick: the
        // same walk, the same ticks. At a delay of 4 the save holds that ask too.
        using var played = OnItsCut(
            out var goal,
            delay == Delay ? null : static walk => walk.CutsLeft == 1 && walk.Due != 0,
            delay
        );
        var load = Saved(played, MovementSaveTests.TraitAdded(), SaveCheck.Tolerant, delay);
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

        Assert.Equal(MovementTests.Look.On(played).Units(), MovementTests.Look.On(loaded).Units());
        Assert.Equal(1, MovementTests.Look.On(loaded).Units()[0].Walk.CutsLeft);
        Assert.Equal((UntilStill(played).Ticks, goal), UntilStill(loaded));
    }

    [Theory]
    [InlineData(Search.Mosaic, true)]
    [InlineData(Search.Jpsw, false)]
    public void A_tolerant_load_whose_routes_may_have_changed_lets_a_cut_go_and_the_walker_walks_on(
        Search search,
        bool dearer
    )
    {
        // Decision 475 keeps a held way only where the routes are the save's (LoadRepairs.RoutesKept). Grass made to
        // cost 3 changes the Mosaic's tables; JPSW keeps none, so whether its routes changed is never known. Either
        // way the repair asks the walker's way again, as before decision 475, and lets the cut go with what it asked
        // from the cut's last point: pulled again from the end of the step it's on, past the corner, it walks straight
        // to its goal, and gets there.
        using var played = OnItsCut(out var goal, search: search);
        var data = dearer
            ? GameDataFileTests.EditedPoints(
                "map.yaml",
                static text =>
                    text.Replace(
                        "grass: { look: { name: Grass }, cost: { walk: 1 }, buildable: true }",
                        "grass: { look: { name: Grass }, cost: { walk: 3 }, buildable: true }",
                        StringComparison.Ordinal
                    )
            )
            : MovementSaveTests.TraitAdded();
        var wall = Wall(3, out _, out _, out _);
        var walks = wall.Terrains.Kind(MessyTerrains.Walk);
        var map = MovementTests.Map(
            64,
            (x, y) => wall.Cost(walks, x, y) == 0 ? "rock" : "grass",
            MessyTerrains.Of(data)
        );
        var load = Saved(played, data, SaveCheck.Tolerant, map: map, search: search);
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

        var walk = MovementTests.Look.On(loaded).Units()[0].Walk;
        Assert.Equal((0, 0L, goal, goal), (walk.CutsLeft, walk.Due, walk.Next, walk.Goal));
        Assert.Equal(goal, UntilStill(loaded).At);
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_tolerant_load_closing_a_cuts_piece_lets_the_cut_go_and_the_walker_routes_on(Search search)
    {
        // A cut 1,000 back along each leg of the right angle round a wall 5 tiles deep, its last point the centre of
        // the tile east of the corner's, saved on the cut's first piece and loaded with that tile rock, the cut's last
        // point on it: the map's routes are no longer the save's (or, under JPSW, never known to be), so the repair
        // lets the cut go with what it asked, and pulls the walker afresh, which walks round the rock to its goal, on
        // no tick on rock.
        var cuts = new TurnCuts(TurnCuts.MostShare, 1_000);
        var map = Wall(5, out _, out var turn, out var goal);
        using var played = MovementTests.New(
            seed: MovementTests.EastSeed,
            map: map,
            search: search,
            cuts: cuts,
            wraps: false
        );
        var look = MovementTests.Look.On(played);
        played.Send(0, new MoveUnit(look.Units()[0].Id, goal));
        for (var tick = 0; tick < 200 && look.Units()[0].Walk.CutsLeft != 1; tick++)
            played.Step();
        var east = turn with { X = turn.X + 1_000 };
        Assert.Equal((1, east), (look.Units()[0].Walk.CutsLeft, look.Units()[0].Walk.Cut1));
        int tx = turn.X / MessyMap.TileSize,
            ty = turn.Y / MessyMap.TileSize;
        var walks = map.Terrains.Kind(MessyTerrains.Walk);
        var rocky = MovementTests.Grid(64, (x, y) => map.Cost(walks, x, y) == 0 || (x, y) == (tx + 1, ty));

        var load = Saved(
            played,
            MovementSaveTests.TraitAdded(),
            SaveCheck.Tolerant,
            map: rocky,
            cuts: cuts,
            search: search
        );
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

        var after = MovementTests.Look.On(loaded);
        var walk = after.Units()[0].Walk;
        Assert.Equal((0, goal), (walk.CutsLeft, walk.Goal));
        Assert.NotEqual(east, walk.Next);
        for (var tick = 0; tick < 2_000 && after.Units()[0].At != goal; tick++)
        {
            loaded.Step();
            Assert.NotEqual(0, rocky.Cost(walks, after.Units()[0].At));
        }
        Assert.Equal(goal, after.Units()[0].At);
    }

    [Fact]
    public void A_tolerant_load_changing_turn_cut_keeps_a_held_cut_that_still_holds()
    {
        // Decision 475 as built: the cut's settings aren't saved, so a load doesn't ask whether they changed. A cut held
        // through a load whose turns are no longer cut still holds, so it's kept as it was made, and the walker gets to
        // its goal.
        var map = MovementTests.Zigzag();
        using var played = MovementTests.New(map: map, wraps: false);
        var look = MovementTests.Look.On(played);
        var (unit, origin, _) = look.Units()[0];
        var goal = origin with { Y = origin.Y + 10_000 };
        played.Send(0, new MoveUnit(unit, goal));
        for (var tick = 0; tick < 200 && look.Units()[0].Walk.CutsLeft == 0; tick++)
            played.Step();
        var held = look.Units()[0].Walk;
        Assert.NotEqual(0, held.CutsLeft);

        var load = Saved(played, MovementSaveTests.TraitAdded(), SaveCheck.Tolerant, map: map, cuts: TurnCuts.None);
        using var loaded = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal} {load.Subject}");

        var after = MovementTests.Look.On(loaded);
        Assert.Equal(held, after.Units()[0].Walk);
        Assert.Equal(goal, UntilStill(loaded).At);
    }

    // Seed 1's generated map: terrain changing tile by tile, trees and boulders on it.
    private static MessyMap Generated()
    {
        using var probe = MovementTests.New(out var map);
        return map;
    }
}
