#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// What crossing each tile of the map costs one route kind, for a debug view of the costs (#111, decision 506): dev
/// builds only, absent from a release build, so a release presenter can't depend on it. A query's answer
/// (<see cref="SimSession.Costs"/>), the map's as it was when asked: each tile's cost, 0 where the kind can't cross it,
/// whole (a tile a footprint or its body's radius closes every sub-tile of, decisions 460 and 474) or under JPSW a tile
/// a footprint cuts (decision 433); the sub-tiles its body's radius closes on each tile; and the dearest any terrain
/// costs it. Asked again after the game edited its map.
/// </summary>
public sealed class MapCosts
{
    private readonly byte[] _costs;
    private readonly Dictionary<int, ulong> _closed = []; // looked up only

    /// <summary>
    /// The costs <paramref name="source"/>, the game's walk, gives the route kind at <paramref name="kind"/> on its map,
    /// <paramref name="width"/> by <paramref name="height"/> tiles: asked once, kept.
    /// </summary>
    internal MapCosts(IMapSource source, int width, int height, int kind)
    {
        (Width, Height, Kind) = (width, height, kind);
        _costs = new byte[width * height];
        var closed = new List<(int Tile, ulong Closed)>();
        Dearest = source.Costs(kind, _costs, closed);
        foreach (var (tile, mask) in closed)
            _closed[tile] = mask;
    }

    /// <summary>The map's tiles along x.</summary>
    public int Width { get; }

    /// <summary>The map's tiles along y.</summary>
    public int Height { get; }

    /// <summary>The route kind it's of, by its place.</summary>
    public int Kind { get; }

    /// <summary>The most crossing a tile of any terrain costs the kind, 0 when it crosses none.</summary>
    public int Dearest { get; }

    /// <summary>What crossing tile <c>(x, y)</c> costs the kind; 0 where it can't cross it whole.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int Cost(int x, int y) => _costs[Index(x, y)];

    /// <summary>
    /// The sub-tiles of tile <c>(x, y)</c> the kind's body's radius closes (decision 474), as a tile's mask has them,
    /// every one of a tile it closes whole, none its footprints block already; 0 for none.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Closed(int x, int y) => _closed.TryGetValue(Index(x, y), out var closed) ? closed : 0;

    private int Index(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        return (y * Width) + x;
    }
}
#endif
