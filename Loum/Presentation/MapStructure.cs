#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// A portal of a map's routes (decision 427): the step a route crosses between two pieces, by its two leaves' centres
/// in milli-tiles, a tile's or, on a tile cut into sub-tiles (m5b), a sub-tile's, floored to the milli-tile.
/// </summary>
/// <param name="FromX">The lower leaf's centre, along x.</param>
/// <param name="FromY">The lower leaf's centre, along y.</param>
/// <param name="ToX">The higher leaf's centre, along x.</param>
/// <param name="ToY">The higher leaf's centre, along y.</param>
public readonly record struct MapPortal(int FromX, int FromY, int ToX, int ToY);

/// <summary>
/// The structure of a map's routes for one kind of movement, for a debug view (decision 434): dev builds only, absent
/// from a release build, so a release presenter can't depend on it. Under the Mosaic, each tile's piece and what
/// its region costs to cross, each sub-tile's on a tile a footprint cuts into them (m5b, decision 445), the storage
/// tiles that cut the regions into pieces, and the portals between pieces; under JPSW (decision 433) there's none of
/// it, <see cref="Pieced"/> false, and a view draws the tile grid alone.
/// Read from the session (<see cref="SimSession.Structure"/>), and again after the game edited its map (decision
/// 432): it's the map's as it was when read.
/// </summary>
public sealed class MapStructure
{
    private readonly int[] _pieces;
    private readonly byte[] _costs;
    private readonly Dictionary<int, int> _cut = []; // each cut tile's first leaf in `_leafPieces`, by its place
    private readonly int[] _leafPieces = [];
    private readonly byte[] _leafCosts = [];
    private readonly (int X, int Y)[] _insides;

    internal MapStructure(Map map, int kind)
    {
        Width = map.Width;
        Height = map.Height;
        Kind = kind;
        SubTiles = map.Ground.SubTiles;
        _pieces = new int[Width * Height];
        _costs = new byte[_pieces.Length];
        Array.Fill(_pieces, -1);
        if (map is MosaicMap mosaic)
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
            (_leafPieces, _leafCosts) = Cut(mosaic, kind);
        }
        else
        {
            Portals = [];
        }
        _insides = Insides();
    }

    // Each cut tile's leaves' pieces and costs, its sub-tiles' row by row, the tiles' row by row, each tile's first in
    // `_cut`.
    private (int[] Pieces, byte[] Costs) Cut(MosaicMap mosaic, int kind)
    {
        var masks = mosaic.Standing().Masks;
        var leaves = SubTiles * SubTiles;
        var count = masks.AsValueEnumerable().Count(static mask => mask != 0);
        var pieces = new int[count * leaves];
        var costs = new byte[pieces.Length];
        var next = 0;
        for (var tile = 0; tile < masks.Length; tile++)
        {
            if (masks[tile] == 0)
                continue;
            _ = mosaic.LeafPieces(
                kind,
                tile % Width,
                tile / Width,
                pieces.AsSpan(next, leaves),
                costs.AsSpan(next, leaves)
            );
            _cut[tile] = next;
            next += leaves;
        }
        return (pieces, costs);
    }

    // A point inside each piece, its first leaf's centre in milli-tiles: tile by tile row by row, a cut tile's
    // sub-tiles in turn. Where a unit's reach of the piece is asked.
    private (int X, int Y)[] Insides()
    {
        var count = 0;
        foreach (var piece in _pieces)
            count = Math.Max(count, piece + 1);
        foreach (var piece in _leafPieces)
            count = Math.Max(count, piece + 1);
        var insides = new (int X, int Y)[count];
        var found = new bool[count];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var sub = 0; sub < Leaves(x, y); sub++)
                {
                    var piece = LeafPiece(x, y, sub);
                    if (piece < 0 || found[piece])
                        continue;
                    found[piece] = true;
                    insides[piece] = LeafCentre(x, y, sub);
                }
            }
        }
        return insides;
    }

    /// <summary>True under the Mosaic: the map is cut into pieces. False under JPSW, which has the tile grid alone.</summary>
    public bool Pieced { get; }

    /// <summary>Tiles a row.</summary>
    public int Width { get; }

    /// <summary>Rows.</summary>
    public int Height { get; }

    /// <summary>The kind of movement it's of, by its place among the map's.</summary>
    public int Kind { get; }

    /// <summary>Sub-tiles a side of a tile a footprint cuts (decision 445).</summary>
    public int SubTiles { get; }

    /// <summary>Tiles a side of a storage tile: what cuts a region into pieces.</summary>
    public static int StorageSide => Mosaic.StorageSide;

    /// <summary>
    /// Tiles each way round a goal of the box a short route is searched in (decisions 436 and 447): a route whose
    /// start is in it may be that search's.
    /// </summary>
    public static int BoxHalf => Mosaic.BoxHalf;

    /// <summary>How many pieces there are: a piece is named by its number, from 0.</summary>
    public int PieceCount => _insides.Length;

    /// <summary>The portals, each the step between two pieces.</summary>
    public IReadOnlyList<MapPortal> Portals { get; }

    /// <summary>
    /// The piece of tile <c>(x, y)</c>; -1 for a tile the kind doesn't cross, for a tile off the map, and under JPSW.
    /// A cut tile's is its first crossed sub-tile's, -1 when it has none: <see cref="LeafPiece"/> gives each one's.
    /// </summary>
    public int Piece(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : _pieces[(y * Width) + x];

    /// <summary>
    /// What the region of tile <c>(x, y)</c> costs the kind to cross; 0 for a tile it doesn't cross, and under JPSW. A
    /// cut tile's is its first crossed sub-tile's, as <see cref="Piece"/>.
    /// </summary>
    public int Cost(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? 0 : _costs[(y * Width) + x];

    /// <summary>
    /// How many leaves tile <c>(x, y)</c> is (m5b): <see cref="SubTiles"/> squared where a footprint cuts it under the
    /// Mosaic, else 1, the tile itself; 0 off the map.
    /// </summary>
    public int Leaves(int x, int y) =>
        x < 0 || y < 0 || x >= Width || y >= Height ? 0
        : _cut.ContainsKey((y * Width) + x) ? SubTiles * SubTiles
        : 1;

    /// <summary>
    /// The piece of leaf <paramref name="sub"/> of tile <c>(x, y)</c>, its place among the tile's leaves row by row
    /// (<see cref="Leaves"/>): a sub-tile's on a cut tile, -1 where its footprint blocks it; the tile's
    /// (<see cref="Piece"/>) for leaf 0 of a whole one; -1 for no such leaf.
    /// </summary>
    public int LeafPiece(int x, int y, int sub) =>
        Leaf(x, y, sub) is var (cut, at) ? (cut ? _leafPieces[at] : _pieces[at]) : -1;

    /// <summary>What the region of that leaf costs the kind to cross, as <see cref="LeafPiece"/> gives its piece; 0 for none.</summary>
    public int LeafCost(int x, int y, int sub) =>
        Leaf(x, y, sub) is var (cut, at) ? (cut ? _leafCosts[at] : _costs[at]) : 0;

    /// <summary>The piece of the leaf the point (<paramref name="x"/>, <paramref name="y"/>), milli-tiles, lies on, as <see cref="LeafPiece"/>.</summary>
    public int PieceAt(int x, int y)
    {
        if (x < 0 || y < 0)
            return -1;
        var (tileX, tileY) = (x / Map.PerTile, y / Map.PerTile);
        return LeafPiece(tileX, tileY, Leaves(tileX, tileY) == 1 ? 0 : SubAt(x, y));
    }

    /// <summary>
    /// The leaf the point (<paramref name="x"/>, <paramref name="y"/>), milli-tiles, lies on, named as the Mosaic
    /// names one: its tile's place row by row times <see cref="MosaicMap.LeavesPerTile"/>, and its sub-tile's place in
    /// it, 0 for a whole tile; -1 off the map.
    /// </summary>
    internal long LeafAt(int x, int y)
    {
        if (x < 0 || y < 0)
            return -1;
        var (tileX, tileY) = (x / Map.PerTile, y / Map.PerTile);
        var leaves = Leaves(tileX, tileY);
        if (leaves == 0)
            return -1;
        var named = (((long)tileY * Width) + tileX) * Mosaic.LeavesPerTile;
        return leaves > 1 ? named + SubAt(x, y) : named;
    }

    /// <summary>A point inside <paramref name="piece"/>, in milli-tiles: its first leaf's centre.</summary>
    internal (int X, int Y) Inside(int piece) => _insides[piece];

    // Where leaf `sub` of tile (x, y) is kept: true and its place in `_leafPieces` on a cut tile, false and the tile's
    // own place on a whole one; none for no such leaf.
    private (bool Cut, int At)? Leaf(int x, int y, int sub)
    {
        var leaves = Leaves(x, y);
        if (sub < 0 || sub >= leaves)
            return null;
        var tile = (y * Width) + x;
        return leaves == 1 ? (false, tile) : (true, _cut[tile] + sub);
    }

    // The place in its tile of the sub-tile the point (x, y), milli-tiles, lies on.
    private int SubAt(int x, int y)
    {
        var side = Map.PerTile / SubTiles;
        return ((y % Map.PerTile / side) * SubTiles) + (x % Map.PerTile / side);
    }

    // The centre of leaf `sub` of tile (x, y), in milli-tiles, a sub-tile's floored.
    private (int X, int Y) LeafCentre(int x, int y, int sub)
    {
        if (Leaves(x, y) == 1)
            return ((x * Map.PerTile) + (Map.PerTile / 2), (y * Map.PerTile) + (Map.PerTile / 2));
        var side = Map.PerTile / SubTiles;
        return (
            (x * Map.PerTile) + (sub % SubTiles * side) + (side / 2),
            (y * Map.PerTile) + (sub / SubTiles * side) + (side / 2)
        );
    }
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
