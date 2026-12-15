using Loum.Presentation;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;
#if LOUM_NAMES
using Loum;
using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Tests.Game;
#endif

namespace Messy.Tests.Presenter;

/// <summary>
/// The map's structure for the presenter's debug view (decision 434): the dev-only queries (decision 517, #381), the
/// pieces and portals of the Mosaic and none of them under JPSW (decision 433), a unit's chain through them, the box
/// its route was searched in and the pieces it reaches, none of it in a release build; and the word of
/// <c>--search</c> a presenter hands <see cref="MessyGame"/>.
/// </summary>
public sealed class StructureTests
{
    [Theory]
    [InlineData("PiecesOf")]
    [InlineData("PortalsOf")]
    [InlineData("ChainOf")]
    [InlineData("ReachOf")]
    [InlineData("BoxOf")]
    [InlineData("MapStructure")]
    [InlineData("MapChain")]
    public void The_structure_queries_are_in_dev_builds_only(string name)
    {
        var type = typeof(SimSession).Assembly.GetType($"Loum.Presentation.{name}");
        Assert.Null(typeof(SimSession).GetMethod("Structure")); // the session's special calls they were
        Assert.Null(typeof(SimSession).GetMethod("Chain"));
#if LOUM_NAMES
        Assert.NotNull(type);
#else
        Assert.Null(type);
#endif
    }

    [Fact]
    public void A_search_s_word_that_is_neither_search_is_refused_saying_what_to_write()
    {
        var refused = Assert.Throws<ArgumentException>(() =>
            MessyGame.New(BakedContent.Data, 1, "astar", Factions.Goblin, Factions.Orc)
        );

        Assert.Equal("search", refused.ParamName);
        Assert.Contains("`astar`", refused.Message, StringComparison.Ordinal);
        Assert.Contains("--search mosaic", refused.Message, StringComparison.Ordinal);
        Assert.Contains("--search jpsw", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("mosaic")]
    [InlineData("jpsw")]
    public void Either_search_s_word_makes_a_game(string word)
    {
        // JPSW on the data with its units as points, as it refuses a body (decision 474, #213).
        var data = word == "jpsw" ? GameDataFileTests.Points : BakedContent.Data;
        var game = MessyGame.New(data, 1, word, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim);

        session.Step(1);

        Assert.Equal(6, session.Snapshot.Count);
    }

#if LOUM_NAMES
    private static readonly int Walk = MovementTests.Terrains.Kind(MessyTerrains.Walk);

    // A session on a sim on `map`, its routes searched by `search`, and what a watcher reads of the walkers.
    private static (SimSession Session, MovementTests.Look Look) New(MessyMap map, Search search = Search.Mosaic)
    {
        var sim = MovementTests.New(map: map, search: search);
        var look = MovementTests.Look.On(sim);
        return (new SimSession(sim), look);
    }

    // A map of 64 tiles a side: dirt west of column 25, grass east of it, where the units start, so two regions of
    // two costs and a piece each at least; rock where `rock` says.
    private static MessyMap Halves(Func<int, int, bool>? rock = null) =>
        MovementTests.Map(
            64,
            (x, y) =>
                rock?.Invoke(x, y) == true ? "rock"
                : x < 25 ? "dirt"
                : "grass"
        );

    // Unit 1 sent 20 tiles west, from the grass into the dirt, and ticked until it has its first waypoint.
    private static (SimId Unit, Position Goal) SendWest(SimSession session, MovementTests.Look look)
    {
        var (unit, start, _) = look.Units()[0];
        var goal = start with { X = start.X - 20_000 };
        session.Send(new MoveUnit(unit, goal));
        session.Step(1 + MovementTests.Delay);
        Assert.NotEqual(start, look.Units()[0].Walk.Next); // it has its first waypoint
        return (unit, goal);
    }

    private static int PieceAt(MapStructure structure, (int X, int Y) point) => structure.PieceAt(point.X, point.Y);

    // All grass, 64 tiles a side, with one object at tile (40, 20)'s centre whose one shape is a square of `outer`
    // milli-tiles each way from its point, a hole of `hole` each way in it when it's more than 0.
    private static MessyMap Squared(int outer, int hole)
    {
        static (int X, int Y)[] Square(int half) => [(-half, -half), (half, -half), (half, half), (-half, half)];
        var rings = hole > 0 ? new[] { Square(outer), Square(hole) } : [Square(outer)];
        var objects = new MessyObjects(5, [("square", new Shapes([rings]))]);
        var bare = MovementTests.Grid(64);
        return new MessyMap(
            bare.Terrains,
            bare.Size,
            bare.Tiles.ToArray(),
            objects,
            [new PlacedObject(MessyMap.Centre(40, 20), 0)]
        );
    }

    [Fact]
    public void The_word_mosaic_picks_the_Mosaic_and_the_word_jpsw_JPSW()
    {
        // On the data with its units as points (#213), as JPSW refuses a body: `Walk` is their kind.
        var mosaic = MessyGame.New(GameDataFileTests.Points, 1, "mosaic", Factions.Goblin, Factions.Orc);
        using var first = new SimSession(mosaic.Sim);
        var jpsw = MessyGame.New(GameDataFileTests.Points, 1, "jpsw", Factions.Goblin, Factions.Orc);
        using var second = new SimSession(jpsw.Sim);

        Assert.True(Asked.Structure(first, Walk).Pieced);
        Assert.False(Asked.Structure(second, Walk).Pieced);
    }

    [Fact]
    public void Under_the_Mosaic_the_structure_has_each_tile_s_piece_and_cost_and_the_portals()
    {
        var (session, _) = New(Halves(static (x, y) => (x, y) == (10, 10)));
        using var _ = session;

        var structure = Asked.Structure(session, Walk);

        Assert.True(structure.Pieced);
        Assert.Equal((64, 64), (structure.Width, structure.Height));
        Assert.Equal(64 * 64, Asked.Items(session.PiecesOf(Walk)).Length); // no tile a footprint cuts: one leaf each
        Assert.True(structure.PieceCount > 1, $"{structure.PieceCount} pieces"); // one a region, at least
        Assert.NotEmpty(structure.Portals);
        Assert.InRange(structure.Piece(0, 0), 0, structure.PieceCount - 1);
        Assert.True(structure.Cost(0, 0) > 0);
        Assert.Equal(structure.Piece(0, 0), structure.Piece(1, 0)); // one region, one storage tile: one piece
        Assert.InRange(structure.Piece(40, 0), 0, structure.PieceCount - 1);
        Assert.NotEqual(structure.Piece(0, 0), structure.Piece(40, 0)); // the dirt's and the grass's
        Assert.NotEqual(structure.Cost(0, 0), structure.Cost(40, 0));
        Assert.Equal((-1, 0), (structure.Piece(10, 10), structure.Cost(10, 10))); // rock: no walker crosses it
        Assert.Equal((-1, 0), (structure.Piece(64, 0), structure.Cost(0, -1))); // off the map
    }

    [Fact]
    public void Each_portal_is_a_step_between_two_tiles_of_two_pieces()
    {
        var (session, _) = New(Halves());
        using var _ = session;
        var structure = Asked.Structure(session, Walk);

        Assert.NotEmpty(structure.Portals);
        Assert.All(
            structure.Portals,
            portal =>
            {
                var (from, to) = (
                    PieceAt(structure, (portal.FromX, portal.FromY)),
                    PieceAt(structure, (portal.ToX, portal.ToY))
                );
                Assert.True(from >= 0 && to >= 0 && from != to, $"{portal}: pieces {from} and {to}");
                Assert.InRange(Math.Abs(portal.ToX - portal.FromX), 0, MessyMap.TileSize);
                Assert.InRange(Math.Abs(portal.ToY - portal.FromY), 0, MessyMap.TileSize);
            }
        );
    }

    [Fact]
    public void Under_JPSW_the_structure_has_no_piece_and_no_portal()
    {
        var (session, _) = New(MovementTests.Grid(64), Search.Jpsw);
        using var _ = session;

        var structure = Asked.Structure(session, Walk);

        Assert.Empty(Asked.Items(session.PiecesOf(Walk)));
        Assert.False(structure.Pieced);
        Assert.Equal((64, 64), (structure.Width, structure.Height));
        Assert.Equal(0, structure.PieceCount);
        Assert.Empty(structure.Portals);
        Assert.Equal((-1, 0), (structure.Piece(3, 3), structure.Cost(3, 3)));
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_kind_of_movement_the_map_hasn_t_has_no_structure(Search search)
    {
        var (session, _) = New(MovementTests.Grid(64), search);
        using var _ = session;

        foreach (var kind in new[] { -1, 99 })
        {
            Assert.Empty(Asked.Items(session.PiecesOf(kind)));
            Assert.Empty(Asked.Items(session.PortalsOf(kind)));
        }
    }

    [Fact]
    public void A_units_chain_starts_where_it_stands_and_ends_on_its_goal()
    {
        var (session, look) = New(MovementTests.Grid(64));
        using var _ = session;
        var (unit, goal) = SendWest(session, look);

        var chain = Asked.Chain(session, unit);

        var at = look.Units()[0].At;
        Assert.True(chain.Points.Count >= 2, $"{chain.Points.Count} points");
        Assert.Equal((at.X, at.Y), chain.Points[0]);
        Assert.Equal((goal.X, goal.Y), chain.Points[^1]);
    }

    [Fact]
    public void A_units_chain_whose_next_waypoint_is_its_goal_has_no_box()
    {
        // A straight walk on one terrain, well inside the box round its goal: the whole route is the way on, so its
        // next waypoint is its goal, no route is drawn past it, and no box (decision 447).
        var (session, look) = New(MovementTests.Grid(64));
        using var _ = session;
        var (unit, goal) = SendWest(session, look);

        var chain = Asked.Chain(session, unit);

        Assert.Equal([(look.Units()[0].At.X, look.Units()[0].At.Y), (goal.X, goal.Y)], chain.Points);
        Assert.Null(chain.Box);
    }

    [Fact]
    public void A_short_routes_chain_is_the_box_s_round_its_goal_and_a_long_one_crosses_a_portal_between_two_pieces()
    {
        // Decision 447: on a map of 256 tiles, unit 1 (at 126, 128) sent 20 tiles west, well inside the box round its
        // goal, round a wall of rock that holds its next waypoint off the goal; and another time 100 tiles east,
        // outside it, across storage tiles: that one's chain crosses a portal wherever two points in a row are of two
        // pieces.
        foreach (var (along, boxed) in new[] { (-20, true), (100, false) })
        {
            var (session, look) = New(
                MovementTests.Map(
                    256,
                    static (x, y) =>
                        x == 120 && y < 150 ? "rock"
                        : x < 25 ? "dirt"
                        : "grass"
                )
            );
            using var _ = session;
            var structure = Asked.Structure(session, Walk);
            var (unit, start, _) = look.Units()[0];
            Assert.Equal((126, 128), (start.X / MessyMap.TileSize, start.Y / MessyMap.TileSize)); // east of the wall
            var goal = start with { X = start.X + (along * 1_000) };
            session.Send(new MoveUnit(unit, goal));
            session.Step(1 + MovementTests.Delay);

            var chain = Asked.Chain(session, unit);

            Assert.Equal((goal.X, goal.Y), chain.Points[^1]);
            Assert.Equal(structure.PieceCount, chain.Reached.Count);
            if (boxed)
            {
                int x = goal.X / MessyMap.TileSize,
                    y = goal.Y / MessyMap.TileSize;
                var half = MapStructure.BoxHalf;
                Assert.Equal(
                    new MapBox(
                        Math.Max(0, x - half),
                        Math.Max(0, y - half),
                        Math.Min(structure.Width - 1, x + half),
                        Math.Min(structure.Height - 1, y + half)
                    ),
                    chain.Box
                );
                // A box's route crosses no portal: only the leg walked now, to the next waypoint, may, when it's a
                // portal's step, from one tile to the next. Here it's a walk of several tiles toward the wall's end.
                Assert.NotEqual((goal.X, goal.Y), chain.Points[1]);
                var (near, far) = (chain.Points[0], chain.Points[1]);
                var tiles = Math.Max(
                    Math.Abs((near.X / MessyMap.TileSize) - (far.X / MessyMap.TileSize)),
                    Math.Abs((near.Y / MessyMap.TileSize) - (far.Y / MessyMap.TileSize))
                );
                Assert.True(tiles > 1, $"The leg walked now is {tiles} tiles long.");
                Assert.Empty(chain.Crossings);
            }
            else
            {
                Assert.Null(chain.Box);
                Assert.NotEmpty(chain.Crossings);
                var changes = new List<int>();
                for (var i = 1; i < chain.Points.Count; i++)
                {
                    if (PieceAt(structure, chain.Points[i - 1]) != PieceAt(structure, chain.Points[i]))
                        changes.Add(i);
                }
                Assert.Equal(changes, chain.Crossings);
            }
        }
    }

    [Fact]
    public void A_units_chain_says_it_reaches_its_own_piece_and_not_one_walled_off()
    {
        // A ring of rock round tiles 4 to 6, far from the units: what's inside is a piece no route leads to.
        var (session, look) = New(Halves(static (x, y) => Math.Max(Math.Abs(x - 5), Math.Abs(y - 5)) == 2));
        using var _ = session;
        var structure = Asked.Structure(session, Walk);
        var (unit, at, _) = look.Units()[0];

        var chain = Asked.Chain(session, unit);

        var (own, walled) = (PieceAt(structure, (at.X, at.Y)), structure.Piece(5, 5));
        Assert.True(own >= 0 && walled >= 0 && own != walled, $"pieces {own} and {walled}");
        Assert.Equal(structure.PieceCount, chain.Reached.Count);
        Assert.True(chain.Reached[own]);
        Assert.False(chain.Reached[walled]);
        Assert.NotEqual(own, structure.Piece(0, 0));
        Assert.True(chain.Reached[structure.Piece(0, 0)]); // the dirt outside the ring, another piece it walks to
    }

    [Fact]
    public void On_a_tile_a_footprint_cuts_the_structure_has_each_sub_tile_s_piece_and_cost()
    {
        // A square of 500 on tile (40, 20)'s centre blocks its middle three by three sub-tiles; its ring of sixteen is
        // crossed, of the grass's one piece.
        var (session, _) = New(Squared(250, 0));
        using var _ = session;

        var structure = Asked.Structure(session, Walk);

        var grass = structure.Piece(0, 0);
        Assert.Equal(5, structure.SubTiles);
        Assert.Equal((25, 1, 0), (structure.Leaves(40, 20), structure.Leaves(39, 20), structure.Leaves(64, 0)));
        Assert.Equal(1, structure.PieceCount);
        Assert.Equal((grass, 1), (structure.LeafPiece(40, 20, 0), structure.LeafCost(40, 20, 0)));
        Assert.Equal((-1, 0), (structure.LeafPiece(40, 20, 12), structure.LeafCost(40, 20, 12))); // blocked
        Assert.Equal((-1, 0), (structure.LeafPiece(40, 20, 25), structure.LeafCost(40, 20, -1))); // no such leaf
        Assert.Equal((grass, 1), (structure.LeafPiece(39, 20, 0), structure.LeafCost(39, 20, 0))); // a whole tile's
        Assert.Equal((-1, 0), (structure.LeafPiece(39, 20, 1), structure.LeafCost(64, 0, 0)));
        Assert.Equal(grass, structure.Piece(40, 20)); // its first crossed sub-tile's
        Assert.Equal(grass, structure.PieceAt(40_100, 20_100));
        Assert.Equal(-1, structure.PieceAt(40_500, 20_500));
        Assert.Equal(grass, structure.PieceAt(39_500, 20_500));
        Assert.Equal(-1, structure.PieceAt(-1, 0));
        Assert.Equal(-1, structure.PieceAt(64_000, 0));
    }

    [Fact]
    public void A_piece_of_sub_tiles_alone_is_the_structure_s_and_a_units_chain_says_whether_it_reaches_it()
    {
        // A square ring round tile (40, 20)'s centre sub-tile blocks the eight round it: that one is a piece of its
        // own, no route leading to it, no tile's first crossed leaf (the tile's is its corner's, the grass's).
        var (session, look) = New(Squared(350, 100));
        using var _ = session;
        var structure = Asked.Structure(session, Walk);
        var (unit, _, _) = look.Units()[0];

        var chain = Asked.Chain(session, unit);

        var (grass, enclosed) = (structure.Piece(0, 0), structure.LeafPiece(40, 20, 12));
        Assert.Equal(2, structure.PieceCount);
        Assert.True(enclosed >= 0 && enclosed != grass, $"pieces {grass} and {enclosed}");
        Assert.Equal(grass, structure.Piece(40, 20));
        Assert.Equal(-1, structure.LeafPiece(40, 20, 6));
        Assert.Equal(enclosed, structure.PieceAt(40_500, 20_500));
        Assert.Equal(2, chain.Reached.Count);
        Assert.True(chain.Reached[grass]);
        Assert.False(chain.Reached[enclosed]);
    }

    [Fact]
    public void A_unit_standing_still_has_a_chain_of_the_point_it_stands_on()
    {
        var (session, look) = New(MovementTests.Grid(64));
        using var _ = session;
        var (unit, at, _) = look.Units()[0];

        var chain = Asked.Chain(session, unit);

        Assert.Equal([(at.X, at.Y)], chain.Points);
        Assert.Empty(chain.Crossings);
    }

    [Fact]
    public void Under_JPSW_a_units_chain_has_its_route_and_no_crossing_nor_piece()
    {
        var (session, look) = New(MovementTests.Grid(64), Search.Jpsw);
        using var _ = session;
        var (unit, goal) = SendWest(session, look);

        var chain = Asked.Chain(session, unit);

        Assert.Equal((goal.X, goal.Y), chain.Points[^1]);
        Assert.Empty(chain.Crossings);
        Assert.Empty(chain.Reached);
    }

    [Fact]
    public void A_unit_the_walk_doesn_t_know_has_no_chain()
    {
        var (session, _) = New(MovementTests.Grid(64));
        using var _ = session;

        Assert.Empty(Asked.Items(session.ChainOf(default)));
        Assert.Empty(Asked.Items(session.ReachOf(default)));
        Assert.Empty(Asked.Items(session.BoxOf(default)));
    }

    [Fact]
    public void A_chain_read_again_holds_the_new_answers_alone()
    {
        // A view keeps one chain and reads every answer into it: what it held before is gone.
        var (session, look) = New(MovementTests.Grid(64));
        using var _ = session;
        var (unit, _) = SendWest(session, look);
        var chain = Asked.Chain(session, unit);
        Assert.True(chain.Points.Count >= 2);

        var (chained, reaching, boxed) = (session.ChainOf(default), session.ReachOf(default), session.BoxOf(default));
        Assert.True(chained.TryGet(out var points));
        Assert.True(reaching.TryGet(out var reached));
        Assert.True(boxed.TryGet(out var box));
        chain.Read(points, reached, box);

        Assert.Equal((0, 0, 0, null), (chain.Points.Count, chain.Crossings.Count, chain.Reached.Count, chain.Box));
    }

    [Fact]
    public void Asking_a_chain_changes_nothing_in_the_sim()
    {
        var sim = MovementTests.New(map: MovementTests.Grid(64));
        var look = MovementTests.Look.On(sim);
        using var session = new SimSession(sim);
        _ = Asked.Structure(session, Walk);
        var (unit, _) = SendWest(session, look);
        var before = sim.Checksum();

        for (var i = 0; i < 3; i++)
            Assert.NotEmpty(Asked.Chain(session, unit).Points);

        Assert.Equal(before, sim.Checksum());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Asking_the_debug_views_queries_and_reading_them_allocates_nothing_once_grown(bool delayed)
    {
        // Decision 517: the handler's buffers and the views' structures grow once, then each ask reuses them. A map
        // with a tile a footprint cuts, a unit walking past it: every query has something to answer.
        var (session, look) = New(Squared(250, 0));
        using var _ = session;
        var (unit, _) = SendWest(session, look);
        var (structure, chain, costs) = (new MapStructure(), new MapChain(), new MapCosts());
        session.DelayAnswers = delayed;

        // Warmed by its first run, every buffer grown. Through Allocated, for its blocking GC before the first reading
        // (#202, #417): a background GC ending in the window would count bytes no ask made. Its native counts are the
        // process', which the tests running beside this one move: the managed bytes are this test's.
        var asked = Allocated.By(() => AskAndRead(session, unit, structure, chain, costs), times: 2);

        Assert.Equal(0, asked.ManagedBytes);
        Assert.True(structure.Pieced && structure.Leaves(40, 20) == 25, "the structure was read, its cut tile with it");
        Assert.True(chain.Points.Count >= 2 && chain.Reached.Count == structure.PieceCount, "the chain was read");
        Assert.True(costs.Dearest > 0, "the costs were read");
    }

    // A frame of a view's: every debug view's query asked once, as the views ask them, then read into what they keep,
    // by the next step when answers are delayed.
    private static void AskAndRead(
        SimSession session,
        SimId unit,
        MapStructure structure,
        MapChain chain,
        MapCosts costs
    )
    {
        var map = session.Map;
        var (route, tiles) = (session.RouteOf(unit), session.CostsOf(Walk));
        var (leaves, portals) = (session.PiecesOf(Walk), session.PortalsOf(Walk));
        var (points, reached, box) = (session.ChainOf(unit), session.ReachOf(unit), session.BoxOf(unit));
        if (route.Waiting)
            session.Step(0);
        if (!route.TryGet(out var waypoints) || waypoints.IsEmpty)
            Assert.Fail("The unit walks, but has no route.");
        _ = tiles.TryGet(out var tileCosts);
        costs.Read(map.Width, map.Height, tileCosts);
        _ = leaves.TryGet(out var pieces);
        _ = portals.TryGet(out var steps);
        structure.Read(map.Width, map.Height, map.SubTiles, pieces, steps);
        _ = points.TryGet(out var chained);
        _ = reached.TryGet(out var reaches);
        _ = box.TryGet(out var boxed);
        chain.Read(chained, reaches, boxed);
        session.Step(0); // the frame's end: its answers let go, their buffers emptied for the next
    }

    [Fact]
    public void With_answers_delayed_the_structure_and_the_chain_come_by_the_next_step_and_are_the_same()
    {
        // Decision 517's dev delay, as a sim on a worker thread answers: every ask waits, then answers as at once.
        var (session, look) = New(Halves());
        using var _ = session;
        var (unit, _) = SendWest(session, look);
        var leaves = Asked.Items(session.PiecesOf(Walk));
        var portals = Asked.Items(session.PortalsOf(Walk));
        var chain = Asked.Items(session.ChainOf(unit));
        var reached = Asked.Items(session.ReachOf(unit));
        session.DelayAnswers = true;

        var pieces = session.PiecesOf(Walk);
        var steps = session.PortalsOf(Walk);
        var chained = session.ChainOf(unit);
        var reaching = session.ReachOf(unit);

        Assert.True(pieces.Waiting && steps.Waiting && chained.Waiting && reaching.Waiting);
        session.Step(0);
        Assert.Equal(leaves, Asked.Items(pieces));
        Assert.Equal(portals, Asked.Items(steps));
        Assert.Equal(chain, Asked.Items(chained));
        Assert.Equal(reached, Asked.Items(reaching));
    }
#endif
}
