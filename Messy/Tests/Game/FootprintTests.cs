using Loum.Core;
using Loum.TestSupport;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The footprints (decisions 435 and 437, m4): trunks and boulders as 4×4 masks of sub-tiles on the map, an order
/// onto one moved as one onto rock is (decision 440), and a masked tile uncrossable whole under both searches until m5b.
/// </summary>
public sealed class FootprintTests
{
    // A trunk, one sub-tile; a boulder, four; a log lying across two tiles, from the one before its own along x.
    internal static readonly MessyObjects Objects = new([
        ("tree", new Footprint(new TileOffset(0, 0), TileMasks.Of("....", ".x..", "....", "...."))),
        ("boulder", new Footprint(new TileOffset(0, 0), TileMasks.Of("....", ".xx.", ".xx.", "...."))),
        ("log", new Footprint(new TileOffset(-1, 0), TileMasks.Of("........", "..xxxx..", "........", "........"))),
        ("bush", null),
    ]);

    private const int Tree = 0,
        Boulder = 1,
        Log = 2,
        Bush = 3;

    private static readonly int Walk = MovementTests.Terrains.Kind(MessyTerrains.Walk);

    // `bare`, its terrain as it is, with `placed` on it.
    internal static MessyMap With(MessyMap bare, params PlacedObject[] placed) =>
        new(bare.Terrains, bare.Size, bare.Tiles.ToArray(), Objects, placed);

    // All grass, 64 tiles a side, with `placed` on it.
    private static MessyMap Grass(params PlacedObject[] placed) => With(MovementTests.Grid(64), placed);

    [Fact]
    public void A_footprint_masks_the_sub_tiles_it_blocks_on_the_tiles_it_covers()
    {
        var map = Grass(new PlacedObject(10, 5, Tree), new PlacedObject(20, 5, Boulder), new PlacedObject(30, 5, Log));

        Assert.Equal(TileMasks.Bit(1, 1), map.Mask(10, 5));
        Assert.Equal(TileMasks.Of("....", ".xx.", ".xx.", "....")[0, 0], map.Mask(20, 5));
        // The log from the tile before its own: the right half of tile 29's second row, the left half of 30's.
        Assert.Equal(TileMasks.Bit(2, 1) | TileMasks.Bit(3, 1), map.Mask(29, 5));
        Assert.Equal(TileMasks.Bit(0, 1) | TileMasks.Bit(1, 1), map.Mask(30, 5));
        Assert.Equal(0, map.Mask(31, 5));
        Assert.Equal(0, map.Mask(10, 6));
        Assert.Equal(
            [new PlacedObject(10, 5, Tree), new PlacedObject(20, 5, Boulder), new PlacedObject(30, 5, Log)],
            map.Placed.ToArray()
        );
        Assert.Equal(["tree", "boulder", "log", "bush"], map.Objects.Keys);
    }

    [Fact]
    public void Footprints_on_one_tile_join_and_one_past_the_maps_edge_is_cut_there()
    {
        var map = Grass(new PlacedObject(7, 7, Tree), new PlacedObject(7, 7, Boulder), new PlacedObject(0, 3, Log));

        Assert.Equal(
            TileMasks.Bit(1, 1) | TileMasks.Bit(2, 1) | TileMasks.Bit(1, 2) | TileMasks.Bit(2, 2),
            map.Mask(7, 7)
        );
        Assert.Equal(TileMasks.Bit(0, 1) | TileMasks.Bit(1, 1), map.Mask(0, 3)); // its other half off the map
    }

    [Fact]
    public void A_map_object_without_a_footprint_masks_nothing()
    {
        var map = Grass(new PlacedObject(4, 4, Bush));

        Assert.Equal(0, map.Mask(4, 4));
        Assert.Equal(1, map.Cost(Walk, 4, 4));
    }

    [Fact]
    public void A_placed_object_off_the_map_or_of_no_map_object_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(new PlacedObject(64, 0, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(new PlacedObject(0, -1, Tree)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(new PlacedObject(0, 0, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass(new PlacedObject(0, 0, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Grass().Mask(64, 0));
    }

    [Fact]
    public void A_masked_tile_costs_nothing_crosses_it_until_m5b()
    {
        var map = Grass(new PlacedObject(10, 5, Tree));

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
                trees.Add(new PlacedObject(x, y, Tree));
        }
        using var sim = MovementTests.New(out var map, map: Grass([.. trees]));
        var look = MovementTests.Look.On(sim);

        Assert.All(look.Units(), unit => Assert.Equal(0, map.Mask(unit.At.X / 1_000, unit.At.Y / 1_000)));
        Assert.All(map.SpawnPlaces(), at => Assert.Equal(0, map.Mask(at.X / 1_000, at.Y / 1_000)));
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
    [InlineData(40_375, 32_375)] // on the trunk's own sub-tile
    [InlineData(40_500, 32_500)] // on a corner of it
    [InlineData(40_875, 32_875)] // beside it, on the same tile
    public void An_order_onto_a_trees_tile_goes_where_one_onto_rock_there_would(int x, int y)
    {
        // Decision 440: moved to the nearest place crossed, never refused, the tile whole until m5b.
        var to = new Position(x, y);
        var rock = MovementTests.Grid(64, static (tx, ty) => (tx, ty) == (40, 32));

        var onTree = Sent(Grass(new PlacedObject(40, 32, Tree)), to);

        Assert.Equal((Sent(rock, to).Goal, 0), onTree);
        Assert.NotEqual((40, 32), (onTree.Goal.X / 1_000, onTree.Goal.Y / 1_000)); // off the tree's tile
    }

    [Theory]
    [InlineData(Search.Mosaic)]
    [InlineData(Search.Jpsw)]
    public void A_walker_goes_round_a_wall_of_trees_through_its_one_gap(Search search)
    {
        // A wall of trees down column 40, but at row 10.
        var trees = new List<PlacedObject>();
        for (var y = 0; y < 64; y++)
        {
            if (y != 10)
                trees.Add(new PlacedObject(40, y, Tree));
        }
        using var sim = MovementTests.New(map: Grass([.. trees]), search: search);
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
            if (at.X / 1_000 == 40)
            {
                Assert.Equal(10, at.Y / 1_000); // never on a tree's tile
                throughGap = true;
            }
        }

        Assert.Equal(goal, look.Units()[0].At);
        Assert.True(throughGap);
    }

    [Fact]
    public void The_generator_places_trees_and_boulders_on_tiles_any_unit_stands_on_the_same_for_a_seed()
    {
        using var first = MovementTests.New(out var one, seed: 7);
        using var again = MovementTests.New(out var same, seed: 7);
        var objects = one.Objects;
        int tree = objects.Place(MapObjects.Tree),
            boulder = objects.Place(MapObjects.Boulder);

        Assert.Equal(one.Placed.ToArray(), same.Placed.ToArray());
        Assert.Contains(one.Placed.ToArray(), at => at.Entry == tree);
        Assert.Contains(one.Placed.ToArray(), at => at.Entry == boulder);
        foreach (var at in one.Placed)
        {
            Assert.Contains(one.Terrains.Keys[one.At(at.X, at.Y)], (string[])["grass", "dirt"]);
            Assert.Equal(objects.Footprint(at.Entry)!.Masks[0, 0], one.Mask(at.X, at.Y)); // !: each placed one has one
            Assert.Equal(0, one.Cost(Walk, at.X, at.Y));
        }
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
        var lacking = new MessyObjects([("tree", Objects.Footprint(Tree))]);
        var bare = new MessyObjects([("tree", null), ("boulder", null)]);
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
    [InlineData(Search.Mosaic, 8_766_622_242_898_258_900UL)]
    [InlineData(Search.Jpsw, 16_039_886_670_712_569_711UL)]
    public void A_map_without_footprints_walks_as_it_did_before_them(Search search, ulong expected)
    {
        // Every unit sent across the map, every unit's position and walk after each of 400 ticks folded into one
        // number, written here from the build before m4: a map with no mask on it is walked exactly as before. (The
        // sim's own checksum holds the data's sections too, which m4 adds one to.)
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
            map: FootprintTests.With(MovementTests.Grid(64), new PlacedObject(40, 32, 1))
        );
        var units = MovementTests.Ids(sim); // no watcher reading the rejections: its list would grow
        var turn = 0;
        void Send()
        {
            // Onto the boulder's tile, on and beside its sub-tiles, a goal each turn apart from the last.
            var to = turn++ % 2 == 0 ? new Position(40_400, 32_600) : new Position(40_900, 32_100);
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
