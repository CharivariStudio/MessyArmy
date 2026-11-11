using Loum.Presentation;

namespace Loum.Tests.Presentation;

/// <summary>
/// The 2:1 isometric projection (#116): tile corners and centres where the formula puts them, sim points drawn and
/// clicked back to the same milli-tile, a click anywhere on a tile's drawn diamond landing in that tile whatever the
/// camera's zoom and pan, and the eight sim directions facing the screen's eight.
/// </summary>
public sealed class IsometricTests
{
    private static readonly Isometric Projection = new(256); // the game's tile, Terrain.tres's

    // Milli-tile coordinates to try: each edge of a tile, of a map of the sim's most (32768 tiles), and spread between.
    private static readonly int[] Coordinates = Spread();

    private static int[] Spread()
    {
        var coordinates = new List<int> { 0, 1, 2, 499, 500, 501, 999, 1000, 1001, 32_767_999, 32_768_000, -1, -1000 };
        for (var c = 3; c < 32_768_000; c = (c * 7 / 4) + 13)
            coordinates.Add(c);
        return [.. coordinates];
    }

    [Fact]
    public void A_tile_is_a_diamond_its_corners_where_the_formula_puts_them()
    {
        Assert.Equal(new ScreenPoint(0, 0), Projection.TilesToScreen(0, 0)); // tile (0, 0)'s top corner
        Assert.Equal(new ScreenPoint(128, 64), Projection.TilesToScreen(1, 0)); // its right corner: (W/2, H/2)
        Assert.Equal(new ScreenPoint(-128, 64), Projection.TilesToScreen(0, 1)); // its left corner
        Assert.Equal(new ScreenPoint(0, 128), Projection.TilesToScreen(1, 1)); // its bottom corner
    }

    [Fact]
    public void A_tile_s_centre_is_its_middle_in_tiles_and_in_milli_tiles()
    {
        Assert.Equal(new ScreenPoint(0, 64), Projection.TileCentre(0, 0));
        Assert.Equal(new ScreenPoint(-256, 576), Projection.TileCentre(3, 5)); // ((3 − 5) × 128, (3 + 5 + 1) × 64)
        Assert.Equal(new ScreenPoint(-256, 576), Projection.MilliTilesToScreen(3_500, 5_500));
    }

    [Fact]
    public void The_inverse_takes_a_corner_and_a_centre_back_to_their_tiles()
    {
        Assert.Equal((1.0, 0.0), Projection.ScreenToTiles(128, 64));
        Assert.Equal((3.5, 5.5), Projection.ScreenToTiles(-256, 576));
        Assert.Equal((3_500, 5_500), Projection.ScreenToMilliTiles(-256, 576));
    }

    [Fact]
    public void A_tile_is_half_as_tall_as_it_is_wide()
    {
        Assert.Equal(256, Projection.TileWidth);
        Assert.Equal(128, Projection.TileHeight);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(64)]
    [InlineData(2)]
    [InlineData(100)] // no power of two: its divisions round
    [InlineData(254)]
    public void A_sim_point_drawn_then_clicked_back_is_the_same_milli_tile(int width)
    {
        var projection = new Isometric(width);
        foreach (var x in Coordinates)
        {
            foreach (var y in Coordinates)
            {
                var drawn = projection.MilliTilesToScreen(x, y);
                Assert.Equal((x, y), projection.ScreenToMilliTiles(drawn.X, drawn.Y));
            }
        }
    }

    [Fact]
    public void A_point_just_below_a_milli_tile_is_the_one_below()
    {
        // The slack takes back rounding, never a point a pointer could name: a hundredth of a milli-tile still counts.
        var drawn = Projection.TilesToScreen(1.99999, 0.5);

        Assert.Equal((1_999, 500), Projection.ScreenToMilliTiles(drawn.X, drawn.Y));
        Assert.Equal(-1, Space.MilliTiles(-0.00001));
        Assert.Equal(0, Space.MilliTiles(0.00099));
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0.07f, 1200, 4000)] // about the whole 64-tile map in view, as the game starts
    [InlineData(0.25f, 1200, -800)]
    [InlineData(0.7f, -4000.5f, 8000.25f)]
    [InlineData(1.7f, 493.6f, 3950.4f)]
    [InlineData(2, -8191.6f, 8191.6f)] // the closest, at the map's left corner
    public void A_click_on_a_tile_s_drawn_diamond_lands_in_that_tile_at_any_zoom_and_pan(
        float zoom,
        float panX,
        float panY
    )
    {
        // The camera as Godot's Camera2D applies it, in floats: view = (map − pan) × zoom + half the view, and back.
        var half = new System.Numerics.Vector2(576, 324);
        var pan = new System.Numerics.Vector2(panX, panY);
        foreach (var (tileX, tileY) in new[] { (0, 0), (63, 63), (0, 63), (63, 0), (31, 17), (5, 40) })
        {
            var centre = Projection.TileCentre(tileX, tileY);
            // Points across the diamond, |u| + |v| < 1 in half-diagonals, up to a hair from its edges.
            for (var u = -0.999; u <= 0.999; u += 0.0999)
            {
                var room = 0.999 - Math.Abs(u);
                foreach (var v in new[] { -room, -room / 2, 0, room / 2, room })
                {
                    var map = new System.Numerics.Vector2(
                        (float)(centre.X + (u * Projection.TileWidth / 2)),
                        (float)(centre.Y + (v * Projection.TileHeight / 2))
                    );
                    var view = ((map - pan) * zoom) + half;
                    var clicked = ((view - half) / zoom) + pan;

                    var (x, y) = Projection.ScreenToMilliTiles(clicked.X, clicked.Y);

                    Assert.Equal((tileX, tileY), (x / Space.PerTile, y / Space.PerTile));
                }
            }
        }
    }

    [Theory]
    [InlineData(1, 0, ScreenDirection.SouthEast)] // the sim's x
    [InlineData(0, 1, ScreenDirection.SouthWest)] // its y
    [InlineData(1, 1, ScreenDirection.South)]
    [InlineData(-1, 1, ScreenDirection.West)]
    [InlineData(-1, 0, ScreenDirection.NorthWest)]
    [InlineData(-1, -1, ScreenDirection.North)]
    [InlineData(0, -1, ScreenDirection.NorthEast)]
    [InlineData(1, -1, ScreenDirection.East)]
    public void Each_of_the_sim_s_eight_directions_faces_its_own_screen_direction(int x, int y, ScreenDirection facing)
    {
        Assert.Equal(facing, Isometric.Facing(x, y));
        Assert.Equal(facing, Isometric.Facing(x * 37L, y * 37L)); // whatever the speed
    }

    [Theory]
    [InlineData(1000, 300, ScreenDirection.SouthEast)] // on screen (1400, 1300): 43° below east
    [InlineData(1000, -300, ScreenDirection.East)] // (2600, 700): 15°
    [InlineData(1000, 656, ScreenDirection.SouthEast)] // (688, 1656): 67.44°, the border being 67.5°
    [InlineData(1000, 657, ScreenDirection.South)] // (686, 1657): 67.51°
    [InlineData(1000, -93, ScreenDirection.SouthEast)] // (2186, 907): 22.53°, the border being 22.5°
    [InlineData(1000, -94, ScreenDirection.East)] // (2188, 906): 22.49°
    public void A_move_between_two_directions_faces_the_nearest_on_screen(int x, int y, ScreenDirection facing) =>
        Assert.Equal(facing, Isometric.Facing(x, y));

    [Fact]
    public void No_move_has_no_facing() => Assert.Throws<ArgumentException>(() => Isometric.Facing(0, 0));

    [Theory]
    [InlineData(0)]
    [InlineData(-64)]
    [InlineData(63)]
    public void A_tile_width_that_isn_t_positive_and_even_is_refused(int width) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Isometric(width));

    [Fact]
    public void Space_floors_tiles_to_milli_tiles() => Assert.Equal(28_123, Space.MilliTiles(28.123));

    [Fact]
    public void Space_turns_milli_tiles_into_tiles() => Assert.Equal(28.123, Space.Tiles(28_123));

    [Fact]
    public void Space_interpolates_between_two_ticks_in_tiles() => Assert.Equal(1.25, Space.Tiles(1_000, 2_000, 0.25f));

    [Fact]
    public void Space_clamps_milli_tiles_to_an_int_s_range()
    {
        Assert.Equal(int.MaxValue, Space.MilliTiles(1e12));
        Assert.Equal(int.MinValue, Space.MilliTiles(-1e12));
    }
}
