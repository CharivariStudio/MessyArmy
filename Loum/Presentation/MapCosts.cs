#if LOUM_NAMES
namespace Loum.Presentation;

/// <summary>
/// Dev builds only: what crossing each tile of the map costs one route kind, as a debug view keeps it to shade the
/// tiles by their cost. Make one and keep it; fill it with <see cref="Read"/> from the answer to <see cref="CostsOf"/>,
/// which lasts a frame, and read it in every frame after until the next answer comes. It holds each tile's cost
/// (<see cref="Cost"/>), the dearest of them (<see cref="Dearest"/>), to scale a shade by, and the parts of tiles the
/// kind's body is too large to reach (<see cref="Closed"/>).
/// </summary>
/// <remarks>
/// #111, kept by the view since decision 517 made it a query's answer (#381). Its arrays grow to the largest map read
/// and are kept, so reading it again allocates nothing.
/// </remarks>
/// <example>
/// Filled from the answer once it's ready:
/// <code source="Docs/Presenter/Snippets/Queries/CostsOf.cs" region="Ask" lang="csharp"/>
/// </example>
public sealed class MapCosts
{
    private byte[] _costs = [];
    private ulong[] _closed = [];

    /// <summary>Dev builds only: empty costs, of no tile, for <see cref="Read"/> to fill.</summary>
    public MapCosts() { }

    /// <summary>The map's tiles along x.</summary>
    public int Width { get; private set; }

    /// <summary>The map's tiles along y.</summary>
    public int Height { get; private set; }

    /// <summary>The most crossing a tile of the map costs the kind; 0 when it crosses none.</summary>
    public int Dearest { get; private set; }

    /// <summary>
    /// Fills it from the answer to <see cref="CostsOf"/>, replacing what it held: every tile the answer doesn't give
    /// costs 0, no tile the kind crosses. A view calls it in the frame the answer is ready, then keeps it: the answer
    /// lasts that frame only.
    /// </summary>
    /// <remarks>Decision 517: a query's answer is the session's, valid until its next step.</remarks>
    /// <param name="width">The map's tiles along x: the session's <see cref="MapFacts.Width"/>.</param>
    /// <param name="height">The map's tiles along y: <see cref="MapFacts.Height"/>.</param>
    /// <param name="tiles">The answer to <see cref="CostsOf"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A size is negative, or a tile of the answer is off the map: the answer isn't of a map of that size.
    /// </exception>
    public void Read(int width, int height, QueryAnswer<TileCost> tiles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        foreach (var tile in tiles) // every tile checked first: a refused answer leaves what it held
        {
            ArgumentOutOfRangeException.ThrowIfNegative(tile.X, nameof(tiles));
            ArgumentOutOfRangeException.ThrowIfNegative(tile.Y, nameof(tiles));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile.X, width, nameof(tiles));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile.Y, height, nameof(tiles));
        }
        (Width, Height, Dearest) = (width, height, 0);
        var count = width * height;
        if (_costs.Length < count)
            (_costs, _closed) = (new byte[count], new ulong[count]);
        _costs.AsSpan(0, count).Clear();
        _closed.AsSpan(0, count).Clear();
        foreach (var tile in tiles)
        {
            var at = (tile.Y * width) + tile.X;
            (_costs[at], _closed[at]) = ((byte)tile.Cost, tile.Closed);
            Dearest = Math.Max(Dearest, tile.Cost);
        }
    }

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
    /// The sub-tiles of a tile the kind's body is too large to reach, near what it can't cross, as a footprint's masks
    /// hold a tile's sub-tiles (<see cref="MapFacts.Footprint"/>): every one of a tile it can't reach at all, and none
    /// that objects' footprints block already.
    /// </summary>
    /// <remarks>Decision 474: a body's radius closes the sub-tiles near what its kind can't cross.</remarks>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <returns>The mask; 0 when the body closes none of the tile.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Closed(int x, int y) => _closed[Index(x, y)];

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
