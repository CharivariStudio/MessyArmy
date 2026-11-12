using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// The one function that turns an element's shapes into what it blocks (decisions 437 and 439): shapes in, each a
/// list of rings in the sim's own square grid, a footprint out, the masks of the tiles they touch. It knows no engine:
/// an engine's editor tool cuts the artist's collision shapes into rings, a shape each, through <see cref="Isometric"/> (a circle or a capsule into vertices),
/// and writes what this gives into the data as the element's <c>footprint</c>. Whole numbers only, so the same shape
/// gives the same masks on every machine and in every engine.
/// </summary>
public static class Footprints
{
    /// <summary>
    /// How far a vertex may lie from its element's tile, in milli-tiles either way: well past what a footprint holds,
    /// and small enough that no product of two coordinates overflows.
    /// </summary>
    public const int MaxReach = 1_000_000;

    /// <summary>
    /// The most tiles a side the rings' box may span, whatever they cover: a bound on the work and the memory of an
    /// absurd shape, well past what a footprint holds, <see cref="TileMasks.MaxSide"/> tiles a side of covered ones.
    /// </summary>
    public const int MaxBox = 4 * TileMasks.MaxSide;

    // Where a sub-tile's centre is in its tile, in milli-tiles, along either axis: 125, 375, 625 and 875.
    private const int SubTile = Space.PerTile / TileMasks.SubTiles;

    /// <summary>
    /// The footprint of <paramref name="shapes"/> (decisions 437 and 439): each shape a list of closed rings of
    /// vertices, in whole milli-tiles from the corner of the element's tile at its lowest x and y, a ring's last vertex
    /// joined to its first. A sub-tile is blocked when any one shape covers its centre (125, 375, 625 or 875
    /// milli-tiles into its tile, each way): inside a shape by the even-odd rule over its rings, so a ring inside
    /// another of the same shape is a hole; between shapes joined, so two that overlap block their overlap, and one
    /// lying in another's hole fills it. A centre on an edge or a vertex of any ring is covered. A ring of fewer than
    /// three vertices, or with all of them on one line, covers nothing. The limits hold for all the shapes together.
    /// Null when nothing is covered.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/>, one of them or one of their rings is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A vertex lies more than <see cref="MaxReach"/> from the tile.</exception>
    /// <exception cref="ArgumentException">What's covered spans more than <see cref="TileMasks.MaxSide"/> tiles a side, or the rings' box more than <see cref="MaxBox"/>.</exception>
    public static Footprint? Of(IReadOnlyList<IReadOnlyList<IReadOnlyList<(int X, int Y)>>> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var kept = new List<List<IReadOnlyList<(int X, int Y)>>>(shapes.Count); // each shape's rings that enclose something
        int low = int.MaxValue,
            high = int.MinValue,
            top = int.MaxValue,
            bottom = int.MinValue;
        foreach (var shape in shapes)
        {
            ArgumentNullException.ThrowIfNull(shape, nameof(shapes));
            var rings = new List<IReadOnlyList<(int X, int Y)>>(shape.Count);
            foreach (var ring in shape)
            {
                ArgumentNullException.ThrowIfNull(ring, nameof(shapes));
                foreach (var vertex in ring)
                {
                    if (Math.Abs((long)vertex.X) > MaxReach || Math.Abs((long)vertex.Y) > MaxReach)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(shapes),
                            vertex,
                            $"A footprint's vertex lies at most {MaxReach} milli-tiles from its element's tile, either way."
                        );
                    }
                }
                if (Flat(ring))
                    continue; // covers nothing, not even its edges
                rings.Add(ring);
                foreach (var vertex in ring)
                {
                    (low, high) = (Math.Min(low, vertex.X), Math.Max(high, vertex.X));
                    (top, bottom) = (Math.Min(top, vertex.Y), Math.Max(bottom, vertex.Y));
                }
            }
            if (rings.Count > 0)
                kept.Add(rings);
        }
        if (kept.Count == 0)
            return null;
        // Every sub-tile whose centre the rings' box holds, tile by tile: a tile it reaches only along its edge has
        // no centre inside.
        int firstX = Tile(low),
            lastX = Tile(high),
            firstY = Tile(top),
            lastY = Tile(bottom);
        if (lastX - firstX > MaxBox || lastY - firstY > MaxBox) // a tile it reaches along its edge only, past the last, holds no centre
        {
            throw new ArgumentException(
                $"A footprint's shapes span at most {MaxBox} tiles a side, whatever they cover: cut the element in parts, each with its own.",
                nameof(shapes)
            );
        }
        var width = lastX - firstX + 1;
        var masks = new ushort[width * (lastY - firstY + 1)];
        int coveredLow = int.MaxValue,
            coveredHigh = int.MinValue,
            coveredTop = int.MaxValue,
            coveredBottom = int.MinValue;
        for (var ty = firstY; ty <= lastY; ty++)
        {
            for (var tx = firstX; tx <= lastX; tx++)
            {
                ushort mask = 0;
                for (var sy = 0; sy < TileMasks.SubTiles; sy++)
                {
                    for (var sx = 0; sx < TileMasks.SubTiles; sx++)
                    {
                        var centre = (Centre(tx, sx), Centre(ty, sy));
                        if (Covers(kept, centre))
                            mask |= TileMasks.Bit(sx, sy);
                    }
                }
                if (mask == 0)
                    continue;
                masks[((ty - firstY) * width) + (tx - firstX)] = mask;
                (coveredLow, coveredHigh) = (Math.Min(coveredLow, tx), Math.Max(coveredHigh, tx));
                (coveredTop, coveredBottom) = (Math.Min(coveredTop, ty), Math.Max(coveredBottom, ty));
            }
        }
        if (coveredLow == int.MaxValue)
            return null;
        var (coveredWidth, coveredHeight) = (coveredHigh - coveredLow + 1, coveredBottom - coveredTop + 1);
        if (coveredWidth > TileMasks.MaxSide || coveredHeight > TileMasks.MaxSide)
            throw TooWide();
        var block = new ushort[coveredWidth * coveredHeight];
        for (var y = 0; y < coveredHeight; y++)
        {
            for (var x = 0; x < coveredWidth; x++)
            {
                block[(y * coveredWidth) + x] = masks[((coveredTop - firstY + y) * width) + (coveredLow - firstX + x)];
            }
        }
        return new Footprint(new TileOffset(coveredLow, coveredTop), new TileMasks(coveredWidth, coveredHeight, block));
    }

    private static ArgumentException TooWide() =>
        new(
            $"A footprint covers at most {TileMasks.MaxSide} tiles a side: cut the element in parts, each with its own.",
            "shapes"
        );

    // The tile a coordinate in milli-tiles is on, floored: below 0 for one before the element's tile.
    private static int Tile(int milliTiles) =>
        milliTiles >= 0 ? milliTiles / Space.PerTile : ((milliTiles + 1) / Space.PerTile) - 1;

    // The centre of sub-tile `sub` of tile `tile` along one axis, in milli-tiles.
    private static int Centre(int tile, int sub) => (tile * Space.PerTile) + (sub * SubTile) + (SubTile / 2);

    // True when the ring has fewer than three vertices or all of them on one line: it encloses nothing.
    private static bool Flat(IReadOnlyList<(int X, int Y)> ring)
    {
        if (ring.Count < 3)
            return true;
        var first = ring[0];
        var other = -1; // a vertex apart from the first
        for (var i = 1; i < ring.Count; i++)
        {
            if (ring[i] == first)
                continue;
            if (other < 0)
            {
                other = i;
                continue;
            }
            if (Cross(first, ring[other], ring[i]) != 0)
                return false;
        }
        return true;
    }

    // (b − a) × (p − a): 0 when the three points are on one line, its sign which side of a→b the point p is on.
    private static long Cross((int X, int Y) a, (int X, int Y) b, (int X, int Y) p) =>
        ((long)(b.X - a.X) * (p.Y - a.Y)) - ((long)(b.Y - a.Y) * (p.X - a.X));

    // Whether any one shape covers `point` (decision 439): the shapes joined.
    private static bool Covers(List<List<IReadOnlyList<(int X, int Y)>>> shapes, (int X, int Y) point)
    {
        foreach (var rings in shapes)
        {
            if (Covers(rings, point))
                return true;
        }
        return false;
    }

    // Whether one shape's rings cover `point`: on an edge of any, or inside an odd number of them (even-odd, ray along +x).
    private static bool Covers(List<IReadOnlyList<(int X, int Y)>> rings, (int X, int Y) point)
    {
        var inside = false;
        foreach (var ring in rings)
        {
            for (var i = 0; i < ring.Count; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
                if (OnEdge(a, b, point))
                    return true;
                if (a.Y > point.Y == b.Y > point.Y)
                    continue; // the edge doesn't cross the point's row: a vertex on it counts on one side only
                // Where the edge crosses the row, x = a.X + (p.Y − a.Y)(b.X − a.X)/(b.Y − a.Y), is past the point:
                // compared multiplied out by b.Y − a.Y, whose sign turns the comparison.
                long rise = b.Y - a.Y,
                    left = (long)(point.X - a.X) * rise,
                    right = (long)(point.Y - a.Y) * (b.X - a.X);
                if (rise > 0 ? left < right : left > right)
                    inside = !inside;
            }
        }
        return inside;
    }

    // Whether `point` is on the segment from `a` to `b`, its ends included.
    private static bool OnEdge((int X, int Y) a, (int X, int Y) b, (int X, int Y) point) =>
        Cross(a, b, point) == 0
        && point.X >= Math.Min(a.X, b.X)
        && point.X <= Math.Max(a.X, b.X)
        && point.Y >= Math.Min(a.Y, b.Y)
        && point.Y <= Math.Max(a.Y, b.Y);
}
