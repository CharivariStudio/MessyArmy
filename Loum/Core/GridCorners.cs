namespace Loum.Core;

/// <summary>
/// A map's cells as a wrap sees them (decision 470): which are obstacles to a walker of one kind, a tile whole or, where
/// it's cut, each of its sub-tiles. What <see cref="GridCorners.Add"/> finds the obstacles' corners in, for a game's
/// <see cref="IObstacleCorners"/>. A struct, so the scan calls it with no delegate.
/// </summary>
public interface IGridCells
{
    /// <summary>Tiles along x.</summary>
    int Width { get; }

    /// <summary>Tiles along y.</summary>
    int Height { get; }

    /// <summary>The sub-tiles a side a cut tile is cut into: a divisor of <see cref="Map.PerTile"/>, 2 to 8.</summary>
    int SubTiles { get; }

    /// <summary>
    /// True when tile (<paramref name="x"/>, <paramref name="y"/>), on the map, is cut, each of its sub-tiles a cell,
    /// with in <paramref name="blocked"/> those blocked whatever its ground, sub-tile (across, down) the bit
    /// <c>SubTiles × down + across</c>; 0 for a tile that isn't.
    /// </summary>
    bool Cut(int x, int y, out ulong blocked);

    /// <summary>
    /// True when the ground of tile (<paramref name="x"/>, <paramref name="y"/>), on the map, is an obstacle: the whole
    /// tile, or each sub-tile of a cut one that <see cref="Cut"/> doesn't say blocked.
    /// </summary>
    bool Obstacle(int x, int y);
}

/// <summary>
/// The corners of a map's obstacle cells round which a walk's turn bends (decision 470): each point of the grid of tiles
/// and of cut tiles' sub-tiles, in or on a triangle, where the obstacle bends outward, one of the four cells round it an
/// obstacle and the other three free, or two facing across it, the rest free; off the map an obstacle. A point on a
/// straight edge, or inside a bend in, is none: a taut line round obstacles bends only where they bend out. Whole
/// numbers, in a fixed order: band by band of tiles, a band's top row of tiles' corners, then its cut tiles' sub-tiles'.
/// </summary>
public static class GridCorners
{
    // A tile as a row of them is cached: which of the cells at its four corners are obstacles (a whole tile's are all
    // its own), and whether it's cut into sub-tiles.
    private const byte TopLeft = 1,
        TopRight = 2,
        BottomLeft = 4,
        BottomRight = 8,
        Blocked = TopLeft | TopRight | BottomLeft | BottomRight,
        IsCut = 16;

    /// <summary>The room <see cref="Add"/>'s rows need for a map <paramref name="width"/> tiles wide: two rows of it and a tile past its right edge.</summary>
    public static int RowsRoom(int width) => 2 * (width + 1);

    /// <summary>
    /// The corners of <paramref name="cells"/>' obstacles in or on the triangle of <paramref name="a"/>,
    /// <paramref name="b"/> and <paramref name="c"/>, added to <paramref name="into"/> after its first
    /// <paramref name="count"/>: how many it then holds; -1 when it has no room for them all, which a caller takes as
    /// too many corners to wrap, so a turn's wrap never rests on some of its corners alone. Each tile the triangle
    /// meets is read once into <paramref name="rows"/> (room for <see cref="RowsRoom"/>), the cells at its corners told
    /// from what's read and a row of grid points with no obstacle round it passed over; a cut tile is read again for the
    /// corners of its sub-tiles, with the tiles beyond its edges.
    /// </summary>
    /// <typeparam name="TCells">The map's cells, a struct.</typeparam>
    /// <exception cref="ArgumentException"><paramref name="rows"/> has less room than <see cref="RowsRoom"/> says.</exception>
    public static int Add<TCells>(
        ref TCells cells,
        MapPoint a,
        MapPoint b,
        MapPoint c,
        Span<MapPoint> into,
        int count,
        Span<byte> rows
    )
        where TCells : struct, IGridCells
    {
        var width = cells.Width;
        if (rows.Length < RowsRoom(width))
            throw new ArgumentException($"The rows need room for {RowsRoom(width)} bytes.", nameof(rows));
        var orientation = Math.Sign(Cross(a, b, c));
        if (orientation == 0)
            return count; // no triangle: no turn
        const int Tile = Map.PerTile;
        long left = Math.Max(0, Math.Min(a.X, Math.Min(b.X, c.X))),
            right = Math.Min((long)width * Tile, Math.Max(a.X, Math.Max(b.X, c.X))),
            top = Math.Max(0, Math.Min(a.Y, Math.Min(b.Y, c.Y))),
            bottom = Math.Min((long)cells.Height * Tile, Math.Max(a.Y, Math.Max(b.Y, c.Y)));
        if (left > right || top > bottom)
            return count;
        // Two rows of tiles cached, a byte a tile at its column, from 0 to the map's width, the last off the map and cached
        // as an obstacle: the one above a row of grid points and the one below it, the band of tiles a row of sub-tiles'
        // corners lies in. Column -1, off the map too, isn't cached but read anew as an obstacle (`Cached`).
        var above = rows[..(width + 1)];
        var below = rows.Slice(width + 1, width + 1);
        var (aboveRow, aboveFrom, aboveTo, aboveAny) = (int.MinValue, 0, -1, false);
        // From the band above the first row of grid points where it lies on a tile's edge: its sub-tiles' corners on
        // that edge are the band's (`Inside`).
        var first = (int)(Math.Max(0, top - 1) / Tile);
        var last = (int)Math.Min(cells.Height - 1, bottom / Tile);
        for (var ty = first; ty <= last; ty++)
        {
            if (
                !Band(
                    a,
                    b,
                    c,
                    Math.Max(top, (long)ty * Tile),
                    Math.Min(bottom, (ty + 1L) * Tile),
                    out var low,
                    out var high
                )
            )
            {
                (aboveRow, aboveTo) = (int.MinValue, -1);
                continue;
            }
            // Its columns, from the tile whose right edge the band's least x lies on.
            int from = (int)Math.Max(0, (Math.Max(left, low) - 1) / Tile),
                to = (int)Math.Min(width, Math.Min(right, high) / Tile);
            var belowAny = Fill(ref cells, ty, from, to, below);
            // The grid points along the band's top edge, where it's in the triangle's rows: their four cells from the
            // row above and this one.
            var y = (long)ty * Tile;
            if (y >= top && Span(a, b, c, y, out var spanLow, out var spanHigh))
            {
                if (aboveRow != ty - 1)
                {
                    // None cached above, the triangle's first row of grid points: what lies above it read now.
                    (aboveFrom, aboveTo) = (from, to);
                    aboveAny = Fill(ref cells, ty - 1, from, to, above);
                }
                if (!aboveAny && !belowAny)
                    spanHigh = long.MinValue; // no obstacle round any of the row's points: none bends
                for (var x = Ceiling(Math.Max(spanLow, left), Tile) * Tile; x <= Math.Min(spanHigh, right); x += Tile)
                {
                    var gx = (int)(x / Tile);
                    int before = Cached(ref cells, above, ty - 1, aboveFrom, aboveTo, gx - 1) & BottomRight,
                        over = Cached(ref cells, above, ty - 1, aboveFrom, aboveTo, gx) & BottomLeft,
                        beside = Cached(ref cells, below, ty, from, to, gx - 1) & TopRight,
                        at = Cached(ref cells, below, ty, from, to, gx) & TopLeft;
                    if (
                        Bends(before != 0, over != 0, beside != 0, at != 0)
                        && !Put(into, ref count, new MapPoint((int)x, (int)y))
                    )
                    {
                        return -1;
                    }
                }
            }
            // The band's cut tiles' sub-tiles' corners.
            var side = Tile / cells.SubTiles;
            for (var tx = Math.Max(0, from); tx <= Math.Min(width - 1, to); tx++)
            {
                if ((below[tx] & IsCut) != 0 && !Inside(ref cells, tx, ty, side, a, b, c, orientation, into, ref count))
                {
                    return -1;
                }
            }
            // This row is the next one's above, its band reaching the row of grid points between them.
            var swap = above;
            above = below;
            below = swap;
            (aboveRow, aboveFrom, aboveTo, aboveAny) = (ty, from, to, belowAny);
        }
        return count;
    }

    // Row `ty`'s tiles from column `from` to `to` read into `row`, a byte a tile at the column plus one: true when one of
    // them has an obstacle at a corner. Off the map, all obstacles.
    private static bool Fill<TCells>(ref TCells cells, int ty, int from, int to, Span<byte> row)
        where TCells : struct, IGridCells
    {
        var any = false;
        for (var tx = from; tx <= to; tx++)
        {
            var tile = Read(ref cells, tx, ty);
            row[tx] = tile;
            any |= (tile & Blocked) != 0;
        }
        return any;
    }

    // Tile (tx, ty)'s byte from `row`, the cache of row `ty` from `from` to `to`; read anew where it isn't cached there.
    private static byte Cached<TCells>(ref TCells cells, ReadOnlySpan<byte> row, int ty, int from, int to, int tx)
        where TCells : struct, IGridCells => tx >= from && tx <= to ? row[tx] : Read(ref cells, tx, ty);

    // Tile (tx, ty) as a row caches it: its corners' cells' obstacles and whether it's cut; off the map, all obstacles.
    private static byte Read<TCells>(ref TCells cells, int tx, int ty)
        where TCells : struct, IGridCells
    {
        if (tx < 0 || ty < 0 || tx >= cells.Width || ty >= cells.Height)
            return Blocked;
        var ground = cells.Obstacle(tx, ty);
        if (!cells.Cut(tx, ty, out var blocked))
            return ground ? Blocked : (byte)0;
        var n = cells.SubTiles;
        return (byte)(
            IsCut
            | (ground || Has(blocked, n, 0, 0) ? TopLeft : 0)
            | (ground || Has(blocked, n, n - 1, 0) ? TopRight : 0)
            | (ground || Has(blocked, n, 0, n - 1) ? BottomLeft : 0)
            | (ground || Has(blocked, n, n - 1, n - 1) ? BottomRight : 0)
        );
    }

    // True when sub-tile (across, down) of a tile cut `n` a side is among `blocked`.
    private static bool Has(ulong blocked, int n, int across, int down) =>
        (blocked & (1UL << ((n * down) + across))) != 0;

    // The corners of the cut tile (tx, ty)'s sub-tiles in the triangle: inside it, on its top and left edges, and on its
    // bottom and right edges where the tile beyond isn't cut, whose own top or left edge would give them. False when
    // `into` is full. Inside it, from its own mask; on an edge, the tile beyond read too.
    private static bool Inside<TCells>(
        ref TCells cells,
        int tx,
        int ty,
        int side,
        MapPoint a,
        MapPoint b,
        MapPoint c,
        int orientation,
        Span<MapPoint> into,
        ref int count
    )
        where TCells : struct, IGridCells
    {
        var n = cells.SubTiles;
        var right = tx + 1 < cells.Width && cells.Cut(tx + 1, ty, out _);
        var below = ty + 1 < cells.Height && cells.Cut(tx, ty + 1, out _);
        var ground = cells.Obstacle(tx, ty);
        _ = cells.Cut(tx, ty, out var blocked);
        for (var down = 0; down <= n; down++)
        {
            for (var across = 0; across <= n; across++)
            {
                var corner = (across == 0 || across == n) && (down == 0 || down == n);
                if (corner || (across == n && right) || (down == n && below))
                    continue;
                var point = new MapPoint((tx * Map.PerTile) + (across * side), (ty * Map.PerTile) + (down * side));
                if (!In(a, b, c, orientation, point))
                    continue;
                var bends =
                    across > 0 && across < n && down > 0 && down < n
                        ? Bends(
                            ground || Has(blocked, n, across - 1, down - 1),
                            ground || Has(blocked, n, across, down - 1),
                            ground || Has(blocked, n, across - 1, down),
                            ground || Has(blocked, n, across, down)
                        )
                        : Bends(
                            Obstacle(ref cells, point.X - 1, point.Y - 1),
                            Obstacle(ref cells, point.X, point.Y - 1),
                            Obstacle(ref cells, point.X - 1, point.Y),
                            Obstacle(ref cells, point.X, point.Y)
                        );
                if (bends && !Put(into, ref count, point))
                    return false;
            }
        }
        return true;
    }

    // True when the four cells round a point, the one before it along both axes, above it, beside it and at it, bend
    // outward there: one of them an obstacle, or two facing across it, and the rest free.
    private static bool Bends(bool before, bool above, bool beside, bool at)
    {
        var blocked = (before ? 1 : 0) + (above ? 1 : 0) + (beside ? 1 : 0) + (at ? 1 : 0);
        return blocked == 1 || (blocked == 2 && before == at);
    }

    // True when the cell (x, y), a point of the map in milli-tiles, lies in is an obstacle: a tile, or a cut tile's
    // sub-tile; off the map, one.
    private static bool Obstacle<TCells>(ref TCells cells, int x, int y)
        where TCells : struct, IGridCells
    {
        if (x < 0 || y < 0)
            return true;
        int tx = x / Map.PerTile,
            ty = y / Map.PerTile;
        if (tx >= cells.Width || ty >= cells.Height)
            return true;
        if (cells.Obstacle(tx, ty))
            return true;
        if (!cells.Cut(tx, ty, out var blocked))
            return false;
        var side = Map.PerTile / cells.SubTiles;
        return Has(blocked, cells.SubTiles, (x - (tx * Map.PerTile)) / side, (y - (ty * Map.PerTile)) / side);
    }

    // `point` put after the first `count` of `into`: false when it's full.
    private static bool Put(Span<MapPoint> into, ref int count, MapPoint point)
    {
        if (count == into.Length)
            return false;
        into[count++] = point;
        return true;
    }

    // The least and most x of the triangle on the row y, widened to whole milli-tiles; false when the row misses it.
    private static bool Span(MapPoint a, MapPoint b, MapPoint c, long y, out long low, out long high)
    {
        low = long.MaxValue;
        high = long.MinValue;
        Edge(a, b, y, ref low, ref high);
        Edge(b, c, y, ref low, ref high);
        Edge(c, a, y, ref low, ref high);
        return low <= high;
    }

    // The least and most x of the triangle between the rows `top` and `bottom`, both within its rows.
    private static bool Band(MapPoint a, MapPoint b, MapPoint c, long top, long bottom, out long low, out long high)
    {
        low = long.MaxValue;
        high = long.MinValue;
        foreach (var y in (Span<long>)[top, bottom])
        {
            if (Span(a, b, c, y, out var l, out var h))
                (low, high) = (Math.Min(low, l), Math.Max(high, h));
        }
        foreach (var point in (Span<MapPoint>)[a, b, c])
        {
            if (point.Y >= top && point.Y <= bottom)
                (low, high) = (Math.Min(low, point.X), Math.Max(high, point.X));
        }
        return low <= high;
    }

    // Where the edge from `p` to `q` crosses the row y, floored into `low` and raised into `high`; along it, both ends.
    private static void Edge(MapPoint p, MapPoint q, long y, ref long low, ref long high)
    {
        if (y < Math.Min(p.Y, q.Y) || y > Math.Max(p.Y, q.Y))
            return;
        if (p.Y == q.Y)
        {
            low = Math.Min(low, Math.Min(p.X, q.X));
            high = Math.Max(high, Math.Max(p.X, q.X));
            return;
        }
        long dy = (long)q.Y - p.Y,
            along = (y - p.Y) * ((long)q.X - p.X);
        if (dy < 0)
            (dy, along) = (-dy, -along);
        low = Math.Min(low, p.X + Floor(along, dy));
        high = Math.Max(high, p.X + Ceiling(along, dy));
    }

    // True when `point` is in or on the triangle of `a`, `b` and `c`, turning `orientation` round.
    private static bool In(MapPoint a, MapPoint b, MapPoint c, int orientation, MapPoint point) =>
        Math.Sign(Cross(a, b, point)) * orientation >= 0
        && Math.Sign(Cross(b, c, point)) * orientation >= 0
        && Math.Sign(Cross(c, a, point)) * orientation >= 0;

    private static long Cross(MapPoint a, MapPoint b, MapPoint c) =>
        (((long)b.X - a.X) * ((long)c.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)c.X - a.X));

    private static long Floor(long value, long by) => value >= 0 ? value / by : -((-value + by - 1) / by);

    private static long Ceiling(long value, long by) => value >= 0 ? (value + by - 1) / by : -(-value / by);
}
