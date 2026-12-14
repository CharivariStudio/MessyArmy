namespace Loum.Core;

/// <summary>
/// JPSW behind a <see cref="Map"/> (decision 433): a <see cref="PathGrid"/> for each kind of movement, kept frozen
/// beside the Mosaic so the two are watched side by side on the same map and the same orders. It routes on the tile
/// grid as before: a point is floored to its tile, a route's turns are tiles' centres, and it's the cheapest there
/// is. It keeps no tables to hash, and its memory is sized to the map for each search at once. A grid never
/// changes, so an edit makes each kind it changes a new one from the whole map's costs, which it keeps a copy of
/// for that: slow and right (decision 433), what the map took to make for each kind an edit touches. A tile a
/// footprint's mask is set on is crossed by nothing, whole, whatever its cost (decision 433, as m4 had it): JPSW gets
/// no sub-tile leaf.
/// </summary>
internal sealed class GridMap : Map
{
    private readonly PathGrid[] _grids; // one a kind
    private readonly byte[] _costs; // the map's, a kind's tiles after another's: what an edit makes a grid anew from

    /// <summary>
    /// A grid for each of <paramref name="kinds"/> kinds from <paramref name="costs"/>, a kind's tiles after
    /// another's, each kind's row by row, <paramref name="searches"/> of each running at once: a sim's are made by
    /// <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, <paramref name="kinds"/> 1 to <see cref="Map.MaxKinds"/>, the costs aren't one a tile and kind, or <paramref name="searches"/> isn't 1 to <see cref="Map.MaxSearches"/>.</exception>
    internal GridMap(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches = 1)
        : this(width, height, kinds, costs, searches, MapGround.None, []) { }

    /// <summary>
    /// The same, <paramref name="masks"/> each tile's mask row by row, or none: a tile with one is crossed by nothing.
    /// <paramref name="objects"/> are checked as the Mosaic checks them, and read no further: the masks are what JPSW
    /// reads of them.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or the masks aren't none or one a tile with no bit past the sub-tiles squared, or an object is off the map or of no kind of <paramref name="ground"/>'s.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    internal GridMap(
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        int searches,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects = default
    )
        : base(width, height, kinds, searches, ground)
    {
        Check(width, height, kinds, costs, searches, ground, masks);
        _ = ground.Numbers(objects, 0, 0, width - 1, height - 1);
        _grids = new PathGrid[kinds];
        _costs = costs.ToArray();
        var tiles = width * height;
        Block(_costs, tiles, masks);
        try
        {
            for (var kind = 0; kind < kinds; kind++)
                _grids[kind] = new PathGrid(width, height, _costs.AsSpan(kind * tiles, tiles), searches);
        }
        catch
        {
            Dispose(); // the grids made before the one that failed
            throw;
        }
    }

    /// <inheritdoc/>
    public override Search Search => Search.Jpsw;

    /// <summary>The grid of kind <paramref name="kind"/>, one of the map's: for tests that count what JPSW expands.</summary>
    internal PathGrid Grid(int kind) => _grids[kind];

    /// <inheritdoc/>
    public override int WayOn(int kind, MapPoint from, MapPoint goal, Span<MapPoint> turns)
    {
        Check(kind, from, goal);
        // A route's tiles, the one it starts on first: one more than the turns asked.
        Span<int> tiles = turns.Length <= 64 ? stackalloc int[turns.Length + 1] : new int[turns.Length + 1];
        var count = _grids[kind].Route(Tile(from), Tile(goal), tiles, out _);
        return Points(tiles, count, goal, turns);
    }

    /// <inheritdoc/>
    public override int Route(int kind, MapPoint from, MapPoint goal, Span<MapPoint> points, out long cost)
    {
        Span<int> tiles = points.Length <= 64 ? stackalloc int[points.Length + 1] : new int[points.Length + 1];
        return Route(kind, from, goal, points, tiles, out cost);
    }

    /// <inheritdoc/>
    internal override int Route(
        int kind,
        MapPoint from,
        MapPoint goal,
        Span<MapPoint> points,
        Span<int> numbers,
        out long cost
    )
    {
        Check(kind, from, goal);
        ArgumentOutOfRangeException.ThrowIfLessThan(numbers.Length, points.Length + 1, nameof(numbers));
        var tiles = numbers[..(points.Length + 1)];
        var count = _grids[kind].Route(Tile(from), Tile(goal), tiles, out cost);
        _ = Points(tiles, count, goal, points);
        return count == 0 ? 0 : Math.Max(count - 1, 1);
    }

    /// <inheritdoc/>
    public override bool Reaches(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind, from, goal);
        return _grids[kind].Reaches(Tile(from), Tile(goal));
    }

    /// <inheritdoc/>
    public override ulong TablesHash(int kind)
    {
        Check(kind);
        return 0; // decision 433: a grid is its costs, nothing a route depends on is built beside them
    }

    /// <inheritdoc/>
    public override bool Clear(int kind, MapPoint from, MapPoint onto)
    {
        Check(kind, from, onto);
        var costs = _costs.AsSpan(kind * Width * Height, Width * Height);
        if (costs[Tile(from)] == 0 || costs[Tile(onto)] == 0)
            return false;
        if (from == onto)
            return true;
        // The tiles whose closed square the line meets, but where it meets one at an end alone: as the Mosaic's
        // kernel walks its leaves (loum_mosaic.h), here over tiles. Each column's least and most y of the line are
        // fractions over its run across, compared multiplied out.
        long runX = (long)onto.X - from.X,
            runY = (long)onto.Y - from.Y;
        long leastX = Math.Min(from.X, onto.X),
            mostX = Math.Max(from.X, onto.X);
        var over = runX == 0 ? 1 : Math.Abs(runX);
        var firstColumn = Math.Max(0, CeilDiv(leastX, PerTile) - 1);
        var lastColumn = Math.Min(Width - 1, mostX / PerTile);
        for (var column = firstColumn; column <= lastColumn; column++)
        {
            long left = column * PerTile,
                right = left + PerTile;
            long near = Math.Max(leastX, left),
                far = Math.Min(mostX, right);
            var one = runX == 0 ? from.Y : YAt(near);
            var other = runX == 0 ? onto.Y : YAt(far);
            var firstRow = Math.Max(0, CeilDiv(Math.Min(one, other), PerTile * over) - 1);
            var lastRow = Math.Min(Height - 1, Math.Max(one, other) / (PerTile * over));
            for (var row = firstRow; row <= lastRow; row++)
            {
                long top = row * PerTile;
                if (AtEndAlone(from, runX, runY, left, top) || AtEndAlone(onto, -runX, -runY, left, top))
                    continue;
                if (costs[(int)((row * Width) + column)] == 0)
                    return false;
            }
        }
        return true;

        long YAt(long x) => ((long)from.Y * over) + ((runX > 0 ? x - from.X : from.X - x) * runY);
    }

    // `numerator / denominator` rounded up, the numerator at least 0 and the denominator above 0.
    private static long CeilDiv(long numerator, long denominator) => (numerator + denominator - 1) / denominator;

    // True when the line, its end `end` going on by (`runX`, `runY`), meets the tile whose first corner is (`left`,
    // `top`) at that end alone: the end on the tile's closed square, and the line leaving it at once.
    private static bool AtEndAlone(MapPoint end, long runX, long runY, long left, long top)
    {
        long right = left + PerTile,
            bottom = top + PerTile;
        var touched = end.X >= left && end.X <= right && end.Y >= top && end.Y <= bottom;
        var stays =
            (end.X != left || runX >= 0)
            && (end.X != right || runX <= 0)
            && (end.Y != top || runY >= 0)
            && (end.Y != bottom || runY <= 0);
        return touched && !stays;
    }

    /// <inheritdoc/>
    internal override void Edit(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        Check(left, top, width, height, costs, masks);
        _ = Ground.Numbers(objects, left, top, left + width - 1, top + height - 1); // checked as the Mosaic checks them
        var tiles = Width * Height;
        for (var kind = 0; kind < Kinds; kind++)
        {
            var changed = false;
            for (var row = 0; row < height; row++)
            {
                var given = costs.Slice((((kind * height) + row) * width), width);
                var held = _costs.AsSpan((kind * tiles) + ((top + row) * Width) + left, width);
                for (var column = 0; column < width; column++)
                {
                    var cost = masks.IsEmpty || masks[(row * width) + column] == 0 ? given[column] : (byte)0;
                    if (held[column] == cost)
                        continue;
                    held[column] = cost;
                    changed = true;
                }
            }
            if (!changed)
                continue; // the costs it has already: its grid is as right as a new one
            // The old grid goes first: the two would be the map's memory twice over, a search's state for each
            // search at once among it. No search runs meanwhile (PathSearches.Edit), and one that did would be
            // refused, the grid freed, never answered from a grid half made.
            _grids[kind].Dispose();
            _grids[kind] = new PathGrid(Width, Height, _costs.AsSpan(kind * tiles, tiles), Searches);
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        foreach (var grid in _grids)
            grid?.Dispose(); // null past the one whose making failed
    }

    private int Tile(MapPoint point) => ((point.Y / PerTile) * Width) + (point.X / PerTile);

    // Decision 433: a tile with a mask crossed by nothing, whole, for every kind of `costs`, `tiles` a kind.
    private static void Block(Span<byte> costs, int tiles, ReadOnlySpan<ulong> masks)
    {
        if (masks.IsEmpty)
            return;
        for (var first = 0; first < costs.Length; first += tiles)
        {
            for (var tile = 0; tile < tiles; tile++)
            {
                if (masks[tile] != 0)
                    costs[first + tile] = 0;
            }
        }
    }

    // A route's `count` tiles, the first the one it starts on, as the turns after it: each tile's centre, the
    // goal's tile the goal itself; the goal alone when both ends are on one tile. Returns how many were written.
    private int Points(ReadOnlySpan<int> tiles, int count, MapPoint goal, Span<MapPoint> points)
    {
        if (count == 0 || points.Length == 0)
            return 0;
        if (count == 1)
        {
            points[0] = goal;
            return 1;
        }
        var written = Math.Min(Math.Min(count, tiles.Length) - 1, points.Length);
        for (var i = 0; i < written; i++)
        {
            var tile = tiles[i + 1];
            points[i] =
                i + 2 == count
                    ? goal
                    : new MapPoint(
                        ((tile % Width) * PerTile) + (PerTile / 2),
                        ((tile / Width) * PerTile) + (PerTile / 2)
                    );
        }
        return written;
    }
}
