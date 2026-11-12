namespace Loum.Core;

/// <summary>
/// JPSW behind a <see cref="Map"/> (decision 433): a <see cref="PathGrid"/> for each kind of movement, kept frozen
/// beside the Mosaic so the two are watched side by side on the same map and the same orders. It routes on the tile
/// grid as before: a point is floored to its tile, a route's turns are tiles' centres, and it's the cheapest there
/// is. It keeps no tables to hash, and its memory is sized to the map for each search at once. A grid never
/// changes, so an edit makes each kind it changes a new one from the whole map's costs, which it keeps a copy of
/// for that: slow and right (decision 433), what the map took to make for each kind an edit touches.
/// </summary>
internal sealed class GridMap : Map
{
    private readonly PathGrid[] _grids; // one a kind
    private readonly byte[] _costs; // the map's, a kind's tiles after another's: what an edit makes a grid anew from

    /// <summary>
    /// A grid for each of <paramref name="kinds"/> kinds from <paramref name="costs"/>, a kind's tiles after
    /// another's, each kind's row by row, <paramref name="searches"/> of each running at once: a sim's are made by
    /// <see cref="SystemSetup.Map"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, <paramref name="kinds"/> 1 to <see cref="Map.MaxKinds"/>, the costs aren't one a tile and kind, or <paramref name="searches"/> isn't 1 to <see cref="Map.MaxSearches"/>.</exception>
    internal GridMap(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches = 1)
        : base(width, height, kinds, searches)
    {
        Check(width, height, kinds, costs, searches);
        _grids = new PathGrid[kinds];
        _costs = costs.ToArray();
        var tiles = width * height;
        try
        {
            for (var kind = 0; kind < kinds; kind++)
                _grids[kind] = new PathGrid(width, height, costs.Slice(kind * tiles, tiles), searches);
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
        Check(kind, from, goal);
        Span<int> tiles = points.Length <= 64 ? stackalloc int[points.Length + 1] : new int[points.Length + 1];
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
    internal override void Edit(int left, int top, int width, int height, ReadOnlySpan<byte> costs)
    {
        Check(left, top, width, height, costs);
        var tiles = Width * Height;
        for (var kind = 0; kind < Kinds; kind++)
        {
            var changed = false;
            for (var row = 0; row < height; row++)
            {
                var given = costs.Slice((((kind * height) + row) * width), width);
                var held = _costs.AsSpan((kind * tiles) + ((top + row) * Width) + left, width);
                if (given.SequenceEqual(held))
                    continue;
                given.CopyTo(held);
                changed = true;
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
