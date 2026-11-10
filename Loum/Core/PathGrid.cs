using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// A grid of movement costs, and the cheapest routes on it (decisions 416 and 420): what a game's walk asks its next
/// waypoint of. A system makes one from its map's costs with <see cref="SystemSetup.PathGrid"/>, one per kind of
/// movement; the sim owns it and frees it when it's disposed. The grid is a copy and never changes: a map that
/// changes makes another. The search is JPSW, a kernel of <c>loum_native</c>, and allocates nothing.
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
/// Any thread may search, one search of a grid at a time: a second one waits. A refused call throws
/// <see cref="LoumNativeException"/>, as a search does once the grid is freed.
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

    private ulong _handle;

    /// <summary>A grid from <paramref name="costs"/>, one a tile, row by row: a sim's are made by <see cref="SystemSetup.PathGrid"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="MaxSide"/>, or the costs aren't one a tile.</exception>
    internal PathGrid(int width, int height, ReadOnlySpan<byte> costs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, MaxSide);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)width * height, nameof(costs));
        LoumNative.EnsureCompatible();
        Status.Check(Native.PathGridNew(width, height, costs, out _handle), "Making a path grid");
        Width = width;
        Height = height;
    }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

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
}
