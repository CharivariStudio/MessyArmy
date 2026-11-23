using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// A <see cref="Map"/> searched by the Mosaic (decisions 426 to 434), whichever kernel answers it while both run
/// (decision 478, #228): today's, <see cref="Mosaic"/> (<see cref="Search.Mosaic"/>), or the Mosaic library's,
/// <see cref="Mosaic2"/> (<see cref="Search.Mosaic2"/>), which answers every call the same, to the bit. What a debug
/// view (decision 434), the Dev check of an edit (decision 430) and a benchmark read of its tables, beside its routes.
/// </summary>
internal abstract class MosaicMap : Map
{
    /// <summary>What a tile's place is multiplied by in a leaf's number (<c>loum_mosaic.h</c>): room for its 8 by 8 sub-tiles at the most.</summary>
    public const int LeavesPerTile = Native.MosaicLeavesPerTile;

    /// <summary>No piece: what <see cref="Pieces"/> gives for a tile a kind doesn't cross.</summary>
    public const int NoPiece = Native.MosaicNoPiece;

    /// <summary>
    /// Tiles each way round a goal of the box a route is also searched in when its start lies inside (decisions 436
    /// and 447): its route answers where it costs no more than the portals' one.
    /// </summary>
    public const int BoxHalf = Native.MosaicBox;

    private protected MosaicMap(int width, int height, int kinds, int searches, MapGround ground)
        : base(width, height, kinds, searches, ground) { }

    /// <summary>
    /// The box the route <see cref="Map.Route"/> gives between two points was found in (decisions 436 and 447), for a
    /// debug view: its first and last tile each way, when the route is the one found in the square of
    /// <see cref="BoxHalf"/> tiles each way round <paramref name="goal"/>; null when it's the portals' route, or there's
    /// none. A search, as <see cref="Map.Route"/>'s.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public abstract (int Left, int Top, int Right, int Bottom)? Box(int kind, MapPoint from, MapPoint goal);

    /// <summary>
    /// What the last <see cref="Map.Edit(int, int, int, int, ReadOnlySpan{byte}, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject})"/> rebuilt of kind <paramref name="kind"/>'s tables (decision 432), for a
    /// benchmark and a dev build's eyes: how many storage tiles' tables were worked out again, what that took, and
    /// what's rebuilt whole took, the numbering, the regions' tree and the reach. Nothing before the first edit, or
    /// after one that changed no cost. The times are a clock's: nothing of the sim reads them.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public abstract (int Tiles, TimeSpan TilesTook, TimeSpan WholeTook) Rebuilt(int kind);

    /// <summary>
    /// Each storage tile's own hash for kind <paramref name="kind"/>, in tile order, the tile holding the map's tile
    /// <c>(x, y)</c> at <c>(y / StorageSide) × columns + x / StorageSide</c>: what <see cref="Map.TablesHash"/> mixes,
    /// each worked out again from the tile's tables as they stand. What a check compares a fresh build's with
    /// (decision 430): two mosaics of one map differ at the first storage tile whose tables do.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public abstract ulong[] StorageHashes(int kind);

    /// <summary>
    /// The costs the mosaic holds, as it was made from them and edited since: what <see cref="Fresh"/> makes a mosaic
    /// anew from, for a check (decision 430).
    /// </summary>
    public abstract byte[] Costs();

    /// <summary>
    /// What stands on the map as the mosaic holds it, made with it and edited since (m5b): each tile's mask, row by
    /// row, and the placed objects, in the order it holds them. What a mosaic is made anew from, with
    /// <see cref="Costs"/>, for a check (decision 430).
    /// </summary>
    public abstract (ulong[] Masks, MapObject[] Objects) Standing();

    /// <summary>
    /// The pieces of tile (<paramref name="x"/>, <paramref name="y"/>)'s leaves for kind <paramref name="kind"/>, for a
    /// debug view (m5b): how many leaves it is, 1 for a whole tile or <see cref="MapGround.SubTiles"/> squared; each
    /// leaf's piece into <paramref name="pieces"/> and its region's cost into <paramref name="costs"/>, as
    /// <see cref="Pieces"/> gives a tile's, by the leaf's place in the tile, as many as both hold.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's, the tile is off it, or the spans aren't the same length.</exception>
    public abstract int LeafPieces(int kind, int x, int y, Span<int> pieces, Span<byte> costs);

    /// <summary>
    /// Each tile's piece for kind <paramref name="kind"/>, row by row, for a debug view (decision 434): its number
    /// into <paramref name="pieces"/>, <see cref="NoPiece"/> for a tile the kind doesn't cross, and what its region
    /// costs to cross into <paramref name="costs"/>, 0 for such a tile. Both hold one a tile.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's, or a span doesn't hold one a tile.</exception>
    public abstract void Pieces(int kind, Span<int> pieces, Span<byte> costs);

    /// <summary>
    /// The portals of kind <paramref name="kind"/>, for a debug view (decision 434): each the step a route crosses
    /// between two pieces, its two leaves' centres, a sub-tile's floored to the milli-tile. Every one of them, by
    /// storage tile then by the lower leaf.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public (MapPoint From, MapPoint To)[] Portals(int kind)
    {
        Check(kind);
        var leaves = PortalLeaves(kind);
        var portals = new (MapPoint, MapPoint)[leaves.Length / 2];
        var masks = Standing().Masks;
        for (var i = 0; i < portals.Length; i++)
            portals[i] = (Centre(leaves[2 * i], masks), Centre(leaves[(2 * i) + 1], masks));
        return portals;
    }

    /// <summary>
    /// A mosaic of the same kernel, sides, kinds and ground made anew from <paramref name="costs"/>,
    /// <paramref name="masks"/> and <paramref name="objects"/>, as <see cref="Costs"/> and <see cref="Standing"/> read
    /// them, one search of it at a time: what the Dev check compares an edit with (decision 430).
    /// </summary>
    /// <exception cref="InsufficientMemoryException">Its memory can't be had.</exception>
    internal abstract MosaicMap Fresh(byte[] costs, ulong[] masks, MapObject[] objects);

    /// <summary>Every portal of kind <paramref name="kind"/>, a kind the map has, two leaves each (<c>loum_mosaic.h</c>).</summary>
    private protected abstract long[] PortalLeaves(int kind);

    /// <summary>Refuses a kind that isn't the map's, a tile off it, or spans that aren't the same length.</summary>
    private protected void CheckLeaves(int kind, int x, int y, ReadOnlySpan<int> pieces, ReadOnlySpan<byte> costs)
    {
        Check(kind);
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, pieces.Length, nameof(costs));
    }

    /// <summary>Refuses a kind that isn't the map's, or spans that don't hold one a tile.</summary>
    private protected void CheckPieces(int kind, ReadOnlySpan<int> pieces, ReadOnlySpan<byte> costs)
    {
        Check(kind);
        ArgumentOutOfRangeException.ThrowIfNotEqual(pieces.Length, (long)Width * Height, nameof(pieces));
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)Width * Height, nameof(costs));
    }

    /// <summary>The placed objects the native side reads back, three numbers each, x then y then kind.</summary>
    private protected static MapObject[] Objects(ReadOnlySpan<int> numbers)
    {
        var objects = new MapObject[numbers.Length / 3];
        for (var i = 0; i < objects.Length; i++)
            objects[i] = new MapObject(new MapPoint(numbers[3 * i], numbers[(3 * i) + 1]), numbers[(3 * i) + 2]);
        return objects;
    }

    /// <summary>The native side's numbers, two a point, as points.</summary>
    private protected static void Points(ReadOnlySpan<int> numbers, Span<MapPoint> points)
    {
        for (var i = 0; i < points.Length; i++)
            points[i] = new MapPoint(numbers[2 * i], numbers[(2 * i) + 1]);
    }

    // The centre of leaf `leaf`, its tile's place times LeavesPerTile plus its place in the tile (loum_mosaic.h): a
    // whole tile's when its tile has no mask in `masks`, the map's, else its sub-tile's, floored to the milli-tile. A
    // whole tile and its cut form's first sub-tile have one number, so the mask tells them apart.
    private MapPoint Centre(long leaf, ulong[] masks)
    {
        var tile = leaf / LeavesPerTile;
        var sub = (int)(leaf % LeavesPerTile);
        int left = (int)(tile % Width) * PerTile,
            top = (int)(tile / Width) * PerTile;
        if (masks[tile] == 0)
            return new MapPoint(left + (PerTile / 2), top + (PerTile / 2));
        var n = Ground.SubTiles;
        int across = sub % n,
            down = sub / n;
        // The centre at ((2k + 1) × 1000 / 2n): whole but at 8 a side, where it's floored.
        return new MapPoint(
            left + (((2 * across) + 1) * PerTile / (2 * n)),
            top + (((2 * down) + 1) * PerTile / (2 * n))
        );
    }
}
