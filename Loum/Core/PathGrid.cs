using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// A grid of movement costs, and the cheapest routes on it (decisions 416 and 420): what a game's walk asks its next
/// waypoint of. Since decision 433 it's kept frozen behind <see cref="GridMap"/>, one per kind of movement, what
/// <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/> makes for <see cref="Search.Jpsw"/>: the sim owns it and frees it when it's
/// disposed. The grid is a copy and never changes: a map that changes makes another. The search is JPSW, a kernel
/// of <c>loum_native</c>, and allocates nothing.
/// </summary>
/// <remarks>
/// <para>
/// A tile is named by its place row by row, <c>y × Width + x</c>, as in the costs the grid is made from. A unit steps
/// to any of a tile's eight neighbours, never onto a tile nothing crosses, and never diagonally past one. A straight
/// step costs its two tiles' costs added, times <see cref="Straight"/>; a diagonal step its four tiles' costs added,
/// the two it joins and the two beside it, times <see cref="Diagonal"/>: the tiles' average, times 1.414 for a
/// diagonal. Whole numbers only, so the same grid gives the same route on every build and machine, and among routes
/// costing the same, always the same one, whatever was searched before.
/// </para>
/// <para>
/// Any thread may search, <see cref="Searches"/> of them at once (decision 415), each on a state of its own that
/// changes nothing it finds: one more waits for one to end. A refused call throws <see cref="LoumNativeException"/>,
/// as a search does once the grid is freed.
/// </para>
/// </remarks>
public sealed class PathGrid : IDisposable
{
    /// <summary>The most tiles a grid has a side.</summary>
    public const int MaxSide = Native.PathMaxSide;

    /// <summary>The most a tile costs to cross; 0 is a tile nothing crosses.</summary>
    public const int MaxCost = Native.PathMaxCost;

    /// <summary>What a straight step's two costs, added, are multiplied by.</summary>
    public const int Straight = Native.PathStraight;

    /// <summary>What a diagonal step's four costs, added, are multiplied by.</summary>
    public const int Diagonal = Native.PathDiagonal;

    /// <summary>No tile: what <see cref="NextWaypoint"/> returns when there's no route.</summary>
    public const int NoTile = Native.PathNoTile;

    /// <summary>The most searches of one grid that run at once.</summary>
    internal const int MaxSearches = Native.PathMaxSearches;

    private readonly int[] _areas; // each tile's area, from 1: the tiles a route leads between; 0 where nothing crosses
    private ulong _handle;

    /// <summary>
    /// A grid from <paramref name="costs"/>, one a tile, row by row, <paramref name="searches"/> of which run at once:
    /// a sim's are made by <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, MapGround, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject}, Search)"/>, behind a <see cref="GridMap"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="MaxSide"/>, the costs aren't one a tile, or <paramref name="searches"/> isn't 1 to <see cref="MaxSearches"/>.</exception>
    internal PathGrid(int width, int height, ReadOnlySpan<byte> costs, int searches = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height, nameof(costs));
        ArgumentOutOfRangeException.ThrowIfLessThan(searches, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(searches, MaxSearches);
        LoumNative.EnsureCompatible();
        _areas = Areas(width, height, costs);
        Status.Check(Native.PathGridNew(width, height, costs, searches, out _handle), "Making a path grid");
        Width = width;
        Height = height;
        Searches = searches;
    }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>How many searches of the grid run at once (decision 415): the sim's thread's and its path workers'.</summary>
    internal int Searches { get; }

    /// <summary>
    /// True when a route leads from tile <paramref name="from"/> to tile <paramref name="goal"/>: what a search would
    /// find, known without one, so an order is refused the tick it runs (decision 374) though its route comes later
    /// (decision 415). Worked out once, when the grid is made: two tiles are joined when straight steps lead from one
    /// to the other, a diagonal step needing the two tiles beside it crossed too, so it joins no more than they do.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A tile isn't of the grid.</exception>
    public bool Reaches(int from, int goal)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _areas.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(goal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(goal, _areas.Length);
        return _areas[from] != 0 && _areas[from] == _areas[goal];
    }

    /// <summary>
    /// Where a unit on tile <paramref name="from"/> walks straight to next, on the cheapest route to tile
    /// <paramref name="goal"/> (decision 416): a tile on the same row, column or diagonal, every tile between crossed;
    /// <paramref name="goal"/> itself on the last leg, or when it's already there; <see cref="NoTile"/> when there's no
    /// route, a tile nothing crosses at either end among the reasons. A pure function of the grid and the two tiles:
    /// a unit that asks again where it arrives walks a route costing what the first answer's did.
    /// </summary>
    /// <exception cref="LoumNativeException">A tile isn't of the grid, or the grid is freed.</exception>
    public int NextWaypoint(int from, int goal)
    {
        Status.Check(Native.loum_path_next_waypoint(_handle, from, goal, out var next), "Asking a path grid the way");
        return next;
    }

    /// <summary>
    /// The next turns of the cheapest route from tile <paramref name="from"/> to tile <paramref name="goal"/>, as many
    /// as <paramref name="turns"/> holds (decision 420's note on string pulling): the tiles <see cref="Route"/> gives
    /// after <paramref name="from"/>, each a straight walk from the one before, <paramref name="goal"/> the last when
    /// it fits. Returns how many the route has in all, which may be more than were written; 0 when
    /// <paramref name="from"/> is <paramref name="goal"/>; <see cref="NoTile"/> when there's no route. A pure function
    /// of the grid and the two tiles, as <see cref="NextWaypoint"/> is: its first turn.
    /// </summary>
    /// <exception cref="LoumNativeException">A tile isn't of the grid, or the grid is freed.</exception>
    public int NextTurns(int from, int goal, Span<int> turns)
    {
        Span<int> tiles = turns.Length < 64 ? stackalloc int[turns.Length + 1] : new int[turns.Length + 1];
        var count = Route(from, goal, tiles, out _);
        if (count == 0)
            return NoTile;
        tiles.Slice(1, Math.Min(count, tiles.Length) - 1).CopyTo(turns);
        return count - 1;
    }

    /// <summary>
    /// The cheapest route from tile <paramref name="from"/> to tile <paramref name="goal"/>, by its jump points, the
    /// tiles the search stopped at, and where it turns between two: each tile a straight walk from the one before,
    /// both ends among them, two legs sometimes running on in one line. Returns how many tiles that is, 0 when
    /// there's no route, 1 when <paramref name="from"/> is <paramref name="goal"/>; <paramref name="tiles"/> takes
    /// the first of them, as many as it holds, so a caller that wants them all asks again with that much room.
    /// </summary>
    /// <param name="cost">What the route costs; 0 when there's none.</param>
    /// <exception cref="LoumNativeException">A tile isn't of the grid, or the grid is freed.</exception>
    public int Route(int from, int goal, Span<int> tiles, out long cost)
    {
        Status.Check(Native.PathRoute(_handle, from, goal, tiles, out var count, out cost), "Searching a path grid");
        return count;
    }

    /// <summary>Frees the grid, once: its sim's call when it's disposed. A search after it is refused.</summary>
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            Status.Check(Native.loum_path_grid_free(handle), "Freeing a path grid");
    }

    // Each tile's area: the tiles straight steps lead between, numbered from 1 in the order their first tile comes row
    // by row, 0 for a tile nothing crosses. A flood from each tile not yet reached, its tiles to visit kept in a list
    // of our own: a map's largest area would overflow the call stack.
    private static int[] Areas(int width, int height, ReadOnlySpan<byte> costs)
    {
        var areas = new int[costs.Length];
        var open = new int[costs.Length]; // a tile is put there once, when it's given its area
        var area = 0;
        for (var first = 0; first < areas.Length; first++)
        {
            if (costs[first] == 0 || areas[first] != 0)
                continue;
            area++;
            areas[first] = area;
            open[0] = first;
            for (var count = 1; count > 0; )
            {
                var tile = open[--count];
                var x = tile % width;
                if (x > 0)
                    Join(tile - 1, area, costs, areas, open, ref count);
                if (x < width - 1)
                    Join(tile + 1, area, costs, areas, open, ref count);
                if (tile >= width)
                    Join(tile - width, area, costs, areas, open, ref count);
                if (tile < areas.Length - width)
                    Join(tile + width, area, costs, areas, open, ref count);
            }
        }
        return areas;
    }

    // `tile` given `area` and put among those to visit, when something crosses it and no area has it yet.
    private static void Join(int tile, int area, ReadOnlySpan<byte> costs, int[] areas, int[] open, ref int count)
    {
        if (costs[tile] == 0 || areas[tile] != 0)
            return;
        areas[tile] = area;
        open[count++] = tile;
    }
}
