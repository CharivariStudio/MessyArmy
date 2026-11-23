using Loum.Interop;

namespace Loum.Core;

/// <summary>
/// Today's Mosaic behind a <see cref="Map"/> (decisions 426 to 434), over <c>loum_mosaic</c>: for each kind of movement,
/// the tiles it crosses at one cost, joined step by step, cut by storage tiles of 64 into pieces; portals where two
/// pieces touch; and inside each piece what going from one portal to another costs. A route is searched over the
/// piece the unit stands in and the portals (decision 427), and walked piece by piece, each leg found as the unit
/// asks the way on (decision 431). Its memory is sized to the map's tables, and each search's state to a storage
/// tile and the portals, never to the map: a search allocates nothing. Where a footprint stands, a tile is its
/// sub-tiles (m5b, <see cref="Map.Ground"/>). The Mosaic library answers the same, to the bit, as
/// <see cref="Mosaic2"/> while both run (decision 478, #228).
/// </summary>
internal sealed class Mosaic : MosaicMap
{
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

    /// <inheritdoc/>
    public override (int Left, int Top, int Right, int Bottom)? Box(int kind, MapPoint from, MapPoint goal)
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

    /// <inheritdoc/>
    public override (int Tiles, TimeSpan TilesTook, TimeSpan WholeTook) Rebuilt(int kind)
    {
        Check(kind);
        Status.Check(
            Native.loum_mosaic_rebuilt(_handle, kind, out var tiles, out var tilesNs, out var wholeNs),
            "Reading what a mosaic's edit rebuilt"
        );
        return (tiles, TimeSpan.FromTicks(tilesNs / 100), TimeSpan.FromTicks(wholeNs / 100));
    }

    /// <inheritdoc/>
    public override ulong[] StorageHashes(int kind)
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
    public override byte[] Costs()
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

    /// <inheritdoc/>
    public override (ulong[] Masks, MapObject[] Objects) Standing()
    {
        var masks = new ulong[(long)Width * Height];
        Status.Check(Native.MosaicMasks(_handle, masks), "Reading a mosaic's masks");
        Status.Check(Native.MosaicObjects(_handle, [], out var count), "Counting a mosaic's objects");
        var numbers = new int[count * 3];
        Status.Check(Native.MosaicObjects(_handle, numbers, out _), "Reading a mosaic's objects");
        return (masks, Objects(numbers));
    }

    /// <inheritdoc/>
    public override int LeafPieces(int kind, int x, int y, Span<int> pieces, Span<byte> costs)
    {
        CheckLeaves(kind, x, y, pieces, costs);
        Status.Check(
            Native.MosaicLeafPieces(_handle, kind, x, y, pieces, costs, out var count),
            "Reading a tile's leaves"
        );
        return count;
    }

    /// <inheritdoc/>
    public override void Pieces(int kind, Span<int> pieces, Span<byte> costs)
    {
        CheckPieces(kind, pieces, costs);
        Status.Check(Native.MosaicPieces(_handle, kind, pieces, costs), "Reading a mosaic's pieces");
    }

    /// <inheritdoc/>
    private protected override long[] PortalLeaves(int kind)
    {
        Status.Check(Native.MosaicPortals(_handle, kind, [], out var count), "Counting a mosaic's portals");
        var leaves = new long[count * 2];
        Status.Check(Native.MosaicPortals(_handle, kind, leaves, out _), "Reading a mosaic's portals");
        return leaves;
    }

    /// <inheritdoc/>
    internal override MosaicMap Fresh(byte[] costs, ulong[] masks, MapObject[] objects) =>
        new Mosaic(Width, Height, Kinds, costs, 1, Ground, masks, objects);

    /// <inheritdoc/>
    public override void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0)
            Status.Check(Native.loum_mosaic_free(handle), "Freeing a mosaic");
    }
}
