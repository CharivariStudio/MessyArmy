using Loum.Values;

namespace Messy.Game;

/// <summary>
/// What a body's radius closes of the map (decision 474), for each route kind with one, exactly as the routes close it
/// (decision 462): a cell, a whole tile or a cut tile's open sub-tile, whose centre, floored to the milli-tile, lies
/// within the radius of a placed map object's shape, touching counting, or nearer than the radius to a tile the kind
/// can't cross or past the map's edge, touching allowed. So an order, an edit's and a load's moves and the walk judge
/// a point where the routes do, and never set a unit on a cell no route leaves (decision 466's note).
/// </summary>
public sealed partial class MessyMap
{
    // By route kind: the cells its radius closes; none for a kind of radius 0, which closes nothing.
    private readonly Closures?[] _closures;

    // By map object, the furthest a vertex of its shapes lies from its point, either way, in milli-tiles.
    private readonly int[] _shapeReaches;

    // The furthest of those of the kinds placed (`Reach`): a kind never placed widens no cell's look.
    private int _shapeReach;

    /// <summary>
    /// The sub-tiles of tile <c>(x, y)</c> the radius of the route kind at place <paramref name="kind"/> closes
    /// (decision 474), as the routes close them, <see cref="SubTiles"/> a side as a mask is (<see cref="TileMasks.Bit"/>):
    /// on a tile a footprint cuts, each open sub-tile closed; on a whole tile, every one when it closes the tile; 0 for
    /// none, a kind of radius 0, and a tile the kind can't cross. What a presenter's debug view hatches beside the
    /// blocked sub-tiles.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Closed(int kind, int x, int y)
    {
        var tile = Index(x, y);
        var closed = Closed(kind, tile);
        return closed != 0 && !Masked(tile) ? _full : closed;
    }

    // The cells of the tile at `tile`, row by row, the radius of the route kind at `kind` closes: `Closed`'s bits.
    private ulong Closed(int kind, int tile) =>
        (uint)kind < (uint)_closures.Length && _closures[kind] is { } closures ? closures.Of(tile) : 0;

    // By place, the furthest a vertex of `objects`' shapes lies from its object's point, either way.
    private static int[] ShapeReaches(MessyObjects objects)
    {
        var reaches = new int[objects.Count];
        for (var place = 0; place < objects.Count; place++)
        {
            var reach = 0;
            var shapes = objects.Shapes(place) ?? Shapes.None;
            for (var shape = 0; shape < shapes.Count; shape++)
            {
                foreach (var ring in shapes[shape])
                {
                    foreach (var (x, y) in ring)
                        reach = Math.Max(reach, Math.Max(Math.Abs(x), Math.Abs(y)));
                }
            }
            reaches[place] = reach;
        }
        return reaches;
    }

    // Every route kind's closed cells over the whole map, at its making: the tiles a shape's box grown by the radius
    // meets, and those round a tile the kind can't cross or the map's edge, looked at; no other can be closed.
    private Closures?[] CloseAll()
    {
        var closures = new Closures?[Terrains.Kinds];
        for (var kind = 0; kind < closures.Length; kind++)
        {
            var radius = Terrains.Radius(kind);
            if (radius == 0)
                continue;
            var looked = new bool[_tiles.Length];
            foreach (var placed in _placed)
            {
                var grown = _shapeReach + radius;
                MarkTiles(looked, placed.At.X - grown, placed.At.Y - grown, placed.At.X + grown, placed.At.Y + grown);
            }
            for (var tile = 0; tile < _tiles.Length; tile++)
            {
                if (looked[tile] || !Rough(kind, tile % Size, tile / Size))
                    continue;
                looked[tile] = true;
            }
            var found = new List<(int Tile, ulong Mask)>();
            for (var tile = 0; tile < _tiles.Length; tile++)
            {
                if (looked[tile] && CellsClosed(kind, radius, tile) is var mask and not 0)
                    found.Add((tile, mask));
            }
            closures[kind] = new Closures(_tiles.Length, found);
        }
        return closures;
    }

    // Each kind's closed cells looked at again on the tiles from (left, top) to (right, bottom), both in, clipped to
    // the map: what an edit of their terrain changes, and those round them.
    private void Reclose(int left, int top, int right, int bottom)
    {
        (left, top) = (Math.Max(0, left), Math.Max(0, top));
        (right, bottom) = (Math.Min(Size - 1, right), Math.Min(Size - 1, bottom));
        for (var kind = 0; kind < _closures.Length; kind++)
        {
            if (_closures[kind] is not { } closures)
                continue;
            var radius = Terrains.Radius(kind);
            var found = new List<(int Tile, ulong Mask)>();
            foreach (var (tile, mask) in closures.Entries())
            {
                int x = tile % Size,
                    y = tile / Size;
                if (x < left || x > right || y < top || y > bottom)
                    found.Add((tile, mask));
            }
            for (var y = top; y <= bottom; y++)
            {
                for (var x = left; x <= right; x++)
                {
                    var tile = (y * Size) + x;
                    if (CellsClosed(kind, radius, tile) is var mask and not 0)
                        found.Add((tile, mask));
                }
            }
            found.Sort(static (a, b) => a.Tile.CompareTo(b.Tile)); // each tile once
            _closures[kind] = new Closures(_tiles.Length, found);
        }
    }

    // The tiles a box of milli-tiles, from (left, top) to (right, bottom), meets, marked in `looked`, clipped to the map.
    private void MarkTiles(bool[] looked, long left, long top, long right, long bottom)
    {
        int fromX = (int)Math.Max(0, left / TileSize),
            fromY = (int)Math.Max(0, top / TileSize),
            toX = (int)Math.Min(Size - 1, right / TileSize),
            toY = (int)Math.Min(Size - 1, bottom / TileSize);
        for (var y = fromY; y <= toY; y++)
        {
            for (var x = fromX; x <= toX; x++)
                looked[(y * Size) + x] = true;
        }
    }

    // True when a tile the route kind at `kind` can't cross, or one past the map's edge, is among the three by three
    // round tile (x, y): where its radius, a tile at most, can close a cell of it.
    private bool Rough(int kind, int x, int y)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (Obstacle(kind, x + dx, y + dy))
                    return true;
            }
        }
        return false;
    }

    // True when tile (x, y), which may be past the map's edge, is one the route kind at `kind` can't cross by its
    // terrain: past the edge, or of a terrain its kind of movement doesn't cross.
    private bool Obstacle(int kind, int x, int y) =>
        x < 0 || y < 0 || x >= Size || y >= Size || Terrains.Cost(kind, _tiles[(y * Size) + x]) == 0;

    // The cells of the tile at `tile` a radius of `radius` closes to the route kind at `kind`: bit 0 for a whole tile,
    // each open sub-tile's bit for a cut one; 0 on a tile it can't cross.
    private ulong CellsClosed(int kind, int radius, int tile)
    {
        int x = tile % Size,
            y = tile / Size;
        if (Obstacle(kind, x, y))
            return 0;
        if (!Masked(tile))
            return ClosedAt(kind, radius, x, y, Centre(x, y)) ? 1UL : 0;
        var mask = MaskOf(tile);
        var side = TileSize / SubTiles;
        ulong closed = 0;
        for (var down = 0; down < SubTiles; down++)
        {
            for (var across = 0; across < SubTiles; across++)
            {
                var bit = TileMasks.Bit(SubTiles, across, down);
                if ((mask & bit) != 0)
                    continue; // blocked already
                var centre = new Position(
                    (x * TileSize) + (across * side) + (side / 2),
                    (y * TileSize) + (down * side) + (side / 2)
                );
                if (ClosedAt(kind, radius, x, y, centre))
                    closed |= bit;
            }
        }
        return closed;
    }

    // True when a cell's centre `point`, on tile (x, y), is closed to the route kind at `kind` by a radius of `radius`:
    // within it of a placed object's shape, touching counting (decision 462), or nearer than it to a tile the kind
    // can't cross or past the map's edge on the three by three round its tile, touching allowed (decision 474).
    private bool ClosedAt(int kind, int radius, int x, int y, Position point)
    {
        var squared = (long)radius * radius;
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (!Obstacle(kind, x + dx, y + dy))
                    continue;
                long left = (x + dx) * (long)TileSize,
                    top = (y + dy) * (long)TileSize;
                long across = Math.Max(Math.Max(left - point.X, 0), point.X - (left + TileSize)),
                    down = Math.Max(Math.Max(top - point.Y, 0), point.Y - (top + TileSize));
                if ((across * across) + (down * down) < squared)
                    return true;
            }
        }
        return ShapeNear(point, radius);
    }

    // True when a placed object's shape covers `point` or comes within `radius` of it, touching counting.
    private bool ShapeNear(Position point, int radius)
    {
        var grown = _shapeReach + radius;
        // The placed objects are sorted by row of milli-tiles: the first whose point is at or past the reach above.
        int low = 0,
            high = _placed.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_placed[middle].At.Y < point.Y - grown)
                low = middle + 1;
            else
                high = middle;
        }
        for (var i = low; i < _placed.Length && _placed[i].At.Y <= point.Y + grown; i++)
        {
            var at = _placed[i].At;
            if (Math.Abs(at.X - point.X) > grown || Objects.Shapes(_placed[i].Entry) is not { } shapes)
                continue;
            if (Footprints.Near(shapes, (at.X, at.Y), (point.X, point.Y), radius))
                return true;
        }
        return false;
    }

    // One route kind's closed cells: each tile with one, sorted, its cells' bits beside it, and a bit a tile saying
    // which have some, read on every step of a walk.
    private sealed class Closures
    {
        private readonly int[] _tiles;
        private readonly ulong[] _masks;
        private readonly ulong[] _some;

        internal Closures(int tiles, List<(int Tile, ulong Mask)> found)
        {
            _tiles = new int[found.Count];
            _masks = new ulong[found.Count];
            _some = new ulong[(tiles + 63) / 64];
            for (var i = 0; i < found.Count; i++)
            {
                (_tiles[i], _masks[i]) = found[i];
                _some[found[i].Tile >> 6] |= 1UL << found[i].Tile;
            }
        }

        // The closed cells of the tile at `tile`: 0 for none.
        internal ulong Of(int tile) =>
            (uint)tile < (uint)(_some.Length * 64) && (_some[tile >> 6] & (1UL << tile)) != 0
                ? _masks[Array.BinarySearch(_tiles, tile)]
                : 0;

        // Each tile with a closed cell and its cells, in order.
        internal IEnumerable<(int Tile, ulong Mask)> Entries()
        {
            for (var i = 0; i < _tiles.Length; i++)
                yield return (_tiles[i], _masks[i]);
        }
    }
}
