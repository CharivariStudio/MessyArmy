#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Dev builds only: a portal of the map's routes, <see cref="MapStructure.Portals"/>: the step a route takes from one
/// piece to the next, by the centres of the two leaves on either side, in milli-tiles. A leaf is a tile, or a sub-tile
/// of a tile an object's footprint cuts, its centre floored to the milli-tile.
/// </summary>
/// <remarks>Decision 427; sub-tiles, m5b. The from side is the lower leaf of the two, the to side the higher.</remarks>
/// <param name="FromX">The centre of the leaf on one side, along x.</param>
/// <param name="FromY">The centre of the leaf on one side, along y.</param>
/// <param name="ToX">The centre of the leaf on the other side, along x.</param>
/// <param name="ToY">The centre of the leaf on the other side, along y.</param>
public readonly record struct MapPortal(int FromX, int FromY, int ToX, int ToY);

/// <summary>
/// Dev builds only: how the map is cut up for route searches, for one route kind, for a debug view that draws it. It's
/// absent from a release build, so a release presenter can't depend on it. Under the default search, the Mosaic, the
/// map is cut into pieces, each a stretch of tiles of one cost within a square of <see cref="StorageSide"/> tiles a
/// side, and a route goes from piece to piece through portals: this gives each tile's piece and cost, each sub-tile's
/// on a tile an object's footprint cuts, and the portals. Under the JPSW search there's none of it:
/// <see cref="Pieced"/> is false, and a view draws the tile grid alone. Ask the session for it,
/// <see cref="SimSession.Structure"/>, and keep it: it's the map as it was when asked, so ask again when
/// <see cref="ClientMap.Edits"/> changed.
/// </summary>
/// <remarks>
/// Decision 434; JPSW, decision 433; sub-tiles, m5b and decision 445; a map edited in play, decision 432. The squares
/// of <see cref="StorageSide"/> tiles are the Mosaic's storage tiles, which cut its regions of one cost into pieces.
/// </remarks>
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
    private (int[] Pieces, byte[] Costs) Cut(Mosaic mosaic, int kind)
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

    /// <summary>
    /// True under the Mosaic, the default search: the map is cut into pieces. False under the JPSW search, which has
    /// the tile grid alone: then no tile has a piece, and there's no portal.
    /// </summary>
    public bool Pieced { get; }

    /// <summary>The map's tiles along x.</summary>
    public int Width { get; }

    /// <summary>The map's tiles along y.</summary>
    public int Height { get; }

    /// <summary>The route kind it's of, by its place in <see cref="ClientMap.RouteKinds"/>.</summary>
    public int Kind { get; }

    /// <summary>How many sub-tiles a side a tile is cut into where an object's footprint cuts it.</summary>
    /// <remarks>Decision 445.</remarks>
    public int SubTiles { get; }

    /// <summary>
    /// How many tiles a side the squares are that cut the map's stretches of one cost into pieces: a debug view draws
    /// their edges.
    /// </summary>
    /// <remarks>The Mosaic's storage tiles.</remarks>
    public static int StorageSide => Mosaic.StorageSide;

    /// <summary>
    /// How many tiles each way round a goal the box reaches that a short route is searched in: a unit whose route
    /// starts in it may take the cheapest route in that box, rather than one through the portals.
    /// </summary>
    /// <remarks>Decisions 436 and 447.</remarks>
    public static int BoxHalf => Mosaic.BoxHalf;

    /// <summary>How many pieces there are: a piece is named by its number, from 0 below this.</summary>
    public int PieceCount => _insides.Length;

    /// <summary>The portals, each the step a route takes between two pieces; none under the JPSW search.</summary>
    public IReadOnlyList<MapPortal> Portals { get; }

    /// <summary>
    /// A tile's piece; -1 for a tile the kind doesn't cross, for a tile off the map, and under the JPSW search. On a
    /// tile an object's footprint cuts, the piece of its first sub-tile the kind crosses, -1 when it crosses none:
    /// <see cref="LeafPiece"/> gives each sub-tile's.
    /// </summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    public int Piece(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : _pieces[(y * Width) + x];

    /// <summary>
    /// The cost of a tile's piece, what crossing a tile of it costs the kind, a piece being of one cost; 0 for a tile
    /// the kind doesn't cross, for a tile off the map, and under the JPSW search. On a tile an object's footprint cuts,
    /// its first crossed sub-tile's, as <see cref="Piece"/>.
    /// </summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    public int Cost(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? 0 : _costs[(y * Width) + x];

    /// <summary>
    /// How many leaves a tile has, a leaf being the least part of the map a piece holds: <see cref="SubTiles"/> squared
    /// where an object's footprint cuts the tile under the Mosaic, each leaf a sub-tile; else 1, the tile itself; 0
    /// off the map.
    /// </summary>
    /// <remarks>Leaves on sub-tiles, m5b.</remarks>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    public int Leaves(int x, int y) =>
        x < 0 || y < 0 || x >= Width || y >= Height ? 0
        : _cut.ContainsKey((y * Width) + x) ? SubTiles * SubTiles
        : 1;

    /// <summary>
    /// The piece of one leaf of a tile: a sub-tile's on a tile an object's footprint cuts, -1 where the footprint
    /// blocks it; the tile's own (<see cref="Piece"/>) for leaf 0 of a whole tile; -1 for no such leaf.
    /// </summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <param name="sub">
    /// The leaf, by its place among the tile's leaves row by row, from 0 below <see cref="Leaves"/>.
    /// </param>
    public int LeafPiece(int x, int y, int sub) =>
        Leaf(x, y, sub) is var (cut, at) ? (cut ? _leafPieces[at] : _pieces[at]) : -1;

    /// <summary>
    /// The cost of one leaf's piece, the piece <see cref="LeafPiece"/> gives, as <see cref="Cost"/> has a tile's; 0 for
    /// no such leaf.
    /// </summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <param name="sub">
    /// The leaf, by its place among the tile's leaves row by row, from 0 below <see cref="Leaves"/>.
    /// </param>
    public int LeafCost(int x, int y, int sub) =>
        Leaf(x, y, sub) is var (cut, at) ? (cut ? _leafCosts[at] : _costs[at]) : 0;

    /// <summary>
    /// The piece of the leaf a point lies on, as <see cref="LeafPiece"/> gives it: -1 off the map, where the kind
    /// doesn't cross, and under the JPSW search.
    /// </summary>
    /// <param name="x">The point along x, in milli-tiles.</param>
    /// <param name="y">The point along y, in milli-tiles.</param>
    public int PieceAt(int x, int y)
    {
        if (x < 0 || y < 0)
            return -1;
        var (tileX, tileY) = (x / Map.PerTile, y / Map.PerTile);
        return LeafPiece(tileX, tileY, Leaves(tileX, tileY) == 1 ? 0 : SubAt(x, y));
    }

    /// <summary>
    /// The leaf the point (<paramref name="x"/>, <paramref name="y"/>), milli-tiles, lies on, named as the Mosaic
    /// names one: its tile's place row by row times <see cref="Mosaic.LeavesPerTile"/>, and its sub-tile's place in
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
/// Dev builds only: a unit's whole route over the map's pieces (<see cref="MapStructure"/>), for a debug view that
/// draws it: where the unit stands, its route to its goal, the portals it crosses or the box its route was searched
/// in, and which pieces it can reach. Make one and keep it: <see cref="SimSession.Chain"/> fills it again for each unit
/// asked.
/// </summary>
/// <remarks>Decision 434; the box, decision 447.</remarks>
public sealed class MapChain
{
    /// <summary>Dev builds only: an empty chain, for <see cref="SimSession.Chain"/> to fill.</summary>
    public MapChain() { }

    /// <summary>
    /// The route's turns, in milli-tiles: where the unit stands first, then its next waypoint, then each turn of the
    /// route from there to its goal, the goal last. Only where it stands, for a unit standing still.
    /// </summary>
    /// <remarks>The route past the next waypoint is every leg <c>Map.Route</c> gives.</remarks>
    public List<(int X, int Y)> Points { get; } = [];

    /// <summary>
    /// The portals the route crosses, in order: each the place in <see cref="Points"/> of a portal's far side, the
    /// point before it being its near side. The points before the first crossing are the leg the unit walks now. Empty
    /// under the JPSW search, and when the structure is of a route kind other than the unit's.
    /// </summary>
    public List<int> Crossings { get; } = [];

    /// <summary>
    /// Whether the unit can reach each piece, by the piece's number, from 0 below
    /// <see cref="MapStructure.PieceCount"/>. Empty under the JPSW search, and when the structure is of a route kind
    /// other than the unit's.
    /// </summary>
    public List<bool> Reached { get; } = [];

    /// <summary>
    /// The box of tiles the route from the unit's next waypoint was searched in, when the unit, near its goal, took the
    /// cheapest route in that box rather than one through the portals (<see cref="MapStructure.BoxHalf"/>). Then
    /// <see cref="Crossings"/> lists no portal past the next waypoint, and the leg walked now only when that leg is a
    /// portal's step. Null otherwise: a route through the portals, a unit whose next waypoint is its goal, and a
    /// structure of another route kind or of no pieces.
    /// </summary>
    /// <remarks>Decisions 436 and 447.</remarks>
    public MapBox? Box { get; internal set; }

    /// <summary>
    /// Empties it: no point, no portal crossed, no piece and no box. <see cref="SimSession.Chain"/> empties it itself
    /// before filling it.
    /// </summary>
    public void Clear()
    {
        Points.Clear();
        Crossings.Clear();
        Reached.Clear();
        Box = null;
    }
}

/// <summary>
/// Dev builds only: a box of the map's tiles, its first and last column and row, both inside it: where a short route
/// was searched, <see cref="MapChain.Box"/>.
/// </summary>
/// <param name="Left">Its first column.</param>
/// <param name="Top">Its first row.</param>
/// <param name="Right">Its last column.</param>
/// <param name="Bottom">Its last row.</param>
public readonly record struct MapBox(int Left, int Top, int Right, int Bottom);
#endif
