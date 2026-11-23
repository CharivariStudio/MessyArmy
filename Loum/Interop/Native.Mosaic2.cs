using System.Runtime.InteropServices;

namespace Loum.Interop;

/// <summary>
/// <c>loum_mosaic2.h</c>: the Mosaic library (decision 478), today's kernel ported, behind the same calls as
/// <c>loum_mosaic.h</c>'s while both run (#228), but a map made from each kind of movement's costs once, each route kind
/// naming its kind of movement. Loum calls them through <c>Mosaic2</c>, in Loum.Core.
/// </summary>
internal static partial class Native
{
    /// <summary>
    /// A mosaic of <paramref name="width"/> by <paramref name="height"/> tiles for <paramref name="movements"/> kinds of
    /// movement from <paramref name="costs"/>, a kind of movement's tiles after another's; its route kinds, each its
    /// kind of movement's place in <paramref name="kinds"/> and its radius in <paramref name="radii"/>;
    /// <paramref name="searches"/> of which run at once; and what stands on it, as <see cref="MosaicNew"/> takes it.
    /// </summary>
    internal static LoumStatus Mosaic2New(
        int width,
        int height,
        int movements,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<int> kinds,
        ReadOnlySpan<int> radii,
        int subTiles,
        ReadOnlySpan<ulong> masks,
        int objectKinds,
        ReadOnlySpan<int> shapes,
        ReadOnlySpan<int> objects,
        int searches,
        out ulong mosaic
    ) =>
        radii.Length == kinds.Length
            ? loum_mosaic2_new(
                width,
                height,
                movements,
                costs,
                costs.Length,
                kinds.Length,
                kinds,
                radii,
                subTiles,
                masks,
                masks.Length,
                objectKinds,
                shapes,
                shapes.Length,
                objects,
                objects.Length,
                searches,
                out mosaic
            )
            : Refused(out mosaic);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_new(
        int width,
        int height,
        int movements,
        ReadOnlySpan<byte> costs,
        long length,
        int kinds,
        ReadOnlySpan<int> kindMovements,
        ReadOnlySpan<int> radii,
        int subTiles,
        ReadOnlySpan<ulong> masks,
        long masksLength,
        int objectKinds,
        ReadOnlySpan<int> shapes,
        long shapesLength,
        ReadOnlySpan<int> objects,
        long objectsLength,
        int searches,
        out ulong mosaic
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_free(ulong mosaic);

    /// <summary>
    /// The tiles of the rectangle <paramref name="width"/> by <paramref name="height"/> from tile
    /// (<paramref name="left"/>, <paramref name="top"/>) given <paramref name="costs"/>, a kind of movement's rectangle
    /// after another's, each row by row (decision 432), and <paramref name="masks"/>, none or one a tile, and the
    /// placed objects whose point lies in it, three numbers each (decision 457).
    /// </summary>
    internal static LoumStatus Mosaic2Edit(
        ulong mosaic,
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        ReadOnlySpan<ulong> masks,
        ReadOnlySpan<int> objects
    ) =>
        loum_mosaic2_edit(
            mosaic,
            left,
            top,
            width,
            height,
            costs,
            costs.Length,
            masks,
            masks.Length,
            objects,
            objects.Length
        );

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_edit(
        ulong mosaic,
        int left,
        int top,
        int width,
        int height,
        ReadOnlySpan<byte> costs,
        long length,
        ReadOnlySpan<ulong> masks,
        long masksLength,
        ReadOnlySpan<int> objects,
        long objectsLength
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_rebuilt(
        ulong mosaic,
        int kind,
        out int tiles,
        out long tilesNs,
        out long wholeNs
    );

    /// <summary>The way on between two points, in milli-tiles: as many turns as <paramref name="turns"/> holds, two numbers each.</summary>
    internal static LoumStatus Mosaic2WayOn(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        Span<int> turns,
        out int count
    ) => loum_mosaic2_way_on(mosaic, kind, fromX, fromY, goalX, goalY, turns, turns.Length / 2, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_way_on(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        Span<int> turns,
        int capacity,
        out int count
    );

    /// <summary>The whole route between two points, in milli-tiles: as many of its turns as <paramref name="points"/> holds, two numbers each.</summary>
    internal static LoumStatus Mosaic2Route(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        Span<int> points,
        out int count,
        out long cost
    ) => loum_mosaic2_route(mosaic, kind, fromX, fromY, goalX, goalY, points, points.Length / 2, out count, out cost);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_route(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        Span<int> points,
        int capacity,
        out int count,
        out long cost
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_box(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        out int left,
        out int top,
        out int right,
        out int bottom
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_reaches(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int goalX,
        int goalY,
        out int reaches
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_clear(
        ulong mosaic,
        int kind,
        int fromX,
        int fromY,
        int toX,
        int toY,
        out int clear
    );

    [LibraryImport(LoumNative.Library)]
    internal static partial LoumStatus loum_mosaic2_tables_hash(ulong mosaic, int kind, out ulong hash);

    /// <summary>Each storage tile's own hash, in tile order: as many as <paramref name="hashes"/> holds, and how many there are.</summary>
    internal static LoumStatus Mosaic2StorageHashes(ulong mosaic, int kind, Span<ulong> hashes, out int count) =>
        loum_mosaic2_storage_hashes(mosaic, kind, hashes, hashes.Length, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_storage_hashes(
        ulong mosaic,
        int kind,
        Span<ulong> hashes,
        int capacity,
        out int count
    );

    /// <summary>A kind of movement's costs, row by row, as the mosaic holds them: <paramref name="costs"/> one a tile.</summary>
    internal static LoumStatus Mosaic2Costs(ulong mosaic, int movement, Span<byte> costs) =>
        loum_mosaic2_costs(mosaic, movement, costs, costs.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_costs(ulong mosaic, int movement, Span<byte> costs, long length);

    /// <summary>Each tile's mask, row by row, as the mosaic holds them: <paramref name="masks"/> one a tile.</summary>
    internal static LoumStatus Mosaic2Masks(ulong mosaic, Span<ulong> masks) =>
        loum_mosaic2_masks(mosaic, masks, masks.Length);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_masks(ulong mosaic, Span<ulong> masks, long length);

    /// <summary>The placed objects, three numbers each: as many as <paramref name="objects"/> holds, and how many there are.</summary>
    internal static LoumStatus Mosaic2Objects(ulong mosaic, Span<int> objects, out int count) =>
        loum_mosaic2_objects(mosaic, objects, objects.Length / 3, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_objects(
        ulong mosaic,
        Span<int> objects,
        int capacity,
        out int count
    );

    /// <summary>The pieces of one tile's leaves and their regions' costs: as many as both spans hold, and how many there are.</summary>
    internal static LoumStatus Mosaic2LeafPieces(
        ulong mosaic,
        int kind,
        int x,
        int y,
        Span<int> pieces,
        Span<byte> costs,
        out int count
    )
    {
        if (pieces.Length != costs.Length)
        {
            count = 0;
            return LoumStatus.BadArgument;
        }
        return loum_mosaic2_leaf_pieces(mosaic, kind, x, y, pieces, costs, pieces.Length, out count);
    }

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_leaf_pieces(
        ulong mosaic,
        int kind,
        int x,
        int y,
        Span<int> pieces,
        Span<byte> costs,
        int capacity,
        out int count
    );

    /// <summary>Each tile's piece and its region's cost, row by row: both spans one a tile.</summary>
    internal static LoumStatus Mosaic2Pieces(ulong mosaic, int kind, Span<int> pieces, Span<byte> costs) =>
        pieces.Length == costs.Length
            ? loum_mosaic2_pieces(mosaic, kind, pieces, costs, pieces.Length)
            : LoumStatus.BadArgument;

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_pieces(
        ulong mosaic,
        int kind,
        Span<int> pieces,
        Span<byte> costs,
        long length
    );

    /// <summary>The portals, two leaves each: as many as <paramref name="leaves"/> holds, and how many there are.</summary>
    internal static LoumStatus Mosaic2Portals(ulong mosaic, int kind, Span<long> leaves, out int count) =>
        loum_mosaic2_portals(mosaic, kind, leaves, leaves.Length / 2, out count);

    [LibraryImport(LoumNative.Library)]
    private static partial LoumStatus loum_mosaic2_portals(
        ulong mosaic,
        int kind,
        Span<long> leaves,
        int capacity,
        out int count
    );
}
