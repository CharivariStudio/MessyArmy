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
    [InlineData(2, ".. ..")]
    [InlineData(4, ".... .xx. .xx. ....")]
    [InlineData(5, "..... .xxx. .xxx. .xxx. .....")]
    [InlineData(8, "........ ........ ..xxxx.. ..xxxx.. ..xxxx.. ..xxxx.. ........ ........")]
    public void A_shape_at_a_tiles_centre_blocks_the_centres_it_holds_at_every_size(int n, string rows)
    {
        // Its edges at 300 and 700: at two a side the centres, 250 and 750, lie outside; at eight, 312.5 to 687.5 in.
        // At two it covers the tile's own centre all the same, so it cuts the tile, blocking none of it (decision 465).
        Assert.Equal((new TileOffset(0, 0), rows), At(n, Square, Footprints.TileCentre));
        Assert.True(Footprints.Of(n, Square, Footprints.TileCentre)!.Cuts(0, 0)); // !: At says it's there
    }

    [Theory]
    [InlineData(2, ".. ..")]
    [InlineData(4, ".... .... .... ....")]
    [InlineData(5, "..... ..... ..x.. ..... .....")]
    [InlineData(8, "........ ........ ........ ...xx... ...xx... ........ ........ ........")]
    public void A_thin_trunk_at_a_tiles_centre_blocks_its_centre_sub_tile_at_five(int n, string rows)
    {
        // Decision 445: five gives a tile a centre sub-tile; at two and four the trunk falls between the centres of
        // four, and covers the tile's centre, their corner: the tile is cut, its sub-tiles all open (decision 465).
        Assert.Equal((new TileOffset(0, 0), rows), At(n, Trunk, Footprints.TileCentre));
        var footprint = Footprints.Of(n, Trunk, Footprints.TileCentre)!; // !: At says it's there
        Assert.True(footprint.Cuts(0, 0));
        Assert.Equal(n is 2 or 4, footprint.Masks.Empty);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void At_an_even_size_a_shape_covering_a_tiles_centre_alone_cuts_it_and_blocks_none_of_it(int n)
    {
        // Decision 465: a square 80 milli-tiles a side round the centre of tile (3, 2), and none of its sub-tiles'
        // centres, which lie 62.5 off it each way at the least. The tile is cut, its mask 0; the tiles round it aren't.
        Shapes small = new([
            [Ring(-40, -40, 40, -40, 40, 40, -40, 40)],
        ]);
        var footprint = Footprints.Of(n, small, (3_500, 2_500));

        Assert.NotNull(footprint);
        Assert.Equal(new TileOffset(3, 2), footprint.From);
        Assert.True(footprint.Masks.Empty);
        Assert.Equal(0UL, footprint.Mask(3, 2));
        Assert.True(footprint.Cuts(3, 2));
        Assert.False(footprint.Cuts(4, 2));
        Assert.False(footprint.Cuts(2, 2));
        // 45 milli-tiles east, it covers neither the tile's centre nor a sub-tile's: nothing is cut.
        Assert.Null(Footprints.Of(n, small, (3_545, 2_500)));
    }

    [Fact]
    public void At_eight_a_sub_tile_is_blocked_by_its_centre_floored_to_the_milli_tile()
    {
        // Decision 466: at eight a sub-tile's centre is 62.5 milli-tiles into it, and the routes close it by the
        // milli-tile it lies in, 62, where a walker stands (decision 461). A rectangle standing at the corner of tile
        // (1, 1), its east edge 62 past it, runs through (1062, 1062), the floored centre of that tile's first
        // sub-tile, and west of its exact one: it blocks that sub-tile and the one below it, the two of tile (1, 0)
        // above them, and the two columns west of them in tiles (0, 0) and (0, 1). Before, tiles (1, 0) and (1, 1)
        // were left out.
        Shapes rectangle = new([
            [Ring(-200, -200, 62, -200, 62, 200, -200, 200)],
        ]);
        static ulong Bits(params (int X, int Y)[] subTiles) =>
            subTiles.AsValueEnumerable().Aggregate(0UL, static (mask, s) => mask | TileMasks.Bit(8, s.X, s.Y));

        var footprint = Footprints.Of(8, rectangle, (1_000, 1_000));

        Assert.NotNull(footprint);
        Assert.Equal((new TileOffset(0, 0), 2, 2), (footprint.From, footprint.Masks.Width, footprint.Masks.Height));
        Assert.Equal(Bits((0, 0), (0, 1)), footprint.Mask(1, 1));
        Assert.Equal(Bits((0, 6), (0, 7)), footprint.Mask(1, 0));
        Assert.Equal(Bits((6, 0), (7, 0), (6, 1), (7, 1)), footprint.Mask(0, 1));
        // A milli-tile west, its edge at 1061, it covers neither centre of that column: tile (1, 1) is left out.
        Assert.Equal(1, Footprints.Of(8, rectangle, (999, 1_000))?.Masks.Width);
    }

    [Fact]
    public void A_footprint_cutting_a_tile_by_its_centre_equals_one_made_alike_and_not_its_block_alone()
    {
        Shapes small = new([
            [Ring(-40, -40, 40, -40, 40, 40, -40, 40)],
        ]);
        var footprint = Footprints.Of(4, small, (3_500, 2_500))!; // !: it cuts the tile, the test above says
        var again = Footprints.Of(4, small, (3_500, 2_500))!; // !: as above
        var block = new Footprint(footprint.From, footprint.Masks);

        Assert.Equal(again, footprint);
        Assert.Equal(again.GetHashCode(), footprint.GetHashCode());
        Assert.NotEqual(block, footprint);
        Assert.False(block.Cuts(3, 2));
    }

    // A block of two tiles at four a side, the first with no sub-tile blocked, the second with one.
    private static readonly TileMasks TwoTiles = new(4, 2, 1, [0UL, 1UL]);

    [Fact]
    public void A_footprint_cuts_its_bare_tiles_and_its_masked_ones()
    {
        var footprint = new Footprint(new TileOffset(0, 0), TwoTiles, [true, false]);

        Assert.Equal((true, true, false), (footprint.Cuts(0, 0), footprint.Cuts(1, 0), footprint.Cuts(2, 0)));
    }

    [Fact]
    public void A_bare_tile_with_a_blocked_sub_tile_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Footprint(new TileOffset(0, 0), TwoTiles, [true, true]));

    [Fact]
    public void Bare_tiles_not_one_a_tile_of_the_block_are_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Footprint(new TileOffset(0, 0), TwoTiles, [true]));

    [Fact]
    public void A_footprint_with_no_bare_tile_equals_one_made_without() =>
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TwoTiles),
            new Footprint(new TileOffset(0, 0), TwoTiles, [false, false])
        );

    [Fact]
    public void A_footprint_without_masks_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => new Footprint(new TileOffset(0, 0), null!)); // !: what's tested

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
    public void A_point_is_covered_inside_a_shape_and_on_its_edges_but_not_in_a_hole_nor_past_the_reach()
    {
        // A square of 400 from (-200, -200), a hole of 200 in it; and a flat ring, which covers nothing.
        var shapes = new Shapes([
            [Ring(-200, -200, 200, -200, 200, 200, -200, 200), Ring(-100, -100, 100, -100, 100, 100, -100, 100)],
            [Ring(300, 0, 400, 0, 500, 0)],
        ]);

        Assert.True(shapes.Covers(150, 0)); // inside the square, outside the hole
        Assert.True(shapes.Covers(200, 37)); // on an edge
        Assert.True(shapes.Covers(-200, -200)); // on a vertex
        Assert.True(shapes.Covers(100, 0)); // on the hole's edge
        Assert.False(shapes.Covers(0, 0)); // in the hole
        Assert.False(shapes.Covers(201, 0)); // just outside
        Assert.False(shapes.Covers(400, 0)); // on the flat ring
        Assert.False(shapes.Covers(Footprints.MaxReach + 1, 0));
        Assert.False(shapes.Covers(int.MinValue, int.MaxValue));
        Assert.False(Shapes.None.Covers(0, 0));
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

    [Fact]
    public void A_point_is_near_shapes_within_a_radius_of_an_edge_or_inside_one_touching_counting()
    {
        // Decisions 462 and 474: the routes' own test of a cell's centre, written again in whole numbers. A square 200 a
        // side round its element's origin, standing at (1,000, 2,000): a point 300 off its east edge is near at 300,
        // touching, and not at 299; one inside, near at 0; one 300 off its corner each way, 424.3 from it, near at 425.
        var square = new Shapes([
            [Ring(-100, -100, 100, -100, 100, 100, -100, 100)],
        ]);
        (int X, int Y) at = (1_000, 2_000);

        Assert.True(Footprints.Near(square, at, (1_400, 2_000), 300));
        Assert.False(Footprints.Near(square, at, (1_400, 2_000), 299));
        Assert.True(Footprints.Near(square, at, (1_050, 2_020), 0));
        Assert.False(Footprints.Near(square, at, (1_101, 2_000), 0));
        Assert.True(Footprints.Near(square, at, (1_100, 2_000), 0)); // on its edge
        Assert.False(Footprints.Near(square, at, (1_400, 2_400), 424));
        Assert.True(Footprints.Near(square, at, (1_400, 2_400), 425));
        // A ring inside another of the same shape is a hole: a point in it is near only where an edge is.
        var holed = new Shapes([
            [Ring(-300, -300, 300, -300, 300, 300, -300, 300), Ring(-100, -100, 100, -100, 100, 100, -100, 100)],
        ]);
        Assert.False(Footprints.Near(holed, (0, 0), (0, 0), 99));
        Assert.True(Footprints.Near(holed, (0, 0), (0, 0), 100));
        // A flat ring covers nothing; no shape, nothing; a radius below 0 or a point too far is refused.
        Assert.False(
            Footprints.Near(
                new Shapes([
                    [Ring(0, 0, 100, 0, 200, 0)],
                ]),
                (0, 0),
                (100, 0),
                5
            )
        );
        Assert.False(Footprints.Near(Shapes.None, (0, 0), (0, 0), 1_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => Footprints.Near(square, at, at, -1));
        Assert.Equal(
            ("at", "point"),
            (
                Assert
                    .Throws<ArgumentOutOfRangeException>(() =>
                        Footprints.Near(square, (Footprints.MaxPosition + 1, 0), at, 1)
                    )
                    .ParamName,
                Assert
                    .Throws<ArgumentOutOfRangeException>(() =>
                        Footprints.Near(square, at, (0, -Footprints.MaxPosition - 1), 1)
                    )
                    .ParamName
            )
        );
        Assert.Throws<ArgumentNullException>(() => Footprints.Near(null!, at, at, 1)); // !: what's tested
    }

    [Fact]
    public void Near_says_what_doubles_say_away_from_the_edge()
    {
        // Random triangles and points, radii 0 to a tile: the exact test against floating point wherever the distance
        // isn't within a thousandth of the radius.
        var random = new Random(474);
        var (agreed, near) = (0, 0);
        for (var trial = 0; trial < 4_000; trial++)
        {
            var ring = Ring(
                random.Next(-500, 500),
                random.Next(-500, 500),
                random.Next(-500, 500),
                random.Next(-500, 500),
                random.Next(-500, 500),
                random.Next(-500, 500)
            );
            var shapes = new Shapes([
                [ring],
            ]);
            (int X, int Y) point = (random.Next(-1_500, 1_500), random.Next(-1_500, 1_500));
            var radius = random.Next(0, 1_000);
            var distance = Inside(ring, point) ? 0 : Distance(ring, point);
            if (Math.Abs(distance - radius) < 1e-3 || (distance == 0 && radius == 0))
                continue;
            Assert.Equal(distance <= radius, Footprints.Near(shapes, (0, 0), point, radius));
            agreed++;
            near += distance <= radius ? 1 : 0;
        }
        Assert.True(agreed > 3_000 && near > 300 && agreed - near > 300, $"{agreed} agreed, {near} near.");
    }

    // True when `point` is inside the triangle `ring`, by the even-odd rule in doubles.
    private static bool Inside((int X, int Y)[] ring, (int X, int Y) point)
    {
        var inside = false;
        for (var i = 0; i < ring.Length; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
            if (
                (a.Y > point.Y) != (b.Y > point.Y)
                && point.X < a.X + ((point.Y - a.Y) * (double)(b.X - a.X) / (b.Y - a.Y))
            )
            {
                inside = !inside;
            }
        }
        return inside;
    }

    // The distance from `point` to the edges of `ring`, in doubles.
    private static double Distance((int X, int Y)[] ring, (int X, int Y) point)
    {
        var least = double.MaxValue;
        for (var i = 0; i < ring.Length; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
            double dx = b.X - a.X,
                dy = b.Y - a.Y,
                length = (dx * dx) + (dy * dy);
            var along = length == 0 ? 0 : Math.Clamp((((point.X - a.X) * dx) + ((point.Y - a.Y) * dy)) / length, 0, 1);
            least = Math.Min(
                least,
                Math.Sqrt(Math.Pow(a.X + (along * dx) - point.X, 2) + Math.Pow(a.Y + (along * dy) - point.Y, 2))
            );
        }
        return least;
    }
}
