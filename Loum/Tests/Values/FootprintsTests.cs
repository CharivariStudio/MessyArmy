using Loum.Values;

namespace Loum.Tests.Values;

/// <summary>
/// The one function from an element's shapes to its masks (decisions 437, 439, 444 and 445): shapes of rings in
/// milli-tiles from the element's origin, moved to where it stands, a sub-tile blocked when one shape covers its centre
/// by the even-odd rule over its rings, the shapes joined, an edge or a vertex on a centre covering it, at 2, 4, 5 and 8
/// sub-tiles a side, whole numbers only. The first tests stand the element at the map's origin, four sub-tiles a side,
/// as m4 built it (its shapes then from its tile's corner).
/// </summary>
public sealed class FootprintsTests
{
    // At the map's origin, four sub-tiles a side.
    private static Footprint? Of(IReadOnlyList<IReadOnlyList<IReadOnlyList<(int X, int Y)>>> shapes) =>
        Footprints.Of(4, shapes, (0, 0));

    // One ring from its vertices, (x, y) pairs in milli-tiles.
    private static (int X, int Y)[] Ring(params int[] xy)
    {
        var ring = new (int X, int Y)[xy.Length / 2];
        for (var i = 0; i < ring.Length; i++)
            ring[i] = (xy[2 * i], xy[(2 * i) + 1]);
        return ring;
    }

    // The footprint of one shape of `rings` as the data writes it: its first tile, and its rows, one after the other.
    private static (TileOffset From, string Rows) Written(params (int X, int Y)[][] rings) => Joined([rings]);

    // The footprint of several shapes, as the data writes it.
    private static (TileOffset From, string Rows) Joined(params (int X, int Y)[][][] shapes)
    {
        var footprint = Of(shapes);
        Assert.NotNull(footprint);
        return (footprint.From, string.Join(' ', footprint.Masks.ToRows()));
    }

    [Fact]
    public void A_square_blocks_the_sub_tiles_whose_centres_it_holds()
    {
        Assert.Equal(
            (new TileOffset(0, 0), ".... .xx. .xx. ...."),
            Written(Ring(250, 250, 750, 250, 750, 750, 250, 750))
        );
    }

    [Fact]
    public void A_triangle_blocks_the_centres_under_its_slope_and_those_on_it()
    {
        // x + y = 1000 runs through (875, 125), (625, 375), (375, 625) and (125, 875): on the edge, covered.
        Assert.Equal((new TileOffset(0, 0), "xxxx xxx. xx.. x..."), Written(Ring(0, 0, 1_000, 0, 0, 1_000)));
    }

    [Fact]
    public void A_concave_shape_blocks_its_own_sub_tiles_only()
    {
        // An L: the tile's top half, and the left of its bottom half.
        Assert.Equal(
            (new TileOffset(0, 0), "xxxx xxxx xx.. xx.."),
            Written(Ring(0, 0, 1_000, 0, 1_000, 500, 500, 500, 500, 1_000, 0, 1_000))
        );
    }

    [Fact]
    public void A_ring_inside_another_is_a_hole()
    {
        Assert.Equal(
            (new TileOffset(0, 0), "xxxx x..x x..x xxxx"),
            Written(Ring(0, 0, 1_000, 0, 1_000, 1_000, 0, 1_000), Ring(250, 250, 750, 250, 750, 750, 250, 750))
        );
    }

    [Fact]
    public void A_shape_over_four_tiles_gives_each_its_mask()
    {
        var footprint = Of([
            [Ring(500, 500, 1_500, 500, 1_500, 1_500, 500, 1_500)],
        ]);

        Assert.NotNull(footprint);
        Assert.Equal((new TileOffset(0, 0), 2, 2), (footprint.From, footprint.Masks.Width, footprint.Masks.Height));
        Assert.Equal(
            ["........", "........", "..xxxx..", "..xxxx..", "..xxxx..", "..xxxx..", "........", "........"],
            footprint.Masks.ToRows()
        );
        // Each tile its quarter: the bottom right of (0, 0), the top left of (1, 1).
        Assert.Equal(
            TileMasks.Bit(4, 2, 2) | TileMasks.Bit(4, 3, 2) | TileMasks.Bit(4, 2, 3) | TileMasks.Bit(4, 3, 3),
            footprint.Mask(0, 0)
        );
        Assert.Equal(
            TileMasks.Bit(4, 0, 0) | TileMasks.Bit(4, 1, 0) | TileMasks.Bit(4, 0, 1) | TileMasks.Bit(4, 1, 1),
            footprint.Mask(1, 1)
        );
        Assert.Equal(0UL, footprint.Mask(2, 2));
    }

    [Fact]
    public void A_shape_before_the_elements_tile_starts_from_a_tile_before_it()
    {
        // Centred on the element's tile's corner: a quarter in each of the four tiles round it.
        Assert.Equal(
            (new TileOffset(-1, -1), "........ ........ ..xxxx.. ..xxxx.. ..xxxx.. ..xxxx.. ........ ........"),
            Written(Ring(-500, -500, 500, -500, 500, 500, -500, 500))
        );
    }

    [Fact]
    public void A_centre_on_an_edge_is_covered()
    {
        // A band whose two long edges run through the first two rows of centres.
        Assert.Equal(
            (new TileOffset(0, 0), "xxxx xxxx .... ...."),
            Written(Ring(0, 125, 1_000, 125, 1_000, 375, 0, 375))
        );
    }

    [Fact]
    public void A_centre_on_a_vertex_is_covered()
    {
        // A small triangle whose one corner is a centre, holding no other.
        Assert.Equal((new TileOffset(0, 0), ".... .... ..x. ...."), Written(Ring(625, 625, 700, 700, 625, 700)));
    }

    [Fact]
    public void A_centre_level_with_a_vertex_is_counted_once()
    {
        // A diamond whose side corners lie level with a row of centres, beside them: the ray from each centre of
        // that row meets a vertex, which counts on one side only, so the centre inside is covered and those out
        // aren't.
        Assert.Equal(
            (new TileOffset(0, 0), ".... .x.. .... ...."),
            Written(Ring(375, 200, 450, 375, 375, 550, 300, 375))
        );
    }

    [Fact]
    public void No_shape_an_empty_one_or_an_empty_ring_covers_nothing()
    {
        Assert.Null(Of([]));
        Assert.Null(
            Of([
                [],
            ])
        );
        Assert.Null(
            Of([
                [
                    [],
                ],
            ])
        );
    }

    [Fact]
    public void Two_overlapping_shapes_block_their_overlap_too()
    {
        // Two squares sharing the tile's middle: under one even-odd rule the middle would cancel.
        Assert.Equal(
            (new TileOffset(0, 0), "xxx. xxx. xxx. ...."),
            Joined([Ring(0, 0, 750, 0, 750, 750, 0, 750)], [Ring(250, 250, 750, 250, 750, 750, 250, 750)])
        );
        Assert.Equal(
            (new TileOffset(0, 0), "xxx. xxxx xxxx .xxx"),
            Joined([Ring(0, 0, 750, 0, 750, 750, 0, 750)], [Ring(250, 250, 1_000, 250, 1_000, 1_000, 250, 1_000)])
        );
    }

    [Fact]
    public void A_shape_with_a_hole_keeps_it_beside_another_shape()
    {
        Assert.Equal(
            (new TileOffset(0, 0), "xxxx x..x x..x xxxx"),
            Joined(
                [Ring(0, 0, 1_000, 0, 1_000, 1_000, 0, 1_000), Ring(250, 250, 750, 250, 750, 750, 250, 750)],
                [Ring(0, 0, 250, 0, 250, 250, 0, 250)] // over a corner of the first: one rule over all would cancel it
            )
        );
    }

    [Fact]
    public void A_shape_lying_in_another_shapes_hole_fills_it()
    {
        Assert.Equal(
            (new TileOffset(0, 0), "xxxx xx.x x..x xxxx"),
            Joined(
                [Ring(0, 0, 1_000, 0, 1_000, 1_000, 0, 1_000), Ring(250, 250, 750, 250, 750, 750, 250, 750)],
                [Ring(100, 100, 450, 100, 450, 450, 100, 450)] // into the hole and over the solid: neither cancels
            )
        );
    }

    [Fact]
    public void A_degenerate_polygon_covers_nothing_not_even_its_edges()
    {
        Assert.Null(
            Of([
                [Ring(0, 125, 1_000, 125, 500, 125)],
            ])
        ); // a line through four centres
        Assert.Null(
            Of([
                [Ring(125, 125, 375, 125)],
            ])
        ); // two vertices
        Assert.Null(
            Of([
                [Ring(125, 125, 125, 125, 125, 125)],
            ])
        ); // one point, thrice
    }

    [Fact]
    public void A_shape_holding_no_centre_covers_nothing()
    {
        Assert.Null(
            Of([
                [Ring(0, 0, 100, 0, 100, 100, 0, 100)],
            ])
        );
    }

    [Fact]
    public void A_vertex_too_far_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Of([
                [Ring(0, 0, Footprints.MaxReach + 1, 0, 0, 1_000)],
            ])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Of([
                [Ring(0, 0, 1_000, 0, 0, -Footprints.MaxReach - 1)],
            ])
        );
    }

    [Fact]
    public void The_limit_holds_for_the_shapes_together()
    {
        // Two shapes of 8 tiles each, side by side: 16 tiles together, past the span.
        var error = Assert.Throws<ArgumentException>(() =>
            Of([
                [Ring(0, 0, 8_000, 0, 8_000, 1_000, 0, 1_000)],
                [Ring(8_000, 0, 16_000, 0, 16_000, 1_000, 8_000, 1_000)],
            ])
        );
        Assert.StartsWith(
            "A footprint's shapes span less than 15 tiles a side",
            error.Message,
            StringComparison.Ordinal
        );
        // Two specks 70 tiles apart, a centre each: their box together is past it, whatever they cover.
        Assert.Throws<ArgumentException>(() =>
            Of([
                [Ring(100, 100, 200, 100, 200, 200, 100, 200)],
                [Ring(70_100, 100, 70_200, 100, 70_200, 200)],
            ])
        );
        // A sliver along y holding no centre at all, 15 tiles long.
        Assert.Throws<ArgumentException>(() =>
            Of([
                [Ring(0, 0, 10, 15_000, 0, 15_000)],
            ])
        );
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void The_widest_shape_allowed_touches_at_most_sixteen_tiles_wherever_it_stands(int n)
    {
        // A bar just under 15 tiles long, on a row of centres: whatever the point along x, sixteen tiles at most.
        var bar = new Shapes([
            [Ring(-7_499, -1, 7_500, -1, 7_500, 1, -7_499, 1)],
        ]);
        for (var x = 0; x < 1_000; x += 7)
        {
            var footprint = Footprints.Of(n, bar, (x, 500 / n)); // a row of centres, 62.5 within ±1 of 62 at eight
            Assert.NotNull(footprint);
            Assert.InRange(footprint.Masks.Width, 15, TileMasks.MaxSide);
        }
    }

    [Fact]
    public void Null_polygons_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Of(null!)); // !: what's tested
        Assert.Throws<ArgumentNullException>(() => Footprints.Of(4, (Shapes)null!, (0, 0))); // !: what's tested
        Assert.Throws<ArgumentNullException>(() => Of([null!])); // !: what's tested
        Assert.Throws<ArgumentNullException>(() =>
            Of([
                [null!],
            ])
        ); // !: what's tested
    }

    // A square of 400 milli-tiles a side round the origin: what the tests below stand at points of a tile.
    private static readonly Shapes Square = new([
        [Ring(-200, -200, 200, -200, 200, 200, -200, 200)],
    ]);

    // A trunk as Messy's tree draws it: a thin diamond round its origin, 150 milli-tiles each way.
    private static readonly Shapes Trunk = new([
        [Ring(-150, 0, 0, -150, 150, 0, 0, 150)],
    ]);

    // The footprint of `shapes` at `n` sub-tiles a side standing at `at`, as rows from its first tile.
    private static (TileOffset From, string Rows) At(int n, Shapes shapes, (int X, int Y) at)
    {
        var footprint = Footprints.Of(n, shapes, at);
        Assert.NotNull(footprint);
        return (footprint.From, string.Join(' ', footprint.Masks.ToRows()));
    }

    [Theory]
    [InlineData(2, ".. .. .. ..")]
    [InlineData(4, ".... .xx. .xx. ....")]
    [InlineData(5, "..... .xxx. .xxx. .xxx. .....")]
    [InlineData(8, "........ ........ ..xxxx.. ..xxxx.. ..xxxx.. ..xxxx.. ........ ........")]
    public void A_shape_at_a_tiles_centre_blocks_the_centres_it_holds_at_every_size(int n, string rows)
    {
        // Its edges at 300 and 700: at two a side the centres, 250 and 750, lie outside; at eight, 312.5 to 687.5 in.
        if (rows.Contains('x', StringComparison.Ordinal))
            Assert.Equal((new TileOffset(0, 0), rows), At(n, Square, Footprints.TileCentre));
        else
            Assert.Null(Footprints.Of(n, Square, Footprints.TileCentre));
    }

    [Theory]
    [InlineData(2, null)]
    [InlineData(4, null)]
    [InlineData(5, "..... ..... ..x.. ..... .....")]
    [InlineData(8, "........ ........ ........ ...xx... ...xx... ........ ........ ........")]
    public void A_thin_trunk_at_a_tiles_centre_blocks_its_centre_sub_tile_at_five(int n, string? rows)
    {
        // Decision 445: five gives a tile a centre sub-tile; at four the trunk falls between the centres of four.
        if (rows is null)
            Assert.Null(Footprints.Of(n, Trunk, Footprints.TileCentre));
        else
            Assert.Equal((new TileOffset(0, 0), rows), At(n, Trunk, Footprints.TileCentre));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public void A_shape_moved_by_whole_tiles_blocks_the_same_sub_tiles_of_its_new_tile(int n)
    {
        var rest = Footprints.Of(n, Square, (250, 250));
        var moved = Footprints.Of(n, Square, (7_250, 3_250));

        Assert.NotNull(rest);
        Assert.NotNull(moved);
        Assert.Equal(rest.Masks, moved.Masks);
        Assert.Equal(new TileOffset(rest.From.X + 7, rest.From.Y + 3), moved.From);
    }

    [Fact]
    public void A_shape_follows_its_point_to_the_milli_tile_across_tile_borders()
    {
        // At five a side, the square of 400 covers the centres within 200 of its point: at (1000, 500), on the border
        // between tiles 0 and 1, the last column of tile 0 and the first of tile 1, three rows each.
        Assert.Equal(
            (new TileOffset(0, 0), ".......... ....xx.... ....xx.... ....xx.... .........."),
            At(5, Square, (1_000, 500))
        );
        // A milli-tile on, at (1001, 500), the centre at 1300 is 299 away: no more; at (1100, 500), it and the one at
        // 900 are 200 away, on the edges.
        Assert.Equal(At(5, Square, (1_000, 500)), At(5, Square, (1_001, 500)));
        Assert.Equal(
            (new TileOffset(0, 0), ".......... ....xxx... ....xxx... ....xxx... .........."),
            At(5, Square, (1_100, 500))
        );
        // Below the map's origin, its first tile is before the first.
        Assert.Equal(new TileOffset(-1, -1), At(5, Square, (0, 0)).From);
    }

    [Fact]
    public void A_point_past_the_bound_or_a_size_not_allowed_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Footprints.Of(5, Square, (Footprints.MaxPosition + 1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Footprints.Of(5, Square, (0, -Footprints.MaxPosition - 1)));
        Assert.NotNull(Footprints.Of(5, Square, (Footprints.MaxPosition, -Footprints.MaxPosition)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Footprints.Of(3, Square, (0, 0)));
        Assert.Null(Footprints.Of(5, Shapes.None, (500, 500)));
    }

    [Fact]
    public void Shapes_are_kept_as_given_and_equal_when_every_vertex_is()
    {
        var shapes = new Shapes([
            [Ring(0, 0, 10, 0, 0, 10), Ring(1, 1)],
            [],
        ]);

        Assert.Equal(2, shapes.Count);
        Assert.Equal(2, shapes[0].Count);
        Assert.Equal(new (int X, int Y)[] { (1, 1) }, shapes[0][1]);
        Assert.Empty(shapes[1]);
        var same = new Shapes([
            [Ring(0, 0, 10, 0, 0, 10), Ring(1, 1)],
            [],
        ]);
        Assert.Equal(shapes, same);
        Assert.Equal(shapes.GetHashCode(), same.GetHashCode());
        Assert.True(shapes.Equals((object)same));
        Assert.False(shapes.Equals(null));
        Assert.NotEqual(
            shapes,
            new Shapes([
                [Ring(0, 0, 10, 0, 0, 10), Ring(1, 2)],
                [],
            ])
        );
        Assert.NotEqual(
            shapes,
            new Shapes([
                [Ring(0, 0, 10, 0, 0, 10)],
                [],
            ])
        );
        Assert.NotEqual(
            shapes,
            new Shapes([
                [Ring(0, 0, 10, 0, 0, 10), Ring(1, 1)],
            ])
        );
        Assert.NotEqual(
            shapes,
            new Shapes([
                [Ring(0, 0, 10, 0, 0, 10), Ring(1, 1, 2, 2)],
                [],
            ])
        );
        Assert.Equal(0, Shapes.None.Count);
    }
}
