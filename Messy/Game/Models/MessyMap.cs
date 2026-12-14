using Loum.Core;
using Loum.Values;
using Messy.Game.Commands;
using Messy.Game.Systems;

namespace Messy.Game;

/// <summary>
/// The map (decisions 412 and 425): a square of tiles, each holding its terrain by its place in the data's
/// <c>terrains:</c> (<see cref="Terrains"/>), built with the sim, and changed in play by <see cref="SetTerrain"/>
/// alone (decision 432). Tile <c>(x, y)</c> is Godot's <c>TileMapLayer</c> cell <c>(x, y)</c>, and a point in
/// milli-tiles is on tile <c>(x / 1000, y / 1000)</c> ("Space and the map"). A presenter never reads it: its session reads
/// the map's fixed facts once through its door, then each edit, and asks for its grid and objects (decisions 506 and
/// 517, <see cref="IShownMap"/>). A save holds
/// it (decision 449, <see cref="MessyMapSave"/>): every tile's terrain by key, so a load, a hot reload and a change of
/// the generator keep what was edited in play, and the Mosaic's tables hash (decision 428) is checked against tables
/// built from the saved grid. A save of format 4, from before, holds none: its map comes from its seed, without its
/// edits.
/// </summary>
/// <remarks>
/// The map objects placed on it, trunks and boulders, each standing anywhere to the milli-tile, block the sub-tiles
/// their shapes cover where they stand (decisions 437 and 444), a tile cut into <see cref="SubTiles"/> a side (decision
/// 445). How a tile with a mask is crossed is the search's (decisions 433 and 460, <see cref="Route"/>): under the
/// Mosaic at its open sub-tiles, a point closed only where its sub-tile is blocked; under JPSW, and before the walk
/// says which, by nothing, whole. A tile whose centre a shape covers and no sub-tile's has a mask of 0 (decision 465,
/// at 2, 4 and 8 a side alone): its sub-tiles all open under the Mosaic, whole and open under JPSW, as JPSW is given
/// its mask, and no spawn place under either. A save holds where each stands and which it is, by key (decision 449); what it
/// blocks is made again at load from the loaded data's shapes.
/// </remarks>
public sealed partial class MessyMap : IPlacementGround
{
    /// <summary>
    /// The most obstacle corners a turn's wrap looks at (decision 470): a turn whose triangle holds more is cut as decision
    /// 468 does, as if it had none, so the scratch they're found in is sized once and never grown in play.
    /// </summary>
    internal const int MostCorners = TurnWraps.MostCorners;

    /// <summary>The largest side a map can have: a point in milli-tiles then fits an int.</summary>
    public const int MaxSize = 32_768;

    /// <summary>
    /// The largest side the data's <c>map.size</c> can give, so the map's routes fit in a player's memory under
    /// either search (decision 433, <c>SystemSetup.Map</c>). JPSW's is the bound: a grid for each kind of movement,
    /// about 35 bytes a tile and 60 more for each search of it at once, the sim's path workers and one more for its
    /// own thread, each searching on a state of its own (decision 415); at 2,048 a side that's about 650 MB a kind
    /// at the default of one path worker, and 1.1 GB at three. The Mosaic's tables are a few bytes a tile and what
    /// its portals take, and a search's state is sized to a storage tile and the portals, never to the map.
    /// </summary>
    public const int MaxDataSize = 2_048;

    /// <summary>Milli-tiles in a tile.</summary>
    public const int TileSize = 1000;

    private readonly byte[] _tiles; // row by row: tile (x, y) at y * Size + x, each a terrain's place
    private readonly bool[] _crossable; // by route kind: whether it crosses some tile of the map (#108)
    private readonly long[] _counts; // by terrain: how many tiles with no sub-tile blocked are of it, kept as tiles change
    private readonly long[] _openCounts; // by terrain: how many tiles with a sub-tile blocked and one open are of it
    private readonly ulong _full; // a mask blocking every sub-tile
    private PlacedObject[] _placed; // row by row, then by object; a building added in play (#280)
    private int[] _maskedTiles; // decisions 437 and 465: the tiles a footprint cuts, sorted, each once
    private ulong[] _masks; // each one's mask, beside it
    private readonly ulong[] _masked; // a bit a tile, row by row: whether it has a mask, read on every step of a walk
    private readonly (int X, int Y)[][] _bends; // by map object, its shapes' vertices that bend outward (decision 470)
    private readonly int[] _reaches; // by map object, the furthest any of those lies from its point, either way
    private int _reach; // the furthest of those of the kinds placed (`Reach`): a kind never placed widens no turn's look
    private readonly MapPoint[] _corners = new MapPoint[MostCorners]; // scratch: a turn's obstacle corners (decision 470)
    private readonly byte[] _cornerRows; // scratch: the two rows of tiles a scan for them reads at a time
    private Map? _routes; // the routes the walk made of it, set once at setup: whose line test it asks (decision 459)

    /// <summary>
    /// The routes the walk made of the map, under the search it was given; null before the walk is added. A tool's door
    /// (<c>run --orders</c>, decision 491), asked between two ticks: a search's state is its own whatever thread asks.
    /// </summary>
    internal Map? Routes => _routes;

    /// <summary>
    /// A map of <paramref name="size"/> tiles a side, <paramref name="tiles"/> row by row, each a place in
    /// <paramref name="terrains"/>: a test's exact grid, no word of the data (decision 412).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The size isn't 1 to <see cref="MaxSize"/>, the tiles aren't its square, or one isn't a terrain's place.</exception>
    internal MessyMap(MessyTerrains terrains, int size, byte[] tiles)
        : this(terrains, size, tiles, MessyObjects.None, []) { }

    /// <summary>
    /// As <see cref="MessyMap(MessyTerrains, int, byte[])"/>, with <paramref name="placed"/> map objects of
    /// <paramref name="objects"/> on it, each blocking what its shapes cover where it stands (decisions 437 and 444), what
    /// lies past the map's edge left out: a test's exact map, and the generator's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As <see cref="MessyMap(MessyTerrains, int, byte[])"/>, or an object stands off the map or isn't one of <paramref name="objects"/>.</exception>
    internal MessyMap(MessyTerrains terrains, int size, byte[] tiles, MessyObjects objects, PlacedObject[] placed)
    {
        ArgumentNullException.ThrowIfNull(terrains);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        ArgumentNullException.ThrowIfNull(tiles);
        ArgumentOutOfRangeException.ThrowIfNotEqual(tiles.LongLength, (long)size * size, nameof(tiles));
        foreach (var tile in tiles)
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile, terrains.Count, nameof(tiles));
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(placed);
        Terrains = terrains;
        Size = size;
        _tiles = tiles;
        Objects = objects;
        _placed = [.. placed];
        Array.Sort(_placed, Order); // D5: every tie broken
        (_maskedTiles, _masks) = Masks(size, objects, _placed);
        _masked = new ulong[(tiles.LongLength + 63) / 64];
        foreach (var tile in _maskedTiles)
            _masked[tile >> 6] |= 1UL << tile;
        _counts = new long[terrains.Count];
        _openCounts = new long[terrains.Count];
        var bits = SubTiles * SubTiles;
        _full = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
        for (var i = 0; i < tiles.Length; i++)
        {
            if (Blocks(i) == 0)
                _counts[tiles[i]]++; // a terrain only under masks is crossed nowhere but at their open sub-tiles
            else if (MaskOf(i) != _full)
                _openCounts[tiles[i]]++;
        }
        _crossable = new bool[terrains.Kinds];
        Count();
        (_bends, _reaches) = Bends(objects);
        _cornerRows = new byte[GridCorners.RowsRoom(size)];
        _shapeReaches = ShapeReaches(objects);
        foreach (var each in _placed)
            Reach(each.Entry);
        _closures = CloseAll();
    }

    // Each map object's shapes' vertices where a ring bends outward, by its place, and the furthest any lies from the
    // object's point either way (decision 470): what a turn wraps round where it stands. A ring's vertex in line with
    // its two neighbours bends nothing; a ring read as an outline, a map object's holes none of Messy's. A building's outline
    // (#280) winds a hole the other way from its first ring, its outer one: a hole's corners lie inside it, bending nothing.
    private static ((int X, int Y)[][] Bends, int[] Reaches) Bends(MessyObjects objects)
    {
        var bends = new (int X, int Y)[objects.Count][];
        var reaches = new int[objects.Count];
        var kept = new List<(int X, int Y)>();
        for (var place = 0; place < bends.Length; place++)
        {
            kept.Clear();
            var shapes = objects.Shapes(place) ?? Shapes.None;
            for (var shape = 0; shape < shapes.Count; shape++)
            {
                long outer = 0; // the first ring's sense, a building's outer ring
                foreach (var ring in shapes[shape])
                {
                    long area = 0; // twice the ring's signed area: its turning sense
                    for (var i = 0; i < ring.Count; i++)
                        area += Turn((0, 0), ring[i], ring[(i + 1) % ring.Count]);
                    if (outer == 0)
                        outer = area;
                    else if (objects.IsBuilding(place) && Math.Sign(area) != Math.Sign(outer))
                        continue; // a hole of its outline
                    for (var i = 0; area != 0 && i < ring.Count; i++)
                    {
                        var turn = Turn(ring[(i + ring.Count - 1) % ring.Count], ring[i], ring[(i + 1) % ring.Count]);
                        if (Math.Sign(turn) != Math.Sign(area))
                            continue;
                        kept.Add(ring[i]);
                        reaches[place] = Math.Max(reaches[place], Math.Max(Math.Abs(ring[i].X), Math.Abs(ring[i].Y)));
                    }
                }
            }
            bends[place] = [.. kept];
        }
        return (bends, reaches);
    }

    // The reaches grown to take in an object of the kind at `place`, placed: a kind never placed, a building no one
    // built, widens no look round a turn or a closed cell, so a map with no building is searched as before (#280).
    private void Reach(int place)
    {
        _reach = Math.Max(_reach, _reaches[place]);
        _shapeReach = Math.Max(_shapeReach, _shapeReaches[place]);
    }

    // (b - a) × (c - b): the sense a ring turns at b.
    private static long Turn((int X, int Y) a, (int X, int Y) b, (int X, int Y) c) =>
        (((long)b.X - a.X) * ((long)c.Y - b.Y)) - (((long)b.Y - a.Y) * ((long)c.X - b.X));

    /// <summary>
    /// The obstacle corners a walker of the kind at <paramref name="kind"/> bends round between <paramref name="walker"/>,
    /// <paramref name="turn"/> and <paramref name="after"/>, three points of the map (decision 470): in or about their
    /// triangle, where a cell it can't cross, or crosses dearer than the dearest cell of the three points (where it
    /// walks, decision 471), bends outward, a tile's corner or a sub-tile's where a footprint cuts its tile under the
    /// Mosaic; and there, each placed map object's shape's vertices that bend outward, the shapes the line test keeps
    /// clear of (decision 459). Past a <paramref name="radius"/> of 0, both those in the triangle and those just outside
    /// it within the radius of a side, which the wrap's arcs keep the radius off (decision 474, #186's review and PR
    /// #198's). Under JPSW a tile under a footprint is an obstacle
    /// whole, as its line test has it (decision 433). None when they're more than <see cref="MostCorners"/>. Read until
    /// the next call; on the sim's thread, as the walk is.
    /// </summary>
    internal ReadOnlySpan<MapPoint> Corners(int kind, int radius, MapPoint walker, MapPoint turn, MapPoint after)
    {
        var bySubTile = BySubTile;
        var cells = new WalkCells(this, kind, Dearest(kind, walker, turn, after), bySubTile);
        var count = GridCorners.Add(ref cells, walker, turn, after, _corners, 0, _cornerRows);
        if (count >= 0)
            count = GridCorners.AddBeside(ref cells, walker, turn, after, radius, _corners, count);
        if (count < 0)
            return []; // more than it looks at: no wrap
        if (!bySubTile)
            return _corners.AsSpan(0, count);
        // The shapes' vertices in or on the triangle, or within the radius of it, alone, the only ones a wrap looks at:
        // others would fill the scratch for nothing, and a thin triangle among trees would lose its wrap to trees beside
        // it.
        var orientation = Math.Sign(Turn((walker.X, walker.Y), (turn.X, turn.Y), (after.X, after.Y)));
        int left = Math.Min(walker.X, Math.Min(turn.X, after.X)) - _reach - radius,
            right = Math.Max(walker.X, Math.Max(turn.X, after.X)) + _reach + radius,
            top = Math.Min(walker.Y, Math.Min(turn.Y, after.Y)) - _reach - radius,
            bottom = Math.Max(walker.Y, Math.Max(turn.Y, after.Y)) + _reach + radius;
        // The placed objects are sorted by row of milli-tiles: the first whose point is at or past the box's top.
        int low = 0,
            high = _placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_placed[middle].At.Y < top)
                low = middle + 1;
            else
                high = middle;
        }
        for (var i = low; i < _placed.Length && _placed[i].At.Y <= bottom; i++)
        {
            var at = _placed[i].At;
            if (at.X < left || at.X > right)
                continue;
            foreach (var (x, y) in _bends[_placed[i].Entry])
            {
                var vertex = new MapPoint(at.X + x, at.Y + y);
                if (!In(walker, turn, after, orientation, vertex) && !Near(walker, turn, after, radius, vertex))
                    continue;
                if (count == _corners.Length)
                    return []; // more than it looks at: no wrap
                _corners[count++] = vertex;
            }
        }
        return _corners.AsSpan(0, count);
    }

    /// <summary>
    /// True when each of <paramref name="points"/>, points of the map, stands where a walker of the kind at
    /// <paramref name="kind"/> crosses at no more than the dearest cell of <paramref name="walker"/>,
    /// <paramref name="turn"/> and <paramref name="after"/>: on no cell <see cref="Corners"/> takes as an obstacle of that
    /// turn (decision 471), nor one the kind's radius closes (decision 474), so a wrap's bends and arcs stand off what
    /// they bend round (#263). A point is judged by its cell as <c>Cost</c> judges it, a sub-tile's under the Mosaic
    /// where a footprint cuts its tile.
    /// </summary>
    internal bool OffObstacles(int kind, MapPoint walker, MapPoint turn, MapPoint after, ReadOnlySpan<MapPoint> points)
    {
        var dearest = Dearest(kind, walker, turn, after);
        foreach (var point in points)
        {
            var cost = Cost(kind, new Position(point.X, point.Y));
            if (cost == 0 || cost > dearest)
                return false;
        }
        return true;
    }

    // Decision 471: the dearest of the cells under a walker, its turn and the turn after, which a wrap of that turn
    // bends round cells dearer than.
    private int Dearest(int kind, MapPoint walker, MapPoint turn, MapPoint after)
    {
        var dearest = 0;
        foreach (var point in (ReadOnlySpan<MapPoint>)[walker, turn, after])
            dearest = Math.Max(dearest, Cost(kind, new Position(point.X, point.Y)));
        return dearest;
    }

    // True when `point` lies within `radius` of one of the sides of the triangle of `a`, `b` and `c`: never at 0.
    private static bool Near(MapPoint a, MapPoint b, MapPoint c, int radius, MapPoint point) =>
        radius > 0
        && (
            GridCorners.Within(a, b, radius, point)
            || GridCorners.Within(b, c, radius, point)
            || GridCorners.Within(c, a, radius, point)
        );

    // True when `point` is in or on the triangle of `a`, `b` and `c`, turning `orientation` round (Turn's sense).
    private static bool In(MapPoint a, MapPoint b, MapPoint c, int orientation, MapPoint point) =>
        orientation != 0
        && Math.Sign(Turn((a.X, a.Y), (b.X, b.Y), (point.X, point.Y))) * orientation >= 0
        && Math.Sign(Turn((b.X, b.Y), (c.X, c.Y), (point.X, point.Y))) * orientation >= 0
        && Math.Sign(Turn((c.X, c.Y), (a.X, a.Y), (point.X, point.Y))) * orientation >= 0;

    // The map's cells as a wrap sees them for a walker of the kind at `kind` (decision 470): an obstacle where it can't
    // cross, or crosses dearer than `dearest` (decision 471); a tile with a mask cut into its sub-tiles under the Mosaic
    // where objects stand (`bySubTile`, decision 460), whole otherwise, as `CellCost` has it.
    private readonly struct WalkCells(MessyMap map, int kind, int dearest, bool bySubTile) : IGridCells
    {
        public int Width => map.Size;

        public int Height => map.Size;

        public int SubTiles => map.SubTiles;

        public bool Cut(int x, int y, out ulong blocked)
        {
            var tile = (y * map.Size) + x;
            blocked = bySubTile && map.Masked(tile) ? map.MaskOf(tile) : 0;
            return bySubTile && map.Masked(tile);
        }

        // Its terrain's cost, or 0 where it's crossed by nothing whole (under JPSW a tile with a mask, decision 433) or
        // every sub-tile is blocked.
        public bool Obstacle(int x, int y) => Over(map.GroundCost(kind, (y * map.Size) + x));

        private bool Over(int cost) => cost == 0 || cost > dearest;
    }

    // Which kinds of movement cross some tile, from how many tiles each terrain has with no sub-tile blocked, and
    // under the Mosaic with an open sub-tile: here and after each edit, so an order for a kind that crosses nothing is
    // refused without a search of the whole map (#108).
    private void Count()
    {
        for (var kind = 0; kind < _crossable.Length; kind++)
        {
            _crossable[kind] = false;
            for (var terrain = 0; terrain < _counts.Length; terrain++)
            {
                var tiles = _counts[terrain] + (BySubTile ? _openCounts[terrain] : 0);
                _crossable[kind] |= tiles > 0 && Terrains.Cost(kind, terrain) != 0;
            }
        }
    }

    /// <summary>
    /// The routes the walk made of the map, and so which search it's walked by (decisions 433 and 460): once, at setup.
    /// Under the Mosaic a tile with a mask is crossed at its open sub-tiles, a point judged by its sub-tile, and a
    /// straight line asks the routes whether it passes clear of every shape (decision 459); under JPSW it's crossed by
    /// nothing, whole. A map is one sim's at a time, as its tiles are, which that sim's edits change: the last walk set
    /// up on it routes it, and a sim disposed leaves it to be set up again.
    /// </summary>
    internal void Route(Map routes)
    {
        _routes = routes;
        Count();
    }

    /// <summary>
    /// True when a point is judged by its sub-tile (decision 460): the map is walked by the Mosaic and objects stand on
    /// it. A map with none is walked tile by tile under either search, as before m5b, and asks its routes nothing.
    /// </summary>
    internal bool BySubTile => _routes is { Search: Search.Mosaic } && _placed.Length > 0;

    /// <summary>
    /// True when the walk asks the routes whether a line of the route kind at <paramref name="kind"/> is clear
    /// (decisions 459 and 474): under the Mosaic, where objects stand (<see cref="BySubTile"/>) or the kind has a body
    /// with a radius, which the routes keep off the shapes, the tiles it can't cross and the map's edge.
    /// </summary>
    internal bool AsksLines(int kind) =>
        _routes is { Search: Search.Mosaic } && (_placed.Length > 0 || Terrains.Radius(kind) > 0);

    /// <summary>
    /// True when a unit of the route kind at <paramref name="kind"/> walks the straight line from
    /// <paramref name="from"/> to <paramref name="to"/>, both points of the map, through leaves it crosses, clear of
    /// every map object's shape grown by its radius and no nearer than it to a tile it can't cross or the map's edge
    /// (decisions 459 and 474): the routes' own line test. True when the walk asks the routes no line
    /// (<see cref="AsksLines"/>). The routes are the sim's: a map whose sim is disposed is asked no line.
    /// </summary>
    internal bool LineClear(int kind, Position from, Position to) =>
        !AsksLines(kind) || _routes!.Clear(kind, new MapPoint(from.X, from.Y), new MapPoint(to.X, to.Y)); // !: AsksLines says it's set

    // Each tile the placed objects' shapes cut where they stand, sorted, and its mask, the masks of objects sharing a
    // tile joined (decision 444), what lies past the map's edge cut there: those with a sub-tile blocked, and those a
    // shape covers the centre of, their mask 0 where no sub-tile's is (decision 465).
    private static (int[] Tiles, ulong[] Masks) Masks(int size, MessyObjects objects, PlacedObject[] placed)
    {
        var masked = new List<(int Tile, ulong Mask)>();
        foreach (var at in placed)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(at.At.X, nameof(placed));
            ArgumentOutOfRangeException.ThrowIfNegative(at.At.Y, nameof(placed));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(at.At.X, size * TileSize, nameof(placed));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(at.At.Y, size * TileSize, nameof(placed));
            ArgumentOutOfRangeException.ThrowIfNegative(at.Entry, nameof(placed));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(at.Entry, objects.Count, nameof(placed));
            if (objects.Footprint(at.Entry, at.At) is not { } footprint)
                continue;
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    var mask = footprint.Masks[x, y];
                    if (footprint.Cuts(tileX, tileY) && tileX >= 0 && tileY >= 0 && tileX < size && tileY < size)
                        masked.Add(((tileY * size) + tileX, mask));
                }
            }
        }
        masked.Sort(static (a, b) => a.Tile.CompareTo(b.Tile)); // equal tiles joined below, whatever their order
        var tiles = new List<int>(masked.Count);
        var masks = new List<ulong>(masked.Count);
        foreach (var (tile, mask) in masked)
        {
            if (tiles.Count > 0 && tiles[^1] == tile)
            {
                masks[^1] |= mask;
                continue;
            }
            tiles.Add(tile);
            masks.Add(mask);
        }
        return ([.. tiles], [.. masks]);
    }

    // True when the tile at `tile`, row by row, has a mask: a footprint cuts it (decision 465), a sub-tile blocked or
    // not.
    private bool Masked(int tile) => (_masked[tile >> 6] & (1UL << tile)) != 0;

    // The mask of the tile at `tile`, row by row, which has one.
    private ulong MaskOf(int tile) => _masks[Array.BinarySearch(_maskedTiles, tile)];

    // The sub-tiles a footprint blocks on the tile at `tile`, row by row: 0 for one with no mask.
    private ulong Blocks(int tile) => Masked(tile) ? MaskOf(tile) : 0;

    // What crossing the tile at `tile`, row by row, costs the route kind at `kind`: its terrain's cost; under a mask, 0
    // under JPSW (decision 433) and where it blocks every sub-tile, its terrain's under the Mosaic (decision 460). A
    // mask of 0, a tile cut by its centre alone (decision 465), is JPSW's mask too, crossed whole there. And 0 where the
    // kind's radius closes the tile whole, or every sub-tile the mask leaves open (decision 474).
    private int TileCost(int kind, int tile) =>
        !Masked(tile) ? (Closed(kind, tile) == 0 ? Terrains.Cost(kind, _tiles[tile]) : 0)
        : (BySubTile ? (MaskOf(tile) | Closed(kind, tile)) != _full : MaskOf(tile) == 0)
            ? Terrains.Cost(kind, _tiles[tile])
        : 0;

    // `TileCost` with no cell a radius closes: the ground as it is, its terrain and its masks, what a wrap bends round,
    // its arcs keeping the radius off the ground's own corners (decisions 470 and 474).
    private int GroundCost(int kind, int tile) =>
        !Masked(tile) || (BySubTile ? MaskOf(tile) != _full : MaskOf(tile) == 0)
            ? Terrains.Cost(kind, _tiles[tile])
            : 0;

    // What crossing the tile at `tile` costs the kind at `kind` whole: 0 under a mask, whatever the search, one of 0
    // among them (decision 465), its centre in a shape.
    private int WholeCost(int kind, int tile) => Masked(tile) ? 0 : Terrains.Cost(kind, _tiles[tile]);

    /// <summary>
    /// The map objects a placed one is one of, by its place: what a presenter's map is told of (decision 506).
    /// </summary>
    public MessyObjects Objects { get; }

    /// <summary>
    /// The map objects placed on the map, by where they stand, row by row of milli-tiles (decisions 437 and 444), as a
    /// presenter's map is told of them (decision 506).
    /// </summary>
    public ReadOnlySpan<PlacedObject> Placed => _placed;

    /// <summary>The sub-tiles a side a tile is cut into where a footprint stands (decision 445): the data's <c>map.sub_tiles</c>.</summary>
    public int SubTiles => Objects.SubTiles;

    /// <summary>
    /// The sub-tiles of tile <c>(x, y)</c> the footprints on it block (decisions 437 and 445): a mask of
    /// <see cref="SubTiles"/> squared bits, the bit <c>N × sy + sx</c> the sub-tile <c>sx</c> along x and <c>sy</c>
    /// along y (<see cref="TileMasks.Bit"/>); 0 when none does, a tile a shape cuts by its centre alone among them
    /// (decision 465, <see cref="Cut"/>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Mask(int x, int y)
    {
        var tile = Index(x, y);
        if (!Masked(tile))
            return 0;
        return _masks[Array.BinarySearch(_maskedTiles, tile)];
    }

    /// <summary>
    /// True when a footprint cuts tile <c>(x, y)</c> into its sub-tiles (decisions 462 and 465): it blocks one, or a
    /// shape covers the tile's centre, its <see cref="Mask"/> then perhaps 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    internal bool Cut(int x, int y) => Masked(Index(x, y));

    /// <summary>
    /// How many edits changed the map so far (decision 432): what <c>run</c>'s watcher looks at. A presenter counts its
    /// own map's edits (decision 506).
    /// </summary>
    public long Edits { get; private set; }

    /// <summary>
    /// True when the rectangle <paramref name="width"/> by <paramref name="height"/> whose first tile is
    /// (<paramref name="left"/>, <paramref name="top"/>) has a tile and is whole on the map.
    /// </summary>
    internal bool Holds(int left, int top, int width, int height) =>
        left >= 0 && top >= 0 && width >= 1 && height >= 1 && width <= Size - left && height <= Size - top;

    /// <inheritdoc/>
    bool IPlacementGround.IsReadOnly => ReadOnly;

    /// <inheritdoc/>
    bool IPlacementGround.Holds(int x, int y) => Holds(x, y, 1, 1);

    /// <inheritdoc/>
    int IPlacementGround.Terrain(int x, int y) => At(x, y);

    /// <inheritdoc/>
    ulong IPlacementGround.Mask(int x, int y) => Mask(x, y);

    /// <summary>
    /// True when a unit moving by the kind at place <paramref name="kind"/> walks the straight line from
    /// <paramref name="from"/> to <paramref name="to"/>: both points of the map, every tile on the way one its kind
    /// crosses, through no corner of one it can't, the walk's own rule. What <c>run</c>'s watcher tells a walker's
    /// way cut by, after an edit: Messy.Cli's alone, which sees it through <c>InternalsVisibleTo</c>.
    /// </summary>
    internal bool Open(int kind, Position from, Position to) => MovementSystem.Straight(this, kind, from, to, out _);

    /// <summary>
    /// <paramref name="placed"/> put on the map in play, a building (decision 498, #280): it blocks what its kind's
    /// shapes cover where it stands, its masks joined to those already there, as the map's own objects are from its
    /// making. ConstructionSystem's alone (decision 507), which has <c>MapSystem.Edited</c> edit the routes with it,
    /// after asking <c>Placement.Check</c> whether it may stand there: nothing here refuses a blocked sub-tile. A
    /// presenter's map takes it through the map's door (decision 506).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It stands off the map or isn't one of <see cref="Objects"/>.</exception>
    [ChangesSim]
    internal void Add(PlacedObject placed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(placed.At.X, nameof(placed));
        ArgumentOutOfRangeException.ThrowIfNegative(placed.At.Y, nameof(placed));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(placed.At.X, Size * TileSize, nameof(placed));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(placed.At.Y, Size * TileSize, nameof(placed));
        ArgumentOutOfRangeException.ThrowIfNegative(placed.Entry, nameof(placed));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(placed.Entry, Objects.Count, nameof(placed));
        // D5: in the order the map's own are sorted, every tie broken, after an equal one.
        var at = 0;
        while (at < _placed.Length && Order(_placed[at], placed) <= 0)
            at++;
        _placed = [.. _placed.AsSpan(0, at), placed, .. _placed.AsSpan(at)];
        Reach(placed.Entry);
        if (Objects.Footprint(placed.Entry, placed.At) is { } footprint)
        {
            var fresh = new List<(int Tile, ulong Mask)>(); // the tiles it masks that had none, in rising order
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    if (footprint.Cuts(tileX, tileY) && tileX >= 0 && tileY >= 0 && tileX < Size && tileY < Size)
                        Join((tileY * Size) + tileX, footprint.Masks[x, y], fresh);
                }
            }
            if (fresh.Count > 0)
                Merge(fresh);
            // Decision 474: a radius closes the cells near what it blocks, as near a tile its kind can't cross.
            RecloseAround(footprint);
        }
        Count(); // its masks, and a first object, which has the map judged by sub-tile under the Mosaic (BySubTile)
        Edits++;
        // Decision 506: a presenter's map takes it, once one opened the door.
        _door?.Place(new MapObject(new MapPoint(placed.At.X, placed.At.Y), placed.Entry));
    }

    // The order the placed objects are kept in: by row of milli-tiles, then column, then kind.
    private static int Order(PlacedObject a, PlacedObject b) =>
        (a.At.Y, a.At.X, a.Entry).CompareTo((b.At.Y, b.At.X, b.Entry));

    // The tile at `tile`, row by row, given `mask` joined to the one it has, its terrain's counts moved as it goes from
    // crossed whole to crossed at its open sub-tiles to crossed by nothing (decision 465: a mask of 0 is crossed whole).
    // A tile with no mask yet goes to `fresh`, merged with the others once (`Merge`), not an array copied a tile.
    private void Join(int tile, ulong mask, List<(int Tile, ulong Mask)> fresh)
    {
        var was = Blocks(tile);
        var now = was | mask;
        if (Masked(tile))
            _masks[Array.BinarySearch(_maskedTiles, tile)] = now;
        else
            fresh.Add((tile, now));
        if (was == now)
            return;
        var terrain = _tiles[tile];
        if (was == 0)
            _counts[terrain]--;
        else if (was != _full)
            _openCounts[terrain]--;
        if (now != _full)
            _openCounts[terrain]++; // `now` has a sub-tile blocked, as `was | mask` with `mask` not 0
    }

    // The tiles `fresh` holds, in rising order, none masked yet, merged into the masked tiles in one pass.
    private void Merge(List<(int Tile, ulong Mask)> fresh)
    {
        var tiles = new int[_maskedTiles.Length + fresh.Count];
        var masks = new ulong[tiles.Length];
        int old = 0,
            added = 0;
        for (var i = 0; i < tiles.Length; i++)
        {
            if (added < fresh.Count && (old == _maskedTiles.Length || fresh[added].Tile < _maskedTiles[old]))
            {
                (tiles[i], masks[i]) = fresh[added++];
                _masked[tiles[i] >> 6] |= 1UL << tiles[i];
            }
            else
            {
                (tiles[i], masks[i]) = (_maskedTiles[old], _masks[old]);
                old++;
            }
        }
        (_maskedTiles, _masks) = (tiles, masks);
    }

    /// <summary>
    /// <paramref name="placed"/> taken off the map in play, a building (#280, <c>RemoveBuilding</c>): each tile its
    /// shapes cut gets the mask the objects still standing there give, as the map's own are made, and is no longer cut
    /// when none cuts it. Masks are joined (<see cref="Add"/>), so they're made again, never taken apart: another
    /// object's blocked sub-tiles on the same tile stay blocked. ConstructionSystem's alone (decision 507), which has
    /// <c>MapSystem.Edited</c> edit the routes with it. A presenter's map takes it through the map's door (decision
    /// 506).
    /// </summary>
    /// <exception cref="ArgumentException">No such object stands on the map.</exception>
    [ChangesSim]
    internal void Remove(PlacedObject placed)
    {
        var at = Array.IndexOf(_placed, placed);
        if (at < 0)
        {
            throw new ArgumentException(
                $"No object of kind {placed.Entry} stands at {placed.At}: take it from Placed, as it was added.",
                nameof(placed)
            );
        }
        _placed = [.. _placed.AsSpan(0, at), .. _placed.AsSpan(at + 1)];
        if (Objects.Footprint(placed.Entry, placed.At) is { } footprint)
        {
            var near = StandingNear(footprint);
            var dropped = new List<int>(); // the tiles no object cuts any more, in rising order
            for (var y = 0; y < footprint.Masks.Height; y++)
            {
                for (var x = 0; x < footprint.Masks.Width; x++)
                {
                    int tileX = footprint.From.X + x,
                        tileY = footprint.From.Y + y;
                    if (footprint.Cuts(tileX, tileY) && tileX >= 0 && tileY >= 0 && tileX < Size && tileY < Size)
                        Unjoin(tileX, tileY, near, dropped);
                }
            }
            if (dropped.Count > 0)
                Unmerge(dropped);
            // Decision 474: a radius closes the cells near what it blocked no more, as near a tile its kind can't cross.
            RecloseAround(footprint);
        }
        Count(); // its masks gone, and a last object, which leaves the map judged by tile under the Mosaic (BySubTile)
        Edits++;
        // Decision 506: a presenter's map takes it, once one opened the door.
        _door?.Remove(new MapObject(new MapPoint(placed.At.X, placed.At.Y), placed.Entry));
    }

    // Closes again the cells near `footprint`, its rectangle grown by the largest radius and a tile: what a body may
    // no longer, or may again, stand on once it is placed or removed (decision 474).
    private void RecloseAround(Footprint footprint)
    {
        var grown = 1 + (Terrains.Radii().AsValueEnumerable().Append(0).Max() / TileSize);
        Reclose(
            footprint.From.X - grown,
            footprint.From.Y - grown,
            footprint.From.X + footprint.Masks.Width - 1 + grown,
            footprint.From.Y + footprint.Masks.Height - 1 + grown
        );
    }

    // The footprints of the objects still standing whose shapes may reach a tile of `footprint`'s block: those whose
    // point lies within the shapes' reach of it, every vertex being no further from its point (`_shapeReach`).
    private List<Footprint> StandingNear(Footprint footprint)
    {
        long left = ((long)footprint.From.X * TileSize) - _shapeReach,
            top = ((long)footprint.From.Y * TileSize) - _shapeReach,
            right = ((long)(footprint.From.X + footprint.Masks.Width) * TileSize) + _shapeReach,
            bottom = ((long)(footprint.From.Y + footprint.Masks.Height) * TileSize) + _shapeReach;
        // The placed objects are sorted by row of milli-tiles: the first at or past the box's top.
        int low = 0,
            high = _placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_placed[middle].At.Y < top)
                low = middle + 1;
            else
                high = middle;
        }
        var near = new List<Footprint>();
        for (var i = low; i < _placed.Length && _placed[i].At.Y <= bottom; i++)
        {
            var at = _placed[i].At;
            if (at.X >= left && at.X <= right && Objects.Footprint(_placed[i].Entry, at) is { } standing)
                near.Add(standing);
        }
        return near;
    }

    // The tile (`x`, `y`), which a removed object cut, given the mask `near`'s footprints give it, joined, its
    // terrain's counts moved between crossed whole, at its open sub-tiles and by nothing as `Join` moves them, the
    // other way; to `dropped` when none of them cuts it, left for `Unmerge`.
    private void Unjoin(int x, int y, List<Footprint> near, List<int> dropped)
    {
        var tile = (y * Size) + x;
        var (cut, mask) = (false, 0UL);
        foreach (var standing in near)
        {
            if (!standing.Cuts(x, y))
                continue;
            cut = true;
            mask |= standing.Masks[x - standing.From.X, y - standing.From.Y];
        }
        var was = Blocks(tile);
        if (cut)
            _masks[Array.BinarySearch(_maskedTiles, tile)] = mask;
        else
            dropped.Add(tile);
        var terrain = _tiles[tile];
        if (was == 0)
            _counts[terrain]--;
        else if (was != _full)
            _openCounts[terrain]--;
        if (mask == 0)
            _counts[terrain]++; // not cut, or cut by a centre alone (decision 465): crossed whole
        else if (mask != _full)
            _openCounts[terrain]++;
    }

    // The tiles `dropped` holds, in rising order, each masked, taken out of the masked tiles in one pass.
    private void Unmerge(List<int> dropped)
    {
        var tiles = new int[_maskedTiles.Length - dropped.Count];
        var masks = new ulong[tiles.Length];
        int kept = 0,
            next = 0;
        for (var i = 0; i < _maskedTiles.Length; i++)
        {
            if (next < dropped.Count && _maskedTiles[i] == dropped[next])
            {
                _masked[_maskedTiles[i] >> 6] &= ~(1UL << _maskedTiles[i]);
                next++;
                continue;
            }
            (tiles[kept], masks[kept]) = (_maskedTiles[i], _masks[i]);
            kept++;
        }
        (_maskedTiles, _masks) = (tiles, masks);
    }

    /// <summary>
    /// The tiles of a rectangle whole on the map given the terrain at place <paramref name="terrain"/>, one of
    /// <see cref="Terrains"/> (<see cref="SetTerrain"/>, decision 432): true when a tile changed. A tile keeps the
    /// mask of the footprints on it (decision 437), its blocked sub-tiles crossed by nothing whatever its terrain. The
    /// walk's alone, which edits its routes with it.
    /// </summary>
    [ChangesSim]
    internal bool Set(int left, int top, int width, int height, byte terrain)
    {
        var changed = false;
        for (var y = top; y < top + height; y++)
        {
            for (var tile = (y * Size) + left; tile < (y * Size) + left + width; tile++)
            {
                if (_tiles[tile] == terrain)
                    continue;
                if (Blocks(tile) == 0)
                {
                    _counts[_tiles[tile]]--;
                    _counts[terrain]++;
                }
                else if (MaskOf(tile) != _full)
                {
                    _openCounts[_tiles[tile]]--;
                    _openCounts[terrain]++;
                }
                _tiles[tile] = terrain;
                changed = true;
            }
        }
        if (!changed)
            return false;
        Count();
        // Decision 474: a radius closes the cells near a tile its kind can't cross, the tile's own and those round it.
        Reclose(left - 1, top - 1, left + width, top + height);
        Edits++;
        _door?.Set(left, top, width, height, terrain); // decision 506: a presenter's map takes it, once one opened it
        return true;
    }

    /// <summary>
    /// What crossing each tile of a rectangle whole on the map costs the kind at place <paramref name="kind"/>, row
    /// by row, into <paramref name="costs"/>, one a tile: its terrain's, 0 for one it can't cross, a tile under a mask
    /// as any, as <see cref="Costs()"/> gives the whole map's. What an edit hands the map's routes (decision 432),
    /// with <see cref="MasksInto"/> and <see cref="ObjectsIn"/>.
    /// </summary>
    internal void CostsInto(int kind, int left, int top, int width, int height, Span<byte> costs)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                costs[(y * width) + x] = (byte)Terrains.Cost(kind, _tiles[((top + y) * Size) + left + x]);
        }
    }

    /// <summary>
    /// Each tile's mask of a rectangle whole on the map, row by row, into <paramref name="masks"/>, one a tile: true
    /// when one has a mask, and none is written otherwise. What an edit hands the map's routes (decision 457).
    /// </summary>
    internal bool MasksInto(int left, int top, int width, int height, Span<ulong> masks)
    {
        var first = Array.BinarySearch(_maskedTiles, top * Size);
        first = first < 0 ? ~first : first;
        if (first == _maskedTiles.Length || _maskedTiles[first] >= (top + height) * Size)
            return false; // no masked tile in its rows
        masks.Clear();
        var any = false;
        for (var i = first; i < _maskedTiles.Length && _maskedTiles[i] < (top + height) * Size; i++)
        {
            int x = _maskedTiles[i] % Size,
                y = _maskedTiles[i] / Size;
            if (x < left || x >= left + width)
                continue;
            masks[((y - top) * width) + x - left] = _masks[i];
            any = true;
        }
        return any;
    }

    /// <summary>
    /// The map objects standing on the tiles of a rectangle whole on the map, by where they stand, row by row, into
    /// <paramref name="into"/>, grown when it's too small: how many. What an edit hands the map's routes (decision 457).
    /// </summary>
    internal int ObjectsIn(int left, int top, int width, int height, ref MapObject[] into)
    {
        // The placed objects are sorted by row of milli-tiles: the first at or past the rectangle's first row.
        int low = 0,
            high = _placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_placed[middle].At.Y < top * TileSize)
                low = middle + 1;
            else
                high = middle;
        }
        var count = 0;
        for (var i = low; i < _placed.Length && _placed[i].At.Y < (top + height) * TileSize; i++)
        {
            var x = _placed[i].At.X / TileSize;
            if (x < left || x >= left + width)
                continue;
            if (count == into.Length)
                Array.Resize(ref into, Math.Max(4, into.Length * 2)); // grown once to the most a band holds
            into[count++] = new MapObject(new MapPoint(_placed[i].At.X, _placed[i].At.Y), _placed[i].Entry);
        }
        return count;
    }

    /// <summary>
    /// The first object placed on the map, in its order, whose shapes cut tile (<paramref name="x"/>,
    /// <paramref name="y"/>) into its sub-tiles, a building's when <paramref name="building"/> says so, a tree's or a
    /// boulder's otherwise; null for none. A shape cuts a tile as the routes have it (decisions 462 and 465,
    /// <see cref="Footprint.Cuts"/>): it covers the centre of one of its sub-tiles or its own. What <c>At</c> answers
    /// (#382), read-only and allocating nothing: only the objects standing within the shapes' reach of the tile are
    /// looked at, once a footprint is known to cut it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    internal PlacedObject? Covering(int x, int y, bool building)
    {
        if (!Masked(Index(x, y)))
            return null; // no footprint cuts it: a mask, even of 0, is kept for every tile one cuts
        long left = ((long)x * TileSize) - _shapeReach,
            top = ((long)y * TileSize) - _shapeReach,
            right = ((long)(x + 1) * TileSize) + _shapeReach,
            bottom = ((long)(y + 1) * TileSize) + _shapeReach;
        // The placed objects are sorted by row of milli-tiles: the first at or past the reach's top.
        int low = 0,
            high = _placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_placed[middle].At.Y < top)
                low = middle + 1;
            else
                high = middle;
        }
        for (var i = low; i < _placed.Length && _placed[i].At.Y <= bottom; i++)
        {
            var placed = _placed[i];
            if (
                placed.At.X >= left
                && placed.At.X <= right
                && Objects.IsBuilding(placed.Entry) == building
                && Objects.Shapes(placed.Entry) is { } shapes
                && Cuts(shapes, placed.At, x, y)
            )
            {
                return placed;
            }
        }
        return null;
    }

    // Whether `shapes` standing at `at` cut tile (x, y): they cover the centre of one of its sub-tiles, floored to the
    // milli-tile, or of the tile itself, as Footprints.Of finds the tiles it cuts (decisions 444, 461 and 465).
    private bool Cuts(Shapes shapes, Position at, int x, int y)
    {
        var point = (at.X, at.Y);
        if (Footprints.Near(shapes, point, ((x * TileSize) + (TileSize / 2), (y * TileSize) + (TileSize / 2)), 0))
            return true;
        var n = SubTiles;
        for (var sy = 0; sy < n; sy++)
        {
            var centreY = (y * TileSize) + ((2 * sy) + 1) * TileSize / (2 * n);
            for (var sx = 0; sx < n; sx++)
            {
                var centreX = (x * TileSize) + ((2 * sx) + 1) * TileSize / (2 * n);
                if (Footprints.Near(shapes, point, (centreX, centreY), 0))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// What the map's objects are, for its routes (m5b, decision 457): <see cref="SubTiles"/> a side, each map
    /// object's shapes by its place among <see cref="Objects"/>, none for one without, and each route kind's radius,
    /// its body's (decision 474), what the routes grow the shapes, the tiles it can't cross and the map's edge by. The
    /// buildings' kinds after the map objects', so a building is placed on the routes as one is (#280), unless
    /// <paramref name="buildings"/> says not: a map file of the Mosaic library's tests holds its map objects alone.
    /// </summary>
    internal MapGround Ground(bool buildings = true)
    {
        var kinds = new Shapes[buildings ? Objects.Count : Objects.MapObjects];
        for (var place = 0; place < kinds.Length; place++)
            kinds[place] = Objects.Shapes(place) ?? Shapes.None;
        return new MapGround(SubTiles, kinds, Terrains.Radii());
    }

    /// <summary>
    /// Each tile's mask, row by row, for the map's routes; none when no tile has one. A tile cut by its centre alone has
    /// 0 (decision 465): the routes cut it themselves.
    /// </summary>
    internal ulong[] Masks()
    {
        if (_maskedTiles.Length == 0)
            return [];
        var masks = new ulong[_tiles.LongLength];
        for (var i = 0; i < _maskedTiles.Length; i++)
            masks[_maskedTiles[i]] = _masks[i];
        return masks;
    }

    /// <summary>Every map object placed on the map, for its routes, by where it stands, row by row.</summary>
    internal MapObject[] MapObjects()
    {
        var objects = new MapObject[_placed.Length];
        for (var i = 0; i < objects.Length; i++)
            objects[i] = new MapObject(new MapPoint(_placed[i].At.X, _placed[i].At.Y), _placed[i].Entry);
        return objects;
    }

    /// <summary>
    /// True when the route kind at place <paramref name="kind"/> (decision 474) crosses some tile of the map: where an
    /// order for a unit of it can lead, and a unit of it stand. False for a place that's no kind's.
    /// </summary>
    internal bool Crossable(int kind) => (uint)kind < (uint)_crossable.Length && _crossable[kind];

    /// <summary>Tiles a side.</summary>
    public int Size { get; }

    /// <summary>
    /// True for a map read from a file (<see cref="MessyMapFile"/>, decision 490): every <see cref="SetTerrain"/> is
    /// rejected, its terrains being the file's costs and not the data's, which no save or fresh build could name.
    /// </summary>
    public bool ReadOnly { get; init; }

    /// <summary>The terrains a tile can be, and what crossing each costs each kind of movement.</summary>
    public MessyTerrains Terrains { get; }

    /// <summary>
    /// Every tile's terrain, row by row: tile <c>(x, y)</c> at <c>y * Size + x</c>, each a place in
    /// <see cref="Terrains"/>, whose <see cref="MessyTerrains.Keys"/> gives its key: what a presenter's map
    /// is pushed whole (decision 506).
    /// </summary>
    public ReadOnlySpan<byte> Tiles => _tiles;

    /// <summary>Tile <c>(x, y)</c>'s terrain: its place in <see cref="Terrains"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int At(int x, int y) => _tiles[Index(x, y)];

    // Tile (x, y)'s place row by row.
    private int Index(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Size);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Size);
        return (y * Size) + x;
    }

    /// <summary>
    /// What crossing tile <c>(x, y)</c> costs the route kind at place <paramref name="kind"/>, its kind of movement's
    /// cost (decisions 425 and 474); 0 when it can't cross it, and where its body's radius closes the tile whole
    /// (<see cref="Closed(int, int, int)"/>). A tile with a mask: under JPSW 0, crossed by nothing whole (decision 433);
    /// under the Mosaic its terrain's, crossed at its open sub-tiles alone, and 0 where it blocks or the radius closes
    /// every one (decision 460): <see cref="Cost(int, Position)"/> says a point's.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int Cost(int kind, int x, int y) => TileCost(kind, Index(x, y));

    /// <summary>
    /// What crossing where <paramref name="point"/> is, a point of the map, costs the kind at place
    /// <paramref name="kind"/>; 0 when it can't cross it: under the Mosaic, on a tile with a mask, by its sub-tile
    /// (decision 460), else by its tile.
    /// </summary>
    internal int Cost(int kind, Position point) => CellCost(kind, CellOf(point, 0, 0));

    /// <summary>
    /// The cell <paramref name="point"/>, a point of the map, is on, going along x by the sign of
    /// <paramref name="alongX"/> and along y by that of <paramref name="alongY"/>: on an edge, the cell before it along
    /// an axis it goes down on. A tile; under the Mosaic, on a tile with a mask, its sub-tile (decision 460), what a
    /// walk steps through one at a time.
    /// </summary>
    internal Cell CellOf(Position point, long alongX, long alongY)
    {
        int x = point.X / TileSize,
            y = point.Y / TileSize;
        if (alongX < 0 && point.X % TileSize == 0)
            x--;
        if (alongY < 0 && point.Y % TileSize == 0)
            y--;
        var tile = (y * Size) + x;
        if (!BySubTile || x < 0 || y < 0 || !Masked(tile))
            return new Cell(x * TileSize, y * TileSize, TileSize);
        var side = TileSize / SubTiles;
        int intoX = point.X - (x * TileSize),
            intoY = point.Y - (y * TileSize);
        int across = intoX / side,
            down = intoY / side;
        if (alongX < 0 && intoX % side == 0)
            across--;
        if (alongY < 0 && intoY % side == 0)
            down--;
        across = Math.Clamp(across, 0, SubTiles - 1);
        down = Math.Clamp(down, 0, SubTiles - 1);
        return new Cell((x * TileSize) + (across * side), (y * TileSize) + (down * side), side);
    }

    /// <summary>
    /// What crossing <paramref name="cell"/>, one of the map's (<see cref="CellOf"/>), costs the kind at place
    /// <paramref name="kind"/>: a tile's as <see cref="Cost(int, int, int)"/> says, a sub-tile's its tile's terrain's,
    /// 0 where it's blocked.
    /// </summary>
    internal int CellCost(int kind, Cell cell)
    {
        if (cell.Left < 0 || cell.Top < 0)
            return 0; // before the map's first tile: no cell of it
        var tile = ((cell.Top / TileSize) * Size) + (cell.Left / TileSize);
        if (cell.Side == TileSize)
            return TileCost(kind, tile);
        var side = cell.Side;
        int across = (cell.Left % TileSize) / side,
            down = (cell.Top % TileSize) / side;
        var blocked = ((MaskOf(tile) | Closed(kind, tile)) & TileMasks.Bit(SubTiles, across, down)) != 0;
        return blocked ? 0 : Terrains.Cost(kind, _tiles[tile]);
    }

    /// <summary>
    /// The centre of the cell <paramref name="point"/> is on (<see cref="CellOf"/>), in milli-tiles, a sub-tile's
    /// floored: where a route the search finds from <paramref name="point"/> begins (decisions 431 and 460).
    /// </summary>
    internal Position CellCentre(Position point)
    {
        var cell = CellOf(point, 0, 0);
        return new Position(cell.Left + (cell.Side / 2), cell.Top + (cell.Side / 2));
    }

    /// <summary>True when the point, in milli-tiles, is on the map.</summary>
    public bool Holds(Position point) =>
        point.X >= 0 && point.Y >= 0 && point.X < Size * TileSize && point.Y < Size * TileSize;

    /// <summary>
    /// Out of every 100 tiles, what the throwaway generator gives each terrain, by its key (decisions 412 and 425),
    /// in the order it draws them: tuning for a generator the camp's own replaces, so kept here and not in the data.
    /// </summary>
    internal static ReadOnlySpan<(string Terrain, int Share)> Shares => GeneratorShares;

    private static readonly (string Terrain, int Share)[] GeneratorShares =
    [
        ("grass", 60),
        ("dirt", 25),
        ("water", 8),
        ("rock", 7),
    ];

    /// <summary>
    /// Out of every 100 tiles any unit can stand on, what the throwaway generator places on each, by the map object's
    /// key (decision 437), in the order it draws them, each standing anywhere on its tile (decision 444): tuning for a generator the camp's own replaces, which keeps the
    /// shares, so kept here and not in the data.
    /// </summary>
    internal static ReadOnlySpan<(string Object, int Share)> Placing => GeneratorPlacing;

    private static readonly (string Object, int Share)[] GeneratorPlacing = [("tree", 5), ("boulder", 1)];

    /// <summary>
    /// The throwaway generator (decision 412): each tile, row by row, a terrain drawn from <paramref name="random"/>, 60 %
    /// grass, 25 % dirt, 8 % water and 7 % rock; then, from the same stream, each tile any unit can stand on, row by
    /// row, a tree on 5 % of them and a boulder on 1 % (decision 437), each standing at a point of its tile drawn from
    /// the stream too and blocking what its shapes cover there (decision 444). The camp's Wave Function Collapse kernel
    /// replaces it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data has no terrain of one of those keys, or more terrains than a tile tells apart, or no map object of one of those keys with a footprint: its <c>check</c> says so first.</exception>
    internal static MessyMap Generate(MessyTerrains terrains, MessyObjects objects, int size, SimRandom random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        if (terrains.Count > MessyTerrains.MaxCount)
        {
            throw new InvalidOperationException(
                $"The data has {terrains.Count} terrains: a map tells at most {MessyTerrains.MaxCount} apart."
            );
        }
        // Each share's upper bound among the 100, and its terrain's place.
        var drawn = new (int Below, byte Place)[Shares.Length];
        var below = 0;
        for (var i = 0; i < Shares.Length; i++)
        {
            var place = terrains.Place(Shares[i].Terrain);
            if (place < 0)
            {
                throw new InvalidOperationException(
                    $"The map's generator gives tiles `{Shares[i].Terrain}` (decision 412), which the data's `terrains:` doesn't have."
                );
            }
            below += Shares[i].Share;
            drawn[i] = (below, (byte)place);
        }
        var tiles = new byte[(long)size * size];
        for (var i = 0L; i < tiles.LongLength; i++)
        {
            var roll = random.Next(100);
            var pick = 0;
            while (pick < drawn.Length - 1 && roll >= drawn[pick].Below)
                pick++;
            tiles[i] = drawn[pick].Place;
        }
        return Place(new MessyMap(terrains, size, tiles), objects, random);
    }

    // The generator's map objects placed on `bare`, a map with none (decisions 437 and 444): on each tile any unit can
    // stand on, row by row, one drawn from `random` by its share, or none; then, for one placed, where on the tile it
    // stands, a milli-tile along x then one along y, drawn from the same stream, so the draws come in a fixed order.
    private static MessyMap Place(MessyMap bare, MessyObjects objects, SimRandom random)
    {
        var drawn = new (int Below, int Place)[Placing.Length];
        var below = 0;
        for (var i = 0; i < Placing.Length; i++)
        {
            var place = objects.Place(Placing[i].Object);
            if (place < 0 || objects.Shapes(place) is null)
            {
                throw new InvalidOperationException(
                    $"The map's generator places `{Placing[i].Object}` (decision 437), which the data's `map_objects:` doesn't have, or has no entry in `footprints:` (decision 441)."
                );
            }
            below += Placing[i].Share;
            drawn[i] = (below, place);
        }
        var placed = new List<PlacedObject>();
        for (var i = 0; i < bare._tiles.Length; i++)
        {
            if (!bare.AnyoneStands(i))
                continue;
            var roll = random.Next(100);
            for (var pick = 0; pick < drawn.Length; pick++)
            {
                if (roll < drawn[pick].Below)
                {
                    int x = ((i % bare.Size) * TileSize) + random.Next(TileSize),
                        y = ((i / bare.Size) * TileSize) + random.Next(TileSize);
                    placed.Add(new PlacedObject(new Position(x, y), drawn[pick].Place));
                    break;
                }
            }
        }
        return new MessyMap(bare.Terrains, bare.Size, bare._tiles, objects, [.. placed]);
    }

    // True for a tile every route kind crosses whole, its centre open to each one's radius (decision 474): where any
    // unit can stand.
    private bool AnyoneStands(int tile)
    {
        for (var kind = 0; kind < Terrains.Kinds; kind++)
        {
            if (WholeCost(kind, tile) == 0 || Closed(kind, tile) != 0)
                return false;
        }
        return Terrains.Kinds > 0;
    }

    /// <summary>
    /// Where <paramref name="count"/> units start (Messy's rule, as <see cref="MessyStart"/> is): on tiles any of them
    /// can stand on, those every kind of movement in use crosses, near the centre, one a tile. The <c>2 × count</c>
    /// such tiles nearest the centre tile, by distance then row then column, shuffled with <paramref name="random"/>;
    /// the first <paramref name="count"/> of them, each tile's centre point.
    /// </summary>
    /// <exception cref="InvalidOperationException">The map has fewer such tiles than units.</exception>
    internal Position[] Starts(int count, SimRandom random)
    {
        var walkable = 0;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (AnyoneStands(i))
                walkable++;
        }
        if (walkable < count)
        {
            throw new InvalidOperationException(
                $"The map has {walkable} walkable tiles for {count} units: make `map.size` bigger."
            );
        }
        var keys = new long[walkable];
        var at = 0;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (AnyoneStands(i))
                keys[at++] = StartKey(i);
        }
        Array.Sort(keys);
        var near = (int)Math.Min(walkable, 2L * count);
        for (var i = near - 1; i > 0; i--) // Fisher-Yates, from the last
        {
            var j = random.Next(i + 1);
            (keys[i], keys[j]) = (keys[j], keys[i]);
        }
        var starts = new Position[count];
        for (var i = 0; i < count; i++)
            starts[i] = Centre(TileOfKey(keys[i]));
        return starts;
    }

    // A tile any unit can stand on, by its distance to the centre tile, then its place row by row: one key each, so a
    // sort breaks every tie (D5), the nearest the centre first.
    private long StartKey(int tile)
    {
        var centre = Size / 2;
        long dx = (tile % Size) - centre,
            dy = (tile / Size) - centre;
        return (((dx * dx) + (dy * dy)) * _tiles.Length) + tile;
    }

    private int TileOfKey(long key) => (int)(key % _tiles.Length);

    private Position Centre(int tile) => Centre(tile % Size, tile / Size);

    /// <summary>
    /// Where a mobile unit spawned in play is placed among (#108): the centres of the two tiles any unit can stand on
    /// nearest the centre, by distance then row then column, as one starting unit's are drawn among
    /// (<see cref="Starts"/>); one when the map has one such tile, none when it has none, where such a unit stays
    /// nowhere. Found in one pass, no sort: a start sorts every such tile, once.
    /// </summary>
    internal Position[] SpawnPlaces()
    {
        long first = long.MaxValue,
            second = long.MaxValue;
        for (var i = 0; i < _tiles.Length; i++)
        {
            if (!AnyoneStands(i))
                continue;
            var key = StartKey(i);
            if (key < first)
                (first, second) = (key, first);
            else if (key < second)
                second = key;
        }
        return first == long.MaxValue ? []
            : second == long.MaxValue ? [Centre(TileOfKey(first))]
            : [Centre(TileOfKey(first)), Centre(TileOfKey(second))];
    }

    /// <summary>
    /// True when <see cref="SpawnPlaces"/> may no longer be <paramref name="places"/>, which they were before the
    /// tiles of a rectangle whole on the map changed: one of them is in it, or a tile of it any unit can stand on is
    /// nearer the centre than the further of them, or there were fewer than two. So an edit away from the centre
    /// costs no pass over the map.
    /// </summary>
    internal bool SpawnPlacesChanged(ReadOnlySpan<Position> places, int left, int top, int width, int height)
    {
        var furthest = long.MinValue;
        foreach (var place in places)
        {
            int x = place.X / TileSize,
                y = place.Y / TileSize;
            if (x >= left && x < left + width && y >= top && y < top + height)
                return true;
            furthest = Math.Max(furthest, StartKey((y * Size) + x));
        }
        for (var y = top; y < top + height; y++)
        {
            for (var x = left; x < left + width; x++)
            {
                var tile = (y * Size) + x;
                if (AnyoneStands(tile) && (places.Length < 2 || StartKey(tile) < furthest))
                    return true;
            }
        }
        return false;
    }

    /// <summary>The centre point of tile <c>(x, y)</c>, in milli-tiles.</summary>
    public static Position Centre(int x, int y) =>
        new((x * TileSize) + (TileSize / 2), (y * TileSize) + (TileSize / 2));

    /// <summary>The place row by row of the tile <paramref name="point"/> is on, which is on the map.</summary>
    internal int TileOf(Position point) => ((point.Y / TileSize) * Size) + (point.X / TileSize);

    /// <summary>
    /// What crossing each tile costs the route kind at place <paramref name="kind"/> (decisions 425 and 474), row by
    /// row, 0 for a tile it can't cross or its body's radius closes whole: a presenter's overlay, and a test's
    /// reference.
    /// </summary>
    internal byte[] Costs(int kind)
    {
        var costs = new byte[_tiles.Length];
        for (var i = 0; i < costs.Length; i++)
            costs[i] = (byte)TileCost(kind, i);
        return costs;
    }

    /// <summary>
    /// What the map's routes are made from (#228, <c>SystemSetup.Map</c>): what crossing each tile costs each kind of
    /// movement some route kind moves by, a kind of movement's tiles after another's, each row by row, its first route
    /// kind's of <paramref name="firsts"/> (<see cref="MessyTerrains.RouteMovements"/>): its terrain's, 0 for a tile
    /// it can't cross. A tile under a mask is costed as any, as <see cref="Costs()"/> has it.
    /// </summary>
    internal byte[] Costs(ReadOnlySpan<int> firsts)
    {
        var costs = new byte[(long)firsts.Length * _tiles.Length];
        for (var movement = 0; movement < firsts.Length; movement++)
        {
            var first = (long)movement * _tiles.Length;
            for (var i = 0; i < _tiles.Length; i++)
                costs[first + i] = (byte)Terrains.Cost(firsts[movement], _tiles[i]);
        }
        return costs;
    }

    /// <summary>
    /// What the map's routes are made from (decision 429, <c>SystemSetup.Map</c>): what crossing each tile costs
    /// each kind of movement, a kind's tiles after another's in <see cref="MessyTerrains.Moves"/>' order, each
    /// kind's row by row: its terrain's, 0 for a tile it can't cross, and on every tile for a kind no unit moves by,
    /// which then costs the routes next to nothing. A tile under a mask is costed as any: its masks
    /// (<see cref="Masks()"/>) say which sub-tiles the Mosaic leaves out, and JPSW blocks it whole (decision 433).
    /// </summary>
    internal byte[] Costs()
    {
        var kinds = Terrains.Kinds;
        var costs = new byte[(long)kinds * _tiles.Length];
        for (var kind = 0; kind < kinds; kind++)
        {
            if (!Terrains.Used(kind))
                continue;
            var first = (long)kind * _tiles.Length;
            for (var i = 0; i < _tiles.Length; i++)
                costs[first + i] = (byte)Terrains.Cost(kind, _tiles[i]);
        }
        return costs;
    }

    /// <summary>
    /// Where a unit moving by the kind at place <paramref name="kind"/>, sent to <paramref name="point"/>, goes
    /// (decision 374, "Exact destinations"; decision 416's note, #108): the point itself where it can cross it;
    /// anywhere else, the nearest point of the tile it can cross whose nearest point is nearest the point, in
    /// milli-tiles, ties to the lower row, then the lower column. So a click at x = 10.999 on a blocked tile 10 goes
    /// to tile 11, a milli-tile away, not to tile 9. Under the Mosaic a tile with a mask is crossed at its open
    /// sub-tiles, each as a tile would be, its own tile's among them (decisions 440 and 460): a click on a trunk goes
    /// to the nearest free sub-tile. There, as anywhere objects stand, a point the walk can't come to in a straight
    /// line from its cell's centre, a shape covering it or lying between (decision 454: no line touches a shape), is
    /// that centre instead, the nearest place it can reach (decision 440). Null when it can cross no tile. The point
    /// may be off the map, where a load onto a smaller one leaves a unit (<see cref="MovementSystem.Repair"/>).
    /// </summary>
    internal Position? Reachable(int kind, Position point) =>
        NearestPlace(kind, point) is { } nearest ? ComeTo(kind, nearest) : null;

    // `at`, or its cell's centre when no straight line comes to it from there (`Reachable`).
    private Position ComeTo(int kind, Position at)
    {
        if (!AsksLines(kind))
            return at;
        var centre = CellCentre(at);
        return LineClear(kind, centre, at) ? at : centre;
    }

    // `Reachable`'s point before `ComeTo`: the point, or the nearest point of a tile or open sub-tile it crosses.
    private Position? NearestPlace(int kind, Position point)
    {
        if (!Crossable(kind))
            return null; // nowhere to go, known at once: no search of the whole map for each order
        int x = TileAlong(point.X),
            y = TileAlong(point.Y);
        if (Holds(point) && Cost(kind, point) != 0)
            return point;
        // How far outside the map the point's tile is, in tiles along x or y, 0 on it: no tile of the map is nearer,
        // and every one is less than that and a side away.
        var outside = Math.Max(Math.Max(-x, x - (Size - 1)), Math.Max(-y, y - (Size - 1)));
        outside = Math.Max(0, outside);
        // Ring by ring round the point's tile: a tile at ring r is r tiles away along one axis at least, so its
        // nearest point is r − 1 tiles and a milli-tile off at the least, and once that's past the best found, no
        // later ring beats it.
        var best = new Nearest(-1, long.MaxValue, point);
        if (outside == 0)
            Nearer(kind, point, x, y, ref best); // its own tile's open sub-tiles, under the Mosaic
        for (var ring = Math.Max(1, outside); ring < Size + outside; ring++)
        {
            var least = ((long)(ring - 1) * TileSize) + 1;
            if (least * least > best.Distance)
                break;
            for (var ty = Math.Max(0, y - ring); ty <= Math.Min(Size - 1, y + ring); ty++)
            {
                if (Math.Abs(ty - y) == ring)
                {
                    // The ring's top or bottom row, whole, as far as the map goes.
                    for (var tx = Math.Max(0, x - ring); tx <= Math.Min(Size - 1, x + ring); tx++)
                        Nearer(kind, point, tx, ty, ref best);
                }
                else
                {
                    // Its other rows at its two ends only: inside was searched already.
                    if (x - ring >= 0 && x - ring < Size)
                        Nearer(kind, point, x - ring, ty, ref best);
                    if (x + ring >= 0 && x + ring < Size)
                        Nearer(kind, point, x + ring, ty, ref best);
                }
            }
        }
        return best.Key < 0 ? null : best.Point;
    }

    // The best place found so far for `Reachable`: its tile's place row by row times 64 and its sub-tile's in it, its
    // squared distance in milli-tiles, and its point.
    private record struct Nearest(long Key, long Distance, Position Point);

    // The point of the square from (`left`, `top`) of `side` milli-tiles nearest `point`: each coordinate held within.
    private static Position NearestIn(int left, int top, int side, Position point) =>
        new(Math.Clamp(point.X, left, left + side - 1), Math.Clamp(point.Y, top, top + side - 1));

    // Tile (tx, ty) of the map kept as the best when the kind at `kind` crosses it and its nearest point is nearer
    // `point` than the best so far's, in milli-tiles, or as near and before it row by row; under the Mosaic, a tile
    // with a mask by each of its open sub-tiles, row by row.
    private void Nearer(int kind, Position point, int tx, int ty, ref Nearest best)
    {
        var index = (ty * Size) + tx;
        if (TileCost(kind, index) == 0)
            return;
        if (!BySubTile || !Masked(index))
        {
            Keep(NearestIn(tx * TileSize, ty * TileSize, TileSize, point), (long)index * 64, point, ref best);
            return;
        }
        var mask = MaskOf(index) | Closed(kind, index); // decision 474: what the kind's radius closes too
        var side = TileSize / SubTiles;
        for (var down = 0; down < SubTiles; down++)
        {
            for (var across = 0; across < SubTiles; across++)
            {
                if ((mask & TileMasks.Bit(SubTiles, across, down)) != 0)
                    continue;
                var nearest = NearestIn(
                    (tx * TileSize) + (across * side),
                    (ty * TileSize) + (down * side),
                    side,
                    point
                );
                Keep(nearest, ((long)index * 64) + (down * SubTiles) + across, point, ref best);
            }
        }
    }

    // `nearest`, of the place `key`, kept as the best when it's nearer `point` than the best so far, or as near and
    // before it.
    private static void Keep(Position nearest, long key, Position point, ref Nearest best)
    {
        long dx = (long)nearest.X - point.X,
            dy = (long)nearest.Y - point.Y;
        var distance = (dx * dx) + (dy * dy);
        if (distance < best.Distance || (distance == best.Distance && key < best.Key))
            best = new Nearest(key, distance, nearest);
    }

    // The tile a coordinate in milli-tiles is on along its axis, floored: below 0 off the map's start.
    private static int TileAlong(int milliTiles) =>
        milliTiles >= 0 ? milliTiles / TileSize : ((milliTiles + 1) / TileSize) - 1;
}

/// <summary>
/// A cell of the map a walk steps through one at a time (decision 460): a tile, or under the Mosaic a sub-tile of a tile
/// with a mask, its first corner and its side in milli-tiles.
/// </summary>
/// <param name="Left">Its first column of milli-tiles.</param>
/// <param name="Top">Its first row of milli-tiles.</param>
/// <param name="Side">Its side, in milli-tiles: <see cref="MessyMap.TileSize"/> for a tile.</param>
internal readonly record struct Cell(int Left, int Top, int Side);
