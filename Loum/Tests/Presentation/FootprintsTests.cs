using Loum.Presentation;
using Loum.Values;

namespace Loum.Tests.Presentation;

/// <summary>
/// The one function from an element's shapes to its masks (decisions 437 and 439): shapes of rings in milli-tiles from
/// the element's tile, a sub-tile blocked when one shape covers its centre by the even-odd rule over its rings, the
/// shapes joined, an edge or a vertex on a centre covering it, whole numbers only.
/// </summary>
public sealed class FootprintsTests
{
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
        var footprint = Footprints.Of(shapes);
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
        var footprint = Footprints.Of([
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
            (ushort)(TileMasks.Bit(2, 2) | TileMasks.Bit(3, 2) | TileMasks.Bit(2, 3) | TileMasks.Bit(3, 3)),
            footprint.Mask(0, 0)
        );
        Assert.Equal(
            (ushort)(TileMasks.Bit(0, 0) | TileMasks.Bit(1, 0) | TileMasks.Bit(0, 1) | TileMasks.Bit(1, 1)),
            footprint.Mask(1, 1)
        );
        Assert.Equal(0, footprint.Mask(2, 2));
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
        Assert.Null(Footprints.Of([]));
        Assert.Null(
            Footprints.Of([
                [],
            ])
        );
        Assert.Null(
            Footprints.Of([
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
    public void The_limits_hold_for_the_shapes_together()
    {
        // Two shapes of 9 tiles each, side by side: 18 covered together.
        Assert.Throws<ArgumentException>(() =>
            Footprints.Of([
                [Ring(0, 0, 9_000, 0, 9_000, 1_000, 0, 1_000)],
                [Ring(9_000, 0, 18_000, 0, 18_000, 1_000, 9_000, 1_000)],
            ])
        );
        // Two specks covering one centre each, 70 tiles apart: their box together is past the bound.
        var error = Assert.Throws<ArgumentException>(() =>
            Footprints.Of([
                [Ring(100, 100, 200, 100, 200, 200, 100, 200)],
                [Ring(70_100, 100, 70_200, 100, 70_200, 200)],
            ])
        );
        Assert.StartsWith("A footprint's shapes span at most 64 tiles a side", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_degenerate_polygon_covers_nothing_not_even_its_edges()
    {
        Assert.Null(
            Footprints.Of([
                [Ring(0, 125, 1_000, 125, 500, 125)],
            ])
        ); // a line through four centres
        Assert.Null(
            Footprints.Of([
                [Ring(125, 125, 375, 125)],
            ])
        ); // two vertices
        Assert.Null(
            Footprints.Of([
                [Ring(125, 125, 125, 125, 125, 125)],
            ])
        ); // one point, thrice
    }

    [Fact]
    public void A_shape_holding_no_centre_covers_nothing()
    {
        Assert.Null(
            Footprints.Of([
                [Ring(0, 0, 100, 0, 100, 100, 0, 100)],
            ])
        );
    }

    [Fact]
    public void A_vertex_too_far_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Footprints.Of([
                [Ring(0, 0, Footprints.MaxReach + 1, 0, 0, 1_000)],
            ])
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Footprints.Of([
                [Ring(0, 0, 1_000, 0, 0, -Footprints.MaxReach - 1)],
            ])
        );
    }

    [Fact]
    public void A_shape_whose_box_spans_more_tiles_than_it_covers_is_held_to_what_it_covers()
    {
        // Its box reaches 18 tiles along x, from tile 0 to 17, but no centre in tile 0 (from 900) nor tile 17 (to
        // 17,100): it covers the first two rows of sub-tiles of the 16 tiles between.
        var footprint = Footprints.Of([
            [Ring(900, 100, 17_100, 100, 17_100, 400, 900, 400)],
        ]);

        Assert.NotNull(footprint);
        Assert.Equal((new TileOffset(1, 0), 16, 1), (footprint.From, footprint.Masks.Width, footprint.Masks.Height));
        Assert.All(footprint.Masks.Masks.ToArray(), static mask => Assert.Equal(0xFF, mask)); // the first two rows
    }

    [Fact]
    public void A_shape_covering_more_tiles_than_a_footprint_holds_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            Footprints.Of([
                [Ring(0, 0, 16_999, 0, 16_999, 1_000, 0, 1_000)],
            ])
        );

        Assert.StartsWith("A footprint covers at most 16 tiles a side", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shape_whose_box_is_past_the_bound_is_refused_whatever_it_covers()
    {
        // A sliver along x holding no centre at all, 65 tiles long.
        var error = Assert.Throws<ArgumentException>(() =>
            Footprints.Of([
                [Ring(0, 0, 65_000, 0, 0, 10)],
            ])
        );

        Assert.StartsWith("A footprint's shapes span at most 64 tiles a side", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_polygons_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Footprints.Of(null!)); // !: what's tested
        Assert.Throws<ArgumentNullException>(() => Footprints.Of([null!])); // !: what's tested
        Assert.Throws<ArgumentNullException>(() =>
            Footprints.Of([
                [null!],
            ])
        ); // !: what's tested
    }
}
