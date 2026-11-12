using Loum.Presentation;
using Loum.Values;

namespace Loum.Tests.Presentation;

/// <summary>
/// An engine's collision shapes as rings (#143, decision 437): the circle's table, the capsule's halves, the corners,
/// the node transforms, and a point of the art as a footprint's vertex from the element's origin, so every engine's tool
/// hands <see cref="Footprints"/> the same vertices.
/// </summary>
public sealed class ShapeOutlinesTests
{
    private static readonly Isometric Projection = new(256);

    [Fact]
    public void A_circle_is_32_vertices_on_it_none_on_an_axis()
    {
        var ring = ShapeOutlines.Circle(10, Affine.Identity);

        Assert.Equal(ShapeOutlines.CurveVertices, ring.Length);
        Assert.All(ring, p => Assert.Equal(10, Math.Sqrt((p.X * p.X) + (p.Y * p.Y)), 1e-12));
        Assert.All(ring, static p => Assert.True(p.X != 0 && p.Y != 0));
        Assert.Equal(ring.Length, ring.AsValueEnumerable().Distinct().Count());
    }

    [Fact]
    public void A_circles_vertices_are_exactly_symmetric()
    {
        var ring = ShapeOutlines.Circle(1, Affine.Identity);

        // A quarter turn of the table is the table: x and y swapped, one negated, exactly.
        for (var j = 0; j < 8; j++)
        {
            Assert.Equal(ring[j].X, ring[j + 8].Y);
            Assert.Equal(ring[j].Y, -ring[j + 8].X);
            Assert.Equal(ring[j], new ScreenPoint(-ring[j + 16].X, -ring[j + 16].Y));
        }
    }

    [Fact]
    public void A_capsule_is_a_circle_its_halves_pulled_apart_along_y()
    {
        var circle = ShapeOutlines.Circle(10, Affine.Identity);
        var capsule = ShapeOutlines.Capsule(10, 50, Affine.Identity);

        Assert.Equal(circle.Length, capsule.Length);
        for (var j = 0; j < circle.Length; j++)
        {
            Assert.Equal(circle[j].X, capsule[j].X);
            Assert.Equal(circle[j].Y + (circle[j].Y < 0 ? -15 : 15), capsule[j].Y);
        }
        Assert.Equal(circle, ShapeOutlines.Capsule(10, 12, Affine.Identity)); // shorter than its diameter: the circle
    }

    [Fact]
    public void A_rectangle_is_its_four_corners_round_its_node()
    {
        Assert.Equal([new(-4, -1), new(4, -1), new(4, 1), new(-4, 1)], ShapeOutlines.Rectangle(8, 2, Affine.Identity));
    }

    [Fact]
    public void A_polygon_keeps_its_points_through_its_transform()
    {
        Assert.Equal(
            [new(11, 20), new(13, 20), new(11, 23)],
            ShapeOutlines.Polygon([new(0, 0), new(2, 0), new(0, 3)], Affine.Of(11, 20, 0, 1, 1))
        );
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(-1)]
    [InlineData(5)]
    public void A_quarter_turn_in_floats_is_exact(int quarters)
    {
        var turn = Affine.Of(0, 0, (float)(quarters * Math.PI / 2), 1, 1);

        var point = turn.Apply(3, 7);

        var expected = (((quarters % 4) + 4) % 4) switch
        {
            0 => new ScreenPoint(3, 7),
            1 => new ScreenPoint(-7, 3),
            2 => new ScreenPoint(-3, -7),
            _ => new ScreenPoint(7, -3),
        };
        Assert.Equal(expected, point);
    }

    [Fact]
    public void Another_angle_turns_by_its_sine_and_cosine()
    {
        var point = Affine.Of(0, 0, 0.5, 1, 1).Apply(1, 0);

        Assert.Equal(new ScreenPoint(Math.Cos(0.5), Math.Sin(0.5)), point);
    }

    [Fact]
    public void A_node_is_scaled_and_skewed_then_turned_then_moved()
    {
        // Godot's Node2D: x axis (cos r, sin r) × sx, y axis (−sin(r + k), cos(r + k)) × sy, then the position.
        var node = Affine.Of(5, 6, Math.PI / 2, 2, 3, -Math.PI / 2);

        Assert.Equal(new ScreenPoint(5, 6 + 2), node.Apply(1, 0));
        Assert.Equal(new ScreenPoint(5, 6 + 3), node.Apply(0, 1)); // the skew undoes the turn for y
    }

    [Fact]
    public void A_childs_transform_comes_before_its_parents()
    {
        var child = Affine.Of(10, 0, 0, 1, 1);
        var parent = Affine.Of(0, 0, Math.PI / 2, 2, 2);

        Assert.Equal(parent.Apply(10 + 1, 0), child.Then(parent).Apply(1, 0));
        Assert.Equal(new ScreenPoint(0, 22), child.Then(parent).Apply(1, 0));
    }

    [Fact]
    public void A_point_of_the_art_is_a_vertex_from_its_origin()
    {
        // Decision 444: the scene's origin is the point the element stands on, (0, 0).
        Assert.Equal((0, 0), Projection.ShapeVertex(0, 0));
        Assert.Equal((-500, -500), Projection.ShapeVertex(0, -64)); // the top corner of the tile it stands at the centre of
        Assert.Equal((500, -500), Projection.ShapeVertex(128, 0)); // its right corner: the sim's x
        Assert.Equal((-125, -125), Projection.ShapeVertex(0, -16)); // a quarter tile up the screen
    }

    [Fact]
    public void A_vertex_is_the_nearest_whole_milli_tile_not_the_one_below()
    {
        // A quarter pixel right of the origin is (0.977, -0.977) milli-tiles, exactly: a click's floor would give 0.
        Assert.Equal((1, -1), Projection.ShapeVertex(0.25, 0));
        Assert.Equal((-1, 1), Projection.ShapeVertex(-0.25, 0));
    }

    // The footprint of `ring`'s vertices standing at a tile's centre, at `n` sub-tiles a side.
    private static Footprint? AtRest(int n, ScreenPoint[] ring) =>
        Footprints.Of(
            n,
            [
                [ShapeOutlines.Vertices(Projection, ring)],
            ],
            Footprints.TileCentre
        );

    [Fact]
    public void A_trunk_moved_by_one_sub_tile_blocks_the_next_one()
    {
        // The trunk of Messy's Tree.tscn: a circle of 24 pixels round its origin, on 256-pixel tiles, five sub-tiles a
        // side: the centre one.
        Footprint? Trunk(double x, double y) => AtRest(5, ShapeOutlines.Circle(24, Affine.Of(x, y, 0, 1, 1)));

        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(5, ".....", ".....", "..x..", ".....", ".....")),
            Trunk(0, 0)
        );
        // One sub-tile along the sim's x is a fifth of a tile: 25.6 pixels right and 12.8 down.
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(5, ".....", ".....", "...x.", ".....", ".....")),
            Trunk(25.6, 12.8)
        );
    }

    [Fact]
    public void A_boulders_capsule_turned_a_quarter_blocks_a_cross_of_five_sub_tiles()
    {
        // The stone of Messy's Boulder.tscn: a capsule of radius 20 and height 80, turned by Godot's quarter turn.
        var ring = ShapeOutlines.Capsule(20, 80, Affine.Of(0, 0, 1.5707964f, 1, 1));

        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(5, ".....", "..x..", ".xxx.", "..x..", ".....")),
            AtRest(5, ring)
        );
        Assert.Equal(
            new Footprint(new TileOffset(0, 0), TileMasks.Of(4, "....", ".xx.", ".xx.", "....")),
            AtRest(4, ring)
        );
    }
}
