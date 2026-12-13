#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Dev builds only: what crossing each tile of the map costs one route kind, for a debug view that shades the tiles by
/// their cost. It's absent from a release build, so a release presenter can't depend on it. Ask the session for it,
/// <see cref="SimSession.Costs"/>, and keep it: it's the map as it was when asked, so ask again when
/// <see cref="ClientMap.Edits"/> changed. It holds each tile's cost (<see cref="Cost"/>), the dearest any terrain
/// costs the kind (<see cref="Dearest"/>), to scale a shade by, and the parts of tiles the kind's body is too large to
/// reach (<see cref="Closed"/>).
/// </summary>
/// <remarks>
/// #111, decision 506: a query's answer. A tile the kind can't cross at all costs 0: one a footprint or its body's
/// radius closes every sub-tile of (decisions 460 and 474), or, under JPSW, one a footprint cuts (decision 433).
/// </remarks>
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

    /// <summary>The route kind it's of, by its place in <see cref="ClientMap.RouteKinds"/>.</summary>
    public int Kind { get; }

    /// <summary>The most crossing a tile of any terrain costs the kind; 0 when it crosses none.</summary>
    public int Dearest { get; }

    /// <summary>
    /// What crossing a tile costs the kind; 0 where it can't cross the tile at all: a terrain it doesn't cross, a tile
    /// the objects standing on it, or the kind's body, leave no way through, and under the JPSW search any tile an
    /// object's footprint cuts.
    /// </summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int Cost(int x, int y) => _costs[Index(x, y)];

    /// <summary>
    /// The sub-tiles of a tile the kind's body is too large to reach, near what it can't cross, as
    /// <see cref="ClientMap.Mask(int, int)"/> has a tile's sub-tiles: every one of a tile it can't reach at all, and
    /// none that objects' footprints block already.
    /// </summary>
    /// <remarks>Decision 474: a body's radius closes the sub-tiles near what its kind can't cross.</remarks>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <returns>The mask; 0 when the body closes none of the tile.</returns>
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
