namespace Loum.Values;

/// <summary>
/// An element's shapes as its artist drew them, its collision shapes: each a list of closed rings of whole milli-tiles
/// from the element's own origin, the point it stands on (its scene's origin), a ring's last vertex joined to its
/// first. What the data holds of a footprint (<c>Generated/footprints.yaml</c>), and what
/// <see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/> turns into the sub-tiles it blocks wherever the
/// element stands. Never changed once made; two are equal when every vertex is.
/// </summary>
/// <remarks>Decisions 437, 439 and 444.</remarks>
public sealed class Shapes : IEquatable<Shapes>
{
    private readonly (int X, int Y)[][][] _shapes;
    private readonly IReadOnlyList<(int X, int Y)>[][] _views; // each ring read-only, what the indexer hands out

    /// <summary>
    /// The shapes <paramref name="shapes"/> give, copied. A ring of fewer than three vertices, or with all of them on
    /// one line, is kept but covers nothing.
    /// </summary>
    /// <param name="shapes">
    /// Each shape a list of rings, each ring a list of vertices, in milli-tiles from the element's origin.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="shapes"/>, one of them or one of their rings is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A vertex lies more than <see cref="Footprints.MaxReach"/> from the origin, either way.
    /// </exception>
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
                // Doubled, in half milli-tiles, as the routes take them (decision 457).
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
    /// <param name="shape">The shape, from 0 below <see cref="Count"/>.</param>
    /// <exception cref="IndexOutOfRangeException">No shape has that number.</exception>
    public IReadOnlyList<IReadOnlyList<(int X, int Y)>> this[int shape] => Array.AsReadOnly(_views[shape]);

    /// <summary>
    /// True when a shape covers the point (<paramref name="x"/>, <paramref name="y"/>): on an edge of one, or inside it
    /// by the even-odd rule, as a footprint's sub-tiles are read, so a ring inside another of the same shape is a hole.
    /// A point past <see cref="Footprints.MaxReach"/> either way is covered by none.
    /// </summary>
    /// <remarks>Decision 439.</remarks>
    /// <param name="x">The point along x, in milli-tiles from the element's origin.</param>
    /// <param name="y">The point along y, in milli-tiles from the element's origin.</param>
    public bool Covers(int x, int y) =>
        Math.Abs((long)x) <= Footprints.MaxReach
        && Math.Abs((long)y) <= Footprints.MaxReach
        && Footprints.Covers(Covering, (2 * x, 2 * y));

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

    /// <summary>
    /// Whether <paramref name="other"/> holds the same shapes: every ring and vertex, in the same order.
    /// </summary>
    /// <param name="other">The shapes to compare with.</param>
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

    /// <summary>Whether <paramref name="obj"/> is a <see cref="Shapes"/> holding the same shapes.</summary>
    /// <param name="obj">The object to compare with.</param>
    public override bool Equals(object? obj) => Equals(obj as Shapes);

    /// <summary>A hash of every ring and vertex, the same for two equal <see cref="Shapes"/>.</summary>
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
/// Turns an element's shapes into what it blocks where it stands (<see cref="Of(int, Shapes, ValueTuple{int, int})"/>):
/// shapes, a tile's sub-tiles a side and a position in, a footprint out, the masks of the tiles they touch there. The
/// sim, the data's check and an engine's editor tools all call it, so they follow one rule: what a tool shows at a
/// tile's centre is what the map blocks for an element standing there. It knows no engine, and counts in whole
/// numbers only, so the same shapes give the same masks on every machine and in every engine.
/// </summary>
/// <remarks>
/// Decisions 437, 439, 444 and 445. The one function that does it: an engine's editor tool cuts the artist's collision
/// shapes into rings and writes them into the data, and the sim moves them to where each element stands. In
/// <c>Loum.Values</c>, beside what it makes, so the sim (which places elements on its map), the data's check (which
/// reads the rows the generated file keeps) and an engine's tools all call it, a presenter's ban list unchanged.
/// </remarks>
public static class Footprints
{
    /// <summary>Milli-tiles a tile, as the sim's space counts them.</summary>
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
    /// so wherever the element stands it touches at most <see cref="TileMasks.MaxSide"/> tiles a side. A property of
    /// the shapes alone, so what the data's check and the editor tool accept at a tile's centre the map takes at every
    /// point.
    /// </summary>
    /// <remarks>Decision 437's limit, held whatever the point, decision 444.</remarks>
    public const int MaxSpan = (TileMasks.MaxSide - 1) * PerTile;

    /// <summary>
    /// The centre of the first tile, <c>(500, 500)</c>: where an element stands for the rows the data keeps beside its
    /// shapes, its footprint's <see cref="Footprint.From"/> then counted from its own tile.
    /// </summary>
    /// <remarks>Decision 444.</remarks>
    public static (int X, int Y) TileCentre => (PerTile / 2, PerTile / 2);

    /// <summary>
    /// The footprint of <paramref name="shapes"/> standing at <paramref name="at"/>, each tile cut into
    /// <paramref name="subTiles"/> a side: a sub-tile is blocked when a shape covers its centre, on an edge or inside
    /// by the even-odd rule over the shape's rings, so a ring inside another of the same shape is a hole, and shapes
    /// that overlap block their overlap. A tile whose own centre a shape covers is cut too
    /// (<see cref="Footprint.Cuts"/>). The footprint's block holds every tile it cuts, its
    /// <see cref="Footprint.From"/> counted as <paramref name="at"/> is: the first tile, <c>(0, 0)</c>, holds the
    /// points 0 to 999 each way. Null when it cuts no tile.
    /// </summary>
    /// <remarks>
    /// Decisions 437, 439, 444 and 445. The shapes' vertices are moved by <paramref name="at"/>, and a sub-tile's
    /// centre is floored to the milli-tile, at <c>⌊(2k + 1) × 1000 / 2N⌋</c> milli-tiles into its tile each way,
    /// where a walker stands on it and the routes close it (decisions 461 and 466; the exact centre but at 8, 62 for
    /// 62.5). One shape lying in another's hole fills it. A centre on an edge or a vertex of any ring is covered. A
    /// ring of fewer than three vertices, or with all of them on one line, covers nothing. A tile cut by its own centre
    /// alone (decisions 462 and 465) has its mask 0 where no sub-tile's centre is covered, which only 2, 4 and 8 a
    /// side can give, the centre then the corner of four. The span's limit holds for all the shapes together, whatever
    /// the point.
    /// </remarks>
    /// <param name="subTiles">
    /// Sub-tiles a side of each tile, as the data's map sets: one of <see cref="TileMasks.Sides"/>.
    /// </param>
    /// <param name="shapes">The element's shapes.</param>
    /// <param name="at">
    /// Where the element stands, in milli-tiles: a point of the map, or <see cref="TileCentre"/> for the rows the data
    /// keeps.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="subTiles"/> isn't one of <see cref="TileMasks.Sides"/>, or <paramref name="at"/> lies past
    /// <see cref="MaxPosition"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The rings' box spans <see cref="MaxSpan"/> or more, wherever the element stands.
    /// </exception>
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
        var bare = new bool[masks.Length]; // each tile cut by its centre alone (decision 465)
        int coveredLow = int.MaxValue,
            coveredHigh = int.MinValue,
            coveredTop = int.MaxValue,
            coveredBottom = int.MinValue;
        for (var ty = firstY; ty <= lastY; ty++)
        {
            for (var tx = firstX; tx <= lastX; tx++)
            {
                var mask = TileMask(kept, shapes.Box, n, (tx, ty), at);
                var cut = mask != 0 || CentreCovered(kept, shapes.Box, (tx, ty), at);
                if (!cut)
                    continue;
                var place = ((ty - firstY) * width) + (tx - firstX);
                masks[place] = mask;
                bare[place] = mask == 0;
                (coveredLow, coveredHigh) = (Math.Min(coveredLow, tx), Math.Max(coveredHigh, tx));
                (coveredTop, coveredBottom) = (Math.Min(coveredTop, ty), Math.Max(coveredBottom, ty));
            }
        }
        if (coveredLow == int.MaxValue)
            return null;
        var (coveredWidth, coveredHeight) = (coveredHigh - coveredLow + 1, coveredBottom - coveredTop + 1); // at most MaxSide
        var block = new ulong[coveredWidth * coveredHeight];
        var bareBlock = new bool[block.Length];
        for (var y = 0; y < coveredHeight; y++)
        {
            for (var x = 0; x < coveredWidth; x++)
            {
                var from = ((coveredTop - firstY + y) * width) + (coveredLow - firstX + x);
                block[(y * coveredWidth) + x] = masks[from];
                bareBlock[(y * coveredWidth) + x] = bare[from];
            }
        }
        return new Footprint(
            new TileOffset(coveredLow, coveredTop),
            new TileMasks(n, coveredWidth, coveredHeight, block),
            bareBlock
        );
    }

    // The sub-tiles of `tile` the rings cover the centres of, standing at `at`, `n` a side.
    private static ulong TileMask(
        (int X, int Y)[][][] kept,
        (int Low, int Top, int High, int Bottom) box,
        int n,
        (int X, int Y) tile,
        (int X, int Y) at
    )
    {
        ulong mask = 0;
        for (var sy = 0; sy < n; sy++)
        {
            // The centre, floored, doubled, from the element's origin, doubled too. One outside the rings' box is
            // covered by none of them, so it's never tried.
            var centreY = Centre(n, tile.Y, sy, at.Y);
            if (centreY < 2L * box.Top || centreY > 2L * box.Bottom)
                continue;
            for (var sx = 0; sx < n; sx++)
            {
                var centreX = Centre(n, tile.X, sx, at.X);
                if (centreX < 2L * box.Low || centreX > 2L * box.High)
                    continue;
                if (Covers(kept, (centreX, centreY)))
                    mask |= TileMasks.Bit(n, sx, sy);
            }
        }
        return mask;
    }

    // Whether the rings, standing at `at`, cover `tile`'s own centre (decision 465): the centre of its one sub-tile
    // were it cut into one.
    private static bool CentreCovered(
        (int X, int Y)[][][] kept,
        (int Low, int Top, int High, int Bottom) box,
        (int X, int Y) tile,
        (int X, int Y) at
    )
    {
        int centreX = Centre(1, tile.X, 0, at.X),
            centreY = Centre(1, tile.Y, 0, at.Y);
        return centreX >= 2L * box.Low
            && centreX <= 2L * box.High
            && centreY >= 2L * box.Top
            && centreY <= 2L * box.Bottom
            && Covers(kept, (centreX, centreY));
    }

    /// <summary>
    /// The footprint of the shapes <paramref name="shapes"/> give, as
    /// <see cref="Of(int, Shapes, ValueTuple{int, int})"/> makes it: for shapes as an engine's tool hands them over,
    /// plain lists of vertices.
    /// </summary>
    /// <param name="subTiles">
    /// Sub-tiles a side of each tile, as the data's map sets: one of <see cref="TileMasks.Sides"/>.
    /// </param>
    /// <param name="shapes">
    /// Each shape a list of rings, each ring a list of vertices, in milli-tiles from the element's origin.
    /// </param>
    /// <param name="at">Where the element stands, in milli-tiles.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="shapes"/>, one of them or one of their rings is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// As <see cref="Shapes(IReadOnlyList{IReadOnlyList{IReadOnlyList{ValueTuple{int, int}}}})"/> and
    /// <see cref="Of(int, Shapes, ValueTuple{int, int})"/>.
    /// </exception>
    /// <exception cref="ArgumentException">As <see cref="Of(int, Shapes, ValueTuple{int, int})"/>.</exception>
    public static Footprint? Of(
        int subTiles,
        IReadOnlyList<IReadOnlyList<IReadOnlyList<(int X, int Y)>>> shapes,
        (int X, int Y) at
    ) => Of(subTiles, new Shapes(shapes), at);

    // The tile a coordinate in milli-tiles is on, floored: below 0 for one before the first tile.
    private static int Tile(long milliTiles) =>
        (int)(milliTiles >= 0 ? milliTiles / PerTile : ((milliTiles + 1) / PerTile) - 1);

    // The centre of sub-tile `sub` of tile `tile` along one axis, of N a side, floored to the milli-tile as the routes
    // close a leaf by it (decision 466), doubled, from `at` doubled: in the doubled frame of the shapes' rings. Within
    // the rings' box, so within an int.
    private static int Centre(int n, int tile, int sub, int at) =>
        (int)(2L * ((tile * (long)PerTile) + ((2L * sub + 1) * PerTile / (2L * n)) - at));

    /// <summary>
    /// True when <paramref name="shapes"/>, standing at <paramref name="at"/>, cover <paramref name="point"/> or come
    /// within <paramref name="radius"/> milli-tiles of it, touching counting: whether a walker of that radius centred
    /// there would touch the element, as the routes test it. Inside a shape by the even-odd rule over its rings, or
    /// within the radius of an edge of one. A ring that encloses nothing covers nothing, as
    /// <see cref="Of(int, Shapes, ValueTuple{int, int})"/> has it.
    /// </summary>
    /// <remarks>
    /// Decision 437's rule. Where the routes close a leaf whose centre it is to a kind of movement of that radius
    /// (decisions 462 and 474), and their line test refuses a point: the routes' own test, written again in whole
    /// numbers.
    /// </remarks>
    /// <param name="shapes">The element's shapes.</param>
    /// <param name="at">Where the element stands, in milli-tiles.</param>
    /// <param name="point">The point to test, in milli-tiles, counted as <paramref name="at"/> is.</param>
    /// <param name="radius">
    /// How near counts, in milli-tiles: 0 for the point alone, a body's radius for a walker's.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="shapes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="radius"/> is below 0, or a point lies past <see cref="MaxPosition"/>.
    /// </exception>
    public static bool Near(Shapes shapes, (int X, int Y) at, (int X, int Y) point, int radius)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        ThrowIfPast(at, nameof(at));
        ThrowIfPast(point, nameof(point));
        // In the rings' doubled frame, as the routes hold them: half milli-tiles from the element's origin.
        long x = 2L * ((long)point.X - at.X),
            y = 2L * ((long)point.Y - at.Y),
            reach = 2L * radius;
        var (low, top, high, bottom) = shapes.Box;
        if (x < (2L * low) - reach || x > (2L * high) + reach || y < (2L * top) - reach || y > (2L * bottom) + reach)
            return false; // past the rings' box grown by the radius: no ring is within it
        var square = (Int128)reach * reach;
        foreach (var rings in shapes.Covering)
        {
            var inside = false;
            foreach (var ring in rings)
            {
                for (var i = 0; i < ring.Length; i++)
                {
                    var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
                    if (Within(a, b, x, y, square))
                        return true;
                    if (a.Y > y == b.Y > y)
                        continue;
                    long rise = (long)b.Y - a.Y,
                        left = (x - a.X) * rise,
                        right = (y - a.Y) * ((long)b.X - a.X);
                    if (rise > 0 ? left < right : left > right)
                        inside = !inside;
                }
            }
            if (inside)
                return true;
        }
        return false;
    }

    // Refuses `place`, the argument named `name`, past MaxPosition either way.
    private static void ThrowIfPast((int X, int Y) place, string name)
    {
        if (Math.Abs((long)place.X) > MaxPosition || Math.Abs((long)place.Y) > MaxPosition)
        {
            throw new ArgumentOutOfRangeException(
                name,
                place,
                $"A point lies at most {MaxPosition} milli-tiles from the map's origin, either way."
            );
        }
    }

    // True when the point (x, y) lies within √`square` of the edge from `a` to `b`, its ends included: the nearest point
    // of the edge an end where the point lies past it, else the foot of the perpendicular, its squared distance the
    // cross product squared over the edge's squared length, compared multiplied out.
    private static bool Within((int X, int Y) a, (int X, int Y) b, long x, long y, Int128 square)
    {
        long runX = (long)b.X - a.X,
            runY = (long)b.Y - a.Y,
            fromX = x - a.X,
            fromY = y - a.Y;
        var length = (Int128)runX * runX + (Int128)runY * runY;
        var dot = (Int128)fromX * runX + (Int128)fromY * runY;
        if (dot <= 0 || length == 0)
            return (Int128)fromX * fromX + (Int128)fromY * fromY <= square;
        if (dot >= length)
        {
            long pastX = x - b.X,
                pastY = y - b.Y;
            return (Int128)pastX * pastX + (Int128)pastY * pastY <= square;
        }
        var cross = (Int128)fromX * runY - (Int128)fromY * runX;
        return cross * cross <= square * length;
    }

    /// <summary>(b − a) × (p − a): 0 when the three points are on one line, its sign which side of a→b the point p is on.</summary>
    internal static long Cross((int X, int Y) a, (int X, int Y) b, (int X, int Y) p) =>
        (((long)b.X - a.X) * ((long)p.Y - a.Y)) - (((long)b.Y - a.Y) * ((long)p.X - a.X));

    // Whether any one shape covers `point` (decision 439): the shapes joined.
    internal static bool Covers((int X, int Y)[][][] shapes, (int X, int Y) point)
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
