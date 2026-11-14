#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>A portal of a map's routes (decision 427): the step a route crosses between two pieces, by its two tiles' centres in milli-tiles.</summary>
/// <param name="FromX">The lower tile's centre, along x.</param>
/// <param name="FromY">The lower tile's centre, along y.</param>
/// <param name="ToX">The higher tile's centre, along x.</param>
/// <param name="ToY">The higher tile's centre, along y.</param>
public readonly record struct MapPortal(int FromX, int FromY, int ToX, int ToY);

/// <summary>
/// The structure of a map's routes for one kind of movement, for a debug view (decision 434): dev builds only, absent
/// from a release build, so a release presenter can't depend on it. Under the Mosaic, each tile's piece and what
/// its region costs to cross, the storage tiles that cut the regions into pieces, and the portals between pieces;
/// under JPSW (decision 433) there's none of it, <see cref="Pieced"/> false, and a view draws the tile grid alone.
/// Read from the session (<see cref="SimSession.Structure"/>), and again after the game edited its map (decision
/// 432): it's the map's as it was when read.
/// </summary>
public sealed class MapStructure
{
    private readonly int[] _pieces;
    private readonly byte[] _costs;
    private readonly int[] _firsts;

    internal MapStructure(Map map, int kind)
    {
        Width = map.Width;
        Height = map.Height;
        Kind = kind;
        _pieces = new int[Width * Height];
        _costs = new byte[_pieces.Length];
        Array.Fill(_pieces, -1);
        if (map is Mosaic mosaic)
        {
            Pieced = true;
            mosaic.Pieces(kind, _pieces, _costs);
            Portals =
            [
                .. mosaic
                    .Portals(kind)
                    .AsValueEnumerable()
                    .Select(static portal => new MapPortal(portal.From.X, portal.From.Y, portal.To.X, portal.To.Y)),
            ];
        }
        else
        {
            Portals = [];
        }
        // Each piece's first tile, row by row: where a unit's reach of the piece is asked.
        var count = 0;
        foreach (var piece in _pieces)
            count = Math.Max(count, piece + 1);
        _firsts = new int[count];
        Array.Fill(_firsts, -1);
        for (var tile = 0; tile < _pieces.Length; tile++)
        {
            if (_pieces[tile] >= 0 && _firsts[_pieces[tile]] < 0)
                _firsts[_pieces[tile]] = tile;
        }
    }

    /// <summary>True under the Mosaic: the map is cut into pieces. False under JPSW, which has the tile grid alone.</summary>
    public bool Pieced { get; }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>The kind of movement it's of, by its place among the map's.</summary>
    public int Kind { get; }

    /// <summary>Tiles a side of a storage tile: what cuts a region into pieces.</summary>
    public static int StorageSide => Mosaic.StorageSide;

    /// <summary>
    /// Tiles each way round a goal of the box a short route is searched in (decisions 436 and 447): a route whose
    /// start is in it may be that search's.
    /// </summary>
    public static int BoxHalf => Mosaic.BoxHalf;

    /// <summary>How many pieces there are: a piece is named by its number, from 0.</summary>
    public int PieceCount => _firsts.Length;

    /// <summary>The portals, each the step between two pieces.</summary>
    public IReadOnlyList<MapPortal> Portals { get; }

    /// <summary>The piece of tile <c>(x, y)</c>; -1 for a tile the kind doesn't cross, for a tile off the map, and under JPSW.</summary>
    public int Piece(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : _pieces[(y * Width) + x];

    /// <summary>What the region of tile <c>(x, y)</c> costs the kind to cross; 0 for a tile it doesn't cross, and under JPSW.</summary>
    public int Cost(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? 0 : _costs[(y * Width) + x];

    /// <summary>The first tile of <paramref name="piece"/>, row by row, as its place <c>y × Width + x</c>.</summary>
    internal int First(int piece) => _firsts[piece];
}

/// <summary>
/// A unit's route through a map's structure, for a debug view (decision 434): dev builds only. Filled by
/// <see cref="SimSession.Chain"/>, and used again for the next unit.
/// </summary>
public sealed class MapChain
{
    /// <summary>
    /// The route's turns, in milli-tiles: where the unit stands first, then its next waypoint, then each turn of the
    /// route from there to its goal, every leg (<c>Map.Route</c>), the goal last. Where it stands alone for a unit
    /// standing still.
    /// </summary>
    public List<(int X, int Y)> Points { get; } = [];

    /// <summary>
    /// The portals the route crosses, in order: each the place in <see cref="Points"/> of a portal's far side, the
    /// point before it its near side. The points before the first are the leg the unit walks now.
    /// </summary>
    public List<int> Crossings { get; } = [];

    /// <summary>Whether the unit reaches each piece, by the piece's number: none under JPSW.</summary>
    public List<bool> Reached { get; } = [];

    /// <summary>
    /// The box the route from its next waypoint was searched in (decisions 436 and 447), when it's that search's and
    /// not the portals': then <see cref="Crossings"/> has none past the next waypoint, the route crossing no portal,
    /// and the leg walked now one only when it's a portal's step. Null otherwise, for a unit whose next waypoint is
    /// its goal, and for a structure of another kind or of no pieces.
    /// </summary>
    public MapBox? Box { get; internal set; }

    /// <summary>Empties it: no point, no portal crossed, no piece and no box.</summary>
    public void Clear()
    {
        Points.Clear();
        Crossings.Clear();
        Reached.Clear();
        Box = null;
    }
}

/// <summary>A box of a map's tiles: its first and last column and row, both in.</summary>
/// <param name="Left">Its first column.</param>
/// <param name="Top">Its first row.</param>
/// <param name="Right">Its last column.</param>
/// <param name="Bottom">Its last row.</param>
public readonly record struct MapBox(int Left, int Top, int Right, int Bottom);
#endif
