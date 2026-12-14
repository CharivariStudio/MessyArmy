#if LOUM_NAMES
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Dev builds only: how the map is cut up for route searches, for one route kind, as a debug view keeps it to draw:
/// each tile's piece and cost, each sub-tile's on a tile an object's footprint cuts, and the portals. Make one and keep
/// it; fill it with <see cref="Read"/> from the answers to <see cref="PiecesOf"/> and <see cref="PortalsOf"/>, which
/// last a frame, and read it in every frame after until the next answers come. Under the default search, the Mosaic,
/// the map is cut into pieces, each a stretch of tiles of one cost within a square of <see cref="StorageSide"/> tiles a
/// side, and a route goes from piece to piece through portals. Under the JPSW search there's none of it:
/// <see cref="Pieced"/> is false, and a view draws the tile grid alone.
/// </summary>
/// <remarks>
/// Decision 434, kept by the view since decision 517 made it a query's answer (#381); JPSW, decision 433; sub-tiles,
/// m5b and decision 445; a map edited in play, decision 432. The squares of <see cref="StorageSide"/> tiles are the
/// Mosaic's storage tiles, which cut its regions of one cost into pieces. Its arrays grow to the largest map read and
/// are kept, so reading it again allocates nothing; the queries' handler keeps one of its own, filled from the map.
/// </remarks>
/// <example>
/// Filled from the two answers once both are ready:
/// <code source="Docs/Presenter/Snippets/Queries/PiecesOf.cs" region="Ask" lang="csharp"/>
/// </example>
public sealed class MapStructure
{
    private readonly Dictionary<int, int> _cut = []; // each cut tile's first leaf in `_leafPieces`, by its place
    private readonly List<MapPortal> _portals = [];
    private readonly List<(MapPoint From, MapPoint To)> _read = []; // the map's portals as read, before they're kept
    private int[] _pieces = [];
    private byte[] _costs = [];
    private int[] _cutTiles = []; // the cut tiles' places, in the order their leaves are kept
    private int _cutCount;
    private int[] _leafPieces = [];
    private byte[] _leafCosts = [];
    private (int X, int Y)[] _insides = [];
    private bool[] _found = []; // which pieces have their point inside, while it's sought
    private int _pieceCount;

    /// <summary>Dev builds only: an empty structure, of no tile, for <see cref="Read"/> to fill.</summary>
    public MapStructure() { }

    /// <summary>
    /// True under the Mosaic, the default search: the map is cut into pieces. False under the JPSW search, which has
    /// the tile grid alone, and before the first <see cref="Read"/>: then no tile has a piece, and there's no portal.
    /// </summary>
    public bool Pieced { get; private set; }

    /// <summary>The map's tiles along x.</summary>
    public int Width { get; private set; }

    /// <summary>The map's tiles along y.</summary>
    public int Height { get; private set; }

    /// <summary>How many sub-tiles a side a tile is cut into where an object's footprint cuts it.</summary>
    /// <remarks>Decision 445.</remarks>
    public int SubTiles { get; private set; }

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
    public int PieceCount => _pieceCount;

    /// <summary>The portals, each the step a route takes between two pieces; none under the JPSW search.</summary>
    public IReadOnlyList<MapPortal> Portals => _portals;

    /// <summary>
    /// Fills it from the answers to <see cref="PiecesOf"/> and <see cref="PortalsOf"/> for one route kind, asked in the
    /// same frame, replacing what it held: the pieces of every leaf the answer gives, and the portals. A view calls it
    /// in the frame both are ready, then keeps it: the answers last that frame only.
    /// </summary>
    /// <remarks>Decision 517: a query's answer is the session's, valid until its next step.</remarks>
    /// <param name="width">The map's tiles along x: the session's <see cref="ClientMap.Width"/>.</param>
    /// <param name="height">The map's tiles along y: <see cref="ClientMap.Height"/>.</param>
    /// <param name="subTiles">
    /// How many sub-tiles a side a footprint cuts a tile into: <see cref="ClientMap.SubTiles"/>.
    /// </param>
    /// <param name="leaves">
    /// The answer to <see cref="PiecesOf"/>: empty under the JPSW search, which leaves it with no piece.
    /// </param>
    /// <param name="portals">The answer to <see cref="PortalsOf"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A size is negative, <paramref name="subTiles"/> isn't 1 or more, or a leaf is off the map or isn't a sub-tile of
    /// it: the answers aren't of a map of that size.
    /// </exception>
    public void Read(int width, int height, int subTiles, QueryAnswer<MapLeaf> leaves, QueryAnswer<MapPortal> portals)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(subTiles, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        var perTile = subTiles * subTiles;
        foreach (var leaf in leaves) // every leaf checked first: a refused answer leaves what it held
        {
            ArgumentOutOfRangeException.ThrowIfNegative(leaf.X, nameof(leaves));
            ArgumentOutOfRangeException.ThrowIfNegative(leaf.Y, nameof(leaves));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(leaf.X, width, nameof(leaves));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(leaf.Y, height, nameof(leaves));
            ArgumentOutOfRangeException.ThrowIfLessThan(leaf.Sub, -1, nameof(leaves));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(leaf.Sub, perTile, nameof(leaves));
        }
        Reset(width, height, subTiles);
        Pieced = !leaves.IsEmpty;
        foreach (var leaf in leaves)
        {
            var tile = (leaf.Y * Width) + leaf.X;
            if (leaf.Sub >= 0 && !_cut.ContainsKey(tile))
                Cut(tile);
        }
        foreach (var leaf in leaves)
        {
            var tile = (leaf.Y * Width) + leaf.X;
            if (leaf.Sub < 0)
                (_pieces[tile], _costs[tile]) = (leaf.Piece, (byte)leaf.Cost);
            else
                (_leafPieces[_cut[tile] + leaf.Sub], _leafCosts[_cut[tile] + leaf.Sub]) = (leaf.Piece, (byte)leaf.Cost);
        }
        // A cut tile's own piece and cost are its first crossed sub-tile's, as the Mosaic gives a tile's.
        for (var i = 0; i < _cutCount; i++)
        {
            var (tile, first) = (_cutTiles[i], _cut[_cutTiles[i]]);
            for (var sub = 0; sub < perTile; sub++)
            {
                if (_leafPieces[first + sub] < 0)
                    continue;
                (_pieces[tile], _costs[tile]) = (_leafPieces[first + sub], _leafCosts[first + sub]);
                break;
            }
        }
        foreach (var portal in portals)
            _portals.Add(portal);
        FindInsides();
    }

    /// <summary>
    /// Fills it from <paramref name="map"/> for route kind <paramref name="kind"/>, as the queries' handler reads it:
    /// the Mosaic's pieces, its cut tiles' leaves and its portals, or none under JPSW. Allocates nothing once grown.
    /// </summary>
    internal void Fill(Map map, int kind)
    {
        Reset(map.Width, map.Height, map.Ground.SubTiles);
        if (map is Mosaic mosaic)
        {
            Pieced = true;
            var tiles = Width * Height;
            mosaic.Pieces(kind, _pieces.AsSpan(0, tiles), _costs.AsSpan(0, tiles));
            var masks = mosaic.Masks();
            var leaves = SubTiles * SubTiles;
            for (var tile = 0; tile < tiles; tile++)
            {
                if (masks[tile] == 0)
                    continue;
                Cut(tile);
                _ = mosaic.LeafPieces(
                    kind,
                    tile % Width,
                    tile / Width,
                    _leafPieces.AsSpan(_cut[tile], leaves),
                    _leafCosts.AsSpan(_cut[tile], leaves)
                );
            }
            mosaic.Portals(kind, _read);
            foreach (var (from, to) in _read)
                _portals.Add(new MapPortal(from.X, from.Y, to.X, to.Y));
        }
        FindInsides();
    }

    // Empties it for a map of `width` by `height` tiles cut `subTiles` a side, its arrays grown to hold it: every tile
    // of no piece, none cut, no portal.
    private void Reset(int width, int height, int subTiles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        (Width, Height, SubTiles, Pieced) = (width, height, subTiles, false);
        var tiles = width * height;
        if (_pieces.Length < tiles)
            (_pieces, _costs) = (new int[tiles], new byte[tiles]);
        _pieces.AsSpan(0, tiles).Fill(-1);
        _costs.AsSpan(0, tiles).Clear();
        _cut.Clear();
        _cutCount = 0;
        _portals.Clear();
        _pieceCount = 0;
    }

    // Tile `tile` cut into sub-tiles, each of no piece until it's read: its leaves kept after the cut tiles' before.
    private void Cut(int tile)
    {
        var leaves = SubTiles * SubTiles;
        var first = _cutCount * leaves;
        if (_leafPieces.Length < first + leaves)
        {
            var grown = Math.Max(first + leaves, _leafPieces.Length * 2);
            Array.Resize(ref _leafPieces, grown);
            Array.Resize(ref _leafCosts, grown);
        }
        _leafPieces.AsSpan(first, leaves).Fill(-1);
        _leafCosts.AsSpan(first, leaves).Clear();
        if (_cutTiles.Length == _cutCount)
            Array.Resize(ref _cutTiles, Math.Max(16, _cutCount * 2));
        _cutTiles[_cutCount++] = tile;
        _cut[tile] = first;
    }

    // A point inside each piece, its first leaf's centre in milli-tiles: tile by tile row by row, a cut tile's
    // sub-tiles in turn. Where a unit's reach of the piece is asked.
    private void FindInsides()
    {
        var count = 0;
        foreach (var piece in _pieces.AsSpan(0, Width * Height))
            count = Math.Max(count, piece + 1);
        foreach (var piece in _leafPieces.AsSpan(0, _cutCount * SubTiles * SubTiles))
            count = Math.Max(count, piece + 1);
        _pieceCount = count;
        if (_insides.Length < count)
            (_insides, _found) = (new (int X, int Y)[count], new bool[count]);
        _found.AsSpan(0, count).Clear();
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var sub = 0; sub < Leaves(x, y); sub++)
                {
                    var piece = LeafPiece(x, y, sub);
                    if (piece < 0 || _found[piece])
                        continue;
                    _found[piece] = true;
                    _insides[piece] = LeafCentre(x, y, sub);
                }
            }
        }
    }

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
/// Dev builds only: a unit's whole route over the map's pieces (<see cref="MapStructure"/>), as a debug view keeps it
/// to draw: where the unit stands, its route to its goal, the portals it crosses or the box its route was searched in,
/// and which pieces it can reach. Make one and keep it; fill it with <see cref="Read"/> from the answers to
/// <see cref="ChainOf"/>, <see cref="ReachOf"/> and <see cref="BoxOf"/>, which last a frame, and read it in every frame
/// after until the next answers come.
/// </summary>
/// <remarks>
/// Decision 434, kept by the view since decision 517 made it three queries' answers (#381); the box, decision 447.
/// </remarks>
/// <example>
/// Filled from the three answers once all are ready:
/// <code source="Docs/Presenter/Snippets/Queries/ChainOf.cs" region="Ask" lang="csharp"/>
/// </example>
public sealed class MapChain
{
    /// <summary>Dev builds only: an empty chain, for <see cref="Read"/> to fill.</summary>
    public MapChain() { }

    /// <summary>
    /// The route's turns, in milli-tiles: where the unit stands first, then its next waypoint, then each turn of the
    /// route from there to its goal, the goal last. Only where it stands, for a unit standing still.
    /// </summary>
    public List<(int X, int Y)> Points { get; } = [];

    /// <summary>
    /// The portals the route crosses, in order: each the place in <see cref="Points"/> of a portal's far side, the
    /// point before it being its near side. The points before the first crossing are the leg the unit walks now. Empty
    /// under the JPSW search.
    /// </summary>
    public List<int> Crossings { get; } = [];

    /// <summary>
    /// Whether the unit can reach each piece of its route kind, by the piece's number, from 0 below
    /// <see cref="MapStructure.PieceCount"/>. Empty under the JPSW search.
    /// </summary>
    public List<bool> Reached { get; } = [];

    /// <summary>
    /// The box of tiles the route from the unit's next waypoint was searched in, when the unit, near its goal, took the
    /// cheapest route in that box rather than one through the portals (<see cref="MapStructure.BoxHalf"/>). Then
    /// <see cref="Crossings"/> lists no portal past the next waypoint, and the leg walked now only when that leg is a
    /// portal's step. Null otherwise: a route through the portals, a unit whose next waypoint is its goal, and the JPSW
    /// search.
    /// </summary>
    /// <remarks>Decisions 436 and 447.</remarks>
    public MapBox? Box { get; private set; }

    /// <summary>
    /// Fills it from the answers to <see cref="ChainOf"/>, <see cref="ReachOf"/> and <see cref="BoxOf"/> for one unit,
    /// asked in the same frame, replacing what it held. A view calls it in the frame all three are ready, then keeps
    /// it: the answers last that frame only.
    /// </summary>
    /// <remarks>Decision 517: a query's answer is the session's, valid until its next step.</remarks>
    /// <param name="chain">The answer to <see cref="ChainOf"/>.</param>
    /// <param name="reached">The answer to <see cref="ReachOf"/>.</param>
    /// <param name="box">The answer to <see cref="BoxOf"/>: its one box, if any.</param>
    public void Read(QueryAnswer<ChainPoint> chain, QueryAnswer<bool> reached, QueryAnswer<MapBox> box)
    {
        Clear();
        for (var i = 0; i < chain.Length; i++)
        {
            Points.Add((chain[i].X, chain[i].Y));
            if (chain[i].Crosses)
                Crossings.Add(i);
        }
        foreach (var reaches in reached)
            Reached.Add(reaches);
        Box = box.IsEmpty ? null : box[0];
    }

    /// <summary>
    /// Empties it: no point, no portal crossed, no piece and no box: what a view shows for no unit. <see cref="Read"/>
    /// empties it itself before filling it.
    /// </summary>
    public void Clear()
    {
        Points.Clear();
        Crossings.Clear();
        Reached.Clear();
        Box = null;
    }
}
#endif
