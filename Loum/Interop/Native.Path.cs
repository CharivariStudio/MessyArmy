using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// <c>loum_path.h</c>: the cheapest route on a grid of movement costs (decision 420). Loum calls them through
/// <c>PathGrid</c>, in Loum.Core.
/// </summary>
internal static partial class Native
{
    /// <summary>
    /// A grid of <paramref name="width"/> by <paramref name="height"/> tiles from <paramref name="costs"/>, one a tile,
    /// row by row, <paramref name="searches"/> of which run at once.
    /// </summary>
    internal static LoumStatus PathGridNew(
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        int searches,
        out ulong grid
    ) => loum_path_grid_new(width, height, costs, costs.Length, searches, out grid);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_path_grid_new(
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        long length,
        int searches,
        out ulong grid
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_grid_free(ulong grid);

    /// <summary>The cheapest route from <paramref name="from"/> to <paramref name="goal"/>, as many of its tiles as <paramref name="tiles"/> holds.</summary>
    internal static LoumStatus PathRoute(
        ulong grid,
        int from,
        int goal,
        Span<int> tiles,
        out int count,
        out long cost
    ) => loum_path_route(grid, from, goal, tiles, tiles.Length, out count, out cost);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_path_route(
        ulong grid,
        int from,
        int goal,
        Span<int> tiles,
        int capacity,
        out int count,
        out long cost
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_path_next_waypoint(ulong grid, int from, int goal, out int next);
}
