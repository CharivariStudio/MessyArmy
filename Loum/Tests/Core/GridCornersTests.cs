using Loum.Core;

namespace Loum.Tests.Core;

/// <summary>
/// The corners of a map's obstacle cells a wrap bends round (decision 470): where an obstacle bends outward, a tile's
/// corner or a cut tile's sub-tile's, in or on a triangle; not along a straight edge, nor inside a bend in, nor off the
/// map.
/// </summary>
public sealed class GridCornersTests
{
    // A grid of `side` tiles, `n` sub-tiles a side where one is cut: a tile's ground an obstacle where `blocked` says,
    // and a cut tile's sub-tiles blocked as `masks` says, a tile cut where its mask isn't 0.
    private readonly struct Grid(int side, Func<int, int, bool> blocked, Func<int, int, ulong>? masks = null, int n = 5)
        : IGridCells
    {
        public int Width => side;

        public int Height => side;

        public int SubTiles => n;

        public bool Cut(int x, int y, out ulong blocked)
        {
            blocked = masks?.Invoke(x, y) ?? 0;
            return blocked != 0;
        }

        public bool Obstacle(int x, int y) => blocked(x, y);
    }

    private static MapPoint[] Corners(Grid grid, MapPoint a, MapPoint b, MapPoint c, int room = 256)
    {
        var into = new MapPoint[room];
        var count = GridCorners.Add(ref grid, a, b, c, into, 0, new byte[GridCorners.RowsRoom(grid.Width)]);
        return count < 0 ? [] : into[..count];
    }

    // A triangle round the whole of a grid of 10 tiles.
    private static readonly MapPoint A = new(0, 0),
        B = new(20_000, 0),
        C = new(0, 20_000);

    [Fact]
    public void A_blocked_tile_has_its_four_corners()
    {
        var grid = new Grid(10, static (x, y) => (x, y) == (4, 4));

        Assert.Equal(
            [new(4_000, 4_000), new(5_000, 4_000), new(4_000, 5_000), new(5_000, 5_000)],
            Corners(grid, A, B, C)
        );
    }

    [Fact]
    public void A_straight_edge_and_a_bend_in_have_no_corner_and_two_tiles_meeting_at_a_corner_have_it()
    {
        // An L of three tiles: its outer corners, none along its edges, none at its inner bend (4, 4)'s far corner.
        var l = new Grid(10, static (x, y) => (x, y) is (4, 4) or (5, 4) or (4, 5));
        // Two tiles meeting at one corner: it bends out round both there.
        var pinch = new Grid(10, static (x, y) => (x, y) is (4, 4) or (5, 5));

        Assert.Equal(
            [new(4_000, 4_000), new(6_000, 4_000), new(6_000, 5_000), new(4_000, 6_000), new(5_000, 6_000)],
            Corners(l, A, B, C)
        );
        Assert.Contains(new MapPoint(5_000, 5_000), Corners(pinch, A, B, C));
        Assert.Equal(7, Corners(pinch, A, B, C).Length);
    }

    [Fact]
    public void Off_the_map_is_an_obstacle_so_a_tile_against_its_edge_has_no_corner_there()
    {
        var grid = new Grid(10, static (x, y) => (x, y) == (0, 4));

        Assert.Equal([new(1_000, 4_000), new(1_000, 5_000)], Corners(grid, A, B, C));
    }

    [Fact]
    public void A_cut_tiles_blocked_sub_tile_has_its_corners_and_only_those_in_the_triangle_are_given()
    {
        // Tile (4, 4) cut, its sub-tile (1, 2) blocked: 4,200 to 4,400 along x, 4,400 to 4,600 along y. A triangle
        // holding its left edge alone gives that edge's two corners.
        var grid = new Grid(10, static (_, _) => false, static (x, y) => (x, y) == (4, 4) ? 1UL << ((5 * 2) + 1) : 0);

        Assert.Equal(
            [new(4_200, 4_400), new(4_400, 4_400), new(4_200, 4_600), new(4_400, 4_600)],
            Corners(grid, A, B, C)
        );
        Assert.Equal(
            [new(4_200, 4_400), new(4_200, 4_600)],
            Corners(grid, new(4_200, 0), new(4_300, 20_000), new(0, 20_000))
        );
    }

    [Fact]
    public void A_sub_tiles_corner_on_a_cut_tiles_right_or_bottom_edge_on_the_triangles_edge_is_given()
    {
        // Tile (5, 2) cut at 8 a side, its sub-tile (7, 1) blocked: its corner (6000, 2125) on the tile's right edge,
        // where the tile beyond isn't cut, lies on the triangle's left edge, x = 6000; and tile (2, 5) the same turned,
        // its corner (2125, 6000) on its bottom edge and the triangle's top edge.
        var right = new Grid(
            10,
            static (_, _) => false,
            static (x, y) => (x, y) == (5, 2) ? 1UL << ((8 * 1) + 7) : 0,
            8
        );
        var bottom = new Grid(
            10,
            static (_, _) => false,
            static (x, y) => (x, y) == (2, 5) ? 1UL << ((8 * 7) + 1) : 0,
            8
        );

        Assert.Contains(
            new MapPoint(6_000, 2_125),
            Corners(right, new(6_000, 3_000), new(6_000, 2_000), new(6_624, 1_447))
        );
        Assert.Contains(
            new MapPoint(2_125, 6_000),
            Corners(bottom, new(3_000, 6_000), new(2_000, 6_000), new(1_447, 6_624))
        );
    }

    [Fact]
    public void Every_point_in_or_on_a_triangle_where_an_obstacle_bends_outward_is_given_once_and_no_other()
    {
        // Random grids of whole and cut tiles at every sub-tiles a side, random triangles among them, a third with
        // their corners on the sub-tiles' grid lines so their edges run along cells' edges: what's given, filtered to the
        // triangle, is every point of the grids of tiles and cut tiles' sub-tiles in or on it where the cells round it
        // bend outward, found point by point, each once.
        var random = new Random(186);
        var tried = 0;
        foreach (var n in new[] { 2, 4, 5, 8 })
        {
            for (var trial = 0; trial < 150; trial++)
            {
                var side = 1_000 / n;
                var blocked = new bool[8, 8];
                var masks = new ulong[8, 8];
                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        // Drawn apart, so a cut tile's ground is an obstacle too at times, a footprint on dear ground.
                        blocked[x, y] = random.Next(10) < 2;
                        masks[x, y] = random.Next(10) < 3 ? Bits64(random) & TileMasksOf(n) : 0;
                    }
                }
                var grid = new Grid(8, (x, y) => blocked[x, y], (x, y) => masks[x, y], n);
                MapPoint Point() =>
                    trial % 3 == 0
                        ? new MapPoint(random.Next(0, (8 * n) + 1) * side, random.Next(0, (8 * n) + 1) * side)
                        : new MapPoint(random.Next(0, 8_001), random.Next(0, 8_001));
                var (a, b, c) = (Point(), Point(), Point());
                if (Cross(a, b, c) == 0)
                    continue;
                tried++;
                var given = Corners(grid, a, b, c, room: 4_096);
                var inside = new HashSet<MapPoint>();
                foreach (var point in given)
                {
                    if (In(a, b, c, point))
                        Assert.True(inside.Add(point), $"{point} given twice");
                }
                var expected = new HashSet<MapPoint>();
                for (var y = 0; y <= 8_000; y += side)
                {
                    for (var x = 0; x <= 8_000; x += side)
                    {
                        var point = new MapPoint(x, y);
                        if (In(a, b, c, point) && OnAGrid(point, masks, side) && Bends(grid, point))
                            expected.Add(point);
                    }
                }
                var missing = new HashSet<MapPoint>(expected);
                missing.ExceptWith(inside);
                var extra = new HashSet<MapPoint>(inside);
                extra.ExceptWith(expected);
                Assert.True(
                    missing.Count == 0 && extra.Count == 0,
                    $"{n} a side, triangle {a} {b} {c}: missing {string.Join(" ", missing)}, extra {string.Join(" ", extra)}"
                );
            }
        }
        Assert.True(tried > 500, $"{tried} triangles");
    }

    // 64 random bits: NextInt64 alone never sets the 64th, sub-tile (7, 7) at 8 a side.
    private static ulong Bits64(Random random) => ((ulong)random.NextInt64() << 1) | (uint)random.Next(2);

    private static ulong TileMasksOf(int n) => n * n >= 64 ? ulong.MaxValue : (1UL << (n * n)) - 1;

    // True when `point` is a tile's corner or on the sub-tiles' grid of a cut tile whose closed square holds it.
    private static bool OnAGrid(MapPoint point, ulong[,] masks, int side)
    {
        if (point.X % 1_000 == 0 && point.Y % 1_000 == 0)
            return true;
        if (point.X % side != 0 || point.Y % side != 0)
            return false;
        foreach (var tx in new[] { (point.X - 1) / 1_000, point.X / 1_000 })
        {
            foreach (var ty in new[] { (point.Y - 1) / 1_000, point.Y / 1_000 })
            {
                if (tx is >= 0 and < 8 && ty is >= 0 and < 8 && masks[tx, ty] != 0)
                {
                    bool inX = point.X >= tx * 1_000 && point.X <= (tx + 1) * 1_000,
                        inY = point.Y >= ty * 1_000 && point.Y <= (ty + 1) * 1_000;
                    if (inX && inY)
                        return true;
                }
            }
        }
        return false;
    }

    // True when the four cells round `point` bend outward there, each read from the grid alone.
    private static bool Bends(Grid grid, MapPoint point)
    {
        bool before = Obstacle(grid, point.X - 1, point.Y - 1),
            above = Obstacle(grid, point.X, point.Y - 1),
            beside = Obstacle(grid, point.X - 1, point.Y),
            at = Obstacle(grid, point.X, point.Y);
        var blocked = (before ? 1 : 0) + (above ? 1 : 0) + (beside ? 1 : 0) + (at ? 1 : 0);
        return blocked == 1 || (blocked == 2 && before == at);
    }

    private static bool Obstacle(Grid grid, int x, int y)
    {
        if (x < 0 || y < 0 || x >= 8_000 || y >= 8_000)
            return true;
        int tx = x / 1_000,
            ty = y / 1_000;
        if (grid.Obstacle(tx, ty))
            return true;
        if (!grid.Cut(tx, ty, out var mask))
            return false;
        var side = 1_000 / grid.SubTiles;
        return (mask & (1UL << ((grid.SubTiles * ((y % 1_000) / side)) + ((x % 1_000) / side)))) != 0;
    }

    private static bool In(MapPoint a, MapPoint b, MapPoint c, MapPoint point)
    {
        var orientation = Math.Sign(Cross(a, b, c));
        return Math.Sign(Cross(a, b, point)) * orientation >= 0
            && Math.Sign(Cross(b, c, point)) * orientation >= 0
            && Math.Sign(Cross(c, a, point)) * orientation >= 0;
    }

    private static long Cross(MapPoint a, MapPoint b, MapPoint c) =>
        (((long)b.X - a.X) * ((long)c.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)c.X - a.X));

    [Fact]
    public void Corners_past_the_room_given_or_rows_too_short_are_refused()
    {
        var grid = new Grid(10, static (x, y) => (x + y) % 2 == 0 && x is > 2 and < 7 && y is > 2 and < 7);
        var rows = new byte[GridCorners.RowsRoom(10)];

        Assert.Equal(-1, GridCorners.Add(ref grid, A, B, C, new MapPoint[3], 0, rows));
        Assert.Equal(0, GridCorners.Add(ref grid, A, A, C, new MapPoint[3], 0, rows)); // no triangle
        Assert.Throws<ArgumentException>(() => GridCorners.Add(ref grid, A, B, C, new MapPoint[3], 0, new byte[3]));
    }

    private static MapPoint[] Beside(Grid grid, MapPoint a, MapPoint b, MapPoint c, int radius, int room = 256)
    {
        var into = new MapPoint[room];
        var count = GridCorners.AddBeside(ref grid, a, b, c, radius, into, 0);
        return count < 0 ? [] : into[..count];
    }

    [Fact]
    public void Past_a_radius_the_corners_just_outside_the_triangle_within_it_are_given_beside_it()
    {
        // Tile (12, 7) blocked across the triangle's long side, x + y = 20,000: its corner (13,000, 8,000) lies outside,
        // 707 from it; the others in or on it, `Add`'s. Given at a radius of 800, not at 700 nor at 0.
        var grid = new Grid(30, static (x, y) => (x, y) == (12, 7));

        Assert.Equal([new MapPoint(13_000, 8_000)], Beside(grid, A, B, C, 800));
        Assert.Empty(Beside(grid, A, B, C, 700));
        Assert.Empty(Beside(grid, A, B, C, 0));
        Assert.Empty(Beside(grid, A, A, C, 800)); // no triangle
        Assert.Equal(-1, GridCorners.AddBeside(ref grid, A, B, C, 800, [], 0)); // no room
    }

    [Fact]
    public void A_cut_tiles_sub_tile_corner_just_outside_the_triangle_is_given_beside_it_once()
    {
        // A triangle from (0, 0) to (10,000, 0) to (0, 10,000), its long side x + y = 10,000; tiles (5, 5) and (6, 5) cut
        // at 5 a side, the first's sub-tile (0, 0) blocked: its corner (5,200, 5,200) is 283 outside the side, the
        // others on or in it but (5,000, 5,200) and (5,200, 5,000), 141 outside. All three given at 300, once each.
        var grid = new Grid(
            12,
            static (_, _) => false,
            static (x, y) =>
                (x, y) switch
                {
                    (5, 5) => 1UL,
                    (6, 5) => 1UL << 24,
                    _ => 0,
                }
        );
        MapPoint a = new(0, 0),
            b = new(10_000, 0),
            c = new(0, 10_000);

        var beside = Beside(grid, a, b, c, 300);

        Assert.Equal(3, beside.Length);
        Assert.Contains(new MapPoint(5_200, 5_200), beside);
        Assert.Contains(new MapPoint(5_000, 5_200), beside);
        Assert.Contains(new MapPoint(5_200, 5_000), beside);
        Assert.Equal([new MapPoint(5_000, 5_000)], Corners(grid, a, b, c));
    }

    [Fact]
    public void A_corner_beside_two_sides_is_given_once()
    {
        // A triangle from (2,000, 2,000) to (10,000, 2,000) to (2,000, 10,000), tile (10, 1) blocked beside its corner
        // (10,000, 2,000): its corners (10,000, 1,000) and (11,000, 2,000) lie 1,000 from that corner, within 1,100 of
        // both sides meeting there, each given once; its corner there is `Add`'s, and its fourth too far.
        var grid = new Grid(20, static (x, y) => (x, y) == (10, 1));
        MapPoint a = new(2_000, 2_000),
            b = new(10_000, 2_000),
            c = new(2_000, 10_000);

        Assert.Equal([new MapPoint(10_000, 1_000), new MapPoint(11_000, 2_000)], Beside(grid, a, b, c, 1_100));
        Assert.Equal([new MapPoint(10_000, 2_000)], Corners(grid, a, b, c));
    }

    [Fact]
    public void A_corner_add_gives_just_outside_the_triangle_is_not_given_again()
    {
        // The side from (3,999, 2,000) to (0, 0) crosses the row y = 1,000 at x = 1,999.5, which `Add` widens to 2,000:
        // tile (2, 1)'s corner (2,000, 1,000), half a milli-tile outside, is `Add`'s, and not given again beside it.
        var grid = new Grid(10, static (x, y) => (x, y) == (2, 1));
        MapPoint a = new(0, 0),
            b = new(0, 2_000),
            c = new(3_999, 2_000);

        Assert.Contains(new MapPoint(2_000, 1_000), Corners(grid, a, b, c));
        Assert.DoesNotContain(new MapPoint(2_000, 1_000), Beside(grid, a, b, c, 50));
    }

    [Fact]
    public void A_sub_tile_corner_on_a_cut_tiles_bottom_edge_exactly_the_radius_off_a_side_is_given()
    {
        // Tile (5, 0) cut at 5 a side, its sub-tile (2, 4) alone blocked: its corners on the tile's bottom edge, (5,400,
        // 1,000) and (5,600, 1,000), the tile's own, lie exactly 100 from the triangle's side y = 1,100, outside it.
        // Given at a radius of 100, touching counting, though the side's reach begins on that row of tiles' edge.
        var grid = new Grid(10, static (_, _) => false, static (x, y) => (x, y) == (5, 0) ? 1UL << 22 : 0);

        Assert.Equal(
            [new MapPoint(5_400, 1_000), new MapPoint(5_600, 1_000)],
            Beside(grid, new(4_000, 1_100), new(3_100, 2_000), new(7_000, 1_100), 100)
        );
    }
}
