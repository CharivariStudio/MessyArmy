using Loum.Core;

namespace Loum.TestSupport;

/// <summary>
/// The reference a <see cref="PathGrid"/>'s routes are checked against (decision 420): a plain weighted A* on the same
/// costs, written apart from the kernel and as simply as it can be, every step taken one tile at a time. For tests
/// only: it allocates, and it's slow.
/// </summary>
/// <remarks>
/// The cost model is <c>loum_path.h</c>'s: a straight step costs its two tiles' costs added, times
/// <see cref="PathGrid.Straight"/>; a diagonal step its four tiles' costs added, times <see cref="PathGrid.Diagonal"/>,
/// and needs the two tiles beside it crossed too; a tile costing 0 isn't crossed.
/// </remarks>
public sealed class PathReference
{
    // The eight steps, as (x, y) offsets: the four straight ones first.
    private static readonly (int X, int Y)[] Steps =
    [
        (0, -1),
        (0, 1),
        (1, 0),
        (-1, 0),
        (1, -1),
        (-1, -1),
        (1, 1),
        (-1, 1),
    ];

    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _costs;
    private readonly int _least;
    private readonly long[] _reached;
    private readonly int[] _search; // the search each tile's `_reached` is of
    private readonly PriorityQueue<int, long> _open = new();
    private int _current;

    /// <summary>A reference for the grid a <see cref="PathGrid"/> is made from: the same sides, the same costs, row by row.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is under 1, or the costs aren't one a tile.</exception>
    public PathReference(int width, int height, ReadOnlySpan<byte> costs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height, nameof(costs));
        _width = width;
        _height = height;
        _costs = costs.ToArray();
        _least = int.MaxValue;
        foreach (var cost in _costs)
        {
            if (cost != 0)
                _least = Math.Min(_least, cost);
        }
        _reached = new long[_costs.Length];
        _search = new int[_costs.Length];
    }

    /// <summary>What crossing tile <c>(x, y)</c> costs; 0 for one nothing crosses, or off the grid.</summary>
    public int At(int x, int y) => x < 0 || y < 0 || x >= _width || y >= _height ? 0 : _costs[(y * _width) + x];

    /// <summary>
    /// What one step costs, from tile <c>(x, y)</c> by <c>(dx, dy)</c>, each -1, 0 or 1; 0 when it can't be made: an end
    /// nothing crosses, or a diagonal past a tile nothing crosses.
    /// </summary>
    public long StepCost(int x, int y, int dx, int dy)
    {
        int here = At(x, y),
            there = At(x + dx, y + dy);
        if (here == 0 || there == 0)
            return 0;
        if (dx == 0 || dy == 0)
            return (long)(here + there) * PathGrid.Straight;
        int beside = At(x + dx, y),
            above = At(x, y + dy);
        return beside == 0 || above == 0 ? 0 : (long)(here + there + beside + above) * PathGrid.Diagonal;
    }

    /// <summary>What the cheapest route from tile <paramref name="from"/> to tile <paramref name="goal"/> costs, each a place row by row; -1 when there's none.</summary>
    public long Cost(int from, int goal)
    {
        if (_costs[from] == 0 || _costs[goal] == 0)
            return -1;
        _current++;
        _open.Clear();
        _reached[from] = 0;
        _search[from] = _current;
        _open.Enqueue(from, LeastLeft(from, goal));
        while (_open.TryDequeue(out var tile, out var estimate))
        {
            var reached = _reached[tile];
            if (estimate != reached + LeastLeft(tile, goal))
                continue; // an older, dearer way to it: the cheaper one was taken out already
            if (tile == goal)
                return reached;
            int x = tile % _width,
                y = tile / _width;
            foreach (var (dx, dy) in Steps)
            {
                var step = StepCost(x, y, dx, dy);
                if (step == 0)
                    continue;
                var next = ((y + dy) * _width) + x + dx;
                if (_search[next] == _current && _reached[next] <= reached + step)
                    continue;
                _search[next] = _current;
                _reached[next] = reached + step;
                _open.Enqueue(next, reached + step + LeastLeft(next, goal));
            }
        }
        return -1;
    }

    /// <summary>
    /// What walking <paramref name="route"/> costs, each tile a straight walk from the one before, along a row, a
    /// column or a diagonal, step by step; -1 when a leg isn't straight, or a step of it can't be made.
    /// </summary>
    public long WalkCost(ReadOnlySpan<int> route)
    {
        var total = 0L;
        for (var i = 1; i < route.Length; i++)
        {
            int x = route[i - 1] % _width,
                y = route[i - 1] / _width,
                toX = route[i] % _width,
                toY = route[i] / _width;
            int dx = Math.Sign(toX - x),
                dy = Math.Sign(toY - y);
            if (toX != x && toY != y && Math.Abs(toX - x) != Math.Abs(toY - y))
                return -1;
            if (toX == x && toY == y)
                return -1; // a leg of no length: the route names a tile twice
            while (x != toX || y != toY)
            {
                var step = StepCost(x, y, dx, dy);
                if (step == 0)
                    return -1;
                total += step;
                x += dx;
                y += dy;
            }
        }
        return total;
    }

    // The least the rest can cost: as if every tile to the goal cost the grid's least.
    private long LeastLeft(int tile, int goal)
    {
        long dx = Math.Abs((tile % _width) - (goal % _width)),
            dy = Math.Abs((tile / _width) - (goal / _width));
        var diagonal = Math.Min(dx, dy);
        return _least * ((diagonal * 4 * PathGrid.Diagonal) + ((Math.Max(dx, dy) - diagonal) * 2 * PathGrid.Straight));
    }
}
