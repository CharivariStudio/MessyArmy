using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// The Mosaic behind a <see cref="Map"/> (decisions 426 to 434), over <c>loum_mosaic</c>: for each kind of movement,
/// the tiles it crosses at one cost, joined step by step, cut by storage tiles of 64 into pieces; portals where two
/// pieces touch; and inside each piece what going from one portal to another costs. A route is searched over the
/// piece the unit stands in and the portals (decision 427), and walked piece by piece, each leg found as the unit
/// asks the way on (decision 431). Its memory is sized to the map's tables, and each search's state to a storage
/// tile and the portals, never to the map: a search allocates nothing.
/// </summary>
internal sealed class Mosaic : Map
{
    /// <summary>What a tile's place is multiplied by in a leaf's number (<c>loum_mosaic.h</c>): room for its 4 by 4 sub-tiles.</summary>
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
    /// kind's tiles after another's, each kind's row by row, <paramref name="searches"/> of which run at once: a
    /// sim's are made by <see cref="SystemSetup.Map"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, <paramref name="kinds"/> 1 to <see cref="Map.MaxKinds"/>, the costs aren't one a tile and kind, or <paramref name="searches"/> isn't 1 to <see cref="Map.MaxSearches"/>.</exception>
    internal Mosaic(int width, int height, int kinds, ReadOnlySpan<byte> costs, int searches = 1)
        : base(width, height, kinds, searches)
    {
        Check(width, height, kinds, costs, searches);
        LoumNative.EnsureCompatible();
        Status.Check(Native.MosaicNew(width, height, kinds, costs, searches, out _handle), "Making a mosaic");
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
    public override ulong TablesHash(int kind)
    {
        Check(kind);
        Status.Check(Native.loum_mosaic_tables_hash(_handle, kind, out var hash), "Hashing a mosaic's tables");
        return hash;
    }

    /// <inheritdoc/>
    internal override void Edit(int left, int top, int width, int height, ReadOnlySpan<byte> costs)
    {
        Check(left, top, width, height, costs);
        Status.Check(Native.MosaicEdit(_handle, left, top, width, height, costs), "Editing a mosaic");
    }

    /// <summary>
    /// What the last <see cref="Edit"/> rebuilt of kind <paramref name="kind"/>'s tables (decision 432), for a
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
    /// between two pieces, its two tiles' centres. Every one of them, by storage tile then by the lower tile.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't one of the map's.</exception>
    public (MapPoint From, MapPoint To)[] Portals(int kind)
    {
        Check(kind);
        Status.Check(Native.MosaicPortals(_handle, kind, [], out var count), "Counting a mosaic's portals");
        var leaves = new long[count * 2];
        Status.Check(Native.MosaicPortals(_handle, kind, leaves, out _), "Reading a mosaic's portals");
        var portals = new (MapPoint, MapPoint)[count];
        for (var i = 0; i < portals.Length; i++)
            portals[i] = (Centre(leaves[2 * i]), Centre(leaves[(2 * i) + 1]));
        return portals;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            Status.Check(Native.loum_mosaic_free(handle), "Freeing a mosaic");
    }

    // The centre of the tile `leaf` is of, a leaf's number being its tile's place times LeavesPerTile (loum_mosaic.h):
    // every leaf is a whole tile until the sub-tiles come (m5b).
    private MapPoint Centre(long leaf)
    {
        var tile = leaf / LeavesPerTile;
        return new MapPoint(
            ((int)(tile % Width) * PerTile) + (PerTile / 2),
            ((int)(tile / Width) * PerTile) + (PerTile / 2)
        );
    }

    // The native side's numbers, two a point, as points.
    private static void Points(ReadOnlySpan<int> numbers, Span<MapPoint> points)
    {
        for (var i = 0; i < points.Length; i++)
            points[i] = new MapPoint(numbers[2 * i], numbers[(2 * i) + 1]);
    }
}
