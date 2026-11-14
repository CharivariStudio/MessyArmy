using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The footprints (decisions 435, 437, 444 and 445): trunks and boulders standing anywhere to the milli-tile, each
/// masking the sub-tiles its shapes cover there, N a side, on the map; an order onto one moved as one onto rock is
/// (decision 440), and a masked tile uncrossable whole under both searches until m5b; at 2, 4, 5 and 8 sub-tiles a side.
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
        Assert.Equal((0, 0), (border.Cost(Walk, 9, 5), border.Cost(Walk, 10, 5))); // both crossed by nothing until m5b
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
    public void A_masked_tile_costs_nothing_crosses_it_until_m5b()
    {
        var map = Grass(OnTile(10, 5, Tree));

        Assert.Equal(0, map.Cost(Walk, 10, 5));
        Assert.Equal(0, map.Costs(Walk)[(5 * 64) + 10]);
        Assert.Equal(0, map.Costs()[(Walk * 64 * 64) + (5 * 64) + 10]);
        Assert.Equal(1, map.Cost(Walk, 11, 5));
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
    private static (Position Goal, int Rejected) Sent(MessyMap map, Position to)
    {
        using var sim = MovementTests.New(map: map);
        var look = MovementTests.Look.On(sim);
        sim.Send(0, new MoveUnit(look.Units()[0].Id, to));
        sim.Step();
        return (look.Units()[0].Walk.Goal, look.Rejected.Count);
    }

    [Theory]
    [InlineData(40_500, 32_500)] // on the trunk's own sub-tile
    [InlineData(40_600, 32_600)] // on a corner of it
    [InlineData(40_875, 32_875)] // beside it, on the same tile
    public void An_order_onto_a_trees_tile_goes_where_one_onto_rock_there_would(int x, int y)
    {
        // Decision 440: moved to the nearest place crossed, never refused, the tile whole until m5b.
        var to = new Position(x, y);
        var rock = MovementTests.Grid(64, static (tx, ty) => (tx, ty) == (40, 32));

        var onTree = Sent(Grass(OnTile(40, 32, Tree)), to);

        Assert.Equal((Sent(rock, to).Goal, 0), onTree);
        Assert.NotEqual((40, 32), (onTree.Goal.X / 1_000, onTree.Goal.Y / 1_000)); // off the tree's tile
    }

    // A walker sent past a wall of `objects`' map object 0 down column 40 but at row 10, each standing at `offset` from
    // its tile's corner: it gets there through the gap, never on a masked tile, nothing refused.
    private static void RoundTheWall(MessyObjects objects, Search search, (int X, int Y) offset)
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
        var throughGap = false;
        while (look.Units()[0].At != goal && ticks < 3_000)
        {
            sim.Step();
            ticks++;
            var at = look.Units()[0].At;
            Assert.Equal(0UL, map.Mask(at.X / 1_000, at.Y / 1_000)); // never on a masked tile
            throughGap |= at.X / 1_000 == 40;
        }

        Assert.Equal(goal, look.Units()[0].At);
        Assert.True(throughGap);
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
        // An order onto it goes where one onto rock on the tiles it masks would.
        var rock = MovementTests.Grid(64, (tx, ty) => footprint.Mask(tx, ty) != 0);
        Assert.Equal((Sent(rock, at).Goal, 0), Sent(map, at));
        RoundTheWall(objects, Search.Mosaic, (350, 450)); // each within its tile, so the gap stays open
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
                    if (mask != 0)
                        Assert.Equal(0, one.Cost(Walk, mx, my));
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
        using var sim = new Sim(1, GameDataFileTests.Data, SimStart.Empty, 1);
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
    [InlineData(Search.Mosaic, 13_409_793_173_460_752_595UL)]
    [InlineData(Search.Jpsw, 16_039_886_670_712_569_711UL)]
    public void A_map_without_footprints_walks_as_it_did_before_them(Search search, ulong expected)
    {
        // Every unit sent across the map, every unit's position and walk after each of 400 ticks folded into one
        // number, written here from the build before m4: a map with no mask on it is walked exactly as before. (The
        // sim's own checksum holds the data's sections too, which m4 adds one to.) Under the Mosaic, written again
        // when short routes came to be searched in the box round their goal (decision 447), which changed them.
        using var sim = MovementTests.New(map: Mixed(), search: search);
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
        // Moved off the tile, every one: none rejected, each going to a place beside it.
        var look = MovementTests.Look.On(sim);
        Send();
        sim.Step();
        Assert.Empty(look.Rejected);
        Assert.All(
            look.Units(),
            static unit => Assert.NotEqual((40, 32), (unit.Walk.Goal.X / 1_000, unit.Walk.Goal.Y / 1_000))
        );
    }
}
