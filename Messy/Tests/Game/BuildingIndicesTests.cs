using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game.Tables;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// The data's buildings as the placement check reads them (#280, decisions 500 and 503): which can be built, and the
/// tiles each covers from its centre tile, the lower middle for an even size, the first row the lowest y.
/// </summary>
public sealed class BuildingIndicesTests
{
    private static GameData Data => GameDataFileTests.Data;

    // One building, `hut`, constructible, covering `rows`.
    private static (int Dx, int Dy)[] TilesOf(params string[] rows) =>
        BuildingIndices.Own(("hut", true, TileGrid.Of(rows))).Tiles(0).ToArray();

    [Fact]
    public void The_real_datas_buildings_are_all_constructible_and_the_warehouse_covers_its_grid()
    {
        var buildings = BuildingIndices.Of(Data);
        var warehouse = buildings.Index.NumberOf(Buildings.Warehouse);

        // buildings.yaml: [ "###", "###" ], three wide and two high: its centre column 1, row 0.
        Assert.Equal([(-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)], buildings.Tiles(warehouse).ToArray());
        var most = 0;
        for (var number = 0; number < buildings.Index.Count; number++)
        {
            Assert.True(buildings.Constructible(number), $"`{buildings.Index.Keys[number]}` isn't constructible.");
            most = Math.Max(most, buildings.Tiles(number).Length);
        }
        Assert.Equal(most, buildings.MostTiles);
    }

    [Fact]
    public void An_odd_grid_stands_on_its_middle_tile()
    {
        Assert.Equal(
            [(-1, -1), (0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)],
            TilesOf("###", "###", "###")
        );
    }

    // Decision 500: of the two middles, the lower, so a 2 by 2 grid stands on its tile of lowest x and y.
    [Fact]
    public void An_even_grid_stands_on_the_lower_of_its_two_middles()
    {
        Assert.Equal([(0, 0), (1, 0), (0, 1), (1, 1)], TilesOf("##", "##"));
    }

    [Fact]
    public void A_free_tile_is_no_tile_it_covers()
    {
        Assert.Equal([(0, 0), (1, 0), (0, 1)], TilesOf("##", "#."));
    }

    // The first row is the lowest y, as a footprint's rows are read (decision 500); the first column the lowest x.
    [Theory]
    [InlineData(new[] { "#.", ".." }, 0, 0)]
    [InlineData(new[] { "..", "#." }, 0, 1)]
    [InlineData(new[] { ".#", ".." }, 1, 0)]
    public void The_first_row_is_the_lowest_y_and_the_first_column_the_lowest_x(string[] rows, int dx, int dy)
    {
        Assert.Equal([(dx, dy)], TilesOf(rows));
    }

    [Fact]
    public void A_building_with_no_footprint_covers_no_tile_and_the_buffer_holds_one_at_least()
    {
        var buildings = BuildingIndices.Own(("ruin", false, null));

        Assert.Equal(0, buildings.Tiles(0).Length);
        Assert.Equal((false, 1), (buildings.Constructible(0), buildings.MostTiles));
    }

    [Fact]
    public void The_buffer_holds_the_largest_footprint()
    {
        var buildings = BuildingIndices.Own(
            ("hut", true, TileGrid.Of("#")),
            ("hall", true, TileGrid.Of("###", "###")),
            ("ruin", false, null)
        );

        Assert.Equal(6, buildings.MostTiles);
    }

    [Fact]
    public void A_number_that_is_no_buildings_is_not_constructible()
    {
        var buildings = BuildingIndices.Own(("hut", true, TileGrid.Of("#")));

        Assert.Equal((false, false), (buildings.Constructible(-1), buildings.Constructible(1)));
    }

    [Fact]
    public void A_number_that_is_no_buildings_has_its_tiles_refused_saying_where_numbers_come_from()
    {
        var buildings = BuildingIndices.Own(("hut", true, TileGrid.Of("#")));

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => buildings.Tiles(1).Length);
        Assert.StartsWith("A building's number is 0 to 0: take it from Index", error.Message, StringComparison.Ordinal);
    }

    // Decision 503: no data holds a constructible building with no footprint, so neither does a test's own table.
    [Fact]
    public void A_tests_own_constructible_building_with_no_grid_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => BuildingIndices.Own(("hut", true, null)));

        Assert.StartsWith("`hut` is constructible with no grid", error.Message, StringComparison.Ordinal);
    }

    // One building, `hut`, constructible, covering `rows`: its shapes.
    private static Shapes ShapesOf(params string[] rows) =>
        BuildingIndices.Own(("hut", true, TileGrid.Of(rows))).Shapes(0)!; // !: a constructible building has a grid

    // What `rows`' shapes block standing on the centre of tile (0, 0), `subTiles` a side: each tile's mask by tile,
    // and the tiles it cuts.
    private static Dictionary<(int X, int Y), ulong> Blocked(int subTiles, params string[] rows)
    {
        var footprint = Loum.Values.Footprints.Of(subTiles, ShapesOf(rows), Loum.Values.Footprints.TileCentre)!; // !: a covered tile is cut
        var blocked = new Dictionary<(int X, int Y), ulong>();
        for (var y = 0; y < footprint.Masks.Height; y++)
        {
            for (var x = 0; x < footprint.Masks.Width; x++)
            {
                var (tx, ty) = (footprint.From.X + x, footprint.From.Y + y);
                if (footprint.Cuts(tx, ty))
                    blocked[(tx, ty)] = footprint.Masks[x, y];
            }
        }
        return blocked;
    }

    private static ulong Full(int subTiles) =>
        subTiles * subTiles >= 64 ? ulong.MaxValue : (1UL << (subTiles * subTiles)) - 1;

    // Decision 498: a covered tile is blocked whole, and its neighbours, whose nearest sub-tile's centre lies a tenth of
    // a tile from its edge at 5 a side, are neither blocked nor cut, at every side a map can have.
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void A_covered_tile_is_blocked_whole_and_no_tile_beside_it_is_cut(int subTiles)
    {
        Assert.Equal(new Dictionary<(int, int), ulong> { [(0, 0)] = Full(subTiles) }, Blocked(subTiles, "#"));
    }

    [Fact]
    public void The_warehouse_is_one_outline_of_four_corners_round_its_six_tiles()
    {
        var shapes = BuildingIndices.Of(Data).Shapes(BuildingIndices.Of(Data).Index.NumberOf(Buildings.Warehouse))!;

        Assert.Equal(1, shapes.Count);
        var ring = Assert.Single(shapes[0]);
        Assert.Equal(
            [(-1500, -500), (-1500, 1500), (1500, -500), (1500, 1500)],
            ring.AsValueEnumerable().Order().ToArray()
        );
    }

    // An L's outline turns six times, and its free tile is neither blocked nor cut.
    [Fact]
    public void An_ls_outline_has_six_corners_and_its_free_tile_is_left_free()
    {
        Assert.Equal(6, Assert.Single(ShapesOf("##", "#.")[0]).Count);
        Assert.Equal(
            new Dictionary<(int, int), ulong>
            {
                [(0, 0)] = Full(5),
                [(1, 0)] = Full(5),
                [(0, 1)] = Full(5),
            },
            Blocked(5, "##", "#.")
        );
    }

    // A free tile ringed by covered ones is a hole, a ring of its own: the even-odd rule leaves it free.
    [Fact]
    public void A_free_tile_ringed_by_covered_ones_is_a_hole_left_free()
    {
        var blocked = Blocked(5, "###", "#.#", "###");

        Assert.Equal(2, ShapesOf("###", "#.#", "###")[0].Count);
        Assert.Equal(8, blocked.Count);
        Assert.DoesNotContain((0, 0), blocked.Keys);
        Assert.All(blocked.Values, static mask => Assert.Equal(Full(5), mask));
    }

    // Two covered tiles meeting at a corner alone: their outline passes the shared corner twice, each still whole.
    [Fact]
    public void Tiles_meeting_at_a_corner_alone_are_each_blocked_whole()
    {
        Assert.Equal(
            new Dictionary<(int, int), ulong> { [(0, 0)] = Full(5), [(1, 1)] = Full(5) },
            Blocked(5, "#.", ".#")
        );
    }

    // The largest grid a footprint takes (decision 500), 14 a side: every tile blocked, the masks' limit held.
    [Fact]
    public void The_largest_grid_is_blocked_whole()
    {
        var rows = new string[TileGrid.MaxSide];
        Array.Fill(rows, new string('#', TileGrid.MaxSide));

        var blocked = Blocked(5, rows);

        Assert.Equal(TileGrid.MaxSide * TileGrid.MaxSide, blocked.Count);
        Assert.All(blocked.Values, static mask => Assert.Equal(Full(5), mask));
    }

    [Fact]
    public void A_footprints_bounds_are_the_rectangle_its_covered_tiles_fill_from_its_center_tile()
    {
        var buildings = BuildingIndices.Own(
            ("hall", true, TileGrid.Of("###", "###")),
            ("corner", true, TileGrid.Of(".#", "##")),
            ("ruin", false, null),
            ("gate", true, TileGrid.Of("..", "##")) // its center tile free: the rectangle still holds it
        );

        Assert.Equal(
            ((-1, 0, 3, 2), (0, 0, 2, 2), (0, 0, 0, 0), (0, 0, 2, 2)),
            (buildings.Bounds(0), buildings.Bounds(1), buildings.Bounds(2), buildings.Bounds(3))
        );
        Assert.Null(buildings.Shapes(2));
    }

    [Fact]
    public void The_datas_table_names_its_entries_and_a_tests_own_names_none()
    {
        Assert.Equal(
            (true, false),
            (
                BuildingIndices.Of(Data).Index.FromData,
                BuildingIndices.Own(("hut", true, TileGrid.Of("#"))).Index.FromData
            )
        );
    }
}
