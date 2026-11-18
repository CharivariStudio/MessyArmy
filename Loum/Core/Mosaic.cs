using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// The Mosaic behind a <see cref="Map"/> (decisions 426 to 434), over <c>loum_mosaic</c>: for each kind of movement,
/// the tiles it crosses at one cost, joined step by step, cut by storage tiles of 64 into pieces; portals where two
/// pieces touch; and inside each piece what going from one portal to another costs. A route is searched over the
/// piece the unit stands in and the portals (decision 427), and walked piece by piece, each leg found as the unit
/// asks the way on (decision 431). Its memory is sized to the map's tables, and each search's state to a storage
/// tile and the portals, never to the map: a search allocates nothing. Where a footprint stands, a tile is its
/// sub-tiles (m5b, <see cref="Map.Ground"/>).
/// </summary>
internal sealed class Mosaic : Map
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

    private ulong _handle;

    /// <summary>
    /// A mosaic of <paramref name="width"/> by <paramref name="height"/> tiles from <paramref name="costs"/>, a
    /// kind's tiles after another's, each kind's row by row, <paramref name="searches"/> of which run at once, nothing
    /// standing on it: a sim's are made by <see cref="SystemSetup.Map(int, int, int, ReadOnlySpan{byte}, Core.Search)"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, <paramref name="kinds"/> 1 to <see cref="Map.MaxKinds"/>, the costs aren't one a tile and kind, or <paramref name="searches"/> isn't 1 to <see cref="Map.MaxSearches"/>.</exception>
    internal Mosaic(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches = 1)
        : this(width, height, kinds, costs, searches, MapGround.None, [], []) { }

    /// <summary>
    /// The same, with what stands on the map (m5b, decision 457): <paramref name="ground"/>'s sub-tiles, kinds and
    /// radii, <paramref name="masks"/>, each tile's mask row by row or none for none masked, and
    /// <paramref name="objects"/>, each placed on the map.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">As the other's, or the masks aren't none or one a tile with no bit past the sub-tiles squared, or an object is off the map or of no kind of <paramref name="ground"/>'s.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="ground"/> is null.</exception>
    internal Mosaic(
        int width,
        int height,
        int kinds,
        ReadOnlySpan<byte> costs,
        int searches,
        MapGround ground,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
        : base(width, height, kinds, searches, ground)
    {
        Check(width, height, kinds, costs, searches, ground, masks);
        var numbers = ground.Numbers(objects, 0, 0, width - 1, height - 1);
        LoumNative.EnsureCompatible();
        Status.Check(
            Native.MosaicNew(
                width,
                height,
                kinds,
                costs,
                ground.SubTiles,
                masks,
                ground.Kinds.Count,
                ground.Stream,
                numbers,
                ground.RadiiOf(kinds),
                searches,
                out _handle
            ),
            "Making a mosaic"
        );
    }

    /// <inheritdoc/>
    public override Search Search => Search.Mosaic;

    /// <inheritdoc/>
    public override int WayOn(int kind, MapPoint from, MapPoint goal, Span<MapPoint> turns)
    {
        Check(kind, from, goal);
        // Two numbers a turn (loum_mosaic.h): a walker's few turns on the stack, a caller's many in an array.
        Span<int> numbers = turns.Length <= 64 ? stackalloc int[turns.Length * 2] : new int[turns.Length * 2];
        Status.Check(
            Native.MosaicWayOn(_handle, kind, from.X, from.Y, goal.X, goal.Y, numbers, out var count),
            "Asking a mosaic the way on"
        );
        Points(numbers, turns[..count]);
        return count;
    }

    /// <inheritdoc/>
    public override int Route(int kind, MapPoint from, MapPoint goal, Span<MapPoint> points, out long cost)
    {
        Check(kind, from, goal);
        Span<int> numbers = points.Length <= 64 ? stackalloc int[points.Length * 2] : new int[points.Length * 2];
        Status.Check(
            Native.MosaicRoute(_handle, kind, from.X, from.Y, goal.X, goal.Y, numbers, out var count, out cost),
            "Searching a mosaic"
        );
        Points(numbers, points[..Math.Min(count, points.Length)]);
        return count;
    }

    /// <summary>
    /// The box the route <see cref="Route"/> gives between two points was found in (decisions 436 and 447), for a
    /// debug view: its first and last tile each way, when the route is the one found in the square of
    /// <see cref="BoxHalf"/> tiles each way round <paramref name="goal"/>; null when it's the portals' route, or there's
    /// none. A search, as <see cref="Route"/>'s.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A point is off the map, or <paramref name="kind"/> isn't one of the map's.</exception>
    /// <exception cref="LoumNativeException">The map is freed.</exception>
    public (int Left, int Top, int Right, int Bottom)? Box(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind, from, goal);
        Status.Check(
            Native.loum_mosaic_box(
                _handle,
                kind,
                from.X,
                from.Y,
                goal.X,
                goal.Y,
                out var left,
                out var top,
                out var right,
                out var bottom
            ),
            "Asking a mosaic for a route's box"
        );
        return right < left ? null : (left, top, right, bottom);
    }

    /// <inheritdoc/>
    public override bool Reaches(int kind, MapPoint from, MapPoint goal)
    {
        Check(kind, from, goal);
        Status.Check(
            Native.loum_mosaic_reaches(_handle, kind, from.X, from.Y, goal.X, goal.Y, out var reaches),
            "Asking a mosaic what a unit reaches"
        );
        return reaches != 0;
    }

    /// <inheritdoc/>
    public override bool Clear(int kind, MapPoint from, MapPoint onto)
    {
        Check(kind, from, onto);
        Status.Check(
            Native.loum_mosaic_clear(_handle, kind, from.X, from.Y, onto.X, onto.Y, out var clear),
            "Asking a mosaic whether a line is clear"
        );
        return clear != 0;
    }

    /// <inheritdoc/>
    public override ulong TablesHash(int kind)
    {
        Check(kind);
        Status.Check(Native.loum_mosaic_tables_hash(_handle, kind, out var hash), "Hashing a mosaic's tables");
        return hash;
    }

    /// <inheritdoc/>
    internal override void Edit(
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<MapObject> objects
    )
    {
        Check(left, top, width, height, costs, masks);
        var numbers = objects.IsEmpty ? [] : Ground.Numbers(objects, left, top, left + width - 1, top + height - 1);
        Status.Check(Native.MosaicEdit(_handle, left, top, width, height, costs, masks, numbers), "Editing a mosaic");
    }

    /// <summary>
    /// What the last <see cref="Edit(int, int, int, int, ReadOnlySpan{byte}, ReadOnlySpan{ulong}, ReadOnlySpan{MapObject})"/> rebuilt of kind <paramref name="kind"/>'s tables (decision 432), for a
    /// benchmark and a dev build's eyes: how many storage tiles' tables were worked out again, what that took, and
    /// what's rebuilt whole took, the numbering, the regions' tree and the reach. Nothing before the first edit, or
    /// after one that changed no cost. The times are a clock's: nothing of the sim reads them.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public (int Tiles, TimeSpan TilesTook, TimeSpan WholeTook) Rebuilt(int kind)
    {
        Check(kind);
        Status.Check(
            Native.loum_mosaic_rebuilt(_handle, kind, out var tiles, out var tilesNs, out var wholeNs),
            "Reading what a mosaic's edit rebuilt"
        );
        return (tiles, TimeSpan.FromTicks(tilesNs / 100), TimeSpan.FromTicks(wholeNs / 100));
    }

    /// <summary>
    /// Each storage tile's own hash for kind <paramref name="kind"/>, in tile order, the tile holding the map's tile
    /// <c>(x, y)</c> at <c>(y / StorageSide) × columns + x / StorageSide</c>: what <see cref="TablesHash"/> mixes,
    /// each worked out again from the tile's tables as they stand. What a check compares a fresh build's with
    /// (decision 430): two mosaics of one map differ at the first storage tile whose tables do.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public ulong[] StorageHashes(int kind)
    {
        Check(kind);
        Status.Check(Native.MosaicStorageHashes(_handle, kind, [], out var count), "Counting a mosaic's storage tiles");
        var hashes = new ulong[count];
        Status.Check(Native.MosaicStorageHashes(_handle, kind, hashes, out _), "Hashing a mosaic's storage tiles");
        return hashes;
    }

    /// <summary>
    /// The costs of every kind, a kind's tiles after another's, each row by row, as the mosaic was made from them
    /// and edited since: what a mosaic is made anew from, for a check (decision 430).
    /// </summary>
    public byte[] Costs()
    {
        var tiles = Width * Height;
        var costs = new byte[(long)tiles * Kinds];
        for (var kind = 0; kind < Kinds; kind++)
        {
            Status.Check(
                Native.MosaicCosts(_handle, kind, costs.AsSpan(kind * tiles, tiles)),
                "Reading a mosaic's costs"
            );
        }
        return costs;
    }

    /// <summary>
    /// What stands on the map as the mosaic holds it, made with it and edited since (m5b): each tile's mask, row by
    /// row, and the placed objects, in the order it holds them. What a mosaic is made anew from, with
    /// <see cref="Costs"/>, for a check (decision 430).
    /// </summary>
    public (ulong[] Masks, MapObject[] Objects) Standing()
    {
        var masks = new ulong[(long)Width * Height];
        Status.Check(Native.MosaicMasks(_handle, masks), "Reading a mosaic's masks");
        Status.Check(Native.MosaicObjects(_handle, [], out var count), "Counting a mosaic's objects");
        var numbers = new int[count * 3];
        Status.Check(Native.MosaicObjects(_handle, numbers, out _), "Reading a mosaic's objects");
        var objects = new MapObject[count];
        for (var i = 0; i < count; i++)
            objects[i] = new MapObject(new MapPoint(numbers[3 * i], numbers[(3 * i) + 1]), numbers[(3 * i) + 2]);
        return (masks, objects);
    }

    /// <summary>
    /// The pieces of tile (<paramref name="x"/>, <paramref name="y"/>)'s leaves for kind <paramref name="kind"/>, for a
    /// debug view (m5b): how many leaves it is, 1 for a whole tile or <see cref="MapGround.SubTiles"/> squared; each
    /// leaf's piece into <paramref name="pieces"/> and its region's cost into <paramref name="costs"/>, as
    /// <see cref="Pieces"/> gives a tile's, by the leaf's place in the tile, as many as both hold.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's, the tile is off it, or the spans aren't the same length.</exception>
    public int LeafPieces(int kind, int x, int y, Span<int> pieces, Span<byte> costs)
    {
        Check(kind);
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, pieces.Length, nameof(costs));
        Status.Check(
            Native.MosaicLeafPieces(_handle, kind, x, y, pieces, costs, out var count),
            "Reading a tile's leaves"
        );
        return count;
    }

    /// <summary>
    /// Each tile's piece for kind <paramref name="kind"/>, row by row, for a debug view (decision 434): its number
    /// into <paramref name="pieces"/>, <see cref="NoPiece"/> for a tile the kind doesn't cross, and what its region
    /// costs to cross into <paramref name="costs"/>, 0 for such a tile. Both hold one a tile.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's, or a span doesn't hold one a tile.</exception>
    public void Pieces(int kind, Span<int> pieces, Span<byte> costs)
    {
        Check(kind);
        ArgumentOutOfRangeException.ThrowIfNotEqual(pieces.Length, (long)Width * Height, nameof(pieces));
        ArgumentOutOfRangeException.ThrowIfNotEqual(costs.Length, (long)Width * Height, nameof(costs));
        Status.Check(Native.MosaicPieces(_handle, kind, pieces, costs), "Reading a mosaic's pieces");
    }

    /// <summary>
    /// The portals of kind <paramref name="kind"/>, for a debug view (decision 434): each the step a route crosses
    /// between two pieces, its two leaves' centres, a sub-tile's floored to the milli-tile. Every one of them, by
    /// storage tile then by the lower leaf.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public (MapPoint From, MapPoint To)[] Portals(int kind)
    {
        Check(kind);
        Status.Check(Native.MosaicPortals(_handle, kind, [], out var count), "Counting a mosaic's portals");
        var leaves = new long[count * 2];
        Status.Check(Native.MosaicPortals(_handle, kind, leaves, out _), "Reading a mosaic's portals");
        var portals = new (MapPoint, MapPoint)[count];
        var masks = Standing().Masks;
        for (var i = 0; i < portals.Length; i++)
            portals[i] = (Centre(leaves[2 * i], masks), Centre(leaves[(2 * i) + 1], masks));
        return portals;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            Status.Check(Native.loum_mosaic_free(handle), "Freeing a mosaic");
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

    // The native side's numbers, two a point, as points.
    private static void Points(ReadOnlySpan<int> numbers, Span<MapPoint> points)
    {
        for (var i = 0; i < points.Length; i++)
            points[i] = new MapPoint(numbers[2 * i], numbers[(2 * i) + 1]);
    }
}
