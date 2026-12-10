using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Game.Tables;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// Whether a building may stand on a tile (#280, decisions 497, 500 and 503): every tile it would cover on the map,
/// buildable and free, each tile's own status in the answer, and the worst of them its refusal.
/// </summary>
public sealed class PlacementTests
{
    private const int Size = 16;

    private static GameData Data => GameDataFileTests.Data;

    // The data's terrains: a table made by hand has none buildable (MessyTerrains.Buildable).
    private static readonly MessyTerrains Ground = MessyTerrains.Of(Data);
    private static readonly byte Grass = (byte)Ground.Place(Terrains.Grass);
    private static readonly byte Water = (byte)Ground.Place(Terrains.Water);
    private static readonly MessyObjects Objects = MessyObjects.Of(Data);

    // A test's own buildings, asked by number: 0 a 2 by 2 hut, 1 an L, 2 one a row of three, 3 one tile, 4 a ruin no one
    // builds.
    private static readonly BuildingIndices Own = BuildingIndices.Own(
        ("hut", true, TileGrid.Of("##", "##")),
        ("corner", true, TileGrid.Of("##", "#.")),
        ("row", true, TileGrid.Of("###")),
        ("post", true, TileGrid.Of("#")),
        ("ruin", false, TileGrid.Of("#"))
    );

    // Own's rules on the data's terrains.
    private static readonly PlacementRules Rules = new(Own, Ground);

    private const int Hut = 0,
        Corner = 1,
        Row = 2,
        Post = 3,
        Ruin = 4;

    // A map of grass, `water` its tiles of water, `trees` a tree standing at each tile's centre.
    private static MessyMap Map((int X, int Y)[]? water = null, (int X, int Y)[]? trees = null)
    {
        var tiles = new byte[Size * Size];
        Array.Fill(tiles, Grass);
        foreach (var (x, y) in water ?? [])
            tiles[(y * Size) + x] = Water;
        var tree = Objects.Place("tree");
        var placed = (trees ?? [])
            .AsValueEnumerable()
            .Select(t => new PlacedObject(MessyMap.Centre(t.X, t.Y), tree))
            .ToArray();
        return new MessyMap(Ground, Size, tiles, Objects, placed);
    }

    private static PlaceAnswer Check(MessyMap map, int building, int x, int y)
    {
        var answer = new PlaceAnswer(Own.MostTiles);
        Placement.Check(map, Rules, building, x, y, answer);
        return answer;
    }

    private static PlaceTile[] Tiles(PlaceAnswer answer) => answer.Tiles.ToArray();

    // The answer's refusal is a tile's status cast: the three a tile can have keep the same numbers.
    [Fact]
    public void A_tiles_status_and_the_refusal_it_gives_share_their_number()
    {
        Assert.Equal(
            ((int)PlaceRefusal.OffMap, (int)PlaceRefusal.NotBuildable, (int)PlaceRefusal.Blocked),
            ((int)TileStatus.OffMap, (int)TileStatus.NotBuildable, (int)TileStatus.Blocked)
        );
    }

    // Decision 500: a 2 by 2 grid stands on its tile of lower x and y, so on (5, 5) it covers 5 to 6 each way.
    [Fact]
    public void On_grass_every_tile_is_free_where_the_footprint_puts_it()
    {
        var answer = Check(Map(), Hut, 5, 5);

        Assert.Null(answer.Refusal);
        Assert.Equal(
            [
                new PlaceTile(5, 5, TileStatus.Free),
                new PlaceTile(6, 5, TileStatus.Free),
                new PlaceTile(5, 6, TileStatus.Free),
                new PlaceTile(6, 6, TileStatus.Free),
            ],
            Tiles(answer)
        );
    }

    // Every tile is looked at past the first refused: the tiles on the map come after one off it, each its own status.
    [Fact]
    public void At_the_maps_edge_the_tiles_off_it_are_refused_and_those_on_it_looked_at()
    {
        var answer = Check(Map(water: [(0, 6)]), Hut, -1, 5);

        Assert.Equal(PlaceRefusal.OffMap, answer.Refusal);
        Assert.Equal(
            [
                new PlaceTile(-1, 5, TileStatus.OffMap),
                new PlaceTile(0, 5, TileStatus.Free),
                new PlaceTile(-1, 6, TileStatus.OffMap),
                new PlaceTile(0, 6, TileStatus.NotBuildable),
            ],
            Tiles(answer)
        );
    }

    [Fact]
    public void A_tile_a_tree_blocks_a_sub_tile_of_is_blocked()
    {
        var answer = Check(Map(trees: [(6, 6)]), Hut, 5, 5);

        Assert.Equal(PlaceRefusal.Blocked, answer.Refusal);
        Assert.Equal(TileStatus.Blocked, Tiles(answer)[3].Status);
        Assert.Equal(3, Tiles(answer).AsValueEnumerable().Count(static t => t.Status == TileStatus.Free));
    }

    // The worst refusal wins wherever its tile comes in the footprint's order: off the map over not buildable over
    // blocked.
    [Theory]
    [InlineData(Size - 1, new[] { Size - 2 }, new int[0], PlaceRefusal.OffMap)] // water first, off the map last
    [InlineData(0, new[] { 1 }, new int[0], PlaceRefusal.OffMap)] // off the map first, water last
    [InlineData(5, new[] { 4 }, new[] { 6 }, PlaceRefusal.NotBuildable)] // water first, a tree last
    [InlineData(5, new[] { 6 }, new[] { 4 }, PlaceRefusal.NotBuildable)] // a tree first, water last
    public void The_worst_tile_gives_the_refusal_whatever_its_place(
        int x,
        int[] water,
        int[] trees,
        PlaceRefusal refusal
    )
    {
        var map = Map(
            water: water.AsValueEnumerable().Select(static w => (w, 5)).ToArray(),
            trees: trees.AsValueEnumerable().Select(static t => (t, 5)).ToArray()
        );

        Assert.Equal(refusal, Check(map, Row, x, 5).Refusal);
    }

    // A grid's `.` is no part of the building (decision 500): water there refuses nothing.
    [Fact]
    public void A_free_tile_of_the_grid_is_never_looked_at()
    {
        var answer = Check(Map(water: [(6, 6)]), Corner, 5, 5);

        Assert.Null(answer.Refusal);
        Assert.Equal(3, answer.Tiles.Length);
    }

    [Theory]
    [InlineData(Ruin)]
    [InlineData(-1)]
    [InlineData(99)]
    public void A_number_that_is_no_constructible_building_is_no_such_building_with_no_tile(int number)
    {
        var map = Map();
        var answer = new PlaceAnswer(Own.MostTiles);
        Placement.Check(map, Rules, Hut, 5, 5, answer); // filled first: a reused answer keeps none of its tiles

        Placement.Check(map, Rules, number, 5, 5, answer);

        Assert.Equal((PlaceRefusal.NoSuchBuilding, 0), (answer.Refusal, answer.Tiles.Length));
    }

    // Decision 490: a map that takes no edit refuses a placement before anything else, whatever the building or the place,
    // an unknown number and a place off the map among them, with no tile to show wrong.
    [Theory]
    [InlineData(Hut, 5)]
    [InlineData(Ruin, 5)]
    [InlineData(99, 5)]
    [InlineData(Hut, Size + 3)]
    public void On_a_read_only_ground_a_placement_is_refused_before_anything_else(int number, int x)
    {
        var free = Map();
        var map = new MessyMap(Ground, Size, [.. free.Tiles], Objects, []) { ReadOnly = true };
        var answer = new PlaceAnswer(Own.MostTiles);
        Placement.Check(free, Rules, Hut, 5, 5, answer); // filled first: a reused answer keeps none of its tiles

        Placement.Check(map, Rules, number, x, 5, answer);

        Assert.Equal((PlaceRefusal.ReadOnlyMap, 0), (answer.Refusal, answer.Tiles.Length));
    }

    // A test's own table names no entry of the data: a command's value for the data's warehouse is no building of it.
    [Fact]
    public void A_data_entry_is_no_building_of_a_tests_own_table()
    {
        var answer = new PlaceAnswer(Own.MostTiles);

        Placement.Check(Map(), Rules, Data.Id(Buildings.Warehouse).AsRef, 5, 5, answer);

        Assert.Equal(PlaceRefusal.NoSuchBuilding, answer.Refusal);
    }

    [Fact]
    public void An_answer_checked_again_holds_the_second_check_alone()
    {
        var map = Map();
        var answer = new PlaceAnswer(Own.MostTiles);

        Placement.Check(map, Rules, Hut, Size - 1, Size - 1, answer);
        Placement.Check(map, Rules, Post, 3, 4, answer);

        Assert.Null(answer.Refusal);
        Assert.Equal([new PlaceTile(3, 4, TileStatus.Free)], Tiles(answer));
    }

    // An answer made for a smaller table (one kept across a hot reload) is refused as it was, never left half filled.
    [Fact]
    public void An_answer_too_small_for_the_building_is_refused_and_left_as_it_was()
    {
        var map = Map();
        var answer = new PlaceAnswer(1);
        Placement.Check(map, Rules, Post, 3, 4, answer);

        var error = Assert.Throws<InvalidOperationException>(() => Placement.Check(map, Rules, Hut, 5, 5, answer));

        Assert.StartsWith(
            "The answer holds 1 tiles and the building covers 4",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.Equal([new PlaceTile(3, 4, TileStatus.Free)], Tiles(answer));
    }

    // Decision 500 lets a grid leave its center tile free: the point it stands on is still the map's, or it's off it,
    // its covered tiles each free on the map all the same.
    [Fact]
    public void A_building_whose_free_center_tile_is_off_the_map_is_off_the_map()
    {
        var gate = BuildingIndices.Own(("gate", true, TileGrid.Of("..", "##")));
        var answer = new PlaceAnswer(gate.MostTiles);

        Placement.Check(Map(), new PlacementRules(gate, Ground), 0, 5, -1, answer);

        Assert.Equal(PlaceRefusal.OffMap, answer.Refusal);
        Assert.Equal([new PlaceTile(5, 0, TileStatus.Free), new PlaceTile(6, 0, TileStatus.Free)], Tiles(answer));
    }

    // A tile past int's range wraps, and lies off the map either way: refused, never thrown.
    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void A_tile_past_ints_range_is_off_the_map(int x)
    {
        var answer = Check(Map(), Row, x, 5);

        Assert.Equal(PlaceRefusal.OffMap, answer.Refusal);
        Assert.All(Tiles(answer), static t => Assert.Equal(TileStatus.OffMap, t.Status));
    }

    // The value a command holds, as the handler and a presenter's query ask: turned into a number with no allocation too.
    [Fact]
    public void A_check_by_a_commands_value_allocates_nothing()
    {
        var map = Map(water: [(6, 5)]);
        var buildings = BuildingIndices.Of(Data);
        var warehouse = Data.Id(Buildings.Warehouse).AsRef;
        var rules = new PlacementRules(buildings, Ground);
        var answer = new PlaceAnswer(buildings.MostTiles);
        Placement.Check(map, rules, warehouse, 5, 5, answer); // warmed

        var before = GC.GetAllocatedBytesForCurrentThread();
        Placement.Check(map, rules, warehouse, 5, 5, answer);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
    }
}
