namespace Loum.Values;

/// <summary>
/// An element's shapes as its artist drew them (decisions 437, 439 and 444): each a list of closed rings of whole
/// milli-tiles from the element's own origin, the point it stands on (its scene's origin), a ring's last vertex
/// joined to its first. What the data holds of a footprint (<c>Generated/footprints.yaml</c>), and what
/// <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/> masks wherever the element stands. Never changed once
/// made; two are equal when every vertex is.
/// </summary>
public sealed class Shapes : IEquatable<Shapes>
{
    private readonly (int X, int Y)[][][] _shapes;
    private readonly IReadOnlyList<(int X, int Y)>[][] _views; // each ring read-only, what the indexer hands out

    /// <summary>
    /// <paramref name="shapes"/>, copied: each shape a list of rings, each ring a list of vertices, in milli-tiles
    /// from the element's origin.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/>, one of them or one of their rings is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A vertex lies more than <see cref="Footprints.MaxReach"/> from the origin.</exception>
    public Shapes(IReadOnlyList<IReadOnlyList<IReadOnlyList<(int X, int Y)>>> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        _shapes = new (int X, int Y)[shapes.Count][][];
        var kept = new List<(int X, int Y)[][]>(shapes.Count);
        int low = int.MaxValue,
            high = int.MinValue,
            top = int.MaxValue,
            bottom = int.MinValue;
        for (var s = 0; s < shapes.Count; s++)
        {
            var shape = shapes[s];
            ArgumentNullException.ThrowIfNull(shape, nameof(shapes));
            _shapes[s] = new (int X, int Y)[shape.Count][];
            var rings = new List<(int X, int Y)[]>(shape.Count);
            for (var r = 0; r < shape.Count; r++)
            {
                var ring = shape[r];
                ArgumentNullException.ThrowIfNull(ring, nameof(shapes));
                var copy = new (int X, int Y)[ring.Count];
                for (var v = 0; v < copy.Length; v++)
                {
                    var vertex = ring[v];
                    if (
                        Math.Abs((long)vertex.X) > Footprints.MaxReach
                        || Math.Abs((long)vertex.Y) > Footprints.MaxReach
                    )
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(shapes),
                            vertex,
                            $"A footprint's vertex lies at most {Footprints.MaxReach} milli-tiles from its element's origin, either way."
                        );
                    }
                    copy[v] = vertex;
                }
                _shapes[s][r] = copy;
                if (Flat(copy))
                    continue; // covers nothing, not even its edges
                // Doubled, so a sub-tile's centre is whole at every size (decision 445: 62.5 milli-tiles at 8).
                var doubled = new (int X, int Y)[copy.Length];
                for (var v = 0; v < copy.Length; v++)
                {
                    doubled[v] = (copy[v].X * 2, copy[v].Y * 2);
                    (low, high) = (Math.Min(low, copy[v].X), Math.Max(high, copy[v].X));
                    (top, bottom) = (Math.Min(top, copy[v].Y), Math.Max(bottom, copy[v].Y));
                }
                rings.Add(doubled);
            }
            if (rings.Count > 0)
                kept.Add([.. rings]);
        }
        _views = new IReadOnlyList<(int X, int Y)>[_shapes.Length][];
        for (var s = 0; s < _shapes.Length; s++)
        {
            _views[s] = new IReadOnlyList<(int X, int Y)>[_shapes[s].Length];
            for (var r = 0; r < _shapes[s].Length; r++)
                _views[s][r] = Array.AsReadOnly(_shapes[s][r]);
        }
        Covering = [.. kept];
        Box = (low, top, high, bottom);
    }

    /// <summary>No shape: an element that blocks nothing.</summary>
    public static Shapes None { get; } = new([]);

    /// <summary>How many shapes there are.</summary>
    public int Count => _shapes.Length;

    /// <summary>Shape <paramref name="shape"/>'s rings, each its vertices, as given.</summary>
    public IReadOnlyList<IReadOnlyList<(int X, int Y)>> this[int shape] => Array.AsReadOnly(_views[shape]);

    /// <summary>The shapes' rings that enclose something, each vertex doubled: what <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/> reads.</summary>
    internal (int X, int Y)[][][] Covering { get; }

    /// <summary>
    /// The box round those rings, in milli-tiles from the origin: lowest x, lowest y, highest x, highest y; empty
    /// (lowest past highest) when no ring encloses anything.
    /// </summary>
    internal (int Low, int Top, int High, int Bottom) Box { get; }

    // True when the ring has fewer than three vertices or all of them on one line: it encloses nothing.
    private static bool Flat((int X, int Y)[] ring)
    {
        if (ring.Length < 3)
            return true;
        var first = ring[0];
        var other = -1; // a vertex apart from the first
        for (var i = 1; i < ring.Length; i++)
        {
            if (ring[i] == first)
                continue;
            if (other < 0)
            {
                other = i;
                continue;
            }
            if (Footprints.Cross(first, ring[other], ring[i]) != 0)
                return false;
        }
        return true;
    }

    /// <inheritdoc/>
    public bool Equals(Shapes? other)
    {
        if (other is null || other._shapes.Length != _shapes.Length)
            return false;
        for (var s = 0; s < _shapes.Length; s++)
        {
            if (other._shapes[s].Length != _shapes[s].Length)
                return false;
            for (var r = 0; r < _shapes[s].Length; r++)
            {
                if (!_shapes[s][r].AsSpan().SequenceEqual(other._shapes[s][r]))
                    return false;
            }
        }
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Shapes);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var shape in _shapes)
        {
            hash.Add(shape.Length);
            foreach (var ring in shape)
            {
                hash.Add(ring.Length);
                foreach (var vertex in ring)
                    hash.Add(vertex);
            }
        }
        return hash.ToHashCode();
    }
}

/// <summary>
/// The one function that turns an element's shapes into what it blocks where it stands (decisions 437, 439, 444 and
/// 445): shapes in, a tile's sub-tiles a side and a position, a footprint out, the masks of the tiles they touch there.
/// It knows no engine: an engine's editor tool cuts the artist's collision shapes into rings and writes them into the
/// data, and the sim moves them to where each element stands. In <c>Loum.Values</c>, beside what it makes, so the sim
/// (which places elements on its map), the data's check (which reads the rows the generated file keeps) and an engine's
/// tools all call it, a presenter's ban list unchanged. Whole numbers only, so the same shape gives the same masks on
/// every machine and in every engine.
/// </summary>
public static class Footprints
{
    /// <summary>Milli-tiles a tile, as the sim's space has them.</summary>
    public const int PerTile = 1000;

    /// <summary>
    /// How far a vertex may lie from its element's origin, in milli-tiles either way: well past what a footprint holds,
    /// and small enough that no product of two coordinates overflows.
    /// </summary>
    public const int MaxReach = 1_000_000;

    /// <summary>How far from the map's origin an element may stand, in milli-tiles either way: past the largest map.</summary>
    public const int MaxPosition = 1_000_000_000;

    /// <summary>
    /// How far the box round the rings that enclose something may span, in milli-tiles each way, less than: 15 tiles,
    /// so wherever the element stands it touches at most <see cref="TileMasks.MaxSide"/> tiles a side (decision 437's
    /// limit, held whatever the point, decision 444). A property of the shapes alone, so what the data's check and the
    /// editor tool accept at a tile's centre the map takes at every point.
    /// </summary>
    public const int MaxSpan = (TileMasks.MaxSide - 1) * PerTile;

    /// <summary>
    /// The centre of the first tile, <c>(500, 500)</c>: where an element stands for the rows the data keeps beside its
    /// shapes (decision 444), its footprint's <c>From</c> then from its own tile.
    /// </summary>
    public static (int X, int Y) TileCentre => (PerTile / 2, PerTile / 2);

    /// <summary>
    /// The footprint of <paramref name="shapes"/> standing at <paramref name="at"/>, each tile cut into
    /// <paramref name="subTiles"/> a side (decisions 437, 439, 444 and 445): the shapes' vertices moved by
    /// <paramref name="at"/>, a sub-tile blocked when any one shape covers its centre, at <c>(2k + 1) × 1000 / 2N</c>
    /// milli-tiles into its tile each way: inside a shape by the even-odd rule over its rings, so a ring inside another
    /// of the same shape is a hole; between shapes joined, so two that overlap block their overlap, and one lying in
    /// another's hole fills it. A centre on an edge or a vertex of any ring is covered. A ring of fewer than three
    /// vertices, or with all of them on one line, covers nothing. Its <see cref="Footprint.From"/> is in the frame of
    /// <paramref name="at"/>: the first tile, <c>(0, 0)</c> holding the points 0 to 999 each way. The limit holds for
    /// all the shapes together, whatever the point. Null when nothing is covered.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="subTiles"/> isn't one of <see cref="TileMasks.Sides"/>, or <paramref name="at"/> lies past <see cref="MaxPosition"/>.</exception>
    /// <exception cref="ArgumentException">The rings' box spans <see cref="MaxSpan"/> or more, wherever the element stands.</exception>
    public static Footprint? Of(int subTiles, Shapes shapes, (int X, int Y) at)
    {
        TileMasks.ThrowIfNoSide(subTiles);
        ArgumentNullException.ThrowIfNull(shapes);
        if (Math.Abs((long)at.X) > MaxPosition || Math.Abs((long)at.Y) > MaxPosition)
        {
            throw new ArgumentOutOfRangeException(
                nameof(at),
                at,
                $"An element stands at most {MaxPosition} milli-tiles from the map's origin, either way."
            );
        }
        var kept = shapes.Covering;
        if (kept.Length == 0)
            return null;
        var (low, top, high, bottom) = shapes.Box;
        if ((long)high - low >= MaxSpan || (long)bottom - top >= MaxSpan)
        {
            throw new ArgumentException(
                $"A footprint's shapes span less than {MaxSpan / PerTile} tiles a side, so they touch at most {TileMasks.MaxSide} wherever the element stands: cut the element in parts, each with its own.",
                nameof(shapes)
            );
        }
        // Every sub-tile whose centre the rings' box holds, tile by tile: a tile it reaches only along its edge has
        // no centre inside.
        int firstX = Tile(low + at.X),
            lastX = Tile(high + at.X),
            firstY = Tile(top + at.Y),
            lastY = Tile(bottom + at.Y);
        var n = subTiles;
        var width = lastX - firstX + 1;
        var masks = new ulong[width * (lastY - firstY + 1)];
        int coveredLow = int.MaxValue,
            coveredHigh = int.MinValue,
            coveredTop = int.MaxValue,
            coveredBottom = int.MinValue;
        for (var ty = firstY; ty <= lastY; ty++)
        {
            for (var tx = firstX; tx <= lastX; tx++)
            {
                ulong mask = 0;
                for (var sy = 0; sy < n; sy++)
                {
                    // The centre, doubled, from the element's origin, doubled too: whole at every size. One outside
                    // the rings' box is covered by none of them, so it's never tried.
                    var centreY = Centre(n, ty, sy, at.Y);
                    if (centreY < 2L * top || centreY > 2L * bottom)
                        continue;
                    for (var sx = 0; sx < n; sx++)
                    {
                        var centreX = Centre(n, tx, sx, at.X);
                        if (centreX < 2L * low || centreX > 2L * high)
                            continue;
                        if (Covers(kept, (centreX, centreY)))
                            mask |= TileMasks.Bit(n, sx, sy);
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
        var (coveredWidth, coveredHeight) = (coveredHigh - coveredLow + 1, coveredBottom - coveredTop + 1); // at most MaxSide
        var block = new ulong[coveredWidth * coveredHeight];
        for (var y = 0; y < coveredHeight; y++)
        {
            for (var x = 0; x < coveredWidth; x++)
                block[(y * coveredWidth) + x] = masks[((coveredTop - firstY + y) * width) + (coveredLow - firstX + x)];
        }
        return new Footprint(
            new TileOffset(coveredLow, coveredTop),
            new TileMasks(n, coveredWidth, coveredHeight, block)
        );
    }

    /// <summary>
    /// <see cref="Of(int, Shapes, ValueTuple{int, int})"/> of the shapes <paramref name="shapes"/> are: what an engine's
    /// tool hands over.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/>, one of them or one of their rings is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="Shapes(IReadOnlyList{IReadOnlyList{IReadOnlyList{ValueTuple{int, int}}}})"/> and <see cref="Of(int, Shapes, ValueTuple{int, int})"/>.</exception>
    /// <exception cref="ArgumentException">As <see cref="Of(int, Shapes, ValueTuple{int, int})"/>.</exception>
    public static Footprint? Of(
        int subTiles,
        IReadOnlyList<IReadOnlyList<IReadOnlyList<(int X, int Y)>>> shapes,
        (int X, int Y) at
    ) => Of(subTiles, new Shapes(shapes), at);

    // The tile a coordinate in milli-tiles is on, floored: below 0 for one before the first tile.
    private static int Tile(long milliTiles) =>
        (int)(milliTiles >= 0 ? milliTiles / PerTile : ((milliTiles + 1) / PerTile) - 1);

    // The centre of sub-tile `sub` of tile `tile` along one axis, of N a side, doubled, from `at` doubled: in the
    // doubled frame of the shapes' rings. Within the rings' box, so within an int.
    private static int Centre(int n, int tile, int sub, int at) =>
        (int)((tile * 2L * PerTile) + ((2L * sub + 1) * PerTile / n) - (2L * at));

    /// <summary>(b − a) × (p − a): 0 when the three points are on one line, its sign which side of a→b the point p is on.</summary>
    internal static long Cross((int X, int Y) a, (int X, int Y) b, (int X, int Y) p) =>
        (((long)b.X - a.X) * ((long)p.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)p.X - a.X));

    // Whether any one shape covers `point` (decision 439): the shapes joined.
    private static bool Covers((int X, int Y)[][][] shapes, (int X, int Y) point)
    {
        foreach (var rings in shapes)
        {
            if (Covers(rings, point))
                return true;
        }
        return false;
    }

    // Whether one shape's rings cover `point`: on an edge of any, or inside an odd number of them (even-odd, ray along +x).
    private static bool Covers((int X, int Y)[][] rings, (int X, int Y) point)
    {
        var inside = false;
        foreach (var ring in rings)
        {
            for (var i = 0; i < ring.Length; i++)
            {
                var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
                if (OnEdge(a, b, point))
                    return true;
                if (a.Y > point.Y == b.Y > point.Y)
                    continue; // the edge doesn't cross the point's row: a vertex on it counts on one side only
                // Where the edge crosses the row, x = a.X + (p.Y − a.Y)(b.X − a.X)/(b.Y − a.Y), is past the point:
                // compared multiplied out by b.Y − a.Y, whose sign turns the comparison.
                long rise = (long)b.Y - a.Y,
                    left = ((long)point.X - a.X) * rise,
                    right = ((long)point.Y - a.Y) * ((long)b.X - a.X);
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
